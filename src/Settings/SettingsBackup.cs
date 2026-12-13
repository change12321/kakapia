using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Kakapia;

internal static class SettingsBackup
{
    private sealed record Snapshot(int Format, byte[] Desktop, byte[] Toolbar);
    private static readonly byte[] Entropy = "kakapia-backup-v1"u8.ToArray();
    internal static string Pending => Path.Combine(UserData.Root, "restore.pending");
    internal static string Previous => Path.Combine(UserData.Root, "previous.kapbackup");
    private const int Limit = 8 * 1024 * 1024;

    private static byte[] Capture(string root)
    {
        var config = Path.Combine(root, "desktop.json");
        var toolbar = Path.Combine(root, "toolbar.json");
        byte[] raw = JsonSerializer.SerializeToUtf8Bytes(new Snapshot(1,
            File.Exists(config) ? File.ReadAllBytes(config) : "{}"u8.ToArray(),
            File.Exists(toolbar) ? File.ReadAllBytes(toolbar) : "{}"u8.ToArray()));
        var data = ProtectedData.Protect(raw, Entropy, DataProtectionScope.CurrentUser);
        if (data.Length > Limit) throw new InvalidDataException("配置过大，无法备份。");
        return data;
    }

    private static Snapshot Decode(byte[] data)
    {
        var raw = ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
        var state = JsonSerializer.Deserialize<Snapshot>(raw);
        if (state is not { Format: 1 } ||
            JsonSerializer.Deserialize<DesktopSettings>(state.Desktop) == null ||
            !ToolbarLayout.ValidBackup(state.Toolbar))
            throw new InvalidDataException("备份格式无效。");
        return state;
    }

    private static void Write(string path, byte[] data)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, data);
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }

    internal static void Export(string destination, string root)
    {
        var data = Capture(root);
        Decode(data);
        Write(destination, data);
    }

    internal static void Stage(string source, string root)
    {
        using var file = File.OpenRead(source);
        if (file.Length > Limit) throw new InvalidDataException("备份文件过大。");
        var data = new byte[(int)file.Length];
        file.ReadExactly(data);
        Decode(data);
        Directory.CreateDirectory(root);
        Write(Path.Combine(root, "restore.pending"), data);
    }

    internal static void ApplyPending(string root)
    {
        string pending = Path.Combine(root, "restore.pending");
        if (!File.Exists(pending)) return;
        string desktop = Path.Combine(root, "desktop.json");
        string toolbar = Path.Combine(root, "toolbar.json");
        if (new FileInfo(pending).Length > Limit) throw new InvalidDataException("备份文件过大。");
        var next = Decode(File.ReadAllBytes(pending));
        var backup = Capture(root);
        var old = Decode(backup);
        Write(Path.Combine(root, "previous.kapbackup"), backup);
        try
        {
            Write(toolbar, next.Toolbar);
            Write(desktop, next.Desktop);
            if (!DesktopSettings.Read(desktop).KeepSearchIndex) File.Delete(Path.Combine(root, "search-v1.bin"));
            File.Delete(pending);
        }
        catch
        {
            Write(toolbar, old.Toolbar);
            Write(desktop, old.Desktop);
            throw;
        }
    }
}
