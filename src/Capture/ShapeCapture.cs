using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kakapia;

internal sealed partial class CaptureWindow
{
    private enum ShapeMode { Multiple, Circle, Polygon, Polyline, Freehand }

    private void OpenShapeCapture(ShapeMode mode)
    {
        var picker = new ShapePicker(frame, mode) { Owner = this };
        if (picker.ShowDialog() == true) Close();
    }

    private sealed class ShapePicker : Window
    {
        private readonly DesktopFrame frame;
        private readonly ShapeMode mode;
        private readonly Preview preview;
        private readonly List<Geometry> areas = [];
        private readonly List<Point> points = [];
        private Point? origin;
        private Point pointer;

        internal ShapePicker(DesktopFrame frame, ShapeMode mode)
        {
            this.frame = frame;
            this.mode = mode;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            preview = new Preview(this) { Cursor = CaptureCursor.Cross };
            var root = new Grid();
            root.Children.Add(preview);
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8) };
            var info = new TextBlock
            {
                Text = mode switch
                {
                    ShapeMode.Multiple => "拖出多个选区，按顺序竖向合并",
                    ShapeMode.Circle => "拖动选择圆形范围",
                    ShapeMode.Polygon => "依次点击顶点，完成时自动闭合",
                    ShapeMode.Polyline => "依次点击折点，保留折线两侧的画面",
                    _ => "按住鼠标绘制轮廓，松开时闭合"
                },
                VerticalAlignment = VerticalAlignment.Center, Foreground = Ink, Margin = new Thickness(8)
            };
            bar.Children.Add(info);
            AddButton("标注  E", () => Finish(false, annotate: true));
            AddButton("复制  Enter", () => Finish(false));
            AddButton("另存  Ctrl+S", () => Finish(true));
            AddButton("撤回  Backspace", RemoveLast);
            AddButton("取消  Esc", Close);
            root.Children.Add(new Border
            {
                Child = bar, Background = Paper, BorderBrush = Hairline, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 8, 8, 18)
            });
            Content = root;
            SourceInitialized += (_, _) => SetWindowPos(new WindowInteropHelper(this).Handle, new IntPtr(-1),
                frame.Bounds.X, frame.Bounds.Y, frame.Bounds.Width, frame.Bounds.Height, 0x10);
            Loaded += (_, _) => SetWindowPos(new WindowInteropHelper(this).Handle, new IntPtr(-1),
                frame.Bounds.X, frame.Bounds.Y, frame.Bounds.Width, frame.Bounds.Height, 0x10);
            preview.MouseLeftButtonDown += (_, e) =>
            {
                pointer = e.GetPosition(preview);
                if (mode is ShapeMode.Polygon or ShapeMode.Polyline)
                {
                    if (e.ClickCount == 2) Finish(false);
                    else points.Add(pointer);
                }
                else
                {
                    origin = pointer;
                    points.Clear();
                    preview.CaptureMouse();
                }
                preview.InvalidateVisual();
            };
            preview.MouseMove += (_, e) =>
            {
                pointer = e.GetPosition(preview);
                if (origin != null && mode == ShapeMode.Freehand
                    && (points.Count == 0 || (points[^1] - pointer).Length >= 2))
                    points.Add(pointer);
                preview.InvalidateVisual();
            };
            preview.MouseLeftButtonUp += (_, e) =>
            {
                if (origin == null) return;
                pointer = e.GetPosition(preview);
                var shape = Pending(includePointer: true);
                if (shape != null && shape.Bounds.Width >= 3 && shape.Bounds.Height >= 3)
                {
                    if (mode != ShapeMode.Multiple) areas.Clear();
                    areas.Add(shape);
                }
                origin = null;
                points.Clear();
                preview.ReleaseMouseCapture();
                preview.InvalidateVisual();
            };
            preview.LostMouseCapture += (_, _) =>
            {
                if (origin == null) return;
                origin = null;
                points.Clear();
                preview.InvalidateVisual();
            };
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.E && Keyboard.Modifiers == ModifierKeys.None) Finish(false, annotate: true);
                else if (e.Key == Key.Enter) Finish(false);
                else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) Finish(true);
                else if (e.Key == Key.Back) RemoveLast();
                else if (e.Key == Key.Escape) Close();
                else return;
                e.Handled = true;
            };

            void AddButton(string label, Action action)
            {
                var button = new Button { Content = label, Style = Theme("CaptureButton"), MinHeight = 34, Margin = new Thickness(2) };
                button.Click += (_, _) => action();
                bar.Children.Add(button);
            }
        }

        private void RemoveLast()
        {
            if (points.Count > 0) points.RemoveAt(points.Count - 1);
            else if (areas.Count > 0) areas.RemoveAt(areas.Count - 1);
            preview.InvalidateVisual();
        }

        private Geometry? Pending(bool includePointer)
        {
            if (origin is Point start && mode is ShapeMode.Multiple or ShapeMode.Circle)
            {
                if (mode == ShapeMode.Multiple) return new RectangleGeometry(new Rect(start, pointer));
                double n = Math.Min(Math.Abs(pointer.X - start.X), Math.Abs(pointer.Y - start.Y));
                return new EllipseGeometry(new Rect(start, start + new Vector(Math.Sign(pointer.X - start.X) * n,
                    Math.Sign(pointer.Y - start.Y) * n)));
            }
            if (points.Count == 0 || mode == ShapeMode.Freehand && origin == null) return null;
            var vertices = mode == ShapeMode.Freehand && origin is Point first
                ? new[] { first }.Concat(points) : points.AsEnumerable();
            if (includePointer) vertices = vertices.Append(pointer);
            return BuildShapePath(vertices.ToArray(), mode);

        }

        private void Finish(bool save, bool annotate = false)
        {
            try
            {
                var shapes = areas.ToList();
                if (mode is ShapeMode.Polygon or ShapeMode.Polyline && Pending(includePointer: false) is Geometry drawn)
                    shapes.Add(drawn);
                if (shapes.Count == 0)
                {
                    MessageBox.Show(this, "请先画出截图区域。", "截图方式");
                    return;
                }
                var image = ComposeShapes(frame.Image, new Size(preview.ActualWidth, preview.ActualHeight), shapes);
                if (annotate)
                {
                    if (EditImageCopy(this, image, "选区标注.png"))
                        DialogResult = true;
                    return;
                }
                if (save)
                {
                    var dialog = ExportDialog("PNG 图片|*.png", "选区截图.png");
                    if (dialog.ShowDialog(this) != true) return;
                    WritePng(image, dialog.FileName);
                }
                else
                {
                    Clipboard.SetImage(image);
                    ClipboardHistory.Add(image, ((App)Application.Current).Settings);
                }
                DialogResult = true;
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "截图失败"); }
        }

        private sealed class Preview(ShapePicker owner) : FrameworkElement
        {
            protected override void OnRender(DrawingContext dc)
            {
                var box = new Rect(RenderSize);
                dc.DrawImage(owner.frame.Image, box);
                var shapes = new GeometryGroup { FillRule = FillRule.Nonzero };
                foreach (var area in owner.areas) shapes.Children.Add(area);
                if (owner.Pending(includePointer: true) is Geometry active) shapes.Children.Add(active);
                dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(135, 0, 0, 0)), null,
                    new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(box), shapes));
                dc.DrawGeometry(null, new Pen(Brushes.DodgerBlue, 2), shapes);
                if (owner.mode is ShapeMode.Polygon or ShapeMode.Polyline)
                    foreach (var point in owner.points)
                        dc.DrawEllipse(Brushes.DodgerBlue, new Pen(Brushes.White, 1), point, 3, 3);
            }
        }
    }

    private static Geometry? BuildShapePath(Point[] path, ShapeMode mode)
    {
        bool closed = mode != ShapeMode.Polyline;
        if (path.Length < (closed ? 3 : 2)) return null;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(path[0], closed, closed);
            context.PolyLineTo(path[1..], true, false);
        }
        return closed ? geometry : geometry.GetWidenedPathGeometry(new Pen(Brushes.Black, 24)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
        });
    }

    private static BitmapSource ComposeShapes(BitmapSource source, Size view, IReadOnlyList<Geometry> shapes)
    {
        var bounds = new Rect(view);
        var clips = shapes.Select(shape => (Shape: shape, Bounds: Rect.Intersect(shape.Bounds, bounds)))
            .Where(clip => !clip.Bounds.IsEmpty && clip.Bounds.Width > 0 && clip.Bounds.Height > 0).ToArray();
        if (clips.Length == 0) throw new InvalidOperationException("截图区域为空。");
        double sx = source.PixelWidth / view.Width, sy = source.PixelHeight / view.Height;
        var pixels = clips.Select(clip =>
        {
            var box = clip.Bounds;
            return new Int32Rect((int)Math.Floor(box.Left * sx), (int)Math.Floor(box.Top * sy),
                Math.Max(1, (int)Math.Ceiling(box.Right * sx) - (int)Math.Floor(box.Left * sx)),
                Math.Max(1, (int)Math.Ceiling(box.Bottom * sy) - (int)Math.Floor(box.Top * sy)));
        }).ToArray();
        int width = pixels.Max(box => box.Width), height = pixels.Sum(box => box.Height);
        if ((long)width * height > 70_000_000 || height > 32767)
            throw new InvalidOperationException("合并后的截图太大，请减少选区。");
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            int y = 0;
            for (int i = 0; i < clips.Length; i++)
            {
                var box = pixels[i];
                dc.PushTransform(new TranslateTransform(-box.X, y - box.Y));
                dc.PushTransform(new ScaleTransform(sx, sy));
                dc.PushClip(clips[i].Shape);
                dc.DrawImage(source, bounds);
                dc.Pop(); dc.Pop(); dc.Pop();
                y += box.Height;
            }
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
