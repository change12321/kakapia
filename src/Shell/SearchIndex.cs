using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Kakapia;

internal partial class Dashboard
{
    private sealed record SearchRecord(string Path, long Size, DateTime Updated, string Text);
    private static readonly byte[] IndexEntropy = "kakapia-search-v1"u8.ToArray();
    private static readonly string IndexFile = Path.Combine(UserData.Root, "search-v1.bin");
    private string? loadedDirectory;
    private HashSet<string> persistedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly object indexGate = new();

    private void ToggleSearchIndex(object sender, RoutedEventArgs e)
    {
        var toggle = (CheckBox)sender;
        bool enable = toggle.IsChecked == true;
        if (!Safely(() =>
        {
            lock (indexGate)
            {
                if (!enable) File.Delete(IndexFile);
                app.UpdateSettings(app.Settings with { KeepSearchIndex = enable }, false);
                loadedDirectory = null;
                lock (libraryText)
                {
                    libraryText.Clear();
                    recentSearches.Clear();
                    cachedCharacters = 0;
                }
            }
        })) toggle.IsChecked = app.Settings.KeepSearchIndex;
    }

    private void RestoreSearchIndex(string directory)
    {
        lock (indexGate)
        {
            if (loadedDirectory == directory || !app.Settings.KeepSearchIndex) return;
            loadedDirectory = directory;
            try
            {
                if (!File.Exists(IndexFile) || new FileInfo(IndexFile).Length > 32 * 1024 * 1024) return;
                var bytes = ProtectedData.Unprotect(File.ReadAllBytes(IndexFile), IndexEntropy, DataProtectionScope.CurrentUser);
                var records = JsonSerializer.Deserialize<SearchRecord[]>(bytes) ?? [];
                persistedPaths = records.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var item in records)
                    if (string.Equals(Path.GetDirectoryName(item.Path), Path.TrimEndingDirectorySeparator(directory), StringComparison.OrdinalIgnoreCase))
                        RememberText(item.Path, item.Size, item.Updated, item.Text);
            }
            catch (Exception ex) { DiagnosticsLog.Record("search-read", ex); }
        }
    }

    private void SaveSearchIndex(string directory, IEnumerable<FileInfo> files, bool changed)
    {
        lock (indexGate)
        {
            if (loadedDirectory != directory || !app.Settings.KeepSearchIndex) return;
            var temp = IndexFile + ".tmp";
            try
            {
                var paths = files.Select(file => file.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!changed && persistedPaths.IsSubsetOf(paths)) return;
                SearchRecord[] items;
                lock (libraryText)
                {
                    items = recentSearches.Reverse().Where(paths.Contains).Select(path =>
                    {
                        var entry = libraryText[path];
                        return new SearchRecord(path, entry.Size, entry.Updated, entry.Text);
                    }).ToArray();
                }
                var bytes = JsonSerializer.SerializeToUtf8Bytes(items);
                Directory.CreateDirectory(UserData.Root);
                File.WriteAllBytes(temp, ProtectedData.Protect(bytes, IndexEntropy, DataProtectionScope.CurrentUser));
                File.Move(temp, IndexFile, true);
                persistedPaths = items.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) { DiagnosticsLog.Record("search-write", ex); }
        }
    }
}
