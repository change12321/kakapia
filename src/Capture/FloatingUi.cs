using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Kakapia;

internal sealed partial class CaptureWindow
{
    private sealed class FloatCard
    {
        public Window Window = null!;
        public Border Root = null!;
        public Grid Header = null!;
        public StackPanel Body = null!;
        public StackPanel Actions = null!;
        public TextBlock Status = null!;
        public TextBlock Title = null!;
    }

    // 浮窗的颜色跟主题走：深色下压在截图上好看，浅色下不能还挂一块黑板
    private static Brush FloatSurface => Kakapia.Theme.Named("FloatSurface");
    private static Brush FloatBorder => Kakapia.Theme.Named("FloatBorder");
    private static Brush FloatInk => Kakapia.Theme.Named("FloatInk");
    private static Brush FloatMuted => Kakapia.Theme.Named("FloatMuted");
    private static Brush FloatAccent => Kakapia.Theme.Named("FloatAccent");

    private static FloatCard CreateCard(string title, string status = "", bool result = false)
    {
        var card = new FloatCard();
        var heading = new TextBlock
        {
            Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = FloatInk,
            VerticalAlignment = VerticalAlignment.Center
        };
        var dot = new Border
        {
            Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = FloatAccent,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0)
        };
        var close = new Button
        {
            Content = "✕", Width = 24, Height = 24, Style = Theme("FloatClose"),
            HorizontalAlignment = HorizontalAlignment.Right, Focusable = false
        };
        card.Title = heading;
        card.Header = new Grid { Margin = new Thickness(0, 0, 0, 0) };
        card.Header.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left,
            Children = { dot, heading }
        });
        card.Header.Children.Add(close);
        card.Header.Background = Brushes.Transparent;

        card.Status = new TextBlock
        {
            Text = status, FontSize = 11.5, Foreground = FloatMuted, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 9, 0, 0), Visibility = status.Length == 0 ? Visibility.Collapsed : Visibility.Visible
        };
        card.Body = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        card.Actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };

        var stack = new StackPanel();
        stack.Children.Add(card.Header);
        stack.Children.Add(new Border
        {
            Height = 1, Background = Kakapia.Theme.Named("FloatDivider"), Margin = new Thickness(0, 10, 0, 0)
        });
        stack.Children.Add(card.Status);
        stack.Children.Add(card.Body);
        stack.Children.Add(card.Actions);

        card.Root = new Border
        {
            Child = stack, CornerRadius = new CornerRadius(16),
            Background = Kakapia.Theme.Gradient("FloatBackdrop"),
            BorderBrush = FloatBorder, BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 14, 18, 16)
            // 卡片窗口按内容自适应大小，阴影会被窗口边界裁成硬黑边，所以只留描边。
        };
        card.Window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = !result, Background = result ? FloatSurface : Brushes.Transparent,
            Title = title, ShowInTaskbar = result, Topmost = !result, ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight, Content = card.Root
        };
        if (result)
        {
            ResultWindows.Configure(card.Window);
            card.Window.Closed += (_, _) =>
            {
                card.Window.Content = null;
                card.Body.Children.Clear();
                card.Actions.Children.Clear();
            };
        }
        card.Header.MouseLeftButtonDown += (_, e) =>
        {
            if (Inside(e.OriginalSource as DependencyObject, close))
                return;
            try { card.Window.DragMove(); }
            catch (InvalidOperationException) { }
        };
        card.Header.Cursor = Cursors.SizeAll;
        close.Click += (_, _) => card.Window.Close();
        card.Window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                card.Window.Close();
                e.Handled = true;
            }
        };
        card.Window.Loaded += (_, _) => { if (card.Window.ShowActivated) card.Window.Activate(); };
        return card;
    }

    private static bool Inside(DependencyObject? source, DependencyObject container)
    {
        while (source != null)
        {
            if (ReferenceEquals(source, container))
                return true;
            source = VisualTreeHelper.GetParent(source) ?? LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private Button CardAction(string text, Action? action = null, bool primary = false) =>
        ActionButton(text, action == null ? null : () => Run(action), primary);

    private static Button ResultAction(string text, Action action, bool primary = false) =>
        ActionButton(text, () =>
        {
            try { action(); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "kakapia"); }
        }, primary);

    private static Button ActionButton(string text, Action? action, bool primary)
    {
        var button = new Button
        {
            Content = text, Height = 30, Padding = new Thickness(15, 0, 15, 0),
            Margin = new Thickness(7, 0, 0, 0), Style = Theme(primary ? "FloatPrimary" : "FloatGhost")
        };
        if (action != null)
            button.Click += (_, _) => action();
        return button;
    }

    private static CheckBox CardToggle(string text, bool value)
    {
        var box = new CheckBox
        {
            Content = text, IsChecked = value, Foreground = FloatInk, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0),
            Style = Theme("FloatCheck")
        };
        return box;
    }

    private static TextBlock Caption(string text) => new()
    {
        Text = text, FontSize = 11, Foreground = FloatMuted, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(14, 0, 0, 0)
    };

    private static void PlaceCard(FloatCard card, Point preferred, Rect bounds)
    {
        card.Window.UpdateLayout();
        double width = card.Window.ActualWidth > 0 ? card.Window.ActualWidth : card.Window.DesiredSize.Width;
        double height = card.Window.ActualHeight > 0 ? card.Window.ActualHeight : card.Window.DesiredSize.Height;
        card.Window.Left = Math.Clamp(preferred.X, bounds.Left + 4, Math.Max(bounds.Left + 4, bounds.Right - width - 4));
        card.Window.Top = Math.Clamp(preferred.Y, bounds.Top + 4, Math.Max(bounds.Top + 4, bounds.Bottom - height - 4));
    }
}
