using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kakapia;

internal partial class Dashboard
{
    private string? comparisonBase;

    private void AttachLibraryActions(Button card, Border thumbnail, FileInfo file)
    {
        var menu = new ContextMenu { Style = (Style)FindResource("CaptureMenu") };
        card.ContextMenu = menu;
        string path = file.FullName;
        string extension = file.Extension.ToLowerInvariant();
        void ChooseFile()
        {
            if (IsPicked(card)) return;
            ClearPicked();
            Mark(card,true);
            CountPicked();
        }
        if (extension is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif")
            AddItem("快速预览    Space", () => PreviewLibrary(file));
        AddItem("复制文件", () => { ChooseFile(); CopyPicked(card,new RoutedEventArgs()); });
        AddItem("移到回收站…", () => { ChooseFile(); DeletePicked(card,new RoutedEventArgs()); });
        menu.Items.Add(new Separator());
        if (extension == ".mp4")
        {
            AddItem("裁剪首尾…", () => CaptureWindow.OpenVideoTrim(this, path));
            return;
        }

        AddItem("编辑标注…", () => CaptureWindow.EditImageFile(this, path));
        if (extension == ".kakapia") return;

        var pin = new Button
        {
            Content = "贴图", ToolTip = "一键贴到桌面", Margin = new Thickness(0, 0, 5, 5),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            MinHeight = 24, Padding = new Thickness(7, 2, 7, 2), Style = (Style)FindResource("Ghost")
        };
        var original = thumbnail.Child;
        var content = new Grid();
        thumbnail.Child = content;
        if (original != null) content.Children.Add(original);
        content.Children.Add(pin);
        var quick = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment=VerticalAlignment.Bottom,
            HorizontalAlignment=HorizontalAlignment.Left, Margin=new Thickness(3,0,0,5), Visibility=Visibility.Collapsed };
        foreach (var (label,action) in new (string,Action)[] {
            ("复制",()=>{ ChooseFile(); CopyPicked(card,new RoutedEventArgs()); }),
            ("编辑",()=>CaptureWindow.EditImageFile(this,path)),
            ("删除",()=>{ ChooseFile(); DeletePicked(card,new RoutedEventArgs()); }) })
        {
            var b=new Button {Content=label, Padding=new Thickness(3,1,3,1), FontSize=10, Height=24, Style=(Style)FindResource("Ghost")};
            b.Click+=(_,args)=>{args.Handled=true;Safely(action);};
            quick.Children.Add(b);
        }
        content.Children.Add(quick);
        card.MouseEnter+=(_,_)=>quick.Visibility=thumbnail.Width>=150?Visibility.Visible:Visibility.Collapsed;
        card.MouseLeave+=(_,_)=>quick.Visibility=Visibility.Collapsed;
        pin.Click += (_, args) =>
        {
            args.Handled = true;
            Safely(() => CaptureWindow.PinImageFile(this, path));
        };

        AddItem("贴到桌面", () => CaptureWindow.PinImageFile(this, path));
        menu.Items.Add(new Separator());
        AddItem("设为对比基准", () =>
        {
            comparisonBase = path;
            LibraryCount.Text = "已选基准图 · " + file.Name + "。右键点第二张图开始对比。";
        });
        var compare = AddItem("与基准图对比…", () =>
        {
            string first = comparisonBase ?? throw new InvalidOperationException("请先设定基准图。");
            if (!File.Exists(first))
            {
                comparisonBase = null;
                throw new FileNotFoundException("基准图已移走，请重新选择。");
            }
            new ImageComparison(CaptureWindow.ReadImageFile(first), CaptureWindow.ReadImageFile(path),
                Path.GetFileName(first), file.Name) { Owner = this }.Show();
        });
        menu.Opened += (_, _) =>
        {
            compare.IsEnabled = comparisonBase != null && !string.Equals(comparisonBase, path, StringComparison.OrdinalIgnoreCase);
            compare.ToolTip = comparisonBase == null ? "请先在另一张图片上选「设为对比基准」" : Path.GetFileName(comparisonBase);
        };

        MenuItem AddItem(string label, Action action)
        {
            var item = new MenuItem { Header = label, Style = (Style)FindResource("CaptureMenuItem") };
            item.Click += (_, _) => Safely(action);
            menu.Items.Add(item);
            return item;
        }
    }
}

