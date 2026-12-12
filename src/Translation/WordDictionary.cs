using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Kakapia;

internal static class WordDictionary
{
    internal static (string British, string American, string Definition) Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var word = doc.RootElement.GetProperty("ec").GetProperty("word")[0];
        string Phone(string key) => word.TryGetProperty(key, out var phone) ? phone.GetString() ?? "" : "";
        var lines = word.GetProperty("trs").EnumerateArray()
            .SelectMany(t => t.GetProperty("tr").EnumerateArray())
            .SelectMany(t => t.GetProperty("l").GetProperty("i").EnumerateArray())
            .Select(t => t.GetString()).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().Take(10);
        return (Phone("ukphone"), Phone("usphone"), string.Join("\n", lines));
    }

    internal static void Attach(TextBox box, App app)
    {
        Popup? active = null;
        box.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) =>
        {
            if (!app.Settings.WordLookup) return;
            string word = box.SelectedText.Trim();
            if (!Regex.IsMatch(word, @"^[a-zA-Z][a-zA-Z'-]{0,47}$")) return;
            box.Dispatcher.BeginInvoke(() =>
            {
                if (!box.IsVisible || !app.Settings.WordLookup || box.SelectedText.Trim() != word) return;
                if (active != null) active.IsOpen = false;
                active = Lookup(box, word, app.Settings);
                active.Closed += (sender, _) => { if (sender == active) active = null; };
            });
        }), true);
        box.Unloaded += (_, _) => { if (active != null) active.IsOpen = false; };
    }

    private static Popup Lookup(TextBox box, string word, DesktopSettings settings)
    {
        var pop = new Popup { PlacementTarget = box, Placement = PlacementMode.MousePoint, VerticalOffset = 12,
            StaysOpen = false, AllowsTransparency = true };
        var stack = new StackPanel { Width = 330, UseLayoutRounding = true, SnapsToDevicePixels = true };
        var title = new DockPanel();
        var speech = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(-3, 10, -3, 12) };
        var text = new TextBlock { Text = "正在查询…", TextWrapping = TextWrapping.Wrap, LineHeight = 22,
            FontSize = 14, Foreground = Theme.Named("CaptureInk") };
        var tokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        var token = tokenSource.Token;
        var player = new ReadAloud(box.Dispatcher);
        var audioState = new TextBlock { FontSize = 11, Foreground = Theme.Named("CaptureInk"), TextWrapping = TextWrapping.Wrap };
        Button ActionButton(string label, Action click)
        {
            var button = new Button { Content = label, Cursor = Cursors.Hand, Style = (Style)Application.Current.Resources["FloatGhost"], Background = Theme.Named("FloatBtn"),
                BorderThickness = new Thickness(0), Foreground = Theme.Named("CaptureInk"),
                Padding = new Thickness(7, 5, 7, 5), Margin = new Thickness(3, 0, 3, 0), Focusable = false };
            button.Click += (_, _) => { try { click(); } catch (Exception ex) { text.Text = ex.Message; } };
            return button;
        }
        var close = ActionButton("×", () => pop.IsOpen = false);
        void Plain(Button button)
        {
            button.Style = (Style)Application.Current.Resources["FloatClose"];
            button.Background = Brushes.Transparent;
            button.Height = 27;
            button.FontSize = 17;
            button.Width = 27;
        }
        Plain(close);
        close.ToolTip = "关闭";
        DockPanel.SetDock(close, Dock.Right);
        title.Children.Add(close);
        string file = Path.Combine(UserData.Root, "favorites.txt");
        string[] ReadFavorites() => File.Exists(file) ? File.ReadAllLines(file) : [];
        var star = ActionButton("☆", () => {});
        Plain(star);
        star.ToolTip = "收藏或取消收藏 · " + file;
        try { if (ReadFavorites().Contains(word, StringComparer.OrdinalIgnoreCase)) star.Content = "★"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { star.IsEnabled = false; }
        star.Click += (_, _) =>
        {
            try
            {
                var items = ReadFavorites().ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!items.Add(word)) items.Remove(word);
                Directory.CreateDirectory(UserData.Root);
                File.WriteAllLines(file, items.Order(StringComparer.OrdinalIgnoreCase));
                star.Content = items.Contains(word) ? "★" : "☆";
            }
            catch (Exception ex) { text.Text = ex.Message; }
        };
        DockPanel.SetDock(star, Dock.Right);
        title.Children.Add(star);
        title.Children.Add(new TextBlock { Text = word, FontSize = 20, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme.Named("CaptureInk") });
        stack.Children.Add(title);
        stack.Children.Add(speech);
        stack.Children.Add(new Border { Height = 1, Background = Theme.Named("FloatDivider"), Margin = new Thickness(0,0,0,10) });
        stack.Children.Add(new ScrollViewer { Content = text, MaxHeight = 190, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var more = ActionButton("有道 · 详细释义 ↗", () => Process.Start(new ProcessStartInfo(
            "https://www.youdao.com/result?word=" + Uri.EscapeDataString(word) + "&lang=en") { UseShellExecute = true }));
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        more.Style = (Style)Application.Current.Resources["FloatClose"];
        more.Background = Brushes.Transparent;
        more.Foreground = Theme.Named("CaptureBlue");
        more.Width = 115;
        DockPanel.SetDock(more, Dock.Right);
        footer.Children.Add(more);
        var local = ActionButton("本机朗读", () => Speak(0));
        local.FontSize = 11.5;
        local.Margin = new Thickness(0, 0, 8, 0);
        footer.Children.Add(local);
        audioState.Foreground = Theme.Named("FloatMuted");
        audioState.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(audioState);
        stack.Children.Add(footer);
        pop.Child = new Border { Child = stack, Background = Theme.Named("CapturePaper"), BorderBrush = Theme.Named("CaptureBorder"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14) };
        void Speak(int type) => player.Play(word, "en", message => audioState.Text = message, settings, type);
        var owner = Window.GetWindow(box);
        void Dismiss(object? sender, EventArgs e) => pop.IsOpen = false;
        if (owner != null) owner.Deactivated += Dismiss;
        pop.Closed += (_, _) =>
        {
            if (owner != null) owner.Deactivated -= Dismiss;
            tokenSource.Cancel();
            tokenSource.Dispose();
            player.Stop();
            pop.PlacementTarget = null;
        };
        pop.Opened += async (_, _) =>
        {
            try
            {
                string url = "https://dict.youdao.com/jsonapi?q=" + Uri.EscapeDataString(word)
                    + "&dicts=%7B%22count%22%3A1%2C%22dicts%22%3A%5B%5B%22ec%22%5D%5D%7D";
                var result = Parse(await Cloud.Client(settings).GetStringAsync(url, token));
                if (!pop.IsOpen) return;
                Button Pronunciation(string region, string phone, int type)
                {
                    var button = ActionButton("", () => Speak(type));
                    button.Content = new TextBlock
                    {
                        Text = $"{region}  /{phone}/  ▶", MaxWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis,
                        FontSize = 12.5, FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI")
                    };
                    button.ToolTip = $"{region}式发音  /{phone}/";
                    return button;
                }
                speech.Children.Add(Pronunciation("英", result.British, 1));
                speech.Children.Add(Pronunciation("美", result.American, 2));
                text.Text = result.Definition.Length > 0 ? result.Definition : "暂无中文释义";
            }
            catch (Exception e) { if (pop.IsOpen) text.Text = e is System.Net.Http.HttpRequestException or OperationCanceledException
                ? "查询超时或网络异常，请重试。" : "未查到该词，请查看详细释义。"; }
        };
        pop.IsOpen = true;
        return pop;
    }
}
