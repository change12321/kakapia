using System;
using System.IO;
using Microsoft.Win32;

namespace Kakapia;

internal static class WindowsStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "kakapia";

    internal static (bool Enabled, bool Silent) Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(Name) is string command && !string.IsNullOrWhiteSpace(command)
            ? (true, command.EndsWith(" --tray", StringComparison.OrdinalIgnoreCase))
            : (false, true);
    }

    internal static string Command(string executable, bool silent) =>
        $"\"{executable}\" {(silent ? "--tray" : "--startup")}";

    internal static void Configure(bool enabled, bool silent)
    {
        string executable = Path.Combine(AppContext.BaseDirectory, "kakapia.exe");
        if (enabled && (!File.Exists(executable) || !File.Exists(Path.Combine(AppContext.BaseDirectory, "kakapia-worker.exe"))))
            throw new InvalidOperationException("请在完整便携包中设置开机启动。");

        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
            key.SetValue(Name, Command(executable, silent), RegistryValueKind.String);
        else
            key.DeleteValue(Name, throwOnMissingValue: false);
    }
}
