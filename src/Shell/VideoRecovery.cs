using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading.Tasks;
using System.Windows;

namespace Kakapia;

internal partial class Dashboard
{
    private string? pendingVideo;
    private async Task FindPendingVideo()
    {
        string dir = app.Settings.SaveDirectory;
        var found = await Task.Run(() =>
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "分段录屏_*.recording.mp4"))
                {
                    try
                    {
                        using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
                        if (stream.Length > 0 && !File.Exists(RecoveredName(file))) return file;
                    }
                    catch (IOException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
            return (string?)null;
        });
        if (dir != app.Settings.SaveDirectory) return;
        pendingVideo = found;
        RecoveryLink.Visibility = found == null ? Visibility.Collapsed : Visibility.Visible;
        RecoveryLink.ToolTip = found;
    }

    private static string RecoveredName(string file) =>
        Path.Combine(Path.GetDirectoryName(file)!, Path.GetFileNameWithoutExtension(file) + "_恢复.mp4");

    private async void RecoverVideo(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "选择意外中断的分段录屏", Filter = "分段录屏|*.mp4", InitialDirectory = app.Settings.SaveDirectory };
        if (pendingVideo != null) dialog.FileName = Path.GetFileName(pendingVideo);
        if (dialog.ShowDialog(this) != true) return;
        var file = dialog.FileName;
        var output = RecoveredName(file);
        if (File.Exists(output)) output = Path.ChangeExtension(output, $"{DateTime.Now:yyyyMMdd_HHmmss}.mp4");
        var button = (FrameworkElement)sender;
        button.IsEnabled = false;
        void Status(string message)
        {
            if (sender == RecoveryLink) RecoveryLink.Content = message;
            else MaintenanceStatus.Text = message;
        }
        Status("正在提取完整片段…");
        try
        {
            await Task.Run(() => ExtractFragments(file, output));
            if (sender == RecoveryLink) MessageBox.Show(this, $"已提取完整片段到 {output}。请核对播放，原文件已保留。", "录屏恢复");
            else Status($"已提取完整片段到 {output}。请核对播放，原文件已保留。");
            RecoveryLink.Content = "发现中断的录屏 · 点击恢复";
            await FindPendingVideo();
        }
        catch (Exception ex) { Status("无法恢复：" + ex.Message); }
        finally { button.IsEnabled = true; }
    }

    internal static void ExtractFragments(string file, string output)
    {
        using var source = File.OpenRead(file);
        long end = 0;
        bool initialized = false, pending = false;
        Span<byte> header = stackalloc byte[8];
        while (source.Length - source.Position >= 8)
        {
            source.ReadExactly(header);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size < 8 || size - 8 > source.Length - source.Position) break;
            var tag = header[4..];
            if (source.Position == 8 && !tag.SequenceEqual("ftyp"u8)) break;
            if (tag.SequenceEqual("moov"u8)) initialized = true;
            if (tag.SequenceEqual("moof"u8))
            {
                if (!initialized || pending) break;
                pending = true;
            }
            source.Position += size - 8;
            if (tag.SequenceEqual("mdat"u8) && pending && size > 8)
            {
                end = source.Position;
                pending = false;
            }
        }
        if (end == 0) throw new InvalidDataException("未找到完整的分段数据，请确认录制时启用了防中断 MP4。");
        source.Position = 0;
        var temp = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
        try
        {
            var buffer = new byte[81920];
            while (source.Position < end)
            {
                int count = (int)Math.Min(buffer.Length, end - source.Position);
                source.ReadExactly(buffer.AsSpan(0, count));
                stream.Write(buffer, 0, count);
            }
            stream.Flush(true);
            stream.Close();
            File.Move(temp, output);
        }
        finally { stream.Close(); File.Delete(temp); }
    }
}
