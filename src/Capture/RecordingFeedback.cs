using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Kakapia;

internal sealed partial class CaptureWindow
{
    private bool recordingLens;
    private bool showRecordingClicks;
    private bool showRecordingKeys;

    private sealed partial class RecordingTools
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);

        private DispatcherTimer? inputFeedbackTimer;
        private bool mouseWasDown;
        private Point clickPoint;
        private long clickTime;
        private string? keyLabel;
        private string? previousKey;
        private long keyTime;
        private System.Drawing.Rectangle lensArea;
        private System.Windows.Media.Imaging.BitmapSource? lensFrame;
        private Rect lensRect;
        private long lastLens;
        private void UpdateLens(long now)
        {
            if(!capture.recordingLens || now-lastLens<66 || !surface.IsLoaded)return;
            lastLens=now;
            var p=System.Windows.Forms.Cursor.Position;
            int size=Math.Min(96,Math.Min(lensArea.Width/4,lensArea.Height/3));
            if(!lensArea.Contains(p)||size<20){lensFrame=null;return;}
            var source=new System.Drawing.Rectangle(Math.Clamp(p.X-size/2,lensArea.Left,lensArea.Right-size),
                Math.Clamp(p.Y-size/2,lensArea.Top,lensArea.Bottom-size),size,size);
            int x=p.X<lensArea.Left+lensArea.Width/2?lensArea.Right-2*size-6:lensArea.Left+6;
            var at=surface.PointFromScreen(new Point(x,lensArea.Top+6));
            var edge=surface.PointFromScreen(new Point(x+2*size,lensArea.Top+6+2*size));
            try{lensFrame=DesktopFrame.Read(source);lensRect=new Rect(at,edge);}
            catch(Exception ex){capture.recordingLens=false;lensFrame=null;DiagnosticsLog.Record("lens",ex);}
        }

        private bool HasInputFeedback => lensFrame!=null || clickTime != 0 || keyLabel != null;

        private void StartInputFeedback()
        {
            if (!capture.recordingLens && !capture.showRecordingClicks && !capture.showRecordingKeys) return;
            inputFeedbackTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(30)
            };
            inputFeedbackTimer.Tick += (_, _) => PollFeedback();
            inputFeedbackTimer.Start();
        }

        internal void PauseInputFeedback(bool paused)
        {
            if (inputFeedbackTimer == null) return;
            if (paused)
            {
                inputFeedbackTimer.Stop();
                lensFrame=null;
                clickTime = 0;
                keyLabel = previousKey = null;
                surface.InvalidateVisual();
            }
            else inputFeedbackTimer.Start();
        }

        private static bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

        private void PollFeedback()
        {
            bool redraw = HasInputFeedback;
            long now = Environment.TickCount64;
            UpdateLens(now);
            if (capture.showRecordingClicks)
            {
                bool pressed = Down(1) || Down(2) || Down(4);
                if (pressed && !mouseWasDown)
                {
                    var cursor = System.Windows.Forms.Cursor.Position;
                    var local = surface.PointFromScreen(new Point(cursor.X, cursor.Y));
                    if (new Rect(surface.RenderSize).Contains(local))
                    {
                        clickPoint = local;
                        clickTime = now;
                    }
                }
                mouseWasDown = pressed;
                if (clickTime != 0 && now - clickTime > 440) clickTime = 0;
            }
            if (capture.showRecordingKeys)
            {
                string? current = ReadShortcut();
                if (current != null && current != previousKey)
                {
                    keyLabel = current;
                    keyTime = now;
                }
                previousKey = current;
                if (now - keyTime > 1100) keyLabel = null;
            }
            if (redraw || HasInputFeedback) surface.InvalidateVisual();
        }

        private static string? ReadShortcut()
        {
            bool control = Down(0x11), alt = Down(0x12), shift = Down(0x10);
            string? key = null;
            if (control != alt)
            {
                for (int k = '0'; k <= 'Z'; k++)
                {
                    if ((k <= '9' || k >= 'A') && Down(k))
                    {
                        key = ((char)k).ToString();
                        break;
                    }
                }
            }
            for (int k = 0x70; k <= 0x7b && key == null; k++)
                if (Down(k)) key = "F" + (k - 0x6f);
            if (key == null)
                key = Down(0x1b) ? "Esc" : Down(0x0d) ? "Enter" : Down(9) ? "Tab" :
                    Down(0x2e) ? "Delete" : null;
            if (key == null) return null;
            return (control ? "Ctrl + " : "") + (alt ? "Alt + " : "") + (shift ? "Shift + " : "") + key;
        }

        internal void PrepareFeedbackSample()
        {
            overlay.UpdateLayout();
            clickPoint = new Point(38, 36);
            clickTime = Environment.TickCount64;
            keyLabel = "Ctrl + Q";
            keyTime = clickTime;
            surface.InvalidateVisual();
        }

        private void DrawInputFeedback(DrawingContext dc)
        {
            if(lensFrame!=null)
            {
                dc.DrawImage(lensFrame,lensRect);
                dc.DrawRectangle(null,new Pen(Brushes.DeepSkyBlue,2),lensRect);
            }
            if (clickTime != 0)
            {
                double progress = Math.Clamp((Environment.TickCount64 - clickTime) / 440d, 0, 1);
                var stroke = new SolidColorBrush(Color.FromArgb((byte)(225 * (1 - progress)), 255, 195, 25));
                double radius = 11 + 16 * progress;
                dc.DrawEllipse(null, new Pen(stroke, 3), clickPoint, radius, radius);
            }
            if (keyLabel != null)
            {
                var text = Text(keyLabel, new Typeface("Segoe UI Semibold"), 17, Brushes.White);
                double x = (surface.ActualWidth - text.Width) / 2;
                double y = Math.Max(8, surface.ActualHeight - text.Height - 25);
                dc.DrawRoundedRectangle(Solid(0x18, 0x20, 0x2d), null,
                    new Rect(x - 12, y - 6, text.Width + 24, text.Height + 12), 7, 7);
                dc.DrawText(text, new Point(x, y));
            }
        }
    }
}
