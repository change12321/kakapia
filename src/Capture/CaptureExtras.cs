using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Drawing = System.Drawing;

namespace Kakapia;

internal sealed partial class CaptureWindow
{
    private static readonly string LastRegionPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CaptureDesk", "last-region.json");
    private static readonly Regex SensitiveText = new(
        @"[\w.+-]+@[\w.-]+\.[a-z]{2,}|(?<!\d)1[3-9]\d{9}(?!\d)|(?<!\d)\d{17}[\dX](?!\d)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));
    private bool editedImage;

    private void RememberRegion(string? storage = null)
    {
        if (applyPin != null)
            return;
        var area = ScreenSelection();
        string path = storage ?? LastRegionPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(new[] { area.X, area.Y, area.Width, area.Height }));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void CaptureLastRegion() => SelectStoredRegion(LastRegionPath, reload: true);

    private void SelectStoredRegion(string path, bool reload)
    {
        Drawing.Rectangle region;
        try
        {
            if (!File.Exists(path) || JsonSerializer.Deserialize<int[]>(File.ReadAllText(path)) is not [var x, var y, var w, var h])
            {
                Toast("还没有上一次截图选区", closeCapture: false);
                return;
            }
            region = Drawing.Rectangle.Intersect(frame.Bounds, new Drawing.Rectangle(x, y, w, h));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            ShowError("上次选区", ex.Message);
            return;
        }

        if (region.Width < 3 || region.Height < 3)
        {
            Toast("原选区已不在当前屏幕范围内", closeCapture: false);
            return;
        }
        if (marks.Count > 0)
        {
            Toast("请先保存或清除当前标注", closeCapture: false);
            return;
        }
        double sx = ActualWidth / frame.Bounds.Width, sy = ActualHeight / frame.Bounds.Height;
        selection = new Rect((region.Left - frame.Bounds.Left) * sx, (region.Top - frame.Bounds.Top) * sy,
            region.Width * sx, region.Height * sy);
        manualToolbarPosition = null;
        if (reload) ReloadCapture();
    }

    private async Task RefreshAfterDelay()
    {
        var area = ScreenSelection();
        var card = CreateCard("延时截图", "");
        card.Actions.Children.Add(CardAction("取消", card.Window.Close));
        card.Window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape) card.Window.Close();
        };
        Hide();
        try
        {
            ShowCard(card, area);
            for (int seconds = 3; seconds > 0 && card.Window.IsVisible; seconds--)
            {
                card.Status.Text = $"{seconds} 秒后截图";
                card.Status.Visibility = Visibility.Visible;
                await Task.Delay(1000);
            }
            if (card.Window.IsVisible)
            {
                card.Window.Close();
                await Task.Delay(120);
                frame = DesktopFrame.Take();
                desktopImage.Source = frame.Image;
                windowTargets = WindowTargets.Read(frame.Bounds);
                translatedOverlay = null;
                translatedOverlayStatus = null;
            }
        }
        catch (Exception ex)
        {
            if (card.Window.IsVisible) card.Window.Close();
            MessageBox.Show(ex.Message, "延时截图失败");
        }
        finally
        {
            Show();
            Activate();
            Refresh();
        }
    }

    private void OpenImageEditor()
    {
        var dialog = new OpenFileDialog { Filter = "图像或可编辑项目|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.kakapia" };
        if (dialog.ShowDialog(this) == true)
            EditImageFile(this, dialog.FileName);
    }

    internal static void EditImageFile(Window owner, string path)
    {
        if (Path.GetExtension(path).Equals(".kakapia", StringComparison.OrdinalIgnoreCase))
        {
            OpenMarkProject(owner, path);
            return;
        }
        EditImageCopy(owner, ReadImageFile(path), Path.GetFileNameWithoutExtension(path) + "_标注.png");
    }

    internal static BitmapSource ReadImageFile(string path)
    {
        using var stream = File.OpenRead(path);
        var image = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if ((long)image.PixelWidth * image.PixelHeight > 70_000_000)
            throw new InvalidOperationException("图片过大。");
        image.Freeze();
        return image;
    }

    private static bool EditImageCopy(Window owner, BitmapSource image, string name, bool changed = false, Action<CaptureWindow>? loadMarks = null)
    {
        CaptureWindow? editor = null;
        var work = SystemParameters.WorkArea;
        editor = new CaptureWindow(new DesktopFrame(new Drawing.Rectangle(0, 0, image.PixelWidth, image.PixelHeight), image),
            applyPin: _ => { })
        {
            Owner = owner,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = Math.Min(work.Width, Math.Max(760, image.PixelWidth + 36)),
            Height = Math.Min(work.Height, Math.Max(240, image.PixelHeight + PinToolbarSpace)),
            editedImage = changed,
            saveEditedCopy = updated =>
            {
                var dialog = ExportDialog("PNG 图片|*.png", name);
                if (dialog.ShowDialog(editor) != true) return false;
                WritePng(updated, dialog.FileName);
                return true;
            }
        };
        if (loadMarks != null) editor.Loaded += (_, _) => loadMarks(editor);
        editor.ShowDialog();
        return editor.editorOutputCommitted;
    }

    private void LayoutPinImage()
    {
        var image = frame.Image;
        double scale = Math.Min(1, Math.Min((ActualWidth - 36) / image.PixelWidth,
            (ActualHeight - PinToolbarSpace) / image.PixelHeight));
        double width = Math.Max(3, image.PixelWidth * scale);
        double height = Math.Max(3, image.PixelHeight * scale);
        selection = new Rect((ActualWidth - width) / 2, 12 + (ActualHeight - PinToolbarSpace - height) / 2, width, height);
    }

    private void ApplyCutStrip(Mark mark)
    {
        var band = Bounds(mark.Points);
        band.Intersect(selection);
        if (band.IsEmpty || band.Height < 2)
            return;
        var image = Result();
        double scale = frame.Image.PixelHeight / ImageBounds.Height;
        double pad = Math.Ceiling(shadow);
        int top = (int)Math.Round((pad + band.Top - selection.Top) * scale);
        int bottom = (int)Math.Round((pad + band.Bottom - selection.Top) * scale);
        var trimmed = CutRows(image, top, bottom);
        if (applyPin == null)
        {
            EditImageCopy(this, trimmed, "截图_剪段.png", changed: true);
            return;
        }

        frame = new DesktopFrame(new Drawing.Rectangle(0, 0, trimmed.PixelWidth, trimmed.PixelHeight), trimmed);
        marks.Clear();
        history.Clear();
        redoStack.Clear();
        selectedMark = null;
        editedImage = true;
        LayoutPinImage();
    }

    private static BitmapSource CutRows(BitmapSource image, int top, int bottom)
    {
        top = Math.Clamp(top, 0, image.PixelHeight);
        bottom = Math.Clamp(bottom, top, image.PixelHeight);
        int remaining = image.PixelHeight - (bottom - top);
        if (remaining < 3 || top == bottom)
            throw new InvalidOperationException("请框住一段有效区域，并至少保留 3 行像素。");
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (top > 0)
                dc.DrawImage(new CroppedBitmap(image, new Int32Rect(0, 0, image.PixelWidth, top)),
                    new Rect(0, 0, image.PixelWidth, top));
            if (bottom < image.PixelHeight)
                dc.DrawImage(new CroppedBitmap(image, new Int32Rect(0, bottom, image.PixelWidth, image.PixelHeight - bottom)),
                    new Rect(0, top, image.PixelWidth, image.PixelHeight - bottom));
        }
        var result = new RenderTargetBitmap(image.PixelWidth, remaining, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        result.Freeze();
        return result;
    }

    private static TextBoxResult[] DetectSensitiveLines(BitmapSource image) =>
        DetectText(image).Where(line => SensitiveText.IsMatch(line.Value)).ToArray();

    private async void SuggestRedactions()
    {
        if (busy != null) return;
        var originalSelection = selection;
        busy = "本地识别敏感字段…";
        Refresh();
        try
        {
            var image = Result();
            var lines = await Task.Run(() => DetectSensitiveLines(image));
            if (!IsVisible || selection != originalSelection) return;
            if (lines.Length == 0)
            {
                Toast("未发现邮箱、手机号或身份证号，请手动检查", closeCapture: false);
                return;
            }
            double sx = ImageBounds.Width / frame.Image.PixelWidth;
            double sy = ImageBounds.Height / frame.Image.PixelHeight;
            double pad = Math.Ceiling(shadow);
            var suggestions = lines.Select(line =>
            {
                var start = new Point(selection.Left - pad + line.X * sx, selection.Top - pad + line.Y * sy);
                var end = start + new Vector(line.Width * sx, line.Height * sy);
                return NewMark(start) with { Tool = Tool.Rectangle, Points = [start, end],
                    Color = Colors.OrangeRed, Filled = false, Radius = 0, Thickness = 2, Dash = DashStyles.Solid };
            }).ToArray();
            busy = null;
            marks.AddRange(suggestions);
            Refresh();
            bool confirm;
            try
            {
                confirm = MessageBox.Show(this, $"已标出 {suggestions.Length} 行疑似敏感内容。是否用实色遮挡整行？",
                    "隐私打码", MessageBoxButton.YesNo) == MessageBoxResult.Yes;
            }
            finally
            {
                foreach (var mark in suggestions) marks.Remove(mark);
            }
            if (confirm)
            {
                Remember();
                marks.AddRange(suggestions.Select(mark => mark with { Color = Colors.Black, Filled = true }));
            }
        }
        catch (Exception ex) { if (IsVisible) ShowError("隐私打码失败", ex.Message); }
        finally
        {
            busy = null;
            if (IsVisible) Refresh();
        }
    }
}
