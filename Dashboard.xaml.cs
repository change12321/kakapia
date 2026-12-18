using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Kakapia;

internal partial class Dashboard : Window
{
    private enum Page { Home, Library, Settings }
    private enum FileFilter { All, Image, Gif, Video }
    private enum LibrarySort { Time, Name, Type }
    private enum LibraryScope { Saved, Temp }

    private static readonly FontFamily Icons = new(new Uri("pack://application:,,,/"), IconGlyph.Family);
    private static readonly Brush Ink = Solid(0xED, 0xEF, 0xF5);
    private static readonly Brush Muted = Solid(0x8A, 0x91, 0xA4);
    private static readonly Brush Faint = Solid(0x5A, 0x60, 0x70);
    private static readonly Brush Accent = Solid(0xB9, 0xAF, 0xFF);
    private static readonly Brush Ready = Solid(0x4A, 0xDE, 0x80);
    private static readonly Brush Warn = Solid(0xF5, 0xB5, 0x4B);
    private static readonly Brush ChipFill = Solid(0x1C, 0x20, 0x30);
    private static readonly Brush Hint = Solid(0x6C, 0x73, 0x86);

    private readonly App app;
    private Page page = Page.Home;
    private FileFilter filter = FileFilter.All;
    private LibrarySort librarySort = LibrarySort.Time;
    private bool libraryDescending = true;
    private LibraryScope libraryScope;
    private int libraryLoadVersion;
    private int libraryRenderVersion;
    private int libraryPage;
    private const int LibraryPageSize = 32;
    private string? libraryViewKey;
    private (string Path, long Bytes, DateTime WriteTime)[] libraryFiles = [];
    private bool awaitingKey;
    private bool settingsReady;
    private string? selfTestText;
    private bool selfTestOk;
    // 免密钥那几家的实测状态：Id → (能不能用, 原因)。让卡片上直接带绿点 / 红点。
    private readonly Dictionary<string, (bool Ok, string Detail)> probeState = new(StringComparer.Ordinal);

    internal Dashboard(App app)
    {
        this.app = app;
        libraryScope = app.Settings.KeepClipboard ? LibraryScope.Temp : LibraryScope.Saved;
        InitializeComponent();
        SyncTheme(Theme.Mode);
        BuildTranslationActions();
        InitLayout();
        FirstSteps.IsExpanded = !app.Settings.GuideCompleted;
        // 版本号从程序集读，别再手写在 XAML 里忘了改。
        string version = typeof(Dashboard).Assembly.GetName().Version is { } number
            ? $"{number.Major}.{number.Minor}.{Math.Max(number.Build, 0)}"
            : "1.0.0";
        VersionBadge.Text = "v" + version;
        ShowPage(Page.Home, false);
        Activated += (_, _) =>
        {
            if (page == Page.Library)
                LoadLibrary();
            else if (page == Page.Settings && PageRegular.Visibility == Visibility.Visible)
                RefreshRegularStatus();
        };
        Loaded += (_, _) => { FitToScreen(); ReloadRecent(); };
        ContentRendered += (_, _) => { _ = FindPendingVideo(); if (app.Settings.CheckForUpdates && updateInfo.Length == 0) _ = CheckVersionAsync(true); };
        Closed += (_, _) => ReleaseLibrary();
    }

    private static readonly (TranslationAction Action, string Label, string Hint, int Glyph)[] TranslationActions =
    [
        (TranslationAction.Open, "打开翻译", "输入或粘贴文本，逐条对照多家译文", IconGlyph.Translate),
        (TranslationAction.Selection, "划词翻译", "选中文字后按热键，读出原文再翻", IconGlyph.Selection),
        (TranslationAction.Replace, "替换翻译", "把选中的文字原地换成译文", IconGlyph.Replace)
    ];

    private readonly Dictionary<TranslationAction, TextBlock> translationTileKeys = new();
    private readonly Dictionary<TranslationAction, Button> hotkeyEditors = new();
    private TranslationAction? editingTranslationHotkey;

    private void BuildTranslationActions()
    {
        foreach (var (action, label, hint, glyph) in TranslationActions)
        {
            var key = new TextBlock { FontSize = 10, Foreground = Muted, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
            translationTileKeys[action] = key;
            var content = new StackPanel();
            var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
            DockPanel.SetDock(key, Dock.Right);
            heading.Children.Add(key);
            heading.Children.Add(new TextBlock
            {
                Text = IconGlyph.Text(glyph), FontFamily = Icons, FontSize = 15, Foreground = Accent
            });
            content.Children.Add(heading);
            content.Children.Add(new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeights.SemiBold });
            content.Children.Add(new TextBlock { Text = hint, FontSize = 11, Foreground = Muted, Margin = new Thickness(0, 3, 0, 0) });
            var button = new Button
            {
                Content = content, Height = 104, Margin = new Thickness(0, 0, 12, 10),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Style = (Style)FindResource("Tile"),
                ToolTip = hint
            };
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            button.Click += (_, _) => app.RunTranslation(action, fromDashboard: true);
            TranslationActionHost.Children.Add(button);
        }
    }

    private void InitializeSettings()
    {
        CustomLanguages.Text = TranslationLanguages.CustomText;
        SettingsElement<TextBox>("Glossary").Text = app.Settings.ChineseGlossary;
        TargetLanguagePicker.ItemsSource = TranslationLanguages.Names;
        BindToolbarDrop(ToolbarOrderHost, ToolbarLayout.Area.Main);
        BindToolbarDrop(ToolbarMoreHost, ToolbarLayout.Area.More);
        BindToolbarDrop(ToolbarAddHost, ToolbarLayout.Area.Available);
        foreach (var (action, label, _, _) in TranslationActions)
        {
            var edit = new Button
            {
                Width = 125, Height = 27, Margin = new Thickness(6, 0, 4, 0), Padding = new Thickness(5, 0, 5, 0),
                Style = (Style)FindResource("Ghost")
            };
            hotkeyEditors[action] = edit;
            edit.Click += (_, _) =>
            {
                editingTranslationHotkey = action;
                awaitingKey = false;
                edit.Focus();
                RefreshTranslationHotkeys();
            };
            edit.PreviewKeyDown += (_, e) =>
            {
                if (editingTranslationHotkey != action) return;
                e.Handled = true;
                Key keyPressed = e.Key == Key.System ? e.SystemKey : e.Key;
                if (keyPressed == Key.Escape)
                {
                    editingTranslationHotkey = null;
                    RefreshTranslationHotkeys();
                    return;
                }
                var mods = Keyboard.Modifiers;
                if (keyPressed is < Key.D0 or > Key.F24 || (mods & (ModifierKeys.Control | ModifierKeys.Alt)) == 0
                    || mods.HasFlag(ModifierKeys.Windows))
                {
                    edit.Content = "请使用 Ctrl 或 Alt";
                    return;
                }
                editingTranslationHotkey = null;
                uint flags = ((mods & ModifierKeys.Control) != 0 ? 2u : 0u)
                    | ((mods & ModifierKeys.Alt) != 0 ? 1u : 0u) | ((mods & ModifierKeys.Shift) != 0 ? 4u : 0u);
                Safely(() => app.SetTranslationHotkey(action, new HotkeyBinding(flags, KeyInterop.VirtualKeyFromKey(keyPressed))));
                RefreshTranslationHotkeys();
            };
            edit.LostKeyboardFocus += (_, _) =>
            {
                if (editingTranslationHotkey != action) return;
                editingTranslationHotkey = null;
                RefreshTranslationHotkeys();
            };
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(edit);
            actions.Children.Add(HotkeyButton("默认", () => app.SetTranslationHotkey(action, DesktopSettings.DefaultTranslationHotkey(action))));
            actions.Children.Add(HotkeyButton("清空", () => app.SetTranslationHotkey(action, new HotkeyBinding(0, 0))));
            DockPanel.SetDock(actions, Dock.Right);
            row.Children.Add(actions);
            row.Children.Add(new TextBlock { Text = label, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center });
            TranslationHotkeyHost.Children.Add(row);
        }
    }

    private Button HotkeyButton(string label, Action action)
    {
        var button = new Button
        {
            Content = label, Padding = new Thickness(6, 0, 6, 0), Height = 27,
            Margin = new Thickness(2, 0, 0, 0), Style = (Style)FindResource("Ghost")
        };
        button.Click += (_, _) => { Safely(action); RefreshTranslationHotkeys(); };
        return button;
    }

    private void FinishGuide(object sender, RoutedEventArgs e) => Safely(() =>
    {
        app.UpdateSettings(app.Settings with { GuideCompleted = true }, notifyDashboard: false);
        FirstSteps.IsExpanded = false;
    });

    private void RefreshTranslationHotkeys()
    {
        var conflicts = TranslationActions.Where(x => app.Settings.TranslationHotkey(x.Action).Enabled && !app.TranslationHotkeyReady(x.Action))
            .Select(x => x.Label + " " + app.Settings.TranslationHotkey(x.Action).Label).ToList();
        if (app.Settings.VirtualKey != 0 && !app.HotkeyReady) conflicts.Add("截图 " + app.Settings.Shortcut);
        KeyConflicts.Visibility = conflicts.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        KeyConflicts.Text = $"{conflicts.Count} 个快捷键不可用  ·  点击调整  →";
        KeyConflicts.Foreground = Warn;
        KeyConflicts.ToolTip = string.Join("\n", conflicts);
        foreach (var (action, _, _, _) in TranslationActions)
        {
            var binding = app.Settings.TranslationHotkey(action);
            bool active = app.TranslationHotkeyReady(action);
            translationTileKeys[action].Text = binding.Enabled ? binding.Label + (active ? "" : " ⚠") : "";
            translationTileKeys[action].ToolTip = binding.Enabled && !active ? "热键注册失败，可能已被占用。请在设置 → 常规中更换组合键。" : null;
            if (!hotkeyEditors.TryGetValue(action, out var editor)) continue;
            editor.Content = editingTranslationHotkey == action ? "按下新快捷键…" : binding.Label + (binding.Enabled && !active ? " ⚠" : "");
            editor.ToolTip = binding.Enabled && !active ? "未注册，点击修改或重试" : "点击修改";
        }
    }

    // 高分屏上工作区可能小于窗口，等比缩小以免超出屏幕
    private void FitToScreen()
    {
        var area = SystemParameters.WorkArea;
        double scale = Math.Min(1, Math.Min((area.Width - 32) / Width, (area.Height - 32) / Height));
        if (scale > 0.999)
            return;
        Shell.LayoutTransform = new ScaleTransform(scale, scale);
        Width = Math.Round(Width * scale);
        Height = Math.Round(Height * scale);
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + (area.Height - Height) / 2;
    }

    private bool refreshing;
    internal bool EditingGlobalShortcut => awaitingKey || editingTranslationHotkey != null;

    internal void RefreshStatus()
    {
        if (refreshing)
            return;
        refreshing = true;
        try
        {
            RefreshStatusCore();
        }
        finally
        {
            refreshing = false;
        }
    }

    private void RefreshStatusCore()
    {
        var settings = app.Settings;
        TitleHotkey.Text = settings.VirtualKey == 0 ? "未设置热键" : settings.Shortcut;
        HotkeyDot.Fill = settings.VirtualKey == 0 ? Muted : app.HotkeyReady ? Ready : Warn;
        if (page == Page.Library)
        {
            LoadLibrary();
            return;
        }
        if (page == Page.Settings && hotkeyEditors.Count == 0)
            InitializeSettings();
        RefreshTranslationHotkeys();
        CaptureReady.Text = settings.VirtualKey == 0 ? "未设置热键" : app.HotkeyReady ? "全局可用" : "热键不可用";
        CaptureReady.Foreground = app.HotkeyReady ? Accent : Warn;
        CurrentShortcut.Text = app.HotkeyReady ? settings.Shortcut : "";
        OcrDescription.Text = RemoteServices.OcrName(settings.Ocr);
        HeroShortcut.Text = app.HotkeyReady ? "框选区域，或按空格截取整屏" :
            settings.VirtualKey == 0 ? "从这里或托盘菜单启动" : $"{settings.Shortcut} 暂不可用，请点击下方按钮";
        if (page != Page.Settings) return;
        SyncMedia(settings);
        ShortcutStatus.Text = settings.VirtualKey == 0 ? "截图全局快捷键已清空，只能从主窗口或托盘菜单启动。" :
            app.HotkeyReady ? "在其他应用中也可以直接调用截图。" : "快捷键注册失败，可能已被其他应用占用。";
        KeyEditor.Content = awaitingKey ? "按下组合键 · Esc 取消" : settings.Shortcut + "  ·  更改";
        FolderPath.Text = settings.SaveDirectory;
        SavePathText.Text = Shorten(settings.SaveDirectory);
        StartupDashboard.IsChecked = settings.OpenDashboard;
        SettingsElement<RadioButton>($"Performance{Math.Clamp(settings.PerformanceMode, 0, 2)}").IsChecked = true;
        if (page == Page.Settings && PageRegular.Visibility == Visibility.Visible)
            RefreshRegularStatus();
        SettingsElement<RadioButton>("NavKeys").ToolTip = settings.VirtualKey == 0 ? "未设置" : settings.Shortcut;
        SettingsElement<CheckBox>("AutoOpenQr").IsChecked = settings.AutoOpenQrLinks;
        StyleChip(LayoutOverlay, settings.Layout == TranslateLayout.Overlay);
        StyleChip(LayoutPanels, settings.Layout == TranslateLayout.Panels);
        TargetLanguagePicker.SelectedItem = TranslationLanguages.Normalize(settings.TargetLanguage);
        StyleChip(FormatPng, settings.ImageFormat == "png");
        StyleChip(FormatJpg, settings.ImageFormat == "jpg");
        StyleChip(FormatBmp, settings.ImageFormat == "bmp");
        QualitySlider.Value = settings.ImageQuality;
        QualityValue.Text = settings.ImageQuality.ToString();
        QualitySlider.IsEnabled = settings.ImageFormat != "png";
        QualityLabel.Opacity = settings.ImageFormat == "png" ? .5 : 1;
        KeepClipboardToggle.IsChecked = settings.KeepClipboard;
        if (page == Page.Settings && SettingsElement<Grid>("PageStorage").Visibility == Visibility.Visible)
            ClipCountBadge.Text = ClipboardHistory.Count() + " 张";
        SettingsElement<CheckBox>("SearchIndexToggle").IsChecked = settings.KeepSearchIndex;
        ClipKeepSlider.IsEnabled = settings.KeepClipboard;
        ClipKeepBox.IsEnabled = settings.KeepClipboard;
        SyncClipKeep(settings.ClipboardKeep, save: false);
        if (page == Page.Settings && (PageServices.IsVisible || PageTranslationServices.IsVisible)) RenderProviders();
        if (page == Page.Settings && SettingsElement<Grid>("PagePreferences").Visibility == Visibility.Visible)
            RenderLanguageOptions();
        if (page == Page.Settings && PageTranslationServices.Visibility == Visibility.Visible) RenderTranslationChoices();
        UpdateServiceState(settings);
        if (page == Page.Settings && PageApi.IsVisible) RenderProfiles(settings);
        if (!ApiBaseBox.IsKeyboardFocusWithin)
            ApiBaseBox.Text = settings.ApiBase;
        if (!ApiKeyBox.IsKeyboardFocusWithin)
            ApiKeyBox.Password = settings.ApiKey;
        if (!ChatModelBox.IsKeyboardFocusWithin)
            ChatModelBox.Text = settings.ChatModel;
        if (!VisionModelBox.IsKeyboardFocusWithin)
            VisionModelBox.Text = settings.VisionModel;
        VisionBaseBox.Text = settings.VisionApiBase;
        VisionKeyBox.Password = settings.VisionApiKey;
        if (!ProxyBox.IsKeyboardFocusWithin)
            ProxyBox.Text = settings.ProxyUrl;
        if (ApiStatus.Text.Length == 0)
            ApiStatus.Text = settings.ApiBase.Length == 0
                ? "本机模型填 127.0.0.1 开头的地址即可，不需要 Key；留空就一直用上面的内置方案。"
                : "改完自动保存，点「测试翻译」验证一次。";
        settingsReady = true;
        if (page == Page.Settings && PageToolbar.IsVisible)
            RenderToolbarOrder();
    }

