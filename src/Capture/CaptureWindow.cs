using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Kakapia;

internal sealed partial class CaptureWindow : Window
{
    private static readonly Color Blue = Color.FromRgb(47, 128, 247);
    private static readonly FontFamily Icons = new(new Uri("pack://application:,,,/"), IconGlyph.Family);
    private DesktopFrame frame;
    private WindowTargets? windowTargets;
    private Rect hoveredWindow = Rect.Empty;
    private bool draggedPastClick;
    private CaptureMode initialMode;
    private readonly Canvas canvas = new();
    private readonly Surface surface;
    private readonly StackPanel toolbar = new();
    private readonly WrapPanel main = new() { Orientation = Orientation.Horizontal };
    private readonly StackPanel parameters = new() { Orientation = Orientation.Horizontal };
    private readonly Image desktopImage = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Dictionary<Tool, Button> toolButtons = [];
    private readonly List<Mark> marks = [];
    private const int HistoryLimit = 40;
    private readonly Stack<Mark[]> history = [];
    private readonly Stack<Mark[]> redoStack = [];
    private Rect selection = Rect.Empty;
    private Rect oldSelection;
    private Point origin;
    private Point pointer;
    private bool dragging;
    private bool moving;
    private bool selecting;
    private int handle = -1;
    private Mark? active;
    private Mark? selectedMark;
    private bool draggingMark;
    private Point markGrab;
    private List<Point>? markStartPoints;
    private Mark[]? markDragSnapshot;
    private int markHandle = -1;
    private Rect markOldBounds;
    private double markStartFont;
    private string? toast;
    private string? busy;
    private TextBox? inlineEditor;
    private Border? inlineFrame;
    private Mark? inlineDraft;
    /// <summary>图片翻译的覆盖层：画在选区原位，导出时也带上。</summary>
    private BitmapSource? translatedOverlay;
    private string? translatedOverlayStatus;
    private int inlineIndex = -1;
    private Tool tool;
    private Color color = Color.FromRgb(211, 70, 43);
    private double thickness = 4;
    private double rounding;
    private double border;
    private double shadow;
    private double markRounding;
    private double ratio;

    private bool filled;
    private bool bold;
    private bool italic;
    private ArrowStyle arrowStyle = ArrowStyle.Filled;
    private bool maskBrush = true;
    private bool eraseBrush = true;
    private double fontSize = 30;
    private string font = "宋体";
    private DashStyle dash = DashStyles.Solid;
    private Point? manualToolbarPosition;
    private bool toolbarBuilt;
    private bool pointerMoved;
    private Func<BitmapSource, bool>? saveEditedCopy;
    private bool editorOutputCommitted;

    private const double PinToolbarSpace = 146;
    private readonly Action<BitmapSource>? applyPin;

