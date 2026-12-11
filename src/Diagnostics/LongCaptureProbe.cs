using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kakapia;

/// <summary>
/// 长截图链路的自动化体检：自己建一个可滚动窗口，抓两帧、比对像素、试装滚轮钩子。
/// 出问题时把报告发回来，就能区分是"抓屏拿不到画面"还是"钩子没挂上"还是"DIP 换算不对"。
/// </summary>
internal static class LongCaptureProbe
{
    private const int WhMouseLl = 14;
    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint thread);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr GetModuleHandle(string? name);

    private static HookProc? keepAlive;

    internal static async void Run(string report, Action<int> completed)
    {
        var log = new StringBuilder();
        Window? window = null;
        try
        {
            var panel = new StackPanel();
            for (int index = 0; index < 200; index++)
                panel.Children.Add(new TextBlock
                {
                    Text = $"第 {index + 1} 行 · 长截图自检专用内容 ABCDEFGH-{index}",
                    FontSize = 14, Margin = new Thickness(2)
                });
            var viewer = new ScrollViewer
            {
                Content = panel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Visible
            };
            window = new Window
            {
                Content = viewer, Width = 520, Height = 420,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = 260, Top = 200,
                Background = Brushes.White
            };
            window.Show();
            window.UpdateLayout();
            await System.Threading.Tasks.Task.Delay(400);   // 让窗口真正画出来（不能 Thread.Sleep，会卡住 UI 线程不重绘）

            var topLeft = window.PointToScreen(new Point(0, 0));
            var bottomRight = window.PointToScreen(new Point(window.ActualWidth, window.ActualHeight));
            int width = (int)Math.Round(bottomRight.X - topLeft.X);
            int height = (int)Math.Round(bottomRight.Y - topLeft.Y);
            log.AppendLine($"窗口：DIP {window.ActualWidth:0}×{window.ActualHeight:0} → 物理 {width}×{height} @ ({topLeft.X:0},{topLeft.Y:0})");
            log.AppendLine($"系统 DPI：{DpiOf()} ｜ 虚拟桌面：{System.Windows.Forms.SystemInformation.VirtualScreen}");

            var area = new System.Drawing.Rectangle((int)topLeft.X, (int)topLeft.Y, width, height);
            var first = DesktopFrame.Read(area);
            viewer.ScrollToVerticalOffset(320);
            await System.Threading.Tasks.Task.Delay(300);
            var second = DesktopFrame.Read(area);
            log.AppendLine(Similar(first, second)
                ? "抓屏：滚动前后两帧完全一样 —— 抓屏拿到的可能是旧画面，或被别的窗口遮住"
                : "抓屏：滚动前后两帧不同 —— 抓屏正常");

            keepAlive = (code, wParam, lParam) => IntPtr.Zero;
            IntPtr hook = SetWindowsHookEx(WhMouseLl, keepAlive, GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero)
                log.AppendLine("滚轮钩子：安装失败，错误码 " + Marshal.GetLastWin32Error());
            else
            {
                log.AppendLine("滚轮钩子：安装成功");
                UnhookWindowsHookEx(hook);
            }
            keepAlive = null;

            try
            {
                var displays = ScreenRecorderLib.Recorder.GetDisplays();
                log.AppendLine($"录屏组件：{displays.Count} 台显示器");
            }
            catch (Exception ex)
            {
                log.AppendLine("录屏组件报错：" + ex.Message);
            }

            log.AppendLine("结论：以上四项都正常时，长截图/录屏在代码层面是通的，问题在目标窗口或交互层面。");
            File.WriteAllText(report, log.ToString());
            completed(0);
        }
        catch (Exception ex)
        {
            log.AppendLine("自检异常：" + ex);
            File.WriteAllText(report, log.ToString());
            completed(1);
        }
        finally
        {
            window?.Close();
        }
    }

    private static string DpiOf()
    {
        try
        {
            var source = PresentationSource.FromVisual(Application.Current.MainWindow ?? new Window());
            if (source?.CompositionTarget != null)
                return $"{source.CompositionTarget.TransformToDevice.M11 * 96:0}";
        }
        catch (Exception)
        {
        }
        return "未知";
    }

    /// <summary>粗略比对两帧：每隔 40 像素采一点，差异比例低于 1% 认为相同。</summary>
    private static bool Similar(BitmapSource first, BitmapSource second)
    {
        if (first.PixelWidth != second.PixelWidth || first.PixelHeight != second.PixelHeight)
            return false;
        int stride = first.PixelWidth * 4;
        var a = new byte[stride * first.PixelHeight];
        var b = new byte[stride * second.PixelHeight];
        first.CopyPixels(a, stride, 0);
        second.CopyPixels(b, stride, 0);
        int different = 0, sampled = 0;
        for (int y = 0; y < first.PixelHeight; y += 40)
            for (int x = 0; x < first.PixelWidth; x += 40)
            {
                int offset = y * stride + x * 4;
                sampled++;
                if (Math.Abs(a[offset] - b[offset]) > 8)
                    different++;
            }
        return sampled == 0 || different * 100 / sampled < 1;
    }
}
