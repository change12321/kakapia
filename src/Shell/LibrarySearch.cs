using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace Kakapia;

internal partial class Dashboard
{
    private string libraryQuery = "";
    private sealed record SearchEntry(long Size, DateTime Updated, string Text, LinkedListNode<string> Node);
    private readonly Dictionary<string, SearchEntry> libraryText = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> recentSearches = new();
    private int cachedCharacters;
    private int indexGeneration;
    private const int CharacterBudget = 4 * 1024 * 1024;

    private SearchEntry? CachedText(string path, long size, DateTime updated)
    {
        lock (libraryText)
        {
            if (!libraryText.TryGetValue(path, out var entry)) return null;
            recentSearches.Remove(entry.Node);
            if (entry.Size == size && entry.Updated == updated)
            {
                recentSearches.AddFirst(entry.Node);
                return entry;
            }
            cachedCharacters -= entry.Text.Length;
            libraryText.Remove(path);
            return null;
        }
    }

    private SearchEntry RememberText(string path, long size, DateTime updated, string text)
    {
        var entry = new SearchEntry(size, updated, text, new LinkedListNode<string>(path));
        if (text.Length > CharacterBudget) return entry;
        lock (libraryText)
        {
            if (libraryText.Remove(path, out var old))
            {
                recentSearches.Remove(old.Node);
                cachedCharacters -= old.Text.Length;
            }
            while (libraryText.Count >= 2048 || cachedCharacters + text.Length > CharacterBudget)
            {
                var key = recentSearches.Last!.Value;
                cachedCharacters -= libraryText[key].Text.Length;
                libraryText.Remove(key);
                recentSearches.RemoveLast();
            }
            recentSearches.AddFirst(entry.Node);
            libraryText[path] = entry;
            cachedCharacters += text.Length;
            indexGeneration++;
        }
        return entry;
    }

    private void LibrarySearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        SearchLibrary(sender, e);
        e.Handled = true;
    }

    private void SearchLibrary(object sender, RoutedEventArgs e)
    {
        libraryQuery = LibrarySearch.Text.Trim();
        libraryPage = 0;
        LoadLibrary();
    }

    private void ClearLibrarySearch(object sender, RoutedEventArgs e)
    {
        LibrarySearch.Clear();
        SearchLibrary(sender, e);
    }

    internal bool LibraryMatches(FileInfo file, string[] terms)
    {
        string date=file.LastWriteTime.ToString("yyyy-MM-dd");
        if (terms.Any(t=>DateTime.TryParseExact(t,"yyyy-MM-dd",null,System.Globalization.DateTimeStyles.None,out _) && t!=date)) return false;
        terms=terms.Where(t=>t!=date).ToArray();
        if (terms.All(term => file.Name.Contains(term, StringComparison.OrdinalIgnoreCase)))
            return true;
        if (file.Extension.ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif"))
            return false;
        var entry = CachedText(file.FullName, FileSize(file), file.LastWriteTimeUtc);
        if (entry == null)
        {
            try
            {
                using var stream = file.OpenRead();
                var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand).Frames[0];
                double scale = Math.Min(1, 2048d / Math.Max(frame.PixelWidth, frame.PixelHeight));
                stream.Position = 0;
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                if (frame.PixelWidth >= frame.PixelHeight) bitmap.DecodePixelWidth = Math.Max(1, (int)(frame.PixelWidth * scale));
                else bitmap.DecodePixelHeight = Math.Max(1, (int)(frame.PixelHeight * scale));
                bitmap.EndInit();
                string text = string.Join(" ", PaddleEngine.Read(bitmap).Select(line => line.Text));
                entry = RememberText(file.FullName, FileSize(file), file.LastWriteTimeUtc, text);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileFormatException or NotSupportedException or InvalidOperationException or ArgumentException
                or System.Runtime.InteropServices.COMException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
            {
                return false;
            }
        }
        return terms.All(term => file.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            entry.Text.Contains(term, StringComparison.OrdinalIgnoreCase));
    }
}