internal sealed class ImageComparison : Window
{
    private readonly BitmapSource first;
    private readonly BitmapSource second;
    private readonly Grid preview = new();
    private readonly Slider slider = new() { Minimum = 0, Maximum = 100, Value = 50, Width = 170 };
    private readonly TextBlock info = new();
    private BitmapSource? difference;

    internal ImageComparison(BitmapSource first, BitmapSource second, string firstName, string secondName)
    {
        this.first = first;
        this.second = second;
        Title = "kakapia · 截图对比";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = 900; Height = 650; MinWidth = 570; MinHeight = 360;
        Background = Theme.Named("SurfaceWindow");
        Foreground = Theme.Named("Ink");
        var layout = new DockPanel { Margin = new Thickness(14) };
        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        var labels = new TextBlock
        {
            Text = $"基准 {firstName}（{first.PixelWidth}×{first.PixelHeight}）\n对比 {secondName}（{second.PixelWidth}×{second.PixelHeight}）",
            Margin = new Thickness(0, 0, 0, 7), TextTrimming = TextTrimming.CharacterEllipsis
        };
        Add("左右并排", () => SetView(0));
        Add("滑动对比", () => SetView(1));
        Add("像素差异", () => SetView(2));
        toolbar.Children.Add(slider);
        Add("适配", () => ZoomAt(new Point(.5,.5),1));
        preview.ClipToBounds = true;
        preview.Background=Brushes.Transparent;
        preview.ToolTip="滚轮同步缩放，双击恢复适配";
        preview.MouseWheel += (_, e) =>
        {
            var cell = preview.ColumnDefinitions.Count == 2 ? preview.ActualWidth / 2 : preview.ActualWidth;
            if (cell<1 || preview.ActualHeight<1) return;
            var p=e.GetPosition(preview);
            ZoomAt(new Point((p.X%cell)/cell,p.Y/preview.ActualHeight),Math.Clamp(zoom * (e.Delta>0 ? 1.2 : 1/1.2),1,8));
            e.Handled=true;
        };
        preview.MouseLeftButtonDown+=(_,e)=>{if(e.ClickCount==2)ZoomAt(new Point(.5,.5),1);};
        info.Margin = new Thickness(5, 4, 0, 8);
        DockPanel.SetDock(labels, Dock.Top);
        DockPanel.SetDock(toolbar, Dock.Top);
        DockPanel.SetDock(info, Dock.Top);
        layout.Children.Add(labels); layout.Children.Add(toolbar); layout.Children.Add(info); layout.Children.Add(preview);
        Content = layout;
        SetView(0);

        void Add(string name, Action action)
        {
            var button = new Button { Content = name, Style = (Style)FindResource("CaptureButton"), Margin = new Thickness(0, 0, 5, 0), MinHeight = 32 };
            button.Click += (_, _) => action();
            toolbar.Children.Add(button);
        }
    }

    private double zoom=1;
    private void ZoomAt(Point origin, double factor)
    {
        zoom=factor;
        foreach(FrameworkElement child in preview.Children)
        {
            var target = child is Border border ? border.Child : child;
            target.RenderTransformOrigin=origin;
            target.RenderTransform=new ScaleTransform(factor,factor);
        }
    }

    internal void SetView(int mode)
    {
        zoom=1;
        preview.Children.Clear();
        preview.ColumnDefinitions.Clear();
        slider.Visibility = mode == 1 ? Visibility.Visible : Visibility.Collapsed;
        if (mode == 0)
        {
            preview.ColumnDefinitions.Add(new ColumnDefinition());
            preview.ColumnDefinitions.Add(new ColumnDefinition());
            preview.Children.Add(new Border { ClipToBounds=true, Child=Fit(Surface(first)) });
            var right = new Border { ClipToBounds=true, Child=Fit(Surface(second)) };
            Grid.SetColumn(right, 1);
            preview.Children.Add(right);
            info.Text = "两张图片按相同像素比例缩放并排显示。";
            return;
        }
        if (mode == 1)
        {
            var display = new CompareWipe(first, second, slider);
            preview.Children.Add(Fit(display));
            info.Text = "拖动滑块，左侧是对比图，右侧是基准图。";
            return;
        }
        try
        {
            difference ??= MakeDifference(first, second);
            preview.Children.Add(Fit(Surface(difference)));
            info.Text = "红色表示像素有变化，紫色表示该处只在其中一张图内。";
        }
        catch (InvalidOperationException ex) { info.Text = ex.Message; }
    }

