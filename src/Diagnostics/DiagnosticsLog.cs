using System;
using System.IO;

namespace Kakapia;

internal static class DiagnosticsLog
{
    private static readonly object Gate = new();
    internal static void Record(string action, Exception? error = null)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(UserData.Root);
                string path = Path.Combine(UserData.Root, "actions.log");
                if (File.Exists(path) && new FileInfo(path).Length >= 512 * 1024)
                    File.Move(path, path + ".old", true);
                // Never persist exception messages, request payloads or clipboard data.
                var failure = error == null ? "" :
                    $" {error.GetType().Name} 0x{error.HResult:X8} {error.TargetSite?.DeclaringType?.Name}.{error.TargetSite?.Name}";
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {action}{failure}{Environment.NewLine}");
            }
        }
        catch (Exception) { /* Logging must never interfere with capture or shutdown. */ }
    }
}
