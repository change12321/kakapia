using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Kakapia;

/// <summary>
/// 翻译窗口。版式照着 STranslate 的主窗口做：无标题栏的圆角小窗，顶部一排图标，
/// 中间一块圆角输入卡片，下面语种一行（左原文 / 中间交换 / 右译文），结果按服务一张张卡片。
/// 颜色是 kakapia 的深色系，右上角可以切浅色。
/// 界面的所有状态都放在字段里（原文、语种、结果列表），切主题时整体重建不会丢内容。
/// </summary>
internal sealed class TranslationWindow : Window
{
    private sealed record Palette(
        Color Window, Color Card, Color CardHover, Color Hairline, Color Ink, Color Muted, Color Accent, Color AccentInk);

    private static readonly Palette Dark = new(
        Color.FromRgb(0x15, 0x17, 0x1F), Color.FromRgb(0x1C, 0x1F, 0x2A), Color.FromRgb(0x23, 0x27, 0x35),
        Color.FromRgb(0x2A, 0x30, 0x40), Color.FromRgb(0xED, 0xEF, 0xF5), Color.FromRgb(0x8B, 0x93, 0xA5),
        Color.FromRgb(0x6C, 0x5C, 0xE7), Colors.White);

    private static readonly Palette Light = new(
        Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xF4, 0xF5, 0xF8), Color.FromRgb(0xEB, 0xED, 0xF2),
        Color.FromRgb(0xE2, 0xE5, 0xEB), Color.FromRgb(0x1A, 0x1D, 0x24), Color.FromRgb(0x6B, 0x72, 0x80),
        Color.FromRgb(0x50, 0x45, 0xC8), Colors.White);

    private sealed class ResultState
    {
        internal required TranslationChoice Choice { get; init; }
        internal required string Original { get; init; }
        internal string Text { get; set; } = "";
        internal string Detail { get; set; } = "等待响应…";
        internal string? Back { get; set; }
        internal bool Collapsed { get; set; }
    }

    private sealed class CardRefs
    {
        internal required TextBox Output { get; init; }
        internal required TextBlock Detail { get; init; }
        internal required Border Body { get; init; }
        internal required TextBlock Chevron { get; init; }
        internal TextBox? Back { get; set; }
    }

    private readonly App app;
    private readonly ReadAloud reader;
    private Button? speaking;

    private Button SpeechButton(Func<string> read, bool original)
    {
        var button = new Button
        {
            Content = "朗读", Height = 23, MinWidth = 37, Padding = new Thickness(4, 0, 4, 0),
            Template = FlatTemplate(5), Background = Brushes.Transparent, Foreground = Accent,
            Focusable = false, FontSize = 11.5, Cursor = Cursors.Hand,
            ToolTip = "本机朗读选中文字或" + (original ? "原文" : "译文") + "，再点停止"
        };
        button.Click += (_, _) =>
        {
            bool stop = speaking == button && reader.Active;
            if (speaking != null) speaking.Content = "朗读";
            if (stop) { reader.Stop(); speaking = null; status.Text = "已停止朗读"; return; }
            speaking = button;
            string lang = original ? TranslationLanguages.SourceCode(sourceLang) : TranslationLanguages.Code(targetLang);
            reader.Play(read(), lang, message =>
            {
                status.Text = message;
                button.Content = reader.Active ? "停止" : "朗读";
            });
        };
        return button;
    }
    private readonly List<ResultState> results = new();
    private readonly Dictionary<ResultState, CardRefs> cards = new();
    private Palette palette = Dark;

    private string inputText = "";
    private bool compare;
    private string sourceLang;
    private string targetLang;
    private LanguagePicker? sourcePicker;
    private LanguagePicker? targetPicker;
    private CheckBox? lookupToggle;
    internal void SyncLookup() { if (lookupToggle != null) lookupToggle.IsChecked = app.Settings.WordLookup; }
    private TextBox input = null!;
    private TextBlock? placeholder;
    private StackPanel? resultHost;
    private TextBlock status = null!;
    private Button submit = null!;
    private CancellationTokenSource? pending;
    private SelectedText.Target? originalTarget;
    private string? selectedOriginal;

    internal TranslationWindow(App app, bool forSelection = false)
    {
        this.app = app;
        reader = new ReadAloud(Dispatcher);
        ResultWindows.Configure(this);
        palette = Theme.IsLight ? Light : Dark;
        compare = app.Settings.ParagraphCompare;
        sourceLang = TranslationLanguages.NormalizeSource(app.Settings.SourceLanguage);
        targetLang = TranslationLanguages.Normalize(app.Settings.TargetLanguage);

        Title = "kakapia · 翻译";
        Icon = BitmapFrameForIcon();
        WindowStyle = WindowStyle.None;
        Background = Frozen(palette.Window);
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = 570;
        Height = 554;
        MinWidth = 480;
        MinHeight = 380;
        FontFamily = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI");

        BuildUi();
        if (!forSelection) RenderResults();
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 0, GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(5), UseAeroCaptionButtons = false
        });
        SourceInitialized += (_, _) =>
        {
            if (System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle) is { } hwnd)
                hwnd.CompositionTarget.BackgroundColor = palette.Window;
        };
        Loaded += (_, _) => { if (ShowActivated) input.Focus(); };
        Closed += (_, _) =>
        {
            reader.Stop();
            Cancel();
            pending = null;
            cards.Clear();
            resultHost?.Children.Clear();
            resultHost = null;
            results.Clear();
            Content = null;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (pending != null) Cancel(); else Dismiss();
        };
    }

    /// <summary>工具栏上的「方向 · 计算机」：常用的几个专业方向直接切，不常用的去设置里自己填。</summary>
    private FrameworkElement DomainButton()
    {
        string current = string.IsNullOrWhiteSpace(app.Settings.TranslationDomain)
            ? TranslationDomains.General : app.Settings.TranslationDomain;
        var button = new Button
        {
            Height = 24, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 2, 0),
            Cursor = Cursors.Hand, Template = FlatTemplate(8), Background = Brushes.Transparent,
            Content = new TextBlock { Text = "方向 · " + current, FontSize = 11, Foreground = Muted },
            ToolTip = "翻译专业方向（走大模型时生效，可在设置里自己填）"
        };
        button.Click += (_, _) =>
        {
            var menu = new ContextMenu
            {
                PlacementTarget = button, Placement = PlacementMode.Bottom, Style = MenuStyle
            };
            foreach (string preset in TranslationDomains.Names.Append("自定义…"))
            {
                string choice = preset;
                var entry = new MenuItem
                {
                    Header = choice, IsChecked = choice == current, Style = MenuItemStyle
                };
                entry.Click += (_, _) =>
                {
                    if (choice == "自定义…")
                    {
                        app.ShowTranslationSettings();
                        return;
                    }
                    app.UpdateSettings(app.Settings with
                    {
                        TranslationDomain = choice == TranslationDomains.General ? "" : choice
                    }, notifyDashboard: false);
                    current = choice;
                    button.Content = new TextBlock { Text = "方向 · " + choice, FontSize = 11, Foreground = Muted };
                    status.Text = "翻译方向：" + choice;
                };
                menu.Items.Add(entry);
            }
            menu.IsOpen = true;
        };
        return button;
    }
    // ---------- 状态 ----------

    private bool LightTheme => palette.Window.R > 200;

    private Brush Ink => Frozen(palette.Ink);
    private Brush Muted => Frozen(palette.Muted);
    private Brush Card => Frozen(palette.Card);
    private Brush Line => Frozen(palette.Hairline);
    private Brush Accent => Frozen(palette.Accent);

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void Rebuild()
    {
        inputText = input.Text;
        int start = input.SelectionStart;
        int length = input.SelectionLength;
        string previousStatus = status.Text;
        bool hadInputFocus = input.IsKeyboardFocusWithin;
        cards.Clear();
        BuildUi();
        input.Text = inputText;
        input.Select(start, length);
        if (hadInputFocus) input.Focus();
        UpdatePlaceholder();
        RenderResults();
        status.Text = previousStatus;
    }

    private void ToggleTheme()
    {
        try
        {
            app.SetTheme(LightTheme ? ThemeKind.Dark : ThemeKind.Light);
            status.Text = LightTheme ? "已切换到浅色" : "已切换到深色";
        }
        catch (Exception ex)
        {
            status.Text = ex.Message;
        }
    }

    internal void SyncTheme(ThemeKind mode)
    {
        if (LightTheme != (mode == ThemeKind.Light))
            PreviewTheme(mode == ThemeKind.Light);
    }

    /// <summary>自检用：直接切到指定主题，不走按钮。</summary>
    internal void PreviewTheme(bool light)
    {
        palette = light ? Light : Dark;
        Rebuild();
    }

    // ---------- 界面搭建 ----------

    private void BuildUi()
    {
        Background = Frozen(palette.Window);
        var shell = new Border
        {
            CornerRadius = new CornerRadius(10),
            Background = Frozen(palette.Window),
            BorderBrush = Line,
            BorderThickness = new Thickness(1)
            // 窗口本身就是内容大小，DropShadowEffect 会被窗口边界裁掉，只剩一圈硬黑边，
            // 所以这里不要阴影，靠 1px 描边和底色区分。
        };
        var rows = new Grid();
        rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rows.RowDefinitions.Add(new RowDefinition());
        var titleBar = TopBar();
        rows.Children.Add(titleBar);
        var body = new Border
        {
            Padding = new Thickness(12, 0, 12, 10),
            Child = TranslateBody()
        };
        Grid.SetRow(body, 1);
        rows.Children.Add(body);
        shell.Child = rows;
        Content = shell;

        titleBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not TextBox)
            {
                try { DragMove(); } catch (InvalidOperationException) { }
            }
        };
    }

    private FrameworkElement TopBar()
    {
        var bar = new Grid { Background = Brushes.Transparent, Height = 42, Margin = new Thickness(15, 2, 10, 0) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(Glyph(IconGlyph.Translate, 17, Accent));
        left.Children.Add(new TextBlock
        {
            Text = "翻译", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Ink,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0)
        });
        bar.Children.Add(left);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        tools.Children.Add(CompareButton());
        tools.Children.Add(DomainButton());
        tools.Children.Add(IconButton(0xEB20, "服务设置", app.ShowTranslationSettings));
        tools.Children.Add(IconButton(LightTheme ? 0xEB30 : 0xEAF8, LightTheme ? "切换深色" : "切换浅色", ToggleTheme));
        tools.Children.Add(IconButton(0xEB55, "关闭  Esc", Dismiss));
        Grid.SetColumn(tools, 2);
        bar.Children.Add(tools);
        return bar;
    }

    /// <summary>工具栏上的「对照」：把原文和译文按段落并排显示，方便逐句核对。</summary>
    private FrameworkElement CompareButton()
    {
        var button = new Button
        {
            Height = 24, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 2, 0),
            Cursor = Cursors.Hand, Template = FlatTemplate(8),
            Background = compare ? Frozen(palette.Accent with { A = 0x2A }) : Brushes.Transparent,
            Content = new TextBlock
            {
                Text = "对照", FontSize = 11, Foreground = compare ? Accent : Muted
            },
            ToolTip = "段落对照：原文和译文上下成对显示"
        };
        button.Click += (_, _) =>
        {
            compare = !compare;
            app.UpdateSettings(app.Settings with { ParagraphCompare = compare }, notifyDashboard: false);
            button.Background = compare ? Frozen(palette.Accent with { A = 0x2A }) : Brushes.Transparent;
            ((TextBlock)button.Content).Foreground = compare ? Accent : Muted;
            RenderResults();
        };
        return button;
    }

    /// <summary>按段落切分：空行优先，其次按行。原文与译文各自切，切不齐就退回整段对照。</summary>
    private static List<string> Paragraphs(string text)
    {
        var blocks = new List<string>();
        foreach (string chunk in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = chunk.Trim();
            if (line.Length > 0)
                blocks.Add(line);
        }
        return blocks;
    }

    private FrameworkElement CompareBlock(ResultState state)
    {
        var source = Paragraphs(state.Original);
        var target = Paragraphs(state.Text);
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };

        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        header.Children.Add(new Border
        {
            Width = 6, Height = 6, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center,
            Background = ServiceTint(results.IndexOf(state)), Margin = new Thickness(2, 0, 8, 0)
        });
        header.Children.Add(new TextBlock
        {
            Text = state.Choice.Name, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ink,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = $"{source.Count} 段", FontSize = 10.5, Foreground = Muted,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0)
        });
        panel.Children.Add(header);

        int rows = source.Count == 0 ? Math.Max(1, target.Count) : Math.Max(source.Count, target.Count);
        bool paired = source.Count == target.Count;
        for (int index = 0; index < rows; index++)
        {
            string left = index < source.Count ? source[index] : "";
            string right = index < target.Count ? target[index] : "";
            if (!paired)
            {
                // 段落数对不上时，整段对照一次，别把内容拆散。
                left = state.Original.Trim();
                right = state.Text.Trim();
                index = rows;
            }

            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });

            row.Children.Add(CompareCell(left, Muted, 12.5));
            var rightBox = CompareCell(right, Ink, 13.5);
            Grid.SetColumn(rightBox, 2);
            row.Children.Add(rightBox);
            panel.Children.Add(row);
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        actions.Children.Add(SpeechButton(() => state.Text, false));
        actions.Children.Add(IconButton(0xEA7A, "复制译文", () => Copy(state.Text), 22, 13));
        if (originalTarget is { } target1)
            actions.Children.Add(IconButton(0xEA7C, "插回选区", async () =>
            {
                if (pending != null) return;
                await InsertResult(target1, state, state.Text);
            }, 22, 13));
        panel.Children.Add(actions);
        return panel;
    }

    private FrameworkElement CompareCell(string text, Brush foreground, double size)
    {
        var box = new TextBox
        {
            Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = foreground,
            FontSize = size, Padding = new Thickness(0, 1, 0, 1), MinHeight = 18
        };
        System.Windows.Automation.AutomationProperties.SetName(box, "对照文本");
        return box;
    }

    private FrameworkElement TranslateBody()
    {
        var dock = new DockPanel { LastChildFill = true };
        dock.Children.Add(InputCard());
        DockPanel.SetDock(dock.Children[^1], Dock.Top);
        var tools = InputTools();
        dock.Children.Add(tools);
        DockPanel.SetDock(tools, Dock.Top);
        var languages = LanguageRow();
        dock.Children.Add(languages);
        DockPanel.SetDock(languages, Dock.Top);
        var footer = Footer();
        dock.Children.Add(footer);
        DockPanel.SetDock(footer, Dock.Bottom);
        resultHost = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        dock.Children.Add(new ScrollViewer
        {
            Content = resultHost, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
        });
        return dock;
    }

    private FrameworkElement InputCard()
    {
        input = Editor(() => { }, true, 0);
        WordDictionary.Attach(input, app);
        input.MinHeight = 78;
        input.UndoLimit = 32;
        TextBlock.SetLineHeight(input, 22);
        input.MaxHeight = 168;
        placeholder = new TextBlock
        {
            Foreground = Frozen(palette.Muted with { A = 0x99 }), FontSize = 13, IsHitTestVisible = false,
            Margin = new Thickness(2, 1, 2, 0), TextWrapping = TextWrapping.Wrap,
            Text = "输入或粘贴要翻译的文本\nEnter 翻译 · Shift+Enter 换行 · Ctrl+Enter 强制翻译"
        };
        var stack = new Grid();
        stack.Children.Add(placeholder);
        stack.Children.Add(input);
        input.TextChanged += (_, _) =>
        {
            UpdatePlaceholder();
            if (results.Count != 0 && results[0].Original != input.Text) InvalidateResults();
        };
        var card = new Border
        {
            Child = stack, Background = Card, CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10), BorderBrush = Line, BorderThickness = new Thickness(0),
            Margin = new Thickness(0, 4, 0, 0)
        };
        return card;
    }

    private void UpdatePlaceholder()
    {
        if (placeholder != null)
            placeholder.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private FrameworkElement InputTools()
    {
        var row = new Grid { Margin = new Thickness(2, 6, 2, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(SpeechButton(() => input.SelectionLength > 0 ? input.SelectedText : input.Text, true));
        left.Children.Add(IconButton(0xEA6F, "粘贴", () => ClipboardAction(() =>
        {
            if (Clipboard.ContainsText()) input.Text = input.Text.Length == 0
                ? Clipboard.GetText() : input.Text + Environment.NewLine + Clipboard.GetText();
        })));
        left.Children.Add(IconButton(0xEA7A, "复制原文", () => Copy(input.Text)));
        left.Children.Add(IconButton(0xEB41, "清空", () =>
        {
            Cancel();
            input.Clear();
            results.Clear();
            RenderResults();
            input.Focus();
        }));
        left.Children.Add(IconButton(0xEB55, "取消请求", Cancel));
        var lookup = lookupToggle = new CheckBox
        {
            Content = "划词词典", Style = (Style)Application.Current.Resources["FloatCheck"], IsChecked = app.Settings.WordLookup, Foreground = Ink,
            Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "选中单个英文单词并松开鼠标时，发送该词到有道查询释义。点击英美音标播放发音。"
        };
        lookup.Checked += ToggleLookup;
        lookup.Unchecked += ToggleLookup;
        void ToggleLookup(object sender, RoutedEventArgs e)
        {
            if (!lookup.IsLoaded || lookup.IsChecked == app.Settings.WordLookup) return;
            try { app.UpdateSettings(app.Settings with { WordLookup = lookup.IsChecked == true }, notifyDashboard: false); }
            catch (Exception ex) { lookup.IsChecked = app.Settings.WordLookup; status.Text = ex.Message; }
        }
        lookup.IsVisibleChanged += (_, _) => { if (lookup.IsVisible) lookup.IsChecked = app.Settings.WordLookup; };
        row.Children.Add(left);
        lookup.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(lookup, 1);
        row.Children.Add(lookup);
        return row;
    }

    private FrameworkElement LanguageRow()
    {
        var grid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        sourcePicker = new LanguagePicker(TranslationLanguages.Sources, sourceLang, this);
        sourcePicker.Changed += value => { sourceLang = value; InvalidateResults(); };
        grid.Children.Add(sourcePicker.Host);

        var swap = new Button
        {
            Width = 30, Height = 30, Margin = new Thickness(6, 0, 6, 0), Padding = new Thickness(0),
            Focusable = false, Cursor = Cursors.Hand, Template = FlatTemplate(8),
            Background = Brushes.Transparent, Content = Glyph(0xF1F4, 15, Muted), ToolTip = "交换语种"
        };
        swap.Click += (_, _) => SwapLanguages();
        Grid.SetColumn(swap, 1);
        grid.Children.Add(swap);

        targetPicker = new LanguagePicker(TranslationLanguages.Names, targetLang, this);
        targetPicker.Changed += value => { targetLang = value; InvalidateResults(); };
        Grid.SetColumn(targetPicker.Host, 2);
        grid.Children.Add(targetPicker.Host);
        return grid;
    }

    private void InvalidateResults()
    {
        if (results.Count == 0) return;
        Cancel();
        pending = null;
        submit.IsEnabled = true;
        results.Clear();
        RenderResults();
        status.Text = "原文或语种已变更，按 Enter 重新翻译";
    }

    private void SwapLanguages()
    {
        if (sourceLang == TranslationLanguages.Auto)
        {
            status.Text = "先指定原文语言，才能交换。";
            return;
        }
        bool rerun = results.Count > 0;
        InvalidateResults();
        (sourceLang, targetLang) = (targetLang, sourceLang);
        sourcePicker?.SetValue(sourceLang);
        targetPicker?.SetValue(targetLang);
        if (rerun) _ = SubmitAsync();
    }

    private FrameworkElement Footer()
    {
        var row = new Grid { Margin = new Thickness(2, 8, 2, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        status = new TextBlock
        {
            Text = "Enter 翻译 · Ctrl+Enter 强制翻译 · Esc 取消",
            Foreground = Muted, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        row.Children.Add(status);

        submit = new Button
        {
            Content = "翻译", MinWidth = 84, Height = 30, Padding = new Thickness(16, 0, 16, 0),
            FontSize = 12.5, FontWeight = FontWeights.Medium, Cursor = Cursors.Hand,
            Template = FlatTemplate(8), Background = Accent, Foreground = Frozen(palette.AccentInk)
        };
        submit.Click += async (_, _) => await SubmitAsync();
        Grid.SetColumn(submit, 1);
        row.Children.Add(submit);
        return row;
    }

    private void RenderResults()
    {
        if (resultHost == null) return;
        resultHost.Children.Clear();
        cards.Clear();
        if (results.Count == 0)
        {
            var hint = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 40, 0, 0)
            };
            hint.Children.Add(Glyph(0xEBBE, 26, Frozen(palette.Muted with { A = 0x66 })));
            var text = new TextBlock
            {
                Text = "译文会显示在这里", FontSize = 12, Foreground = Frozen(palette.Muted with { A = 0xB0 }),
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0)
            };
            hint.Children.Add(text);
            hint.Children.Add(new TextBlock
            {
                Text = "多家服务的译文会并排成卡片，可单独复制、重试或回译",
                FontSize = 11, Foreground = Frozen(palette.Muted with { A = 0x80 }),
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0)
            });
            resultHost.Children.Add(hint);
            return;
        }
        foreach (var state in results)
            resultHost.Children.Add(compare && state.Text.Length > 0 ? CompareBlock(state) : ResultCard(state));
    }

    private FrameworkElement ResultCard(ResultState state)
    {
        var header = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dot = new Border
        {
            Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
            Background = ServiceTint(results.IndexOf(state)), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 8, 0)
        };
        header.Children.Add(dot);
        var name = new TextBlock
        {
            Text = state.Choice.Name, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Ink,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(name, 1);
        header.Children.Add(name);

        var detail = new TextBlock
        {
            Text = state.Detail, FontSize = 10.5, Foreground = Muted,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
        };
        Grid.SetColumn(detail, 2);
        header.Children.Add(detail);

        var output = new TextBox
        {
            Text = state.Text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Ink,
            FontSize = 14, Padding = new Thickness(0), MinHeight = 26, MaxHeight = 190,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, CaretBrush = Accent
        };
        output.IsUndoEnabled = false;
        TextBlock.SetLineHeight(output, 22);
        WordDictionary.Attach(output, app);
        System.Windows.Automation.AutomationProperties.SetName(output, "译文 " + state.Choice.Name);

        var body = new Border { Child = output, Visibility = state.Collapsed ? Visibility.Collapsed : Visibility.Visible };
        var chevron = Glyph(state.Collapsed ? 0xEA5F : 0xEA62, 13, Muted);
        var collapse = new Button
        {
            Width = 24, Height = 24, Padding = new Thickness(0), Focusable = false, Cursor = Cursors.Hand,
            Template = FlatTemplate(6), Background = Brushes.Transparent, Content = chevron, ToolTip = "折叠 / 展开"
        };
        Grid.SetColumn(collapse, 3);
        header.Children.Add(collapse);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        actions.Children.Add(SpeechButton(() => output.SelectionLength > 0 ? output.SelectedText : output.Text, false));
        actions.Children.Add(IconButton(0xEA7A, "复制译文", () => Copy(output.Text), 22, 13));
        if (originalTarget is { } target)
            actions.Children.Add(IconButton(0xEA7C, "插回选区", async () =>
            {
                if (pending != null) return;
                await InsertResult(target, state, output.Text);
            }, 22, 13));
        actions.Children.Add(IconButton(0xEB13, "重试", async () =>
        {
            if (pending != null) return;
            await WithSingleRequest(token => TranslateInto(state, token));
            if (results.Contains(state)) status.Text = state.Text.Length > 0 ? "重试成功" : state.Detail;
        }, 22, 13));
        actions.Children.Add(IconButton(0xEB77, "回译", async () =>
        {
            if (pending != null || output.Text.Length == 0) return;
            if (TranslationLanguages.NormalizeSource(sourceLang) == TranslationLanguages.Auto)
            {
                detail.Text = "回译需要指定原文语言";
                return;
            }
            await WithSingleRequest(async token =>
            {
                var settings = state.Choice.ForBackTranslation(app.Settings, sourceLang, targetLang);
                string back = await RemoteServices.TranslateSelectedAsync(settings, output.Text, token);
                token.ThrowIfCancellationRequested();
                state.Back = back;
                state.Collapsed = false;
            });
        }, 22, 13));

        var content = new StackPanel { Margin = new Thickness(12, 10, 12, 10) };
        content.Children.Add(header);
        content.Children.Add(body);
        content.Children.Add(actions);
        if (state.Back is { Length: > 0 } backText)
        {
            content.Children.Add(new Border
            {
                Background = Frozen(palette.CardHover), CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 7, 9, 7),
                Margin = new Thickness(0, 8, 0, 0),
                Child = new TextBlock
                {
                    Text = backText, FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap
                }
            });
        }

        var card = new Border
        {
            Child = content, Background = Card, CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 0, 8), BorderBrush = Line, BorderThickness = new Thickness(0)
        };
        collapse.Click += (_, _) =>
        {
            state.Collapsed = !state.Collapsed;
            body.Visibility = state.Collapsed ? Visibility.Collapsed : Visibility.Visible;
            chevron.Text = IconGlyph.Text(state.Collapsed ? 0xEA5F : 0xEA62);
        };
        cards[state] = new CardRefs { Output = output, Detail = detail, Body = body, Chevron = chevron };
        return card;
    }

    /// <summary>
    /// 自检用：塞几条假结果，只画界面，不发任何网络请求。界面上要能看出多服务卡片的排版。
    /// </summary>
    /// <summary>自检用：切一下段落对照视图并重绘。</summary>
    internal void PreviewCompare()
    {
        compare = !compare;
        RenderResults();
    }

    internal void VerifyResultInvalidation()
    {
        if (results.Count == 0) throw new InvalidOperationException("缺少测试译文");
        var choice = new TranslationChoice("profile:Local", "Local", TranslateBackend.OpenAI,
            new ApiProfile("Local", "https://local.example/v1", ChatModel: "profile-model"));
        var reverse = choice.ForBackTranslation(new DesktopSettings(), "英语", "中文");
        if (reverse.ApiBase != choice.Profile!.Base || reverse.ChatModel != "profile-model" ||
            reverse.SourceLanguage != "中文" || reverse.TargetLanguage != "英语")
            throw new InvalidOperationException("回译服务或语言方向不正确");
        WithSingleRequest(_ => Task.FromException(new InvalidOperationException("fixture error"))).GetAwaiter().GetResult();
        if (pending != null || !submit.IsEnabled || status.Text != "fixture error")
            throw new InvalidOperationException("请求失败后未恢复翻译控件");
        input.Text = "Updated input";
        if (results.Count != 0 || cards.Count != 0)
            throw new InvalidOperationException("修改原文后仍保留旧译文");
    }

    internal void PreviewResults(params (string Text, double Seconds)[] items)
    {
        var choices = TranslationChoices.Available(app.Settings).ToArray();
        if (choices.Length == 0) return;
        results.Clear();
        for (int i = 0; i < items.Length; i++)
        {
            results.Add(new ResultState
            {
                Choice = choices[i % choices.Length],
                Original = "The quick brown fox jumps over the lazy dog.",
                Text = items[i].Text,
                Detail = items[i].Seconds.ToString("0.00") + " 秒"
            });
        }
        inputText = "The quick brown fox jumps over the lazy dog.";
        input.Text = inputText;
        UpdatePlaceholder();
        RenderResults();
    }
    // ---------- 翻译流程 ----------

    private static readonly Dictionary<string, (string Text, long Until)> memo = new();
    private static int revision;
    internal static int MemoCount => memo.Count;
    internal static void ClearMemo() { memo.Clear(); revision++; }

    internal static void ExpireMemo()
    {
        if (memo.Count == 0) return;
        foreach (var item in memo)
            if (item.Value.Until <= Environment.TickCount64) memo.Remove(item.Key);
    }

    private void Dismiss()
    {
        if (pending != null || Topmost || OwnedWindows.Count > 0 || !app.Park(this))
        {
            Close();
            return;
        }
        reader.Stop();
        originalTarget = null;
        selectedOriginal = null;
        inputText = "";
        results.Clear();
        input.IsUndoEnabled = false;
        input.Clear();
        input.IsUndoEnabled = true;
        status.Text = "";
        RenderResults();
    }

    internal void TranslateSelection(string value, SelectedText.Target? target)
    {
        Cancel();
        pending = null;
        submit.IsEnabled = true;
        originalTarget = target;
        selectedOriginal = value;
        input.Text = value;
        _ = SubmitAsync();
    }

    private async Task SubmitAsync()
    {
        if (!submit.IsEnabled) return;
        string text = input.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            status.Text = "请先输入原文。";
            return;
        }
        submit.IsEnabled = false;
        try
        {
            var settings = app.Settings with
            {
                SourceLanguage = TranslationLanguages.NormalizeSource(sourceLang),
                TargetLanguage = TranslationLanguages.Normalize(targetLang)
            };
            if (settings.SourceLanguage != app.Settings.SourceLanguage || settings.TargetLanguage != app.Settings.TargetLanguage)
                app.UpdateSettings(settings);

            var selected = ChosenServices();
            if (selected.Length == 0)
            {
                status.Text = "先到「服务设置」勾选至少一个翻译服务。";
                return;
            }

            results.Clear();
            results.AddRange(selected.Select(choice => new ResultState { Choice = choice, Original = text }));
            RenderResults();
            using var job = new CancellationTokenSource();
            pending = job;
            status.Text = selected.Length == 1 ? "正在翻译…" : $"正在并行请求 {selected.Length} 个服务…";
            try
            {
                // Share only within this submission. No text or credentials outlive the request.
                var backup = TranslationChoices.Available(settings).FirstOrDefault(x => x.Id == settings.FallbackService);
                var shared = backup == null ? null : new Lazy<Task<string>>(() =>
                    RemoteServices.TranslateSelectedAsync(backup.Apply(settings) with { FallbackService = null }, text, job.Token));
                await Task.WhenAll(results.Select(state => TranslateInto(state, job.Token, shared, settings)));
                if (pending == job && compare) RenderResults();
                if (pending == job)
                {
                    int completed = results.Count(state => !string.IsNullOrWhiteSpace(state.Text));
                    status.Text = job.IsCancellationRequested ? "已取消剩余请求"
                        : completed == 0 ? "翻译失败，请检查服务提示"
                        : completed < selected.Length ? $"已完成 {completed}/{selected.Length}，可重试失败的服务"
                        : "翻译完成 · " + DateTime.Now.ToString("HH:mm");
                }
            }
            finally { if (pending == job) pending = null; }
        }
        catch (Exception ex)
        {
            status.Text = ex.Message;
        }
        finally { if (pending == null) submit.IsEnabled = true; }
    }

    private TranslationChoice[] ChosenServices()
    {
        var all = TranslationChoices.Available(app.Settings).ToArray();
        if (all.Length == 0) return [];
        var enabled = TranslationChoices.SelectedIds(app.Settings).ToHashSet(StringComparer.Ordinal);
        return all.Where(item => enabled.Contains(item.Id)).ToArray();
    }

    private async Task TranslateInto(ResultState state, CancellationToken token, Lazy<Task<string>>? shared = null,
        DesktopSettings? snapshot = null)
    {
        var defaults = (snapshot ?? app.Settings) with
        {
            SourceLanguage = TranslationLanguages.NormalizeSource(sourceLang),
            TargetLanguage = TranslationLanguages.Normalize(targetLang)
        };
        var settings = state.Choice.Apply(defaults);
        int generation = revision;
        string? key = null;
        if (snapshot != null && settings.PerformanceMode != 0 && state.Original.Length <= 4096 && app.HostedForReuse)
        {
            var data = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new[] { state.Choice.Id, settings.ApiBase,
                settings.ChatModel, settings.SourceLanguage, settings.TargetLanguage, settings.TranslationDomain, state.Original });
            key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
            if (memo.TryGetValue(key, out var hit) && hit.Until > Environment.TickCount64)
            {
                state.Text = hit.Text;
                state.Detail = "本次会话缓存";
                UpdateCard(state);
                return;
            }
        }
        var watch = Stopwatch.StartNew();
        state.Text = "";
        state.Back = null;
        state.Detail = "正在翻译…";
        UpdateCard(state);
        try
        {
            void Partial(string value) => Dispatcher.InvokeAsync(() =>
            {
                if (!token.IsCancellationRequested && state.Detail == "正在翻译…" && cards.TryGetValue(state, out var view))
                    view.Output.Text = value;
            });
            string? backup = null;
            string translated = shared != null && state.Choice.Id == defaults.FallbackService
                ? await shared.Value
                : await RemoteServices.TranslateSelectedAsync(settings, state.Original, token, name => backup = name, shared, defaults, Partial);
            token.ThrowIfCancellationRequested();
            if (key != null && backup == null && generation == revision && translated.Length <= 8192)
            {
                if (memo.Count >= 32) memo.Remove(memo.Keys.First());
                memo[key] = (translated, Environment.TickCount64 + 120000);
            }
            state.Text = translated;
            state.Detail = (backup == null ? "" : $"备用 · {backup} · ") + $"{watch.Elapsed.TotalSeconds:0.00} 秒";
        }
        catch (Exception ex)
        {
            state.Detail = token.IsCancellationRequested ? "已取消" : Short(ex.Message);
        }
        UpdateCard(state);
    }

    private void UpdateCard(ResultState state)
    {
        if (!cards.TryGetValue(state, out var refs)) return;
        refs.Output.Text = state.Text;
        refs.Detail.Text = state.Detail;
    }

    /// <summary>多服务并排时给每张卡片一个区分色，照 STranslate 每家服务不同色的做法。</summary>
    private Brush ServiceTint(int index) => (index % 4) switch
    {
        1 => Frozen(Color.FromRgb(0x2F, 0x9E, 0x8F)),
        2 => Frozen(Color.FromRgb(0xC9, 0x7A, 0x2E)),
        3 => Frozen(Color.FromRgb(0x4B, 0x7C, 0xD1)),
        _ => Accent
    };
    private static string Short(string text) => text.Length <= 40 ? text : text[..40] + "…";

    private async Task InsertResult(SelectedText.Target target, ResultState state, string translated)
    {
        if (string.IsNullOrWhiteSpace(translated) || state.Original != input.Text) return;
        Hide();
        try
        {
            await Task.Delay(150);
            await SelectedText.PasteAsync(target, selectedOriginal ?? input.Text, translated);
            Close();
        }
        catch (Exception ex)
        {
            Show();
            Activate();
            status.Text = ex.Message;
        }
    }

    private async Task WithSingleRequest(Func<CancellationToken, Task> request)
    {
        using var job = new CancellationTokenSource();
        pending = job;
        submit.IsEnabled = false;
        try
        {
            await request(job.Token);
            if (pending == job)
            {
                RenderResults();
                status.Text = job.IsCancellationRequested ? "已取消请求" : "服务请求完成";
            }
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            if (pending == job) status.Text = "已取消请求";
        }
        catch (Exception ex)
        {
            if (pending == job) status.Text = Short(ex.Message);
        }
        finally
        {
            if (pending == job)
            {
                pending = null;
                submit.IsEnabled = true;
            }
        }
    }

    private void Cancel() => pending?.Cancel();

    private void Copy(string text)
    {
        if (text.Length > 0) ClipboardAction(() => Clipboard.SetText(text));
    }

    private void ClipboardAction(Action operation)
    {
        try { operation(); }
        catch (System.Runtime.InteropServices.ExternalException) { status.Text = "剪贴板正忙，请重试。"; }
    }

    // ---------- 控件工厂 ----------

    private TextBox Editor(Action changed, bool multiline, double height)
    {
        var box = new TextBox
        {
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
            BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Ink,
            CaretBrush = Accent, FontSize = 14, Padding = new Thickness(0)
        };
        if (height > 0) box.Height = height;
        box.TextChanged += (_, _) => changed();
        box.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                await SubmitAsync();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (pending != null) Cancel(); else Dismiss();
            }
        };
        return box;
    }

    private TextBlock Glyph(int code, double size, Brush color) => new()
    {
        Text = IconGlyph.Text(code), FontFamily = Icons, FontSize = size, Foreground = color,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
    };

    private static readonly FontFamily Icons = new(new Uri("pack://application:,,,/"), IconGlyph.Family);

    private Button IconButton(int code, string tip, Action action, int size = 26, double glyph = 15)
    {
        var button = new Button
        {
            Width = size, Height = size, Padding = new Thickness(0), Focusable = false, Cursor = Cursors.Hand,
            Template = FlatTemplate(6), Background = Brushes.Transparent, Content = Glyph(code, glyph, Muted), ToolTip = tip
        };
        button.Click += (_, _) => action();
        return button;
    }

    private static readonly Dictionary<(bool Light, double Radius), ControlTemplate> Templates = new();
    private ControlTemplate FlatTemplate(double radius)
    {
        if (Templates.TryGetValue((LightTheme, radius), out var cached)) return cached;
        var border = new FrameworkElementFactory(typeof(Border));
        border.Name = "Surface";
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, Frozen(palette.CardHover), "Surface"));
        template.Triggers.Add(hover);
        var down = new Trigger { Property = Button.IsPressedProperty, Value = true };
        down.Setters.Add(new Setter(UIElement.OpacityProperty, .75, "Surface"));
        template.Triggers.Add(down);
        var disabled = new Trigger { Property = IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, .45, "Surface"));
        template.Triggers.Add(disabled);
        Templates[(LightTheme, radius)] = template;
        return template;
    }

    /// <summary>STranslate 那种下拉：一颗胶囊按钮 + 弹出的菜单，省得去写 ComboBox 模板。</summary>
    private sealed class LanguagePicker
    {
        private readonly TranslationWindow owner;
        private readonly string[] items;
        private readonly TextBlock label;
        private string value;

        internal event Action<string>? Changed;
        internal FrameworkElement Host { get; }

        internal LanguagePicker(string[] items, string value, TranslationWindow owner)
        {
            this.owner = owner;
            this.items = items;
            this.value = value;
            label = new TextBlock
            {
                Text = value, FontSize = 12.5, Foreground = owner.Ink,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(label);
            var chevron = owner.Glyph(0xEA5F, 12, owner.Muted);
            Grid.SetColumn(chevron, 1);
            grid.Children.Add(chevron);
            var button = new Button
            {
                Content = grid, Height = 32, Padding = new Thickness(10, 0, 8, 0), Cursor = Cursors.Hand,
                Template = owner.FlatTemplate(8), Background = owner.Card, Foreground = owner.Ink,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = "选择语种"
            };
            button.Click += (_, _) => Open(button);
            Host = button;
        }

        internal void SetValue(string next)
        {
            value = next;
            label.Text = next;
        }

        private void Open(FrameworkElement anchor)
        {
            var menu = new ContextMenu
            {
                PlacementTarget = anchor, Placement = PlacementMode.Bottom,
                Style = MenuStyle
            };
            foreach (string item in items[0] == TranslationLanguages.Auto ? TranslationLanguages.Sources : TranslationLanguages.Names)
            {
                var entry = new MenuItem
                {
                    Header = item, IsChecked = item == value,
                    Style = MenuItemStyle
                };
                entry.Click += (_, _) =>
                {
                    SetValue(item);
                    Changed?.Invoke(item);
                };
                menu.Items.Add(entry);
            }
            menu.IsOpen = true;
        }
    }

    private static Style MenuStyle => (Style)Application.Current.Resources["PopupMenu"];
    private static Style MenuItemStyle => (Style)Application.Current.Resources["PopupMenuItem"];
    private static ImageSource? sharedIcon;
    private static ImageSource BitmapFrameForIcon() => sharedIcon ??=
        System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/kakapia.ico"));
}
