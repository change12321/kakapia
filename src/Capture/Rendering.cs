using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kakapia;

internal sealed partial class CaptureWindow
{
    private sealed class Surface(CaptureWindow owner) : FrameworkElement
    {
        private static readonly Brush IdleShade = Shade(154);
        private static readonly Brush SelectionShade = Shade(116);
        private static readonly Pen SelectionPen = FrozenPen(Blue, 2);
        private static readonly Pen HandlePen = FrozenPen(Colors.White, 1.2);
        private static readonly Pen OutlinePen = FrozenPen(Color.FromArgb(150, 92, 128, 255), 2);
        private static readonly Pen GuidePen = FrozenPen(Color.FromArgb(70, 255, 255, 255), 1);
        private DrawingGroup? idleHint;
        private Rect idleArea;
        private static readonly Typeface SizeFace = new("Segoe UI Variable Text");
        private static readonly Brush SizeBackground = Solid(0x28, 0x34, 0x45);
        private static readonly GlyphTypeface? LabelFont = SizeFace.TryGetGlyphTypeface(out var font) ? font : null;
        private GlyphRun? labelRun;
        private double labelWidth;
        private (double Width, double Height, double Ratio) lastSize;
        private DrawingGroup? actionHint;
        private bool hintForMark;
        private Rect actionArea;
        private readonly System.Windows.Forms.Screen[] screens = System.Windows.Forms.Screen.AllScreens;

        private Rect HintArea()
        {
            var local = new Rect(RenderSize);
            if (owner.applyPin != null || ActualWidth <= 0 || ActualHeight <= 0) return local;
            var desktop = owner.frame.Bounds;
            double sx = ActualWidth / desktop.Width, sy = ActualHeight / desktop.Height;
            var selection = owner.selection;
            var cursor = System.Windows.Forms.Cursor.Position;
            var anchor = selection.IsEmpty
                ? new Point((cursor.X - desktop.Left) * sx, (cursor.Y - desktop.Top) * sy)
                : new Point(selection.Left + selection.Width / 2, selection.Top + selection.Height / 2);
            double best = -1;
            Rect result = local;
            foreach (var screen in screens)
            {
                var b = screen.Bounds;
                var rect = new Rect((b.Left - desktop.Left) * sx, (b.Top - desktop.Top) * sy, b.Width * sx, b.Height * sy);
                var overlap = Rect.Intersect(rect, selection);
                double score = overlap.IsEmpty ? 0 : overlap.Width * overlap.Height;
                if (rect.Contains(anchor)) return rect;
                if (score > best) { best = score; result = rect; }
            }
            return result;
        }

        private static Pen FrozenPen(Color color, double width)
        {
            var pen = new Pen(new SolidColorBrush(color), width);
            pen.Freeze();
            return pen;
        }

        private static Brush Shade(byte opacity)
        {
            var brush = new SolidColorBrush(Color.FromArgb(opacity, 0, 0, 0));
            brush.Freeze();
            return brush;
        }

