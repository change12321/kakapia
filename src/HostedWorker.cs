using System;
using System.Globalization;
using System.IO;
using System.Windows.Threading;

namespace Kakapia;

public partial class App
{
    // Shared with the native tray. The worker owns the hotkeys until it exits.
    private const int HostedCommandMessage = 0x8000 + 42;
    private DispatcherTimer? hostedIdleTimer;
    private int hostedOperations;
    private long reuseUntil;

    internal bool HostedForReuse => hostedIdleTimer != null;
    private TranslationWindow? spare;
    private bool warming;

    internal void KeepWarm()
    {
        if (Settings.PerformanceMode == 1) reuseUntil = Environment.TickCount64 + 30000;
    }

    internal bool Park(TranslationWindow window)
    {
        if (hostedIdleTimer == null || Settings.PerformanceMode == 0 || spare != null) return false;
        spare = window;
        window.Hide();
        KeepWarm();
        ResultWindows.ScheduleCleanup();
        return true;
    }

    private TranslationWindow TakeWindow(bool selection)
    {
        var window = spare;
        spare = null;
        if (window != null) return window;
        window = new TranslationWindow(this, forSelection: selection);
        if (hostedIdleTimer != null) AllowShortReuse(window);
        return window;
    }

    private void ConfigureSpeed()
    {
        var previous = spare;
        spare = null;
        previous?.Close();
        reuseUntil = 0;
        PaddleEngine.IdleMilliseconds = WeChatOcrEngine.IdleMilliseconds =
            Settings.PerformanceMode switch { 2 => int.MaxValue, 1 => 30000, _ => 8000 };
        if (hostedIdleTimer == null || Settings.PerformanceMode == 0 || warming) return;
        warming = true;
        Dispatcher.InvokeAsync(() =>
        {
            warming = false;
            if (Settings.PerformanceMode == 0) return;
            if (spare == null && !selectionTranslationBusy && !startingCapture &&
                !System.Linq.Enumerable.Any(System.Linq.Enumerable.OfType<TranslationWindow>(Windows)))
            {
                spare = TakeWindow(false);
                spare.ApplyTemplate();
                if (spare.Content is System.Windows.UIElement content)
                    content.Measure(new System.Windows.Size(spare.Width, spare.Height));
            }
            if (Settings.PerformanceMode == 2)
            {
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    // JIT capture routines without reading the screen.
                    foreach (var method in new[] { typeof(DesktopFrame).GetMethod("Read", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic),
                        typeof(WindowTargets).GetMethod("Read", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic) })
                        if (method != null) System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle);
                });
                var backend = Settings.Ocr;
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    try
                    {
                        var sample = System.Windows.Media.Imaging.BitmapSource.Create(64, 64, 96, 96,
                            System.Windows.Media.PixelFormats.Bgr32, null, new byte[64 * 64 * 4], 256);
                        sample.Freeze();
                        if (backend == OcrBackend.WeChat) await WeChatOcrEngine.RecognizeAsync(sample);
                        else if (backend == OcrBackend.Paddle || backend == OcrBackend.Vision) PaddleEngine.Read(sample);
                    }
                    catch (Exception ex) { DiagnosticsLog.Record("ocr-warmup", ex); }
                });
            }
        }, DispatcherPriority.ApplicationIdle);
    }

    internal void AllowShortReuse(System.Windows.Window window)
    {
        if (hostedIdleTimer != null)
            window.Closed += (_, _) => KeepWarm();
    }

    private void StartHostedWorker(string action)
    {
        WriteHostedBindings();
        hostedIdleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        hostedIdleTimer.Tick += (_, _) =>
        {
            TranslationWindow.ExpireMemo();
            if (Settings.PerformanceMode != 2 && Windows.Count == (spare == null ? 0 : 1) && !startingCapture && !selectionTranslationBusy && hostedOperations == 0 && Environment.TickCount64 >= reuseUntil)
                Shutdown();
        };
        hostedIdleTimer.Start();
        ConfigureSpeed();

        if (action == "start")
        {
            if (Settings.OpenDashboard)
                ShowDashboard();
        }
        else if (int.TryParse(action, NumberStyles.None, CultureInfo.InvariantCulture, out int command))
            RunHostedCommand(command);
    }

    private void RunHostedCommand(int command)
    {
        switch (command)
        {
            case 1: BeginCapture(); break;
            case 2: RunTranslation(TranslationAction.Open); break;
            case 3: RunTranslation(TranslationAction.Selection); break;
            case 4: RunTranslation(TranslationAction.Replace); break;
            case 5: ShowDashboard(); break;
            case 6: OpenFolder(); break;
            case 7: Shutdown(); break;
            case 8: ShowDashboard(); dashboard?.ShowLibrary(); break;
        }
    }

    private void WriteHostedBindings()
    {
        string path = DesktopSettings.TrayBindingsFile;
        string temporary = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var lines = new string[7];
            lines[0] = "2";
            lines[6] = Settings.PerformanceMode.ToString(CultureInfo.InvariantCulture);
            lines[1] = Format(new HotkeyBinding(Settings.Modifiers, Settings.VirtualKey));
            for (int i = 2; i < 5; i++)
                lines[i] = Format(Settings.TranslationHotkey((TranslationAction)(i - 2)));
            lines[5] = Settings.OpenDashboard ? "1" : "0";
            if (File.Exists(path) && File.GetLastWriteTimeUtc(path) >= File.GetLastWriteTimeUtc(DesktopSettings.SettingsFile)
                && System.Linq.Enumerable.SequenceEqual(File.ReadAllLines(path), lines))
                return;
            File.WriteAllLines(temporary, lines);
            File.Move(temporary, path, overwrite: true);
        }
        catch (IOException ex) { TraceBindingError(ex); }
        catch (UnauthorizedAccessException ex) { TraceBindingError(ex); }

        static string Format(HotkeyBinding binding) =>
            FormattableString.Invariant($"{binding.Modifiers} {binding.Key}");

        static void TraceBindingError(Exception ex) =>
            System.Diagnostics.Trace.TraceWarning("Couldn't update tray hotkeys: {0}", ex.Message);
    }

    internal IDisposable KeepHostedWorker()
    {
        hostedOperations++;
        return new HostedOperation(this);
    }

    private sealed class HostedOperation(App app) : IDisposable
    {
        public void Dispose() => app.hostedOperations--;
    }
}
