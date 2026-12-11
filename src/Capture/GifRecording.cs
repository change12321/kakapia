using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Kakapia;

internal sealed partial class CaptureWindow
{
    private void RecordGif(Drawing.Rectangle area, string? path)
    {
        const ushort delay = 12;
        const long maxPixels = 48_000_000;
        double scale = Math.Min(1, 960d / Math.Max(area.Width, area.Height));
        long framePixels = Math.Max(1, (int)(area.Width * scale)) * (long)Math.Max(1, (int)(area.Height * scale));
        int frameLimit = Math.Clamp((int)(maxPixels / framePixels), 2, 250);
        GifStream? gif = null;
        Task? encoding = null;

        var card = CreateCard("录制 GIF", $"{area.Width} × {area.Height} 像素 · 每帧 120 毫秒");
        var clock = new TextBlock
        {
            Text = "00:00", FontSize = 22, Foreground = FloatInk, FontFamily = new FontFamily("Cascadia Mono, Consolas")
        };
        var counter = new TextBlock { Text = "第 0 帧", FontSize = 11.5, Foreground = FloatMuted, Margin = new Thickness(0, 4, 0, 0) };
        var rec = new Border
        {
            Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Background = Solid(0xe0, 0x4f, 0x5f),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0)
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(rec);
        row.Children.Add(clock);
        card.Body.Children.Add(row);
        card.Body.Children.Add(counter);

        var dpi = VisualTreeHelper.GetDpi(this);
        var outline = RecordOutline.Show(area, dpi.DpiScaleX, dpi.DpiScaleY);
        var pauseButton = IconButton(Mdl2, 0xe769, "暂停", "暂停录制", null);
        var stopButton = IconButton(Mdl2, 0xe71a, "停止", "保存动图", null);
        stopButton.Foreground = Brushes.Firebrick;

        RecordingTools? tools = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delay * 10) };
        var watch = Stopwatch.StartNew();
        bool finished = false;

        async Task Finish(bool save, string? captureError = null)
        {
            if (finished)
                return;
            using var work = ((App)Application.Current).KeepHostedWorker();
            finished = true;
            timer.Stop();
            watch.Stop();
            outline.Close();
            tools?.Dispose();
            if (tools != null) RecordingTools.RestoreCard(card);

            string target = path ?? Path.Combine(((App)Application.Current).Settings.SaveDirectory,
                $"动图_{DateTime.Now:yyyyMMdd_HHmmss_fff}.gif");
            pauseButton.IsEnabled = false;
            stopButton.IsEnabled = false;
            card.Status.Visibility = Visibility.Visible;
            try
            {
                if (!save)
                    throw new InvalidOperationException(captureError);
                if (encoding != null)
                    await encoding;
                if (gif == null || gif.FrameCount == 0)
                    throw new InvalidOperationException("录制时间太短，没有捕获到画面。");
                card.Status.Text = "正在保存动图…";
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    gif.Save(target);
                });
                card.Title.Text = "动图已保存";
                card.Status.Text = $"{Path.GetFileName(target)} · {gif.FrameCount} 帧 · {FormatSize(new FileInfo(target).Length)}";
                card.Status.Visibility = Visibility.Visible;
                rec.Background = Solid(0x5f, 0xd0, 0x8a);
                pauseButton.Visibility = Visibility.Collapsed;
                stopButton.Visibility = Visibility.Collapsed;
                card.Actions.Children.Clear();
                card.Actions.Children.Add(CardAction("打开目录",
                    () => Run(() => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target}\"") { UseShellExecute = true }))));
                card.Actions.Children.Add(CardAction("关闭", () => card.Window.Close(), primary: true));
            }
            catch (Exception ex)
            {
                card.Title.Text = save ? "保存失败" : "录制失败";
                card.Status.Text = ex.Message;
                card.Status.Visibility = Visibility.Visible;
                card.Actions.Children.Clear();
                card.Actions.Children.Add(CardAction("关闭", () => card.Window.Close(), primary: true));
            }
            finally
            {
                gif?.Dispose();
            }
        }

        timer.Tick += async (_, _) =>
        {
            if (finished || encoding != null)
                return;
            try
            {
                BitmapSource image = DesktopFrame.Read(area);
                if (scale < 1)
                    image = new TransformedBitmap(image, new ScaleTransform(scale, scale));
                if (tools != null) image = tools.Compose(image);
                image.Freeze();
                gif ??= new GifStream(delay);
                encoding = Task.Run(() => gif.Append(image));
                await encoding;
                encoding = null;
                if (finished)
                    return;
                clock.Text = $"{watch.Elapsed.Minutes:00}:{watch.Elapsed.Seconds:00}";
                counter.Text = $"第 {gif.FrameCount} 帧 · 上限 {frameLimit} 帧";
                if (gif.FrameCount >= frameLimit)
                {
                    card.Status.Text = "已达帧数上限，正在保存…";
                    card.Status.Visibility = Visibility.Visible;
                    await Finish(save: true);
                }
            }
            catch (Exception ex)
            {
                encoding = null;
                await Finish(save: false, captureError: ex.Message);
            }
        };
        pauseButton.Click += (_, _) =>
        {
            if (timer.IsEnabled)
            {
                timer.Stop();
                watch.Stop();
                tools?.PauseInputFeedback(true);
                Adorn(pauseButton, Mdl2, 0xe768, "继续");
                rec.Opacity = .35;
                card.Status.Text = "已暂停";
            }
            else
            {
                timer.Start();
                watch.Start();
                tools?.PauseInputFeedback(false);
                Adorn(pauseButton, Mdl2, 0xe769, "暂停");
                rec.Opacity = 1;
                card.Status.Text = $"{area.Width} × {area.Height} 像素 · 每帧 120 毫秒";
            }
            card.Status.Visibility = Visibility.Visible;
        };
        stopButton.Click += async (_, _) => await Finish(save: true);
        card.Window.Closing += async (_, _) =>
        {
            if (finished)
                return;
            finished = true;
            timer.Stop();
            outline.Close();
            tools?.Dispose();
            try
            {
                if (encoding != null)
                    await encoding;
            }
            catch
            {
                // The recording was canceled.
            }
            finally
            {
                gif?.Dispose();
            }
        };
        Hide();
        tools = new RecordingTools(this, area, gif: true);
        tools.AttachControls(card, row, clock, pauseButton, stopButton);
        ShowCard(card, area, activate: false, preferBelow: true);
        timer.Start();
        Close();
    }

    // 复制局部像素，避免长截图的裁剪结果继续引用整屏图像。
    private static BitmapSource CopyBitmapPixels(BitmapSource image)
    {
        int stride = (image.PixelWidth * image.Format.BitsPerPixel + 7) / 8;
        var pixels = new byte[stride * image.PixelHeight];
        image.CopyPixels(pixels, stride, 0);
        return BitmapSource.Create(image.PixelWidth, image.PixelHeight, image.DpiX, image.DpiY,
            image.Format, image.Palette, pixels, stride);
    }

    private static void WriteGif(IReadOnlyList<BitmapSource> images, ushort delay, string path)
    {
        using var gif = new GifStream(delay);
        foreach (var image in images)
            gif.Append(image);
        gif.Save(path);
    }

    private sealed class GifStream : IDisposable
    {
        private static readonly byte[] Loop =
            [0x21, 0xff, 0x0b, 0x4e, 0x45, 0x54, 0x53, 0x43, 0x41, 0x50, 0x32, 0x2e, 0x30, 0x03, 0x01, 0x00, 0x00, 0x00];
        private readonly FileStream work = new(
            Path.Combine(Path.GetTempPath(), $"kakapia-{Guid.NewGuid():N}.gif"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024, FileOptions.DeleteOnClose);
        private readonly MemoryStream buffer = new();
        private readonly byte[] timing;
        internal int FrameCount { get; private set; }

        internal GifStream(ushort delay)
        {
            timing = [0x21, 0xf9, 0x04, 0x04, (byte)delay, (byte)(delay >> 8), 0, 0];
        }

        internal void Append(BitmapSource image)
        {
            var encoder = new GifBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            buffer.SetLength(0);
            encoder.Save(buffer);
            ReadOnlySpan<byte> data = buffer.GetBuffer().AsSpan(0, checked((int)buffer.Length));
            int globalSize = PaletteBytes(data[10]);
            if (FrameCount == 0)
            {
                work.Write(data[..(13 + globalSize)]);
                work.Write(Loop);
            }

            int offset = 13 + globalSize;
            while (offset < data.Length && data[offset] == 0x21)
                offset = SkipGifBlocks(data, offset + 2);
            if (offset + 10 >= data.Length || data[offset] != 0x2c)
                throw new InvalidDataException("GIF 编码器没有生成有效图像块。");

            Span<byte> descriptor = stackalloc byte[10];
            data.Slice(offset, descriptor.Length).CopyTo(descriptor);
            int pixels = offset + descriptor.Length;
            int localSize = PaletteBytes(descriptor[9]);
            int end = SkipGifBlocks(data, pixels + localSize + 1);
            work.Write(timing);
            if (localSize == 0 && globalSize != 0)
            {
                // Each frame was encoded separately. Its global palette belongs to this frame.
                descriptor[9] = (byte)((descriptor[9] & 0x78) | 0x80 | (data[10] & 7));
                work.Write(descriptor);
                work.Write(data.Slice(13, globalSize));
            }
            else
                work.Write(descriptor);
            work.Write(data[pixels..end]);
            FrameCount++;
        }

        internal void Save(string path)
        {
            work.WriteByte(0x3b);
            work.Position = 0;
            using var output = new FileStream(path, FileMode.Create, FileAccess.Write);
            work.CopyTo(output);
        }

        private static int PaletteBytes(byte flags) =>
            (flags & 0x80) == 0 ? 0 : 3 * (1 << ((flags & 7) + 1));

        private static int SkipGifBlocks(ReadOnlySpan<byte> data, int offset)
        {
            while (offset < data.Length)
            {
                int length = data[offset++];
                if (length == 0)
                    return offset;
                offset += length;
            }
            throw new InvalidDataException("GIF 图像块不完整。");
        }

        public void Dispose()
        {
            buffer.Dispose();
            work.Dispose();
        }
    }
}