        private static void ShadeOutside(DrawingContext dc, Rect desktop, Rect highlight, Brush brush)
        {
            highlight.Intersect(desktop);
            if (highlight.IsEmpty)
            {
                dc.DrawRectangle(brush, null, desktop);
                return;
            }
            dc.DrawRectangle(brush, null, new Rect(0, 0, desktop.Width, highlight.Top));
            dc.DrawRectangle(brush, null, new Rect(0, highlight.Bottom, desktop.Width, desktop.Height - highlight.Bottom));
            dc.DrawRectangle(brush, null, new Rect(0, highlight.Top, highlight.Left, highlight.Height));
            dc.DrawRectangle(brush, null, new Rect(highlight.Right, highlight.Top, desktop.Width - highlight.Right, highlight.Height));
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            var desktop = new Rect(RenderSize);
            dc.DrawRectangle(Brushes.Transparent, null, desktop);
            Rect highlight = owner.selection.IsEmpty ? owner.hoveredWindow : owner.selection;
            if (owner.applyPin == null)
                ShadeOutside(dc, desktop, highlight, owner.selection.IsEmpty ? IdleShade : SelectionShade);
            if (owner.selection.IsEmpty)
            {
                dc.DrawRectangle(null, OutlinePen, new Rect(1, 1,
                    Math.Max(0, ActualWidth - 2), Math.Max(0, ActualHeight - 2)));
                if (!highlight.IsEmpty)
                    dc.DrawRectangle(null, SelectionPen, highlight);
                if (owner.pointerMoved && highlight.IsEmpty)
                {
                    dc.DrawLine(GuidePen, new Point(0, owner.pointer.Y), new Point(ActualWidth, owner.pointer.Y));
                    dc.DrawLine(GuidePen, new Point(owner.pointer.X, 0), new Point(owner.pointer.X, ActualHeight));
                }
                if (highlight.IsEmpty)
                {
                    var area = HintArea();
                    if (idleHint == null || idleArea != area)
                    {
                        idleHint = new DrawingGroup();
                        using (var drawing = idleHint.Open()) DrawIdleHint(drawing, area);
                        idleHint.Freeze();
                        idleArea = area;
                    }
                    dc.DrawDrawing(idleHint);
                }
                owner.DrawAssists(dc);
                return;
            }
            owner.DrawImageAndMarks(dc, export: false);
            owner.DrawAssists(dc);
            var blue = SelectionPen.Brush;
            dc.DrawRoundedRectangle(null, SelectionPen, owner.selection, owner.rounding, owner.rounding);
            bool small = owner.selection.Width < 120 || owner.selection.Height < 80;
            foreach (var handle in owner.applyPin == null ? owner.Handles() : [])
            {
                // 小选区（高 30px 那种）只画四个角，八颗手柄会把字压住。
                if (small && (Math.Abs(handle.X - (owner.selection.Left + owner.selection.Width / 2)) < .5
                              || Math.Abs(handle.Y - (owner.selection.Top + owner.selection.Height / 2)) < .5))
                    continue;
                dc.DrawEllipse(blue, HandlePen, handle, 4.5, 4.5);
            }

            if (owner.selectedMark is { } picked && owner.marks.Contains(picked))
            {
                var frame = owner.MarkBounds(picked);
                frame.Inflate(4, 4);
                var dashed = new Pen(new SolidColorBrush(Color.FromArgb(235, 47, 128, 247)), 1.4)
                {
                    DashStyle = new DashStyle([3, 3], 0)
                };
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(18, 47, 128, 247)), dashed, frame, 4, 4);
                foreach (var handle in owner.MarkHandlesFor(picked))
                {
                    if (picked.Tool is Tool.Arrow or Tool.Line)
                        dc.DrawEllipse(Brushes.White, new Pen(blue, 1.8), handle, 4.5, 4.5);
                    else
                        dc.DrawRectangle(Brushes.White, new Pen(blue, 1.4),
                            new Rect(handle.X - 3, handle.Y - 3, 6, 6));
                }
            }

