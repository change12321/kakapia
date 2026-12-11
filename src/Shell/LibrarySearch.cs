using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace Kakapia;

internal partial class Dashboard
{
    private string libraryQuery = "";
    private readonly ConcurrentDictionary<string, (long Size, DateTime Updated, string Text)> libraryText =
        new(StringComparer.OrdinalIgnoreCase);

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

    internal bool LibraryMatches(FileInfo file, string query)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (terms.All(term => file.Name.Contains(term, StringComparison.OrdinalIgnoreCase)))
            return true;
        if (file.Extension.ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif"))
            return false;
        if (!libraryText.TryGetValue(file.FullName, out var entry) || entry.Size != FileSize(file) || entry.Updated != file.LastWriteTimeUtc)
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
                entry = (FileSize(file), file.LastWriteTimeUtc, text);
                if (libraryText.Count >= 2048) libraryText.Clear();
                libraryText[file.FullName] = entry;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidOperationException or ArgumentException
                or System.Runtime.InteropServices.COMException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
            {
                return false;
            }
        }
        return terms.All(term => file.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            entry.Text.Contains(term, StringComparison.OrdinalIgnoreCase));
    }
}
