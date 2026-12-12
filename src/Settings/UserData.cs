using System;
using System.IO;
using System.Security.Cryptography;

namespace Kakapia;

internal static class UserData
{
    internal static readonly string Parent = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    internal static readonly string Root = Path.Combine(Parent, "kakapia");

    internal static void Migrate(string parent)
    {
        string legacy = Path.Combine(parent, "CaptureDesk");
        string root = Path.Combine(parent, "kakapia");
        string marker = Path.Combine(root, ".migrated-v1");
        if (File.Exists(marker) || !Directory.Exists(legacy)) return;

        Directory.CreateDirectory(root);
        bool hasCurrentSettings = File.Exists(Path.Combine(root, "desktop.json"));
        foreach (string name in new[] { "desktop.json", "toolbar.json", "last-region.json", "actions.log" })
        {
            string source = Path.Combine(legacy, name);
            string target = Path.Combine(root, name);
            if (name == "actions.log" && File.Exists(target))
                target = Path.Combine(root, "actions.legacy.log");
            if (File.Exists(source)) CopyOnce(source, target);
        }

        string history = Path.Combine(legacy, "clipboard");
        if (Directory.Exists(history))
        {
            string destination = Path.Combine(root, "clipboard");
            Directory.CreateDirectory(destination);
            foreach (string source in Directory.EnumerateFiles(history, "*.png"))
            {
                string path = Path.Combine(destination, Path.GetFileName(source));
                if (File.Exists(path))
                {
                    using var oldImage = File.OpenRead(source);
                    using var currentImage = File.OpenRead(path);
                    byte[] digest = SHA256.HashData(oldImage);
                    if (digest.AsSpan().SequenceEqual(SHA256.HashData(currentImage))) continue;
                    path = Path.Combine(destination, $"legacy-{Convert.ToHexString(digest)}.png");
                }
                CopyOnce(source, path);
            }
        }
        // The native tray can skip worker startup once the hotkey cache exists.
        string bindings = Path.Combine(legacy, "tray-hotkeys.txt");
        if (File.Exists(bindings) && !hasCurrentSettings)
            CopyOnce(bindings, Path.Combine(root, "tray-hotkeys.txt"));
        File.WriteAllText(marker, "1");
    }

    private static void CopyOnce(string source, string destination)
    {
        if (File.Exists(destination)) return;
        string temporary = destination + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(source, temporary);
            File.Move(temporary, destination);
        }
        finally { File.Delete(temporary); }
    }
}