            if (owner.toast is { } message)
            {
                var toastText = Text(message, new Typeface("Segoe UI Variable Text, Microsoft YaHei UI"), 13, Brushes.White);
                var area = HintArea();
                toastText.MaxTextWidth = Math.Max(1, area.Width - 64);
                double tx = area.Left + (area.Width - toastText.Width) / 2;
                double ty = area.Bottom - toastText.Height - 64;
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(235, 28, 34, 45)), null,
                    new Rect(tx - 16, ty - 9, toastText.Width + 32, toastText.Height + 18), 10, 10);
                dc.DrawText(toastText, new Point(tx, ty));
            }

            var selection = owner.selection;
            var bounds = owner.ImageBounds;
            var key = (Width: Math.Round(selection.Width * owner.frame.Image.PixelWidth / bounds.Width),
                Height: Math.Round(selection.Height * owner.frame.Image.PixelHeight / bounds.Height), Ratio: owner.ratio);
            var point = new Point(selection.X + 7, Math.Max(7, selection.Top - 27));
            if (labelRun == null || lastSize != key)
            {
                lastSize = key;
                string size = $"{key.Width:F0} × {key.Height:F0} px";
                if (key.Ratio > 0) size += $"   {key.Ratio:0.##}:1";
                labelRun = SizeRun(size, out labelWidth);
                if (labelRun == null)
                {
                    var fallback = Text(size, SizeFace, 11, Brushes.White);
                    dc.DrawRoundedRectangle(SizeBackground, null,
                        new Rect(point.X - 7, point.Y - 3, fallback.Width + 14, fallback.Height + 6), 6, 6);
                    dc.DrawText(fallback, point);
                }
            }
            if (labelRun != null)
            {
                dc.DrawRoundedRectangle(SizeBackground, null, new Rect(point.X - 7, point.Y - 3, labelWidth + 14, 21), 6, 6);
                dc.PushTransform(new TranslateTransform(point.X, point.Y));
                dc.DrawGlyphRun(Brushes.White, labelRun);
                dc.Pop();
            }

            if (owner.busy is { } busyText)
            {
                var busyLabel = Text(busyText, new Typeface("Segoe UI Variable Text, Microsoft YaHei UI"), 13, Brushes.White);
                double bx = selection.X + (selection.Width - busyLabel.Width) / 2;
                double by = selection.Y + Math.Max(12, (selection.Height - busyLabel.Height) / 2);
                var busyFrame = new Rect(bx - 18, by - 10, busyLabel.Width + 36, busyLabel.Height + 20);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(232, 26, 32, 43)),
                    new Pen(new SolidColorBrush(Color.FromArgb(120, 93, 107, 232)), 1), busyFrame, 10, 10);
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(255, 93, 107, 232)), null,
                    new Point(bx - 8, by + busyLabel.Height / 2), 3.5, 3.5);
                dc.DrawText(busyLabel, new Point(bx, by));
            }

            var monitor = HintArea();
            if (!owner.dragging && owner.active == null && selection.Top > monitor.Top + 82 && owner.applyPin == null)
            {
                if (actionHint == null || hintForMark != (owner.selectedMark != null) || actionArea != monitor)
                {
                    hintForMark = owner.selectedMark != null;
                    actionArea = monitor;
                    actionHint = new DrawingGroup();
                    using (var drawing = actionHint.Open()) DrawActionHint(drawing, monitor);
                    actionHint.Freeze();
                }
                dc.DrawDrawing(actionHint);
            }
        }

        private static GlyphRun? SizeRun(string text, out double width)
        {
            width = 0;
            if (LabelFont == null) return null;
            var ids = new ushort[text.Length];
            var advances = new double[text.Length];
            for (int i = 0; i < text.Length; i++)
            {
                if (!LabelFont.CharacterToGlyphMap.TryGetValue(text[i], out ushort id)) return null;
                ids[i] = id;
                width += advances[i] = LabelFont.AdvanceWidths[id] * 11;
            }
            return new GlyphRun(LabelFont, 0, false, 11, 1f, ids, new Point(0, 11 * LabelFont.Baseline),
                advances, null, null, null, null, null, null);
        }

        private void DrawActionHint(DrawingContext dc, Rect area)
        {
            string hint = owner.selectedMark != null
                ? "拖动移动 · 方向键微调 · Delete 删除 · 选中后再点一下改文字"
                : "滚动长截图：框选后滚轮往下滚 · Enter 复制 · Ctrl+S 保存 · Ctrl+Z 撤销";
            var hintText = Text(hint, new Typeface("Segoe UI Variable Text, Microsoft YaHei UI"), 12,
                new SolidColorBrush(Color.FromArgb(240, 255, 255, 255)));
            hintText.MaxTextWidth = Math.Max(1, area.Width - 60);
            double hx = area.Left + (area.Width - hintText.Width) / 2;
            double hy = area.Top + 28;
            var hintFrame = new Rect(hx - 14, hy - 7, hintText.Width + 28, hintText.Height + 14);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(228, 26, 32, 43)),
                new Pen(new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), 1), hintFrame, 9, 9);
            dc.DrawText(hintText, new Point(hx, hy));
        }

        /// <summary>还没框选时的顶部说明卡：标题 + 一句提示 + 两个键帽。</summary>
        private void DrawIdleHint(DrawingContext dc, Rect area)
        {
            string subtitle = owner.initialMode switch
            {
                CaptureMode.Scroll => "选好后用滚轮往下滚，停手就自动拼一屏",
                CaptureMode.Recording => "选好后挑 MP4 或 GIF，再点开始录制",
                CaptureMode.TextRecognition => "选好后自动识别，结果左图右文对照",
                _ => "窗口悬停时高亮，单击选中，拖动可自由框选"
            };
            var title = Text("选择要截取的窗口或区域",
                new Typeface(new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                15, Brushes.White);
            var note = Text(subtitle, new Typeface("Segoe UI Variable Text, Microsoft YaHei UI"), 11.5,
                new SolidColorBrush(Color.FromArgb(198, 255, 255, 255)));
            double width = Math.Max(title.Width, note.Width) + 44;
            double height = 94;
            double x = Math.Round(area.Left + (area.Width - width) / 2);
            double y = area.Top + 24;
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(238, 20, 24, 32)),
                new Pen(new SolidColorBrush(Color.FromArgb(72, 255, 255, 255)), 1), new Rect(x, y, width, height), 14, 14);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(255, 93, 107, 232)), null, new Point(x + 23, y + 25), 4, 4);
            dc.DrawText(title, new Point(x + 35, y + 16));
            dc.DrawText(note, new Point(x + 22, y + 41));
            double keyX = Keycap(dc, "Esc", "取消", x + 22, y + 62);
            Keycap(dc, "空格", "整屏", keyX + 7, y + 62);
        }

        private static double Keycap(DrawingContext dc, string keys, string label, double x, double y)
        {
            var key = Text(keys, new Typeface("Cascadia Mono, Consolas"), 10.5, new SolidColorBrush(Color.FromArgb(236, 255, 255, 255)));
            var labelText = Text(label, new Typeface("Segoe UI Variable Text, Microsoft YaHei UI"), 10.5,
                new SolidColorBrush(Color.FromArgb(168, 255, 255, 255)));
            double width = key.Width + labelText.Width + 24;
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(58, 255, 255, 255)),
                new Pen(new SolidColorBrush(Color.FromArgb(74, 255, 255, 255)), 1), new Rect(x, y, width, 24), 7, 7);
            dc.DrawText(key, new Point(x + 9, y + 5));
            dc.DrawText(labelText, new Point(x + 9 + key.Width + 7, y + 5));
            return x + width;
        }
    }

    private void DrawImageAndMarks(DrawingContext dc, bool export)
    {
        if (!export && applyPin == null && translatedOverlay == null && marks.Count == 0 && active == null && border <= 0) return;
        dc.PushClip(new RectangleGeometry(selection, rounding, rounding));
        if (export || applyPin != null) dc.DrawImage(frame.Image, ImageBounds);
        // 图片翻译的结果直接画在选区原位，屏幕和导出走同一条路径。
        if (translatedOverlay != null)
            dc.DrawImage(translatedOverlay, selection);
        foreach (var mark in marks)
            DrawMark(dc, mark);
        if (!export && active != null)
            DrawMark(dc, active);
        if (border > 0)
            dc.DrawRoundedRectangle(null, new Pen(Brushes.Black, border * 2), selection, rounding, rounding);
        dc.Pop();
    }

    private void DrawShadow(DrawingContext dc, Rect shape)
    {
        int steps = (int)Math.Ceiling(shadow);
        for (int i = steps; i > 0; i--)
        {
            var band = shape;
            band.Inflate(i, i);
            byte alpha = (byte)Math.Clamp(Math.Round(72 / shadow * (1.2 - i / shadow)), 1, 72);
            dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0)), 2),
                band, rounding + i, rounding + i);
        }
    }

    private static void DrawSpotlight(DrawingContext dc, Rect viewport, Rect hole)
    {
        hole.Intersect(viewport);
        if (!hole.IsEmpty)
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)), null,
                new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(viewport), new RectangleGeometry(hole)));
    }

    private void DrawMark(DrawingContext dc, Mark mark, Rect? viewport = null)
    {
        var brush = new SolidColorBrush(mark.Color);
        // DashCap 用圆头：点线的 dash 长度是 0，平头画出来什么都看不见，圆头才是一颗颗圆点。
        var pen = new Pen(brush, mark.Thickness)
        {
            DashStyle = mark.Dash, LineJoin = PenLineJoin.Round,
            DashCap = PenLineCap.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
        };
        // A freehand stroke can have thousands of points. Only area tools need bounds.
        var rect = mark.Tool is Tool.Pen or Tool.Line or Tool.Highlight || mark.BrushMask
            ? Rect.Empty : Bounds(mark.Points);
        var first = mark.Points[0];
        var last = mark.Points[^1];
        switch (mark.Tool)
        {
            case Tool.Spotlight:
                DrawSpotlight(dc, viewport ?? selection, rect);
                break;
            case Tool.CutStrip:
                rect.Intersect(selection);
                if (!rect.IsEmpty)
                    dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(105, 235, 75, 65)), null,
                        new Rect(selection.Left, rect.Top, selection.Width, rect.Height));
                break;
            case Tool.Rectangle:
                dc.DrawRoundedRectangle(mark.Filled ? brush : null, pen, rect, mark.Radius, mark.Radius);
                break;
            case Tool.Ellipse:
                dc.DrawEllipse(mark.Filled ? brush : null, pen, new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2),
                    rect.Width / 2, rect.Height / 2);
                break;
            case Tool.Pen:
            case Tool.Line:
            case Tool.Highlight:
                if (mark.Tool == Tool.Highlight)
                    brush.Opacity = .36;
                DrawStroke(dc, pen, mark.Points);
                break;
            case Tool.Arrow:
                DrawArrowShaft(dc, pen, first, last, mark.ArrowStyle);
                DrawArrowEnds(dc, pen, first, last, mark.ArrowStyle);
                break;
            case Tool.Text:
            case Tool.Watermark:
                if (mark.Tool == Tool.Watermark)
                    brush.Opacity = .4;
                dc.DrawText(Text(mark.Text, mark.Typeface, mark.FontSize, brush), first);
                break;
            case Tool.Number:
                double radius = Math.Max(11, mark.FontSize * .52);
                dc.DrawEllipse(brush, null, first, radius, radius);
                var number = Text(mark.Text, mark.Typeface, radius, Brushes.White);
                dc.DrawText(number, new Point(first.X - number.Width / 2, first.Y - number.Height / 2));
                break;
            case Tool.Mosaic:
            case Tool.Blur:
            case Tool.Magnifier:
            case Tool.Inpaint:
                if (mark.BrushMask)
                {
                    var mask = new StreamGeometry();
                    using (var context = mask.Open())
                    {
                        context.BeginFigure(first, false, false);
                        if (mark.Points.Count == 1)
                            context.LineTo(first + new Vector(.1, .1), true, false);
                        else
                            context.PolyLineTo(mark.Points.GetRange(1, mark.Points.Count - 1), true, true);
                    }
                    var stroke = new Pen(Brushes.Black, Math.Max(8, mark.Thickness * 3))
                    {
                        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
                    };
                    var clip = mask.GetWidenedPathGeometry(stroke);
                    dc.PushClip(clip);
                    DrawRasterEffect(dc, mark, clip.Bounds);
                    dc.Pop();
                }
                else
                    DrawRasterEffect(dc, mark, rect);
                break;
            case Tool.Eraser when active == mark:
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(35, 47, 128, 247)), new Pen(new SolidColorBrush(Blue), 1)
                    { DashStyle = DashStyles.Dash }, rect);
                break;
        }
    }

    private void DrawRasterEffect(DrawingContext dc, Mark mark, Rect rect)
    {
        var bounds = ImageBounds;
        rect.Intersect(bounds);
        if (rect.IsEmpty || rect.Width < 2 || rect.Height < 2)
            return;
        double sx = frame.Image.PixelWidth / bounds.Width;
        double sy = frame.Image.PixelHeight / bounds.Height;
        var src = new Int32Rect((int)((rect.X - bounds.X) * sx), (int)((rect.Y - bounds.Y) * sy),
            Math.Max(1, (int)(rect.Width * sx)), Math.Max(1, (int)(rect.Height * sy)));
        BitmapSource crop = new CroppedBitmap(frame.Image, src);
        if (mark.Tool == Tool.Inpaint)
        {
            dc.DrawImage(FillFromEdges(src), rect);
            return;
        }
        if (mark.Tool == Tool.Magnifier)
        {
            var inner = new Int32Rect(src.X + src.Width / 4, src.Y + src.Height / 4,
                Math.Max(1, src.Width / 2), Math.Max(1, src.Height / 2));
            dc.PushClip(new EllipseGeometry(rect));
            dc.DrawImage(new CroppedBitmap(frame.Image, inner), rect);
            dc.Pop();
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(mark.Color), 2), new EllipseGeometry(rect));
            return;
        }
        double factor = mark.Tool == Tool.Mosaic
            ? Math.Max(10, mark.Thickness * 4) * Math.Max(sx, sy)
            : Math.Max(2, mark.Thickness);
        var reduced = new TransformedBitmap(crop, new ScaleTransform(
            Math.Max(1, src.Width / factor) / src.Width, Math.Max(1, src.Height / factor) / src.Height));
        if (mark.Tool == Tool.Mosaic)
        {
            // Expand each sample explicitly. WPF can smooth scaled images again during export.
            var samples = new FormatConvertedBitmap(reduced, PixelFormats.Pbgra32, null, 0);
            int columns = samples.PixelWidth, rows = samples.PixelHeight;
            var colors = new int[columns * rows];
            samples.CopyPixels(colors, columns * 4, 0);
            var mosaic = new WriteableBitmap(src.Width, src.Height, 96 * sx, 96 * sy, PixelFormats.Pbgra32, null);
            int bandHeight = (src.Height + rows - 1) / rows;
            var band = new int[src.Width * bandHeight];
            for (int y = 0; y < rows; y++)
            {
                int top = y * src.Height / rows, height = (y + 1) * src.Height / rows - top;
                for (int x = 0; x < columns; x++)
                {
                    int left = x * src.Width / columns;
                    Array.Fill(band, colors[y * columns + x], left, (x + 1) * src.Width / columns - left);
                }
                for (int i = 1; i < height; i++)
                    Array.Copy(band, 0, band, i * src.Width, src.Width);
                mosaic.WritePixels(new Int32Rect(0, top, src.Width, height), band, src.Width * 4, 0);
            }
            mosaic.Freeze();
            dc.DrawImage(mosaic, rect);
        }
        else
            dc.DrawImage(reduced, rect);
    }

    private BitmapSource FillFromEdges(Int32Rect source)
    {
        int left = Math.Max(0, source.X - 1);
        int top = Math.Max(0, source.Y - 1);
        int right = Math.Min(frame.Image.PixelWidth - 1, source.X + source.Width);
        int bottom = Math.Min(frame.Image.PixelHeight - 1, source.Y + source.Height);
        var region = new CroppedBitmap(frame.Image, new Int32Rect(left, top, right - left + 1, bottom - top + 1));
        var converted = new FormatConvertedBitmap(region, PixelFormats.Bgra32, null, 0);
        int stride = converted.PixelWidth * 4;
        var edges = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(edges, stride, 0);
        var pixels = new byte[checked(source.Width * source.Height * 4)];
        for (int y = 0; y < source.Height; y++)
        {
            int sy = (y + source.Y - top) * stride;
            double topWeight = 1d / (y + 1);
            double bottomWeight = 1d / (source.Height - y);
            topWeight *= topWeight;
            bottomWeight *= bottomWeight;
            for (int x = 0; x < source.Width; x++)
            {
                int sx = (x + source.X - left) * 4;
                double leftWeight = 1d / (x + 1);
                double rightWeight = 1d / (source.Width - x);
                leftWeight *= leftWeight;
                rightWeight *= rightWeight;
                double sum = leftWeight + rightWeight + topWeight + bottomWeight;
                int to = (y * source.Width + x) * 4;
                for (int channel = 0; channel < 3; channel++)
                {
                    double value = edges[sy + channel] * leftWeight
                        + edges[sy + stride - 4 + channel] * rightWeight
                        + edges[sx + channel] * topWeight
                        + edges[edges.Length - stride + sx + channel] * bottomWeight;
                    pixels[to + channel] = (byte)Math.Round(value / sum);
                }
                pixels[to + 3] = 255;
            }
        }
        return BitmapSource.Create(source.Width, source.Height, 96, 96, PixelFormats.Bgra32, null, pixels, source.Width * 4);
    }

    private static void DrawStroke(DrawingContext dc, Pen pen, List<Point> points)
    {
        var figure = new StreamGeometry();
        using (var shape = figure.Open())
        {
            shape.BeginFigure(points[0], false, false);
            if (points.Count == 1)
                shape.LineTo(points[0] + new Vector(0.1, 0.1), true, false);
            else
                shape.PolyLineTo(points.GetRange(1, points.Count - 1), true, true);
        }
        pen.StartLineCap = pen.EndLineCap = PenLineCap.Round;
        dc.DrawGeometry(null, pen, figure);
    }

    /// <summary>箭头尺长：细线别用 3px 的小尖，粗线也别长成一把扇子。</summary>
    private static double ArrowHeadLength(Pen pen) => Math.Clamp(10 + pen.Thickness * 2.6, 11, 42);

    /// <summary>实心箭头要把杆子收在箭尖里面一点，不然线头会从尖上戳出来。</summary>
    private static void DrawArrowShaft(DrawingContext dc, Pen pen, Point start, Point end, ArrowStyle style)
    {
        if (style == ArrowStyle.Plain)
        {
            dc.DrawLine(pen, start, end);
            return;
        }
        var direction = end - start;
        double length = direction.Length;
        if (length < 1)
            return;
        double trim = style switch
        {
            ArrowStyle.Tapered => Math.Min(ArrowHeadLength(pen) * .45, length * .45),
            ArrowStyle.Filled or ArrowStyle.FilledBoth or ArrowStyle.Hollow =>
                Math.Min(ArrowHeadLength(pen) * .55, length * .45),
            _ => 0
        };
        direction.Normalize();
        dc.DrawLine(pen, style == ArrowStyle.FilledBoth ? start + direction * trim : start, end - direction * trim);
    }

    private static void DrawArrowEnds(DrawingContext dc, Pen pen, Point start, Point end, ArrowStyle style)
    {
        if (style == ArrowStyle.Plain)
            return;
        pen = new Pen(pen.Brush, pen.Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        ArrowHead(dc, pen, start, end, style);
        if (style is ArrowStyle.OpenBoth or ArrowStyle.FilledBoth or ArrowStyle.BarBoth)
            ArrowHead(dc, pen, end, start, style);
        else if (style == ArrowStyle.OpenBar)
            ArrowHead(dc, pen, end, start, ArrowStyle.BarBoth);
    }

    private static void ArrowHead(DrawingContext dc, Pen pen, Point from, Point to, ArrowStyle style)
    {
        var direction = to - from;
        if (direction.Length < 1)
            return;
        double length = Math.Min(style is ArrowStyle.FilledBoth or ArrowStyle.OpenBoth
            ? direction.Length / 2 : direction.Length, ArrowHeadLength(pen));
        direction.Normalize();
        // 标准箭头：底宽约为长的 0.9 倍，夹角看着才像一支箭而不是一个三角锥。
        var side = new Vector(-direction.Y, direction.X) * (length * .45);
        if (style == ArrowStyle.BarBoth)
        {
            dc.DrawLine(pen, to - side, to + side);
            return;
        }
        Point left = to - direction * length + side;
        Point right = to - direction * length - side;
        if (style is ArrowStyle.Filled or ArrowStyle.FilledBoth or ArrowStyle.Hollow or ArrowStyle.Tapered)
        {
            var triangle = new StreamGeometry();
            using (var context = triangle.Open())
            {
                context.BeginFigure(to, true, true);
                context.LineTo(left, true, false);
                if (style == ArrowStyle.Tapered)
                    context.LineTo(to - direction * length * .62, true, false);
                context.LineTo(right, true, false);
            }
            dc.DrawGeometry(style == ArrowStyle.Hollow ? Brushes.White : pen.Brush,
                style == ArrowStyle.Hollow ? new Pen(pen.Brush, Math.Max(1, pen.Thickness / 3)) : null, triangle);
            return;
        }
        dc.DrawLine(pen, to, left);
        dc.DrawLine(pen, to, right);
    }

    private static FormattedText Text(string value, Typeface face, double size, Brush brush) =>
        new(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, 1.0);
}
