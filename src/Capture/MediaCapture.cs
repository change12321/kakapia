using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenRecorderLib;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Kakapia;

internal sealed partial class CaptureWindow
{
    private Drawing.Rectangle ScreenSelection()
    {
        // 用 PointToScreen 换算成屏幕物理像素：它按"选区所在那台显示器"的 DPI 计算，
        // 多显示器 + 混合缩放时，不会像"整屏统一比例"那样算歪。
        var topLeft = surface.PointToScreen(new Point(selection.Left, selection.Top));
        var bottomRight = surface.PointToScreen(new Point(selection.Right, selection.Bottom));
        int x = (int)Math.Round(Math.Min(topLeft.X, bottomRight.X));
        int y = (int)Math.Round(Math.Min(topLeft.Y, bottomRight.Y));
        int width = Math.Max(1, (int)Math.Round(Math.Abs(bottomRight.X - topLeft.X)));
        int height = Math.Max(1, (int)Math.Round(Math.Abs(bottomRight.Y - topLeft.Y)));
        return new Drawing.Rectangle(x, y, width, height);
    }

    private static void ShowCard(FloatCard card, Drawing.Rectangle area, bool activate = true, bool preferBelow = false)
    {
        var screen = Forms.Screen.FromRectangle(area);
        var window = card.Window;
        // Use a normal HWND for media controls so they remain visible with layered-window capture drivers.
        window.AllowsTransparency = false;
        window.Background = preferBelow ? Paper : FloatSurface;
        window.Topmost = true;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.ShowActivated = activate;
        window.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            SetWindowPos(hwnd, new IntPtr(-1), screen.WorkingArea.Left + 8, screen.WorkingArea.Top + 8,
                0, 0, 0x0001 | 0x0010);
        };
        window.Show();
        window.UpdateLayout();
        PlaceCardWindow(window, area, screen.WorkingArea, excludeOverlap: !activate && !preferBelow, preferBelow);
        if (preferBelow) EnableRecordingToolbarRecall(window, area);
    }

    private const int RecordingRecallHotkeyId = 0x741;
    private const uint RecordingRecallModifiers = 0x4006; // Ctrl + Shift + MOD_NOREPEAT

    private static void RecallRecordingToolbar(Window window, Drawing.Rectangle area)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        SetWindowDisplayAffinity(handle, 0);
        window.Topmost = true;
        PlaceCardWindow(window, area, Forms.Screen.FromRectangle(area).WorkingArea,
            excludeOverlap: false, preferBelow: true);
    }

    private static void EnableRecordingToolbarRecall(Window window, Drawing.Rectangle area)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var source = HwndSource.FromHwnd(handle);
        if (source == null) return;
        HwndSourceHook hook = (IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if (message == 0x0312 && wParam == new IntPtr(RecordingRecallHotkeyId))
            {
                RecallRecordingToolbar(window, area);
                handled = true;
            }
            return IntPtr.Zero;
        };
        bool registered = RegisterRecordingRecall(handle, RecordingRecallHotkeyId, RecordingRecallModifiers, 0x78);
        if (registered)
            source.AddHook(hook);
        else
            LogAction("录屏工具条召回热键注册失败：Ctrl+Shift+F9");
        var menu = new ContextMenu { Style = Theme("CaptureMenu") };
        menu.Items.Add(Item("召回工具条", () => RecallRecordingToolbar(window, area)));
        menu.Items.Add(Item("从捕获画面中隐藏工具条", () =>
        {
            if (!ExcludeControlFromCapture(window))
                MessageBox.Show(window, "当前系统无法从捕获画面排除工具条。", "录屏");
        }));
        window.ContextMenu = menu;
        window.Closed += (_, _) =>
        {
            if (!registered) return;
            UnregisterRecordingRecall(handle, RecordingRecallHotkeyId);
            if (!source.IsDisposed) source.RemoveHook(hook);
        };
    }

    [DllImport("user32.dll", EntryPoint = "RegisterHotKey")]
    private static extern bool RegisterRecordingRecall(IntPtr handle, int id, uint modifiers, uint key);

    [DllImport("user32.dll", EntryPoint = "UnregisterHotKey")]
    private static extern bool UnregisterRecordingRecall(IntPtr handle, int id);

    private static void PlaceCardWindow(Window window, Drawing.Rectangle area, Drawing.Rectangle working, bool excludeOverlap, bool preferBelow)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
            return;

        int margin = 8;
        int width = Math.Max(1, working.Width - margin * 2);
        int height = Math.Max(1, working.Height - margin * 2);
        double scale = MonitorDpi(working) / 96.0;
        window.MaxWidth = width / scale;
        window.MaxHeight = height / scale;
        window.UpdateLayout();
        int w = Math.Min(width, (int)Math.Ceiling(window.ActualWidth * scale));
        int h = Math.Min(height, (int)Math.Ceiling(window.ActualHeight * scale));
        if (ReadCardRect(handle, out var native) && native.Right > native.Left && native.Bottom > native.Top)
        {
            w = Math.Min(width, native.Right - native.Left);
            h = Math.Min(height, native.Bottom - native.Top);
        }
        w = Math.Max(1, w);
        h = Math.Max(1, h);

        var inset = Drawing.Rectangle.Inflate(working, -margin, -margin);
        int x = Math.Clamp(area.Left, inset.Left, inset.Right - w);
        int y = Math.Clamp(area.Top, inset.Top, inset.Bottom - h);
        int gap = (int)Math.Ceiling(12 * scale);
        Drawing.Rectangle[] candidates =
        [
            new(area.Right + gap, y, w, h),
            new(area.Left - gap - w, y, w, h),
            new(x, area.Bottom + gap, w, h),
            new(x, area.Top - gap - h, w, h)
        ];
        if (preferBelow) candidates = [candidates[2], candidates[3], candidates[0], candidates[1]];
        var position = candidates.FirstOrDefault(item => inset.Contains(item));
        if (position.IsEmpty)
            position = new Drawing.Rectangle(inset.Right - w, inset.Top, w, h);

        SetWindowPos(handle, new IntPtr(-1), position.X, position.Y, position.Width, position.Height, 0x0010 | 0x0040);
        bool excluded = excludeOverlap && area.IntersectsWith(position) && ExcludeControlFromCapture(window);
        LogAction($"控制浮窗：{position.X},{position.Y} {position.Width}×{position.Height} · 排除捕获={excluded}");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CardRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
    private static extern bool ReadCardRect(IntPtr window, out CardRect bounds);

    internal static uint MonitorDpi(Drawing.Rectangle working)
    {
        try
        {
            var monitor = MonitorFromPoint(
                new Drawing.Point(working.Left + working.Width / 2, working.Top + working.Height / 2), 2);
            if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, 0, out uint dpiX, out _) == 0 && dpiX > 0)
                return dpiX;
        }
        catch (Exception)
        {
            // 老系统没有 shcore.dll，按 100% 处理。
        }
        return 96;
    }

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Drawing.Point point, uint flags);

    // ---------- 录制 ----------

    internal bool ContinuesInMediaWindow { get; private set; }

    private void StartRecording()
    {
        var area = ScreenSelection();
        LogAction($"录屏：选区 {area.Left},{area.Top} {area.Width}×{area.Height}");
        FloatCard? card = null;
        card = RecordingSetupCard(area, async (format, audio, microphone, countdown) =>
        {
            var setup = card!;
            try
            {
                setup.Actions.Children[^1].IsEnabled = false;
                setup.Body.IsEnabled = false;
                for (int seconds = countdown; seconds > 0 && setup.Window.IsVisible; seconds--)
                {
                    setup.Status.Text = $"{seconds} 秒后开始录制";
                    await Task.Delay(1000);
                }
                if (!setup.Window.IsVisible) return;
                using var work = ((App)Application.Current).KeepHostedWorker();
                setup.Window.Close();
                await Task.Delay(100);
                if (format == "GIF")
                    RecordGif(area, null);
                else
                    RecordVideo(area, audio, microphone, format == "FMP4");
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "录屏失败"); }
        });
        ShowCard(card, area);
        ContinuesInMediaWindow = true;
        Close();
    }

    private FloatCard RecordingSetupCard(Drawing.Rectangle area, Action<string, bool, bool, int> start)
    {
        var card = CreateCard("录制选区", "");
        var format = "MP4";
        var mp4 = CardAction("MP4 视频", primary: true);
        var gif = CardAction("GIF 动图");
        mp4.HorizontalAlignment = HorizontalAlignment.Left;
        gif.HorizontalAlignment = HorizontalAlignment.Left;
        mp4.Margin = new Thickness(0, 0, 7, 0);
        var app = (App)Application.Current;
        var settings = app.Settings;
        int fps = ValidFps(settings.RecordingFps);
        int mbps = ValidBitrate(settings.RecordingMbps);
        var hardware = CardToggle("优先硬件编码（可用时）", settings.HardwareVideo);
        var parameters = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,0,0,5) };
        var rate = CardAction("");
        var quality = CardAction("");
        rate.ToolTip = "点击切换目标帧率：15 / 24 / 30 / 60";
        quality.ToolTip = "点击切换目标码率：4 / 8 / 16 / 32 Mbps。实际码率随画面变化。";
        parameters.Children.Add(rate);
        parameters.Children.Add(quality);
        var preset=CardAction("画质预设");
        int presetIndex=0;
        preset.Click+=(_,_)=>{
            var profile=new[]{("小文件",15,4),("均衡",30,8),("高清",30,16),("流畅",60,32)}[presetIndex++%4];
            preset.Content=profile.Item1;fps=profile.Item2;mbps=profile.Item3;
            rate.Content=$"目标 {fps} FPS";quality.Content=$"{mbps} Mbps";
            card.Status.Text=$"{area.Width} × {area.Height} 像素 · 目标 {fps} FPS · {mbps} Mbps";
        };
        parameters.Children.Add(preset);
        rate.Click += (_, _) => { fps = fps switch { 15 => 24, 24 => 30, 30 => 60, _ => 15 }; rate.Content = $"目标 {fps} FPS"; card.Status.Text = $"{area.Width} × {area.Height} 像素 · 目标 {fps} FPS · {mbps} Mbps"; };
        quality.Click += (_, _) => { mbps = mbps switch { 4 => 8, 8 => 16, 16 => 32, _ => 4 }; quality.Content = $"{mbps} Mbps"; card.Status.Text = $"{area.Width} × {area.Height} 像素 · 目标 {fps} FPS · {mbps} Mbps"; };
        var sound = CardToggle("录制系统声音", settings.RecordSound);
        var microphone = CardToggle("录制麦克风", false);
        var resilient = CardToggle("防中断 MP4（实验）", false);
        resilient.ToolTip = "分段写入，意外中断后可在设置 → 关于恢复。部分播放器可能无法精确跳转或裁剪。";
        var timing = new StackPanel { Margin = new Thickness(0, 3, 0, 5) };
        var amount = new TextBlock { Foreground = FloatInk, VerticalAlignment = VerticalAlignment.Center };
        var adjustment = new Slider { Minimum = -500, Maximum = 500, SmallChange = 1, LargeChange = 10,
            TickFrequency = 1, IsSnapToTickEnabled = true, Width = 170, Value = Math.Clamp(settings.AudioOffsetMs, -500, 500) };
        var reset = CardAction("归零", () => adjustment.Value = 0);
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(adjustment);
        line.Children.Add(reset);
        timing.Children.Add(amount);
        timing.Children.Add(line);
        var help = new TextBlock { Foreground = FloatInk, FontSize = 11, TextWrapping = TextWrapping.Wrap, Width = 264 };
        timing.Children.Add(help);
        void RefreshTiming()
        {
            bool enabled = microphone.IsChecked == true || sound.IsChecked == true;
            timing.Visibility = format == "MP4" && enabled ? Visibility.Visible : Visibility.Collapsed;
            line.Visibility = resilient.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
            amount.Text = resilient.IsChecked == true ? "防中断模式不应用声音偏移" : $"声音偏移  {adjustment.Value:+0;-0;0} ms";
            help.Text = resilient.IsChecked == true ? "先导出普通 MP4，再调整声音。" :
                "声音慢往左，声音快往右。混音一起调整。非零时额外保存同步副本。";
        }
        adjustment.ValueChanged += (_, _) => RefreshTiming();
        foreach (var toggle in new[] { microphone, sound, resilient })
        {
            toggle.Checked += (_, _) => RefreshTiming();
            toggle.Unchecked += (_, _) => RefreshTiming();
        }
        var countdown = CardToggle("录制前倒计时 3 秒", settings.RecordCountdown);
        var clicks = CardToggle("鼠标点击高亮", settings.RecordClicks);
        var keys = CardToggle("快捷键回显", settings.RecordKeys);
        keys.ToolTip = "显示 Ctrl / Alt 组合键、功能键和常用控制键";
        var choice = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        choice.Children.Add(mp4);
        choice.Children.Add(gif);
        card.Body.Children.Add(choice);
        card.Body.Children.Add(parameters);
        card.Body.Children.Add(hardware);
        card.Body.Children.Add(sound);
        card.Body.Children.Add(microphone);
        card.Body.Children.Add(resilient);
        card.Body.Children.Add(timing);
        card.Body.Children.Add(countdown);
        card.Body.Children.Add(clicks);
        card.Body.Children.Add(keys);
        var lens=CardToggle("跟随鼠标放大 2×（录入画面）", settings.RecordLens);
        card.Body.Children.Add(lens);
        card.Actions.Children.Add(CardAction("重选区域",()=>{
            card.Window.Close();
            app.BeginCapture(CaptureMode.Recording);
        }));
        card.Actions.Children.Add(CardAction("取消", () => card.Window.Close()));
        card.Actions.Children.Add(CardAction("开始录制", () =>
        {
            int offset = timing.Visibility == Visibility.Visible && resilient.IsChecked != true ? (int)adjustment.Value : settings.AudioOffsetMs;
            if (format == "MP4" && (offset != settings.AudioOffsetMs || fps != settings.RecordingFps || mbps != settings.RecordingMbps || hardware.IsChecked != settings.HardwareVideo))
            {
                try { app.UpdateSettings(app.Settings with { RecordingFps = fps, RecordingMbps = mbps, AudioOffsetMs = offset, HardwareVideo = hardware.IsChecked == true }, false); }
                catch (Exception ex) { card.Status.Text = ex.Message; return; }
            }
            recordingLens=lens.IsChecked==true;
            showRecordingClicks = clicks.IsChecked == true;
            showRecordingKeys = keys.IsChecked == true;
            start(format == "MP4" && resilient.IsChecked == true ? "FMP4" : format, sound.IsChecked == true, microphone.IsChecked == true, countdown.IsChecked == true ? 3 : 0);
        }, primary: true));

        void Pick(string value)
        {
            format = value;
            RefreshTiming();
            rate.Content = $"目标 {fps} FPS";
            quality.Content = $"{mbps} Mbps";
            parameters.Visibility = hardware.Visibility = value == "MP4" ? Visibility.Visible : Visibility.Collapsed;
            mp4.Style = Theme(value == "MP4" ? "FloatPrimary" : "FloatGhost");
            gif.Style = Theme(value == "GIF" ? "FloatPrimary" : "FloatGhost");
            resilient.IsEnabled = sound.IsEnabled = microphone.IsEnabled = value == "MP4";
            card.Status.Text = value == "GIF"
                ? $"{area.Width} × {area.Height} 像素 · 最长边缩到 960，适合短片段"
                : $"{area.Width} × {area.Height} 像素 · 目标 {fps} FPS · {mbps} Mbps";
            card.Status.Visibility = Visibility.Visible;
        }
        mp4.Click += (_, _) => Pick("MP4");
        gif.Click += (_, _) => Pick("GIF");
        Pick("MP4");
        return card;
    }

    private static string RecordingTime(TimeSpan elapsed) => elapsed.TotalHours >= 1
        ? $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
        : $"{elapsed.Minutes:00}:{elapsed.Seconds:00}";

    private void RecordVideo(Drawing.Rectangle area, bool audio, bool microphone = false, bool fragmented = false)
    {
        // 跨屏时不再直接报错：裁到鼠标所在那块屏，能录多少录多少。
        var screen = Forms.Screen.FromRectangle(area);
        area = Drawing.Rectangle.Intersect(area, screen.Bounds);
        if (area.Width < 32 || area.Height < 32)
            throw new InvalidOperationException("录屏选区太小（至少 32 × 32 像素）；跨屏时请缩到一块显示器内。");
        string folder = ((App)Application.Current).Settings.SaveDirectory;
        Directory.CreateDirectory(folder);
        string prefix = fragmented ? "分段录屏" : "录屏";
        var options = ((App)Application.Current).Settings;
        string path = Path.Combine(folder, $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.mp4");

        var pendingPath = fragmented ? Path.ChangeExtension(path, "recording.mp4") : path;
        Recorder recorder;
        bool audioUnavailable = false;
        try
        {
            recorder = CreateRecorder(area, screen, audio, microphone, fragmented, options);
        }
        catch (Exception ex) when (audio || microphone)
        {
            if (MessageBox.Show($"音频初始化失败。{ex.Message}\n是否继续无声录制？", "录屏", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            recorder = CreateRecorder(area, screen, false, fragmented: fragmented, options: options);
            audioUnavailable = true;
        }

        string recordingStatus = audioUnavailable ? "所选音频设备不可用，正在录制画面" : "正在录制选区画面";
        var card = CreateCard("录制中", recordingStatus);
        var clock = new TextBlock
        {
            Text = "00:00", FontSize = 22, Foreground = FloatInk, FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            VerticalAlignment = VerticalAlignment.Center
        };
        var rec = new Border
        {
            Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Background = Solid(0xe0, 0x4f, 0x5f),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0)
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 0) };
        row.Children.Add(rec);
        row.Children.Add(clock);
        card.Body.Children.Add(row);
        var dpi = VisualTreeHelper.GetDpi(this);
        var outline = RecordOutline.Show(area, dpi.DpiScaleX, dpi.DpiScaleY);

        var pauseButton = IconButton(Mdl2, 0xe769, "暂停", "暂停录制", null);
        var stopButton = IconButton(Mdl2, 0xe71a, "停止", "停止", null);
        stopButton.Foreground = Brushes.Firebrick;

        var watch = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            var elapsed = watch.Elapsed;
            clock.Text = RecordingTime(elapsed);
        };
        timer.Start();

        RecordingTools? tools = null;
        bool completed = false;
        bool paused = false;
        void Finish(string? error)
        {
            Dispatcher.BeginInvoke(async () =>
            {
                if (completed)
                    return;
                completed = true;
                timer.Stop();
                watch.Stop();
                recorder.Dispose();
                outline.Close();
                tools?.Dispose();
                if (tools != null) RecordingTools.RestoreCard(card);
                if (error != null)
                {
                    card.Status.Text = "录制失败：" + error;
                    card.Status.Visibility = Visibility.Visible;
                    card.Title.Text = "录制失败";
                    card.Actions.Children.Clear();
                    card.Actions.Children.Add(CardAction("关闭", () => card.Window.Close(), primary: true));
                    return;
                }
                if (fragmented)
                {
                    try { File.Move(pendingPath, path); }
                    catch (IOException) { path = pendingPath; }
                    catch (UnauthorizedAccessException) { path = pendingPath; }
                }
                string notice = "";
                clock.Text = RecordingTime(watch.Elapsed);
                if (!fragmented && (audio || microphone) && !audioUnavailable && options.AudioOffsetMs is >= -500 and <= 500 and not 0)
                {
                    using var work = ((App)Application.Current).KeepHostedWorker();
                    card.Title.Text = "正在保存同步副本…";
                    card.Actions.IsEnabled = false;
                    try
                    {
                        var copy = Path.ChangeExtension(path, $"同步{options.AudioOffsetMs:+0;-0}ms.mp4");
                        await Task.Run(() => AudioTiming.CreateCopy(path, copy, options.AudioOffsetMs));
                        path = copy;
                        notice = "原片已保留 · ";
                    }
                    catch (Exception ex)
                    {
                        notice = $"声音偏移未应用，原片已保留。{ex.Message}\n";
                    }
                    finally { card.Actions.IsEnabled = true; }
                }
                card.Title.Text = "录制完成";
                long size = 0;
                try { size = new FileInfo(path).Length; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { notice += "文件暂不可访问 · "; }
                card.Status.Text = $"{notice}{Path.GetFileName(path)} · {FormatSize(size)} · {clock.Text}";
                card.Status.Visibility = Visibility.Visible;
                rec.Background = Solid(0x5f, 0xd0, 0x8a);
                row.IsEnabled = true;
                pauseButton.Visibility = Visibility.Collapsed;
                stopButton.Visibility = Visibility.Collapsed;
                card.Actions.Children.Clear();
                card.Actions.Children.Add(CardAction("裁剪 / 同步…", () => OpenVideoTrim(card.Window, path)));
                card.Actions.Children.Add(CardAction("打开文件", () => Run(() => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }))));
                card.Actions.Children.Add(CardAction("打开目录", () => Run(() => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }))));
                card.Actions.Children.Add(CardAction("关闭", () => card.Window.Close(), primary: true));
            });
        }
        recorder.OnRecordingFailed += (_, e) => Finish(e.Error);
        recorder.OnRecordingComplete += (_, _) => Finish(null);
        pauseButton.Click += (_, _) =>
        {
            if (paused)
            {
                recorder.Resume();
                watch.Start();
                Adorn(pauseButton, Mdl2, 0xe769, "暂停");
            }
            else
            {
                recorder.Pause();
                watch.Stop();
                Adorn(pauseButton, Mdl2, 0xe768, "继续");
            }
            paused = !paused;
            tools?.PauseInputFeedback(paused);
            rec.Opacity = paused ? .35 : 1;
            card.Status.Text = paused ? "已暂停" : recordingStatus;
        };
        stopButton.Click += (_, _) =>
        {
            stopButton.IsEnabled = false;
            pauseButton.IsEnabled = false;
            card.Status.Text = "正在写入文件…";
            recorder.Stop();
        };
        card.Window.Closing += (_, e) =>
        {
            if (!completed)
            {
                e.Cancel = true;
                if (stopButton.IsEnabled)
                {
                    stopButton.IsEnabled = false;
                    pauseButton.IsEnabled = false;
                    recorder.Stop();
                }
            }
        };
        Hide();
        try
        {
            tools = new RecordingTools(this, area, gif: false);
            tools.AttachControls(card, row, clock, pauseButton, stopButton);
            recorder.Record(pendingPath);
            ShowCard(card, area, activate: false, preferBelow: true);
        }
        catch
        {
            completed = true;
            timer.Stop();
            recorder.Dispose();
            outline.Close();
            tools?.Dispose();
            // The capture overlay was already closed when the setup card opened.
            throw;
        }
    }

    private static string FormatSize(long bytes) => bytes >= 1048576
        ? $"{bytes / 1048576.0:0.0} MB"
        : $"{Math.Max(1, bytes / 1024)} KB";

    /// <summary>围着录制区域画四条细边，避免遮住内容或被录进画面。</summary>
    private sealed class RecordOutline
    {
        private readonly List<Window> windows = [];

        public static RecordOutline Show(Drawing.Rectangle area, double scaleX, double scaleY)
        {
            var outline = new RecordOutline();
            void Bar(double left, double top, double width, double height)
            {
                var window = new Window
                {
                    WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                    ShowInTaskbar = false, Topmost = true, ResizeMode = ResizeMode.NoResize,
                    SizeToContent = SizeToContent.Manual, Left = left / scaleX, Top = top / scaleY,
                    Width = width / scaleX, Height = height / scaleY,
                    Content = new Border { Background = new SolidColorBrush(Color.FromRgb(0x4f, 0x8d, 0xff)) },
                    IsHitTestVisible = false, ShowActivated = false, Focusable = false
                };
                window.SourceInitialized += (_, _) =>
                {
                    var handle = new WindowInteropHelper(window).Handle;
                    long style = GetWindowLongPtr(handle, -20).ToInt64();
                    SetWindowLongPtr(handle, -20, (IntPtr)(style | 0x20 | 0x80 | 0x08000000));
                    SetWindowPos(handle, new IntPtr(-1), (int)left, (int)top, (int)width, (int)height, 0x0010);
                };
                window.Show();
                var hwnd = new WindowInteropHelper(window).Handle;
                SetWindowPos(hwnd, new IntPtr(-1), (int)left, (int)top, (int)width, (int)height, 0x0010);
                outline.windows.Add(window);
            }
            const double thickness = 3;
            Bar(area.Left - thickness, area.Top - thickness, area.Width + thickness * 2, thickness);
            Bar(area.Left - thickness, area.Bottom, area.Width + thickness * 2, thickness);
            Bar(area.Left - thickness, area.Top, thickness, area.Height);
            Bar(area.Right, area.Top, thickness, area.Height);
            return outline;
        }

        internal bool ClickThrough => windows.All(window =>
            (GetWindowLongPtr(new WindowInteropHelper(window).Handle, -20).ToInt64() & 0x20) != 0);

        public void Close()
        {
            foreach (var window in windows)
                window.Close();
            windows.Clear();
        }
    }

    private static bool ExcludeControlFromCapture(Window window) =>
        SetWindowDisplayAffinity(new WindowInteropHelper(window).Handle, 0x00000011);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, int dx, int dy, int data, UIntPtr extra);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    // ---------- 全局滚轮监听：长截图时用户自己滚，滚完一停就抓一屏 ----------

    private const int WhMouseLl = 14;
    private const int WmMouseWheel = 0x020A;

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseHookData
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr Extra;
    }

    private delegate IntPtr MouseHookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int id, MouseHookProc callback, IntPtr module, uint thread);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr GetModuleHandle(string? name);

    /// <summary>
    /// 挂一个低级鼠标钩子，只做一件事：把滚轮事件告诉长截图窗口。
    /// 自己模拟滚动时设 Suppressed，避免把自己的滚轮当成用户操作。
    /// </summary>
    private sealed class WheelWatcher : IDisposable
    {
        private readonly MouseHookProc callback;
        private readonly Action<int> wheeled;
        private IntPtr hook;

        public bool Suppressed { get; set; }

        public WheelWatcher(Action<int> onWheel, Func<bool> inside)
        {
            wheeled = onWheel;
            callback = (code, wParam, lParam) =>
            {
                if (code >= 0 && !Suppressed && wParam == (IntPtr)WmMouseWheel)
                {
                    var data = Marshal.PtrToStructure<MouseHookData>(lParam);
                    int delta = (short)((data.MouseData >> 16) & 0xFFFF);
                    if (delta != 0 && inside())
                    {
                        try { wheeled(delta); }
                        catch (Exception) { }
                    }
                }
                return CallNextHookEx(hook, code, wParam, lParam);
            };
            hook = SetWindowsHookEx(WhMouseLl, callback, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero)
                throw new InvalidOperationException("滚轮钩子安装失败，错误码 " + Marshal.GetLastWin32Error());
        }

        public void Dispose()
        {
            if (hook == IntPtr.Zero)
                return;
            try { UnhookWindowsHookEx(hook); }
            catch (Exception) { }
            hook = IntPtr.Zero;
        }
    }

    /// <summary>
    /// 长截图时套在选区外面的标记框：只在选区外侧画，四边各留 6px，
    /// 所以抓屏时不会把这圈框拼进图里；窗口本身点击穿透，不影响操作页面。
    /// </summary>
    private static int ValidFps(int value) => value is 15 or 24 or 30 or 60 ? value : 30;
    private static int ValidBitrate(int value) => value is 4 or 8 or 16 or 32 ? value : 8;

    private static Recorder CreateRecorder(Drawing.Rectangle area, Forms.Screen screen, bool audio = false, bool microphone = false, bool fragmented = false, DesktopSettings? options = null)
    {
        var match = Recorder.GetDisplays().FirstOrDefault(display => display.DeviceName == screen.DeviceName)
            ?? throw new InvalidOperationException("录屏组件无法识别当前显示器。");
        int width = area.Width & ~1;
        int height = area.Height & ~1;
        var source = new RecordableDisplay(match.FriendlyName, match.DeviceName)
        {
            SourceRect = new ScreenRect(area.Left - screen.Bounds.Left, area.Top - screen.Bounds.Top, width, height),
            OutputSize = new ScreenSize(width, height),
            IsCursorCaptureEnabled = true
        };
        var audioOptions = new AudioOptions { IsAudioEnabled = audio || microphone };
        if (microphone)
        {
            var microphoneDevice = Recorder.GetSystemAudioCaptureDevices().FirstOrDefault(device => device.IsDefaultDevice)
                ?? throw new InvalidOperationException("找不到默认麦克风。");
            var mic = new RecordableAudioCaptureDevice { DeviceName = microphoneDevice.DeviceName };
            if (audio)
            {
                var output = Recorder.GetSystemAudioLoopbackDevices().FirstOrDefault(device => device.IsDefaultDevice)
                    ?? throw new InvalidOperationException("找不到默认音频输出设备。");
                audioOptions.AudioSources = [mic, new RecordableAudioLoopbackDevice { DeviceName = output.DeviceName }];
            }
            else
                audioOptions.AudioSources = [mic];
        }
        return Recorder.CreateRecorder(new RecorderOptions
        {
            SourceOptions = new SourceOptions { RecordingSources = [source] },
            AudioOptions = audioOptions,
            VideoEncoderOptions = new VideoEncoderOptions
            {
                Encoder = new H264VideoEncoder { BitrateMode = H264BitrateControlMode.UnconstrainedVBR },
                Framerate = ValidFps(options?.RecordingFps ?? 30), Bitrate = ValidBitrate(options?.RecordingMbps ?? 8) * 1_000_000,
                IsHardwareEncodingEnabled = options?.HardwareVideo == true,
                IsFixedFramerate = true, IsLowLatencyEnabled = true,
                IsMp4FastStartEnabled = !fragmented, IsFragmentedMp4Enabled = fragmented
            },
            OutputOptions = new OutputOptions { RecorderMode = RecorderMode.Video }
        });
    }

    // ---------- 长截图 ----------

    private async void StartLongCapture()
    {
        try
        {
            await StartLongCaptureCore();
        }
        catch (Exception ex)
        {
            // async void 里的异常没人接，这里兜住，别让整个截图窗口跟着挂掉。
            Show();
            ShowError("长截图失败", ex.Message);
        }
    }

    /// <summary>把长截图 / 录屏的关键节点记一行日志，出问题时有据可查。</summary>
    private static void LogAction(string message) => DiagnosticsLog.Record(message);

    private async Task StartLongCaptureCore()
    {
        var area = ScreenSelection();
        LogAction($"长截图：选区 {area.Left},{area.Top} {area.Width}×{area.Height}");
        if (area.Width < 64 || area.Height < 64)
        {
            Show();
            ShowError("长截图", "选区太小了，长截图至少需要 64 × 64 像素。");
            return;
        }
        Hide();
        await System.Threading.Tasks.Task.Delay(150);
        BitmapSource previous;
        try { previous = DesktopFrame.Read(area); }
        catch (Exception ex) { Show(); ShowError("长截图失败", ex.Message); return; }

        var strips = new List<BitmapSource> { previous };
        var screens = new List<OverlapSamples> { SampleOverlap(previous) };
        int stitchedHeight = area.Height;

        // 屏幕外面套一圈蓝框：截图区域一眼能看见，框本身画在选区之外，不会被拼进图里。
        var dpi = VisualTreeHelper.GetDpi(this);
        var region = RecordOutline.Show(area, dpi.DpiScaleX, dpi.DpiScaleY);

        var card = CreateCard("长截图", "滚轮往下滚，停手自动拼接");
        var preview = new Image { Stretch = Stretch.Uniform };
        var previewFrame = new Border
        {
            Child = preview, Width = 170, Height = 236, CornerRadius = new CornerRadius(10),
            Background = Solid(0x0d, 0x10, 0x16), BorderBrush = FloatBorder, BorderThickness = new Thickness(1),
            Padding = new Thickness(3), Margin = new Thickness(0, 0, 14, 0), Cursor = Cursors.Hand,
            ToolTip = "点击查看整张长图"
        };
        var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Width = 148 };
        var sizeText = new TextBlock
        {
            Text = $"{area.Width} × {area.Height}", FontSize = 11, Foreground = FloatMuted,
            FontFamily = new FontFamily("Cascadia Mono, Consolas")
        };
        var countText = new TextBlock
        {
            Text = "1 屏", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = FloatInk,
            Margin = new Thickness(0, 6, 0, 0)
        };
        var heightText = new TextBlock
        {
            Text = $"{stitchedHeight} px", FontSize = 12.5, Foreground = FloatAccent,
            Margin = new Thickness(0, 2, 0, 0), FontFamily = new FontFamily("Cascadia Mono, Consolas")
        };
        var hint = new TextBlock
        {
            Text = "把鼠标放蓝框里滚轮往下滚，停手就自动接一屏", FontSize = 10.5,
            Foreground = Solid(0x6c, 0x73, 0x88), Margin = new Thickness(0, 10, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        meta.Children.Add(sizeText);
        meta.Children.Add(countText);
        meta.Children.Add(heightText);
        meta.Children.Add(hint);
        var body = new StackPanel { Orientation = Orientation.Horizontal };
        body.Children.Add(previewFrame);
        body.Children.Add(meta);
        card.Body.Children.Add(body);
        BitmapSource? savedResult = null;
        previewFrame.MouseLeftButtonUp += (_, _) => Run(() => ShowLongPreview(savedResult ?? Compose(), area));

        void UpdatePreview()
        {
            double scale = Math.Min(162d / area.Width, 228d / Math.Max(1, stitchedHeight));
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                double y = 0;
                foreach (var strip in strips)
                {
                    dc.DrawImage(strip, new Rect(0, y, area.Width * scale, strip.PixelHeight * scale));
                    y += strip.PixelHeight * scale;
                }
            }
            var bitmap = new RenderTargetBitmap(Math.Max(1, (int)(area.Width * scale)),
                Math.Max(1, (int)(stitchedHeight * scale)), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            preview.Source = bitmap;
            countText.Text = $"{strips.Count} 屏";
            heightText.Text = $"{stitchedHeight} px";
        }
        UpdatePreview();

        var wheelTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(240) };
        var scrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        bool autoScroll = false;
        bool busy = false;
        int idle = 0;
        var autoButton = CardAction("自动滚动");
        var stepButton = CardAction("追加一屏");
        var undoButton = CardAction("撤销一屏");
        undoButton.IsEnabled = false;

        void PauseAuto(string message)
        {
            autoScroll = false;
            scrollTimer.Stop();
            autoButton.Content = "自动滚动";
            card.Status.Text = message;
            card.Status.Visibility = Visibility.Visible;
        }

        // 钩子只认选区里的滚轮；向上滚不动画面，直接提示。
        LogAction($"长截图：钩子准备挂载，选区 {area.Left},{area.Top} {area.Width}×{area.Height}");
        var watcher = new WheelWatcher(delta =>
        {
            LogAction($"长截图：收到滚轮 {delta}，光标在选区内");
            if (delta > 0)
            {
                card.Status.Text = "向上滚了：长截图只往下接，回到上一屏再往下滚。";
                card.Status.Visibility = Visibility.Visible;
                return;
            }
            if (autoScroll)
                PauseAuto("检测到手动滚动，已停掉自动滚动。");
            wheelTimer.Stop();
            wheelTimer.Start();
            card.Status.Text = "正在拼接…";
            card.Status.Visibility = Visibility.Visible;
        }, () => area.Contains(Forms.Cursor.Position));

        // 用户自己滚轮：停手 240ms 才抓，避免滚动过程中抓到糊图。
        wheelTimer.Tick += (_, _) =>
        {
            wheelTimer.Stop();
            if (busy)
                return;
            Append(manual: false);
        };
        scrollTimer.Tick += async (_, _) =>
        {
            if (busy)
                return;
            busy = true;
            try
            {
                // 把光标放到区域中间，滚轮事件就发给这块屏幕下面的窗口。
                SetCursorPos(area.Left + area.Width / 2, area.Top + area.Height / 2);
                watcher.Suppressed = true;
                try { mouse_event(0x0800, 0, 0, -360, UIntPtr.Zero); }
                finally { watcher.Suppressed = false; }
                await System.Threading.Tasks.Task.Delay(360);
                if (!autoScroll || !card.Window.IsVisible) return;
                idle = Append(manual: false) ? 0 : idle + 1;
                if (idle >= 3)
                    PauseAuto("到底了：这个窗口已经滚不动。点「保存」收工；要接着截就自己往下滚，会自动接上。");
            }
            finally
            {
                busy = false;
            }
        };

        autoButton.Click += (_, _) =>
        {
            if (autoScroll)
            {
                PauseAuto("已暂停自动滚动。自己往下滚，停手就自动接一屏。");
            }
            else
            {
                autoScroll = true;
                idle = 0;
                autoButton.Content = "暂停自动滚动";
                scrollTimer.Start();
                card.Status.Text = "正在自动滚动拼接，滚到底会自己停。";
                card.Status.Visibility = Visibility.Visible;
            }
        };

        bool Append(bool manual)
        {
            if (screens.Count == 0 || !card.Window.IsVisible) return false;
            try
            {
                var next = DesktopFrame.Read(area);
                var samples = SampleOverlap(next);
                int overlap = FindOverlap(screens[^1], samples);
                LogAction($"长截图：拼接 overlap={overlap} 区域高={area.Height} 已接={strips.Count} 屏");
                if (overlap == area.Height)
                {
                    if (manual)
                    {
                        card.Status.Text = "画面没有变化，先滚动页面。";
                        card.Status.Visibility = Visibility.Visible;
                    }
                    return false;
                }
                if (overlap < 0)
                {
                    card.Status.Text = "这段内容接不上，请回到上一屏的位置再滚动。";
                    card.Status.Visibility = Visibility.Visible;
                    return false;
                }
                if ((long)(stitchedHeight + area.Height - overlap) * area.Width > 70_000_000)
                {
                    PauseAuto("已达到 7000 万像素上限，请先保存。");
                    return false;
                }
                var cropped = new CroppedBitmap(next, new Int32Rect(0, overlap, area.Width, area.Height - overlap));
                var added = CopyBitmapPixels(cropped);
                added.Freeze();
                strips.Add(added);
                screens.Add(samples);
                stitchedHeight += added.PixelHeight;
                undoButton.IsEnabled = true;
                card.Status.Text = $"已拼到 {strips.Count} 屏 · 上一屏重叠 {overlap} px";
                card.Status.Visibility = Visibility.Visible;
                UpdatePreview();
                return true;
            }
            catch (Exception ex)
            {
                PauseAuto(ex.Message);
                return false;
            }
        }

        stepButton.Click += (_, _) => Append(manual: true);
        undoButton.Click += (_, _) =>
        {
            if (strips.Count <= 1)
                return;
            stitchedHeight -= strips[^1].PixelHeight;
            strips.RemoveAt(strips.Count - 1);
            screens.RemoveAt(screens.Count - 1);
            undoButton.IsEnabled = strips.Count > 1;
            card.Status.Text = "已撤销上一屏";
            UpdatePreview();
        };

        BitmapSource Compose() => JoinStrips(strips, area.Width, stitchedHeight);

        var copyButton = CardAction("复制", () =>
        {
            wheelTimer.Stop();
            scrollTimer.Stop();
            autoScroll = false;
            autoButton.Content = "自动滚动";
            try
            {
                Clipboard.SetImage(Compose());
                card.Window.Close();
            }
            catch (Exception ex) { PauseAuto("复制失败：" + ex.Message); }
        });
        var saveButton = CardAction("保存", () =>
        {
            wheelTimer.Stop();
            scrollTimer.Stop();
            autoScroll = false;
            autoButton.Content = "自动滚动";
            string folder = ((App)Application.Current).Settings.SaveDirectory;
            try
            {
                var image = Compose();
                Directory.CreateDirectory(folder);
                string extension = ((App)Application.Current).Settings.ImageFormat;
                string path = Path.Combine(folder, $"长截图_{DateTime.Now:yyyyMMdd_HHmmss}.{extension}");
                WriteImage(image, path);
                savedResult = image;
                // The saved result is final. Do not retain every source frame or keep appending.
                watcher.Dispose();
                strips.Clear();
                screens.Clear();
                autoButton.IsEnabled = stepButton.IsEnabled = undoButton.IsEnabled = false;
                card.Status.Text = "已保存 " + Path.GetFileName(path);
                card.Status.Visibility = Visibility.Visible;
                card.Actions.Children.Clear();
                card.Actions.Children.Add(CardAction("打开目录",
                    () => Run(() => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }))));
                card.Actions.Children.Add(CardAction("另存为…", () =>
                {
                    var dialog = ExportDialog("PNG 图片|*.png", $"长截图_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                    if (dialog.ShowDialog(card.Window) == true)
                        WriteImage(image, dialog.FileName);
                }));
                card.Actions.Children.Add(CardAction("关闭", () => card.Window.Close(), primary: true));
            }
            catch (Exception ex)
            {
                card.Status.Text = "保存失败：" + ex.Message;
                card.Status.Visibility = Visibility.Visible;
            }
        }, primary: true);
        var operations = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        autoButton.Margin = new Thickness(0, 0, 7, 0);
        stepButton.Margin = new Thickness(0, 0, 7, 0);
        undoButton.Margin = new Thickness(0, 0, 0, 0);
        operations.Children.Add(autoButton);
        operations.Children.Add(stepButton);
        operations.Children.Add(undoButton);
        card.Body.Children.Add(operations);
        card.Actions.Children.Add(CardAction("剪掉中段…", () => Run(() => EditImageCopy(card.Window, Compose(), "长截图_剪段.png"))));
        card.Actions.Children.Add(copyButton);
        card.Actions.Children.Add(saveButton);
        card.Window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) card.Window.Close();
        };
        card.Window.Closed += (_, _) =>
        {
            autoScroll = false;
            wheelTimer.Stop();
            scrollTimer.Stop();
            watcher.Dispose();
            region?.Close();
        };
        ShowCard(card, area, activate: false);
        // 默认等你滚：滚轮停手就接一屏，谁家的滚动都吃得准；想省事再点「自动滚动」。
        autoButton.Content = "自动滚动";
        card.Status.Text = "把鼠标放到蓝框里，用滚轮往下滚，停一下就自动接一屏";
        card.Status.Visibility = Visibility.Visible;
        ContinuesInMediaWindow = true;
        Close();
    }

    /// <summary>点击预览看整张长图，按比例放进屏幕，Esc 关闭。</summary>
    private void ShowLongPreview(BitmapSource image, Drawing.Rectangle area)
    {
        var screen = Forms.Screen.FromRectangle(area).WorkingArea;
        double maxWidth = screen.Width * 0.7;
        double maxHeight = screen.Height * 0.82;
        double scale = Math.Min(1, Math.Min(maxWidth / image.PixelWidth, maxHeight / image.PixelHeight));
        var view = new Image
        {
            Source = image, Stretch = Stretch.Uniform,
            Width = Math.Max(1, image.PixelWidth * scale), Height = Math.Max(1, image.PixelHeight * scale)
        };
        var frame = new Border
        {
            Child = view, CornerRadius = new CornerRadius(10), ClipToBounds = true,
            Background = Solid(0x0b, 0x0d, 0x12), BorderBrush = FloatBorder, BorderThickness = new Thickness(1),
            Padding = new Thickness(6)
        };
        var caption = new TextBlock
        {
            Text = $"长截图 · {image.PixelWidth} × {image.PixelHeight} · Esc 关闭",
            FontSize = 11, Foreground = FloatMuted, Margin = new Thickness(0, 0, 0, 8)
        };
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(caption);
        panel.Children.Add(frame);
        var window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ShowInTaskbar = false, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new Border
            {
                Child = panel, CornerRadius = new CornerRadius(16),
                Background = new LinearGradientBrush(Color.FromRgb(0x1a, 0x1e, 0x2a), Color.FromRgb(0x11, 0x14, 0x1c), 90),
                BorderBrush = Solid(0x2e, 0x35, 0x45), BorderThickness = new Thickness(1)
                // 窗口按内容自适应，外阴影会被裁成硬黑边，只留描边。
            }
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                window.Close();
                e.Handled = true;
            }
        };
        window.Loaded += (_, _) => window.Activate();
        window.Show();
    }

    private sealed record OverlapSamples(int Height, int Columns, byte[] Pixels);

    // Copy directly into the final bitmap. No intermediate drawing scene or GPU surface.
    private static BitmapSource JoinStrips(IReadOnlyList<BitmapSource> strips, int width, int height)
    {
        if (width < 1 || height < 1 || (long)width * height > 70_000_000)
            throw new InvalidOperationException("长截图超出尺寸限制。");
        var canvas = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
        int y = 0;
        canvas.Lock();
        try
        {
            foreach (var strip in strips)
            {
                if (strip.PixelWidth != width || strip.PixelHeight > height - y)
                    throw new InvalidOperationException("长截图分片大小不匹配。");
                var source = strip.Format == PixelFormats.Bgr32 ? strip
                    : new FormatConvertedBitmap(strip, PixelFormats.Bgr32, null, 0);
                int stride = canvas.BackBufferStride;
                source.CopyPixels(new Int32Rect(0, 0, width, source.PixelHeight),
                    IntPtr.Add(canvas.BackBuffer, checked(stride * y)), checked(stride * source.PixelHeight), stride);
                y += source.PixelHeight;
            }
            if (y != height) throw new InvalidOperationException("长截图分片不完整。");
            canvas.AddDirtyRect(new Int32Rect(0, 0, width, height));
        }
        finally { canvas.Unlock(); }
        canvas.Freeze();
        return canvas;
    }

    private static OverlapSamples SampleOverlap(BitmapSource image)
    {
        var source = image.Format == PixelFormats.Bgr32 || image.Format == PixelFormats.Bgra32
            ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int width = source.PixelWidth;
        int height = source.PixelHeight;
        int start = width / 10;
        int end = (int)Math.Ceiling(width * .9);
        int step = Math.Max(1, width / 16);
        int columns = (end - start + step - 1) / step;
        int columnBytes = checked(height * 4);
        var pixels = new byte[checked(columnBytes * columns)];
        for (int column = 0; column < columns; column++)
            source.CopyPixels(new Int32Rect(start + column * step, 0, 1, height), pixels, 4, column * columnBytes);
        return new OverlapSamples(height, columns, pixels);
    }

    private static int FindOverlap(BitmapSource previous, BitmapSource next) =>
        FindOverlap(SampleOverlap(previous), SampleOverlap(next));

    private static int FindOverlap(OverlapSamples previous, OverlapSamples next)
    {
        int height = previous.Height;
        byte[] p = previous.Pixels;
        byte[] q = next.Pixels;
        int minOverlap = Math.Max(12, height / 8);
        int best = -1;
        double error = 9;
        for (int overlap = height; overlap >= minOverlap; overlap--)
        {
            double difference = 0;
            int samples = 0;
            for (int y = 0; y < overlap; y += Math.Max(1, overlap / 24))
            {
                for (int column = 0; column < previous.Columns; column++)
                {
                    int second = (column * height + y) * 4;
                    int first = second + (height - overlap) * 4;
                    difference += Math.Abs(p[first] - q[second]) + Math.Abs(p[first + 1] - q[second + 1])
                        + Math.Abs(p[first + 2] - q[second + 2]);
                    samples += 3;
                }
            }
            if (samples > 0 && difference / samples < error)
            {
                best = overlap;
                error = difference / samples;
                if (error == 0)
                    break;
            }
        }
        return best;
    }
}
