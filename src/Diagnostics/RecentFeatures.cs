using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing = System.Drawing;

namespace Kakapia;

internal sealed partial class CaptureWindow
{
    private static void VerifyLibraryComparison(BitmapSource image, string report, StringBuilder log)
    {
        string a = Path.ChangeExtension(report, ".baseline.fixture.png");
        string b = Path.ChangeExtension(report, ".compare.fixture.png");
        WritePng(image, a);
        var changed = new WriteableBitmap(image);
        changed.WritePixels(new Int32Rect(3, 3, 1, 1), new byte[] { 0, 0, 250, 255 }, 4, 0);
        changed.Freeze();
        WritePng(changed, b);
        var home = new Dashboard((App)Application.Current) { ShowActivated = false };
        try
        {
            home.Show();
            home.UpdateLayout();
            home.VerifyLibraryCardActions(a, b);
            home.ShowLibrary();
            home.StageLibraryPreview(a,b);
            home.UpdateLayout();
            RenderDashboard(home,Path.ChangeExtension(report,".library-ready.png"));
            for(int mode=0;mode<=3;mode++)
            {
                var folder=Path.ChangeExtension(report,$".export-{mode}");
                Dashboard.ExportImages([new FileInfo(a),new FileInfo(b)],folder,mode,mode%3,85,.5);
                var files=Directory.GetFiles(folder);
                if (mode==3 && files.Any(file=>file.EndsWith(".png.png",StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("导出文件重复扩展名");
                var actual=ReadImageFile(files[0]);
                if(files.Length!=(mode==3?2:1)||actual.PixelWidth!=image.PixelWidth*(mode is 1 or 2?1:.5)||
                    actual.PixelHeight!=image.PixelHeight*(mode==0?1:.5))
                    throw new InvalidOperationException("拼接或缩放尺寸错误");
            }
            log.AppendLine("素材库：横向/纵向/网格拼接、逐张缩放与 PNG/JPEG/BMP 解码通过");
            var stitch=Path.ChangeExtension(report,".pixel-check");
            Dashboard.ExportImages([new FileInfo(b),new FileInfo(b)],stitch,1,0,85,1);
            var joined=ReadImageFile(Directory.GetFiles(stitch).Single());
            if (ReadColorHex(joined,3,3)!="#FA0000" || ReadColorHex(joined,image.PixelWidth+3,3)!="#FA0000")
                throw new InvalidOperationException("拼接像素未保留");
            log.AppendLine("跨页选中、缩略图缩放、拼接两端像素和导出扩展名通过");
            var diff = ImageComparison.MakeDifference(image, changed);
            if (ReadColorHex(diff, 3, 3) != "#FA4444" || ReadColorHex(diff, 4, 3) == "#FA4444")
                throw new InvalidOperationException("像素对比没有精确标记变化。");
            var sizeDiff = ImageComparison.MakeDifference(image, new CroppedBitmap(image, new Int32Rect(0, 0, 50, 50)));
            if (ReadColorHex(sizeDiff, 51, 3) != "#9144EB")
                throw new InvalidOperationException("对比未标出仅存在于一张图的范围。");
            log.AppendLine("素材库：触发贴图、选基准和打开对比菜单，三种视图及差异像素通过");
        }
        finally
        {
            home.Close();
            File.Delete(a);
            File.Delete(b);
        }
    }

    private static void VerifyRecentInteractions(DesktopFrame desktop, string report, StringBuilder log)
    {
        var overlay = new CaptureWindow(desktop) { ShowActivated = false };
        string region = Path.ChangeExtension(report, ".region.fixture.json");
        try
        {
            overlay.Show();
            overlay.UpdateLayout();
            var saved = new Rect(96, 110, 220, 144);
            overlay.selection = saved;
            overlay.Refresh();
            overlay.RememberRegion(region);
            overlay.selection = new Rect(20, 20, 40, 42);
            overlay.SelectStoredRegion(region, reload: false);
            if ((overlay.selection.TopLeft - saved.TopLeft).Length > 2
                || Math.Abs(overlay.selection.Width - saved.Width) > 2)
                throw new InvalidOperationException("上次选区不能还原。");
            var before = overlay.frame.Image;
            long started = Environment.TickCount64;
            WaitForUi(overlay.RefreshAfterDelay());
            if (ReferenceEquals(before, overlay.frame.Image) || Environment.TickCount64 - started < 3000)
                throw new InvalidOperationException("延时截图未重新读取画面或倒计时过短。");
            log.AppendLine("延时截图：实际等待后重新抓屏；上次选区：独立配置文件保存和恢复通过");

            Point[] path = [new(40, 40), new(100, 45), new(109, 92), new(58, 94)];
            var size = new Size(overlay.frame.Image.PixelWidth, overlay.frame.Image.PixelHeight);
            foreach (var mode in new[] { ShapeMode.Polygon, ShapeMode.Polyline, ShapeMode.Freehand })
            {
                var mask = BuildShapePath(path, mode) ?? throw new InvalidOperationException("截图路径未生成。");
                var result = ComposeShapes(overlay.frame.Image, size, [mask]);
                if (result.PixelWidth < 40 || result.PixelHeight < 30)
                    throw new InvalidOperationException("异形截图路径输出错误：" + mode);
            }
            log.AppendLine("多边形、折线、自由轮廓：生产路径构建和实际像素输出通过");
            VerifySpotlightAndRedaction(log);

            var card = overlay.RecordingSetupCard(new Drawing.Rectangle(80, 120, 320, 240), (_, _, _, _) => { });
            try
            {
                var labels = card.Body.Children.OfType<CheckBox>().Select(x => x.Content?.ToString()).ToArray();
                if (!new[] { "优先硬件编码（可用时）", "防中断 MP4（实验）", "录制麦克风", "录制前倒计时 3 秒", "鼠标点击高亮", "快捷键回显" }.All(labels.Contains))
                    throw new InvalidOperationException("录屏设置遗漏新增选项。");
            }
            finally { card.Window.Close(); }

            var bitmap = BitmapSource.Create(320, 240, 96, 96, PixelFormats.Bgr32, null, new byte[320 * 240 * 4], 320 * 4);
            bitmap.Freeze();
            var captureArea = new Drawing.Rectangle(desktop.Bounds.Left + 100, desktop.Bounds.Top + 120, 320, 240);
            using (var tools = new RecordingTools(overlay, captureArea, gif: true))
            {
                tools.PrepareFeedbackSample();
                var rendered = tools.Compose(bitmap);
                var sample = new byte[rendered.PixelWidth * rendered.PixelHeight * 4];
                rendered.CopyPixels(sample, rendered.PixelWidth * 4, 0);
                bool hasYellow = false, hasText = false;
                for (int i = 0; i < sample.Length; i += 4)
                {
                    if (sample[i + 2] > 140 && sample[i + 1] > 100 && sample[i] < 70) hasYellow = true;
                    if (sample[i + 2] > 220 && sample[i + 1] > 220 && sample[i] > 220) hasText = true;
                }
                if (!hasYellow || !hasText)
                    throw new InvalidOperationException("录屏画面没有合成点击圆环和快捷键。");
                WritePng(rendered, Path.ChangeExtension(report, ".feedback.png"));
            }
            log.AppendLine("录屏反馈：向真实 GIF 帧合成链路注入点击及快捷键，核对两种像素标识");
        }
        finally
        {
            overlay.Close();
            File.Delete(region);
        }
    }

    private static void VerifySpotlightAndRedaction(StringBuilder log)
    {
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 700, 180));
            dc.DrawText(Text("support@example.com", new Typeface("Segoe UI"), 34, Brushes.Black), new Point(22, 60));
        }
        var fixture = new RenderTargetBitmap(700, 180, 96, 96, PixelFormats.Pbgra32);
        fixture.Render(drawing);
        fixture.Freeze();
        var hits = Task.Run(() => DetectSensitiveLines(fixture)).GetAwaiter().GetResult();
        if (!hits.Any(line => line.Value.Contains("@", StringComparison.Ordinal) && line.Width > 0))
            throw new InvalidOperationException("本地 OCR 打码未识别样图的邮箱。");
        using (var dc = drawing.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 700, 180));
            DrawSpotlight(dc, new Rect(0, 0, 700, 180), new Rect(40, 50, 200, 80));
        }
        var lit = new RenderTargetBitmap(700, 180, 96, 96, PixelFormats.Pbgra32);
        lit.Render(drawing);
        if (ReadColorHex(lit, 50, 70) != "#FFFFFF" || ReadColorHex(lit, 20, 70) == "#FFFFFF")
            throw new InvalidOperationException("聚光灯没有正确压暗外侧区域。");
        log.AppendLine("聚光灯：验证内外像素；隐私打码：本地 OCR 对真实样图定位邮箱");
    }

    private static void VerifyMicrophone(StringBuilder log)
    {
        if (!ScreenRecorderLib.Recorder.GetSystemAudioCaptureDevices().Any(device => device.IsDefaultDevice))
        {
            log.AppendLine("麦克风实录：[环境不支持] 没有默认麦克风");
            return;
        }
        try
        {
            VerifyRecording(microphone: true);
            log.AppendLine("麦克风实录：生成含音轨的 MP4，并验证裁剪");
        }
        catch (Exception ex) { throw new InvalidOperationException("麦克风实录未通过", ex); }
    }

    private static void WaitForUi(Task task)
    {
        if (task.IsCompleted) { task.GetAwaiter().GetResult(); return; }
        var frame = new DispatcherFrame();
        _ = task.ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }
}