    private void RefreshRegularStatus()
    {
        var login = WindowsStartup.Read();
        LoginStartup.IsEnabled = login.Readable;
        LoginStartup.IsChecked = login.Registered && login.Blocked == false;
        RemoveLogin.Visibility = login.Registered && login.Blocked != false ? Visibility.Visible : Visibility.Collapsed;
        SilentLogin.IsChecked = login.Silent;
        SilentLogin.IsEnabled = login.Registered && login.Blocked == false && !login.NeedsRepair;
        LoginDetail.Text = login.Detail + (login.Registered ? login.Blocked switch
        {
            true => "。Windows 已禁用，请在系统启动设置中启用 kakapia。",
            null => "。请在系统设置中确认启动状态。",
            false => ""
        } : "");
        LoginPath.Text = login.PathText;
        LoginPath.ToolTip = login.PathText;
        LoginPath.Visibility = login.Registered ? Visibility.Visible : Visibility.Collapsed;
        RepairLogin.Visibility = login.NeedsRepair ? Visibility.Visible : Visibility.Collapsed;
        RepairLogin.ToolTip = "改为当前目录，并保留原启动方式：" + AppContext.BaseDirectory;
        SystemLogin.Visibility = login.Blocked != false && login.Readable ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>把「这一项现在能不能用、还缺什么」直接写在选项右边，不用去猜。</summary>
    private void UpdateServiceState(DesktopSettings settings)
    {
        string ocrGap = RemoteServices.OcrRequirement(settings);
        string transGap = RemoteServices.TranslateRequirement(settings);
        OcrCurrent.Text = "当前 · " + RemoteServices.OcrName(settings.Ocr);
        TransCurrent.Text = "当前 · " + RemoteServices.TranslatorName(settings.Translator);

        LayoutNote.Text = settings.Layout == TranslateLayout.Overlay
            ? "按原文字底色重绘，译文贴回原位"
            : "左图右文逐行对照，可点行定位";
        LangHint.Text = TranslationLanguages.NormalizeSource(settings.SourceLanguage) + " → " +
            TranslationLanguages.Normalize(settings.TargetLanguage);

        NavServices.Tag = ocrGap.Length == 0 ? "就绪" : "待补";
        NavTranslationServices.Tag = transGap.Length == 0 ? "就绪" : "待补";
        var ocrStatus = SettingsElement<TextBlock>("OcrStatus");
        ocrStatus.Text = ocrGap.Length == 0 ? "使用示例图片测试当前识别引擎" : $"缺 {ocrGap}";
        ocrStatus.Foreground = ocrGap.Length == 0 ? Muted : Warn;
        NavApi.Tag = settings.ApiBase.Trim().Length == 0
            ? "未填"
            : RemoteServices.IsLocalEndpoint(settings.ApiBase) ? "本机" : "公网";
        ServiceStatus.Text = selfTestText ?? (transGap.Length == 0 ? "默认引擎配置完整" : $"缺 {transGap}");
        ServiceStatus.Foreground = selfTestText != null ? (selfTestOk ? Ready : Warn) : transGap.Length == 0 ? Muted : Warn;
        ServiceStatus.ToolTip = ServiceStatus.Text;
    }

    /// <summary>验证用：在不写入配置的前提下预览某组设置下这一块的样子。</summary>
    internal void PreviewServiceState(DesktopSettings settings)
    {
        renderedKey = "";
        RenderProviders(settings, true);
        UpdateServiceState(settings);
    }

    /// <summary>验证用：把一组实测结果直接点到卡片上（绿点 / 黄点）。</summary>
    internal void PreviewProbe(IReadOnlyDictionary<string, (bool Ok, string Detail)> states)
    {
        probeState.Clear();
        foreach (var pair in states)
            probeState[pair.Key] = pair.Value;
        renderedKey = "";
        BuildProviderCards(TranslateProviderGrid, RemoteServices.Providers(false),
            app.Settings.Translator.ToString(), false);
    }

    // ---------- 服务卡片 ----------

    private string renderedKey = "";

    /// <summary>服务选择变了才重建卡片，避免窗口每次激活都打断正在输入密钥的手。</summary>
    private void RenderProviders(DesktopSettings? preview = null, bool force = false)
    {
        var settings = preview ?? app.Settings;
        string key = $"{settings.Ocr}|{settings.Translator}";
        if (!force && key == renderedKey)
            return;
        renderedKey = key;
        BuildProviderCards(OcrProviderGrid, RemoteServices.Providers(true), settings.Ocr.ToString(), true);
        BuildProviderCards(TranslateProviderGrid, RemoteServices.Providers(false), settings.Translator.ToString(), false);
        BuildProviderFields(settings);
    }

    private void BuildProviderCards(Panel host, IReadOnlyList<ProviderInfo> providers, string selected, bool ocr)
    {
        host.Children.Clear();
        foreach (var provider in providers)
        {
            bool active = provider.Id == selected;
            var accent = new SolidColorBrush((Color)ColorConverter.ConvertFromString(provider.Accent));
            var card = new Border
            {
                Width = 186,
                MinHeight = 62,
                Margin = new Thickness(0, 0, 8, 8),
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(11, 9, 11, 9),
                Cursor = Cursors.Hand,
                Background = active ? Solid(0x1C, 0x20, 0x30) : Solid(0x12, 0x14, 0x1A),
                BorderBrush = active ? accent : Solid(0x22, 0x25, 0x32),
                ToolTip = provider.Name + " · " + provider.Tag + (provider.Fields.Count > 0
                    ? "\n需要填写：" + string.Join("、", provider.Fields.Select(field => field.Label))
                    : "\n不需要密钥")
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var mark = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(Color.FromArgb(0x2E, accent.Color.R, accent.Color.G, accent.Color.B)),
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = provider.Name[..1],
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = accent,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            grid.Children.Add(mark);

            var title = new DockPanel { Margin = new Thickness(9, 0, 0, 0) };
            var tag = new Border
            {
                Background = Solid(0x1A, 0x1D, 0x26),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(5, 1, 5, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = provider.Tag, FontSize = 9, Foreground = active ? accent : Muted
                }
            };
            DockPanel.SetDock(tag, Dock.Right);
            title.Children.Add(tag);
            if (probeState.TryGetValue(provider.Id, out var probe))
            {
                // 实测过之后卡片上直接带点：绿=能用，黄=这次没通（悬停看原因）。
                var stateDot = new Border
                {
                    Width = 7,
                    Height = 7,
                    CornerRadius = new CornerRadius(4),
                    Background = probe.Ok ? Ready : Warn,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0),
                    ToolTip = (probe.Ok ? "实测可用 · " : "实测不可用 · ") + probe.Detail
                };
                DockPanel.SetDock(stateDot, Dock.Right);
                title.Children.Add(stateDot);
                card.ToolTip = provider.Name + " · " + (probe.Ok ? "可用" : "不可用")
                    + "\n" + probe.Detail;
            }
            title.Children.Add(new TextBlock
            {
                Text = provider.Name, FontSize = 11.5, Foreground = active ? Ink : Solid(0xDD, 0xE1, 0xEC),
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(title, 1);
            grid.Children.Add(title);

            var note = new TextBlock
            {
                Text = provider.Description,
                FontSize = 10,
                Foreground = active ? Hint : Solid(0x6C, 0x73, 0x86),
                Margin = new Thickness(9, 5, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(note, 1);
            Grid.SetRow(note, 1);
            grid.Children.Add(note);

            card.Child = grid;
            card.MouseLeftButtonUp += (_, _) => SelectProvider(provider.Id, ocr);
            host.Children.Add(card);
        }
    }

    internal void OpenTranslationSettings()
    {
        SwitchSettingsTab("TranslationServices");
        ShowPage(Page.Settings, false);
    }


    private void RenderTranslationChoices()
    {
        // 正在这个页面里打字（专业方向等）就别重建，否则输入到一半控件被换掉。
        if (TranslationServicesHost.IsKeyboardFocusWithin)
            return;
        var settings = app.Settings;
        var choices = TranslationChoices.Available(settings);
        var ids = TranslationChoices.SelectedIds(settings).ToHashSet(StringComparer.Ordinal);
        TranslationServicesHost.Children.Clear();
        TranslationServicesHost.Children.Add(new TextBlock { Text = "翻译服务分配", FontSize = 12, FontWeight = FontWeights.SemiBold });
        TranslationServicesHost.Children.Add(new TextBlock
        {
            Text = "打开翻译和划词翻译会并行请求勾选的服务；替换翻译用下面单独指定的那一家。",
            Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 8)
        });
        var list = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var choice in choices)
        {
            string missing = RemoteServices.TranslateRequirement(choice.Apply(settings));
            var text = new StackPanel { Margin = new Thickness(6, 0, 0, 0) };
            text.Children.Add(new TextBlock { Text = choice.Name, Foreground = Ink, FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock
            {
                Text = missing.Length == 0 ? "可选用" : "待配置 · " + missing,
                Foreground = missing.Length == 0 ? Ready : Muted, FontSize = 10.5,
                Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis
            });
            var check = new CheckBox
            {
                Content = text, IsChecked = ids.Contains(choice.Id), Foreground = Ink,
                Style = (Style)FindResource("Pick")
            };
            System.Windows.Automation.AutomationProperties.SetName(check, choice.Name);
            var tile = new Border
            {
                Width = 187, Background = Solid(0x17, 0x1A, 0x22), BorderBrush = Solid(0x2C, 0x32, 0x47),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 8, 8), Child = check
            };
            check.Click += (_, _) => Safely(() =>
            {
                var enabled = TranslationChoices.SelectedIds(app.Settings).ToHashSet(StringComparer.Ordinal);
                if (check.IsChecked == true) enabled.Add(choice.Id);
                else enabled.Remove(choice.Id);
                app.UpdateSettings(app.Settings with
                {
                    TextTranslationServices = choices.Where(item => enabled.Contains(item.Id)).Select(item => item.Id).ToList()
                }, notifyDashboard: false);
            });
            list.Children.Add(tile);
        }
        TranslationServicesHost.Children.Add(list);

        void AddSelector(string label, bool replace)
        {
            var picker = ServicePicker();
            picker.ItemsSource = new[] { new TranslationChoice("", "跟随默认翻译引擎", settings.Translator) }.Concat(choices);
            picker.SelectedValuePath = nameof(TranslationChoice.Id);
            picker.SelectedValue = (replace ? settings.ReplaceTranslationService : settings.ScreenTranslationService) ?? "";
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedItem is not TranslationChoice chosen) return;
                Safely(() => app.UpdateSettings(replace
                    ? app.Settings with { ReplaceTranslationService = chosen.Id }
                    : app.Settings with { ScreenTranslationService = chosen.Id }, notifyDashboard: false));
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
            row.Children.Add(new TextBlock { Text = label, Foreground = Muted, Width = 80, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(picker);
            TranslationServicesHost.Children.Add(row);
        }

        AddSelector("替换翻译服务", true);
        var fallback = ServicePicker();
        fallback.ItemsSource = new[] { new TranslationChoice("", "关闭备用服务", settings.Translator) }.Concat(choices);
        fallback.SelectedValuePath = nameof(TranslationChoice.Id);
        fallback.SelectedValue = settings.FallbackService ?? "";
        fallback.SelectionChanged += (_, _) =>
        {
            if (fallback.SelectedItem is TranslationChoice chosen)
                Safely(() => app.UpdateSettings(app.Settings with { FallbackService = chosen.Id }, false));
        };
        var backupRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,7,0,0) };
        backupRow.Children.Add(new TextBlock { Text = "失败时改用", Foreground = Muted, Width = 80, VerticalAlignment = VerticalAlignment.Center });
        backupRow.Children.Add(fallback);
        TranslationServicesHost.Children.Add(backupRow);
        TranslationServicesHost.Children.Add(new TextBlock { Text = "开启后，翻译失败会将原文发送给备用服务重试一次。取消请求不会重试。", TextWrapping = TextWrapping.Wrap, Foreground = Muted, Margin = new Thickness(0,5,0,0) });
    }

    private void RenderLanguageOptions()
    {
        var host = SettingsElement<StackPanel>("LanguageOptions");
        if (host.IsKeyboardFocusWithin || SettingsElement<StackPanel>("SpecializedOptions").IsKeyboardFocusWithin) return;
        host.Children.Clear();
        var settings = app.Settings;
        var source = ServicePicker();
        source.ItemsSource = TranslationLanguages.Sources;
        source.SelectedItem = TranslationLanguages.NormalizeSource(settings.SourceLanguage);
        source.SelectionChanged += (_, _) =>
        {
            if (source.SelectedItem is string language)
                Safely(() => app.UpdateSettings(app.Settings with { SourceLanguage = language }));
        };
        var sourceRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
        sourceRow.Children.Add(new TextBlock { Text = "默认原文语言", Foreground = Muted, Width = 80, VerticalAlignment = VerticalAlignment.Center });
        sourceRow.Children.Add(source);
        host.Children.Add(sourceRow);
        host = SettingsElement<StackPanel>("SpecializedOptions");
        host.Children.Clear();


        // 替换翻译的译文语种：留空就跟着默认译文语种，选了就以它为准。
        const string followDefault = "跟随默认译文语种";
        var replaceLanguage = ServicePicker();
        replaceLanguage.ItemsSource = new[] { followDefault }.Concat(TranslationLanguages.Names).ToArray();
        replaceLanguage.SelectedItem = TranslationLanguages.Names.Contains(settings.ReplaceTargetLanguage)
            ? settings.ReplaceTargetLanguage : followDefault;
        replaceLanguage.SelectionChanged += (_, _) =>
        {
            if (replaceLanguage.SelectedItem is not string language)
                return;
            Safely(() => app.UpdateSettings(app.Settings with
            {
                ReplaceTargetLanguage = language == followDefault ? "" : language
            }, notifyDashboard: false));
        };
        var languageRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
        languageRow.Children.Add(new TextBlock
        {
            Text = "替换译文语种", Foreground = Muted, Width = 80, VerticalAlignment = VerticalAlignment.Center
        });
        languageRow.Children.Add(replaceLanguage);
        host.Children.Add(languageRow);

        // 专业方向：可以自己填。走大模型时拼进提示词，机翻接口没有这个参数。
        var domain = new TextBox
        {
            Text = string.IsNullOrWhiteSpace(settings.TranslationDomain) ? TranslationDomains.General : settings.TranslationDomain,
            Width = 200, MaxLength = 24, Margin = new Thickness(10, 0, 0, 0),
            Style = (Style)FindResource("Field"), ToolTip = "自己填，例如：医疗器械、半导体、专利、游戏本地化"
        };
        void SaveDomain()
        {
            string value = domain.Text.Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (value.Length == 0)
                value = TranslationDomains.General;
            if (value.Length > 24)
                value = value[..24];
            string stored = value == TranslationDomains.General ? "" : value;
            if (stored == app.Settings.TranslationDomain)
                return;
            Safely(() => app.UpdateSettings(app.Settings with { TranslationDomain = stored }, notifyDashboard: false));
        }
        // 输入时防抖保存：LostFocus 在页面重建时不可靠，改用 500ms 定时器。
        var domainTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        domainTimer.Tick += (_, _) => { domainTimer.Stop(); SaveDomain(); };
        domain.TextChanged += (_, _) => { domainTimer.Stop(); domainTimer.Start(); };
        domain.LostKeyboardFocus += (_, _) => { domainTimer.Stop(); SaveDomain(); };
        domain.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            e.Handled = true;
            domainTimer.Stop();
            SaveDomain();
        };

        var domainPresets = new Button
        {
            Content = "常用…", Height = 30, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(6, 0, 0, 0),
            Style = (Style)FindResource("Ghost"), ToolTip = "挑一个常见方向"
        };
        domainPresets.Click += (_, _) =>
        {
            // 菜单每次现建：页面重建后旧菜单的 PlacementTarget 会失效，点了没反应。
            var menu = new ContextMenu
            {
                PlacementTarget = domainPresets, Placement = PlacementMode.Bottom,
                Style = (Style)FindResource("PopupMenu")
            };
            foreach (string preset in TranslationDomains.Names)
            {
                string choice = preset;
                var entry = new MenuItem
                {
                    Header = choice, Style = (Style)FindResource("PopupMenuItem"),
                    Padding = new Thickness(10, 6, 14, 6)
                };
                entry.Click += (_, _) =>
                {
                    domain.Text = choice;
                    domainTimer.Stop();
                    SaveDomain();
                };
                menu.Items.Add(entry);
            }
            menu.IsOpen = true;
        };

        var domainRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
        domainRow.Children.Add(new TextBlock
        {
            Text = "专业方向", Foreground = Muted, Width = 80, VerticalAlignment = VerticalAlignment.Center
        });
        domainRow.Children.Add(domain);
        domainRow.Children.Add(domainPresets);
        domainRow.Children.Add(new TextBlock
        {
            Text = "自己填也行，留空即通用", FontSize = 10.5, Foreground = Solid(0x6C, 0x73, 0x86),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0)
        });
        host.Children.Add(domainRow);
    }