    private FrameworkElement Surface(BitmapSource image)
    {
        int width = Math.Max(first.PixelWidth, second.PixelWidth);
        int height = Math.Max(first.PixelHeight, second.PixelHeight);
        var canvas = new Canvas { Width = width, Height = height, Background = Theme.Named("SurfaceInset") };
        canvas.Children.Add(new Image
        {
            Source = image, Width = image.PixelWidth, Height = image.PixelHeight, Stretch = Stretch.Fill
        });
        return canvas;
    }

    private static Viewbox Fit(FrameworkElement visual) => new()
    {
        Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = visual, Margin = new Thickness(3)
    };

    private sealed class CompareWipe : FrameworkElement
    {
        private readonly BitmapSource first;
        private readonly BitmapSource second;
        private readonly Slider slider;

        internal CompareWipe(BitmapSource first, BitmapSource second, Slider slider)
        {
            this.first = first;
            this.second = second;
            this.slider = slider;
            Width = Math.Max(first.PixelWidth, second.PixelWidth);
            Height = Math.Max(first.PixelHeight, second.PixelHeight);
            Loaded += (_, _) => slider.ValueChanged += Refresh;
            Unloaded += (_, _) => slider.ValueChanged -= Refresh;
        }

        private void Refresh(object sender, RoutedPropertyChangedEventArgs<double> args) => InvalidateVisual();

        protected override void OnRender(DrawingContext dc)
        {
            var full = new Rect(0, 0, Width, Height);
            var background = Theme.Named("SurfaceInset");
            dc.DrawRectangle(background, null, full);
            dc.DrawImage(first, new Rect(0, 0, first.PixelWidth, first.PixelHeight));
            double x = Width * slider.Value / 100;
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, x, Height)));
            dc.DrawRectangle(background, null, full);
            dc.DrawImage(second, new Rect(0, 0, second.PixelWidth, second.PixelHeight));
            dc.Pop();
            dc.DrawLine(new Pen(Brushes.DodgerBlue, Math.Max(2, Width / 600)), new Point(x, 0), new Point(x, Height));
        }
    }

    internal static BitmapSource MakeDifference(BitmapSource first, BitmapSource second)
    {
        int width = Math.Max(first.PixelWidth, second.PixelWidth);
        int height = Math.Max(first.PixelHeight, second.PixelHeight);
        if ((long)width * height > 32_000_000)
            throw new InvalidOperationException("像素差异视图最多比较 3200 万像素，请先裁切图片。");
        var a = new FormatConvertedBitmap(first, PixelFormats.Pbgra32, null, 0);
        var b = new FormatConvertedBitmap(second, PixelFormats.Pbgra32, null, 0);
        var left = new byte[a.PixelWidth * 4];
        var right = new byte[b.PixelWidth * 4];
        var row = new byte[width * 4];
        var output = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        for (int y = 0; y < height; y++)
        {
            bool rowA = y < a.PixelHeight, rowB = y < b.PixelHeight;
            if (rowA) a.CopyPixels(new Int32Rect(0, y, a.PixelWidth, 1), left, left.Length, 0);
            if (rowB) b.CopyPixels(new Int32Rect(0, y, b.PixelWidth, 1), right, right.Length, 0);
            for (int x = 0; x < width; x++)
            {
                int i = x * 4;
                bool existsA = rowA && x < a.PixelWidth, existsB = rowB && x < b.PixelWidth;
                bool changed = existsA && existsB && (left[i] != right[i] || left[i + 1] != right[i + 1]
                    || left[i + 2] != right[i + 2] || left[i + 3] != right[i + 3]);
                byte neutral = existsA && existsB ? (byte)(30 + left[i + 1] / 3) : (byte)24;
                row[i] = existsA != existsB ? (byte)235 : changed ? (byte)68 : neutral;
                row[i + 1] = existsA != existsB || changed ? (byte)68 : neutral;
                row[i + 2] = existsA != existsB ? (byte)145 : changed ? (byte)250 : neutral;
                row[i + 3] = 255;
            }
            output.WritePixels(new Int32Rect(0, y, width, 1), row, row.Length, 0);
        }
        output.Freeze();
        return output;
    }
}
