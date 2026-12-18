using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

namespace Kakapia;

internal sealed partial class CaptureWindow
{
    private sealed partial class RecordingTools : IDisposable
    {
        private readonly CaptureWindow capture;
        private readonly Window overlay;
        private readonly Canvas stage = new();
        private readonly InkSurface surface;
        private readonly bool compositeFrames;
        private Mark? pending;
        private Mark? moving;
        private Point dragPoint;
        private Tool? previousTool;
        private bool disposed;
        private TextBox? editor;
        private static readonly Brush HitSurface = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));

        internal RecordingTools(CaptureWindow capture, Drawing.Rectangle area, bool gif)
        {
            this.capture = capture;
            compositeFrames = gif;
            surface = new InkSurface(this);
            stage.Children.Add(surface);
            stage.SizeChanged += (_, _) =>
            {
                surface.Width = stage.ActualWidth;
                surface.Height = stage.ActualHeight;
            };
            var dpi = VisualTreeHelper.GetDpi(capture);
            overlay = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ShowInTaskbar = false, ShowActivated = false, Topmost = true, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.Manual, Width = area.Width / dpi.DpiScaleX,
                Height = area.Height / dpi.DpiScaleY, Content = stage
            };
            overlay.Show();
            SetWindowPos(new WindowInteropHelper(overlay).Handle, new IntPtr(-1), area.Left, area.Top,
                area.Width, area.Height, 0x0010);
            if (gif) ExcludeControlFromCapture(overlay);
            capture.recordingTools = this;
            lensArea=area;
            StartInputFeedback();
        }

        internal Border View { get; private set; } = null!;

        internal void AttachControls(FloatCard card, StackPanel timer, TextBlock clock, Button pause, Button stop)
        {
            capture.canvas.Children.Remove(capture.toolbar);
            if (capture.main.Parent is Panel oldMain) oldMain.Children.Remove(capture.main);
            if (capture.parameters.Parent is Border oldParameters) oldParameters.Child = null;
            capture.toolbar.Children.Clear();
            capture.main.Children.Clear();
            capture.toolButtons.Clear();
            capture.undoButton = capture.redoButton = capture.removeButton = null;
            View = capture.CreateToolbarCard();
            capture.toolbar.Children.Add(View);
            capture.toolbar.Visibility = Visibility.Visible;

            var grip = CreateToolbarGrip();
            grip.ToolTip = "拖动工具条 · Ctrl+Shift+F9 召回";
            grip.DragStarted += (_, _) =>
            {
                grip.ReleaseMouseCapture();
                try { card.Window.DragMove(); }
                catch (InvalidOperationException) { }
            };
            card.Body.Children.Remove(timer);
            timer.VerticalAlignment = VerticalAlignment.Center;
            timer.Margin = new Thickness(8, 0, 8, 0);
            clock.Foreground = Ink;
            clock.FontSize = 16;
            var bar = capture.main;
            bar.Children.Add(grip);
            bar.Children.Add(timer);
            bar.Children.Add(pause);
            bar.Children.Add(stop);
            bar.Children.Add(Divider());
            var pointer = capture.IconButton(Mdl2, 0xe7c8, "鼠标", "操作原窗口", () => capture.SelectTool(Tool.None));
            capture.toolButtons[Tool.None] = pointer;
            bar.Children.Add(pointer);

            var slots = capture.AnnotationSlots(recording: true);
            int group = 0;
            foreach (var slot in ToolbarLayout.Order)
            {
                if (ToolbarLayout.IsHidden(slot.Id) || ToolbarLayout.IsInMore(slot.Id)
                    || !slots.TryGetValue(slot.Id, out var build)) continue;
                if (group != slot.Group) bar.Children.Add(Divider());
                bar.Children.Add(build());
                group = slot.Group;
            }
            bar.Children.Add(capture.MoreButton(slots, recording: true));

            card.Window.Content = capture.toolbar;
            capture.marks.Clear();
            capture.history.Clear();
            capture.redoStack.Clear();
            capture.selectedMark = null;
            capture.SelectTool(Tool.None);
        }

        internal static void RestoreCard(FloatCard card)
        {
            card.Window.Background = FloatSurface;
            card.Window.Content = card.Root;
        }

        internal void Refresh()
        {
            if (disposed) return;
            var tool = capture.tool;
            if (previousTool != tool)
            {
                previousTool = tool;
                if (editor != null) EndText(save: true);
                var handle = new WindowInteropHelper(overlay).Handle;
                long style = GetWindowLongPtr(handle, -20).ToInt64();
                const long passThrough = 0x20 | 0x08000000;
                style = tool == Tool.None ? style | passThrough : style & ~passThrough;
                SetWindowLongPtr(handle, -20, (IntPtr)style);
                surface.Cursor = tool == Tool.None ? Cursors.Arrow : Cursors.Cross;
            }
            surface.InvalidateVisual();
        }

        internal BitmapSource Compose(BitmapSource frame)
        {
            if (!compositeFrames || capture.marks.Count == 0 && pending == null && !HasInputFeedback) return frame;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(frame, new Rect(0, 0, frame.PixelWidth, frame.PixelHeight));
                dc.PushTransform(new ScaleTransform(frame.PixelWidth / Math.Max(1, surface.ActualWidth),
                    frame.PixelHeight / Math.Max(1, surface.ActualHeight)));
                DrawMarks(dc);
                dc.Pop();
            }
            var composed = new RenderTargetBitmap(frame.PixelWidth, frame.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            composed.Render(visual);
            composed.Freeze();
            return composed;
        }

        private void DrawMarks(DrawingContext dc)
        {
            foreach (var mark in capture.marks) Draw(dc, mark);
            if (pending != null) Draw(dc, pending);
            DrawInputFeedback(dc);
        }

        private void Draw(DrawingContext dc, Mark mark)
        {
            if (mark.Tool == Tool.Mosaic)
            {
                if (!mark.BrushMask) dc.DrawRectangle(Brushes.Black, null, Bounds(mark.Points));
                else
                {
                    var pen = new Pen(Brushes.Black, Math.Max(8, mark.Thickness * 3))
                    { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                    DrawStroke(dc, pen, mark.Points);
                }
                return;
            }
            capture.DrawMark(dc, mark, new Rect(surface.RenderSize));
        }

        private void BeginText(Point point)
        {
            if (editor != null) EndText(save: true);
            pending = capture.NewMark(point);
            editor = new TextBox
            {
                MinWidth = 88, FontSize = capture.fontSize, FontFamily = pending.Typeface.FontFamily,
                Foreground = new SolidColorBrush(capture.color), Background = Paper
            };
            Canvas.SetLeft(editor, point.X);
            Canvas.SetTop(editor, point.Y);
            editor.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Enter or Key.Escape)) return;
                e.Handled = true;
                EndText(e.Key == Key.Enter);
            };
            stage.Children.Add(editor);
            overlay.Activate();
            editor.Focus();
        }

        private void EndText(bool save)
        {
            if (editor == null) return;
            var text = editor.Text.Trim();
            stage.Children.Remove(editor);
            editor = null;
            if (save && pending != null && text.Length > 0)
            {
                capture.Remember();
                capture.marks.Add(pending with { Text = text });
                capture.selectedMark = capture.marks[^1];
            }
            pending = null;
            capture.Refresh();
        }

        public void Dispose()
        {
            inputFeedbackTimer?.Stop();
            if (disposed) return;
            disposed = true;
            capture.recordingTools = null;
            overlay.Close();
        }

        private sealed class InkSurface(RecordingTools owner) : FrameworkElement
        {
            protected override void OnRender(DrawingContext dc)
            {
                if (owner.capture.tool != Tool.None)
                    dc.DrawRectangle(HitSurface, null, new Rect(RenderSize));
                owner.DrawMarks(dc);
            }

            protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
            {
                var capture = owner.capture;
                if (capture.tool == Tool.None) return;
                var point = e.GetPosition(this);
                e.Handled = true;
                if (owner.editor != null) owner.EndText(save: true);
                var existing = capture.HitTest(point);
                if (capture.tool == Tool.Eraser)
                {
                    if (existing != null)
                    {
                        capture.Remember();
                        capture.marks.Remove(existing);
                        capture.selectedMark = null;
                    }
                }
                else if (existing != null)
                {
                    capture.Remember();
                    capture.selectedMark = existing;
                    owner.moving = existing;
                    owner.dragPoint = point;
                    CaptureMouse();
                }
                else if (capture.tool is Tool.Text or Tool.Watermark) owner.BeginText(point);
                else if (capture.tool == Tool.Number)
                {
                    capture.Remember();
                    capture.marks.Add(capture.NewMark(point));
                    capture.selectedMark = capture.marks[^1];
                }
                else
                {
                    owner.pending = capture.NewMark(point);
                    owner.pending.Points.Add(point);
                    CaptureMouse();
                }
                capture.Refresh();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (e.LeftButton != MouseButtonState.Pressed) return;
                var point = e.GetPosition(this);
                if (owner.moving is { } target)
                {
                    Vector delta = point - owner.dragPoint;
                    for (int i = 0; i < target.Points.Count; i++) target.Points[i] += delta;
                    owner.dragPoint = point;
                }
                else if (owner.pending is { } mark && owner.editor == null)
                {
                    if (mark.Tool is Tool.Pen or Tool.Highlight || mark.BrushMask) mark.Points.Add(point);
                    else mark.Points[^1] = point;
                }
                InvalidateVisual();
            }

            protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
            {
                var capture = owner.capture;
                if (owner.pending is { } mark && owner.editor == null)
                {
                    mark.Points.Add(e.GetPosition(this));
                    capture.Remember();
                    capture.marks.Add(mark);
                    capture.selectedMark = mark;
                    owner.pending = null;
                }
                owner.moving = null;
                ReleaseMouseCapture();
                capture.Refresh();
            }
        }
    }
}