    private ComboBox ServicePicker() => new()
    {
        Width = 246, Height = 30, Margin = new Thickness(10, 0, 0, 0), Foreground = Ink,
        Template = TargetLanguagePicker.Template, ItemContainerStyle = TargetLanguagePicker.ItemContainerStyle
    };

    private void SelectProvider(string id, bool ocr)
    {
        var settings = app.Settings;
        DesktopSettings next;
        if (ocr)
        {
            var choice = Enum.Parse<OcrBackend>(id);
            next = settings with { Ocr = DesktopSettings.AvailableOcr(choice), ChosenOcr = choice };
        }
        else
        {
            var choice = Enum.Parse<TranslateBackend>(id);
            next = settings with { Translator = choice, ChosenTranslator = choice };
        }
        if (next == settings)
            return;
        if (!ocr) selfTestText = null;
        Safely(() => app.UpdateSettings(next));
        RefreshStatus();
        // 卡片可能把配置区顶到屏幕外，点完直接滚到要填的那一格。
        Dispatcher.BeginInvoke(new Action(() => (ocr ? SettingsElement<Border>("OcrConfig") : ProviderConfig).BringIntoView()),
            System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void BuildProviderFields(DesktopSettings settings)
    {
        var ocrFields = SettingsElement<StackPanel>("OcrFields");
        ocrFields.Children.Clear();
        ProviderFields.Children.Clear();
        ProviderConfigTitle.Text = RemoteServices.TranslatorName(settings.Translator);
        ProviderConfigHint.Text = "密钥由当前 Windows 账户加密保存。测试免费服务后，卡片会显示连接结果。";
        AddProviderSection(settings, RemoteServices.Provider(settings.Ocr), "识别", ocrFields);
        AddProviderSection(settings, RemoteServices.Provider(settings.Translator), "翻译", ProviderFields);
    }

    private void AddProviderSection(DesktopSettings settings, ProviderInfo provider, string role, StackPanel host)
    {
        bool first = host.Children.Count == 0;
        if (!first)
            host.Children.Add(new Border
            {
                Height = 1, Background = Solid(0x1D, 0x20, 0x29), Margin = new Thickness(0, 12, 0, 1)
            });
        var head = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, first ? 0 : 7, 0, 0)
        };
        head.Children.Add(new TextBlock
        {
            Text = role, FontSize = 10, Foreground = Solid(0x6C, 0x73, 0x86),
            VerticalAlignment = VerticalAlignment.Center
        });
        head.Children.Add(new TextBlock
        {
            Text = provider.Name, FontSize = 11, Foreground = Solid(0xDD, 0xE1, 0xEC),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0)
        });
        if (provider.Id is nameof(OcrBackend.Vision) or nameof(TranslateBackend.OpenAI))
        {
            // 这两项用的是「自定义 API」那一页的连接，这里只放一个跳转，避免重复填一遍。
            head.Children.Add(new TextBlock
            {
                Text = "用的是「自定义 API」里的接口地址与模型名", FontSize = 10, Foreground = Solid(0x6C, 0x73, 0x86),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0)
            });
            var jump = new Button
            {
                Content = "去填接口 →",
                Style = (Style)FindResource("Ghost"),
                Height = 24,
                FontSize = 10.5,
                Padding = new Thickness(9, 0, 9, 0),
                Margin = new Thickness(10, 0, 0, 0)
            };
            jump.Click += (_, _) => SwitchSettingsTab("Api");
            head.Children.Add(jump);
        }
        else if (provider.Fields.Count == 0)
            head.Children.Add(new TextBlock
            {
                Text = provider.Id == nameof(OcrBackend.WeChat)
                    ? "引擎在程序目录的 wco_data 里，离线直接跑"
                    : "免密钥，选好就能用",
                FontSize = 10, Foreground = Solid(0x5F, 0x8A, 0x6E),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0)
            });
        host.Children.Add(head);

        foreach (var field in provider.Fields)
        {
            var row = new Grid { Margin = new Thickness(0, 7, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock
            {
                Text = field.Label, FontSize = 10.5, Foreground = Solid(0x6C, 0x73, 0x86),
                VerticalAlignment = VerticalAlignment.Center
            });

            var shell = new Border
            {
                Background = Solid(0x0B, 0x0C, 0x10),
                BorderBrush = Solid(0x22, 0x25, 0x32),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(9, 0, 9, 0),
                Height = 30,
                ToolTip = field.Hint
            };
            string key = field.Key;
            if (field.Secret)
            {
                var box = new PasswordBox
                {
                    Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                    Foreground = Ink, FontSize = 11.5, VerticalContentAlignment = VerticalAlignment.Center,
                    PasswordChar = '●', Password = RemoteServices.FieldValue(settings, key)
                };
                box.LostKeyboardFocus += (_, _) => SaveProviderField(key, box.Password);
                box.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Enter)
                        return;
                    SaveProviderField(key, box.Password);
                    Keyboard.ClearFocus();
                    e.Handled = true;
                };
                shell.Child = box;
            }
            else
            {
                var box = new TextBox
                {
                    Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                    Foreground = Ink, FontSize = 11.5, VerticalContentAlignment = VerticalAlignment.Center,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    Text = RemoteServices.FieldValue(settings, key)
                };
                box.LostKeyboardFocus += (_, _) => SaveProviderField(key, box.Text);
                box.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Enter)
                        return;
                    SaveProviderField(key, box.Text);
                    Keyboard.ClearFocus();
                    e.Handled = true;
                };
                shell.Child = box;
            }
            Grid.SetColumn(shell, 1);
            row.Children.Add(shell);
            host.Children.Add(row);
        }
    }

    private void SaveProviderField(string key, string value)
    {
        var next = RemoteServices.WithField(app.Settings, key, value.Trim());
        if (next == app.Settings)
            return;
        Safely(() => app.UpdateSettings(next));
        UpdateServiceState(app.Settings);
    }


    private static string Shorten(string path)
    {
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        return path.StartsWith(documents, StringComparison.OrdinalIgnoreCase)
            ? "图片" + path[documents.Length..]
            : path;
    }

    // ---------- 页面切换 ----------

    internal void Navigate(bool showSettings) => ShowPage(showSettings ? Page.Settings : Page.Home, false);

    internal void ShowLibrary() => ShowPage(Page.Library, false);

    private void GoHome(object sender, RoutedEventArgs e) => ShowPage(Page.Home, true);
    private void GoLibrary(object sender, RoutedEventArgs e) => ShowPage(Page.Library, true);
    private void GoSettings(object sender, RoutedEventArgs e) => ShowPage(Page.Settings, true);

    /// <summary>首页「保存位置 · 修改」直接落到常规子页，不要停在上次看的那一页。</summary>
    private void GoSaveFolder(object sender, RoutedEventArgs e)
    {
        SwitchSettingsTab("Storage");
        ShowPage(Page.Settings, true);
    }

    private void ShowPage(Page target, bool animate)
    {
        if (target == Page.Settings && settingsRoot == null) SwitchSettingsTab(lastSectionId);
        if (page == Page.Library && target != Page.Library) ReleaseLibrary();
        page = target;
        ReloadRecent();
        HomePage.Visibility = target == Page.Home ? Visibility.Visible : Visibility.Collapsed;
        LibraryPage.Visibility = target == Page.Library ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = target == Page.Settings ? Visibility.Visible : Visibility.Collapsed;

        TabHome.Foreground = target == Page.Home ? Ink : Muted;
        TabLibrary.Foreground = target == Page.Library ? Ink : Muted;
        TabSettings.Foreground = target == Page.Settings ? Ink : Muted;

        double offset = (int)target * 92;
        if (animate && TabShift.X != offset)
            TabShift.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(offset, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        else
            TabShift.BeginAnimation(TranslateTransform.XProperty, null);
        TabShift.X = offset;

        ClosePalette();
        RefreshStatus();
    }

    // ---------- 设置子页 ----------

    private bool switchingTabs;
    private Grid? settingsRoot;

    // The template has its own namescope and is created only on the first settings visit.
    private T SettingsElement<T>([System.Runtime.CompilerServices.CallerMemberName] string name = "")
        where T : FrameworkElement => (T)settingsRoot!.FindName(name);

    internal RadioButton NavRegular => SettingsElement<RadioButton>();
    internal RadioButton NavServices => SettingsElement<RadioButton>();
    internal RadioButton NavTranslationServices => SettingsElement<RadioButton>();
    internal RadioButton NavApi => SettingsElement<RadioButton>();
    internal RadioButton NavToolbar => SettingsElement<RadioButton>();
    internal RadioButton NavAbout => SettingsElement<RadioButton>();
    internal ScrollViewer SettingsScroll => SettingsElement<ScrollViewer>();
    internal Grid PageRegular => SettingsElement<Grid>();
    internal Button KeyEditor => SettingsElement<Button>();
    internal TextBlock ShortcutStatus => SettingsElement<TextBlock>();
    internal StackPanel TranslationHotkeyHost => SettingsElement<StackPanel>();
    internal CheckBox StartupDashboard => SettingsElement<CheckBox>();
    internal CheckBox LoginStartup => SettingsElement<CheckBox>();
    private TextBlock LoginDetail => SettingsElement<TextBlock>();
    private TextBlock LoginPath => SettingsElement<TextBlock>();
    private Button RemoveLogin => SettingsElement<Button>();
    private Button RepairLogin => SettingsElement<Button>();
    private Button SystemLogin => SettingsElement<Button>();
    internal CheckBox SilentLogin => SettingsElement<CheckBox>();
    internal RadioButton ThemeDark => SettingsElement<RadioButton>();
    internal RadioButton ThemeLight => SettingsElement<RadioButton>();
    internal TextBlock FolderPath => SettingsElement<TextBlock>();
    internal Button FormatPng => SettingsElement<Button>();
    internal Button FormatJpg => SettingsElement<Button>();
    internal Button FormatBmp => SettingsElement<Button>();
    internal TextBlock QualityValue => SettingsElement<TextBlock>();
    internal TextBlock QualityLabel => SettingsElement<TextBlock>();
    internal Slider QualitySlider => SettingsElement<Slider>();
    internal TextBlock SavePathText => SettingsElement<TextBlock>();
    internal TextBox ProxyBox => SettingsElement<TextBox>();
    internal TextBlock ClipCountBadge => SettingsElement<TextBlock>();
    internal CheckBox KeepClipboardToggle => SettingsElement<CheckBox>();
    internal TextBox ClipKeepBox => SettingsElement<TextBox>();
    internal TextBlock ClipKeepValue => SettingsElement<TextBlock>();
    internal Slider ClipKeepSlider => SettingsElement<Slider>();
    internal Grid PageServices => SettingsElement<Grid>();
    internal TextBlock OcrCurrent => SettingsElement<TextBlock>();
    internal WrapPanel OcrProviderGrid => SettingsElement<WrapPanel>();
    internal TextBlock TransCurrent => SettingsElement<TextBlock>();
    private void SaveGlossary(object sender, RoutedEventArgs e)
    {
        var terms = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var status = SettingsElement<TextBlock>("TermStatus");
        foreach (var row in SettingsElement<TextBox>("Glossary").Text.Split('\n',StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = row.Split('=',2,StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || pair.Any(s => s.Length is 0 or > 120) || !terms.TryAdd(pair[0],pair[1]))
            { status.Text = "请检查格式、长度或重复原文"; return; }
        }
        if (Safely(() => app.UpdateSettings(app.Settings with { ChineseGlossary = string.Join("\n",terms.Select(t => t.Key+"="+t.Value)) })))
            status.Text = $"已保存 {terms.Count} 条";
    }

    private TextBox CustomLanguages => SettingsElement<TextBox>();

    private void SaveLanguages(object sender, RoutedEventArgs e)
    {
        if (!Safely(() => TranslationLanguages.SaveCustom(CustomLanguages.Text, app.Settings))) return;
        refreshing = true;
        try
        {
            TargetLanguagePicker.ItemsSource = TranslationLanguages.Names;
            TargetLanguagePicker.SelectedItem = app.Settings.TargetLanguage;
            CustomLanguages.Text = TranslationLanguages.CustomText;
            RenderLanguageOptions();
            LangHint.Text = "已保存 · 语言列表已更新";
        }
        finally { refreshing = false; }
    }

    internal ComboBox TargetLanguagePicker => SettingsElement<ComboBox>();
    internal TextBlock LangHint => SettingsElement<TextBlock>();
    internal WrapPanel TranslateProviderGrid => SettingsElement<WrapPanel>();
    internal Border ProviderConfig => SettingsElement<Border>();
    internal TextBlock ProviderConfigTitle => SettingsElement<TextBlock>();
    internal TextBlock ProviderConfigHint => SettingsElement<TextBlock>();
    internal StackPanel ProviderFields => SettingsElement<StackPanel>();
    internal Button LayoutOverlay => SettingsElement<Button>();
    internal Button LayoutPanels => SettingsElement<Button>();
    internal TextBlock LayoutNote => SettingsElement<TextBlock>();
    internal TextBlock ServiceStatus => SettingsElement<TextBlock>();
    internal Grid PageApi => SettingsElement<Grid>();
    internal Button ApiTabText => SettingsElement<Button>();
    internal Button ApiTabVision => SettingsElement<Button>();
    internal StackPanel ApiTextPanel => SettingsElement<StackPanel>();
    internal WrapPanel ProfileHost => SettingsElement<WrapPanel>();
    internal TextBox ApiBaseBox => SettingsElement<TextBox>();
    internal PasswordBox ApiKeyBox => SettingsElement<PasswordBox>();
    internal TextBox ChatModelBox => SettingsElement<TextBox>();
    internal StackPanel ApiVisionPanel => SettingsElement<StackPanel>();
    internal WrapPanel VisionProfileHost => SettingsElement<WrapPanel>();
    internal TextBox VisionBaseBox => SettingsElement<TextBox>();
    internal PasswordBox VisionKeyBox => SettingsElement<PasswordBox>();
    internal TextBox VisionModelBox => SettingsElement<TextBox>();
    internal StackPanel ModelPickerPanel => SettingsElement<StackPanel>();
    internal TextBlock ModelPickerHint => SettingsElement<TextBlock>();
    internal WrapPanel ModelPicker => SettingsElement<WrapPanel>();
    internal TextBlock ApiStatus => SettingsElement<TextBlock>();
    internal Grid PageTranslationServices => SettingsElement<Grid>();
    internal StackPanel TranslationServicesHost => SettingsElement<StackPanel>();
    internal StackPanel PageAbout => SettingsElement<StackPanel>();
    internal TextBlock AboutVersion => SettingsElement<TextBlock>();
    internal Grid PageToolbar => SettingsElement<Grid>();
    internal WrapPanel ToolbarOrderHost => SettingsElement<WrapPanel>();
    internal WrapPanel ToolbarMoreHost => SettingsElement<WrapPanel>();
    internal WrapPanel ToolbarAddHost => SettingsElement<WrapPanel>();
    internal TextBlock ToolbarOrderHint => SettingsElement<TextBlock>();

    private void ChangeQrOpen(object sender, RoutedEventArgs e)
    {
        var toggle = (CheckBox)sender;
        if (!Safely(() => app.UpdateSettings(app.Settings with { AutoOpenQrLinks = toggle.IsChecked == true })))
            toggle.IsChecked = app.Settings.AutoOpenQrLinks;
    }

    private void SettingsTabChecked(object sender, RoutedEventArgs e)
    {
        if (switchingTabs || sender is not RadioButton radio || settingsRoot is null)
            return;
        SwitchSettingsTab(radio.Name switch
        {
            "NavQr" => "Qr",
            "NavKeys" => "Keys",
            "NavStorage" => "Storage",
            "NavCapture" => "Capture",
            "NavRecording" => "Recording",
            "NavPreferences" => "Preferences",
            "NavServices" => "Services",
            "NavTranslationServices" => "TranslationServices",
            "NavApi" => "Api",
            "NavToolbar" => "Toolbar",
            "NavAbout" => "About",
            _ => "Regular"
        });
    }

    /// <summary>设置页左列选一项，右侧只显示这一项。</summary>
    internal void SwitchSettingsTab(string tab)
    {
        if (switchingTabs)
            return;
        switchingTabs = true;
        try
        {
            if (settingsRoot == null)
            {
                var template = (DataTemplate)SettingsPage.Resources["SettingsContent"];
                settingsRoot = (Grid)template.LoadContent();
                SettingsPage.Children.Add(settingsRoot);
                AboutVersion.Text = "kakapia " + VersionBadge.Text;
                SyncTheme(Theme.Mode);
            }
            lastSectionId = tab;
            SettingsElement<TextBlock>("SectionHeading").Text = tab switch
            {
                "Capture" => "截图",
                "Recording" => "录屏",
                "Regular" => "常规",
                "Keys" => "快捷键",
                "Storage" => "保存与素材",
                "Toolbar" => "截图工具栏",
                "Qr" => "二维码",
                "Preferences" => "翻译偏好",
                "Services" => "文字识别",
                "TranslationServices" => "翻译服务",
                "Api" => "自定义 API",
                "About" => "关于",
                _ => "常规"
            };
            foreach (var id in new[] { "Qr", "Keys", "Storage", "Preferences", "Recording", "Capture" })
            {
                SettingsElement<RadioButton>("Nav" + id).IsChecked = tab == id;
                SettingsElement<FrameworkElement>("Page" + id).Visibility = tab == id ? Visibility.Visible : Visibility.Collapsed;
            }
            SettingsElement<RadioButton>("Nav"+tab).BringIntoView();
            NavRegular.IsChecked = tab == "Regular";
            NavServices.IsChecked = tab == "Services";
            NavTranslationServices.IsChecked = tab == "TranslationServices";
            NavApi.IsChecked = tab == "Api";
            NavToolbar.IsChecked = tab == "Toolbar";
            NavAbout.IsChecked = tab == "About";
            PageRegular.Visibility = tab == "Regular" ? Visibility.Visible : Visibility.Collapsed;
            PageServices.Visibility = tab == "Services" ? Visibility.Visible : Visibility.Collapsed;
            PageTranslationServices.Visibility = tab == "TranslationServices" ? Visibility.Visible : Visibility.Collapsed;
            PageApi.Visibility = tab == "Api" ? Visibility.Visible : Visibility.Collapsed;
            PageToolbar.Visibility = tab == "Toolbar" ? Visibility.Visible : Visibility.Collapsed;
            PageAbout.Visibility = tab == "About" ? Visibility.Visible : Visibility.Collapsed;
            if (tab == "About") RefreshMaintenance();
            if (page == Page.Settings) RefreshStatus();
            SettingsScroll.ScrollToTop();
        }
        finally
        {
            switchingTabs = false;
        }
    }

    // ---------- 主题 ----------

    private const string SunGlyph = "\uEB30";
    private const string MoonGlyph = "\uEAF8";
    private bool syncingTheme;

    /// <summary>顶栏那个太阳 / 月亮：点一下就在深色和浅色之间翻。</summary>
    private void ToggleTheme(object sender, RoutedEventArgs e) =>
        Safely(() => app.SetTheme(Theme.IsLight ? ThemeKind.Dark : ThemeKind.Light));

    private void PickTheme(object sender, RoutedEventArgs e)
    {
        if (syncingTheme)
            return;
        Safely(() => app.SetTheme(ThemeLight.IsChecked == true ? ThemeKind.Light : ThemeKind.Dark, SettingsElement<RadioButton>("ThemeSystem").IsChecked == true));
        SyncTheme(Theme.Mode);
    }

    internal void SyncTheme(ThemeKind mode)
    {
        bool light = mode == ThemeKind.Light;
        syncingTheme = true;
        try
        {
            if (settingsRoot != null)
            {
                SettingsElement<RadioButton>("ThemeSystem").IsChecked = app.Settings.FollowSystem;
                ThemeDark.IsChecked = !light && !app.Settings.FollowSystem;
                ThemeLight.IsChecked = light && !app.Settings.FollowSystem;
            }
        }
        finally
        {
            syncingTheme = false;
        }
        ThemeGlyph.Text = light ? MoonGlyph : SunGlyph;
        ThemeToggle.ToolTip = light ? "切换到深色" : "切换到浅色";
    }

    // ---------- 工具栏顺序 ----------

    private const string ToolbarDragFormat = "kakapia.ToolbarSlot";

    private void RenderToolbarOrder()
    {
        ToolbarOrderHost.Children.Clear();
        ToolbarAddHost.Children.Clear();
        ToolbarMoreHost.Children.Clear();
        var order = ToolbarLayout.Order;
        var active = order.Where(slot => !ToolbarLayout.IsHidden(slot.Id) && !ToolbarLayout.IsInMore(slot.Id)).ToArray();
        for (int i = 0; i < active.Length; i++)
        {
            var slot = active[i];
            var button = ToolbarTile(slot);
            var menu = new ContextMenu();
            void AddAction(string label, bool enabled, Action action)
            {
                var item = new MenuItem { Header = label, IsEnabled = enabled };
                item.Click += (_, _) => Safely(() =>
                {
                    action();
                    RenderToolbarOrder();
                });
                menu.Items.Add(item);
            }

            int previous = i > 0 ? IndexOfSlot(order, active[i - 1].Id) : -1;
            int next = i < active.Length - 1 ? IndexOfSlot(order, active[i + 1].Id) : -1;
            AddAction("左移", previous >= 0, () => ToolbarLayout.MoveTo(slot.Id, previous));
            AddAction("右移", next >= 0, () => ToolbarLayout.MoveTo(slot.Id, next));
            AddAction("移到更多", slot.Id != "more", () => ToolbarLayout.SetInMore(slot.Id, true));
            AddAction("移除", active.Length > 1 && (slot.Id != "more" || !ToolbarLayout.HasOverflow), () => ToolbarLayout.SetHidden(slot.Id, true));
            button.ContextMenu = menu;
            button.Click += (_, _) =>
            {
                menu.PlacementTarget = button;
                menu.IsOpen = true;
            };
            button.ToolTip = slot.Name + " · 拖动排序，点击或右键编辑";

            BindToolbarDrag(button, slot.Id, ToolbarLayout.Area.Main);
            ToolbarOrderHost.Children.Add(button);
        }

        foreach (var slot in order.Where(slot => ToolbarLayout.IsInMore(slot.Id)))
        {
            var button = ToolbarTile(slot);
            button.ToolTip = "点击移回工具条，或拖动改变位置";
            BindToolbarDrag(button, slot.Id, ToolbarLayout.Area.More);
            button.Click += (_, _) => Safely(() =>
            {
                ToolbarLayout.SetInMore(slot.Id, false);
                RenderToolbarOrder();
            });
            ToolbarMoreHost.Children.Add(button);
        }
        if (ToolbarMoreHost.Children.Count == 0)
            ToolbarMoreHost.Children.Add(new TextBlock { Text = "从上方工具的右键菜单添加", Foreground = Muted, Margin = new Thickness(4) });

        foreach (var slot in order.Where(slot => ToolbarLayout.IsHidden(slot.Id)))
        {
            var button = ToolbarTile(slot);
            button.ToolTip = "添加 " + slot.Name;
            BindToolbarDrag(button, slot.Id, ToolbarLayout.Area.Available);
            button.Click += (_, _) => Safely(() =>
            {
                ToolbarLayout.SetHidden(slot.Id, false);
                RenderToolbarOrder();
            });
            ToolbarAddHost.Children.Add(button);
        }

        if (ToolbarAddHost.Children.Count == 0)
            ToolbarAddHost.Children.Add(new TextBlock { Text = "所有工具均已添加", Foreground = Muted, Margin = new Thickness(4) });
    }

    private void BindToolbarDrag(Button button, string id, ToolbarLayout.Area area)
    {
        Point? start = null;
        button.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(button);
        button.PreviewMouseLeftButtonUp += (_, _) => start = null;
        button.PreviewMouseMove += (_, e) =>
        {
            if (start is not Point origin || e.LeftButton != MouseButtonState.Pressed)
                return;
            var distance = e.GetPosition(button) - origin;
            if (Math.Abs(distance.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(distance.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            start = null;
            button.ReleaseMouseCapture();
            e.Handled = true;
            DragDrop.DoDragDrop(button, new DataObject(ToolbarDragFormat, id), DragDropEffects.Move);
        };

        BindToolbarDrop(button, area, id);
    }

    private void BindToolbarDrop(FrameworkElement target, ToolbarLayout.Area area, string? anchor = null)
    {
        target.AllowDrop = true;
        target.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetData(ToolbarDragFormat) is string id && id != anchor && ToolbarLayout.CanPlace(id, area)
                ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        target.Drop += (_, e) =>
        {
            e.Handled = true;
            if (e.Data.GetData(ToolbarDragFormat) is not string id || id == anchor || !ToolbarLayout.CanPlace(id, area))
                return;
            bool after = anchor == null || e.GetPosition(target).X >= target.ActualWidth / 2;
            Safely(() =>
            {
                ToolbarLayout.Place(id, area, anchor, after);
                RenderToolbarOrder();
            });
        };
    }

    private static int IndexOfSlot(IReadOnlyList<ToolbarLayout.Slot> order, string id) =>
        Enumerable.Range(0, order.Count).First(index => order[index].Id == id);

    private Button ToolbarTile(ToolbarLayout.Slot slot)
    {
        var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(new TextBlock
        {
            Text = slot.Mdl2 ? char.ConvertFromUtf32(slot.Glyph) : IconGlyph.Text(slot.Glyph),
            FontFamily = slot.Mdl2 ? new FontFamily("Segoe MDL2 Assets") : Icons,
            FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center
        });
        content.Children.Add(new TextBlock
        {
            Text = slot.Name, FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0)
        });
        var button = new Button
        {
            Content = content, Width = 54, Height = 47, Padding = new Thickness(2),
            Margin = new Thickness(2), Style = (Style)FindResource("Ghost")
        };
        System.Windows.Automation.AutomationProperties.SetName(button, slot.Name);
        return button;
    }

    private void ResetToolbarOrder(object sender, RoutedEventArgs e)
    {
        ToolbarLayout.Reset();
        RenderToolbarOrder();
        ToolbarOrderHint.Text = "已恢复默认顺序，所有按钮都显示。";
    }

    // ---------- 命令面板 ----------

    private void WindowKeys(object sender, KeyEventArgs e)
    {
        if (awaitingKey || editingTranslationHotkey != null) return;
        if (e.Key == Key.Escape)
        {
            if (PalettePanel.Visibility == Visibility.Visible)
            {
                ClosePalette();
                CommandBox.Clear();
                e.Handled = true;
            }
            return;
        }
        bool inText = Keyboard.FocusedElement is TextBox;
        if (!inText && (e.Key == Key.Oem2 || e.Key == Key.Divide || (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)))
        {
            if (page == Page.Settings) SettingsElement<TextBox>("SettingsFind").Focus();
            else if (page == Page.Library) LibrarySearch.Focus();
            else CommandBox.Focus();
            e.Handled = true;
        }
    }

    private void FilterCommands(object sender, TextChangedEventArgs e)
    {
        string query = CommandBox.Text.Trim();
        CommandHint.Visibility = CommandBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (query.Length == 0)
        {
            ClosePalette();
            return;
        }

        IEnumerable<Command> matches = Commands().Where(item =>
            item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.Group.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.Key.Contains(query, StringComparison.OrdinalIgnoreCase));

        PaletteList.Children.Clear();
        int index = 0;
        foreach (var command in matches.Take(9))
        {
            PaletteList.Children.Add(PaletteRow(command, index++));
        }
        PaletteEmpty.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        PalettePanel.Visibility = Visibility.Visible;
    }

    private Button PaletteRow(Command command, int index)
    {
        var grid = new Grid { Height = 38 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new TextBlock
        {
            Text = IconGlyph.Text(command.Glyph), FontFamily = Icons, FontSize = 14, Foreground = Muted,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left
        };
        grid.Children.Add(icon);

        var label = new TextBlock
        {
            Text = command.Name, FontSize = 12.5, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);

        if (command.Key.Length > 0)
        {
            var cap = new Border
            {
                Background = Solid(0x17, 0x1A, 0x22), BorderBrush = Solid(0x2C, 0x32, 0x47),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = command.Group=="设置" ? "设置" : command.Key, FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    FontSize = 10.5, Foreground = Solid(0xB7, 0xBD, 0xCE)
                }
            };
            Grid.SetColumn(cap, 2);
            grid.Children.Add(cap);
        }

        var button = new Button
        {
            Style = (Style)FindResource("PaletteRow"), Content = grid, Tag = command,
            Margin = new Thickness(0, 1, 0, 1)
        };
        button.Click += (_, _) => Execute(command);
        return button;
    }

    private void PaletteKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (PaletteList.Children.Count > 0 && PaletteList.Children[0] is Button first && first.Tag is Command command)
                Execute(command);
            e.Handled = true;
        }
        else if (e.Key == Key.Down && PaletteList.Children.Count > 0 && PaletteList.Children[0] is Button down)
        {
            down.Focus();
            e.Handled = true;
        }
    }

    private void Execute(Command command)
    {
        ClosePalette();
        CommandBox.Clear();
        Safely(command.Run);
    }

    private void ClosePalette()
    {
        PalettePanel.Visibility = Visibility.Collapsed;
        PaletteList.Children.Clear();
        PaletteEmpty.Visibility = Visibility.Collapsed;
    }

    private IEnumerable<Command> Commands()
    {
        yield return new Command(0xE69C, "区域截图", "截图", "开始截图", () => app.BeginCapture());
        yield return new Command(0xE61A, "长截图", "截图", "滚动拼接", () => app.BeginCapture(CaptureMode.Scroll));
        yield return new Command(0xE7A6, "录屏", "截图", "MP4 / GIF", () => app.BeginCapture(CaptureMode.Recording));
        yield return new Command(0xE9CE, "文字识别", "截图", RemoteServices.OcrName(app.Settings.Ocr), () => app.BeginCapture(CaptureMode.TextRecognition));
        foreach (var (action, label, hint, glyph) in TranslationActions)
            yield return new Command(glyph, label, "翻译", hint, () => app.RunTranslation(action, fromDashboard: true));
        yield return new Command(0xE691, "打开保存目录", "文件", "", () => app.OpenFolder());
        yield return new Command(0xE63B, "素材库", "页面", "", () => ShowPage(Page.Library, true));
        foreach (var item in OptionIndex)
            yield return new Command(0xE695, item.Value.Split(' ')[0], "设置", item.Value, () => OpenSection(item.Key));
        yield return new Command(0xE695, "设置", "页面", "", () => ShowPage(Page.Settings, true));
        yield return new Command(0xE694, "恢复默认快捷键", "设置", "", () =>
            app.UpdateSettings(app.Settings with { Modifiers = 3, VirtualKey = 0x41 }));
    }

    private sealed record Command(int Glyph, string Name, string Group, string Key, Action Run);

    // ---------- 素材 / 统计 ----------

    internal static IEnumerable<FileInfo> Files(string path)
    {
        try
        {
            var folder = new DirectoryInfo(path);
            if (!folder.Exists)
                return [];
            return folder.EnumerateFiles()
                .Where(file => file.Extension.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".mp4" or ".kakapia")
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void ReleaseLibrary()
    {
        libraryLoadVersion++;
        libraryRenderVersion++;
        libraryViewKey = null;
        libraryFiles = [];
        ClearPicked();
        currentFiles = [];
        LibraryGrid.Children.Clear();
        PickCount.Text = "拖动框选";
    }

    private void PreviousLibraryPage(object sender, RoutedEventArgs e)
    {
        libraryPage = Math.Max(0, libraryPage - 1);
        LoadLibrary();
    }

    private void NextLibraryPage(object sender, RoutedEventArgs e)
    {
        libraryPage++;
        LoadLibrary();
    }

    private async void LoadLibrary()
    {
        int version = ++libraryLoadVersion;
        bool temp = libraryScope == LibraryScope.Temp;
        var category = filter;
        var order = librarySort;
        string query = libraryQuery;
        var stars = favoritesMode ? new HashSet<string>(favorites, StringComparer.OrdinalIgnoreCase) : null;
        string scope = $"{temp}|{app.Settings.SaveDirectory}|{category}|{query}|{favoritesMode}";
        if (selectionScope != scope) { ClearPicked(); selectionScope = scope; }
        StyleChip(FavoritesOnly, favoritesMode);
        if (query.Length != 0) LibraryCount.Text = "正在搜索文件名和本地图片文字…";
        else if (libraryViewKey == null) LibraryCount.Text = "正在加载素材…";
        bool descending = libraryDescending;
        string directory = app.Settings.SaveDirectory;
        bool persist = !temp && query.Length != 0 && app.Settings.KeepSearchIndex;
        await Dispatcher.Yield(DispatcherPriority.Background);
        var files = await Task.Run(() =>
        {
            bool Superseded() => version != System.Threading.Volatile.Read(ref libraryLoadVersion);
            if (Superseded()) return Array.Empty<FileInfo>();
            var source = temp ? ClipboardHistory.Files() : Files(directory);
            if (persist) RestoreSearchIndex(directory);
            int generation = System.Threading.Volatile.Read(ref indexGeneration);
            var filtered = source.Where(file => temp || (category switch
            {
                FileFilter.Image => file.Extension.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".kakapia",
                FileFilter.Gif => file.Extension.Equals(".gif", StringComparison.OrdinalIgnoreCase),
                FileFilter.Video => file.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase),
                _ => true
            }));
            if (stars != null) filtered = filtered.Where(f => stars.Contains(f.FullName));
            if (query.Length != 0)
            {
                var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                filtered = filtered.TakeWhile(_ => !Superseded()).Where(file => LibraryMatches(file, terms));
            }
            var ordered = order switch
            {
                LibrarySort.Name => filtered.OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase),
                LibrarySort.Type => filtered.OrderBy(file => file.Extension, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(file => file.LastWriteTime),
                _ => filtered.OrderBy(file => file.LastWriteTime)
            };
            var stable = ordered.ThenBy(file => file.FullName, StringComparer.OrdinalIgnoreCase);
            var sorted = stable.ToArray();
            if (persist && !Superseded()) SaveSearchIndex(directory, source, generation != indexGeneration);
            if (descending) Array.Reverse(sorted);
            return sorted;
        });
        if (version != libraryLoadVersion || page != Page.Library) return;

        currentFiles = files;
        if (selectedPaths.Count != 0)
        {
            selectedPaths.IntersectWith(files.Select(f=>f.FullName));
            CountPicked();
        }
        string sortName = librarySort switch
        {
            LibrarySort.Name => "按名称",
            LibrarySort.Type => "按类型",
            _ => "按时间"
        };
        StyleChip(ScopeSaved, !temp);
        StyleChip(ScopeTemp, temp);
        StyleChip(FilterAll, filter == FileFilter.All);
        StyleChip(FilterImage, filter == FileFilter.Image);
        StyleChip(FilterGif, filter == FileFilter.Gif);
        StyleChip(FilterVideo, filter == FileFilter.Video);
        RenderSort(SortTime, LibrarySort.Time, "时间");
        RenderSort(SortName, LibrarySort.Name, "名称");
        RenderSort(SortType, LibrarySort.Type, "类型");
        // 临时缓存里全是复制的原图，没有录像和 GIF，类型筛选只在「已保存」有意义。
        TypeFilters.Visibility = temp ? Visibility.Collapsed : Visibility.Visible;

        bool keepsHistory = app.Settings.KeepClipboard;
        LibraryCount.Text = temp
            ? files.Length == 0
                ? keepsHistory ? "还没有临时复制的图片" : "临时复制已关闭"
                : $"临时复制 · {files.Length} 张 · {sortName} · {(keepsHistory ? $"保留上限 {app.Settings.ClipboardKeep} 张" : "已停止记录")}"
            : files.Length == 0
                ? "保存目录里还没有素材"
                : $"已保存 · {files.Length} 个素材 · {sortName}";

        if (query.Length != 0) LibraryCount.Text = $"搜索「{query}」 · {files.Length} 个结果";
        int pages = Math.Max(1, (files.Length + LibraryPageSize - 1) / LibraryPageSize);
        libraryPage = Math.Clamp(libraryPage, 0, pages - 1);
        LibraryPager.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
        LibraryPrevious.IsEnabled = libraryPage > 0;
        LibraryNext.IsEnabled = libraryPage + 1 < pages;
        LibraryPageLabel.Text = $"{libraryPage + 1} / {pages}";
        var visible = files.Skip(libraryPage * LibraryPageSize).Take(LibraryPageSize).ToArray();
        var snapshot = visible.Select(file => (file.FullName, FileSize(file), file.LastWriteTimeUtc)).ToArray();
        string viewKey = $"{favoritesMode}|{temp}|{category}|{order}|{descending}|{libraryPage}|{query}";
        if (viewKey == libraryViewKey && libraryFiles.SequenceEqual(snapshot)) return;
        libraryViewKey = viewKey;
        libraryFiles = snapshot;
        int renderVersion = ++libraryRenderVersion;
        LibraryGrid.Children.Clear();
        CountPicked();
        LibraryScroll.ScrollToTop();

        if (files.Length == 0)
        {
            LibraryEmptyTitle.Text = favoritesMode ? "当前范围没有收藏" : query.Length != 0 ? "没有匹配的素材" : temp ? "还没有临时复制的图片" : "这里还没有素材";
            LibraryEmptyHint.Text = favoritesMode ? "右键素材选择收藏，或再次点击收藏显示全部" : query.Length != 0 ? "试试其他关键词，或清除搜索查看全部素材" : temp
                ? keepsHistory ? "截图后按 Enter 或点击「复制」，会在这里保留一份"
                    : "可在「设置 → 保存与素材 → 临时复制」开启磁盘历史"
                : "保存目录中的截图、动图和录像会出现在这里";
            LibraryEmpty.Visibility = Visibility.Visible;
            return;
        }
        LibraryEmpty.Visibility = Visibility.Collapsed;
        string? lastSection=null;
        foreach (var batch in visible.Chunk(6))
        {
            var thumbnails = await Task.Run(() =>
            {
                var images = new ImageBrush?[batch.Length];
                for (int i = 0; i < batch.Length; i++)
                {
                    if (renderVersion != System.Threading.Volatile.Read(ref libraryRenderVersion)) break;
                    images[i] = Preview(batch[i]);
                }
                return images;
            });
            if (renderVersion != libraryRenderVersion || page != Page.Library) return;
            for (int i = 0; i < batch.Length; i++)
            {
                var f=batch[i];
                if(order==LibrarySort.Time)
                {
                    int days=(DateTime.Today-f.LastWriteTime.Date).Days;
                    string label=days switch { 0=>"今天",1=>"昨天",>=2 and <7=>"近七天",_=>f.LastWriteTime.ToString("yyyy 年 M 月") };
                    if(label!=lastSection)
                    {
                        lastSection=label;
                        var heading=new TextBlock { Text=label, FontWeight=FontWeights.SemiBold, Foreground=Muted, Padding=new Thickness(1,5,0,9) };
                        heading.SetBinding(WidthProperty,new System.Windows.Data.Binding("ActualWidth"){Source=LibraryGrid});
                        LibraryGrid.Children.Add(heading);
                    }
                }
                LibraryGrid.Children.Add(Card(f, thumbnails[i], temp));
            }
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (renderVersion != libraryRenderVersion) return;
        }
    }

    private void StyleChip(Button chip, bool active)
    {
        chip.Background = active ? ChipFill : Brushes.Transparent;
        chip.Foreground = active ? Ink : Muted;
    }

    private Button Card(FileInfo file, ImageBrush? thumbnail, bool temp)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(84) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var preview = Thumbnail(file, thumbnail, 150, 84, 9, large: true);
        grid.Children.Add(preview);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(2, 0, 2, 0) };
        text.Children.Add(new TextBlock { Text = file.Name, FontSize = 11, Foreground = Ink, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock
        {
            Text = (temp ? "临时 · " : "") + $"{file.Extension.TrimStart('.').ToUpperInvariant()} · {Size(FileSize(file))}",
            FontSize = 9.5, Foreground = temp ? Solid(0xB0, 0x9A, 0x5F) : Muted, Margin = new Thickness(0, 2, 0, 0)
        });
        Grid.SetRow(text, 1);
        grid.Children.Add(text);

        var button = new Button
        {
            Style = (Style)FindResource("LibraryCard"), Content = grid,
            ToolTip = temp ? file.FullName + "\n临时缓存，超出张数会被清掉" : file.FullName,
            Margin = new Thickness(0, 0, 10, 10)
        };
        button.Click += (_, args) =>
        {
            if (!ReferenceEquals(args.OriginalSource, button)) return;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || selectedPaths.Count != 0 || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                SelectCard(button, !IsPicked(button));
                CountPicked();
                return;
            }
            if (file.Extension.Equals(".kakapia", StringComparison.OrdinalIgnoreCase))
                Safely(() => CaptureWindow.EditImageFile(this, file.FullName));
            else Open(file);
        };
        var check = new CheckBox
        {
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(5), ToolTip = "选择 " + file.Name, Cursor = Cursors.Hand,
            LayoutTransform = new ScaleTransform(1.3,1.3), IsChecked = false
        };
        System.Windows.Automation.AutomationProperties.SetName(check, "选择 " + file.Name);
        check.Click += (_, args) =>
        {
            args.Handled = true;
            SelectCard(button, check.IsChecked == true);
            CountPicked();
        };
        grid.Children.Add(check);
        button.Tag = file;
        AttachLibraryActions(button, preview, file);
        Mark(button, selectedPaths.Contains(file.FullName));
        FitCard(button);
        AddFavorite(button,file);
        if (thumbnail != null && VideoLabels.TryGetValue(thumbnail,out var duration))
            grid.Children.Add(new TextBlock { Text=duration,
                VerticalAlignment=VerticalAlignment.Bottom, HorizontalAlignment=HorizontalAlignment.Right, Background=Brushes.Black, Foreground=Brushes.White, IsHitTestVisible=false });
        string dimensions = thumbnail != null && Dimensions.TryGetValue(thumbnail,out var pixels) ? pixels : "";
        button.ToolTip = $"{file.Name}\n{file.LastWriteTime:yyyy-MM-dd HH:mm} · {dimensions}{Size(FileSize(file))}\n{file.DirectoryName}\n空格预览 · 按住 Alt 拖出文件";
        return button;
    }

    private Border Thumbnail(FileInfo file, ImageBrush? preview, double width, double height, double radius, bool large = false)
    {
        var frame = new Border
        {
            Width = width, Height = height, CornerRadius = new CornerRadius(radius),
            Background = Solid(0x1A, 0x1D, 0x26), VerticalAlignment = VerticalAlignment.Top
        };
        if (preview != null)
        {
            frame.Background = preview;
        }
        else
        {
            frame.Child = new TextBlock
            {
                Text = IconGlyph.Text(file.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ? 0xE7A6 : 0xE61A),
                FontFamily = Icons, FontSize = large ? 20 : 13, Foreground = Muted,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
        }
        return frame;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageBrush,string> Dimensions = new();
    private static ImageBrush? Preview(FileInfo file)
    {
        string extension = file.Extension.ToLowerInvariant();
        if (extension == ".mp4") return VideoCover(file).GetAwaiter().GetResult();
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif"))
            return null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            // StreamSource has no URI cache key. IgnoreImageCache would try to remove a null key.
            using var input = File.OpenRead(file.FullName);
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
            var frame = decoder.Frames[0];
            if (frame.PixelWidth >= frame.PixelHeight) bitmap.DecodePixelWidth = Math.Min(220, frame.PixelWidth);
            else bitmap.DecodePixelHeight = Math.Min(220, frame.PixelHeight);
            input.Position = 0;
            bitmap.StreamSource = input;
            bitmap.EndInit();
            bitmap.Freeze();
            var brush = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top };
            brush.Freeze();
            Dimensions.Add(brush,$"{frame.PixelWidth} × {frame.PixelHeight} · ");
            return brush;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or FileFormatException or UnauthorizedAccessException
            or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            return null;
        }
    }

    private static long FileSize(FileInfo file)
    {
        try { return file.Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static string Size(long bytes) => bytes <= 0 ? "0 KB" : bytes >= 1048576
        ? $"{bytes / 1048576.0:0.0} MB"
        : $"{Math.Max(1, bytes / 1024)} KB";

    private void OpenProjectAddress(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        e.Handled = true;
        Safely(() => Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }));
    }

    private void Open(FileInfo file) => Safely(() => Process.Start(new ProcessStartInfo(file.FullName) { UseShellExecute = true }));

    private void FilterAll_Click(object sender, RoutedEventArgs e) { filter = FileFilter.All; libraryPage = 0; LoadLibrary(); }
    private void FilterImage_Click(object sender, RoutedEventArgs e) { filter = FileFilter.Image; libraryPage = 0; LoadLibrary(); }
    private void FilterGif_Click(object sender, RoutedEventArgs e) { filter = FileFilter.Gif; libraryPage = 0; LoadLibrary(); }
    private void FilterVideo_Click(object sender, RoutedEventArgs e) { filter = FileFilter.Video; libraryPage = 0; LoadLibrary(); }
    private void ScopeSaved_Click(object sender, RoutedEventArgs e) { libraryScope = LibraryScope.Saved; libraryPage = 0; LoadLibrary(); }
    private void ScopeTemp_Click(object sender, RoutedEventArgs e) { libraryScope = LibraryScope.Temp; libraryPage = 0; LoadLibrary(); }
    private void SortTime_Click(object sender, RoutedEventArgs e) => SortLibrary(LibrarySort.Time);
    private void SortName_Click(object sender, RoutedEventArgs e) => SortLibrary(LibrarySort.Name);
    private void SortType_Click(object sender, RoutedEventArgs e) => SortLibrary(LibrarySort.Type);

    private void SortLibrary(LibrarySort sort)
    {
        libraryDescending = sort == librarySort ? !libraryDescending : sort == LibrarySort.Time;
        librarySort = sort;
        libraryPage = 0;
        LoadLibrary();
    }

    private void RenderSort(Button button, LibrarySort sort, string label)
    {
        bool active = librarySort == sort;
        button.Content = label + (active ? libraryDescending ? " ↓" : " ↑" : " ↕");
        button.ToolTip = active
            ? libraryDescending ? "当前倒序，点击切换为正序" : "当前正序，点击切换为倒序"
            : "按" + label + "排序";
        StyleChip(button, active);
    }

    private void OpenClipFolder(object sender, RoutedEventArgs e)
    {
        Safely(() =>
        {
            Directory.CreateDirectory(ClipboardHistory.Root);
            Process.Start(new ProcessStartInfo(ClipboardHistory.Root) { UseShellExecute = true });
        });
    }

    private void ClearClipHistory(object sender, RoutedEventArgs e)
    {
        int removed = ClipboardHistory.Clear();
        ClipCountBadge.Text = "0 张";
        if (page == Page.Library && libraryScope == LibraryScope.Temp)
            LoadLibrary();
        LibraryCount.Text = removed == 0 ? "临时缓存本来就是空的" : $"已清掉 {removed} 张临时图片";
    }

    // ---------- 窗口 ----------

    private void DragWindow(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount > 1 || e.LeftButton != MouseButtonState.Pressed)
            return;
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();

    // ---------- 动作 ----------

    private void StartCapture(object sender, RoutedEventArgs e) => app.BeginCapture();
    private void StartScroll(object sender, RoutedEventArgs e) => app.BeginCapture(CaptureMode.Scroll);
    private void StartVideo(object sender, RoutedEventArgs e) => app.BeginCapture(CaptureMode.Recording);
    private void StartTextRecognition(object sender, RoutedEventArgs e) => app.BeginCapture(CaptureMode.TextRecognition);
    private void OpenFolder(object sender, RoutedEventArgs e) => app.OpenFolder();

    private void BeginKeyEdit(object sender, RoutedEventArgs e)
    {
        awaitingKey = true;
        KeyEditor.Focus();
        RefreshStatus();
    }

    private void ReadShortcut(object sender, KeyEventArgs e)
    {
        if (!awaitingKey)
            return;
        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            awaitingKey = false;
            RefreshStatus();
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift)
            return;
        var flags = Keyboard.Modifiers;
        if ((flags & (ModifierKeys.Control | ModifierKeys.Alt)) == 0 ||
            (flags & ModifierKeys.Windows) != 0 || key is < Key.D0 or > Key.F24)
        {
            ShortcutStatus.Text = "请使用包含 Ctrl 或 Alt 的组合键。";
            return;
        }
        uint mods = ((flags & ModifierKeys.Control) != 0 ? 2u : 0u) | ((flags & ModifierKeys.Alt) != 0 ? 1u : 0u)
            | ((flags & ModifierKeys.Shift) != 0 ? 4u : 0u);
        awaitingKey = false;
        Safely(() => app.UpdateSettings(app.Settings with { Modifiers = mods, VirtualKey = KeyInterop.VirtualKeyFromKey(key) }));
        RefreshStatus();
    }

    private void ResetKey(object sender, RoutedEventArgs e)
    {
        awaitingKey = false;
        Safely(() => app.UpdateSettings(app.Settings with { Modifiers = 3, VirtualKey = 0x41 }));
        RefreshStatus();
    }

    private void ClearKey(object sender, RoutedEventArgs e)
    {
        awaitingKey = false;
        Safely(() => app.UpdateSettings(app.Settings with { Modifiers = 0, VirtualKey = 0 }));
        RefreshStatus();
    }

    private void PickFolder(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Win32.OpenFolderDialog();
        if (Directory.Exists(app.Settings.SaveDirectory))
            picker.InitialDirectory = app.Settings.SaveDirectory;
        if (picker.ShowDialog(this) == true)
            Safely(() => app.UpdateSettings(app.Settings with { SaveDirectory = picker.FolderName, SaveDirectoryChosen = true }));
    }

    private void PerformanceChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag } || !int.TryParse(tag, out int mode)
            || mode == app.Settings.PerformanceMode) return;
        Safely(() => app.UpdateSettings(app.Settings with { PerformanceMode = mode }));
        SettingsElement<RadioButton>($"Performance{Math.Clamp(app.Settings.PerformanceMode, 0, 2)}").IsChecked = true;
    }

    private void ToggleStartup(object sender, RoutedEventArgs e)
    {
        Safely(() => app.UpdateSettings(app.Settings with { OpenDashboard = StartupDashboard.IsChecked == true }));
        RefreshStatus();
    }

    private void RepairLoginClick(object sender, RoutedEventArgs e)
    {
        var login = WindowsStartup.Read();
        if (login.NeedsRepair)
            Safely(() => WindowsStartup.Configure(true, login.Silent));
        RefreshRegularStatus();
    }

    private void SystemLoginClick(object sender, RoutedEventArgs e) =>
        Safely(() => Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true }));
    private void RemoveLoginClick(object sender, RoutedEventArgs e)
    {
        Safely(() => WindowsStartup.Configure(false, true));
        RefreshRegularStatus();
    }

    private void ToggleLoginStartup(object sender, RoutedEventArgs e)
    {
        bool enable = LoginStartup.IsChecked == true;
        bool silent = SilentLogin.IsChecked == true;
        var current = WindowsStartup.Read();
        if (enable && current.Registered && current.Blocked != false)
        {
            RefreshRegularStatus();
            SystemLoginClick(sender, e);
            return;
        }
        bool saved = Safely(() => WindowsStartup.Configure(enable, silent));
        RefreshRegularStatus();
        if (saved && enable && WindowsStartup.Read().Blocked != false) SystemLoginClick(sender, e);
    }

    // ---------- 识别与翻译 ----------

    private void PickLayout(object sender, RoutedEventArgs e)
    {
        var layout = (sender as FrameworkElement)?.Tag as string == "Panels"
            ? TranslateLayout.Panels : TranslateLayout.Overlay;
        Safely(() => app.UpdateSettings(app.Settings with { Layout = layout }));
        RefreshStatus();
    }

    private async void RunSelfTest(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        bool ocr = button.Tag as string == "OCR";
        var status = ocr ? SettingsElement<TextBlock>("OcrStatus") : ServiceStatus;
        var settings = app.Settings;
        button.IsEnabled = false;
        status.Foreground = Muted;
        status.Text = ocr ? "正在识别示例图片…" : "正在测试默认翻译引擎…";
        var timer = Stopwatch.StartNew();
        string result;
        bool ok = true;
        try
        {
            result = ocr
                ? await RemoteServices.CheckOcrAsync(settings, RemoteServices.ProbeImage())
                : await RemoteServices.CheckTranslateAsync(settings);
        }
        catch (Exception ex)
        {
            ok = false;
            result = "测试失败 · " + ex.Message;
        }
        finally { button.IsEnabled = true; }
        if (ocr ? settings.Ocr != app.Settings.Ocr : settings.Translator != app.Settings.Translator) return;
        result = $"{timer.ElapsedMilliseconds} ms · {result}";
        if (!ocr) { selfTestText = result; selfTestOk = ok; }
        status.Foreground = ok ? Ready : Warn;
        status.Text = result.Length <= 130 ? result : result[..130] + "…";
        status.ToolTip = result;
    }

    /// <summary>只测免密钥那几家，结果直接点在卡片上：绿点能用、黄点这次没通。</summary>
    private async void ProbeFreeTranslates(object sender, RoutedEventArgs e)
    {
        SaveApiFields();
        var settings = app.Settings;
        ServiceStatus.Foreground = Muted;
        ServiceStatus.Text = "正在逐家试 hello（最多 15 秒）…";
        ServiceStatus.ToolTip = ServiceStatus.Text;
        var probes = await RemoteServices.CheckFreeTranslatesAsync(settings);
        probeState.Clear();
        foreach (var probe in probes)
            probeState[probe.Backend.ToString()] = (probe.Ok, probe.Detail);
        BuildProviderCards(TranslateProviderGrid, RemoteServices.Providers(false),
            settings.Translator.ToString(), false);

        var usable = probes.Where(item => item.Ok)
            .Select(item => RemoteServices.TranslatorName(item.Backend)).ToList();
        string detail = string.Join("\n", probes.Select(item =>
            $"{RemoteServices.TranslatorName(item.Backend)}　{(item.Ok ? "可用" : "不通")}　{item.Detail}"));
        selfTestText = usable.Count == 0
            ? "免费翻译这次都没通，悬停卡片看原因"
            : "可用：" + string.Join("、", usable);
        selfTestOk = usable.Count > 0;
        ServiceStatus.Foreground = selfTestOk ? Ready : Warn;
        ServiceStatus.Text = selfTestText;
        ServiceStatus.ToolTip = detail;
    }


    // ---------- 自定义 API ----------

    /// <summary>自定义 API 的两个页签：文本 / 视觉，点哪个显示哪个。</summary>
    private void ApiTabClick(object sender, RoutedEventArgs e)
    {
        bool vision = (sender as Button)?.Tag as string == "vision";
        ApiTextPanel.Visibility = vision ? Visibility.Collapsed : Visibility.Visible;
        ApiVisionPanel.Visibility = vision ? Visibility.Visible : Visibility.Collapsed;
        ApiTabText.Style = (Style)FindResource(vision ? "Ghost" : "Primary");
        ApiTabVision.Style = (Style)FindResource(vision ? "Primary" : "Ghost");
    }
    private void ApiFieldChanged(object sender, KeyboardFocusChangedEventArgs e) => SaveApiFields();

    private static List<ApiProfile> ProfilesFrom(DesktopSettings settings) =>
        settings.ApiProfiles is { Count: > 0 } ? [.. settings.ApiProfiles] : DesktopSettings.DefaultProfiles();

    /// <summary>把四个框里当前的内容写回激活方案，切换方案时不会丢。</summary>
    /// <summary>把当前文本框的内容写回各自激活的方案；两栏共用一个方案时以文本那栏为准。</summary>
    private List<ApiProfile> MergeCurrent(List<ApiProfile> profiles, DesktopSettings settings)
    {
        // The form auto-saves on blur. Do not silently attach an existing secret to a new server.
        if (ChangedEndpoint(settings.ApiBase, ApiBaseBox.Text) && ApiKeyBox.Password == settings.ApiKey)
            ApiKeyBox.Clear();
        if (ChangedEndpoint(settings.VisionApiBase, VisionBaseBox.Text) && VisionKeyBox.Password == settings.VisionApiKey)
            VisionKeyBox.Clear();
        int text = profiles.FindIndex(profile => profile.Name == settings.ActiveProfile);
        if (text >= 0)
            profiles[text] = profiles[text] with
            {
                Base = ApiBaseBox.Text.Trim(),
                Key = ApiKeyBox.Password.Trim(),
                ChatModel = ChatModelBox.Text.Trim()
            };
        int vision = profiles.FindIndex(profile => profile.Name == settings.ActiveVisionProfile);
        if (vision >= 0 && vision != text)
            profiles[vision] = profiles[vision] with
            {
                Base = VisionBaseBox.Text.Trim(),
                Key = VisionKeyBox.Password.Trim(),
                VisionModel = VisionModelBox.Text.Trim()
            };
        return profiles;
    }

    internal static bool ChangedEndpoint(string previous, string current) =>
        !string.Equals(previous.Trim().TrimEnd('/'), current.Trim().TrimEnd('/'), StringComparison.Ordinal);

    private void RenderProfiles(DesktopSettings settings)
    {
        var profiles = ProfilesFrom(settings);
        ProfileHost.Children.Clear();
        VisionProfileHost.Children.Clear();

        foreach (var profile in profiles)
            ProfileHost.Children.Add(ProfileChip(profile, profile.Name == settings.ActiveProfile, vision: false));
        ProfileHost.Children.Add(AddProfileChip(vision: false));

        // 视觉那一栏第一个是「沿用文本接口」，其余是各自的方案。
        var follow = new Button
        {
            Content = "沿用文本接口",
            Style = (Style)FindResource(string.IsNullOrWhiteSpace(settings.VisionApiBase) ? "Primary" : "Ghost"),
            Height = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 6, 6),
            ToolTip = "不单独填：视觉识别用上面文本那套接口和密钥"
        };
        follow.Click += (_, _) => ApplyProfile("", vision: true);
        VisionProfileHost.Children.Add(follow);

        foreach (var profile in profiles)
            VisionProfileHost.Children.Add(ProfileChip(profile, profile.Name == settings.ActiveVisionProfile, vision: true));
        VisionProfileHost.Children.Add(AddProfileChip(vision: true));
    }

    private Button ProfileChip(ApiProfile profile, bool active, bool vision)
    {
        var chip = new Button
        {
            Content = profile.Name, Style = (Style)FindResource(active ? "Primary" : "Ghost"),
            Height = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 6, 6),
            Tag = profile.Name,
            ToolTip = (profile.Base.Length > 0
                ? profile.Base
                : "还没填地址，点开后填下面的接口")
                + (vision
                    ? "\n左键把这套配置用到视觉模型，右键改名 / 删除 / 调顺序"
                    : "\n左键切换这套配置，右键改名 / 删除 / 调顺序")
        };
        chip.Click += (_, _) => ApplyProfile(profile.Name, vision);
        chip.MouseRightButtonUp += (_, e) =>
        {
            OpenProfileMenu(chip, profile.Name);
            e.Handled = true;
        };
        return chip;
    }

    private Button AddProfileChip(bool vision)
    {
        var add = new Button
        {
            Content = "＋ 新方案", Style = (Style)FindResource("Ghost"), Height = 28,
            Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 6, 6),
            ToolTip = "再存一套 OpenAI 兼容配置，数量不限"
        };
        add.Click += (_, _) => AddProfile();
        return add;
    }

    private void ApplyProfile(string name, bool vision)
    {
        var settings = app.Settings;
        var profiles = ProfilesFrom(settings);
        profiles = MergeCurrent(profiles, settings);

        DesktopSettings next;
        if (vision)
        {
            var target = profiles.FirstOrDefault(profile => profile.Name == name);
            next = settings with
            {
                ApiProfiles = profiles,
                ActiveVisionProfile = target == null ? "" : name,
                VisionApiBase = target?.Base ?? "",
                VisionApiKey = target?.Key ?? ""
            };
            if (target != null && target.VisionModel.Length > 0)
                next = next with { VisionModel = target.VisionModel };
        }
        else
        {
            var target = profiles.FirstOrDefault(profile => profile.Name == name);
            if (target == null)
                return;
            next = settings with
            {
                ApiProfiles = profiles, ActiveProfile = name,
                ApiBase = target.Base, ApiKey = target.Key, ChatModel = target.ChatModel
            };
            if (target.VisionModel.Length > 0 && settings.VisionModel.Length == 0)
                next = next with { VisionModel = target.VisionModel };
        }

        if (!Safely(() => app.UpdateSettings(next, notifyDashboard: false)))
            return;
        ApplyApiFields(next);
        RenderProfiles(next);
        UpdateServiceState(next);
        ApiStatus.Foreground = Muted;
        ApiStatus.Text = vision
            ? (name.Length == 0 ? "视觉识别已改为沿用文本接口。" : $"视觉模型已切到「{name}」。")
            : $"文本翻译已切到「{name}」。";
        ApiStatus.ToolTip = ApiStatus.Text;
    }

    /// <summary>只回填四个输入框，不做整页刷新——整页刷新会把正在点的按钮重建掉。</summary>
    private void ApplyApiFields(DesktopSettings settings)
    {
        settingsReady = false;
        try
        {
            ApiBaseBox.Text = settings.ApiBase;
            ApiKeyBox.Password = settings.ApiKey;
            ChatModelBox.Text = settings.ChatModel;
            VisionModelBox.Text = settings.VisionModel;
        VisionBaseBox.Text = settings.VisionApiBase;
        VisionKeyBox.Password = settings.VisionApiKey;
            ProxyBox.Text = settings.ProxyUrl;
            ModelPickerPanel.Visibility = Visibility.Collapsed;
        }
        finally
        {
            settingsReady = true;
        }
    }

    private void AddProfile()
    {
        var profiles = ProfilesFrom(app.Settings);
        int index = 1;
        string name;
        do
        {
            name = $"自定义 {index++}";
        }
        while (profiles.Any(profile => profile.Name == name));

        // 先让用户起名，起完立刻出现在上面，避免「点了没反应」。
        string? typed = Prompt("新建方案", "这套配置叫什么名字", name);
        if (typed == null)
            return;
        typed = typed.Trim();
        if (typed.Length > 0 && profiles.All(profile => profile.Name != typed))
            name = typed;

        profiles.Add(new ApiProfile(name));
        var next = app.Settings with
        {
            ApiProfiles = profiles, ActiveProfile = name,
            ApiBase = "", ApiKey = "", ChatModel = "",
            VisionModel = app.Settings.ActiveVisionProfile.Length > 0 ? app.Settings.VisionModel : ""
        };
        if (!Safely(() => app.UpdateSettings(next, notifyDashboard: false)))
            return;
        ApplyApiFields(next);
        RenderProfiles(next);
        UpdateServiceState(next);
        ApiStatus.Foreground = Muted;
        ApiStatus.Text = $"已加「{name}」，在下面填地址、密钥和模型，填完自动存进这套方案。";
        ApiStatus.ToolTip = ApiStatus.Text;
        ApiBaseBox.Focus();
    }

    private void OpenProfileMenu(Button chip, string name)
    {
        var profiles = ProfilesFrom(app.Settings);
        int index = profiles.FindIndex(profile => profile.Name == name);
        if (index < 0)
            return;
        var menu = new ContextMenu { PlacementTarget = chip, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = name, IsEnabled = false });
        menu.Items.Add(new Separator());
        menu.Items.Add(ProfileItem("重命名…", () => RenameProfile(name)));
        menu.Items.Add(ProfileItem("上移", () => MoveProfile(name, -1), index > 0));
        menu.Items.Add(ProfileItem("下移", () => MoveProfile(name, 1), index < profiles.Count - 1));
        menu.Items.Add(ProfileItem("删除这一套", () => DeleteProfile(name), profiles.Count > 1));
        menu.IsOpen = true;
    }

    private MenuItem ProfileItem(string label, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = label, IsEnabled = enabled };
        item.Click += (_, _) => Safely(action);
        return item;
    }

    private void RenameProfile(string name)
    {
        string? typed = Prompt("方案改名", "这套方案叫什么名字", name);
        if (typed == null)
            return;
        typed = typed.Trim();
        var profiles = ProfilesFrom(app.Settings);
        if (typed.Length == 0 || typed == name || profiles.Any(profile => profile.Name == typed))
            return;
        int index = profiles.FindIndex(profile => profile.Name == name);
        if (index < 0)
            return;
        profiles[index] = profiles[index] with { Name = typed };
        var next = TranslationChoices.ChangeProfileReference(app.Settings, name, typed) with
        {
            ApiProfiles = profiles,
            ActiveProfile = app.Settings.ActiveProfile == name ? typed : app.Settings.ActiveProfile,
            ActiveVisionProfile = app.Settings.ActiveVisionProfile == name ? typed : app.Settings.ActiveVisionProfile
        };
        if (!Safely(() => app.UpdateSettings(next, notifyDashboard: false)))
            return;
        RenderProfiles(next);
        UpdateServiceState(next);
    }

    private void MoveProfile(string name, int offset)
    {
        var profiles = ProfilesFrom(app.Settings);
        int index = profiles.FindIndex(profile => profile.Name == name);
        int target = index + offset;
        if (index < 0 || target < 0 || target >= profiles.Count)
            return;
        (profiles[index], profiles[target]) = (profiles[target], profiles[index]);
        var moved = app.Settings with { ApiProfiles = profiles };
        if (!Safely(() => app.UpdateSettings(moved, notifyDashboard: false)))
            return;
        RenderProfiles(moved);
    }

    private void DeleteProfile(string name)
    {
        var profiles = ProfilesFrom(app.Settings);
        if (profiles.Count <= 1 || !profiles.Any(profile => profile.Name == name))
            return;
        bool wasActive = app.Settings.ActiveProfile == name;
        bool wasVision = app.Settings.ActiveVisionProfile == name;
        profiles.RemoveAll(profile => profile.Name == name);
        var first = profiles[0];
        var next = TranslationChoices.ChangeProfileReference(app.Settings, name, null) with
        {
            ApiProfiles = profiles, ActiveProfile = wasActive ? first.Name : app.Settings.ActiveProfile,
            ApiBase = wasActive ? first.Base : app.Settings.ApiBase,
            ApiKey = wasActive ? first.Key : app.Settings.ApiKey,
            ChatModel = wasActive ? first.ChatModel : app.Settings.ChatModel,
            ActiveVisionProfile = wasVision ? "" : app.Settings.ActiveVisionProfile,
            VisionApiBase = wasVision ? "" : app.Settings.VisionApiBase,
            VisionApiKey = wasVision ? "" : app.Settings.VisionApiKey,
            VisionModel = wasVision ? "" : app.Settings.VisionModel
        };
        if (!Safely(() => app.UpdateSettings(next, notifyDashboard: false)))
            return;
        if (wasActive || wasVision)
            ApplyApiFields(next);
        RenderProfiles(next);
        UpdateServiceState(next);
    }

    /// <summary>一个最小输入框，省掉为改名单独做一页。</summary>
    private string? Prompt(string title, string hint, string value)
    {
        var box = new TextBox
        {
            Text = value, Height = 32, Padding = new Thickness(9, 0, 9, 0), FontSize = 12.5,
            Background = Solid(0x0F, 0x11, 0x16), Foreground = Solid(0xDD, 0xE1, 0xEC),
            BorderBrush = Solid(0x22, 0x25, 0x32), BorderThickness = new Thickness(1),
            VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 0, 14)
        };
        var ok = new Button
        {
            Content = "确定", IsDefault = true, Height = 32, Padding = new Thickness(18, 0, 18, 0),
            Style = (Style)FindResource("Primary"), HorizontalAlignment = HorizontalAlignment.Right
        };
        var dialog = new Window
        {
            Owner = this, Title = title, SizeToContent = SizeToContent.Height, Width = 340,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            Background = Solid(0x12, 0x14, 0x1A),
            Content = new StackPanel
            {
                Margin = new Thickness(18),
                Children =
                {
                    new TextBlock { Text = hint, FontSize = 11.5, Foreground = Muted }, box, ok
                }
            }
        };
        ok.Click += (_, _) => dialog.DialogResult = true;
        box.SelectAll();
        box.Focus();
        return dialog.ShowDialog() == true ? box.Text : null;
    }

    private void ApiFieldKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        SaveApiFields();
        Keyboard.ClearFocus();
        e.Handled = true;
    }

    private void SaveApiFields()
    {
        if (!settingsReady)
            return;
        var settings = app.Settings;
        var profiles = MergeCurrent(ProfilesFrom(settings), settings);
        if (profiles.SequenceEqual(settings.ApiProfiles)) profiles = settings.ApiProfiles;
        var next = settings with
        {
            ApiBase = ApiBaseBox.Text.Trim(),
            ApiKey = ApiKeyBox.Password.Trim(),
            ChatModel = ChatModelBox.Text.Trim(),
            VisionModel = VisionModelBox.Text.Trim(),
            VisionApiBase = VisionBaseBox.Text.Trim(),
            VisionApiKey = VisionKeyBox.Password.Trim(),
            ProxyUrl = ProxyBox.Text.Trim(),
            ApiProfiles = profiles
        };
        if (next == app.Settings)
            return;
        selfTestText = null;
        if (!Safely(() => app.UpdateSettings(next, notifyDashboard: false)))
            return;
        ApiStatus.Foreground = Muted;
        bool cleared = settings.ApiKey.Length > 0 && next.ApiKey.Length == 0 && ChangedEndpoint(settings.ApiBase, next.ApiBase)
            || settings.VisionApiKey.Length > 0 && next.VisionApiKey.Length == 0 && ChangedEndpoint(settings.VisionApiBase, next.VisionApiBase);
        ApiStatus.Text = cleared ? "地址已更改，旧密钥已清除。如需密钥，请重新填写。" : "配置已保存在本机。";
        UpdateServiceState(next);
    }

    private void PickFormat(object sender, RoutedEventArgs e)
    {
        string format = DesktopSettings.NormalizeFormat((sender as FrameworkElement)?.Tag as string);
        if (!Safely(() => app.UpdateSettings(app.Settings with { ImageFormat = format }, notifyDashboard: false)))
            return;
        StyleChip(FormatPng, format == "png");
        StyleChip(FormatJpg, format == "jpg");
        StyleChip(FormatBmp, format == "bmp");
        QualitySlider.IsEnabled = format != "png";
        QualityLabel.Opacity = format == "png" ? .5 : 1;
    }

    private void QualityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!settingsReady)
            return;
        int quality = (int)Math.Round(e.NewValue);
        QualityValue.Text = quality.ToString();
        Safely(() => app.UpdateSettings(app.Settings with { ImageQuality = quality }, notifyDashboard: false));
    }

    private void ToggleClipboardHistory(object sender, RoutedEventArgs e)
    {
        if (!settingsReady || refreshing)
            return;
        bool keep = KeepClipboardToggle.IsChecked == true;
        if (!Safely(() => app.UpdateSettings(app.Settings with { KeepClipboard = keep })))
            RefreshStatus();
    }

    private bool syncingClipKeep;

    /// <summary>滑块和输入框共用一套写入逻辑：范围 1–500，改完顺手裁一次历史。</summary>
    private void SyncClipKeep(int keep, bool save)
    {
        keep = Math.Clamp(keep, 1, 500);
        syncingClipKeep = true;
        try
        {
            ClipKeepSlider.Value = keep;
            ClipKeepBox.Text = keep.ToString();
            ClipKeepValue.Text = $"上限 {keep} 张";
        }
        finally { syncingClipKeep = false; }
        if (!save)
            return;
        Safely(() => app.UpdateSettings(app.Settings with { ClipboardKeep = keep }, notifyDashboard: false));
        ClipboardHistory.Trim(keep);
        ClipCountBadge.Text = ClipboardHistory.Count() + " 张";
    }

    private void ClipKeepChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!settingsReady || syncingClipKeep)
            return;
        SyncClipKeep((int)Math.Round(e.NewValue), save: true);
    }

    private void ClipKeepBoxCommit(object sender, RoutedEventArgs e) => CommitClipKeepBox();

    private void ClipKeepBoxKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        CommitClipKeepBox();
        Keyboard.ClearFocus();
    }

    private void CommitClipKeepBox()
    {
        if (!settingsReady || syncingClipKeep)
            return;
        SyncClipKeep(int.TryParse(ClipKeepBox.Text.Trim(), out int value) ? value : app.Settings.ClipboardKeep, save: true);
    }

    private void PickLanguage(object sender, SelectionChangedEventArgs e)
    {
        if (!settingsReady || refreshing || TargetLanguagePicker.SelectedItem is not string language)
            return;
        if (!Safely(() => app.UpdateSettings(app.Settings with { TargetLanguage = language })))
            RefreshStatus();
    }

    private async void TestApi(object sender, RoutedEventArgs e)
    {
        SaveApiFields();
        var settings = app.Settings;
        ApiStatus.Foreground = Muted;
        ApiStatus.Text = string.IsNullOrWhiteSpace(settings.ChatModel)
            ? "先填文本模型，或点「拉取模型」从服务里读。"
            : $"正在用 {settings.ChatModel} 试译 hello…";
        if (string.IsNullOrWhiteSpace(settings.ChatModel))
        {
            ApiStatus.Foreground = Warn;
            return;
        }
        try
        {
            // 这一页测的是「这套自定义接口能不能用」，所以固定走自定义接口，
            // 不受「翻译服务」里当前选中哪家免费服务的影响。
            string sample = await RemoteServices.TranslateAsync(
                settings with { Translator = TranslateBackend.OpenAI }, "hello");
            ApiStatus.Foreground = Ready;
            ApiStatus.Text = $"已连通 · hello → {Short(sample, 24)}";
        }
        catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException)
        {
            ApiStatus.Foreground = Warn;
            ApiStatus.Text = Short(ex.Message, 90);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException)
        {
            ApiStatus.Foreground = Warn;
            ApiStatus.Text = Short("网络不通：" + ex.Message, 90);
        }
        ApiStatus.ToolTip = ApiStatus.Text;
    }

    /// <summary>从服务端读模型名，点一下就填进文本框，避免手写模型名出错。</summary>
    private async void PullModels(object sender, RoutedEventArgs e)
    {
        SaveApiFields();
        var settings = app.Settings;
        ApiStatus.Foreground = Muted;
        ApiStatus.Text = "正在读模型列表…";
        ApiStatus.ToolTip = ApiStatus.Text;
        try
        {
            var models = await RemoteServices.ListModelsAsync(settings);
            if (models.Count == 0)
            {
                ApiStatus.Foreground = Warn;
                ApiStatus.Text = "这个地址没返回模型列表，手填模型名即可。";
                return;
            }
            ShowModelPicker(models);
            ApiStatus.Foreground = Ready;
            ApiStatus.Text = $"读到 {models.Count} 个模型：点名字填「文本模型」，「识图」填「视觉模型」。";
        }
        catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException
            or System.Net.Http.HttpRequestException or JsonException)
        {
            ApiStatus.Foreground = Warn;
            ApiStatus.Text = Short(ex.Message, 90);
        }
        ApiStatus.ToolTip = ApiStatus.Text;
    }

    private void ShowModelPicker(IReadOnlyList<string> models)
    {
        ModelPicker.Children.Clear();
        // 页签决定"点名字"填哪一栏：文本页签填文本模型，视觉页签填视觉模型。
        bool visionTab = ApiVisionPanel.Visibility == Visibility.Visible;
        string here = visionTab ? "视觉模型" : "文本模型";
        ModelPickerHint.Text = $"拉到 {models.Count} 个模型。点哪个就用哪个填「{here}」。";
        var chipStyle = (Style)FindResource("Chip");
        foreach (string model in models)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 8, 8)
            };
            var pick = new Button
            {
                Content = Short(model, 30),
                Style = chipStyle,
                Height = 28,
                Padding = new Thickness(11, 0, 11, 0),
                ToolTip = model
            };
            pick.Click += (_, _) => ApplyModel(model, visionTab);
            row.Children.Add(pick);
            ModelPicker.Children.Add(row);
        }
        ModelPickerPanel.Visibility = Visibility.Visible;
    }

    private void ApplyModel(string model, bool vision)
    {
        if (vision)
            VisionModelBox.Text = model;
        else
            ChatModelBox.Text = model;
        SaveApiFields();
        ApiStatus.Foreground = Ready;
        ApiStatus.Text = (vision ? "视觉模型已填：" : "文本模型已填：") + model;
    }


    private static string Short(string text, int limit)
    {
        string flat = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return flat.Length <= limit ? flat : flat[..limit] + "…";
    }

    /// <summary>
    /// 代码里拼界面时取画刷：走主题色板，深浅切换时这把画刷会自己变色，
    /// 所以现场拼出来的卡片不用重建也不会掉队。
    /// </summary>
    private static SolidColorBrush Solid(byte r, byte g, byte b) => Theme.Brush(r, g, b);

    private bool Safely(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "kakapia");
            return false;
        }
    }
}
