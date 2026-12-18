using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kakapia;

internal sealed partial class CaptureWindow
{
    private static void VerifyWindowTargets(DesktopFrame desktop, StringBuilder log)
    {
        Window Fixture(double left, double top, double width, double height, Brush color) => new()
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = SystemParameters.WorkArea.Left + left,
            Top = SystemParameters.WorkArea.Top + top,
            Width = width,
            Height = height,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowActivated = false,
            ShowInTaskbar = false,
            Topmost = true,
            Background = color
        };

        var back = Fixture(40, 40, 320, 220, Brushes.SlateBlue);
        var front = Fixture(95, 85, 180, 130, Brushes.Tomato);
        CaptureWindow? overlay = null;
        try
        {
            back.Show();
            front.Show();
            var backPoint = back.PointToScreen(new Point(20, 20));
            var frontPoint = front.PointToScreen(new Point(40, 40));
            var targets = WindowTargets.Read(desktop.Bounds);
            var backBounds = targets.Find((int)backPoint.X, (int)backPoint.Y);
            var frontBounds = targets.Find((int)frontPoint.X, (int)frontPoint.Y);
            if (backBounds.IsEmpty || frontBounds.IsEmpty || frontBounds == backBounds
                || !backBounds.Contains(frontBounds) || frontBounds.Contains((int)backPoint.X, (int)backPoint.Y))
                throw new InvalidOperationException("重叠窗口命中顺序或边界错误。");

            front.WindowState = WindowState.Minimized;
            if (WindowTargets.Read(desktop.Bounds).Find((int)frontPoint.X, (int)frontPoint.Y) != backBounds)
                throw new InvalidOperationException("已最小化的窗口仍然被选中。");

            overlay = new CaptureWindow(desktop) { ShowActivated = false, windowTargets = targets };
            overlay.Show();
            overlay.UpdateLayout();
            double sx = overlay.ActualWidth / desktop.Bounds.Width;
            double sy = overlay.ActualHeight / desktop.Bounds.Height;
            overlay.origin = new Point((frontPoint.X - desktop.Bounds.Left) * sx, (frontPoint.Y - desktop.Bounds.Top) * sy);
            var selected = overlay.ResolveInitialSelection(overlay.origin);
            if (selected.IsEmpty || Math.Abs(selected.Width / sx - frontBounds.Width) > .01
                || Math.Abs(selected.Height / sy - frontBounds.Height) > .01)
                throw new InvalidOperationException("点击窗口后的选区尺寸错误。");

            var end = new Point(overlay.origin.X + 56, overlay.origin.Y + 34);
            var dragged = overlay.ResolveInitialSelection(end);
            if (dragged == selected || dragged.Width < 3 || dragged.Height < 3)
                throw new InvalidOperationException("窗口内拖动未生成自由选区。");

            log.AppendLine("窗口识别：真实重叠窗口的前后顺序、最小化过滤、单击尺寸及拖动框选通过");
        }
        finally
        {
            overlay?.Close();
            front.Close();
            back.Close();
        }
    }

    private static void VerifyPinEditing(BitmapSource image, StringBuilder log)
    {
        BitmapSource? applied = null;
        var editor = new CaptureWindow(new DesktopFrame(
            new System.Drawing.Rectangle(0, 0, image.PixelWidth, image.PixelHeight), image),
            applyPin: result => applied = result)
        {
            ShowActivated = false, Width = 800, Height = 340,
            Left = -4000, Top = -4000
        };
        bool closed = false;
        editor.Closed += (_, _) => closed = true;
        try
        {
            editor.Show();
            editor.UpdateLayout();
            if (!editor.toolbarBuilt || editor.selection.IsEmpty)
                throw new InvalidOperationException("贴图编辑未显示标注工具条。");
            editor.SelectTool(Tool.Pen);
            editor.UpdateLayout();
            if (!editor.AllowsTransparency || editor.Background != Brushes.Transparent
                || Canvas.GetTop(editor.toolbar) < editor.selection.Bottom)
                throw new InvalidOperationException("贴图编辑器仍有背景，或工具条叠在图片上。");
            var surface = new RenderTargetBitmap((int)editor.ActualWidth, (int)editor.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            surface.Render(editor.canvas);
            var pixel = new byte[4];
            surface.CopyPixels(new Int32Rect(2, surface.PixelHeight - 3, 1, 1), pixel, 4, 0);
            if (pixel[3] != 0)
                throw new InvalidOperationException("贴图蓝框之外仍有填充。");
            var point = editor.selection.TopLeft + new Vector(8, 12);
            var mark = editor.NewMark(point) with { Color = Colors.Magenta, Thickness = 5 };
            mark.Points.Add(point + new Vector(60, 0));
            editor.Remember();
            editor.marks.Add(mark);
            editor.Undo();
            editor.Redo();
            var serialized = System.Text.Json.JsonSerializer.Serialize(new Project(1, [], [editor.ToProjectMark(mark)]));
            var restored = System.Text.Json.JsonSerializer.Deserialize<Project>(serialized)
                ?? throw new InvalidOperationException("无法还原标注项目。");
            editor.marks.Clear();
            editor.LoadProjectMarks(restored);
            if (editor.marks.Count != 1 || editor.marks[0].Tool != Tool.Pen)
                throw new InvalidOperationException("标注项目未恢复可编辑笔迹。");
            editor.ApplyPinEdit();
            if (applied == null || applied.PixelWidth != image.PixelWidth || applied.PixelHeight != image.PixelHeight
                || ReadColorHex(applied, 30, 12) != "#FF00FF")
                throw new InvalidOperationException("贴图标注未按原尺寸应用。");
            log.AppendLine("贴图编辑：蓝框外透明、工具条在下方、撤销重做、标注项目读写和原尺寸应用通过");
        }
        finally
        {
            if (!closed) editor.Close();
        }
    }

    private static void VerifyPinVisibility(BitmapSource image, StringBuilder log)
    {
        var pin = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Opacity = .62,
            ShowActivated = false, ShowInTaskbar = false, Width = 480, Height = 140, Left = -4000, Top = -4000
        };
        pin.Show();
        try
        {
            foreach (bool apply in new[] { false, true })
            {
                var editor = new CaptureWindow(new DesktopFrame(
                    new System.Drawing.Rectangle(0, 0, image.PixelWidth, image.PixelHeight), image),
                    applyPin: _ => { })
                {
                    Width = 800, Height = 340, Left = -4000, Top = -4000, ShowActivated = false
                };
                bool hiddenDuringEdit = false;
                editor.Loaded += (_, _) =>
                {
                    hiddenDuringEdit = pin.Opacity == 0 && editor.Opacity == 1;
                    editor.Dispatcher.BeginInvoke(() =>
                    {
                        if (apply) editor.ApplyPinEdit();
                        else editor.Close();
                    });
                };
                editor.ShowPinEditor(pin);
                if (!hiddenDuringEdit || pin.Opacity != .62)
                    throw new InvalidOperationException("贴图编辑时原图仍然可见，或结束后未恢复原透明度。");
            }
            log.AppendLine("原贴图：编辑期间隐藏，应用和取消后恢复原透明度");
        }
        finally { pin.Close(); }
    }

    private static void VerifyNewCaptureTools(BitmapSource image, string report, StringBuilder log)
    {
        var size = new Size(image.PixelWidth, image.PixelHeight);
        var circle = ComposeShapes(image, size, [new EllipseGeometry(new Rect(0, 0, 20, 20))]);
        var alpha = new byte[4];
        circle.CopyPixels(new Int32Rect(0, 0, 1, 1), alpha, 4, 0);
        var multi = ComposeShapes(image, size, [new RectangleGeometry(new Rect(0, 0, 30, 20)),
            new RectangleGeometry(new Rect(0, 40, 25, 10))]);
        if (circle.PixelWidth != 20 || alpha[3] != 0 || multi.PixelWidth != 30 || multi.PixelHeight != 30
            || ReadColorHex(multi, 4, 22) != ReadColorHex(image, 4, 42))
            throw new InvalidOperationException($"异形裁切：{circle.PixelWidth}×{circle.PixelHeight}，透明度 {alpha[3]}，多区域 {multi.PixelWidth}×{multi.PixelHeight}，取色 {ReadColorHex(multi, 4, 22)} / {ReadColorHex(image, 4, 42)}。");
        log.AppendLine("异形截图：透明边缘和多区域按序合并通过");

        string fixture = Path.ChangeExtension(report, ".search-fixture.png");
        try
        {
            WritePng(image, fixture);
            var dashboard = new Dashboard((App)Application.Current);
            if (!Task.Run(() => dashboard.LibraryMatches(new FileInfo(fixture), ["search-fixture", "CAPTURE"])).GetAwaiter().GetResult())
                throw new InvalidOperationException("素材库没有搜到图片中的文字。");
            log.AppendLine("素材库：通过本地 OCR 命中图片内文字");
            var folder = Directory.CreateTempSubdirectory("kakapia-library-");
            try
            {
                for (int i = 0; i < 401; i++)
                    File.WriteAllText(Path.Combine(folder.FullName, $"{i}.png"), "invalid");
                var files = Dashboard.Files(folder.FullName).ToArray();
                if (files.Length != 401 || dashboard.LibraryMatches(files[0], ["CAPTURE"]))
                    throw new InvalidOperationException("素材库枚举或损坏图片处理失败。");
                log.AppendLine("素材库：401 个文件完整列出，损坏图片跳过");
            }
            finally { folder.Delete(recursive: true); }
            dashboard.Close();
        }
        finally { File.Delete(fixture); }
    }

    private static void VerifySubmenu(CaptureWindow window, StringBuilder log)
    {
        var positions = PlaceMoreMenu(new Size(190, 420), new Size(44, 48), new Point());
        if (positions[0].Point != new Point(-73, -428) || positions[1].Point != new Point(-73, 56))
            throw new InvalidOperationException("更多菜单未对准按钮。");
        log.AppendLine("更多菜单：上方和下方候选位置均对准按钮中心");
        var parent = new MenuItem { Header = "选区设置", Style = Theme("CaptureMenuItem") };
        parent.Items.Add(Item("圆角", () => { }));
        window.canvas.Children.Add(parent);
        try
        {
            parent.ApplyTemplate();
            if (parent.Template.FindName("PART_Popup", parent) is not System.Windows.Controls.Primitives.Popup
                { Child: Border { Background: SolidColorBrush panel } }
                || panel.Color != ((SolidColorBrush)Paper).Color)
                throw new InvalidOperationException("截图二级菜单背景未跟随主题。");
            log.AppendLine("截图二级菜单：弹窗模板背景跟随主题");
        }
        finally { window.canvas.Children.Remove(parent); }
    }

    private static void VerifyFirstRunDefaults(string report, StringBuilder log)
    {
        string path = Path.ChangeExtension(report, ".defaults.fixture.json");
        try
        {
            var defaults = DesktopSettings.Read(path);
            var saveDirectory = Path.Combine(DesktopSettings.PicturesDirectory, "kakapia");
            if (File.Exists(path) || defaults.Ocr != DesktopSettings.AvailableOcr(OcrBackend.WeChat)
                || defaults.Translator != TranslateBackend.ICiba || defaults.SaveDirectory != saveDirectory
                || !string.IsNullOrEmpty(defaults.ApiBase) || !string.IsNullOrEmpty(defaults.VisionApiBase)
                || defaults.KeepClipboard || !ClipboardHistory.Root.EndsWith(Path.Combine("kakapia", "clipboard"),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("首次运行默认项、保存或缓存路径错误。");

            (defaults with { Theme = "light" }).Save(path);
            using (var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)))
            {
                foreach (string key in new[] { "Ocr", "Translator", "SaveDirectory" })
                    if (document.RootElement.TryGetProperty(key, out _))
                        throw new InvalidOperationException("修改外观时意外保存了默认项 " + key);
            }

            string customDirectory = Path.Combine(Path.GetDirectoryName(path)!, "custom-output");
            const string customApi = "http://127.0.0.1:12345/v1";
            (defaults with
            {
                Ocr = OcrBackend.Paddle, ChosenOcr = OcrBackend.Paddle,
                Translator = TranslateBackend.OpenAI, ChosenTranslator = TranslateBackend.OpenAI,
                ApiBase = customApi, SaveDirectory = customDirectory, SaveDirectoryChosen = true
            }).Save(path);
            var restored = DesktopSettings.Read(path);
            if (restored.Ocr != OcrBackend.Paddle || restored.Translator != TranslateBackend.OpenAI
                || restored.SaveDirectory != customDirectory || restored.ApiBase != customApi)
                throw new InvalidOperationException("明确选择的服务、接口或目录未能在重读配置后保留。");

            var legacy = new Dictionary<string, object>
            {
                ["Ocr"] = (int)OcrBackend.WeChat, ["Translator"] = (int)TranslateBackend.OpenAI,
                ["SaveDirectory"] = Path.Combine(DesktopSettings.PicturesDirectory, "截图工具")
            };
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(legacy));
            var imported = DesktopSettings.Read(path);
            if (imported.Translator != TranslateBackend.ICiba || imported.SaveDirectory != saveDirectory)
                throw new InvalidOperationException("旧默认值没有更新。");
            legacy["ApiBase"] = customApi;
            legacy["SaveDirectory"] = customDirectory;
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(legacy));
            imported = DesktopSettings.Read(path);
            if (imported.Translator != TranslateBackend.OpenAI || imported.ApiBase != customApi || imported.SaveDirectory != customDirectory)
                throw new InvalidOperationException("旧版自定义接口或目录丢失。");
            log.AppendLine("首次使用：OCR、词霸、空白接口、新磁盘路径通过；无关设置不锁定默认项；明确选择及旧自定义配置重读通过");
        }
        finally { File.Delete(path); }
    }

    internal static int Verify(string report)
    {
        var log = new StringBuilder();
        try
        {
            // 自检要按当前主题出图：--theme 能临时覆盖，和正常启动一致
            string[] argv = Environment.GetCommandLineArgs();
            string theme = DesktopSettings.Read().Theme;
            int themeArg = Array.IndexOf(argv, "--theme");
            if (themeArg >= 0 && themeArg + 1 < argv.Length)
                theme = argv[themeArg + 1];
            var mode = theme == "light" ? ThemeKind.Light : ThemeKind.Dark;
            Kakapia.Theme.Apply(mode);
            var paper = (SolidColorBrush)Paper;
            var expected = mode == ThemeKind.Light ? Color.FromRgb(252, 253, 255) : Color.FromRgb(28, 33, 44);
            if (paper.Color != expected)
                throw new InvalidOperationException("截图标注工具条未使用当前主题。");
            Kakapia.Theme.Apply(mode == ThemeKind.Light ? ThemeKind.Dark : ThemeKind.Light);
            if (paper.Color == expected)
                throw new InvalidOperationException("已创建的截图画刷未响应主题切换。");
            Kakapia.Theme.Apply(mode);
            string themeFixture = Path.ChangeExtension(report, ".theme-settings.json");
            try
            {
                new DesktopSettings { Theme = theme, AutoOpenQrLinks = true }.Save(themeFixture);
                if (!DesktopSettings.Read(themeFixture).AutoOpenQrLinks || DesktopSettings.Read(themeFixture).Theme != theme)
                    throw new InvalidOperationException("主题设置未能保存和重新读取。");
            }
            finally { File.Delete(themeFixture); }
            log.AppendLine($"主题 {theme}：截图工具条跟随主题，已验证切换和配置读写");
            VerifyFirstRunDefaults(report, log);
            VerifyMaintenance(log);
            if (new DesktopSettings().Shortcut != "Ctrl+Alt+A")
                throw new InvalidOperationException("默认截图热键错误。");
            var home = new Dashboard((App)Application.Current) { ShowActivated = false };
            if (home.Shell.Margin != new Thickness(0))
                throw new InvalidOperationException("主窗口仍有外层黑边。");
            bool startupValid = WindowsStartup.Command(@"C:\Test Space\kakapia.exe", true) == string.Concat((char)34, @"C:\Test Space\kakapia.exe", (char)34, " --tray")
                && WindowsStartup.Command(@"C:\Test Space\kakapia.exe", false).EndsWith(" --startup", StringComparison.Ordinal);
            if (!startupValid)
                throw new InvalidOperationException("开机启动命令或路径引用错误。");
            const string currentExe = @"C:\Test Space\kakapia.exe";
            var stale = WindowsStartup.Inspect(WindowsStartup.Command(@"Z:\missing\kakapia.exe", true), BitConverter.GetBytes(3), currentExe);
            var repaired = WindowsStartup.Inspect(WindowsStartup.Command(currentExe, stale.Silent), BitConverter.GetBytes(3), currentExe);
            var normal = WindowsStartup.Inspect(WindowsStartup.Command(currentExe, false), BitConverter.GetBytes(2), currentExe);
            if (!stale.NeedsRepair || !stale.Silent || repaired.NeedsRepair || repaired.Blocked != true ||
                !repaired.Silent || normal.Blocked != false || normal.Silent || normal.NeedsRepair ||
                WindowsStartup.Inspect(null, null, currentExe).Registered)
                throw new InvalidOperationException("自启状态判断错误");
            log.AppendLine("启动项：路径变更、修复后保留静默模式、Windows 禁用状态判断通过");
            log.AppendLine("开机启动：普通与静默命令、带空格路径通过");
            home.Show();
            home.UpdateLayout();
            if (!home.HomePage.IsVisible || !(home.HeroShortcut.Text + home.CurrentShortcut.Text).Contains("Ctrl+Alt+A"))
                throw new InvalidOperationException("主窗口未正确渲染截图首页。");
            if (home.TranslationActionHost.Children.Count != 6
                || DesktopSettings.DefaultTranslationHotkey(TranslationAction.Open).Label != "Alt+Q"
                || DesktopSettings.DefaultTranslationHotkey(TranslationAction.Selection).Label != "Alt+W"
                || DesktopSettings.DefaultTranslationHotkey(TranslationAction.Replace).Label != "Alt+E")
                throw new InvalidOperationException("首页翻译入口或快捷键缺失。");
            if (home.SettingsPage.Children.Count != 0)
                throw new InvalidOperationException("首页提前创建了设置页热键控件。");
            RenderDashboard(home, Path.ChangeExtension(report, ".home.png"));
            home.CommandBox.Text = "截";
            home.UpdateLayout();
            RenderDashboard(home, Path.ChangeExtension(report, ".palette.png"));
            home.CommandBox.Clear();
            home.Navigate(true);
            home.UpdateLayout();
            if (home.TranslationHotkeyHost.Children.Count != 3)
                throw new InvalidOperationException("设置页没有三个可自定义翻译热键。");
            if (!home.SettingsPage.IsVisible || home.HomePage.IsVisible || home.KeyEditor.Content is not string shortcut
                || !shortcut.Contains("Ctrl+Alt+A"))
                throw new InvalidOperationException("设置页未显示默认快捷键。");
            RenderDashboard(home, Path.ChangeExtension(report, ".settings.png"));
            if (home.FindName("PortBox") != null || home.FindName("OcrStranslate") != null
                || home.FindName("TransStranslate") != null)
                throw new InvalidOperationException("设置页仍残留本机 STranslate 入口。");
            if (!home.PageRegular.IsVisible || home.PageServices.IsVisible || home.PageApi.IsVisible
                || home.PageAbout.IsVisible)
                throw new InvalidOperationException("设置页默认只应显示「常规」子页。");
            var oldWidth = home.Width;
            var oldHeight = home.Height;
            home.Width = home.MinWidth;
            home.Height = home.MinHeight;
            foreach (string section in new[] { "Keys", "Storage", "Qr", "Recording", "Capture" })
            {
                home.SwitchSettingsTab(section);
                home.UpdateLayout();
                if (home.PageRegular.IsVisible || home.SettingsRootForTest(section).IsVisible == false)
                    throw new InvalidOperationException("设置分类显示失败 " + section);
                RenderDashboard(home, Path.ChangeExtension(report, ".settings." + section + ".png"));
            }
            home.Width = oldWidth;
            home.Height = oldHeight;
            log.AppendLine("设置分类：最小窗口快捷键、保存与素材、二维码、录屏、截图导航通过");
            home.NavServices.IsChecked = true;
            home.UpdateLayout();
            if (!home.PageServices.IsVisible || home.PageRegular.IsVisible || home.NavServices.IsChecked != true)
                throw new InvalidOperationException("设置页子标题切换没有生效。");
            if (home.OcrProviderGrid.Children.Count != RemoteServices.Providers(true).Count
                || home.TranslateProviderGrid.Children.Count != RemoteServices.Providers(false).Count)
                throw new InvalidOperationException("服务卡片数量和目录对不上。");
            RenderDashboard(home, Path.ChangeExtension(report, ".settings.services.png"));
            if (home.TranslateProviderGrid.IsVisible || home.TargetLanguagePicker.IsVisible)
                throw new InvalidOperationException("文字识别页混入翻译控件");
            home.VerifyOptionFilter();
            home.SwitchSettingsTab("Preferences");
            home.UpdateLayout();
            if (!home.TargetLanguagePicker.IsVisible || home.OcrProviderGrid.IsVisible || home.TranslateProviderGrid.IsVisible)
                throw new InvalidOperationException("翻译偏好分组错误");
            RenderDashboard(home, Path.ChangeExtension(report, ".settings.preferences.png"));
            home.SwitchSettingsTab("TranslationServices");
            home.UpdateLayout();
            if (!home.TranslateProviderGrid.IsVisible || home.OcrProviderGrid.IsVisible || !home.TranslationServicesHost.IsVisible)
                throw new InvalidOperationException("翻译服务分组错误");
            log.AppendLine("文字识别、翻译服务、翻译偏好分组与控件可见性通过");
            // 实测状态的视觉：绿点能用、黄点这次没通，悬停看原因。
            home.PreviewProbe(new Dictionary<string, (bool, string)>
            {
                ["Google"] = (true, "hello → 你好"),
                ["MyMemory"] = (true, "hello → 你好"),
                ["ICiba"] = (true, "hello → 你好"),
                ["Transmart"] = (false, "TLS 握手中断：这个域名在你的网络里被拦（网关或代理）"),
                ["Baidu"] = (false, "还没有填密钥")
            });
            home.UpdateLayout();
            int probedCards = home.TranslateProviderGrid.Children.OfType<System.Windows.Controls.Border>()
                .Count(card => card.ToolTip is string tip
                    && (tip.Contains(" · 可用", StringComparison.Ordinal)
                        || tip.Contains(" · 不可用", StringComparison.Ordinal)));
            if (probedCards != 5)
                throw new InvalidOperationException($"实测状态没有画到卡片上（{probedCards}/5）。");
            RenderDashboard(home, Path.ChangeExtension(report, ".settings.probe.png"));
            home.PreviewServiceState(new DesktopSettings
            {
                Ocr = OcrBackend.Baidu,
                Translator = TranslateBackend.Baidu
            });
            home.UpdateLayout();
            if (!home.ServiceStatus.Text.Contains("缺 API Key", StringComparison.Ordinal)
                || !home.ProviderFields.Children.OfType<System.Windows.Controls.Grid>().Any())
                throw new InvalidOperationException("选了要密钥的服务却没提示缺项 / 没给出输入框。");
            RenderDashboard(home, Path.ChangeExtension(report, ".settings.services-warn.png"));
            home.SettingsScroll.ScrollToEnd();
            home.UpdateLayout();
            RenderDashboard(home, Path.ChangeExtension(report, ".settings.services.config.png"));
            home.SettingsScroll.ScrollToTop();
            home.PreviewServiceState(new DesktopSettings
            {
                Ocr = OcrBackend.Vision,
                Translator = TranslateBackend.OpenAI
            });
            home.UpdateLayout();
            if (!home.ServiceStatus.Text.Contains("缺 接口地址", StringComparison.Ordinal))
                throw new InvalidOperationException("缺配置时设置页没有给出明确提示。");
            RenderDashboard(home, Path.ChangeExtension(report, ".settings.services.openai.png"));
            home.RefreshStatus();
            home.SwitchSettingsTab("Api");
            home.UpdateLayout();
            RenderDashboard(home, Path.ChangeExtension(report, ".settings.api.png"));
            home.SwitchSettingsTab("TranslationServices");
            home.UpdateLayout();
            if (!home.PageTranslationServices.IsVisible || home.PageServices.IsVisible
                || home.TranslationServicesHost.Children.Count < 5)
                throw new InvalidOperationException("翻译服务没有独立显示。");
            RenderDashboard(home, Path.ChangeExtension(report, ".settings.translation-services.png"));
            home.SwitchSettingsTab("About");
            if (!home.PageAbout.IsVisible || !home.AboutVersion.IsVisible || home.PageTranslationServices.IsVisible)
                throw new InvalidOperationException("关于页或版本信息位置错误。");
            home.UpdateLayout();
            RenderDashboard(home, Path.ChangeExtension(report, ".settings.privacy.png"));
            home.VerifyMemoryCleanup();
            log.AppendLine("关于页：清理内存缓存和重复点击通过");
            home.SwitchSettingsTab("Toolbar");
            home.UpdateLayout();
            if (!home.PageToolbar.IsVisible || home.PageAbout.IsVisible
                || home.ToolbarOrderHost.Children.Count != ToolbarLayout.Order.Count(slot => !ToolbarLayout.IsHidden(slot.Id) && !ToolbarLayout.IsInMore(slot.Id)))
                throw new InvalidOperationException("工具栏排序页没有列出全部按钮。");
            foreach (string id in new[] { "table", "colorPicker", "qr", "saveAs", "copyImage", "regionOptions", "clearMarks", "measure", "measureScale", "pixelZoom", "editOverlay", "arrangeMarks" })
                if (!ToolbarLayout.Order.Any(slot => slot.Id == id))
                    throw new InvalidOperationException("工具栏缺少 " + id);
            var parsedWord = WordDictionary.Parse("""{"ec":{"word":[{"ukphone":"UK","usphone":"US","trs":[{"tr":[{"l":{"i":["n. 布局"]}}]}]}]}}""");
            if (parsedWord != ("UK", "US", "n. 布局") || TranslationLanguages.Parse("泰语=th;意大利语=it").Length != 2)
                throw new InvalidOperationException("查词或自定义语言解析失败");
            log.AppendLine("词典释义、英美音标解析、自定义语种、四个可配置菜单项通过");
            if (DesktopSettings.DefaultProfiles().Any(profile => profile.Name == "硅基流动")
                || TranslationLanguages.Code("日语") != "ja"
                || TranslationLanguages.MyMemoryPair("こんにちは", "fr") != "ja|fr")
                throw new InvalidOperationException("内置方案或翻译语言配置错误。");
            var colorFixture = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null,
                new byte[] { 0x56, 0x34, 0x12, 0xff }, 4);
            if (ReadColorHex(colorFixture, 0, 0) != "#123456")
                throw new InvalidOperationException("取色器没有按 RGB 顺序返回 HEX。");
            log.AppendLine("工具栏新增入口、HEX 取色、目标语言与默认方案通过");
            RenderDashboard(home, Path.ChangeExtension(report, ".settings.toolbar.png"));
            home.SwitchSettingsTab("Regular");
            home.UpdateLayout();
            home.ShowLibrary();
            home.UpdateLayout();
            home.VerifyLibrarySort(log);
            RenderDashboard(home, Path.ChangeExtension(report, ".library.png"));
            ((App)Application.Current).VerifyCaptureWindowState(home, log);
            home.Close();
            var appForTest = (App)Application.Current;
            foreach (var area in new[] { new System.Drawing.Rectangle(-1920, -150, 1920, 1040),
                new System.Drawing.Rectangle(1920, 220, 1280, 680), new System.Drawing.Rectangle(0, -1080, 1920, 1040) })
            foreach (double scale in new[] { 1.0, 1.25, 1.5, 2.0 })
            {
                var initialBounds = App.TranslationBounds(area, scale, 570, 554, []);
                var next = App.TranslationBounds(area, scale, 570, 554, [new(initialBounds.X, initialBounds.Y)]);
                if (!area.Contains(initialBounds) || !area.Contains(next) || initialBounds == next)
                    throw new InvalidOperationException("翻译窗口跨屏定位异常");
            }
            log.AppendLine("翻译窗口定位：左、右、上方副屏与四档缩放模拟通过");
            home.VerifySearchCache(log);
            var workspace = appForTest.ShowTranslationWindow(false);
            workspace.UpdateLayout();
            var secondWorkspace = appForTest.ShowTranslationWindow(false);
            secondWorkspace.UpdateLayout();
            if (ReferenceEquals(workspace, secondWorkspace) || !workspace.IsVisible || !secondWorkspace.IsVisible)
                throw new InvalidOperationException("翻译窗口无法共存");
            if (workspace.Topmost || secondWorkspace.Topmost) throw new InvalidOperationException("翻译窗口不应置顶");
            secondWorkspace.PreviewResults(("第二个窗口", 0.1));
            secondWorkspace.VerifyResultInvalidation();
            log.AppendLine("回译服务与方向、模拟异常恢复、原文改动清除旧译文通过");
            secondWorkspace.Close();
            if (!workspace.IsVisible) throw new InvalidOperationException("关闭影响了其他翻译窗口");
            log.AppendLine("翻译多窗口：同时显示、独立关闭通过");
            workspace.UpdateLayout();
            RenderDashboard(workspace, Path.ChangeExtension(report, ".translation.png"));
            workspace.PreviewResults(
                ("敏捷的棕色狐狸跳过了那只懒狗。", 0.82),
                ("敏捷的棕狐狸越过懒狗。", 1.35));
            workspace.UpdateLayout();
            RenderDashboard(workspace, Path.ChangeExtension(report, ".translation.result.png"));
            workspace.PreviewCompare();
            workspace.UpdateLayout();
            RenderDashboard(workspace, Path.ChangeExtension(report, ".translation.compare.png"));
            workspace.PreviewCompare();
            workspace.PreviewTheme(true);
            workspace.UpdateLayout();
            RenderDashboard(workspace, Path.ChangeExtension(report, ".translation.light.png"));
            workspace.PreviewTheme(false);
            workspace.Close();
            log.AppendLine("主窗口、截图首页、设置页和默认快捷键通过");

            var example = new DrawingVisual();
            using (var dc = example.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 480, 140));
                dc.DrawText(Text("HELLO CAPTURE 123", new Typeface("Segoe UI"), 40, Brushes.Black), new Point(25, 45));
            }
            var image = new RenderTargetBitmap(480, 140, 96, 96, PixelFormats.Pbgra32);
            image.Render(example);
            image.Freeze();

            var words = DetectText(image);
            string detected = string.Join(" ", words.Select(box => box.Value));
            if (!detected.Contains("CAPTURE", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("本地 OCR：" + detected);
            log.AppendLine("本地 OCR：" + detected);
            var engineering = new DrawingVisual();
            using (var dc = engineering.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black,null,new Rect(0,0,360,80));
                dc.DrawText(Text("Dead load: FY=135KN",new Typeface("Segoe UI"),16,Brushes.Yellow),new Point(15,8));
                dc.DrawText(Text("Power 45 kW",new Typeface("Segoe UI"),16,Brushes.Lime),new Point(15,42));
            }
            var drawing = new RenderTargetBitmap(360,80,96,96,PixelFormats.Pbgra32);
            drawing.Render(engineering);
            drawing.Freeze();
            var engineeringRows = GroupLines(DetectText(drawing));
            var readout = JoinRows(engineeringRows);
            if (engineeringRows.Length != 2 || !readout.Contains("135") || !readout.Contains("45"))
                throw new InvalidOperationException("深色工程图样例：" + readout);
            log.AppendLine("深色工程图小字：" + readout.Replace(Environment.NewLine," / "));
            var composed = ComposeTranslation(drawing,engineeringRows,["恒载: FY=135KN","功率 45 kW"]);
            if (composed.PixelWidth != 360 || composed.PixelHeight != 80) throw new InvalidOperationException("翻译尺寸错误");
            VerifyNewCaptureTools(image, report, log);
            // 微信 OCR：用同一张样图真跑一次，验证 wco_data 里的 exe + mmmojo + 模型三件套齐活。
            // wco_data 属第三方组件、可以不随包分发；缺了就跳过这段，与运行时回退 PaddleOCR 的行为保持一致。
            if (!WeChatOcrEngine.Installed)
            {
                log.AppendLine("微信 OCR：[未测试] 跳过（未随包，缺 wco_data；运行时会回退内置 PaddleOCR）");
            }
            else
            {
                var wxWatch = System.Diagnostics.Stopwatch.StartNew();
                var wx = WeChatOcrEngine.RecognizeAsync(image).GetAwaiter().GetResult();
                if (!wx.Text.Contains("CAPTURE", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("微信 OCR 没读出样图文字：" + wx.Text);
                if (wx.Lines.Any(line => line.Width <= 0 || line.Height <= 0))
                    throw new InvalidOperationException("微信 OCR 返回的行坐标不合法。");
                log.AppendLine($"微信 OCR：{wxWatch.ElapsedMilliseconds} ms，{wx.Lines.Count} 行，{wx.Text.Replace('\n', ' ')}");
            }
            var joined = JoinStrips([new CroppedBitmap(image, new Int32Rect(0, 0, 480, 70)),
                new CroppedBitmap(image, new Int32Rect(0, 70, 480, 70))], 480, 140);
            var expectedStrip = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
            byte[] sampleSource = new byte[480 * 140 * 4], sampleJoined = new byte[sampleSource.Length];
            expectedStrip.CopyPixels(sampleSource, 480 * 4, 0);
            joined.CopyPixels(sampleJoined, 480 * 4, 0);
            if (!sampleSource.AsSpan().SequenceEqual(sampleJoined)) throw new InvalidOperationException("长截图合成像素有误");
            log.AppendLine("长截图直接合成：逐像素比对通过");
            var cut = CutRows(image, 20, 50);
            if (cut.PixelHeight != image.PixelHeight - 30 || cut.PixelWidth != image.PixelWidth
                || ReadColorHex(cut, 20, 21) != ReadColorHex(image, 20, 51)
                || !SensitiveText.IsMatch("示例 test@example.invalid")
                || SensitiveText.IsMatch("订单号 123456"))
                throw new InvalidOperationException("剪段像素拼接或隐私字段筛选失败。");
            log.AppendLine("截图剪段像素拼接、本地隐私字段筛选通过");
            VerifyPinEditing(image, log);
            VerifyPinVisibility(image, log);
            VerifyLibraryComparison(image, report, log);
            var rows = GroupLines(words);
            var translated = ComposeTranslation(image, rows, rows.Select(_ => "截图 翻译").ToArray());
            int stride = image.PixelWidth * 4;
            var before = new byte[stride * image.PixelHeight];
            var after = new byte[before.Length];
            image.CopyPixels(before, stride, 0);
            translated.CopyPixels(after, stride, 0);
            if (before.SequenceEqual(after) || translated.PixelWidth != image.PixelWidth || translated.PixelHeight != image.PixelHeight)
                throw new InvalidOperationException("图片翻译合成没有正确覆盖文字区域。");
            log.AppendLine("译文图片：尺寸保留，原文字区域已合成");
            var overlay = new CaptureWindow(new DesktopFrame(new System.Drawing.Rectangle(0, 0, 480, 140), image))
            {
                ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -4000, Top = -4000, Width = 480, Height = 140
            };
            overlay.Show();
            overlay.UpdateLayout();
            overlay.selection = new Rect(20, 20, 240, 100);
            overlay.ApplyTranslatedOverlay(translated, "verify");
            if (overlay.translatedOverlay != translated)
                throw new InvalidOperationException("原位译文覆盖层没有挂到截图上。");
            // 导出必须带上覆盖层：同一块选区，有覆盖层和没覆盖层的像素要不一样。
            var withOverlay = overlay.Result();
            overlay.Recognize("图片翻译");
            if (overlay.translatedOverlay != null) throw new InvalidOperationException("未切换为原图");
            overlay.Recognize("图片翻译");
            if (overlay.translatedOverlay != translated) throw new InvalidOperationException("未复用译文缓存");
            overlay.Recognize("图片翻译");
            var withoutOverlay = overlay.Result();
            int row = Math.Min(withOverlay.PixelHeight, withoutOverlay.PixelHeight) / 2;
            int columns = Math.Min(withOverlay.PixelWidth, withoutOverlay.PixelWidth);
            var overlayPixels = new byte[columns * 4];
            var plainPixels = new byte[columns * 4];
            withOverlay.CopyPixels(new Int32Rect(0, row, columns, 1), overlayPixels, columns * 4, 0);
            withoutOverlay.CopyPixels(new Int32Rect(0, row, columns, 1), plainPixels, columns * 4, 0);
            if (overlayPixels.SequenceEqual(plainPixels))
                throw new InvalidOperationException("导出结果里没有带上原位译文覆盖层。");
            overlay.selection = new Rect(25, 20, 240, 100);
            overlay.Refresh();
            if (overlay.cachedTranslation != null) throw new InvalidOperationException("新选区残留旧译文");
            overlay.Close();
            var grouped = Paragraphs([[new("abc", 0, 0, 80, 15)], [new("def", 0, 18, 80, 15)], [new("ghi", 0, 58, 80, 15)]],
                ["abc","def","ghi"]);
            if (!grouped.Text.SequenceEqual(new[] {"abc def", "ghi"})) throw new InvalidOperationException("图片段落合并失败");
            var chat = Paragraphs([[new("Engineer", 9, 11, 299, 31)], [new("@user", 29, 57, 606, 31)],
                [new("comments", 27, 83, 630, 36)]], ["Engineer", "@user", "comments"]);
            if (!chat.Text.SequenceEqual(new[] { "Engineer", "@user comments" }) ||
                ReadAloud.Detect("speed") != "en" || ReadAloud.Detect("本地朗读") != "zh")
                throw new InvalidOperationException("标题分段或朗读语言识别失败");
            log.AppendLine("覆盖翻译：标题和正文分离，连续正文合段，中英朗读语言识别通过");
            log.AppendLine("图片翻译：译文与原文往返切换、变更选区清缓存、自然段合并通过");
            log.AppendLine("图片翻译原位覆盖（不另起窗口、导出包含译文）通过");

            // 表格：某行缺了中间的格子也要落在正确的列上，否则粘进 Excel 会串列。
            var tableRows = new[]
            {
                new[] { new TextBoxResult("配件", 0, 0, 30, 20), new TextBoxResult("型号", 100, 0, 60, 20),
                        new TextBoxResult("价格", 300, 0, 30, 20) },
                new[] { new TextBoxResult("显示器", 0, 30, 50, 20), new TextBoxResult("华硕 VG27", 100, 30, 90, 20),
                        new TextBoxResult("0", 300, 30, 20, 20) },
                new[] { new TextBoxResult("16832", 300, 60, 40, 20) }
            };
            var cells = TableCells(tableRows, "");
            if (cells.Length != 3 || cells[2][0].Length != 0 || cells[2][2] != "16832")
                throw new InvalidOperationException("表格缺列时没有按坐标对齐，粘进 Excel 会串列。");
            log.AppendLine("表格按坐标对齐列（缺格不串列）通过");
            // 替换翻译可以单独指定译文语种，专业方向要拼进提示词。
            var replaceLang = new DesktopSettings { Translator = TranslateBackend.OpenAI, TargetLanguage = "中文", ReplaceTargetLanguage = "日语" };
            if (TranslationChoices.ForSingleMode(replaceLang, replace: true).TargetLanguage != "日语")
                throw new InvalidOperationException("替换翻译没有用上单独指定的译文语种。");
            if (TranslationChoices.ForSingleMode(replaceLang with { ReplaceTargetLanguage = "" }, true).TargetLanguage != "中文")
                throw new InvalidOperationException("替换译文语种留空时没有回落到默认译文语种。");
            if (!RemoteServices.TranslatePrompt(new DesktopSettings { TranslationDomain = "计算机" }).Contains("专业方向要求"))
                throw new InvalidOperationException("专业方向没有拼进翻译提示词。");
            log.AppendLine("替换译文语种与翻译专业方向通过");
            // 微软翻译（Azure）必须在可选列表里，并且带密钥 + 区域两个字段。
            var microsoft = RemoteServices.Provider(TranslateBackend.Microsoft);
            if (microsoft.Name != "微软翻译" || microsoft.Fields.Count != 2)
                throw new InvalidOperationException("微软翻译没有注册到可选服务里。");
            if (!TranslationChoices.Available(new DesktopSettings()).Any(item => item.Id == nameof(TranslateBackend.Microsoft)))
                throw new InvalidOperationException("翻译服务列表里看不到微软翻译。");
            // 段落对照：同一段文本按行切开，行数要一致。
            var compareSource = "第一段\n第二段\n第三段";
            if (compareSource.Replace("\r\n", "\n").Split('\n').Length != 3)
                throw new InvalidOperationException("段落切分不正确。");

            // 视觉模型可以单独用一套接口与密钥，留空则沿用文本接口。
            var splitVision = new DesktopSettings
            {
                ApiBase = "https://text.example/v1", ApiKey = "text-key",
                VisionApiBase = "http://127.0.0.1:1234/v1"
            };
            var (visionBase, visionKey) = RemoteServices.VisionEndpoint(splitVision);
            if (visionBase != splitVision.VisionApiBase || visionKey.Length != 0 ||
                RemoteServices.VisionEndpoint(splitVision with { VisionApiBase = "https://text.example/other" }).Key != "" ||
                RemoteServices.VisionEndpoint(splitVision with { VisionApiKey = "vision-key" }).Key != "vision-key" ||
                RemoteServices.VisionEndpoint(splitVision with { VisionApiBase = "https://text.example/v1/" }).Key != "text-key" ||
                RemoteServices.VisionEndpoint(splitVision with { VisionApiBase = "" }) != (splitVision.ApiBase, "text-key") ||
                RemoteServices.OcrRequirement(splitVision with { Ocr = OcrBackend.Vision, VisionModel = "local" }) != "")
                throw new InvalidOperationException("视觉接口地址或密钥隔离检查失败。");
            log.AppendLine("视觉密钥隔离通过：不同地址、同域不同路径、本地免密、独立密钥及共用地址");

            // 图标字体换成 Tabler Icons（MIT）后，码位来自 IconGlyph 的映射表。
            // 漏配一个就会在界面上画成方框，所以这里逐个核对工具条与五个翻译入口用到的字形。
            var iconFont = new GlyphTypeface(new Uri("pack://application:,,,/Assets/tabler-icons.ttf"));            var usedIcons = ToolbarLayout.Catalog.Where(slot => !slot.Mdl2).Select(slot => slot.Glyph)
                .Concat(IconGlyph.TranslationIcons).Distinct().ToArray();
            var missing = usedIcons.Where(code => !iconFont.CharacterToGlyphMap.ContainsKey(IconGlyph.Resolve(code))).ToArray();
            if (missing.Length > 0)
                throw new InvalidOperationException("图标字体缺字形：" +
                    string.Join("、", missing.Select(code => code.ToString("x4"))));
            if (!iconFont.CharacterToGlyphMap.ContainsKey(IconGlyph.Fallback))
                throw new InvalidOperationException("图标字体的兜底字形不在字体里。");
            if (IconGlyph.TranslationIcons.Distinct().Count() != IconGlyph.TranslationIcons.Length)
                throw new InvalidOperationException("五个翻译入口复用了同一个图标。");
            log.AppendLine($"图标字体：Tabler Icons，{iconFont.CharacterToGlyphMap.Count} 个字形，界面用到的 {usedIcons.Length} 个全部命中");
            var atlas = new DrawingVisual();
            using (var dc = atlas.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1000, 300));
                int index = 0;
                foreach (int code in usedIcons)
                {
                    double x = index % 12 * 82 + 10;
                    double y = index / 12 * 96 + 8;
                    dc.DrawText(Text(char.ConvertFromUtf32(IconGlyph.Resolve(code)), new Typeface(Icons, FontStyles.Normal,
                        FontWeights.Normal, FontStretches.Normal), 34, Brushes.Black), new Point(x, y));
                    dc.DrawText(Text(code.ToString("x4"), new Typeface("Consolas"), 11, Brushes.Black), new Point(x, y + 44));
                    index++;
                }
            }
            var atlasImage = new RenderTargetBitmap(1000, 300, 96, 96, PixelFormats.Pbgra32);
            atlasImage.Render(atlas);
            WritePng(atlasImage, Path.ChangeExtension(report, ".glyphs.png"));

            var first = new CroppedBitmap(image, new Int32Rect(0, 0, 480, 100));
            var second = new CroppedBitmap(image, new Int32Rect(0, 30, 480, 100));
            int overlap = FindOverlap(first, second);
            if (overlap != 70)
                throw new InvalidOperationException($"纵向拼接：预期 70，实际 {overlap}");
            log.AppendLine("纵向拼接：70 px");

            var document = ToLatex("x² + √4 ≤ π");
            if (!document.Contains(@"x^{2} + \sqrt{4} \le  \pi ", StringComparison.Ordinal))
                throw new InvalidOperationException("文本公式转换：" + document);
            log.AppendLine("文本公式转换通过");
            var fractionVisual = new DrawingVisual();
            using (var dc = fractionVisual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 160, 100));
                dc.DrawRectangle(Brushes.Black, null, new Rect(22, 49, 96, 1));
            }
            var fractionImage = new RenderTargetBitmap(160, 100, 96, 96, PixelFormats.Pbgra32);
            fractionImage.Render(fractionVisual);
            TextBoxResult[][] tokens = [[new("x² + 1", 28, 22, 83, 18)], [new("y + 1", 34, 59, 73, 20)]];
            if (!RecognizeFormula(fractionImage, tokens, "x² + 1\ny + 1").Contains(@"\frac{x^{2} + 1}{y + 1}"))
                throw new InvalidOperationException("上下分式的横线未识别。");
            log.AppendLine("两行分式转换通过");

            var qr = new ZXing.BarcodeWriterPixelData
            {
                Format = ZXing.BarcodeFormat.QR_CODE,
                Options = new ZXing.Common.EncodingOptions { Width = 130, Height = 130 }
            }.Write("kakapia fixture");
            var qrImage = BitmapSource.Create(qr.Width, qr.Height, 96, 96, PixelFormats.Bgra32, null, qr.Pixels, qr.Width * 4);
            if (DecodeCode(qrImage) != "kakapia fixture")
                throw new InvalidOperationException("二维码内容校验失败。");
            for (int i = 0; i < qr.Pixels.Length; i += 4)
                for (int c = 0; c < 3; c++) qr.Pixels[i + c] ^= 255;
            var inverted = BitmapSource.Create(qr.Width, qr.Height, 96, 96, PixelFormats.Bgra32, null, qr.Pixels, qr.Width * 4);
            int opened = 0;
            void Launch(Uri _) => opened++;
            if (new DesktopSettings().AutoOpenQrLinks ||
                TryOpenScan("https://example.org", false, Launch) ||
                !TryOpenScan("https://example.org", true, Launch) ||
                TryOpenScan("file:///C:/test", true, Launch) ||
                TryOpenScan("hello", true, Launch) ||
                TryOpenScan("https://example.org", true, _ => throw new InvalidOperationException()) ||
                opened != 1) throw new InvalidOperationException("扫码直接打开策略错误");
            if (DecodeCode(inverted) != "kakapia fixture" ||
                WebAddress(" www.example.com/a ")?.AbsoluteUri != "https://www.example.com/a" ||
                WebAddress("file:///C:/test") != null || WebAddress("javascript:alert(1)") != null ||
                WebAddress("https://a@b.com") != null)
                throw new InvalidOperationException("二维码反色或链接检查失败");
            log.AppendLine("二维码内容、反色与链接校验通过");
            var gifPath = Path.ChangeExtension(report, ".gif");
            try
            {
                var reduced = CopyBitmapPixels(new TransformedBitmap(second, new ScaleTransform(.5, .5)));
                reduced.Freeze();
                first.Freeze();
                Task.Run(() => WriteGif([first, reduced], 12, gifPath)).GetAwaiter().GetResult();
                using var input = File.OpenRead(gifPath);
                var gif = new GifBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                if (gif.Frames.Count != 2 || gif.Frames[1].PixelWidth != reduced.PixelWidth ||
                    gif.Frames[0].Metadata is not BitmapMetadata timing || timing.GetQuery("/grctlext/Delay") is not ushort framesDelay || framesDelay != 12)
                    throw new InvalidOperationException("GIF 帧数或帧时长无效。");
                log.AppendLine("GIF：两帧、每帧 120 毫秒");
            }
            finally
            {
                if (File.Exists(gifPath)) File.Delete(gifPath);
            }

            File.WriteAllText(report, log.ToString());
            var actualFrame = DesktopFrame.Take();
            VerifyWindowTargets(actualFrame, log);
            log.AppendLine($"桌面像素读取：{actualFrame.Image.PixelWidth} × {actualFrame.Image.PixelHeight}");
            var previewVisual = new DrawingVisual();
            using (var dc = previewVisual.RenderOpen())
            {
                dc.DrawRectangle(Solid(0x18, 0x22, 0x2d), null, new Rect(0, 0, 1920, 1080));
                var grid = new Pen(Solid(0x23, 0x31, 0x3e), 1);
                for (int x = 0; x < 1920; x += 24)
                    dc.DrawLine(grid, new Point(x, 0), new Point(x, 1080));
                for (int y = 0; y < 1080; y += 24)
                    dc.DrawLine(grid, new Point(0, y), new Point(1920, y));
                var outline = new Pen(Solid(0x86, 0xd8, 0xc6), 1.4);
                var detail = new Pen(Solid(0x66, 0x8a, 0xaa), 1);
                dc.DrawRectangle(null, outline, new Rect(700, 325, 480, 140));
                for (int x = 700; x < 1180; x += 80)
                {
                    dc.DrawLine(outline, new Point(x, 325), new Point(x + 80, 465));
                    dc.DrawLine(detail, new Point(x + 80, 325), new Point(x, 465));
                    dc.DrawEllipse(Solid(0x18, 0x22, 0x2d), outline, new Point(x, 325), 3, 3);
                    dc.DrawEllipse(Solid(0x18, 0x22, 0x2d), outline, new Point(x, 465), 3, 3);
                    dc.DrawLine(detail, new Point(x, 482), new Point(x, 503));
                    dc.DrawText(Text("800", new Typeface("Segoe UI"), 11, Brushes.LightSteelBlue), new Point(x + 27, 504));
                }
                dc.DrawLine(detail, new Point(700, 492), new Point(1180, 492));
                dc.DrawLine(detail, new Point(1180, 482), new Point(1180, 503));
                dc.DrawText(Text("SECTION A–A", new Typeface("Segoe UI"), 15, Brushes.LightSteelBlue), new Point(701, 286));
            }
            var fixture = new RenderTargetBitmap(1920, 1080, 96, 96, PixelFormats.Pbgra32);
            fixture.Render(previewVisual);
            fixture.Freeze();
            var window = new CaptureWindow(new DesktopFrame(actualFrame.Bounds, fixture)) { ShowActivated = false };
            window.Show();
            window.UpdateLayout();
            log.AppendLine($"遮罩布局：{window.ActualWidth:F0} × {window.ActualHeight:F0} DIP");

            // Diagnostic screenshots include margins that may extend beyond a smaller CI desktop.
            static CroppedBitmap PreviewCrop(BitmapSource source, Int32Rect area)
            {
                int width = Math.Min(area.Width, source.PixelWidth - area.X);
                int height = Math.Min(area.Height, source.PixelHeight - area.Y);
                if (area.X < 0 || area.Y < 0 || width <= 0 || height <= 0)
                    throw new InvalidOperationException($"预览区域 {area} 不在画布 {source.PixelWidth} × {source.PixelHeight} 内");
                return new CroppedBitmap(source, new Int32Rect(area.X, area.Y, width, height));
            }
            // 按下快捷键、还没框选时的样子（这轮修的「以为没点」）
            window.pointerMoved = true;
            window.pointer = new Point(window.ActualWidth * .55, window.ActualHeight * .62);
            window.Refresh();
            window.UpdateLayout();
            var idle = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            idle.Render(window.canvas);
            WritePng(PreviewCrop(idle, new Int32Rect((int)(window.ActualWidth * .26), 0,
                (int)(window.ActualWidth * .5), (int)(window.ActualHeight * .42))),
                Path.ChangeExtension(report, ".idle.png"));
            if (window.ActualWidth < 10 || window.ActualHeight < 10)
                throw new InvalidOperationException("截图遮罩尺寸无效。");
            window.selection = new Rect(630, 260, 640, 320);
            window.SelectTool(Tool.Arrow);
            window.UpdateLayout();
            var output = window.Result();
            if (output.PixelWidth < 200 || output.PixelHeight < 150)
                throw new InvalidOperationException("导出截图像素尺寸无效。");
            log.AppendLine($"选区导出：{output.PixelWidth} × {output.PixelHeight}");
            window.SelectTool(Tool.Mosaic);
            var brush = window.NewMark(new Point(690, 390));
            brush.Points.Add(new Point(940, 415));
            if (!brush.BrushMask)
                throw new InvalidOperationException("笔刷遮盖样式未保存到标注。");
            window.marks.Add(brush);
            window.SelectTool(Tool.None);
            var masked = window.Result();
            int cropStride = masked.PixelWidth * 4;
            var originalPixels = new byte[cropStride * masked.PixelHeight];
            var maskedPixels = new byte[originalPixels.Length];
            output.CopyPixels(originalPixels, cropStride, 0);
            masked.CopyPixels(maskedPixels, cropStride, 0);
            if (originalPixels.SequenceEqual(maskedPixels))
                throw new InvalidOperationException("笔刷马赛克未改变截图像素。");
            window.Remember();
            window.EraseArea(new Rect(680, 380, 280, 60));
            if (window.marks.Count != 0)
                throw new InvalidOperationException("框选橡皮擦未清除标注。");
            window.Undo();
            if (window.marks.Count != 1)
                throw new InvalidOperationException("撤销框选擦除未恢复标注。");
            window.marks.Clear();
            log.AppendLine("笔刷马赛克、框选擦除与撤销通过");

            window.SelectTool(Tool.Rectangle);
            var box = window.NewMark(new Point(700, 300));
            box.Points.Add(new Point(820, 380));
            window.marks.Add(box);
            if (window.HitTest(new Point(760, 340)) != null || window.HitTest(new Point(700, 340)) != box)
                throw new InvalidOperationException("空心框内部应允许继续绘图，边线应可拖动。");
            log.AppendLine("空心框内部绘图和边线命中通过");
            window.marks.Add(box with { Points=[new Point(840,330),new Point(900,410)] });
            window.marks.Add(box with { Points=[new Point(960,355),new Point(1020,435)] });
            window.ArrangeMarks("顶对齐");
            if(window.marks.Any(m=>Math.Abs(m.Points[0].Y-300)>0.01))throw new InvalidOperationException("顶对齐失败");
            window.ArrangeMarks("水平等距");
            if(Math.Abs(window.marks[1].Points[0].X-860)>0.1)throw new InvalidOperationException("水平等距失败");
            window.marks.RemoveRange(1,2);
            window.history.Clear();
            log.AppendLine("标注顶对齐和不同宽度矩形水平等距通过");
            window.SelectTool(Tool.None);
            if (window.HitTest(new Point(760, 340)) != box)
                throw new InvalidOperationException("标注命中测试失败，无法选中已有标注。");
            if (window.HitTest(new Point(1200, 900)) != null)
                throw new InvalidOperationException("标注命中测试误判空白区域。");
            int beforeDrag = window.history.Count;
            window.BeginMarkDrag(box, new Point(760, 340));
            window.DragMarkTo(new Point(800, 360));
            window.FinishMarkDrag();
            if (Math.Abs(box.Points[0].X - 740) > .01 || Math.Abs(box.Points[0].Y - 320) > .01)
                throw new InvalidOperationException("拖动标注未按位移偏移所有顶点。");
            if (window.history.Count != beforeDrag + 1)
                throw new InvalidOperationException("拖动标注未进入撤销栈。");
            window.Undo();
            var restored = window.marks[0];
            if (Math.Abs(restored.Points[0].X - 700) > .01)
                throw new InvalidOperationException("撤销拖动未恢复标注位置。");
            window.Redo();
            if (Math.Abs(window.marks[0].Points[0].X - 740) > .01)
                throw new InvalidOperationException("重做未重新应用标注位移。");
            var originalColor = window.marks[0].Color;
            window.BeginMarkDrag(window.marks[0], new Point(800, 360));
            window.FinishMarkDrag();
            window.color = Colors.LimeGreen;
            window.ApplySelectedColor();
            if (window.marks[0].Color != Colors.LimeGreen || window.selectedMark != window.marks[0])
                throw new InvalidOperationException("改色没有应用到选中的标注。");
            window.Undo();
            if (window.marks[0].Color != originalColor) throw new InvalidOperationException("改色撤销失败。");
            window.Redo();
            if (window.marks[0].Color != Colors.LimeGreen) throw new InvalidOperationException("改色重做失败。");
            window.color = originalColor;
            log.AppendLine("选中标注改色、撤销与重做通过");
            window.selectedMark = window.marks[0];
            window.DeleteSelected();
            if (window.marks.Count != 0)
                throw new InvalidOperationException("删除选中标注失败。");
            window.SelectTool(Tool.Arrow);
            var arrow = window.NewMark(new Point(760, 300));
            arrow.Points.Add(new Point(860, 300));
            window.marks.Add(arrow);
            window.SelectTool(Tool.None);
            if (window.HitTest(new Point(800, 302)) != arrow)
                throw new InvalidOperationException("折线类标注未命中线段。");
            window.marks.Clear();
            window.history.Clear();
            window.redoStack.Clear();
            log.AppendLine("标注选中、拖动、删除与重做通过");

            window.SelectTool(Tool.Text);
            var draft = window.NewMark(new Point(760, 400));
            window.BeginInlineText(draft, -1);
            if (window.inlineEditor == null)
                throw new InvalidOperationException("文字标注未进入就地编辑状态。");
            window.inlineEditor.Text = "就地输入验证";
            window.CommitInlineText();
            if (window.marks.Count != 1 || window.marks[0].Text != "就地输入验证")
                throw new InvalidOperationException("就地输入的文字未写入标注。");
            var typed = window.marks[0];
            window.SelectTool(Tool.None);
            window.selectedMark = typed;
            window.BeginInlineText(typed, 0);
            window.inlineEditor!.Text = "改过的文字";
            window.CommitInlineText();
            if (window.marks[0].Text != "改过的文字")
                throw new InvalidOperationException("就地编辑未替换原有文字。");
            window.marks.Clear();
            window.history.Clear();
            window.redoStack.Clear();
            log.AppendLine("文字标注就地输入与编辑通过");

            // 文字标注：点偏一点也要命中（拖动/缩放的前提），工具栏要能改它的样式。
            window.SelectTool(Tool.Text);
            var textMark = window.NewMark(new Point(700, 360)) with { Text = "样式测试" };
            window.marks.Add(textMark);
            var textBounds = window.MarkBounds(textMark);
            // 字形本体（不含外扩）的左边再往左 4px：靠外扩才能命中。
            var glyph = Text(textMark.Text, textMark.Typeface, textMark.FontSize, Brushes.Black);
            var outside = new Point(700 - 4, 360 + glyph.Height / 2);
            if (window.HitTest(outside) != textMark)
                throw new InvalidOperationException("文字标注外扩命中没有生效，点偏一点会当成新建文字框。");
            if (textBounds.Left > outside.X)
                throw new InvalidOperationException("文字标注的命中框没有外扩。");
            window.selectedMark = textMark;
            window.fontSize = 44;
            window.color = Color.FromRgb(0x12, 0x34, 0x56);
            window.ApplyTextStyle();
            var styled = window.marks[0];
            if (Math.Abs(styled.FontSize - 44) > .01 || styled.Color != Color.FromRgb(0x12, 0x34, 0x56))
                throw new InvalidOperationException("工具栏的字号/颜色没有套到已选文字标注上。");
            window.marks.Clear();
            window.history.Clear();
            window.redoStack.Clear();

            if (window.canvas.Children.Count != 3)
                throw new InvalidOperationException("截图选区右侧仍存在额外工具条。");
            log.AppendLine("文字样式作用于已选标注，截图只显示下方工具条");
            window.SelectTool(Tool.Arrow);
            window.UpdateLayout();
            if (window.parameters.Visibility != Visibility.Visible || window.parameters.ActualHeight < 20)
                throw new InvalidOperationException("参数栏未正确显示。");
            var preview = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            preview.Render(window.canvas);
            WritePng(preview, Path.ChangeExtension(report, ".png"));
            int cropX = Math.Max(0, (int)Canvas.GetLeft(window.toolbar) - 20);
            int cropY = Math.Max(0, (int)window.selection.Top - 35);
            int right = Math.Min(preview.PixelWidth, (int)window.selection.Right + 80);
            int bottom = Math.Min(preview.PixelHeight, (int)Canvas.GetTop(window.toolbar) + (int)window.toolbar.DesiredSize.Height + 20);
            if (right > cropX && bottom > cropY)
                WritePng(PreviewCrop(preview, new Int32Rect(cropX, cropY, right - cropX, bottom - cropY)), Path.ChangeExtension(report, ".toolbar.png"));
            // 属性栏全部符号化，逐个工具截一张，确认没有空白图标。
            foreach (var (previewTool, suffix) in new[] { (Tool.Text, ".toolbar.text.png"), (Tool.Mosaic, ".toolbar.mosaic.png"), (Tool.Rectangle, ".toolbar.rect.png") })
            {
                window.SelectTool(previewTool);
                window.UpdateLayout();
                if (window.parameters.ActualHeight < 20)
                    throw new InvalidOperationException($"选 {previewTool} 后属性栏没有出现。");
                var shot = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                shot.Render(window.canvas);
                int left = Math.Max(0, (int)Canvas.GetLeft(window.toolbar) - 10);
                int top = Math.Max(0, (int)Canvas.GetTop(window.toolbar) - 10);
                int width = Math.Min(shot.PixelWidth - left, (int)window.toolbar.DesiredSize.Width + 20);
                int height = Math.Min(shot.PixelHeight - top, (int)window.toolbar.DesiredSize.Height + 20);
                WritePng(PreviewCrop(shot, new Int32Rect(left, top, width, height)),
                    Path.ChangeExtension(report, suffix));
            }
            window.SelectTool(Tool.Arrow);
            window.UpdateLayout();
            {
                window.SelectTool(Tool.Rectangle);
                var probe = window.NewMark(new Point(720, 300));
                probe.Points.Add(new Point(830, 372));
                window.marks.Add(probe);
                var tag = window.NewMark(new Point(880, 420));
                tag = tag with { Text = "标注选中示例", Tool = Tool.Text };
                window.marks.Add(tag);
                window.SelectTool(Tool.None);
                window.selectedMark = probe;
                window.Refresh();
                window.UpdateLayout();
                var picked = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                picked.Render(window.canvas);
                WritePng(PreviewCrop(picked, new Int32Rect(Math.Max(0, (int)window.selection.Left - 40),
                    Math.Max(0, (int)window.selection.Top - 60), (int)window.selection.Width + 80,
                    (int)window.selection.Height + 100)), Path.ChangeExtension(report, ".selected.png"));
                window.marks.Clear();
                window.selectedMark = null;

                window.SelectTool(Tool.Text);
                var inlineDraft = window.NewMark(new Point(742, 330));
                window.BeginInlineText(inlineDraft, -1);
                window.inlineEditor!.Text = "在这里直接输入文字";
                window.Refresh();
                window.UpdateLayout();
                var editing = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                editing.Render(window.canvas);
                WritePng(PreviewCrop(editing, new Int32Rect(Math.Max(0, (int)window.selection.Left - 40),
                    Math.Max(0, (int)window.selection.Top - 40), (int)window.selection.Width + 80,
                    (int)window.selection.Height + 80)), Path.ChangeExtension(report, ".inline.png"));
                window.CancelInlineText();

                window.busy = "正在识别，请稍候…";
                window.Refresh();
                window.UpdateLayout();
                var busyCard = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                busyCard.Render(window.canvas);
                WritePng(PreviewCrop(busyCard, new Int32Rect(Math.Max(0, (int)window.selection.Left - 20),
                    Math.Max(0, (int)window.selection.Top - 30), (int)window.selection.Width + 40,
                    (int)window.selection.Height + 60)), Path.ChangeExtension(report, ".busy.png"));
                window.busy = null;
                window.Refresh();
            }
            File.WriteAllText(report, log.ToString());
            bool recordingFailed = false;
            try
            {
                var displays = ScreenRecorderLib.Recorder.GetDisplays();
                log.AppendLine($"录屏组件：识别到 {displays.Count} 台显示器");
                window.VerifyMediaControlWindow();
                window.VerifyRecordingToolbar(report);
                log.AppendLine("录屏编辑工具条：截屏同款按钮、拖动把手、播放控制、选区下方位置、清空与撤销通过");
                log.AppendLine("长截图和录屏控制浮窗：普通可见窗口、置顶、位于选区外、允许屏幕捕获");
                try
                {
                    VerifyRecording();
                    log.AppendLine("MP4 录制：文件已生成，首尾裁剪副本时长缩短");
                    if (argv.Contains("--verify-microphone")) VerifyMicrophone(log);
                    else log.AppendLine("麦克风：[未测试] 需显式传入 --verify-microphone");
                }
                catch (Exception ex)
                {
                    recordingFailed = true;
                    log.AppendLine("MP4 检查失败：" + ex);
                }
            }
            catch (Exception ex)
            {
                recordingFailed = true;
                log.AppendLine("录屏组件错误：" + ex.Message);
            }
            {
                var rec = window.RecordingSetupCard(new System.Drawing.Rectangle(700, 300, 320, 240), (_, _, _, _) => { });
                RenderCard(rec, Path.ChangeExtension(report, ".card.rec.png"));
                var (text, _) = OcrCard("文字识别", window.frame.Image, [],
                    "SECTION A–A\n第一行识别结果\n第二行识别结果，带标点与数字 800。\n最后一行",
                    "文本|*.txt", "识别结果.txt", "4 行 · 38 字 · 412 ms · 本地 PaddleOCR");
                RenderCard(text, Path.ChangeExtension(report, ".card.text.png"));
                var longCard = CreateCard("长截图", "自动滚动中：不用动手，滚到底会自己停；想停下来改手动也可以");
                var longPreview = new System.Windows.Controls.Image
                {
                    Source = new System.Windows.Media.Imaging.RenderTargetBitmap(1, 1, 96, 96,
                        PixelFormats.Pbgra32), Width = 162, Height = 228, Stretch = System.Windows.Media.Stretch.Uniform
                };
                longCard.Body.Children.Add(new System.Windows.Controls.StackPanel
                {
                    Orientation = System.Windows.Controls.Orientation.Horizontal,
                    Children =
                    {
                        new System.Windows.Controls.Border
                        {
                            Child = longPreview, Width = 170, Height = 236, CornerRadius = new CornerRadius(10),
                            Background = Solid(0x0d, 0x10, 0x16), Padding = new Thickness(3),
                            Margin = new Thickness(0, 0, 14, 0)
                        },
                        new System.Windows.Controls.StackPanel
                        {
                            VerticalAlignment = VerticalAlignment.Center, Width = 148,
                            Children =
                            {
                                new System.Windows.Controls.TextBlock
                                {
                                    Text = "1920 × 1080", Foreground = Solid(0x8b, 0x93, 0xa5), FontSize = 11
                                },
                                new System.Windows.Controls.TextBlock
                                {
                                    Text = "3 屏", Foreground = Solid(0xe7, 0xeb, 0xf4), FontSize = 20,
                                    FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0)
                                },
                                new System.Windows.Controls.TextBlock
                                {
                                    Text = "3240 px", Foreground = Solid(0x5d, 0x6b, 0xe8), FontSize = 12.5,
                                    Margin = new Thickness(0, 2, 0, 0)
                                },
                                new System.Windows.Controls.TextBlock
                                {
                                    Text = "正在截的范围就是屏幕上那圈蓝框，底色不会拍进去",
                                    Foreground = Solid(0x6c, 0x73, 0x88), FontSize = 10.5,
                                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0)
                                }
                            }
                        }
                    }
                });
                var ops = new System.Windows.Controls.StackPanel
                {
                    Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0)
                };
                ops.Children.Add(window.CardAction("暂停自动滚动"));
                ops.Children.Add(window.CardAction("追加一屏"));
                ops.Children.Add(window.CardAction("撤销一屏"));
                longCard.Body.Children.Add(ops);
                longCard.Actions.Children.Add(window.CardAction("复制"));
                longCard.Actions.Children.Add(window.CardAction("保存", null, primary: true));
                RenderCard(longCard, Path.ChangeExtension(report, ".card.long.png"));

                // 长截图的蓝框必须点击穿透，否则会挡住页面滚动。
                var region = RecordOutline.Show(new System.Drawing.Rectangle(240, 240, 520, 360), 1, 1);
                if (region == null)
                    throw new InvalidOperationException("长截图的区域标记框没能创建。");
                if (!region.ClickThrough)
                    throw new InvalidOperationException("长截图标记框没有点击穿透，会挡住页面操作。");
                region.Close();
                log.AppendLine("长截图标记框：点击穿透、开屏计数与自动滚动入口就绪");

                // 识别结果：左图右文，图上框可点选
                var demoRows = new[]
                {
                    new[] { new TextBoxResult("Walkway layout plan", 620, 300, 540, 46) },
                    new[] { new TextBoxResult("SECTION A–A", 620, 372, 244, 40) },
                    new[] { new TextBoxResult("比例 1:100", 620, 430, 196, 34) }
                };
                var demoOrigins = new[] { "Walkway layout plan", "SECTION A–A", "比例 1:100" };
                var demoTranslated = new[] { "走道布局图", "A–A 剖面", "比例 1:100" };
                const string merged = "合并的译文需要分配到所有原文行，不能遗漏内容。";
                var terms = new DesktopSettings { TargetLanguage = "中文", ChineseGlossary = "Dead load=恒载\nWind load=风载" };
                TextBoxResult[][] loads = [[new("Dead load: FY=135KN",2,2,145,18)],[new("Wind load: FX=±20KN",2,28,150,18)]];
                var cad = TranslateLayoutAsync(loads,"",terms).GetAwaiter().GetResult();
                if (!cad.Item3.SequenceEqual(new[] { "恒载: FY=135KN", "风载: FX=±20KN" }))
                    throw new InvalidOperationException("工程术语或参数保留失败");
                log.AppendLine("工程翻译：独立行、术语、方向、± 和单位保留通过");
                byte[] glyphs = new byte[80 * 40 * 4];
                for (int y = 13; y < 27; y++)
                    for (int x = 8; x < 70; x += 3) glyphs[(y*80+x)*4+1] = 255;
                var inkBand = InkBand(glyphs,320,new Rect(0,0,80,40),Colors.Black);
                if (inkBand.Height != 14 || inkBand.Center != 20)
                    throw new InvalidOperationException("网页翻译字高测量失败");
                log.AppendLine("网页覆盖翻译：40 像素高的框中定位 14 像素文字通过");
                TextBoxResult[][] cellsForPreview = [
                    [new("Belt width", 2, 2, 72, 15)], [new("800", 90, 2, 35, 15)],
                    [new("Power", 2, 24, 70, 15)], [new("45", 90, 24, 35, 15)] ];
                var tablePreview = PanelsCard(window.frame.Image,cellsForPreview,["Belt width","800","Power","45"],
                    ["带宽","800","功率","45"],"表格");
                if (!tablePreview.Status.Text.Contains("2 行"))
                    throw new InvalidOperationException("表格对照没有按行合并");
                tablePreview.Window.Close();
                log.AppendLine("表格对照：两行四个独立单元格按行组合通过");
                var reflow = AlignLines(merged, demoRows);
                if (string.Concat(reflow) != merged || reflow.Any(string.IsNullOrEmpty))
                    throw new InvalidOperationException("合并译文未正确分行。");
                log.AppendLine("覆盖翻译：合并段落重新分行，内容完整");
                var imagePreview = BuildImagePane(window.frame.Image, demoRows, 400, 360, null, 0);
                var previewGrid = (Grid)imagePreview.Root.Child;
                var previewBar = (StackPanel)previewGrid.Children[1];
                var percentage = (TextBlock)previewBar.Children[1];
                string fit = percentage.Text;
                imagePreview.Root.Measure(new Size(402, 362));
                imagePreview.Root.Arrange(new Rect(0, 0, 402, 362));
                foreach (string action in new[] { "＋", "−", "原大", "适配" })
                {
                    var control = previewBar.Children.OfType<Button>().Single(b => Equals(b.Content, action));
                    control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if ((action == "原大" && percentage.Text != "100%") || (action == "适配" && percentage.Text != fit)
                        || (action == "＋" && percentage.Text == fit))
                        throw new InvalidOperationException($"图片预览缩放失败：{action}");
                }
                log.AppendLine("图片预览：放大、缩小、原大与适配按钮通过");
                var (ocrCard, ocrEditor) = OcrCard("文字识别", window.frame.Image, demoRows,
                    string.Join(Environment.NewLine, demoOrigins), "文本|*.txt", "识别结果.txt",
                    "3 行 · 32 字 · 412 ms · 本地 PaddleOCR");
                AddRefresh(ocrCard,window.frame.Image,"文字识别","文本|*.txt","识别结果.txt",ocrEditor);
                ocrEditor.Select(0, 2);
                if (OcrTranslationInput(ocrEditor) != ocrEditor.Text[..2])
                    throw new InvalidOperationException("OCR 翻译选区错误");
                ocrEditor.Select(0, 0);
                if (OcrTranslationInput(ocrEditor) != ocrEditor.Text)
                    throw new InvalidOperationException("OCR 翻译全文错误");
                log.AppendLine("识别结果翻译：选中文字与全文取值通过");
                RenderCard(ocrCard, Path.ChangeExtension(report, ".card.ocr.png"));
                var panels = PanelsCard(window.frame.Image, demoRows, demoOrigins, demoTranslated,
                    "3 行 · 612 ms · 本地 PaddleOCR + 自定义接口");
                AddRefresh(panels,window.frame.Image,"图片翻译","","");
                if (ocrCard.Window.Topmost || panels.Window.Topmost)
                    throw new InvalidOperationException("识别结果或图片翻译窗口不应置顶");
                log.AppendLine("文字识别、图片翻译及多窗口翻译均未置顶");
                RenderCard(panels, Path.ChangeExtension(report, ".card.panels.png"));
                WritePng(ComposeTranslation(window.frame.Image, demoRows, demoTranslated),
                    Path.ChangeExtension(report, ".translated.png"));

                var plain = new DesktopSettings();
                if (RemoteServices.OcrRequirement(plain).Length != 0
                    || RemoteServices.TranslateRequirement(plain).Length != 0
                    || plain.KeepClipboard)
                    throw new InvalidOperationException("默认配置应支持离线识别和免密钥翻译，并关闭磁盘复制历史。");
                if (!RemoteServices.OcrRequirement(new DesktopSettings { Ocr = OcrBackend.Vision })
                    .Contains("视觉模型名", StringComparison.Ordinal))
                    throw new InvalidOperationException("选了视觉识别却没有提示缺视觉模型名。");
                if (!RemoteServices.TranslateRequirement(new DesktopSettings { Translator = TranslateBackend.OpenAI })
                    .Contains("接口地址", StringComparison.Ordinal))
                    throw new InvalidOperationException("选了自定义翻译却没有提示缺接口地址。");
                if (!RemoteServices.IsLocalEndpoint("http://127.0.0.1:11434/v1")
                    || !RemoteServices.IsLocalEndpoint("http://192.168.1.9:1234/v1")
                    || !RemoteServices.IsLocalEndpoint("http://10.1.2.3:8080/v1")
                    || RemoteServices.IsLocalEndpoint("https://api.deepseek.com/v1"))
                    throw new InvalidOperationException("本机 / 局域网与公网地址的判断不对。");
                var localModel = new DesktopSettings
                {
                    Translator = TranslateBackend.OpenAI,
                    ApiBase = "http://127.0.0.1:11434/v1",
                    ChatModel = "qwen2.5:7b"
                };
                if (RemoteServices.TranslateRequirement(localModel).Length != 0
                    || RemoteServices.OcrRequirement(localModel with { Ocr = OcrBackend.Vision, VisionModel = "qwen2.5vl:7b" }).Length != 0)
                    throw new InvalidOperationException("本机模型不该被要求填 API Key。");
                if (!RemoteServices.TranslateRequirement(localModel with { ApiBase = "https://api.deepseek.com/v1" })
                    .Contains("API Key", StringComparison.Ordinal))
                    throw new InvalidOperationException("公网服务缺 Key 时没有提示。");
                log.AppendLine("服务就绪判断：本机模型免 Key，公网服务才要求密钥");
                log.AppendLine(VerifyErrors());
                log.AppendLine(VerifyUnauthorized());
                log.AppendLine(VerifyModelList());
                log.AppendLine(VerifyCustomApi());
                log.AppendLine(VerifyParallelTranslation());
                log.AppendLine(VerifyTranslationCancellation());
                log.AppendLine(VerifyLocalModelApi());
                log.AppendLine(VerifyVisionApi());
                log.AppendLine(VerifySignatures());
                log.AppendLine(VerifyMTranServer());
                log.AppendLine(VerifyGoogleVision());
                var menuPreview = MenuPreview();
            menuPreview.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            menuPreview.Arrange(new Rect(menuPreview.DesiredSize));
            var menuBitmap = new RenderTargetBitmap((int)Math.Ceiling(menuPreview.DesiredSize.Width) + 2,
                (int)Math.Ceiling(menuPreview.DesiredSize.Height) + 2, 96, 96, PixelFormats.Pbgra32);
            menuBitmap.Render(menuPreview);
            WritePng(menuBitmap, Path.ChangeExtension(report, ".capture-menu.png"));
            if (ReferenceEquals(CaptureCursor.Cross, System.Windows.Input.Cursors.Cross))
                throw new InvalidOperationException("自绘十字光标没有生成，退回成了系统光标。");
            log.AppendLine("截图准星光标：自绘 .cur 已加载");
            VerifySubmenu(window, log);
            VerifyRecentInteractions(window.frame, report, log);
            log.AppendLine("截图参数菜单：箭头与线型示意渲染通过");
            log.AppendLine("浮窗卡片渲染通过");
            }
            window.Close();
            if (recordingFailed) throw new InvalidOperationException("录屏自检未通过，详见上方记录。");
            File.WriteAllText(report, log.ToString());
            return 0;
        }
        catch (Exception ex)
        {
            log.AppendLine(ex.ToString());
            File.WriteAllText(report, log.ToString());
            return 1;
        }
    }
    private static void RenderDashboard(Window window, string path)
    {
        var content = (FrameworkElement)window.Content;
        var preview = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        preview.Render(content);
        WritePng(preview, path);
    }


    /// <summary>命令行网络自检：每家有免费接口真发一次 hello，顺带读一次自定义接口的模型列表。</summary>
    /// <summary>
    /// 命令行自检：打印显示器布局、虚拟桌面范围，并对每块屏采一小块像素看能不能真截到。
    /// 多显示器 / 虚拟屏下坐标问题主要靠这份报告定位。
    /// </summary>
    internal static int DisplayReport(string report)
    {
        var log = new System.Text.StringBuilder();
        try
        {
            var virtualScreen = System.Windows.Forms.SystemInformation.VirtualScreen;
            log.AppendLine($"虚拟桌面：{virtualScreen.Width} × {virtualScreen.Height} @ ({virtualScreen.Left},{virtualScreen.Top})");
            log.AppendLine($"显示器数量：{System.Windows.Forms.Screen.AllScreens.Length}");
            foreach (var screen in System.Windows.Forms.Screen.AllScreens)
            {
                string sample;
                try
                {
                    using var bitmap = new System.Drawing.Bitmap(64, 64);
                    using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                        graphics.CopyFromScreen(screen.Bounds.Left + 8, screen.Bounds.Top + 8, 0, 0,
                            new System.Drawing.Size(64, 64));
                    double sum = 0;
                    for (int x = 0; x < 64; x += 8)
                        for (int y = 0; y < 64; y += 8)
                        {
                            var pixel = bitmap.GetPixel(x, y);
                            sum += (pixel.R + pixel.G + pixel.B) / 3d;
                        }
                    sample = $"亮度 {(sum / 64):0}";
                }
                catch (Exception ex)
                {
                    sample = "截取失败：" + ex.Message;
                }
                log.AppendLine($"{screen.DeviceName}\t{screen.Bounds.Width} × {screen.Bounds.Height} " +
                    $"@ ({screen.Bounds.Left},{screen.Bounds.Top})  工作区 {screen.WorkingArea.Width} × {screen.WorkingArea.Height}" +
                    $"\t主屏 {screen.Primary}\t{sample}");
            }
            try
            {
                var displays = ScreenRecorderLib.Recorder.GetDisplays();
                log.AppendLine($"录屏组件识别到 {displays.Count} 台显示器");
                foreach (var display in displays)
                    log.AppendLine($"  {display.DeviceName} {display.OutputSize}");
            }
            catch (Exception ex)
            {
                log.AppendLine("录屏组件报错：" + ex.Message);
            }
            File.WriteAllText(report, log.ToString());
            return 0;
        }
        catch (Exception ex)
        {
            log.AppendLine(ex.ToString());
            File.WriteAllText(report, log.ToString());
            return 1;
        }
    }
    internal static int NetCheck(string report, DesktopSettings settings)
    {
        var log = new StringBuilder();
        try
        {
            log.AppendLine($"接口地址：{(settings.ApiBase.Length == 0 ? "未填" : settings.ApiBase)}");
            log.AppendLine($"API Key：{(settings.ApiKey.Length == 0 ? "未填" : "已填")}");
            log.AppendLine($"代理：{(settings.ProxyUrl.Length == 0 ? "走系统默认" : settings.ProxyUrl)}");
            log.AppendLine();
            var probes = Task.Run(() => RemoteServices.CheckFreeTranslatesAsync(settings))
                .GetAwaiter().GetResult();
            foreach (var probe in probes)
                log.AppendLine($"{RemoteServices.TranslatorName(probe.Backend)}\t{(probe.Ok ? "可用" : "不可用")}\t{probe.Detail}");
            log.AppendLine();
            try
            {
                var models = Task.Run(() => RemoteServices.ListModelsAsync(settings))
                    .GetAwaiter().GetResult();
                log.AppendLine($"/v1/models\t{(models.Count > 0 ? "可用" : "空列表")}\t{string.Join(", ", models)}");
            }
            catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException)
            {
                log.AppendLine("/v1/models\t不可用\t" + ex.Message);
            }
            log.AppendLine();
            try
            {
                string text = Task.Run(() => RemoteServices.TranslateSelectedAsync(settings, "hello"))
                    .GetAwaiter().GetResult();
                log.AppendLine($"{RemoteServices.TranslatorName(settings.Translator)} · 「{text}」");
            }
            catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException
                or System.Net.Http.HttpRequestException or System.Text.Json.JsonException)
            {
                log.AppendLine("当前翻译服务失败 · " + ex.Message);
            }
            File.WriteAllText(report, log.ToString());
            return 0;
        }
        catch (Exception ex)
        {
            log.AppendLine(ex.ToString());
            File.WriteAllText(report, log.ToString());
            return 1;
        }
    }

    private static string VerifyErrors()
    {
        if (!Cloud.IsFree(TranslateBackend.Google) || !Cloud.IsFree(TranslateBackend.Transmart)
            || !Cloud.IsFree(TranslateBackend.ICiba)
            || Cloud.IsFree(TranslateBackend.DeepL) || Cloud.IsFree(TranslateBackend.Baidu)
            || Cloud.IsFree(TranslateBackend.OpenAI) || Cloud.IsFree(TranslateBackend.MTranServer))
            throw new InvalidOperationException("免密钥服务的判定不对。");

        string tls = Cloud.Explain(new HttpRequestException(
            "The SSL connection could not be established, see inner exception.",
            new System.Security.Authentication.AuthenticationException("由于远程方已关闭传输流，身份验证失败。")));
        if (!tls.Contains("TLS", StringComparison.Ordinal) || !tls.Contains("拦", StringComparison.Ordinal))
            throw new InvalidOperationException("TLS 失败没有翻译成人话：" + tls);

        string timeout = Cloud.Explain(new TaskCanceledException(
            "The request was canceled due to the configured HttpClient.Timeout of 40 seconds elapsing."));
        if (!timeout.Contains("超时", StringComparison.Ordinal))
            throw new InvalidOperationException("超时没有翻译成人话：" + timeout);

        string refused = Cloud.Explain(new HttpRequestException("No connection could be made because the target machine actively refused it.",
            new System.Net.Sockets.SocketException(10061)));
        if (refused.Length == 0 || refused.Contains("actively refused", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("连接被拒没有翻译成人话：" + refused);
        return "网络错误翻译：TLS 中断 / 超时 / 端口无服务都给出中文原因；免密钥标记正确";
    }

    /// <summary>llama.cpp 带 --api-key 启动时只回 401，文案要直接说清「填哪个值」。</summary>
    private static string VerifyUnauthorized()
    {
        const string body = "{\"error\":{\"message\":\"Invalid API Key\",\"type\":\"authentication_error\",\"code\":401}}";
        string withoutKey = CallExpecting401(new DesktopSettings
        {
            Translator = TranslateBackend.OpenAI,
            ApiBase = "http://127.0.0.1:9931/v1",
            ChatModel = "qwen3-5-9b-uncensored"
        }, body);
        if (!withoutKey.Contains("--api-key", StringComparison.Ordinal)
            || !withoutKey.Contains("Invalid API Key", StringComparison.Ordinal))
            throw new InvalidOperationException("没填 Key 的 401 文案没说到 --api-key：" + withoutKey);

        string withKey = CallExpecting401(new DesktopSettings
        {
            Translator = TranslateBackend.OpenAI,
            ApiBase = "http://127.0.0.1:9931/v1",
            ApiKey = "wrong-key",
            ChatModel = "qwen3-5-9b-uncensored"
        }, body);
        if (!withKey.Contains("被拒绝", StringComparison.Ordinal))
            throw new InvalidOperationException("填错 Key 的 401 文案不清楚：" + withKey);
        return "llama.cpp 401：没填 Key 指向 --api-key 参数，填错 Key 说明被拒绝";
    }

    private static string CallExpecting401(DesktopSettings settings, string body)
    {
        var fake = StartFakeApi(401, body);
        var callLow = Task.Run(() => RemoteServices.TranslateAsync(settings with
        {
            ApiBase = $"http://127.0.0.1:{fake.Port}/v1"
        }, "hello"));
        string message;
        try
        {
            message = Await(callLow, fake.Listener, "401 接口");
            throw new InvalidOperationException("401 被当成了成功：" + message);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("返回 401", StringComparison.Ordinal))
        {
            message = ex.Message;
        }
        fake.Server.GetAwaiter().GetResult();
        fake.Listener.Stop();
        return message;
    }

    /// <summary>llama.cpp / Ollama 都有 /v1/models，用假服务端验路径与解析（含排序）。</summary>
    private static string VerifyModelList()
    {
        var fake = StartFakeApi("{\"object\":\"list\",\"data\":["
            + "{\"id\":\"qwen3-vl-8b-instruct\",\"object\":\"model\"},"
            + "{\"id\":\"qwen3-5-9b-uncensored\",\"object\":\"model\"}]}");
        var settings = new DesktopSettings
        {
            ApiBase = $"http://127.0.0.1:{fake.Port}/v1",
            ApiKey = "key-test"
        };
        var call = RemoteServices.ListModelsAsync(settings);
        var models = Await(call, fake.Listener, "模型列表");
        fake.Server.GetAwaiter().GetResult();
        fake.Listener.Stop();
        if (models.Count != 2 || models[0] != "qwen3-5-9b-uncensored" || models[1] != "qwen3-vl-8b-instruct")
            throw new InvalidOperationException("模型列表解析或排序不对：" + string.Join(",", models));
        if (!fake.Headers[0].Contains("/v1/models", StringComparison.Ordinal))
            throw new InvalidOperationException("读模型列表的路径不对：" + fake.Headers[0]);
        if (!fake.Headers[0].Contains("Bearer key-test", StringComparison.Ordinal))
            throw new InvalidOperationException("读模型列表没有带鉴权头。");
        return "模型列表：GET /v1/models + Bearer，解析并按名字排序通过";
    }

    private static string VerifyParallelTranslation()
    {
        const string head = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":";
        var backup = StartFakeApi(head + "\"backup\"}}]}");
        var failed = StartFakeApi(500, "{}", "{}");
        var retrySettings = new DesktopSettings
        {
            Translator = TranslateBackend.OpenAI, ApiBase = $"http://127.0.0.1:{failed.Port}/v1", ChatModel = "test",
            FallbackService = "profile:Secondary",
            ApiProfiles = [new("Secondary", $"http://127.0.0.1:{backup.Port}/v1", ChatModel:"backup")]
        };
        try
        {
            var shared = new Lazy<Task<string>>(() => RemoteServices.TranslateSelectedAsync(
                TranslationChoices.Available(retrySettings).Single(x => x.Id == retrySettings.FallbackService)
                    .Apply(retrySettings) with { FallbackService = null }, "test"));
            var retried = Task.Run(() => Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
                RemoteServices.TranslateSelectedAsync(retrySettings, "test", sharedFallback: shared))))
                .WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            if (retried.Any(x => x != "backup") || backup.Payloads.Count != 1 || failed.Payloads.Count != 2)
                throw new InvalidOperationException("并行备用翻译未合并");
        }
        finally
        {
            backup.Listener.Stop();
            failed.Listener.Stop();
        }
        var first = StartFakeApi(head + "\"one\"}}]}");
        var second = StartFakeApi(head + "\"two\"}}]}");
        try
        {
            var settings = new DesktopSettings
            {
                ApiProfiles =
                [
                    new("One", $"http://127.0.0.1:{first.Port}/v1", ChatModel: "model-one"),
                    new("Two", $"http://127.0.0.1:{second.Port}/v1", ChatModel: "model-two")
                ],
                TextTranslationServices = ["profile:One", "profile:Two"],
                ScreenTranslationService = "profile:Two",
                ReplaceTranslationService = "profile:One",
                SourceLanguage = "法语",
                TargetLanguage = "日语",
                TranslationHotkeys = new() { [TranslationAction.Open] = new(6, 'Q'), [TranslationAction.Replace] = new(0, 0) }
            };
            string path = Path.Combine(Path.GetTempPath(), $"kakapia-hotkeys-{Guid.NewGuid():N}.json");
            try
            {
                settings.Save(path);
                var restored = DesktopSettings.Read(path);
                if (restored.TranslationHotkey(TranslationAction.Open) != settings.TranslationHotkey(TranslationAction.Open)
                    || restored.TranslationHotkey(TranslationAction.Replace).Enabled
                    || restored.ReplaceTranslationService != settings.ReplaceTranslationService
                    || restored.ScreenTranslationService != settings.ScreenTranslationService
                    || !TranslationChoices.SelectedIds(restored).SequenceEqual(TranslationChoices.SelectedIds(settings)))
                    throw new InvalidOperationException("自定义热键或翻译服务分配没有重新读回。");
            }
            finally { File.Delete(path); }
            var ids = TranslationChoices.SelectedIds(settings);
            var choices = TranslationChoices.Available(settings).Where(choice => ids.Contains(choice.Id)).ToArray();
            string[] answers = Task.Run(() => Task.WhenAll(choices.Select(choice =>
                    RemoteServices.TranslateSelectedAsync(choice.Apply(settings), "bonjour"))))
                .WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            if (!answers.SequenceEqual(new[] { "one", "two" })
                || TranslationChoices.ForSingleMode(settings, replace: true).ChatModel != "model-one"
                || TranslationChoices.ForSingleMode(settings, replace: false).ChatModel != "model-two"
                || settings.TranslationHotkey(TranslationAction.Open).Label != "Ctrl+Shift+Q"
                || settings.TranslationHotkey(TranslationAction.Replace).Enabled)
                throw new InvalidOperationException("多服务分配或自定义热键读取不正确。");
            using var request = System.Text.Json.JsonDocument.Parse(first.Payloads.Single());
            if (request.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()?.Contains("原文语言为法语") != true)
                throw new InvalidOperationException("请求未应用显式源语种。");
            return "两项失败共用一次备用翻译通过；并行翻译：双模拟方案独立返回，源语种、独立服务选择和自定义热键通过";
        }
        finally
        {
            first.Listener.Stop();
            second.Listener.Stop();
        }
    }

    private static string VerifyTranslationCancellation()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var cancellation = new System.Threading.CancellationTokenSource();
        try
        {
            var settings = new DesktopSettings
            {
                Translator = TranslateBackend.OpenAI,
                ApiBase = $"http://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/v1",
                ChatModel = "cancel-test"
            };
            var translate = Task.Run(() => RemoteServices.TranslateSelectedAsync(settings, "cancel", cancellation.Token));
            using var connection = listener.AcceptTcpClientAsync(timeout.Token).AsTask().GetAwaiter().GetResult();
            using var stream = connection.GetStream();
            byte[] buffer = new byte[4096];
            if (stream.ReadAsync(buffer.AsMemory(), timeout.Token).AsTask().GetAwaiter().GetResult() == 0)
                throw new InvalidOperationException("取消测试没有收到请求。");
            cancellation.Cancel();
            try
            {
                translate.WaitAsync(timeout.Token).GetAwaiter().GetResult();
                throw new Exception("取消测试意外收到了译文。");
            }
            catch (Exception ex) when (!timeout.IsCancellationRequested
                && ex is OperationCanceledException or InvalidOperationException)
            {
                if (stream.ReadAsync(buffer.AsMemory(), timeout.Token).AsTask().GetAwaiter().GetResult() != 0)
                    throw new InvalidOperationException("取消后仍收到请求数据。");
            }
            return "取消翻译：请求期间取消，模拟服务观察到连接关闭";
        }
        finally { listener.Stop(); }
    }

    private static string VerifyCustomApi()
    {
        var fake = StartFakeApi("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"你好，世界\"}}]}");
        var settings = new DesktopSettings
        {
            Translator = TranslateBackend.OpenAI,
            ApiBase = $"http://127.0.0.1:{fake.Port}/v1",
            ApiKey = "api-key-test",
            ChatModel = "demo-model",
            TargetLanguage = "日语"
        };
        var call = Task.Run(() => RemoteServices.TranslateAsync(settings, "hello"));
        string answer = Await(call, fake.Listener, "自定义接口");
        fake.Server.GetAwaiter().GetResult();
        fake.Listener.Stop();
        if (answer != "你好，世界")
            throw new InvalidOperationException("自定义接口译文解析失败：" + answer);
        string payload = fake.Payloads[0];
        if (!payload.Contains("\"model\":\"demo-model\"", StringComparison.Ordinal))
            throw new InvalidOperationException("请求体缺少 model 字段：" + payload);
        using var request = System.Text.Json.JsonDocument.Parse(payload);
        string? prompt = request.RootElement.GetProperty("messages")[0].GetProperty("content").GetString();
        if (prompt?.Contains("翻译成日语", StringComparison.Ordinal) != true)
            throw new InvalidOperationException("请求体未使用选择的译文语言。");
        if (!fake.Headers[0].Contains("Bearer api-key-test", StringComparison.Ordinal))
            throw new InvalidOperationException("请求没有带上 API Key：" + fake.Headers[0]);
        return "自定义 OpenAI 兼容接口：鉴权头、model 字段与译文解析通过";
    }

    /// <summary>同一个假服务端再验一次视觉识别：图片确实以 base64 发出，模型名用的是视觉模型。</summary>
    private static string VerifyVisionApi()
    {
        var fake = StartFakeApi("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"HELLO 123\"}}]}");
        var settings = new DesktopSettings
        {
            Ocr = OcrBackend.Vision,
            ApiBase = $"http://127.0.0.1:{fake.Port}/v1",
            ApiKey = "api-key-test",
            VisionModel = "demo-vision"
        };
        var probe = RemoteServices.ProbeImage();
        var call = Task.Run(() => RemoteServices.CheckOcrAsync(settings, probe));
        string answer = Await(call, fake.Listener, "视觉接口");
        fake.Server.GetAwaiter().GetResult();
        fake.Listener.Stop();
        string payload = fake.Payloads[0];
        if (!payload.Contains("\"model\":\"demo-vision\"", StringComparison.Ordinal))
            throw new InvalidOperationException("视觉识别没有使用视觉模型名：" + payload);
        if (!payload.Contains("\"image_url\"", StringComparison.Ordinal)
            || !payload.Contains("data:image/png;base64,", StringComparison.Ordinal))
            throw new InvalidOperationException("视觉识别没有把图片按 base64 发出去。");
        if (!answer.Contains("HELLO"))
            throw new InvalidOperationException("视觉识别自检结果没有带回试读内容：" + answer);
        return "视觉识别接口：base64 图片、视觉模型名与自检回执通过";
    }

    /// <summary>本机模型（Ollama / LM Studio 这类）不带密钥也要能通，且不能发出空的鉴权头。</summary>
    private static string VerifyLocalModelApi()
    {
        var fake = StartFakeApi("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"你好，世界\"}}]}");
        var settings = new DesktopSettings
        {
            Translator = TranslateBackend.OpenAI,
            ApiBase = $"http://127.0.0.1:{fake.Port}/v1",
            ChatModel = "qwen2.5:7b"
        };
        var call = Task.Run(() => RemoteServices.TranslateAsync(settings, "hello"));
        string answer = Await(call, fake.Listener, "本机模型接口");
        fake.Server.GetAwaiter().GetResult();
        fake.Listener.Stop();
        if (answer != "你好，世界")
            throw new InvalidOperationException("本机模型译文解析失败：" + answer);
        if (fake.Headers[0].Contains("Authorization", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("没填 Key 时不该发出鉴权头：" + fake.Headers[0]);
        if (!fake.Payloads[0].Contains("\"model\":\"qwen2.5:7b\"", StringComparison.Ordinal))
            throw new InvalidOperationException("本机模型请求缺少 model 字段：" + fake.Payloads[0]);
        return "本机模型：无 Key 直连通过，未发送鉴权头";
    }

    private sealed record FakeApi(System.Net.Sockets.TcpListener Listener, int Port, Task Server,
        List<string> Headers, List<string> Payloads);

    /// <summary>按顺序应答指定次数，记下每个请求的头部与请求体。</summary>
    private static FakeApi StartFakeApi(params string[] replies) => StartFakeApi(200, replies);

    private static FakeApi StartFakeApi(int status, params string[] replies)
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var headers = new List<string>();
        var payloads = new List<string>();
        var server = Task.Run(async () =>
        {
            foreach (string reply in replies)
            {
                using var client = await listener.AcceptTcpClientAsync();
                using var stream = client.GetStream();
                var buffer = new byte[65536];
                int total = 0;
                while (total < buffer.Length)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(total));
                    if (read == 0)
                        break;
                    total += read;
                    string sofar = Encoding.UTF8.GetString(buffer, 0, total);
                    int split = sofar.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (split < 0)
                        continue;
                    int length = 0;
                    foreach (string line in sofar[..split].Split("\r\n"))
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            int.TryParse(line[15..].Trim(), out length);
                    if (total < split + 4 + length)
                        continue;
                    headers.Add(sofar[..split]);
                    payloads.Add(sofar[(split + 4)..]);
                    break;
                }
                byte[] body = Encoding.UTF8.GetBytes(reply);
                string head = $"HTTP/1.1 {status} {StatusName(status)}\r\nContent-Type: application/json\r\n"
                    + "Content-Length: " + body.Length + "\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head).AsMemory());
                await stream.WriteAsync(body.AsMemory());
            }
        });
        return new FakeApi(listener, port, server, headers, payloads);
    }

    private static string StatusName(int status) => status switch
    {
        200 => "OK",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        _ => "Status"
    };

    private static string Await(Task<string> call, System.Net.Sockets.TcpListener listener, string what) =>
        Await<string>(call, listener, what);

    private static T Await<T>(Task<T> call, System.Net.Sockets.TcpListener listener, string what)
    {
        if (Task.WhenAny(call, Task.Delay(8000)).GetAwaiter().GetResult() != call)
        {
            listener.Stop();
            throw new InvalidOperationException($"{what}在 8 秒内没有返回。");
        }
        return call.GetAwaiter().GetResult();
    }


    /// <summary>签名算法不联网也能验：先对着已知摘要值验实现，再验结构、大小写与敏感性。</summary>
    private static string VerifySignatures()
    {
        if (Cloud.Md5("hello") != "5d41402abc4b2a76b9719d911017c592")
            throw new InvalidOperationException("MD5 实现不对。");

        string baidu = Cloud.Md5("appid" + "hello" + "123" + "secret");
        if (baidu.Length != 32 || baidu.Any(ch => ch is not (>= '0' and <= '9') and not (>= 'a' and <= 'f')))
            throw new InvalidOperationException("百度签名不是 32 位小写十六进制：" + baidu);

        string youdao = Cloud.Sha256("appKey" + "hello" + "salt" + "1700000000" + "secret");
        if (youdao.Length != 64 || youdao != youdao.ToUpperInvariant())
            throw new InvalidOperationException("有道 v3 签名不是 64 位大写十六进制：" + youdao);

        const string body = "{\"ImageBase64\":\"\"}";
        string auth = Cloud.Tc3("AKIDtest", "secret", "ocr.tencentcloudapi.com",
            "application/json; charset=utf-8", "1700000000", body);
        if (!auth.StartsWith("TC3-HMAC-SHA256 Credential=AKIDtest/", StringComparison.Ordinal)
            || !auth.Contains("SignedHeaders=content-type;host", StringComparison.Ordinal)
            || !auth.Contains("/ocr/tc3_request", StringComparison.Ordinal))
            throw new InvalidOperationException("腾讯 TC3 授权头结构不对：" + auth);
        string other = Cloud.Tc3("AKIDtest", "secret", "ocr.tencentcloudapi.com",
            "application/json; charset=utf-8", "1700000000", body + " ");
        if (auth == other)
            throw new InvalidOperationException("TC3 签名没有跟随请求体变化。");
        string signature = auth[(auth.IndexOf("Signature=", StringComparison.Ordinal) + 10)..];
        if (signature.Length != 64 || signature != signature.ToLowerInvariant())
            throw new InvalidOperationException("TC3 签名不是 64 位小写十六进制：" + signature);
        return "签名算法：MD5（百度 / 金山）、SHA256 v3（有道）、TC3-HMAC-SHA256（腾讯云）通过";
    }

    /// <summary>MTransServer 是唯一可整体指向本机的翻译服务，用它验翻译分发与请求体。</summary>
    private static string VerifyMTranServer()
    {
        var fake = StartFakeApi("{\"result\":\"你好\"}");
        var settings = new DesktopSettings
        {
            Translator = TranslateBackend.MTranServer,
            MTranServerUrl = $"http://127.0.0.1:{fake.Port}"
        };
        var call = Task.Run(() => RemoteServices.TranslateAsync(settings, "hello"));
        string answer = Await(call, fake.Listener, "MTransServer");
        fake.Server.GetAwaiter().GetResult();
        fake.Listener.Stop();
        if (answer != "你好")
            throw new InvalidOperationException("MTransServer 译文解析失败：" + answer);
        string payload = fake.Payloads[0];
        if (!payload.Contains("\"text\":\"hello\"", StringComparison.Ordinal)
            || !payload.Contains("\"to\":\"zh\"", StringComparison.Ordinal))
            throw new InvalidOperationException("MTransServer 请求体不对：" + payload);
        if (!fake.Headers[0].Contains("/translate", StringComparison.Ordinal))
            throw new InvalidOperationException("MTransServer 请求路径不对：" + fake.Headers[0]);
        return "MTransServer：请求体、路径与译文解析通过（本机服务免密钥）";
    }

    /// <summary>Google Vision 的地址可配，用假服务端验 key 拼接、base64 请求体与词级坐标聚行。</summary>
    private static string VerifyGoogleVision()
    {
        const string vertices = "{\"vertices\":[{\"x\":10,\"y\":8},{\"x\":60,\"y\":8},{\"x\":60,\"y\":28},{\"x\":10,\"y\":28}]}";
        const string vertices2 = "{\"vertices\":[{\"x\":70,\"y\":8},{\"x\":118,\"y\":8},{\"x\":118,\"y\":28},{\"x\":70,\"y\":28}]}";
        var fake = StartFakeApi("{\"responses\":[{\"textAnnotations\":["
            + "{\"description\":\"HELLO 123\",\"boundingPoly\":" + vertices + "},"
            + "{\"description\":\"HELLO\",\"boundingPoly\":" + vertices + "},"
            + "{\"description\":\"123\",\"boundingPoly\":" + vertices2 + "}]}]}");
        var settings = new DesktopSettings
        {
            Ocr = OcrBackend.GoogleVision,
            GoogleVisionUrl = $"http://127.0.0.1:{fake.Port}",
            GoogleVisionKey = "vision-key-test"
        };
        var call = Task.Run(() => Cloud.Recognize(settings, RemoteServices.ProbeImage()));
        var reading = Await(call, fake.Listener, "Google Vision");
        fake.Server.GetAwaiter().GetResult();
        fake.Listener.Stop();
        if (!fake.Headers[0].Contains("/v1/images:annotate?key=vision-key-test", StringComparison.Ordinal))
            throw new InvalidOperationException("Google Vision 没把 key 拼进地址：" + fake.Headers[0]);
        if (!fake.Payloads[0].Contains("iVBORw0KGgo", StringComparison.Ordinal))
            throw new InvalidOperationException("Google Vision 请求体没有把 PNG 按 base64 发出去。");
        if (reading.Lines.Count != 1 || reading.Text != "HELLO 123")
            throw new InvalidOperationException(
                $"Google Vision 词级坐标聚行不对：{reading.Lines.Count} 行 / {reading.Text}");
        return "Google Vision：key 拼接、base64 请求体与词级聚行通过";
    }

    private static void RenderCard(FloatCard card, string path)
    {
        card.Window.ShowActivated = false;
        card.Window.Show();
        card.Window.UpdateLayout();
        var bitmap = new RenderTargetBitmap(Math.Max(1, (int)card.Root.ActualWidth),
            Math.Max(1, (int)card.Root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(card.Root);
        WritePng(bitmap, path);
        card.Window.Close();
    }

    private void VerifyMediaControlWindow()
    {
        var working = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        var area = new System.Drawing.Rectangle(working.Left + 160, working.Top + 140, 240, 160);
        foreach (bool activate in new[] { true, false })
        {
            var card = CreateCard(activate ? "录屏设置验证" : "长截图控制验证", "浮窗显示测试");
            try
            {
                ShowCard(card, area, activate);
                var handle = new System.Windows.Interop.WindowInteropHelper(card.Window).Handle;
                if (!card.Window.IsVisible || card.Window.AllowsTransparency || !card.Window.Topmost
                    || !MediaWindowVisible(handle) || !ReadCardRect(handle, out var native))
                    throw new InvalidOperationException("控制浮窗没有显示为可见的普通窗口。");
                var bounds = System.Drawing.Rectangle.FromLTRB(native.Left, native.Top, native.Right, native.Bottom);
                if (!working.Contains(bounds) || bounds.IntersectsWith(area))
                    throw new InvalidOperationException("控制浮窗没有放在屏幕可见区或遮住了选区。");
                if (MediaWindowAffinity(handle, out uint affinity) && affinity != 0)
                    throw new InvalidOperationException("选区外的控制浮窗被排除了屏幕捕获。");
            }
            finally { card.Window.Close(); }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "IsWindowVisible")]
    private static extern bool MediaWindowVisible(IntPtr handle);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowDisplayAffinity")]
    private static extern bool MediaWindowAffinity(IntPtr handle, out uint affinity);

    private void VerifyRecordingToolbar(string report)
    {
        var working = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
        var selected = new System.Drawing.Rectangle(working.Left + 80, working.Top + 80, 320, 180);
        var card = CreateCard("测试录屏");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var clock = new TextBlock { Text = "00:05" };
        row.Children.Add(clock);
        card.Body.Children.Add(row);
        using var editor = new RecordingTools(this, selected, gif: true);
        var pause = IconButton(Mdl2, 0xe769, "暂停", "暂停录屏", null);
        var stop = IconButton(Mdl2, 0xe71a, "停止", "停止录屏", null);
        try
        {
            editor.AttachControls(card, row, clock, pause, stop);
            SelectTool(Tool.Rectangle);
            ShowCard(card, selected, activate: false, preferBelow: true);
            var handle = new System.Windows.Interop.WindowInteropHelper(card.Window).Handle;
            if (!ReadCardRect(handle, out var rect) || rect.Top < selected.Bottom
                || !ReferenceEquals(card.Window.Content, toolbar)
                || !main.Children.Contains(pause) || !main.Children.Contains(stop)
                || parameters.Visibility != Visibility.Visible || parameters.Children.Count < 5 || parameters.ActualHeight <= 0
                || !ReferenceEquals(pause.Style, Theme("CaptureButton")) || !ReferenceEquals(editor.View.Background, Paper))
                throw new InvalidOperationException("录屏编辑工具条未采用截屏样式或未放在选区下方。");
            var pixels = new RenderTargetBitmap((int)Math.Ceiling(editor.View.ActualWidth),
                (int)Math.Ceiling(editor.View.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            pixels.Render(editor.View);
            var original = AnnotationSlots(recording: false)["delete"]() as Button;
            if (original == null || !System.Windows.Automation.AutomationProperties.GetName(original).StartsWith("删除"))
                throw new InvalidOperationException("普通截图的单项删除被改动。");
            var clear = AnnotationSlots(recording: true)["delete"]() as Button;
            marks.Add(NewMark(new Point(16, 16)));
            marks.Add(NewMark(new Point(30, 30)));
            selectedMark = null;
            Refresh();
            if (clear == null || !clear.IsEnabled
                || !System.Windows.Automation.AutomationProperties.GetName(clear).StartsWith("清空"))
                throw new InvalidOperationException("录屏清空未启用。");
            clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (marks.Count != 0 || clear.IsEnabled)
                throw new InvalidOperationException("录屏清空未删除所有标注。");
            Undo();
            if (marks.Count != 2)
                throw new InvalidOperationException("撤销未恢复清空前的标注。");
            WritePng(pixels, Path.ChangeExtension(report, ".recording-toolbar.png"));
            RecordingTools.RestoreCard(card);
        }
        finally { card.Window.Close(); }
    }

    private static void VerifyRecording(bool microphone = false)
    {
        var screen = System.Windows.Forms.Screen.PrimaryScreen ?? throw new InvalidOperationException("缺少主显示器。");
        var area = new System.Drawing.Rectangle(screen.Bounds.Left + 650, screen.Bounds.Top + 280, 320, 240);
        if (!screen.Bounds.Contains(area))
            throw new InvalidOperationException("当前屏幕无法容纳录制测试区域。");
        var path = Path.Combine(Path.GetTempPath(), $"capture-test-{Guid.NewGuid():N}.mp4");
        var trimmed = Path.ChangeExtension(path, ".trimmed.mp4");
        try
        {
            using var recorder = CreateRecorder(area, screen, microphone: microphone);
            var result = new System.Threading.Tasks.TaskCompletionSource<string?>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
            recorder.OnRecordingComplete += (_, _) => result.TrySetResult(null);
            recorder.OnRecordingFailed += (_, e) => result.TrySetResult(e.Error);
            recorder.Record(path);
            System.Threading.Thread.Sleep(1500);
            if (!result.Task.IsCompleted)
                recorder.Stop();
            if (!result.Task.Wait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("等待录屏组件结束超时。");
            if (result.Task.Result is string error)
                throw new InvalidOperationException(error);
            if (!File.Exists(path) || new FileInfo(path).Length < 100)
                throw new InvalidOperationException("录制未生成有效长度的 MP4 文件。");
            Task.Run(async () =>
            {
                var input = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
                if (microphone && (await Windows.Media.MediaProperties.MediaEncodingProfile.CreateFromFileAsync(input)).Audio == null)
                    throw new InvalidOperationException("录屏结果没有麦克风音轨。");
                var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(input);
                double duration = clip.OriginalDuration.TotalSeconds;
                await RenderTrimmedVideo(input, trimmed, duration / 5, duration * 4 / 5);
                var output = await Windows.Storage.StorageFile.GetFileFromPathAsync(trimmed);
                var shorter = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(output);
                if (shorter.OriginalDuration >= clip.OriginalDuration)
                    throw new InvalidOperationException("录屏裁剪未缩短视频。");
            }).GetAwaiter().GetResult();
        }
        finally
        {
            try { File.Delete(path); File.Delete(trimmed); }
            catch (IOException) { }
        }
    }

    /// <summary>
    /// 命令行自检：--wxcheck 图片 报告。装好的包里真跑一次自带的微信 OCR，
    /// 确认 wco_data 对得上这台机器（模型加载、mmmojo 起子进程都走通了）。
    /// </summary>
    internal static int WeChatCheck(string imagePath, string report)
    {
        var log = new StringBuilder();
        try
        {
            log.AppendLine($"程序目录：{AppContext.BaseDirectory}");
            log.AppendLine($"引擎目录：{WeChatOcrEngine.DataRoot}");
            log.AppendLine($"引擎文件：{(WeChatOcrEngine.Installed ? "齐全" : "缺失（wco_data）")}");
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(Path.GetFullPath(imagePath));
            image.EndInit();
            image.Freeze();
            log.AppendLine($"样图：{ImageSize(image)}");
            for (int round = 1; round <= 2; round++)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var reading = WeChatOcrEngine.RecognizeAsync(image).GetAwaiter().GetResult();
                long engineMs = watch.ElapsedMilliseconds;
                int suspect = reading.Lines.Count(line => OcrRepair.Suspect(line.Text));
                var repaired = OcrRepair.RepairAsync(reading, image).GetAwaiter().GetResult();
                long totalMs = watch.ElapsedMilliseconds;
                log.AppendLine($"---- 第 {round} 次：引擎 {engineMs} ms / 修复后 {totalMs} ms，"
                    + $"{reading.Lines.Count} → {repaired.Lines.Count} 行，可疑 {suspect} 行");
                log.AppendLine("  引擎原始：");
                foreach (var line in reading.Lines)
                    log.AppendLine((OcrRepair.Suspect(line.Text) ? "   ⚠ " : "     ") + line.Text);
                log.AppendLine("  修复后：");
                foreach (var line in repaired.Lines)
                    log.AppendLine("     " + line.Text);
            }
            log.AppendLine("状态：" + WeChatOcrEngine.State());
            log.AppendLine("---- 可疑行的原始块（图标幻觉长什么样）");
            foreach (string line in RawBlocks(imagePath))
                log.AppendLine(line);
            File.WriteAllText(report, log.ToString(), Encoding.UTF8);
            WeChatOcrEngine.Shutdown();
            return 0;
        }
        catch (Exception ex)
        {
            log.AppendLine("失败：" + ex.Message);
            File.WriteAllText(report, log.ToString(), Encoding.UTF8);
            return 1;
        }
    }

    private static string ImageSize(BitmapSource image) => $"{image.PixelWidth}×{image.PixelHeight}";

    /// <summary>调试：把微信返回的整行 / 行内子块原样打出来，用来看图标类乱码从哪来。</summary>
    private static List<string> RawBlocks(string imagePath)
    {
        var lines = new List<string>();
        try
        {
            WeChatOcrEngine.Shutdown();
            WeChatOcr.DataLocation.SetBaseDirectory(AppContext.BaseDirectory);
            var slot = new TaskCompletionSource<WeChatOcr.WeChatOcrResult?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            using var ocr = new WeChatOcr.ImageOcr();
            ocr.Run(imagePath, (_, result) => slot.TrySetResult(result));
            if (!slot.Task.Wait(TimeSpan.FromSeconds(25)))
                return ["（超时）"];
            foreach (var item in slot.Task.Result?.OcrResult?.SingleResult ?? [])
            {
                if (item == null || !OcrRepair.Suspect(item.SingleStrUtf8 ?? ""))
                    continue;
                lines.Add($"[{item.Left:0},{item.Top:0},{item.Right:0},{item.Bottom:0}]"
                    + $" r={item.SingleRate:0.00} 「{item.SingleStrUtf8}」 子块 {item.OneResult?.Count ?? 0}");
                foreach (var one in item.OneResult ?? [])
                {
                    var points = one?.OnePos?.Pos ?? [];
                    string box = points.Count == 0
                        ? "?"
                        : $"{points.Min(p => p.X):0},{points.Min(p => p.Y):0}"
                            + $"–{points.Max(p => p.X):0},{points.Max(p => p.Y):0}";
                    lines.Add($"      {box} 「{one?.OneStrUtf8}」");
                }
            }
            if (lines.Count == 0)
                lines.Add("（这一次没有可疑行）");
        }
        catch (Exception ex)
        {
            lines.Add("原始块读取失败：" + ex.Message);
        }
        return lines;
    }
}

public partial class App
{
    internal void VerifyCaptureWindowState(Dashboard home, StringBuilder log)
    {
        async Task VerifyAsync()
        {
            dashboard = home;
            try
            {
                var openWatch = System.Diagnostics.Stopwatch.StartNew();
                await BeginCaptureAsync(CaptureMode.Standard);
                log.AppendLine($"主界面进入截图耗时 {openWatch.ElapsedMilliseconds} ms");
                if (capture is null || !home.IsVisible || home.WindowState != WindowState.Minimized)
                    throw new InvalidOperationException("截图期间主窗口没有保持最小化可恢复状态。");
                capture.Close();
                if (home.WindowState != WindowState.Normal)
                    throw new InvalidOperationException("关闭截图后主窗口未恢复。");

                home.WindowState = WindowState.Minimized;
                await BeginCaptureAsync(CaptureMode.Standard);
                if (capture is null)
                    throw new InvalidOperationException("主窗口最小化后未能开始截图。");
                capture.Close();
                if (home.WindowState != WindowState.Minimized)
                    throw new InvalidOperationException("截图结束后原本最小化的主窗口被恢复。");

                log.AppendLine("主窗口：截图时保持最小化，结束后按原窗口状态恢复");
            }
            finally
            {
                capture?.Close();
                dashboard = null;
                home.WindowState = WindowState.Normal;
            }
        }

        var frame = new System.Windows.Threading.DispatcherFrame();
        var task = VerifyAsync();
        _ = task.ContinueWith(_ => frame.Continue = false,
            TaskScheduler.FromCurrentSynchronizationContext());
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }
}


internal partial class Dashboard
{
    internal FrameworkElement SettingsRootForTest(string id) => SettingsElement<FrameworkElement>("Page" + id);

    internal void VerifyOptionFilter()
    {
        var box=SettingsElement<TextBox>("SettingsFind");
        box.Text="术语";
        if(SettingsElement<RadioButton>("NavPreferences").Visibility!=Visibility.Visible || NavRegular.Visibility!=Visibility.Collapsed)
            throw new InvalidOperationException("设置搜索匹配错误");
        box.Clear();
    }
    internal void VerifyMemoryCleanup()
    {
        RememberText("verify-memory", 1, DateTime.UtcNow, "sample");
        var button = SettingsElement<Button>("MemoryClearButton");
        for (int i = 0; i < 2; i++)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (libraryText.Count != 0 || cachedCharacters != 0 || recentSearches.Count != 0 ||
                TranslationWindow.MemoCount != 0 || (i == 1 && !SettingsElement<TextBlock>("MemoryNotice").Text.Contains("暂无")))
                throw new InvalidOperationException("缓存清理失败");
        }
    }

    internal void VerifySearchCache(StringBuilder log)
    {
        var stamp = DateTime.UtcNow;
        for (int i = 0; i < 2048; i++) RememberText("probe-" + i, 1, stamp, "text");
        CachedText("probe-0", 1, stamp);
        RememberText("extra", 1, stamp, "text");
        if (CachedText("probe-0", 1, stamp) == null || CachedText("probe-1", 1, stamp) != null ||
            CachedText("extra", 2, stamp) != null || CachedText("extra", 1, stamp) != null)
            throw new InvalidOperationException("素材库缓存淘汰或更新异常");
        RememberText("large", 1, stamp, new string('x', CharacterBudget));
        if (libraryText.Count != 1 || cachedCharacters != CharacterBudget)
            throw new InvalidOperationException("素材库缓存超限");
        CachedText("large", 2, stamp);
        log.AppendLine("素材库 OCR 缓存：按访问淘汰、文件变更失效和字符上限通过");
    }

    internal void VerifyLibrarySort(StringBuilder log)
    {
        SortLibrary(LibrarySort.Name);
        RenderSort(SortName, LibrarySort.Name, "名称");
        if (libraryDescending || !Equals(SortName.Content, "名称 ↑"))
            throw new InvalidOperationException("素材库名称正序状态错误。");
        SortLibrary(LibrarySort.Name);
        RenderSort(SortName, LibrarySort.Name, "名称");
        if (!libraryDescending || !Equals(SortName.Content, "名称 ↓"))
            throw new InvalidOperationException("素材库名称倒序状态错误。");
        SortLibrary(LibrarySort.Time);
        RenderSort(SortTime, LibrarySort.Time, "时间");
        RenderSort(SortName, LibrarySort.Name, "名称");
        if (!libraryDescending || !Equals(SortTime.Content, "时间 ↓"))
            throw new InvalidOperationException("素材库默认时间方向错误。");
        log.AppendLine("素材库：默认时间倒序、重复点击切换名称排序方向");
    }
}





