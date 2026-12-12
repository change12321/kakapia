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

    private void StartHostedWorker(string action)
    {
        WriteHostedBindings();
        hostedIdleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        hostedIdleTimer.Tick += (_, _) =>
        {
            if (Windows.Count == 0 && !startingCapture && !selectionTranslationBusy && hostedOperations == 0)
                Shutdown();
        };
        hostedIdleTimer.Start();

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
        }
    }

    private void WriteHostedBindings()
    {
        string path = DesktopSettings.TrayBindingsFile;
        string temporary = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var lines = new string[6];
            lines[0] = "2";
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