internal partial class Dashboard
{
    private void ActivateLibraryItem(Button card, string label)
    {
        var item = card.ContextMenu.Items.OfType<MenuItem>().Single(x => Equals(x.Header, label));
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    internal void StageLibraryPreview(string first, string second)
    {
        libraryLoadVersion++;
        LibraryGrid.Children.Clear();
        LibraryEmpty.Visibility=Visibility.Collapsed;
        LibraryCount.Text="已保存 · 2 个素材";
        currentFiles=[new FileInfo(first),new FileInfo(second)];
        foreach(var f in currentFiles)
        {
            var thumb=Preview(f) ?? throw new InvalidOperationException("缩略图为空");
            LibraryGrid.Children.Add(Card(f,thumb,false));
        }
        SelectPage(this,new RoutedEventArgs());
        if(BatchActions.Visibility!=Visibility.Visible)throw new InvalidOperationException("批量工具栏未显示");
    }
    internal void VerifyLibraryCardActions(string first, string second)
    {
        var a = Card(new FileInfo(first), null, false);
        var b = Card(new FileInfo(second), null, false);
        LibraryGrid.Children.Add(a);
        LibraryGrid.Children.Add(b);
        var box = ((Grid)a.Content).Children.OfType<CheckBox>().Single();
        box.IsChecked = true;
        box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (Picked().Length != 1 || !IsPicked(a)) throw new InvalidOperationException("素材复选框选择失败");
        SelectPage(this,new RoutedEventArgs());
        if (PickFiles().Length != 2 || PickFiles()[1].FullName != new FileInfo(second).FullName)
            throw new InvalidOperationException("素材多选错误");
        currentFiles = [new FileInfo(first),new FileInfo(second)];
        LibraryGrid.Children.Remove(a);
        if (PickFiles().Length!=2) throw new InvalidOperationException("切页丢失选择");
        LibraryGrid.Children.Add(a);
        ThumbScale.Value=210;
        if(a.Width!=228)throw new InvalidOperationException("缩略图缩放失败");
        ThumbScale.Value=150;
        ClearPicked();
        currentFiles=[];
        if (box.IsChecked == true || Picked().Length != 0) throw new InvalidOperationException("素材取消选择错误");
        LibraryGrid.Children.Remove(a);
        LibraryGrid.Children.Remove(b);
        if (a.ContextMenu.Style != FindResource("CaptureMenu"))
            throw new InvalidOperationException("素材库菜单未跟随主题。");
        var pixels = new Border();
        var hold = new Button();
        AttachLibraryActions(hold, pixels, new FileInfo(first));
        var quick = ((Grid)pixels.Child).Children.OfType<Button>().Single(x => Equals(x.Content, "贴图"));
        quick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var pin = Application.Current.Windows.OfType<Window>().Single(x => x.Title == "kakapia · 贴图");
        try
        {
            ActivatePinItem("鼠标穿透");
            var handle = new WindowInteropHelper(pin).Handle;
            if (!PinPassThrough(handle))
                throw new InvalidOperationException("贴图穿透未生效。");
            RestoreFromCard();
            if (PinPassThrough(handle))
                throw new InvalidOperationException("贴图穿透恢复失败。");
            ActivatePinItem("隐藏贴图");
            if (pin.IsVisible) throw new InvalidOperationException("贴图隐藏未生效。");
            RestoreFromCard();
            if (!pin.IsVisible) throw new InvalidOperationException("贴图未恢复显示。");
        }
        finally { pin.Close(); }

        ActivateLibraryItem(a, "设为对比基准");
        ActivateLibraryItem(b, "与基准图对比…");
        var compare = OwnedWindows.OfType<ImageComparison>().Single();
        try
        {
            for (int i = 0; i < 3; i++)
            {
                compare.SetView(i);
                compare.UpdateLayout();
            }
        }
        finally { compare.Close(); }

        void ActivatePinItem(string label)
        {
            var item = pin.ContextMenu.Items.OfType<MenuItem>().Single(x => Equals(x.Header, label));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }

        void RestoreFromCard()
        {
            var recovery = Application.Current.Windows.OfType<Window>().Single(x => x.IsVisible && x != pin && x.Title == "kakapia · 恢复贴图");
            recovery.Close();
        }
    }

    private static bool PinPassThrough(IntPtr hwnd) => (ReadPinStyle(hwnd, -20).ToInt64() & 0x20) != 0;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr ReadPinStyle(IntPtr hwnd, int index);
}
