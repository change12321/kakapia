using System;
using System.IO;
using Microsoft.Win32;

namespace Kakapia;

internal static class WindowsStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "kakapia";

    private const string ApprovalKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private static string Executable => Path.Combine(AppContext.BaseDirectory, "kakapia.exe");

    internal readonly record struct Status(bool Registered, bool Silent, bool NeedsRepair,
        bool? Blocked, string PathText, string Detail, bool Readable = true);

    internal static Status Read()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            string? command = key?.GetValue(Name) as string;
            using var approvals = Registry.CurrentUser.OpenSubKey(ApprovalKey);
            return Inspect(command, approvals?.GetValue(Name), Executable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new(false, true, false, null, ex.Message, "无法读取 Windows 启动项", false);
        }
    }

    internal static Status Inspect(string? command, object? approval, string executable)
    {
        bool? blocked = approval switch
        {
            null => false,
            byte[] { Length: >= 4 } bytes => BitConverter.ToUInt32(bytes) switch
            {
                2 or 6 => false,
                3 or 7 => true,
                _ => null
            },
            _ => null
        };
        if (string.IsNullOrWhiteSpace(command))
            return new(false, true, false, blocked, "", "未设置开机启动");

        command = command.Trim();
        bool silent = !command.EndsWith(" --startup", StringComparison.OrdinalIgnoreCase);
        string arg = silent ? " --tray" : " --startup";
        bool valid = command.EndsWith(arg, StringComparison.OrdinalIgnoreCase);
        string path = (valid ? command[..^arg.Length] : command).Trim().Trim('"');
        bool same = string.Equals(path, executable, StringComparison.OrdinalIgnoreCase);
        bool repair = !string.Equals(command, Command(executable, silent), StringComparison.OrdinalIgnoreCase);
        string detail = !same ? (File.Exists(path) ? "自启指向其他目录" : "原自启路径已失效")
            : repair ? "自启命令需要修复" : "自启路径与当前程序一致";
        return new(true, silent, repair, blocked, path, detail);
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
        var actual = Read();
        if (!actual.Readable || actual.Registered != enabled ||
            enabled && (actual.NeedsRepair || actual.Silent != silent))
            throw new InvalidOperationException("启动项未成功保存，请检查系统权限或启动项管理软件。");
    }
}
