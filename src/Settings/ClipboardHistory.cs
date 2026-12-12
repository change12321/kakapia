using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;

namespace Kakapia;

/// <summary>开启临时复制后，将复制的截图保存到磁盘并按设置保留。</summary>
internal static class ClipboardHistory
{
    public static string Root => Path.Combine(UserData.Root, "clipboard");

    public static void Add(BitmapSource image, DesktopSettings settings)
    {
        if (!settings.KeepClipboard || settings.ClipboardKeep <= 0)
            return;
        try
        {
            Directory.CreateDirectory(Root);
            string temporary = Path.Combine(Root, Path.GetRandomFileName() + ".tmp");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            try
            {
                using (var stream = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    encoder.Save(stream);
                string name = $"复制_{DateTime.Now:yyyyMMdd_HHmmss_fff}";
                string path = Path.Combine(Root, name + ".png");
                try { File.Move(temporary, path); }
                catch (IOException) when (File.Exists(path))
                {
                    File.Move(temporary, Path.Combine(Root, $"{name}_{Guid.NewGuid():N}.png"));
                }
            }
            finally { File.Delete(temporary); }
            Trim(settings.ClipboardKeep);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // 临时缓存失败不能影响复制本身，静默跳过。
        }
    }

    public static void Trim(int keep)
    {
        try
        {
            var files = Files()
                .OrderByDescending(file => file.LastWriteTime).ToArray();
            foreach (var file in files.Skip(Math.Max(1, keep)))
                file.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static IEnumerable<FileInfo> Files() => Read(Root);

    private static FileInfo[] Read(string root)
    {
        try
        {
            var folder = new DirectoryInfo(root);
            return folder.Exists ? folder.EnumerateFiles("*.png").ToArray() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static int Count()
    {
        try { return Directory.EnumerateFiles(Root, "*.png").Count(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    public static int Clear()
    {
        int removed = 0;
        foreach (var file in Files())
        {
            try
            {
                file.Delete();
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return removed;
    }
}