    internal CaptureWindow(DesktopFrame frame, CaptureMode mode = CaptureMode.Standard,
        Action<BitmapSource>? applyPin = null, WindowTargets? targets = null)
    {
        this.frame = frame;
        this.applyPin = applyPin;
        if (applyPin == null && mode != CaptureMode.FullTranslation)
        {
            var preferences = ((App)Application.Current).Settings;
            zoomPointer = preferences.CaptureLens;
            if (preferences.WindowRecognition) windowTargets = targets ?? WindowTargets.Read(frame.Bounds);
        }
        initialMode = mode;
        Closed += (_, _) =>
        {
            desktopImage.Source = null;
            windowTargets = null;
            if (ContinuesInMediaWindow)
            {
                // Floating media controls reuse the annotation toolbar, not the captured desktop.
                frame = new DesktopFrame(frame.Bounds, BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr32, null, new byte[4], 4));
                translatedOverlay = null;
                history.Clear();
                redoStack.Clear();
                marks.Clear();
                selectedMark = active = null;
            }
            ResultWindows.ScheduleCleanup();
        };
        Title = applyPin == null ? "kakapia · 截图" : "kakapia · 编辑贴图";
        surface = new Surface(this);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        AllowsTransparency = applyPin != null;
        Background = applyPin == null ? Brushes.Black : Brushes.Transparent;
        Content = canvas;
        surface.Cursor = Cursors.SizeNWSE;
        if (applyPin == null)
        {
            desktopImage.Source = frame.Image;
            canvas.Children.Add(desktopImage);
        }
        canvas.Children.Add(surface);
        // 工具栏要建几十个按钮，推迟到第一次框选后再建，按键到出图之间少掉这段耗时。
        toolbar.Visibility = Visibility.Collapsed;
        canvas.Children.Add(toolbar);
        SourceInitialized += (_, _) =>
        {
            if (applyPin != null) return;
            var bounds = frame.Bounds;
            SetWindowPos(new WindowInteropHelper(this).Handle, new IntPtr(-1),
                bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x0010);
        };
        Loaded += (_, _) =>
        {
            if (applyPin != null)
            {
                SelectTool(Tool.Pen);
                return;
            }
            var bounds = frame.Bounds;
            var scale = VisualTreeHelper.GetDpi(this);
            Width = bounds.Width / scale.DpiScaleX;
            Height = bounds.Height / scale.DpiScaleY;
            SetWindowPos(new WindowInteropHelper(this).Handle, new IntPtr(-1),
                bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x0040);
            Activate();
            Focus();
            if (mode == CaptureMode.FullTranslation)
            {
                selection = new Rect(0, 0, ActualWidth, ActualHeight);
                RecognizeImage(frame.Image, "全屏翻译");
            }
        };
        SizeChanged += (_, _) =>
        {
            surface.Width = ActualWidth;
            surface.Height = ActualHeight;
            desktopImage.Width = ActualWidth;
            desktopImage.Height = ActualHeight;
            if (applyPin != null) LayoutPinImage();
            Refresh();
        };
        surface.MouseLeftButtonDown += OnPress;
        surface.MouseMove += OnMove;
        surface.MouseLeave += (_, _) =>
        {
            if (dragging || !selection.IsEmpty)
                return;
            hoveredWindow = Rect.Empty;
            pointerMoved = false;
            surface.InvalidateVisual();
        };
        surface.MouseLeftButtonUp += OnRelease;
        PreviewKeyDown += OnKey;
    }

    private enum Tool { None, Rectangle, Ellipse, Pen, Highlight, Arrow, Line, Magnifier, Text, Watermark, Number, Mosaic, Blur, Inpaint, Eraser, Spotlight, CutStrip }
    private enum ArrowStyle { Open, OpenBoth, Filled, FilledBoth, Hollow, Tapered, BarBoth, Plain, OpenBar }
    private sealed record Mark(Tool Tool, List<Point> Points, Color Color, double Thickness,
        DashStyle Dash, bool Filled, double Radius, string Text, Typeface Typeface, double FontSize, ArrowStyle ArrowStyle, bool BrushMask);

    private bool pickingColor;

    private void BeginColorPick()
    {
        pickingColor = !pickingColor;
        surface.Cursor = pickingColor ? Cursors.Cross : HoverCursor(pointer);
        if (pickingColor)
            Toast("点击截图像素取色 · Esc 取消", closeCapture: false);
    }

    internal static string ReadColorHex(BitmapSource image, int x, int y)
    {
        var pixel = new CroppedBitmap(image, new Int32Rect(x, y, 1, 1));
        var rgb = new FormatConvertedBitmap(pixel, PixelFormats.Bgr24, null, 0);
        var bytes = new byte[3];
        rgb.CopyPixels(bytes, 3, 0);
        return $"#{bytes[2]:X2}{bytes[1]:X2}{bytes[0]:X2}";
    }

    private void OnPress(object sender, MouseButtonEventArgs e)
    {
        if (initialMode == CaptureMode.FullTranslation) return;
        origin = pointer = e.GetPosition(surface);
        if (measuring)
        {
            MeasureClick(pointer);
            e.Handled=true;
            return;
        }
        pointerMoved = true;
        if (pickingColor)
        {
            pickingColor = false;
            surface.Cursor = HoverCursor(pointer);
            e.Handled = true;
            int x = Math.Clamp((int)(pointer.X * frame.Image.PixelWidth / ActualWidth), 0, frame.Image.PixelWidth - 1);
            int y = Math.Clamp((int)(pointer.Y * frame.Image.PixelHeight / ActualHeight), 0, frame.Image.PixelHeight - 1);
            Run(() =>
            {
                string hex = ReadColorHex(frame.Image, x, y);
                Clipboard.SetText(hex);
                Toast($"已复制  {hex}", closeCapture: false);
            });
            return;
        }
        // 命中优先级：选中标注的手柄 > 选中标注本体 > 画新标注。
        // 放在 tool 判断之外，这样不管当前点着哪个工具，点已有标注都能拖动/缩放。
        if (!selection.IsEmpty && tool != Tool.Eraser)
        {
            if (selectedMark != null && marks.Contains(selectedMark))
            {
                int grabbed = MarkHandleAt(selectedMark, origin);
                if (grabbed >= 0)
                {
                    BeginMarkResize(selectedMark, grabbed);
                    surface.CaptureMouse();
                    Refresh();
                    return;
                }
            }
            var hit = HitTest(origin);
            if (e.ClickCount == 2 && hit is { Tool: Tool.Text or Tool.Watermark })
            {
                EditText(hit);
                return;
            }
            if (hit != null)
            {
                BeginMarkDrag(hit, origin);
                surface.CaptureMouse();
                Refresh();
                return;
            }
            if (selectedMark != null)
            {
                selectedMark = null;
                if (tool == Tool.None) BuildParameters();
                Refresh();
            }
        }
        if (applyPin != null && (!selection.Contains(origin) || tool == Tool.None))
            return;
        handle = applyPin != null ? -1 : Array.FindIndex(Handles(), point => (point - origin).Length <= 9);
        selecting = handle < 0 && (selection.IsEmpty || !selection.Contains(origin));
        moving = handle < 0 && !selecting && tool == Tool.None;
        oldSelection = selection;
        draggedPastClick = false;
        dragging = true;
        surface.CaptureMouse();
        if (selecting)
        {
            selection = new Rect(origin, origin);
            manualToolbarPosition = null;
        }
        else if (handle < 0 && !moving)
        {
            if (tool == Tool.Eraser && eraseBrush)
            {
                Remember();
                Erase(origin);
            }
            else
                active = NewMark(origin);
        }
        Refresh();
    }

    private Cursor HoverCursor(Point point)
    {
        if (!selection.IsEmpty && selectedMark != null && marks.Contains(selectedMark))
        {
            int grabbed = MarkHandleAt(selectedMark, point);
            if (grabbed >= 0)
                return scaled(grabbed);
        }
        if (!selection.IsEmpty && HitTest(point) != null)
            return Cursors.SizeAll;
        // 框选阶段用自绘准星：白芯 + 黑描边，中心留空，能看清指针压住的那个像素。
        return CaptureCursor.Cross;

        static Cursor scaled(int index) => index switch
        {
            100 or 101 => Cursors.SizeAll,
            0 or 4 => Cursors.SizeNWSE,
            2 or 6 => Cursors.SizeNESW,
            1 or 5 => Cursors.SizeNS,
            _ => Cursors.SizeWE
        };
    }

    private Rect WindowAt(Point point)
    {
        if (windowTargets is null || ActualWidth <= 0 || ActualHeight <= 0)
            return Rect.Empty;

        var desktop = frame.Bounds;
        double scaleX = ActualWidth / desktop.Width;
        double scaleY = ActualHeight / desktop.Height;
        var rect = windowTargets.Find(
            desktop.Left + (int)Math.Floor(point.X / scaleX),
            desktop.Top + (int)Math.Floor(point.Y / scaleY));
        return rect.IsEmpty ? Rect.Empty : new Rect(
            (rect.Left - desktop.Left) * scaleX, (rect.Top - desktop.Top) * scaleY,
            rect.Width * scaleX, rect.Height * scaleY);
    }

    private bool PastClickThreshold(Point point) =>
        Math.Abs(point.X - origin.X) >= SystemParameters.MinimumHorizontalDragDistance
        || Math.Abs(point.Y - origin.Y) >= SystemParameters.MinimumVerticalDragDistance;

    private Rect ResolveInitialSelection(Point end)
    {
        if (!draggedPastClick && !PastClickThreshold(end))
        {
            Rect window = WindowAt(origin);
            if (!window.IsEmpty)
                return window;
        }

        return Constrain(origin, end);
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        pointer = Clamp(e.GetPosition(surface));
        if (zoomPointer || measuring || translatedOverlay!=null) surface.InvalidateVisual();
        pointerMoved = true;
        if (!dragging)
        {
            surface.Cursor = pickingColor ? Cursors.Cross : HoverCursor(pointer);
            if (selection.IsEmpty && windowTargets != null)
            {
                var candidate = WindowAt(pointer);
                if (candidate != hoveredWindow || candidate.IsEmpty)
                {
                    hoveredWindow = candidate;
                    surface.InvalidateVisual();
                }
            }
            return;
        }
        if (draggingMark)
        {
            DragMarkTo(pointer);
            surface.InvalidateVisual();
            return;
        }
        if (markHandle >= 0)
        {
            ResizeMarkTo(pointer);
            surface.InvalidateVisual();
            return;
        }
        if (selecting)
        {
            draggedPastClick |= PastClickThreshold(pointer);
            selection = Constrain(origin, pointer);
            surface.Cursor = CaptureCursor.Cross;
        }
        else if (handle >= 0)
            ResizeSelection(pointer);
        else if (moving)
        {
            var delta = pointer - origin;
            selection = new Rect(
                Math.Clamp(oldSelection.X + delta.X, 0, Math.Max(0, ActualWidth - oldSelection.Width)),
                Math.Clamp(oldSelection.Y + delta.Y, 0, Math.Max(0, ActualHeight - oldSelection.Height)),
                oldSelection.Width, oldSelection.Height);
        }
        else if (active != null)
        {
            if (active.Tool is Tool.Pen or Tool.Highlight or Tool.Line || active.BrushMask)
                active.Points.Add(pointer);
            else if (active.Points.Count == 1)
                active.Points.Add(pointer);
            else
                active.Points[1] = pointer;
        }
        else if (tool == Tool.Eraser)
            Erase(pointer);
        surface.InvalidateVisual();
    }

    private void OnRelease(object sender, MouseButtonEventArgs e)
    {
        if (initialMode == CaptureMode.FullTranslation) return;
        if (markHandle >= 0)
        {
            FinishMarkResize();
            return;
        }
        if (draggingMark)
        {
            FinishMarkDrag();
            return;
        }
        if (!dragging)
            return;
        dragging = false;
        surface.ReleaseMouseCapture();
        if (selecting && oldSelection.IsEmpty)
        {
            pointer = Clamp(e.GetPosition(surface));
        if (zoomPointer || measuring || translatedOverlay!=null) surface.InvalidateVisual();
            selection = ResolveInitialSelection(pointer);
            hoveredWindow = selection.IsEmpty ? WindowAt(pointer) : Rect.Empty;
        }
        surface.Cursor = HoverCursor(pointer);
        if (selection.IsEmpty || selection.Width < 3 || selection.Height < 3)
            selection = oldSelection;
        if (active != null)
        {
            Mark mark = active;
            active = null;
            if (mark.Tool == Tool.CutStrip)
            {
                Run(() => ApplyCutStrip(mark));
                Refresh();
                return;
            }
            if (mark.Tool == Tool.Eraser)
            {
                Remember();
                EraseArea(Bounds(mark.Points));
                Refresh();
                return;
            }
            if (mark.Tool is Tool.Text or Tool.Watermark)
            {
                BeginInlineText(mark, -1);
                Refresh();
                return;
            }
            Remember();
            marks.Add(mark);
        }
        Refresh();
        StartSelectedMode();
    }

    private void StartSelectedMode()
    {
        if (selection.IsEmpty || initialMode is CaptureMode.Standard or CaptureMode.FullTranslation)
            return;
        var mode = initialMode;
        initialMode = CaptureMode.Standard;
        Dispatcher.BeginInvoke(() => Run(() =>
        {
            if (mode == CaptureMode.Scroll) StartLongCapture();
            else if (mode == CaptureMode.Recording) StartRecording();
            else Recognize("文字识别");
        }));
    }

    private Mark NewMark(Point point) => new(tool, [point], color, thickness, dash, filled, markRounding,
        tool == Tool.Number ? (marks.Count(mark => mark.Tool == Tool.Number) + 1).ToString(CultureInfo.InvariantCulture) : "",
        new Typeface(new FontFamily(font), italic ? FontStyles.Italic : FontStyles.Normal,
            bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal), fontSize, arrowStyle, maskBrush && tool is (Tool.Mosaic or Tool.Blur or Tool.Inpaint));

    private void Remember() => PushHistory(Snapshot());

    private Mark[] Snapshot() => marks.Select(mark => mark with { Points = [.. mark.Points] }).ToArray();

    private void PushHistory(Mark[] snapshot)
    {
        history.Push(snapshot);
        redoStack.Clear();
        // 撤销栈封顶：每一帧都是标注的完整快照，画笔一长串时很占内存。
        if (history.Count <= HistoryLimit)
            return;
        var keep = history.Take(HistoryLimit).ToArray();
        history.Clear();
        for (int index = keep.Length - 1; index >= 0; index--)
            history.Push(keep[index]);
    }

    private void Undo()
    {
        if (!history.TryPop(out var snapshot))
            return;
        redoStack.Push(Snapshot());
        marks.Clear();
        marks.AddRange(snapshot);
        selectedMark = null;
        Refresh();
    }

    private void Redo()
    {
        if (!redoStack.TryPop(out var snapshot))
            return;
        history.Push(Snapshot());
        marks.Clear();
        marks.AddRange(snapshot);
        selectedMark = null;
        Refresh();
    }

    private void DeleteSelected()
    {
        if (selectedMark == null || !marks.Contains(selectedMark))
            return;
        Remember();
        marks.Remove(selectedMark);
        selectedMark = null;
        Refresh();
    }

    private void ClearMarks()
    {
        if (marks.Count == 0)
            return;
        Remember();
        marks.Clear();
        selectedMark = null;
        Refresh();
    }

    private void EditText(Mark mark)
    {
        int index = marks.IndexOf(mark);
        if (index < 0)
            return;
        BeginInlineText(mark, index);
    }

    private void BeginInlineText(Mark draft, int editIndex)
    {
        CancelInlineText();
        var box = new TextBox
        {
            Text = editIndex >= 0 ? draft.Text : "",
            MinWidth = 150,
            FontFamily = draft.Typeface.FontFamily,
            FontWeight = draft.Typeface.Weight,
            FontStyle = draft.Typeface.Style,
            FontSize = Math.Max(12, draft.FontSize),
            Foreground = new SolidColorBrush(draft.Tool == Tool.Watermark
                ? Color.FromArgb(160, draft.Color.R, draft.Color.G, draft.Color.B) : draft.Color),
            CaretBrush = new SolidColorBrush(draft.Color),
            Background = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(3, 1, 3, 1),
            AcceptsReturn = false,
            SelectionBrush = new SolidColorBrush(Color.FromArgb(90, 47, 128, 247))
        };
        var frame = new Border
        {
            Child = box, BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Blue), CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.FromArgb(150, 12, 16, 24)),
            Padding = new Thickness(1)
        };
        double left = Math.Clamp(draft.Points[0].X - 3, 0, Math.Max(0, ActualWidth - 170));
        double top = Math.Clamp(draft.Points[0].Y - 2, 0, Math.Max(0, ActualHeight - 40));
        Canvas.SetLeft(frame, left);
        Canvas.SetTop(frame, top);
        canvas.Children.Add(frame);
        inlineEditor = box;
        inlineFrame = frame;
        inlineDraft = draft;
        inlineIndex = editIndex;
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { CancelInlineText(); e.Handled = true; }
            else if (e.Key == Key.Enter) { CommitInlineText(); e.Handled = true; }
        };
        bool focused = false;
        box.GotKeyboardFocus += (_, _) => focused = true;
        box.LostKeyboardFocus += (_, _) => { if (focused && ReferenceEquals(inlineEditor, box)) CommitInlineText(); };
        void Fit()
        {
            var measured = Text(box.Text.Length == 0 ? " " : box.Text, draft.Typeface, Math.Max(12, draft.FontSize), Brushes.Black);
            box.Width = Math.Clamp(measured.Width + 16, 150, Math.Max(160, ActualWidth - left - 20));
        }
        box.TextChanged += (_, _) => Fit();
        Fit();
        box.Focus();
        Keyboard.Focus(box);
        box.CaretIndex = box.Text.Length;
        surface.InvalidateVisual();
    }

    private void CommitInlineText()
    {
        if (inlineEditor == null || inlineDraft == null)
            return;
        var box = inlineEditor;
        int index = inlineIndex;
        var draft = inlineDraft;
        inlineEditor = null;
        inlineDraft = null;
        inlineIndex = -1;
        if (inlineFrame != null)
            canvas.Children.Remove(inlineFrame);
        inlineFrame = null;
        string text = box.Text.Trim();
        if (text.Length == 0)
        {
            selectedMark = null;
            Refresh();
            return;
        }
        if (index >= 0 && index < marks.Count)
        {
            Remember();
            marks[index] = draft with { Text = text };
            selectedMark = marks[index];
        }
        else
        {
            Remember();
            selectedMark = draft with { Text = text };
            marks.Add(selectedMark);
        }
        Refresh();
    }

    /// <summary>选中文字标注时把它的字体/字号/加粗/斜体/颜色读回工具栏，属性栏显示的就是当前值。</summary>
    private void SyncTextStyle(Mark mark)
    {
        if (mark.Tool is not (Tool.Text or Tool.Watermark))
            return;
        font = mark.Typeface.FontFamily.Source;
        fontSize = mark.FontSize;
        bold = mark.Typeface.Weight == FontWeights.Bold;
        italic = mark.Typeface.Style == FontStyles.Italic;
        color = mark.Color;
        BuildParameters();
    }

    /// <summary>把工具栏当前的字体/字号/加粗/斜体/颜色套到选中的文字标注上。</summary>
    private void ApplyTextStyle()
    {
        if (selectedMark is not { Tool: Tool.Text or Tool.Watermark } target)
            return;
        int index = marks.IndexOf(target);
        if (index < 0)
            return;
        Remember();
        var updated = target with
        {
            Typeface = new Typeface(new FontFamily(font),
                italic ? FontStyles.Italic : FontStyles.Normal,
                bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
            FontSize = fontSize,
            Color = color
        };
        marks[index] = updated;
        selectedMark = updated;
        Refresh();
    }
    private static bool CanRecolor(Mark? mark) => mark?.Tool is Tool.Rectangle or Tool.Ellipse
        or Tool.Pen or Tool.Highlight or Tool.Arrow or Tool.Line or Tool.Text or Tool.Watermark
        or Tool.Number or Tool.Magnifier;

    private void ApplySelectedColor()
    {
        if (selectedMark is not { } target || !CanRecolor(target) || target.Color == color) return;
        int index = marks.IndexOf(target);
        if (index < 0) return;
        Remember();
        marks[index] = selectedMark = target with { Color = color };
    }

    private void CancelInlineText()    {
        if (inlineEditor == null)
            return;
        inlineEditor = null;
        inlineDraft = null;
        inlineIndex = -1;
        if (inlineFrame != null)
            canvas.Children.Remove(inlineFrame);
        inlineFrame = null;
        Refresh();
    }

    private Mark? HitTest(Point point)
    {
        for (int index = marks.Count - 1; index >= 0; index--)
        {
            var mark = marks[index];
            if (mark.Tool == Tool.Eraser)
                continue;
            if (HitMark(mark, point))
                return mark;
        }
        return null;
    }

    private bool HitMark(Mark mark, Point point)
    {
        var bounds = MarkBounds(mark);
        if (!bounds.Contains(point))
            return false;
        if (tool != Tool.None && !mark.Filled && mark.Tool is Tool.Rectangle or Tool.Ellipse)
        {
            var r = Bounds(mark.Points);
            Geometry outline = mark.Tool == Tool.Rectangle
                ? new RectangleGeometry(r, mark.Radius, mark.Radius)
                : new EllipseGeometry(r);
            return outline.StrokeContains(new Pen(Brushes.Black, mark.Thickness + 8), point);
        }
        if (mark.Tool is Tool.Pen or Tool.Line or Tool.Arrow or Tool.Highlight)
        {
            double limit = Math.Max(9, mark.Thickness + 5);
            if (mark.Points.Count == 1)
                return (point - mark.Points[0]).Length <= limit;
            for (int index = 1; index < mark.Points.Count; index++)
                if (SegmentDistance(point, mark.Points[index - 1], mark.Points[index]) <= limit)
                    return true;
            return false;
        }
        return true;
    }

    private Rect MarkBounds(Mark mark)
    {
        if (mark.Tool is Tool.Text or Tool.Watermark)
        {
            var text = Text(mark.Text.Length == 0 ? " " : mark.Text, mark.Typeface, mark.FontSize, Brushes.Black);
            // 外扩几像素：文字框紧贴字形，点偏一两像素就落空，变成又新建一个文字框。
            var box = new Rect(mark.Points[0], new Size(Math.Max(12, text.Width), Math.Max(12, text.Height)));
            box.Inflate(6, 4);
            return box;
        }
        if (mark.Tool == Tool.Number)
        {
            double radius = Math.Max(11, mark.FontSize * .52);
            return new Rect(mark.Points[0].X - radius, mark.Points[0].Y - radius, radius * 2, radius * 2);
        }
        var rect = Bounds(mark.Points);
        double padding = Math.Max(3, mark.Thickness / 2);
        rect.Inflate(padding, padding);
        return rect;
    }

    private static double SegmentDistance(Point point, Point start, Point end)
    {
        var direction = end - start;
        double length = direction.LengthSquared;
        if (length < .01)
            return (point - start).Length;
        double ratio = Math.Clamp(((point - start) * direction) / length, 0, 1);
        return (point - (start + direction * ratio)).Length;
    }

    private void BeginMarkDrag(Mark mark, Point at)
    {
        selectedMark = mark;
        markStartFont = mark.FontSize;
        if (mark.Tool is Tool.Text or Tool.Watermark)
            SyncTextStyle(mark);
        else if (CanRecolor(mark))
        {
            color = mark.Color;
            BuildParameters();
        }
        dragging = true;
        draggingMark = true;
        markHandle = -1;
        markGrab = at;
        markStartPoints = [.. mark.Points];
        markDragSnapshot = Snapshot();
        surface.Cursor = Cursors.SizeAll;
    }

    /// <summary>选中标注的把手：箭头/折线给两个端点，其余给包围盒八个方向。</summary>
    private Point[] MarkHandlesFor(Mark mark)
    {
        if (mark.Tool is Tool.Arrow or Tool.Line && mark.Points.Count >= 2)
            return [mark.Points[0], mark.Points[^1]];
        return FrameHandles(MarkFrame(mark));
    }

    private static Point[] FrameHandles(Rect frame) =>
    [
        frame.TopLeft, new Point(frame.Left + frame.Width / 2, frame.Top), frame.TopRight,
        new Point(frame.Right, frame.Top + frame.Height / 2), frame.BottomRight,
        new Point(frame.Left + frame.Width / 2, frame.Bottom), frame.BottomLeft,
        new Point(frame.Left, frame.Top + frame.Height / 2)
    ];

    private static Rect MarkFrame(Mark mark)
    {
        var frame = Bounds(mark.Points);
        return frame;
    }

    private int MarkHandleAt(Mark mark, Point point)
    {
        var frame = MarkFrame(mark);
        frame.Inflate(6, 6);
        if (mark.Tool is Tool.Arrow or Tool.Line && mark.Points.Count >= 2)
        {
            var ends = MarkHandlesFor(mark);
            if ((point - ends[0]).Length <= 10)
                return 100;
            if ((point - ends[1]).Length <= 10)
                return 101;
            return -1;
        }
        var handles = FrameHandles(frame);
        for (int index = 0; index < handles.Length; index++)
            if ((point - handles[index]).Length <= 9)
                return index;
        return -1;
    }

    private void BeginMarkResize(Mark mark, int grabbed)
    {
        selectedMark = mark;
        markHandle = grabbed;
        dragging = true;
        draggingMark = false;
        markGrab = pointer;
        markOldBounds = MarkBounds(mark);
        markStartFont = mark.FontSize;
        markStartPoints = [.. mark.Points];
        markDragSnapshot = Snapshot();
    }

    private void ResizeMarkTo(Point point)
    {
        if (selectedMark == null || markStartPoints == null)
            return;
        var mark = selectedMark;
        if (markHandle == 100)
        {
            mark.Points[0] = point;
            return;
        }
        if (markHandle == 101)
        {
            mark.Points[^1] = point;
            return;
        }
        var from = markOldBounds;
        double left = from.Left, top = from.Top, right = from.Right, bottom = from.Bottom;
        switch (markHandle)
        {
            case 0: left = point.X; top = point.Y; break;
            case 1: top = point.Y; break;
            case 2: right = point.X; top = point.Y; break;
            case 3: right = point.X; break;
            case 4: right = point.X; bottom = point.Y; break;
            case 5: bottom = point.Y; break;
            case 6: left = point.X; bottom = point.Y; break;
            case 7: left = point.X; break;
        }
        if (right - left < 6)
            right = left + 6;
        if (bottom - top < 6)
            bottom = top + 6;
        var to = new Rect(new Point(left, top), new Point(right, bottom));
        double scaleX = from.Width > .01 ? to.Width / from.Width : 1;
        double scaleY = from.Height > .01 ? to.Height / from.Height : 1;
        if (mark.Tool is Tool.Text or Tool.Watermark or Tool.Number)
        {
            // 文字和序号按高度比例改字号，宽度由字体决定，不能硬拉。
            double size = Math.Clamp(markStartFont * scaleY, 8, 240);
            var anchor = new Point(
                to.Left + (markStartPoints[0].X - from.Left) * scaleX,
                to.Top + (markStartPoints[0].Y - from.Top) * scaleY);
            int at = marks.IndexOf(mark);
            if (at < 0)
                return;
            var updated = mark with { FontSize = size };
            updated.Points[0] = anchor;
            marks[at] = updated;
            selectedMark = updated;
            return;
        }
        var points = mark.Points;
        for (int index = 0; index < points.Count && index < markStartPoints.Count; index++)
        {
            var source = markStartPoints[index];
            points[index] = new Point(
                to.Left + (source.X - from.Left) * scaleX,
                to.Top + (source.Y - from.Top) * scaleY);
        }
    }

    private void FinishMarkResize()
    {
        markHandle = -1;
        dragging = false;
        surface.ReleaseMouseCapture();
        if (markDragSnapshot != null && markStartPoints != null && selectedMark != null &&
            (!markStartPoints.SequenceEqual(selectedMark.Points) ||
             Math.Abs(selectedMark.FontSize - markStartFont) > .01))
            PushHistory(markDragSnapshot);
        markDragSnapshot = null;
        markStartPoints = null;
        Refresh();
    }

    private void DragMarkTo(Point point)
    {
        if (selectedMark == null || markStartPoints == null)
            return;
        var delta = point - markGrab;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            var r = MarkBounds(selectedMark with { Points = [..markStartPoints] });
            var targets = marks.Where(m => !ReferenceEquals(m,selectedMark)).Select(MarkBounds).Append(selection).ToArray();
            static double Snap(double n, double width, double move, IEnumerable<double> guides)
            {
                double best=6;
                foreach(var g in guides)
                    foreach(var offset in new[]{0,width/2,width})
                        if(Math.Abs(g-n-offset-move)<Math.Abs(best))best=g-n-offset-move;
                return move+(Math.Abs(best)<6?best:0);
            }
            delta.X=Snap(r.Left,r.Width,delta.X,targets.SelectMany(t=>new[]{t.Left,t.Right,t.Left+t.Width/2}));
            delta.Y=Snap(r.Top,r.Height,delta.Y,targets.SelectMany(t=>new[]{t.Top,t.Bottom,t.Top+t.Height/2}));
        }
        var points = selectedMark.Points;
        for (int index = 0; index < points.Count && index < markStartPoints.Count; index++)
            points[index] = markStartPoints[index] + delta;
    }

    private void NudgeSelected(Vector delta)
    {
        if (selectedMark == null)
            return;
        Remember();
        var points = selectedMark.Points;
        for (int index = 0; index < points.Count; index++)
            points[index] += delta;
        Refresh();
    }

    private void FinishMarkDrag()
    {
        draggingMark = false;
        dragging = false;
        surface.ReleaseMouseCapture();
        if (markDragSnapshot != null && markStartPoints != null && selectedMark != null &&
            !markStartPoints.SequenceEqual(selectedMark.Points))
            PushHistory(markDragSnapshot);
        markDragSnapshot = null;
        markStartPoints = null;
        Refresh();
    }

    private void Erase(Point point)
    {
        double radius = Math.Max(3, thickness / 2);
        EraseArea(new Rect(point.X - radius, point.Y - radius, radius * 2, radius * 2));
    }

    private void EraseArea(Rect area)
    {
        marks.RemoveAll(mark =>
        {
            Rect target = Bounds(mark.Points);
            double padding = Math.Max(2, mark.Thickness / 2);
            target.Inflate(padding, padding);
            if (mark.Tool is Tool.Text or Tool.Watermark)
            {
                var text = Text(mark.Text, mark.Typeface, mark.FontSize, Brushes.Black);
                target.Union(new Rect(mark.Points[0], new Size(text.Width, text.Height)));
            }
            return target.IntersectsWith(area);
        });
    }

    private Rect Constrain(Point start, Point end)
    {
        if (ratio <= 0)
            return new Rect(start, end);
        var delta = end - start;
        double width = Math.Min(Math.Abs(delta.X), Math.Abs(delta.Y) * ratio);
        return new Rect(start, new Point(start.X + Math.Sign(delta.X) * width,
            start.Y + Math.Sign(delta.Y) * width / ratio));
    }

    private void ResizeSelection(Point point)
    {
        if (handle is 0 or 2 or 4 or 6)
        {
            var opposite = new[] { oldSelection.BottomRight, oldSelection.BottomLeft, oldSelection.TopLeft, oldSelection.TopRight };
            selection = Constrain(opposite[handle / 2], point);
            return;
        }
        selection = handle switch
        {
            1 => new Rect(new Point(oldSelection.Left, point.Y), oldSelection.BottomRight),
            3 => new Rect(oldSelection.TopLeft, new Point(point.X, oldSelection.Bottom)),
            5 => new Rect(oldSelection.TopLeft, new Point(oldSelection.Right, point.Y)),
            _ => new Rect(new Point(point.X, oldSelection.Top), oldSelection.BottomRight)
        };
    }

    private Point Clamp(Point point) =>
        new(Math.Clamp(point.X, 0, ActualWidth), Math.Clamp(point.Y, 0, ActualHeight));

    private readonly Point[] selectionHandles = new Point[8];
    private Point[] Handles()
    {
        if (selection.IsEmpty)
            return [];
        double x = selection.Left + selection.Width / 2;
        double y = selection.Top + selection.Height / 2;
        selectionHandles[0] = selection.TopLeft;
        selectionHandles[1] = new Point(x, selection.Top);
        selectionHandles[2] = selection.TopRight;
        selectionHandles[3] = new Point(selection.Right, y);
        selectionHandles[4] = selection.BottomRight;
        selectionHandles[5] = new Point(x, selection.Bottom);
        selectionHandles[6] = selection.BottomLeft;
        selectionHandles[7] = new Point(selection.Left, y);
        return selectionHandles;
    }

    private static Rect Bounds(List<Point> points)
    {
        var result = new Rect(points[0], points[0]);
        foreach (var point in points)
            result.Union(point);
        return result;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (initialMode == CaptureMode.FullTranslation)
        {
            if (e.Key == Key.Escape) Close();
            e.Handled = e.Key != Key.Tab && e.Key != Key.Enter && e.Key != Key.Space;
            return;
        }
        if (inlineEditor != null)
        {
            if (e.Key == Key.Escape) { CancelInlineText(); e.Handled = true; }
            else if (e.Key == Key.Enter) { CommitInlineText(); e.Handled = true; }
            return;
        }
        if (e.Key==Key.Z && Keyboard.Modifiers==ModifierKeys.None && applyPin==null)
        { zoomPointer=!zoomPointer;surface.InvalidateVisual(); e.Handled=true;return; }
        if(e.Key==Key.M && Keyboard.Modifiers==ModifierKeys.None) { ToggleMeasure();e.Handled=true;return; }
        if (e.Key == Key.Escape)
        {
            if(measuring){ToggleMeasure();e.Handled=true;return;}
            if (pickingColor)
            {
                pickingColor = false;
                toast = null;
                surface.Cursor = HoverCursor(pointer);
                Refresh();
            }
            else Close();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F5 && applyPin == null) { ReloadCapture(); e.Handled = true; return; }
        if (e.Key == Key.Space && selection.IsEmpty)
        {
            selection = new Rect(0, 0, ActualWidth, ActualHeight);
            manualToolbarPosition = null;
            Refresh();
            StartSelectedMode();
            e.Handled = true;
            return;
        }
        if (selection.IsEmpty)
            return;
        bool control = Keyboard.Modifiers == ModifierKeys.Control;
        bool shiftControl = Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift);
        if (control && e.Key==Key.D && selectedMark!=null)
        {
            Remember();
            selectedMark=selectedMark with { Points=selectedMark.Points.Select(p=>p+new Vector(10,10)).ToList() };
            marks.Add(selectedMark);
            Refresh();e.Handled=true;return;
        }
        if (e.Key is Key.Delete or Key.Back)
        {
            if (selectedMark != null) { DeleteSelected(); e.Handled = true; }
            return;
        }
        if (selectedMark != null && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
            var delta = e.Key switch
            {
                Key.Left => new Vector(-step, 0), Key.Right => new Vector(step, 0),
                Key.Up => new Vector(0, -step), _ => new Vector(0, step)
            };
            NudgeSelected(delta);
            e.Handled = true;
            return;
        }
        if (applyPin != null && (e.Key == Key.Enter || control && e.Key == Key.S))
            Run(ApplyPinEdit);
        else if (e.Key == Key.Enter || control && e.Key == Key.C)
            Run(Copy);
        else if (control && e.Key == Key.S)
            Run(AutoSave);
        else if (shiftControl && e.Key == Key.S)
            Run(SaveAs);
        else if (applyPin == null && control && e.Key == Key.T)
            Run(Pin);
        else if (shiftControl && e.Key == Key.T)
            Run(() => Recognize("图片翻译"));
        else if (control && e.Key == Key.Z)
            Undo();
        else if (control && e.Key == Key.Y || shiftControl && e.Key == Key.Z)
            Redo();
        else if (Keyboard.Modifiers == ModifierKeys.Shift)
        {
            Tool target = e.Key switch
            {
                Key.D1 => Tool.Rectangle, Key.D2 => Tool.Line, Key.D3 => Tool.Arrow,
                Key.D4 => Tool.Ellipse, Key.D5 => Tool.Pen, Key.D6 => Tool.Highlight,
                Key.D7 => Tool.Number, Key.D8 => Tool.Text, Key.D9 => Tool.Mosaic,
                Key.D0 => Tool.Blur, Key.OemMinus => Tool.Watermark, Key.OemPlus => Tool.Magnifier,
                _ => Tool.None
            };
            if (target == Tool.None)
                return;
            SelectTool(target);
        }
        else
            return;
        e.Handled = true;
    }

    private async void ReloadCapture()
    {
        Hide();
        translatedOverlay = cachedTranslation = null;
        translatedOverlayStatus = null;
        try
        {
            await Task.Delay(150);
            frame = DesktopFrame.Take();
            desktopImage.Source = frame.Image;
            if (initialMode != CaptureMode.FullTranslation)
                windowTargets = ((App)Application.Current).Settings.WindowRecognition ? WindowTargets.Read(frame.Bounds) : null;
            hoveredWindow = Rect.Empty;
        }
        catch (Exception ex)
        {
            ShowError("刷新截图失败", ex.Message);
        }
        finally
        {
            Show();
            Activate();
            Refresh();
        }
    }

    private RecordingTools? recordingTools;

    private void Refresh()
    {
        if (overlayArea != selection) { editable=null; translatedOverlay = cachedTranslation = null; translatedOverlayStatus = null; }
        if (recordingTools != null)
        {
            recordingTools.Refresh();
            if (undoButton != null) undoButton.IsEnabled = history.Count > 0;
            if (redoButton != null) redoButton.IsEnabled = redoStack.Count > 0;
            if (removeButton != null) removeButton.IsEnabled = marks.Count > 0;
            return;
        }
        if (tool == Tool.None && selectedMark == null && parameters.Visibility == Visibility.Visible)
            parameters.Visibility = Visibility.Collapsed;
        surface.InvalidateVisual();
        if (undoButton != null)
            undoButton.IsEnabled = history.Count > 0;
        if (redoButton != null)
            redoButton.IsEnabled = redoStack.Count > 0;
        if (removeButton != null)
            removeButton.IsEnabled = selectedMark != null && marks.Contains(selectedMark);
        bool show = !selection.IsEmpty && selection.Width >= 3 && selection.Height >= 3 && !dragging;
        show = show && initialMode != CaptureMode.FullTranslation;
        if (show && !toolbarBuilt)
        {
            // 先置位：BuildToolbar 内部会回调 Refresh，避免重入重复建树。
            toolbarBuilt = true;
            BuildToolbar();
        }
        toolbar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
            return;
        double availableWidth = Math.Max(90, Math.Min(1100, Math.Min(ActualWidth, SystemParameters.WorkArea.Width) - 24));
        var available = new Size(availableWidth, double.PositiveInfinity);
        if (!toolbar.IsMeasureValid || toolbar.MaxWidth != availableWidth)
        {
            toolbar.MaxWidth = availableWidth;
            toolbar.Measure(available);
        }
        var size = toolbar.DesiredSize;
        var position = manualToolbarPosition ?? new Point(selection.Right - size.Width,
            applyPin != null || selection.Bottom + size.Height + 12 <= ActualHeight ? selection.Bottom + 10 : selection.Top - size.Height - 10);
        Canvas.SetLeft(toolbar, Math.Clamp(position.X, 0, Math.Max(0, ActualWidth - size.Width)));
        Canvas.SetTop(toolbar, Math.Clamp(position.Y, 0, Math.Max(0, ActualHeight - size.Height)));
    }

    private BitmapSource Result()
    {
        if (selection.IsEmpty || selection.Width < 3 || selection.Height < 3)
            throw new InvalidOperationException("请先框选截图区域。");
        double sx = frame.Image.PixelWidth / ImageBounds.Width;
        double sy = frame.Image.PixelHeight / ImageBounds.Height;
        double pad = Math.Ceiling(shadow);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (pad > 0)
                DrawShadow(dc, new Rect(pad, pad, selection.Width, selection.Height));
            dc.PushTransform(new TranslateTransform(pad - selection.Left, pad - selection.Top));
            DrawImageAndMarks(dc, export: true);
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(Math.Max(1, (int)Math.Round((selection.Width + 2 * pad) * sx)),
            Math.Max(1, (int)Math.Round((selection.Height + 2 * pad) * sy)), 96 * sx, 96 * sy, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private void Copy()
    {
        var image = Result();
        RememberRegion();
        Clipboard.SetImage(image);
        ClipboardHistory.Add(image, ((App)Application.Current).Settings);
        editorOutputCommitted = applyPin != null;
        Close();
    }

    private void Save() => AutoSave();

    private void AutoSave()
    {
        var image = Result();
        string folder = ((App)Application.Current).Settings.SaveDirectory;
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            SaveAs();
            return;
        }
        string format = DesktopSettings.NormalizeFormat(((App)Application.Current).Settings.ImageFormat);
        string path = Path.Combine(folder, $"截图_{DateTime.Now:yyyyMMdd_HHmmss}.{format}");
        if (File.Exists(path))
            path = Path.Combine(folder, $"截图_{DateTime.Now:yyyyMMdd_HHmmss_fff}.{format}");
        try
        {
            WriteImage(image, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveAs();
            return;
        }
        RememberRegion();
        Toast($"已保存  {Path.GetFileName(path)}");
    }

    private void SaveAs()
    {
        var image = Result();
        var settings = ((App)Application.Current).Settings;
        string format = DesktopSettings.NormalizeFormat(settings.ImageFormat);
        string filter = format switch
        {
            "jpg" => "JPEG 图片|*.jpg|PNG 图片|*.png",
            "bmp" => "BMP 图片|*.bmp|PNG 图片|*.png",
            _ => "PNG 图片|*.png|JPEG 图片|*.jpg"
        };
        var path = ExportDialog(filter, $"截图_{DateTime.Now:yyyyMMdd_HHmmss}.{format}");
        if (path.ShowDialog(this) != true)
            return;
        WriteImage(image, path.FileName);
        RememberRegion();
        Toast($"已保存  {Path.GetFileName(path.FileName)}");
    }

    private void Toast(string message, bool closeCapture = true)
    {
        toast = message;
        if (closeCapture) selectedMark = null;
        Refresh();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (closeCapture) Close();
            else if (ReferenceEquals(toast, message))
            {
                toast = null;
                Refresh();
            }
        };
        timer.Start();
    }

    private static SaveFileDialog ExportDialog(string filter, string fileName)
    {
        var dialog = new SaveFileDialog { Filter = filter, FileName = fileName };
        string folder = ((App)Application.Current).Settings.SaveDirectory;
        try
        {
            Directory.CreateDirectory(folder);
            dialog.InitialDirectory = folder;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The system dialog can still save elsewhere if the configured folder is unavailable.
        }
        return dialog;
    }

    /// <summary>按扩展名挑编码器：JPEG 要压质量、且不支持透明，先转成 Bgr32。</summary>
    private static void WriteImage(BitmapSource image, string path)
    {
        var settings = ((App)Application.Current).Settings;
        string extension = Path.GetExtension(path).ToLowerInvariant();
        BitmapEncoder encoder;
        switch (extension)
        {
            case ".jpg":
            case ".jpeg":
                encoder = new JpegBitmapEncoder { QualityLevel = Math.Clamp(settings.ImageQuality, 30, 100) };
                image = new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0);
                break;
            case ".bmp":
                encoder = new BmpBitmapEncoder();
                break;
            default:
                encoder = new PngBitmapEncoder();
                break;
        }
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void WritePng(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private Rect ImageBounds => applyPin == null ? new Rect(0, 0, ActualWidth, ActualHeight) : selection;

    private void ApplyPinEdit()
    {
        if (marks.Count != 0 || editedImage || saveEditedCopy != null)
        {
            var result = Result();
            if (saveEditedCopy != null)
            {
                if (!saveEditedCopy(result)) return;
                editorOutputCommitted = true;
            }
            applyPin?.Invoke(result);
        }
        Close();
    }

    private void ShowPinEditor(Window pin)
    {
        Owner = pin;
        double opacity = pin.Opacity;
        pin.Opacity = 0;
        try
        {
            ShowDialog();
        }
        finally
        {
            pin.Opacity = opacity;
        }
    }

    private enum PinMode { Default, Locked, Through, Hidden }

    private void Pin() => Pin(PinMode.Default);

    private void Pin(PinMode mode)
    {
        var image = Result();
        RememberRegion();
        ShowPinnedImage(image, new Rect(Left + selection.Left, Top + selection.Top, selection.Width, selection.Height), mode,
            imageToRead => RecognizeImage(imageToRead, "文字识别"));
        Close();
    }

    internal static Window PinImageFile(Window owner, string path)
    {
        var image = ReadImageFile(path);
        var screen = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(owner).Handle).WorkingArea;
        var topLeft = owner.PointFromScreen(new Point(screen.Left, screen.Top));
        var bottomRight = owner.PointFromScreen(new Point(screen.Right, screen.Bottom));
        var area = new Rect(new Point(owner.Left + topLeft.X, owner.Top + topLeft.Y),
            new Point(owner.Left + bottomRight.X, owner.Top + bottomRight.Y));
        double scale = Math.Min(1, Math.Min(area.Width * .8 / image.PixelWidth, area.Height * .8 / image.PixelHeight));
        var width = Math.Max(1, image.PixelWidth * scale);
        var height = Math.Max(1, image.PixelHeight * scale);
        return ShowPinnedImage(image, new Rect(area.Left + (area.Width - width) / 2,
            area.Top + (area.Height - height) / 2, width, height), PinMode.Default);
    }

    private static Window ShowPinnedImage(BitmapSource image, Rect placement, PinMode mode, Action<BitmapSource>? recognize = null)
    {
        double width = placement.Width;
        double height = placement.Height;
        var picture = new Image { Source = image, Stretch = Stretch.Fill };
        var host = new Grid { Background = Brushes.Transparent };
        host.Children.Add(picture);
        var content = new Border
        {
            SnapsToDevicePixels = true, BorderThickness = new Thickness(2),
            BorderBrush = new SolidColorBrush(Blue),
            Background = Brushes.Transparent,
            Child = host
        };
        var pin = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true,
            ShowInTaskbar = false, AllowsTransparency = true, Background = Brushes.Transparent,
            Left = placement.Left - 2, Top = placement.Top - 2, Width = width + 4, Height = height + 4, Title = "kakapia · 贴图",
            Content = content
        };
        double originalWidth = width;
        bool locked = mode == PinMode.Locked;
        Window? restore = null;

        void RestorePin()
        {
            var hwnd = new WindowInteropHelper(pin).Handle;
            if (hwnd != IntPtr.Zero)
                SetWindowLongPtr(hwnd, -20, (IntPtr)(GetWindowLongPtr(hwnd, -20).ToInt64() & ~0x20L));
            if (!pin.IsVisible) pin.Show();
            var controller = restore;
            restore = null;
            controller?.Close();
        }

        void SuspendPin(bool hide)
        {
            var recovery = CreateCard("贴图", hide ? "贴图已隐藏" : "鼠标已穿透贴图");
            recovery.Window.Title = "kakapia · 恢复贴图";
            var resume = new Button { Content = "恢复贴图", Style = Theme("FloatPrimary"), Height = 30, Padding = new Thickness(12, 0, 12, 0) };
            resume.Click += (_, _) => RestorePin();
            recovery.Actions.Children.Add(resume);
            restore = recovery.Window;
            recovery.Window.Closed += (_, _) =>
            {
                if (restore == recovery.Window)
                {
                    restore = null;
                    RestorePin();
                }
            };
            var point = pin.PointToScreen(new Point(0, 0));
            ShowCard(recovery, new System.Drawing.Rectangle((int)point.X, (int)point.Y, (int)pin.ActualWidth, (int)pin.ActualHeight));
            if (hide)
                pin.Hide();
            else
            {
                var hwnd = new WindowInteropHelper(pin).Handle;
                SetWindowLongPtr(hwnd, -20, (IntPtr)(GetWindowLongPtr(hwnd, -20).ToInt64() | 0x20));
            }
        }

        pin.Closed += (_, _) =>
        {
            var controller = restore;
            restore = null;
            controller?.Close();
        };

        void Resize(double factor)
        {
            double next = Math.Clamp(width * factor, 60, 4000);
            double ratio = next / width;
            width = next;
            height *= ratio;
            pin.Width = width + 4;
            pin.Height = height + 4;
            pin.ToolTip = $"{width:F0} × {height:F0}  ·  滚轮缩放 · Ctrl+滚轮调透明度 · 双击关闭";
        }

        pin.MouseLeftButtonDown += (_, args) =>
        {
            if (args.ClickCount == 2) pin.Close();
            else if (!locked) pin.DragMove();
        };
        pin.MouseWheel += (_, args) =>
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                pin.Opacity = Math.Clamp(pin.Opacity + (args.Delta > 0 ? .08 : -.08), .25, 1);
            else
                Resize(args.Delta > 0 ? 1.08 : 1 / 1.08);
        };
        var menu = new ContextMenu { Style = Theme("CaptureMenu"), PlacementTarget = content };
        MenuItem PinAction(string label, Action action)
        {
            var item = Item(label, action);
            item.Padding = new Thickness(12, 5, 12, 5);
            menu.Items.Add(item);
            return item;
        }
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.HorizontalOffset = 6;
        menu.VerticalOffset = 4;
        PinAction("编辑标注…", EditPin);
        PinAction("复制图片", () => Clipboard.SetImage(image));
        PinAction("另存为…", () =>
        {
            var path = ExportDialog("PNG 图片|*.png", "贴图.png");
            if (path.ShowDialog(pin) == true) WriteImage(image, path.FileName);
        });
        menu.Items.Add(new Separator());
        var size = PinAction("还原大小", () => Resize(originalWidth / width));
        var opacity = PinAction("不透明度", () => {});
        foreach (int percent in new[] { 100, 90, 75, 50, 25 })
            opacity.Items.Add(Item($"{percent}%", () => pin.Opacity = percent / 100.0));
        var lockItem = PinAction("锁定位置", () => locked = !locked);
        menu.Opened += (_, _) =>
        {
            lockItem.Header = locked ? "✓  已锁定 · 点击解锁" : "锁定位置";
            size.Header = $"还原大小   {width / originalWidth:P0}";
            opacity.Header = $"不透明度   {pin.Opacity:P0}";
        };
        PinAction("鼠标穿透", () => SuspendPin(hide: false));
        PinAction("隐藏贴图", () => SuspendPin(hide: true));
        menu.Items.Add(new Separator());
        PinAction("关闭贴图", pin.Close);
        pin.ContextMenu = menu;
        void EditPin()
        {
            var area = SystemParameters.WorkArea;
            var editor = new CaptureWindow(new DesktopFrame(new System.Drawing.Rectangle(0, 0, image.PixelWidth, image.PixelHeight), image),
                applyPin: updated =>
                {
                    height *= (double)updated.PixelHeight / image.PixelHeight;
                    pin.Height = height + 4;
                    picture.Source = image = updated;
                })
            {
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = Math.Min(area.Width, Math.Max(760, image.PixelWidth + 36)),
                Height = Math.Min(area.Height, Math.Max(240, image.PixelHeight + PinToolbarSpace))
            };
            editor.ShowPinEditor(pin);
        }

        // 鼠标移入才浮出的工具条，取代「只能右键找关闭」。
        var bar = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(238, 24, 28, 38)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(66, 255, 255, 255)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(3), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0),
            Opacity = 0
        };
        var barRow = new StackPanel { Orientation = Orientation.Horizontal };
        bar.Child = barRow;

        Button PinButton(int glyph, string tip, Action action)
        {
            var button = new Button
            {
                Width = 28, Height = 28, Padding = new Thickness(0), Focusable = false,
                Style = Theme("FloatGhost"), ToolTip = tip,
                Content = new TextBlock
                {
                    Text = IconGlyph.Text(glyph), FontFamily = Icons, FontSize = 13.5,
                    Foreground = FloatInk, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            button.Click += (_, _) => action();
            return button;
        }

        barRow.Children.Add(PinButton(0xe607, "复制  Ctrl+C", () => Clipboard.SetImage(image)));
        barRow.Children.Add(PinButton(0xe61d, "另存为…", () =>
        {
            var path = ExportDialog("PNG 图片|*.png", "贴图.png");
            if (path.ShowDialog(pin) == true)
                WriteImage(image, path.FileName);
        }));
        if (recognize != null) barRow.Children.Add(PinButton(0xe9ce, "识别这张图的文字", () => recognize(image)));
        barRow.Children.Add(PinButton(0xe62e, "关闭  Esc", () => pin.Close()));
        host.Children.Add(bar);
        content.MouseEnter += (_, _) => bar.Opacity = 1;
        content.MouseLeave += (_, _) => bar.Opacity = 0;

        pin.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                Clipboard.SetImage(image);
                args.Handled = true;
            }
            if (args.Key == Key.Escape)
            {
                pin.Close();
                args.Handled = true;
            }
        };
        pin.Loaded += (_, _) => pin.Activate();

        pin.ToolTip = $"{width:F0} × {height:F0}  ·  滚轮缩放 · Ctrl+滚轮调透明度 · 双击或 Esc 关闭";
        pin.Show();
        if (mode is PinMode.Through or PinMode.Hidden) SuspendPin(mode == PinMode.Hidden);
        return pin;
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { ShowError("截图工具", ex.Message); }
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}


