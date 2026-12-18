using System.Linq;
using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Kakapia;

internal enum CaptureMode { Standard, Scroll, Recording, TextRecognition, FullTranslation }
internal enum TranslationAction { Open, Selection, Replace }

public partial class App : Application
{
    private const int HotkeyId = 1;
    private const int TranslationHotkeyId = 10;
    private readonly bool[] translationHotkeys = new bool[Enum.GetValues<TranslationAction>().Length];
    private bool selectionTranslationBusy;
    private const string InstanceName = @"Local\CaptureDesk.Desktop";
    private const string ShowEventName = @"Local\CaptureDesk.ShowDashboard";
    private Mutex? instance;
    private EventWaitHandle? showEvent;
    private RegisteredWaitHandle? showWait;
    private Forms.NotifyIcon? tray;
    private System.Drawing.Icon? trayIcon;
    private HwndSource? messages;
    private CaptureWindow? capture;
    private Dashboard? dashboard;
    private bool startingCapture;
    private bool registered;
    internal DesktopSettings Settings { get; private set; } = new();
    internal bool HotkeyReady => registered;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception error) DiagnosticsLog.Record("crash", error);
        };
        if (e.Args.Length >= 2 && e.Args[0] == "--verify")
        {
            Shutdown(CaptureWindow.Verify(e.Args[1]));
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--netcheck")
        {
            Shutdown(CaptureWindow.NetCheck(e.Args[1], DesktopSettings.Read()));
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--longtest")
        {
            LongCaptureProbe.Run(e.Args[1], Shutdown);
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--displays")
        {
            Shutdown(CaptureWindow.DisplayReport(e.Args[1]));
            return;
        }
        if (e.Args.Length == 3 && e.Args[0] == "--wxcheck")
        {
            Shutdown(CaptureWindow.WeChatCheck(e.Args[1], e.Args[2]));
            return;
        }
        var hostedStartup = e.Args.Length == 2 && e.Args[0] == "--hosted" ? e.Args[1] : null;
        instance = new Mutex(true, InstanceName, out bool firstInstance);
        if (!firstInstance)
        {
            instance.Dispose();
            instance = null;
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out var running))
            {
                using (running) running.Set();
            }
            else
                MessageBox.Show("kakapia 已经在运行。请从通知区域打开主窗口，或退出旧版后重开。", "kakapia");
            Shutdown();
            return;
        }

        // Only the explicit capture hotkey may sample desktop pixels during startup.
        if (hostedStartup == "1")
        {
            var bounds = Forms.SystemInformation.VirtualScreen;
            firstFrame = Task.Run(() => new DesktopFrame(bounds, DesktopFrame.Read(bounds)));
        }
        // Read and decrypt the settings while the UI thread prepares the native message window.
        var loadingSettings = Task.Run(() =>
        {
            UserData.Migrate(UserData.Parent);
            try { SettingsBackup.ApplyPending(UserData.Root); }
            catch (Exception ex)
            {
                DiagnosticsLog.Record("restore", ex);
                Dispatcher.BeginInvoke(() => MessageBox.Show("配置恢复失败，请检查备份文件或取消待恢复任务。", "kakapia"));
            }
            return DesktopSettings.Read();
        });
        showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        showWait = ThreadPool.RegisterWaitForSingleObject(showEvent,
            (_, _) => Dispatcher.BeginInvoke(ShowDashboard), null, Timeout.Infinite, false);
        string messageWindow = hostedStartup == null ? "kakapiaHotkey" : $"kakapia.Worker.{Environment.ProcessId}";
        // A default HwndSource includes WS_VISIBLE and can take foreground on a cold hotkey launch.
        messages = new HwndSource(new HwndSourceParameters(messageWindow)
        {
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE
            WindowStyle = 0,
            ExtendedWindowStyle = 0x08000000 // WS_EX_NOACTIVATE
        });
        try
        {
            Settings = loadingSettings.GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException
            or System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("无法读取或迁移配置：" + ex.Message, "kakapia");
            Shutdown(1);
            return;
        }
        if (!Settings.SaveDirectoryChosen)
        {
            try { Directory.CreateDirectory(Settings.SaveDirectory); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                System.Diagnostics.Trace.TraceWarning("Default pictures directory unavailable: {0}", ex.Message);
            }
        }
        ApplyTheme(e.Args);
        messages.AddHook(OnMessage);
        registered = Register(Settings);
        RegisterTranslationHotkeys();
        if (hostedStartup != null)
        {
            StartHostedWorker(hostedStartup);
            return;
        }

        trayIcon = CreateTrayIcon();
        tray = new Forms.NotifyIcon { Icon = trayIcon, ContextMenuStrip = new Forms.ContextMenuStrip(), Visible = true };
        UpdateTrayText();
        tray.ContextMenuStrip.Items.Add("打开 kakapia", null, (_, _) => Dispatcher.BeginInvoke(ShowDashboard));
        tray.ContextMenuStrip.Items.Add("开始截图", null, (_, _) => Dispatcher.BeginInvoke((Action)BeginCapture));
        tray.ContextMenuStrip.Items.Add("打开翻译", null, (_, _) => Dispatcher.BeginInvoke(() => RunTranslation(TranslationAction.Open)));
        tray.ContextMenuStrip.Items.Add("打开保存目录", null, (_, _) => Dispatcher.BeginInvoke(OpenFolder));
        tray.ContextMenuStrip.Items.Add(new Forms.ToolStripSeparator());
        tray.ContextMenuStrip.Items.Add("退出", null, (_, _) => Shutdown());
        tray.DoubleClick += (_, _) => Dispatcher.BeginInvoke(ShowDashboard);

        if (Array.Exists(e.Args, arg => arg == "--capture"))
            Dispatcher.BeginInvoke((Action)BeginCapture);
        else if (Settings.OpenDashboard)
            ShowDashboard();
    }

    private static System.Drawing.Icon CreateTrayIcon()
    {
        var resource = GetResourceStream(new Uri("pack://application:,,,/Assets/kakapia.ico"));
        using var stream = resource.Stream;
        using var icon = new System.Drawing.Icon(stream, 32, 32);
        return (System.Drawing.Icon)icon.Clone();
    }

    internal void ShowTranslationSettings()
    {
        ShowDashboard();
        dashboard!.OpenTranslationSettings();
    }

    private void ShowDashboard()
    {
        if (dashboard == null)
        {
            dashboard = new Dashboard(this);
            dashboard.Closed += (_, _) => dashboard = null;
        }
        else
            dashboard.RefreshStatus();
        dashboard.Show();
        if (dashboard.WindowState == WindowState.Minimized)
            dashboard.WindowState = WindowState.Normal;
        dashboard.Activate();
    }

    private Task<DesktopFrame>? firstFrame;

    internal void BeginCapture() => BeginCapture(CaptureMode.Standard);

    internal async void BeginCapture(CaptureMode mode) => await BeginCaptureAsync(mode);

    private async Task BeginCaptureAsync(CaptureMode mode)
    {
        if (startingCapture)
            return;
        if (capture != null)
        {
            capture.Activate();
            return;
        }
        startingCapture = true;
        Dashboard? minimized = dashboard;
        WindowState? restoreState = null;
        try
        {
            var screen = mode == CaptureMode.FullTranslation
                ? Forms.Screen.FromPoint(Forms.Cursor.Position) : null;
            if (minimized is { IsVisible: true } && minimized.WindowState != WindowState.Minimized)
            {
                restoreState = minimized.WindowState;
                var hwnd = new WindowInteropHelper(minimized).Handle;
                const int transitionsForcedDisabled = 3;
                int disabled = 1;
                bool fast = DwmSetWindowAttribute(hwnd, transitionsForcedDisabled, ref disabled, sizeof(int)) == 0;
                try
                {
                    minimized.WindowState = WindowState.Minimized;
                    if (!fast || await Task.Run(DwmFlush) != 0) await Task.Delay(140);
                }
                finally
                {
                    if (fast)
                    {
                        disabled = 0;
                        DwmSetWindowAttribute(hwnd, transitionsForcedDisabled, ref disabled, sizeof(int));
                    }
                }
            }
            var bounds = screen?.Bounds ?? Forms.SystemInformation.VirtualScreen;
            var startup = firstFrame;
            firstFrame = null;
            var pixels = startup ?? Task.Run(() => new DesktopFrame(bounds, DesktopFrame.Read(bounds)));
            var targets = mode == CaptureMode.FullTranslation ? null : WindowTargets.Read(bounds);
            var frame = await pixels;
            if (frame.Bounds != bounds) frame = await Task.Run(() => new DesktopFrame(bounds, DesktopFrame.Read(bounds)));
            var overlay = new CaptureWindow(frame, mode, targets: targets);
            capture = overlay;
            overlay.Closed += (_, _) =>
            {
                capture = null;
                KeepWarm();
                if (!overlay.ContinuesInMediaWindow)
                    RestoreDashboard();
            };
            // Keep the desktop-sized HWND out of composition until the captured frame is ready.
            overlay.SourceInitialized += (_, _) =>
            {
                var handle = new WindowInteropHelper(overlay).Handle;
                const int disableTransitions = 3, cloak = 13;
                int on = 1;
                DwmSetWindowAttribute(handle, disableTransitions, ref on, sizeof(int));
                if (DwmSetWindowAttribute(handle, cloak, ref on, sizeof(int)) != 0) return;
                var fallback = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                void Reveal(object? sender, EventArgs args)
                {
                    fallback.Stop();
                    overlay.ContentRendered -= Reveal;
                    overlay.Closed -= Reveal;
                    if (!overlay.IsVisible) return;
                    int off = 0;
                    if (DwmSetWindowAttribute(handle, cloak, ref off, sizeof(int)) != 0)
                        overlay.Close();
                }
                overlay.ContentRendered += Reveal;
                overlay.Closed += Reveal;
                fallback.Tick += Reveal;
                fallback.Start();
            };
            overlay.Show();
        }
        catch (Exception ex)
        {
            capture = null;
            RestoreDashboard();
            MessageBox.Show(ex.Message, "截图失败");
        }
        finally { startingCapture = false; }

        void RestoreDashboard()
        {
            if (restoreState is { } state && minimized == dashboard
                && minimized is { IsVisible: true, WindowState: WindowState.Minimized })
                minimized.WindowState = state;
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void RegisterTranslationHotkeys()
    {
        for (int i = 0; i < translationHotkeys.Length; i++)
            translationHotkeys[i] = RegisterTranslationHotkey((TranslationAction)i, Settings.TranslationHotkey((TranslationAction)i));
    }

    private bool RegisterTranslationHotkey(TranslationAction action, HotkeyBinding binding) =>
        messages != null && binding.Enabled && RegisterHotKey(messages.Handle, TranslationHotkeyId + (int)action,
            binding.Modifiers | 0x4000, (uint)binding.Key);

    internal void SetTranslationHotkey(TranslationAction action, HotkeyBinding binding)
    {
        int index = (int)action;
        var previous = Settings.TranslationHotkey(action);
        if (binding == previous && (!binding.Enabled || translationHotkeys[index]))
            return;
        if (binding.Enabled && (binding == new HotkeyBinding(Settings.Modifiers, Settings.VirtualKey)
            || Array.Exists(Enum.GetValues<TranslationAction>(), other => other != action && Settings.TranslationHotkey(other) == binding)))
            throw new InvalidOperationException($"{binding.Label} 已分配给 kakapia 中的其他功能。");

        if (translationHotkeys[index] && messages != null)
            UnregisterHotKey(messages.Handle, TranslationHotkeyId + index);
        try
        {
            translationHotkeys[index] = RegisterTranslationHotkey(action, binding);
            if (binding.Enabled && !translationHotkeys[index])
                throw new InvalidOperationException($"{binding.Label} 当前不可用，可能已被其他应用占用。");
            var map = new Dictionary<TranslationAction, HotkeyBinding>(Settings.TranslationHotkeys) { [action] = binding };
            UpdateSettings(Settings with { TranslationHotkeys = map }, notifyDashboard: false);
        }
        catch
        {
            if (translationHotkeys[index] && messages != null)
                UnregisterHotKey(messages.Handle, TranslationHotkeyId + index);
            translationHotkeys[index] = RegisterTranslationHotkey(action, previous);
            throw;
        }
        finally { dashboard?.RefreshStatus(); }
    }
    internal bool TranslationHotkeyReady(TranslationAction action) => translationHotkeys[(int)action];

    internal async void RunTranslation(TranslationAction action, bool fromDashboard = false)
    {
        var display = TranslationDisplay();
        translationNotice?.Close();
        if (action == TranslationAction.Open)
        {
            ShowTranslationWindow(display: display);
            return;
        }

        if (selectionTranslationBusy)
            return;
        selectionTranslationBusy = true;
        string title = action == TranslationAction.Replace ? "替换翻译" : "划词翻译";
        try
        {
            if (fromDashboard)
            {
                if (dashboard != null)
                    dashboard.WindowState = WindowState.Minimized;
                await Task.Delay(160);
                display = TranslationDisplay();
            }
            if (action == TranslationAction.Selection)
            {
                var read = SelectedText.ReadSelectionAsync();
                // Prepare controls while UI Automation reads the source. Do not create an HWND yet.
                TranslationWindow? prepared = null;
                try
                {
                    if (!read.IsCompleted) prepared = TakeWindow(true);
                    var (text, source) = await read;
                    ShowTranslationWindow(selection: text, target: source, display: display, prepared: prepared);
                    prepared = null;
                }
                finally { prepared?.Close(); }
                return;
            }

            var target = SelectedText.Foreground();
            string original = await SelectedText.CopyAsync(target, strictFocus: true);
            string translated = await RemoteServices.TranslateSelectedAsync(TranslationChoices.ForSingleMode(Settings, replace: true), original);
            if (!string.Equals(original, translated, StringComparison.Ordinal))
                await SelectedText.PasteAsync(target, original, translated);
        }
        catch (SelectedText.FocusChangedException)
        {
            if (action == TranslationAction.Replace)
                ShowTranslationNotice("已取消替换，原窗口或输入焦点已改变。");
            else
                ShowTranslationNotice("未读取到选中文字，请保持原窗口在前台再试。");
        }
        catch (Exception ex)
        {
            if (action is TranslationAction.Selection or TranslationAction.Replace)
                ShowTranslationNotice(ex.Message);
            else
                MessageBox.Show(ex.Message, "kakapia · " + title);
        }
        finally { selectionTranslationBusy = false; }
    }

    private Window? translationNotice;

    private void ShowTranslationNotice(string message)
    {
        translationNotice?.Close();
        var screen = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
        var notice = new Window
        {
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
            ResizeMode = ResizeMode.NoResize, Topmost = true, Focusable = false,
            IsHitTestVisible = false, SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0,
            Background = System.Windows.Media.Brushes.Transparent, AllowsTransparency = true,
            Content = new System.Windows.Controls.Border
            {
                Background = System.Windows.Media.Brushes.Black,
                BorderBrush = System.Windows.Media.Brushes.SlateGray, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9), Padding = new Thickness(15, 10, 15, 10),
                Child = new System.Windows.Controls.TextBlock
                {
                    Text = message, FontSize = 13, Foreground = System.Windows.Media.Brushes.White
                }
            }
        };
        notice.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(notice).Handle;
            const int extendedStyle = -20;
            const long transparent = 0x20, noActivate = 0x08000000;
            long style = GetWindowLongPtr(handle, extendedStyle).ToInt64();
            SetWindowLongPtr(handle, extendedStyle, (IntPtr)(style | transparent | noActivate));
        };
        notice.Loaded += (_, _) =>
        {
            var corner = notice.PointFromScreen(new Point(screen.Right - 16, screen.Bottom - 18));
            notice.Left += corner.X - notice.ActualWidth;
            notice.Top += corner.Y - notice.ActualHeight;
        };
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) => notice.Close();
        notice.Closed += (_, _) =>
        {
            timer.Stop();
            if (translationNotice == notice) translationNotice = null;
        };
        translationNotice = notice;
        notice.Show();
        timer.Start();
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    private static Forms.Screen TranslationDisplay()
    {
        var source = SelectedText.Foreground().Window;
        return source == IntPtr.Zero ? Forms.Screen.FromPoint(Forms.Cursor.Position) : Forms.Screen.FromHandle(source);
    }

    internal TranslationWindow ShowTranslationWindow(bool activate = true, string? selection = null,
        SelectedText.Target? target = null, Forms.Screen? display = null, TranslationWindow? prepared = null)
    {
        // Re-resolve the device after asynchronous text acquisition (dock / DPI changes).
        var area = (display == null ? TranslationDisplay() :
            Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == display.DeviceName)
                ?? TranslationDisplay()).WorkingArea;
        var window = prepared ?? TakeWindow(selection != null);
        window.ShowActivated = activate;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.WindowState = WindowState.Normal;
        double scale = CaptureWindow.MonitorDpi(area) / 96.0;
        var open = Windows.OfType<TranslationWindow>()
            .Where(other => other != window && other.IsVisible && other.WindowState != WindowState.Minimized)
            .Select(other => other.PointToScreen(new Point())).ToArray();
        var bounds = TranslationBounds(area, scale, Math.Max(570,window.Width), Math.Max(554,window.Height), open);
        window.MinWidth = Math.Min(480, bounds.Width / scale);
        window.MinHeight = Math.Min(380, bounds.Height / scale);
        window.Width = bounds.Width / scale;
        window.Height = bounds.Height / scale;
        if (selection != null) window.TranslateSelection(selection, target);
        // Position the hidden HWND in physical desktop pixels, including negative monitor origins.
        var handle = new WindowInteropHelper(window).EnsureHandle();
        const uint noActivateOrZOrder = 0x0010 | 0x0004;
        if (!SetWindowPos(handle, IntPtr.Zero, bounds.Left, bounds.Top, bounds.Width, bounds.Height, noActivateOrZOrder))
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        bool reused = window.IsLoaded;
        if (activate && !reused)
        {
            var previous = SelectedText.Foreground().Window;
            bool activated = false;
            window.Activated += MarkActivated;
            window.ContentRendered += AfterFirstFrame;
            void MarkActivated(object? sender, EventArgs args) => activated |= SelectedText.Foreground().Window == handle;
            void AfterFirstFrame(object? sender, EventArgs args)
            {
                window.ContentRendered -= AfterFirstFrame;
                window.Activated -= MarkActivated;
                // Do not pull focus back if the user has already switched applications.
                if (!activated && window.IsVisible && SelectedText.Foreground().Window == previous)
                    RaiseTranslationWindow(handle);
            }
        }
        window.Show();
        if (activate && reused) window.Activate();
        if (activate && SelectedText.Foreground().Window != handle)
            SetForegroundWindow(handle);
        return window;
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    private static void RaiseTranslationWindow(IntPtr handle)
    {
        const uint keepBounds = 0x0001 | 0x0002 | 0x0200; // NOSIZE | NOMOVE | NOOWNERZORDER
        SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, keepBounds);
        if (SetForegroundWindow(handle) || SelectedText.Foreground().Window == handle) return;

        // After a simulated copy Windows may deny keyboard focus. Raise the window
        // once, returning it immediately to the ordinary window band.
        const uint noActivate = keepBounds | 0x0010;
        if (SetWindowPos(handle, new IntPtr(-1), 0, 0, 0, 0, noActivate))
            SetWindowPos(handle, new IntPtr(-2), 0, 0, 0, 0, noActivate);
    }

    internal static System.Drawing.Rectangle TranslationBounds(System.Drawing.Rectangle area, double scale,
        double width, double height, Point[] open)
    {
        int w = Math.Min(area.Width, (int)Math.Round(width * scale));
        int h = Math.Min(area.Height, (int)Math.Round(height * scale));
        int cx = area.Left + (area.Width - w) / 2, cy = area.Top + (area.Height - h) / 2;
        for (int step = 0; step <= open.Length; step++)
        {
            int delta = (step % 2 == 0 ? -1 : 1) * ((step + 1) / 2) * (int)Math.Round(30 * scale);
            int x = Math.Clamp(cx + delta, area.Left, area.Right - w);
            int y = Math.Clamp(cy + delta, area.Top, area.Bottom - h);
            if (!open.Any(p => Math.Abs(p.X - x) < 10 && Math.Abs(p.Y - y) < 10))
                return new(x, y, w, h);
        }
        return new(cx, cy, w, h);
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    internal void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(Settings.SaveDirectory);
            Process.Start(new ProcessStartInfo(Settings.SaveDirectory) { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "无法打开保存目录"); }
    }

    /// <summary>启动时定主题：配置里的值优先，命令行 --theme 可临时覆盖（自检和截图用，不落盘）。</summary>
    private void ApplyTheme(string[] args)
    {
        string theme = Settings.FollowSystem ? SystemThemeName() : Settings.Theme;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += SystemAppearanceChanged;
        int index = Array.IndexOf(args, "--theme");
        if (index >= 0 && index + 1 < args.Length)
            theme = args[index + 1];
        Theme.Apply(theme == "light" ? ThemeKind.Light : ThemeKind.Dark);
    }

    /// <summary>主窗口切换主题：立刻生效，并记住这次选择。</summary>
    private static string SystemThemeName() =>
        Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0 ? "dark" : "light";

    private void SystemAppearanceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (Settings.FollowSystem && !Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(new Action(() => { if (Settings.FollowSystem) SetTheme(Theme.Mode, true); }));
    }

    internal void SetTheme(ThemeKind mode, bool follow = false)
    {
        if (follow) mode = SystemThemeName() == "light" ? ThemeKind.Light : ThemeKind.Dark;
        string value = mode == ThemeKind.Light ? "light" : "dark";
        if (Settings.Theme != value || Settings.FollowSystem != follow)
            UpdateSettings(Settings with { Theme = value, FollowSystem = follow }, notifyDashboard: false);
        if (Theme.Mode != mode)
            Theme.Apply(mode);
        dashboard?.SyncTheme(mode);
        foreach (var window in Windows.OfType<TranslationWindow>().ToArray())
            window.SyncTheme(mode);
    }

    internal void UpdateSettings(DesktopSettings proposed, bool notifyDashboard = true)
    {
        var original = Settings;
        bool hotkeyChanged = proposed.Modifiers != original.Modifiers || proposed.VirtualKey != original.VirtualKey;
        if (hotkeyChanged)
        {
            if (proposed.VirtualKey != 0 && Array.Exists(Enum.GetValues<TranslationAction>(), action =>
                proposed.TranslationHotkey(action) == new HotkeyBinding(proposed.Modifiers, proposed.VirtualKey)))
                throw new InvalidOperationException($"{proposed.Shortcut} 已分配给翻译功能。");
            if (registered) UnregisterHotKey(messages!.Handle, HotkeyId);
            registered = Register(proposed);
            if (!registered && proposed.VirtualKey != 0)
            {
                registered = Register(original);
                UpdateTrayText();
                throw new InvalidOperationException($"{proposed.Shortcut} 已被占用，请换一个组合键。");
            }
        }

        try { proposed.Save(); }
        catch
        {
            if (hotkeyChanged)
            {
                if (registered) UnregisterHotKey(messages!.Handle, HotkeyId);
                registered = Register(original);
            }
            UpdateTrayText();
            throw;
        }
        Settings = proposed;
        if (proposed.PerformanceMode != original.PerformanceMode || proposed.Ocr != original.Ocr)
            ConfigureSpeed();
        else if (spare != null)
        {
            var stale = spare;
            spare = null;
            stale.Close();
        }
        TranslationWindow.ClearMemo();
        if (original.WordLookup != proposed.WordLookup)
            foreach (var window in Windows.OfType<TranslationWindow>().ToArray()) window.SyncLookup();
        if (hostedIdleTimer != null && (hotkeyChanged || proposed.PerformanceMode != original.PerformanceMode || proposed.TranslationHotkeys != original.TranslationHotkeys
            || !proposed.OpenDashboard || proposed.OpenDashboard != original.OpenDashboard))
            WriteHostedBindings();
        UpdateTrayText();
        if (notifyDashboard)
            dashboard?.RefreshStatus();
        if (original != proposed) dashboard?.NotifySaved();
    }

    private bool Register(DesktopSettings value) =>
        messages != null && value.VirtualKey != 0 &&
            RegisterHotKey(messages.Handle, HotkeyId, value.Modifiers | 0x4000, (uint)value.VirtualKey);

    private void UpdateTrayText()
    {
        if (tray != null)
            tray.Text = Settings.VirtualKey == 0 ? "kakapia" :
                registered ? $"kakapia · {Settings.Shortcut}" : "kakapia · 热键不可用";
    }

    private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == HostedCommandMessage && hostedIdleTimer != null)
        {
            handled = true;
            Dispatcher.BeginInvoke(() => RunHostedCommand(wParam.ToInt32()));
            return IntPtr.Zero;
        }
        if (message != 0x0312) return IntPtr.Zero;
        int id = wParam.ToInt32();
        if (dashboard is { IsActive: true, EditingGlobalShortcut: true }) return IntPtr.Zero;
        if (id == HotkeyId)
        {
            handled = true;
            BeginCapture();
        }
        else if (id >= TranslationHotkeyId && id < TranslationHotkeyId + translationHotkeys.Length)
        {
            handled = true;
            RunTranslation((TranslationAction)(id - TranslationHotkeyId));
        }
        return IntPtr.Zero;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        hostedIdleTimer?.Stop();
        WeChatOcrEngine.Shutdown();
        showWait?.Unregister(null);
        showEvent?.Dispose();
        if (messages != null)
        {
            if (registered) UnregisterHotKey(messages.Handle, HotkeyId);
            for (int i = 0; i < translationHotkeys.Length; i++)
                if (translationHotkeys[i]) UnregisterHotKey(messages.Handle, TranslationHotkeyId + i);
            messages.Dispose();
        }
        tray?.Dispose();
        trayIcon?.Dispose();
        instance?.ReleaseMutex();
        instance?.Dispose();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= SystemAppearanceChanged;
        base.OnExit(e);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}

