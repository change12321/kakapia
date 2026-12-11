using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace Kakapia;

internal sealed partial class CaptureWindow
{
    private void PickVideoToTrim()
    {
        var dialog = new OpenFileDialog { Filter = "MP4 视频|*.mp4" };
        if (dialog.ShowDialog(this) == true)
            OpenVideoTrim(this, dialog.FileName);
    }

    internal static async void OpenVideoTrim(Window owner, string source)
    {
        try
        {
            using var work = ((App)Application.Current).KeepHostedWorker();
            var inputFile = await StorageFile.GetFileFromPathAsync(source);
            var clip = await MediaClip.CreateFromFileAsync(inputFile);
            var duration = clip.OriginalDuration.TotalSeconds;
            var card = CreateCard("裁剪录屏", $"总时长 {duration:F3} 秒。输入要保留的开始和结束时间。");
            card.Window.Owner = owner;
            card.Window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var start = AddTime("开始（秒）", 0);
            var end = AddTime("结束（秒）", duration);
            card.Actions.Children.Add(TrimAction("取消", card.Window.Close));
            card.Actions.Children.Add(TrimAction("另存副本…", async () =>
            {
                if (!TryTime(start.Text, out double from) || !TryTime(end.Text, out double to)
                    || from < 0 || to <= from || to > duration + .001)
                {
                    card.Status.Text = "请输入有效时间，且开始必须早于结束。";
                    return;
                }
                var output = ExportDialog("MP4 视频|*.mp4", Path.GetFileNameWithoutExtension(source) + "_裁剪.mp4");
                if (output.ShowDialog(card.Window) != true) return;
                if (string.Equals(Path.GetFullPath(output.FileName), Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase))
                {
                    card.Status.Text = "请选择不同的文件名，保留原视频。";
                    return;
                }
                using var export = ((App)Application.Current).KeepHostedWorker();
                try
                {
                    card.Actions.IsEnabled = false;
                    card.Status.Text = "正在导出…";
                    await RenderTrimmedVideo(inputFile, output.FileName, from, Math.Min(to, duration));
                    if (card.Window.IsVisible) card.Window.Close();
                }
                catch (Exception ex)
                {
                    card.Status.Text = ex.Message;
                }
                finally { card.Actions.IsEnabled = true; }
            }, primary: true));
            card.Window.ShowDialog();

            static Button TrimAction(string label, Action action, bool primary = false)
            {
                var button = new Button
                {
                    Content = label, Style = Theme(primary ? "FloatPrimary" : "FloatGhost"),
                    Height = 30, Padding = new Thickness(15, 0, 15, 0), Margin = new Thickness(7, 0, 0, 0)
                };
                button.Click += (_, _) => action();
                return button;
            }

            TextBox AddTime(string label, double value)
            {
                card.Body.Children.Add(new TextBlock { Text = label, Foreground = FloatInk, Margin = new Thickness(0, 4, 0, 3) });
                var input = new TextBox { Text = value.ToString("F3", CultureInfo.CurrentCulture), Margin = new Thickness(0, 0, 0, 6) };
                card.Body.Children.Add(input);
                return input;
            }
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "无法打开录屏裁剪"); }
    }

    private static bool TryTime(string text, out double value) =>
        (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
            || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) && double.IsFinite(value);

    private static async Task RenderTrimmedVideo(StorageFile input, string output, double start, double end)
    {
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(output)!);
        var pending = await folder.CreateFileAsync($"kakapia-{Guid.NewGuid():N}.mp4", CreationCollisionOption.FailIfExists);
        try
        {
            var profile = await MediaEncodingProfile.CreateFromFileAsync(input);
            var transcoder = new MediaTranscoder
            {
                TrimStartTime = TimeSpan.FromSeconds(start), TrimStopTime = TimeSpan.FromSeconds(end),
                AlwaysReencode = true
            };
            var prepared = await transcoder.PrepareFileTranscodeAsync(input, pending, profile);
            if (!prepared.CanTranscode)
                throw new InvalidOperationException("Windows 无法导出裁剪结果：" + prepared.FailureReason);
            await prepared.TranscodeAsync();
            File.Move(pending.Path, output, overwrite: true);
        }
        finally
        {
            if (File.Exists(pending.Path))
                File.Delete(pending.Path);
        }
    }
}
