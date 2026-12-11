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
    private TranslationWindow? translationWindow;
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

        showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        showWait = ThreadPool.RegisterWaitForSingleObject(showEvent,
            (_, _) => Dispatcher.BeginInvoke(ShowDashboard), null, Timeout.Infinite, false);
        try
        {
            Settings = DesktopSettings.Read();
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
        string messageWindow = hostedStartup == null ? "kakapiaHotkey" : $"kakapia.Worker.{Environment.ProcessId}";
        messages = new HwndSource(new HwndSourceParameters(messageWindow) { ParentWindow = new IntPtr(-3) });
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
        dashboard.Show();
        if (dashboard.WindowState == WindowState.Minimized)
            dashboard.WindowState = WindowState.Normal;
        dashboard.RefreshStatus();
        dashboard.Activate();
    }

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
                minimized.WindowState = WindowState.Minimized;
                await Task.Delay(140);
            }
            var frame = await Task.Run(() => screen == null ? DesktopFrame.Take()
                : new DesktopFrame(screen.Bounds, DesktopFrame.Read(screen.Bounds)));
            var overlay = new CaptureWindow(frame, mode);
            capture = overlay;
            overlay.Closed += (_, _) =>
            {
                capture = null;
                if (!overlay.ContinuesInMediaWindow)
                    RestoreDashboard();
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
        if (action == TranslationAction.Open)
        {
            ShowTranslationWindow();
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
            }
            var target = SelectedText.Foreground();
            string original = await SelectedText.CopyAsync(target, strictFocus: action == TranslationAction.Replace);
            if (action == TranslationAction.Selection)
            {
                await ShowTranslationWindow().TranslateTextAsync(original, target);
                return;
            }

            string translated = await RemoteServices.TranslateSelectedAsync(TranslationChoices.ForSingleMode(Settings, replace: true), original);
            if (!string.Equals(original, translated, StringComparison.Ordinal))
                await SelectedText.PasteAsync(target, original, translated);
        }
        catch (SelectedText.FocusChangedException ex)
        {
            if (action == TranslationAction.Replace)
                ShowTranslationNotice("已取消替换，原窗口或输入焦点已改变。");
            else
                ShowTranslationNotice(ex.Message);
        }
        catch (Exception ex)
        {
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
        notice.Loaded += (_, _) =>
        {
            var corner = notice.PointFromScreen(new Point(screen.Right - 16, screen.Bottom - 18));
            notice.Left += corner.X - notice.ActualWidth;
            notice.Top += corner.Y - notice.ActualHeight;
        };
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) => notice.Close();
        notice.Closed += (_, _) => { timer.Stop(); translationNotice = null; };
        translationNotice = notice;
        notice.Show();
        timer.Start();
    }

    private TranslationWindow ShowTranslationWindow()
    {
        var window = translationWindow;
        if (window == null)
        {
            window = new TranslationWindow(this);
            window.Closed += (_, _) => translationWindow = null;
            translationWindow = window;
            window.Show();
        }
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
        return window;
    }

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
        string theme = Settings.Theme;
        int index = Array.IndexOf(args, "--theme");
        if (index >= 0 && index + 1 < args.Length)
            theme = args[index + 1];
        Theme.Apply(theme == "light" ? ThemeKind.Light : ThemeKind.Dark);
    }

    /// <summary>主窗口切换主题：立刻生效，并记住这次选择。</summary>
    internal void SetTheme(ThemeKind mode)
    {
        string value = mode == ThemeKind.Light ? "light" : "dark";
        if (Settings.Theme != value)
            UpdateSettings(Settings with { Theme = value }, notifyDashboard: false);
        if (Theme.Mode != mode)
            Theme.Apply(mode);
        dashboard?.SyncTheme(mode);
        translationWindow?.SyncTheme(mode);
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
        if (hostedIdleTimer != null && (hotkeyChanged || proposed.TranslationHotkeys != original.TranslationHotkeys))
            WriteHostedBindings();
        UpdateTrayText();
        if (notifyDashboard)
            dashboard?.RefreshStatus();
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
        base.OnExit(e);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}

