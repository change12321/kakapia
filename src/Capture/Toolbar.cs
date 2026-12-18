using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Input;

namespace Kakapia;

internal sealed partial class CaptureWindow
{
    private Button? undoButton;
    private Button? redoButton;
    private Button? removeButton;
    private static readonly FontFamily Mdl2 = new("Segoe MDL2 Assets");
    private static readonly Brush Ink = Kakapia.Theme.Named("CaptureInk");
    private static readonly Brush Subtle = Kakapia.Theme.Named("CaptureMuted");
    private static readonly Brush Hairline = Kakapia.Theme.Named("CaptureBorder");
    private static readonly Brush Tint = Kakapia.Theme.Named("CaptureTint");
    private static readonly Brush Paper = Kakapia.Theme.Named("CapturePaper");
    private static readonly Brush Accent = Kakapia.Theme.Named("CaptureBlue");
    private static readonly Brush Well = Kakapia.Theme.Named("CaptureWell");

    private static Brush Solid(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    // ---- 属性栏图标：全部用矢量画，不依赖图标字体，换字体也不会出豆腐块 ----

    private static Border VectorIcon(Action<Canvas> draw)
    {
        var canvas = new Canvas { Width = 16, Height = 16, SnapsToDevicePixels = true };
        draw(canvas);
        return new Border
        {
            Child = canvas, Width = 16, Height = 16, Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    private static System.Windows.Shapes.Line Stroke(double x1, double y1, double x2, double y2,
        double thickness, Brush? brush = null)
    {
        return new System.Windows.Shapes.Line
        {
            X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = brush ?? Ink, StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        };
    }

    private static Border FillIcon(bool filled) => VectorIcon(canvas =>
    {
        var box = new System.Windows.Shapes.Rectangle
        {
            Width = 13, Height = 10, RadiusX = 2, RadiusY = 2, Stroke = Ink, StrokeThickness = 1.4,
            Fill = filled ? Ink : Brushes.Transparent
        };
        Canvas.SetLeft(box, 1.5);
        Canvas.SetTop(box, 3);
        canvas.Children.Add(box);
    });

    private static Border StrokeIcon(DashStyle style) => VectorIcon(canvas =>
    {
        var states = new[] { DashStyles.Solid, style, DashStyles.Solid };
        for (int row = 0; row < 3; row++)
        {
            var line = Stroke(1, 4 + row * 4, 15, 4 + row * 4, 1.5);
            if (states[row] != DashStyles.Solid)
                line.StrokeDashArray = states[row].Dashes;
            canvas.Children.Add(line);
        }
    });

    private static Border WidthIcon() => VectorIcon(canvas =>
    {
        for (int row = 0; row < 3; row++)
            canvas.Children.Add(Stroke(1, 3 + row * 5, 15, 3 + row * 5, 1 + row * 1.6));
    });

    private static Border RadiusIcon() => VectorIcon(canvas =>
    {
        var box = new System.Windows.Shapes.Rectangle
        {
            Width = 13, Height = 11, RadiusX = 4.5, RadiusY = 4.5, Stroke = Ink, StrokeThickness = 1.4
        };
        Canvas.SetLeft(box, 1.5);
        Canvas.SetTop(box, 2.5);
        canvas.Children.Add(box);
    });

    private static Border LetterIcon(string text, double size = 11.5) => new()
    {
        Child = new TextBlock
        {
            Text = text, FontSize = size, Foreground = Ink, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        },
        Width = 16, Height = 16, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center
    };

    private static DockPanel WithIcon(UIElement icon, string text)
    {
        var panel = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(icon, Dock.Left);
        panel.Children.Add(icon);
        panel.Children.Add(new TextBlock
        {
            Text = text, FontSize = 11.5, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center
        });
        return panel;
    }

    // ---- 属性栏只用符号：按钮宽度固定，状态变化就地改图标，不再重建整排 ----

    private static UIElement Bare(UIElement icon)
    {
        if (icon is FrameworkElement element)
            element.Margin = new Thickness(0);
        return icon;
    }

    private static StackPanel Chevroned(UIElement icon)
    {
        Bare(icon);
        var chevron = new TextBlock
        {
            Text = IconGlyph.Text(0xE65D), FontFamily = Icons, FontSize = 8, Foreground = Subtle,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 1, 0, 0)
        };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Children = { icon, chevron }
        };
    }

    private static Border BoxSelectIcon() => VectorIcon(canvas =>
    {
        var box = new System.Windows.Shapes.Rectangle
        {
            Width = 12, Height = 10, Stroke = Ink, StrokeThickness = 1.2,
            StrokeDashArray = [2, 1.6], RadiusX = 1.5, RadiusY = 1.5
        };
        Canvas.SetLeft(box, 2);
        Canvas.SetTop(box, 3);
        canvas.Children.Add(box);
    });

    private static Border BrushIcon(bool active) => VectorIcon(canvas =>
    {
        var dot = new System.Windows.Shapes.Ellipse
        {
            Width = 9, Height = 9, Stroke = Ink, StrokeThickness = 1.3,
            Fill = active ? Ink : Brushes.Transparent
        };
        Canvas.SetLeft(dot, 3.5);
        Canvas.SetTop(dot, 3.5);
        canvas.Children.Add(dot);
    });

    private static Border MosaicIcon() => VectorIcon(canvas =>
    {
        double[] axis = [1, 6.5, 12];
        foreach (double x in axis)
            foreach (double y in axis)
            {
                var cell = new System.Windows.Shapes.Rectangle
                {
                    Width = 3.6, Height = 3.6, Fill = Ink, RadiusX = .6, RadiusY = .6
                };
                Canvas.SetLeft(cell, x);
                Canvas.SetTop(cell, y);
                canvas.Children.Add(cell);
            }
    });

    /// <summary>箭头样式一律画出来：一条 26px 的杆 + 真正的箭头，菜单里不再拿「⟶」这种短字符凑数。</summary>
    private static Border ArrowSample(ArrowStyle style, double width = 26, double height = 16) => new()
    {
        Child = new ArrowPreview(style, width, height), Width = width, Height = height,
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
    };

    private sealed class ArrowPreview(ArrowStyle style, double width, double height) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            // 用构造时给的尺寸，别再退回 26px —— 菜单里 52px 的格子会被画成一小截。
            double w = width;
            double h = height;
            var pen = new Pen(Ink, 1.7) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            var from = new Point(3, h / 2);
            var to = new Point(w - 3, h / 2);
            DrawArrowShaft(dc, pen, from, to, style);
            DrawArrowEnds(dc, pen, from, to, style);
        }
    }

    /// <summary>线型也用一条真线表示，虚线点线一眼能分清，不用读文字。</summary>
    private static Border LineSample(DashStyle style) => new()
    {
        Child = new Canvas
        {
            Width = 46, Height = 16,
            Children = { DashedLine(style) }
        },
        Width = 46, Height = 16, VerticalAlignment = VerticalAlignment.Center
    };

    private static System.Windows.Shapes.Line DashedLine(DashStyle style)
    {
        var line = Stroke(3, 8, 43, 8, 1.9);
        // 点线靠圆头 DashCap 才画得出来（dash 长度是 0）。
        line.StrokeDashCap = PenLineCap.Round;
        line.StrokeStartLineCap = PenLineCap.Round;
        line.StrokeEndLineCap = PenLineCap.Round;
        if (style != DashStyles.Solid)
            line.StrokeDashArray = style.Dashes;
        return line;
    }

    private static Border BlurIcon() => VectorIcon(canvas =>
    {
        var brush = new SolidColorBrush(Color.FromRgb(0x6a, 0x74, 0x88));
        foreach (var (cx, cy, radius) in new[] { (7.5, 7.5, 4.2), (3.5, 4, 2.2), (11.5, 11.5, 2.4), (11, 4, 1.7) })
        {
            var dot = new System.Windows.Shapes.Ellipse { Width = radius * 2, Height = radius * 2, Fill = brush };
            Canvas.SetLeft(dot, cx - radius);
            Canvas.SetTop(dot, cy - radius);
            canvas.Children.Add(dot);
        }
    });

    private static Border InpaintIcon() => VectorIcon(canvas =>
    {
        canvas.Children.Add(Stroke(2, 12.5, 13, 12.5, 1.5));
        canvas.Children.Add(Stroke(5.5, 2, 5.5, 9, 1.5));
        canvas.Children.Add(Stroke(10.5, 3.5, 10.5, 9, 1.5));
    });

    private static Border ClearIcon() => VectorIcon(canvas =>
    {
        var box = new System.Windows.Shapes.Rectangle
        {
            Width = 11, Height = 8, Stroke = Ink, StrokeThickness = 1.3, RadiusX = 1.5, RadiusY = 1.5
        };
        Canvas.SetLeft(box, 2.5);
        Canvas.SetTop(box, 2);
        canvas.Children.Add(box);
        canvas.Children.Add(Stroke(3.5, 12, 12.5, 12, 1.4));
        canvas.Children.Add(Stroke(2.5, 4.5, 13.5, 13.5, 1.4, Solid(0xc0, 0x40, 0x40)));
    });

    private Border CreateToolbarCard()
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(14), Background = Paper, BorderBrush = Hairline,
            BorderThickness = new Thickness(1), Padding = new Thickness(4),
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 4, Opacity = .25, Direction = 270 }
        };
        var rows = new StackPanel();
        card.Child = rows;
        rows.Children.Add(main);

        var well = new Border
        {
            Child = parameters, Background = Well, CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4, 3, 4, 3), Margin = new Thickness(0, 4, 0, 0)
        };
        well.SetBinding(VisibilityProperty, new Binding("Visibility") { Source = parameters });
        rows.Children.Add(well);
        return card;
    }

    private static Thumb CreateToolbarGrip()
    {
        var grip = new Thumb { Width = 26, Height = 44, Cursor = System.Windows.Input.Cursors.SizeAll, ToolTip = "拖动工具条" };
        var template = new ControlTemplate(typeof(Thumb));
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetValue(TextBlock.TextProperty, IconGlyph.Text(0xE623));
        text.SetValue(TextBlock.FontFamilyProperty, Icons);
        text.SetValue(TextBlock.FontSizeProperty, 17d);
        text.SetValue(TextBlock.ForegroundProperty, Subtle);
        text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        text.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        var hitArea = new FrameworkElementFactory(typeof(Border));
        hitArea.SetValue(Border.BackgroundProperty, Well);
        hitArea.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        hitArea.SetValue(Border.MarginProperty, new Thickness(1, 2, 2, 2));
        hitArea.AppendChild(text);
        template.VisualTree = hitArea;
        grip.Template = template;
        return grip;
    }

    private Dictionary<string, Func<FrameworkElement>> AnnotationSlots(bool recording) => new()
    {
            ["spotlight"] = () => IconButton(Mdl2, 0xe781, "聚光灯", "拖动选出需保留亮度的区域", () => SelectTool(Tool.Spotlight)),
            ["rect"] = () => ToolGroup(0xe613, "矩形", Tool.Rectangle, ("矩形", Tool.Rectangle), ("椭圆", Tool.Ellipse)),
            ["pen"] = () => ToolGroup(0xe603, "画笔", Tool.Pen, ("画笔", Tool.Pen), ("高亮", Tool.Highlight)),
            ["arrow"] = () => recording
                ? ToolGroup(0xe62a, "箭头", Tool.Arrow, ("箭头", Tool.Arrow), ("折线", Tool.Line))
                : ToolGroup(0xe62a, "箭头", Tool.Arrow, ("箭头", Tool.Arrow), ("折线", Tool.Line), ("放大镜", Tool.Magnifier)),
            ["text"] = () => ToolGroup(0xe611, "文字", Tool.Text, ("文字", Tool.Text), ("水印", Tool.Watermark)),
            ["number"] = () => ToolGroup(0xe620, "序号", Tool.Number, ("序号", Tool.Number)),
            ["mosaic"] = () => recording ? ToolGroup(0xe60f, "遮挡", Tool.Mosaic) : ToolGroup(0xe60f, "马赛克", Tool.Mosaic,
                ("马赛克", Tool.Mosaic), ("模糊", Tool.Blur), ("智能擦除", Tool.Inpaint)),
            ["eraser"] = () => ToolGroup(0xe608, "橡皮", Tool.Eraser, ("橡皮", Tool.Eraser)),
            ["undo"] = () =>
            {
                undoButton = IconButton(Mdl2, 0xe7a7, "撤销", "撤销  Ctrl+Z", Undo);
                undoButton.IsEnabled = false;
                return undoButton;
            },
            ["redo"] = () =>
            {
                redoButton = IconButton(Mdl2, 0xe7a6, "重做", "重做  Ctrl+Y", Redo);
                redoButton.IsEnabled = false;
                return redoButton;
            },
            ["delete"] = () =>
            {
                removeButton = recording
                    ? IconButton(Mdl2, 0xe74d, "清空", "清空屏幕上的全部录屏标注", ClearMarks)
                    : IconButton(Mdl2, 0xe74d, "删除", "删除选中的标注  Delete", DeleteSelected);
                removeButton.IsEnabled = false;
                return removeButton;
            }
    };

    private void BuildToolbar()
    {
        toolbar.Children.Add(CreateToolbarCard());
        var grip = CreateToolbarGrip();
        Vector offset = default;
        grip.DragStarted += (_, _) =>
            offset = new Point(Canvas.GetLeft(toolbar), Canvas.GetTop(toolbar)) - Mouse.GetPosition(canvas);
        grip.DragDelta += (_, _) =>
        {
            manualToolbarPosition = Mouse.GetPosition(canvas) + offset;
            Refresh();
        };
        main.Children.Add(grip);

        // 顺序、隐藏项来自设置页「工具栏」，这里只负责按数据搭按钮。
        var slots = AnnotationSlots(recording: false);
        slots["measure"] = () => IconButton(Mdl2, 0xe8ef, "测量", "测量距离和角度  M", ToggleMeasure);
        slots["measureScale"] = () => IconButton(Mdl2, 0xe9d2, "比例尺", "设置比例尺", SetMeasureScale);
        if (applyPin == null)
            slots["pixelZoom"] = () => IconButton(Mdl2, 0xe721, "放大镜", "像素放大镜  Z", () => { zoomPointer = !zoomPointer; Refresh(); });
        slots["editOverlay"] = () => IconButton(Mdl2, 0xe70f, "编辑译文", "编辑覆盖译文", EditOverlay);
        slots["arrangeMarks"] = () => Menu(IconButton(Mdl2, 0xe8e4, "排列标注", "排列全部标注", null), ArrangementActions());
        slots["markProject"] = () => IconButton(Mdl2, 0xe8a5, "可编辑项目", "保存原图和标注供下次编辑", SaveMarkProject);
        slots["cutStrip"] = () => IconButton(Mdl2, 0xe8c6, "剪掉中段", "横向整条剪掉拖选高度", () => SelectTool(Tool.CutStrip));
        slots["redact"] = () => IconButton(Mdl2, 0xe72e, "隐私打码", "本地识别并预览敏感字段", SuggestRedactions);
        if (applyPin != null)
        {
            foreach (var slot in ToolbarLayout.Order)
            {
                if (slots.TryGetValue(slot.Id, out var build) && !ToolbarLayout.IsHidden(slot.Id) && !ToolbarLayout.IsInMore(slot.Id))
                    main.Children.Add(build());
            }
            main.Children.Add(MoreButton(slots, annotationOnly: true));
            main.Children.Add(Divider());
            if (saveEditedCopy != null)
            {
                main.Children.Add(IconButton(Icons, 0xe607, "复制", "复制标注后的截图  Ctrl+C", Copy));
                main.Children.Add(IconButton(Icons, 0xe61d, "另存", "另存标注后的图片  Ctrl+S", ApplyPinEdit));
            }
            else
                main.Children.Add(IconButton(Icons, 0xe61d, "应用", "应用到贴图  Enter", ApplyPinEdit));
            main.Children.Add(IconButton(Icons, 0xe62e, "取消", "取消修改  Esc", Close));
            SelectTool(Tool.Pen);
            return;
        }
        slots["saveAs"] = () => IconButton(Mdl2, 0xe792, "另存为", "另存为  Ctrl+Shift+S", SaveAs);
        slots["copyImage"] = () => IconButton(Mdl2, 0xe8c8, "复制为图片", "复制为图片", Copy);
        slots["regionOptions"] = RegionButton;
        slots["clearMarks"] = () => IconButton(Mdl2, 0xe74d, "清空标注", "清空所有标注", ClearMarks);
        slots["multiCapture"] = () => IconButton(Mdl2, 0xe8fd, "多区域", "多区域截图", () => OpenShapeCapture(ShapeMode.Multiple));
        slots["circleCapture"] = () => IconButton(Mdl2, 0xea3a, "圆形截图", "圆形截图", () => OpenShapeCapture(ShapeMode.Circle));
        slots["polygonCapture"] = () => IconButton(Mdl2, 0xe80a, "多边形", "多边形截图", () => OpenShapeCapture(ShapeMode.Polygon));
        slots["polylineCapture"] = () => IconButton(Mdl2, 0xe72d, "折线截图", "折线截图", () => OpenShapeCapture(ShapeMode.Polyline));
        slots["freeCapture"] = () => IconButton(Mdl2, 0xe70f, "自由截图", "自由截图", () => OpenShapeCapture(ShapeMode.Freehand));
        slots["delay"] = () => IconButton(Mdl2, 0xe916, "延时截图", "延时 3 秒后重新抓取屏幕", async () => await RefreshAfterDelay());
        slots["lastRegion"] = () => IconButton(Mdl2, 0xe7a7, "上次选区", "按上次完成截图的区域重截", CaptureLastRegion);
        slots["editMaterial"] = () => IconButton(Mdl2, 0xe70f, "编辑图片", "打开图片文件并标注", OpenImageEditor);
        slots["pinOptions"] = () => Menu(IconButton(Mdl2, 0xe718, "贴图控制", "创建贴图并设置交互方式", null),
            [("锁定位置", () => Pin(PinMode.Locked)), ("鼠标穿透", () => Pin(PinMode.Through)),
             ("隐藏贴图", () => Pin(PinMode.Hidden))]);
        slots["trimVideo"] = () => IconButton(Mdl2, 0xe78a, "裁剪录屏", "打开 MP4 并裁剪首尾", PickVideoToTrim);
        slots["scroll"] = () => IconButton(Icons, 0xe61a, "长截图", "滚动长截图", StartLongCapture);
        slots["pin"] = () => IconButton(Icons, 0xe617, "贴图", "贴图到桌面  Ctrl+T", Pin);
        slots["record"] = () => IconButton(Icons, 0xe7a6, "录屏", "录制选区", StartRecording);
        slots["recognize"] = () => RecognizeButton();
        slots["table"] = () => IconButton(Mdl2, 0xe80a, "表格", "识别选区中的表格", () => Recognize("表格识别"));
        slots["colorPicker"] = () => IconButton(Mdl2, 0xef3c, "取色器", "点击截图像素，复制 HEX 色值", BeginColorPick);
        slots["qr"] = () => IconButton(Mdl2, 0xed14, "二维码", "识别选区中的二维码或条形码", () => Recognize("二维码识别"));
        slots["translate"] = () => IconButton(Icons, 0xe6ba, "翻译", "翻译 / 恢复原文  Ctrl+Shift+T", () => Run(() => Recognize("图片翻译")));
        slots["copy"] = () =>
            {
                var copy = IconButton(Icons, 0xe607, "复制", "复制到剪贴板  Enter", Copy);
                copy.Background = Tint;
                copy.Foreground = Accent;
                return copy;
            };
        slots["save"] = () => IconButton(Icons, 0xe61d, "保存", "保存到素材目录  Ctrl+S", AutoSave);
        slots["cancel"] = () => IconButton(Icons, 0xe62e, "取消", "取消  Esc", Close);

        int lastGroup = -1;
        foreach (var slot in ToolbarLayout.Order)
        {
            if (ToolbarLayout.IsHidden(slot.Id) || ToolbarLayout.IsInMore(slot.Id))
                continue;
            if (lastGroup >= 0 && slot.Group != lastGroup)
                main.Children.Add(Divider());
            main.Children.Add(slot.Id == "more" ? MoreButton(slots) : slots[slot.Id]());
            lastGroup = slot.Group;
        }

        SelectTool(Tool.None);
    }

    private FrameworkElement ToolGroup(int glyph, string label, Tool primary, params (string Label, Tool Tool)[] variants)
    {
        Tool preferred = primary;
        if (ToolbarLayout.Preferred(primary.ToString()) is { } stored && Enum.TryParse<Tool>(stored, out var parsed))
            preferred = parsed;
        if (preferred != primary && !variants.Any(entry => entry.Tool == preferred))
            preferred = primary;
        string preferredLabel = preferred == primary ? label : variants.First(entry => entry.Tool == preferred).Label;
        var button = IconButton(Icons, ToolGlyph(preferred, glyph), preferredLabel,
            preferredLabel + (variants.Length > 1 ? "  右键切换样式" : ""),
            () => SelectTool(tool == preferred ? Tool.None : preferred));
        toolButtons[primary] = button;
        if (variants.Length == 0)
            return button;
        foreach (var variant in variants)
            toolButtons[variant.Tool] = button;

        var chevron = new TextBlock
        {
            Text = IconGlyph.Text(0xE65D), FontFamily = Icons, FontSize = 9, Foreground = Subtle,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
        };
        var menu = Control(chevron, label + "样式", null);
        menu.Width = 13; menu.MinWidth = 13; menu.Height = 26; menu.Padding = new Thickness(0);
        menu.Margin = new Thickness(-3, 0, -1, 0);

        void ShowVariants()
        {
            var popup = new ContextMenu { PlacementTarget = menu, Placement = PlacementMode.Top, Style = Theme("CaptureMenu") };
            popup.Items.Add(new MenuItem { Header = label + "样式", IsEnabled = false, Style = Theme("CaptureMenuItem") });
            foreach (var entry in variants.OrderBy(entry => entry.Tool == preferred ? 0 : 1))
            {
                var item = Item(entry.Label, () => SelectTool(entry.Tool));
                var content = new DockPanel { MinWidth = 132 };
                var key = new TextBlock
                {
                    Text = ToolShortcut(entry.Tool), Foreground = Subtle, FontSize = 11,
                    Margin = new Thickness(20, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
                };
                DockPanel.SetDock(key, Dock.Right);
                content.Children.Add(key);
                var icon = new TextBlock
                {
                    Text = IconGlyph.Text(ToolGlyph(entry.Tool, glyph)), FontFamily = Icons,
                    FontSize = 16, Width = 24, VerticalAlignment = VerticalAlignment.Center
                };
                DockPanel.SetDock(icon, Dock.Left);
                content.Children.Add(icon);
                content.Children.Add(new TextBlock { Text = entry.Label, VerticalAlignment = VerticalAlignment.Center });
                item.Header = content;
                item.Padding = new Thickness(8, 5, 8, 5);
                if (tool == entry.Tool)
                {
                    item.Background = Tint;
                    item.Foreground = Accent;
                }
                popup.Items.Add(item);
            }
            popup.Items.Add(new Separator());
            popup.Items.Add(Item("设为主按钮…", () => Run(() =>
            {
                var options = new ComboBox
                {
                    Margin = new Thickness(0, 0, 0, 12), MinWidth = 150,
                    ItemsSource = variants.Select(entry => entry.Label),
                    SelectedIndex = Array.FindIndex(variants, entry => entry.Tool == preferred)
                };
                var save = new Button
                {
                    Content = "设为默认", IsDefault = true, Padding = new Thickness(14, 4, 14, 4),
                    Style = (Style)Application.Current.Resources["CaptureButton"]
                };
                var panel = new StackPanel
                {
                    Margin = new Thickness(16),
                    Children =
                    {
                        new TextBlock { Text = "「" + label + "」主按钮显示的工具", Margin = new Thickness(0, 0, 0, 8) }, options, save
                    }
                };
                var dialog = new Window
                {
                    Owner = this, Title = label + "工具组", Content = panel,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize
                };
                save.Click += (_, _) => dialog.DialogResult = true;
                if (dialog.ShowDialog() != true || options.SelectedIndex < 0)
                    return;
                var chosen = variants[options.SelectedIndex];
                ToolbarLayout.RememberPreferred(primary.ToString(), chosen.Tool.ToString());
                preferred = chosen.Tool;
                button.ToolTip = chosen.Label;
                System.Windows.Automation.AutomationProperties.SetName(button, chosen.Label);
                Adorn(button, Icons, ToolGlyph(preferred, glyph), chosen.Label);
                SelectTool(preferred);
            })));
            popup.IsOpen = true;
        }

        menu.Click += (_, _) => ShowVariants();
        button.MouseRightButtonUp += (_, e) => { ShowVariants(); e.Handled = true; };

        var group = new StackPanel { Orientation = Orientation.Horizontal };
        group.Children.Add(button);
        group.Children.Add(menu);
        return group;
    }

    private static int ToolGlyph(Tool tool, int fallback) => tool switch
    {
        Tool.Ellipse => 0xe604, Tool.Highlight => 0xe6e4, Tool.Line => 0xe600,
        Tool.Magnifier => 0xe848, Tool.Watermark => 0xe831, Tool.Blur => 0xe645,
        Tool.Inpaint => 0xe6a6, _ => fallback
    };

    /// <summary>箭头样式的名字只用在 ToolTip / 无障碍名称上，按钮和菜单里一律画图标。</summary>
    private static readonly string[] ArrowNames =
        ["单线箭头", "双向单线", "实心箭头", "双向实心", "空心箭头", "锥形箭头", "双竖线", "单线", "单线双头"];

    private static string ToolShortcut(Tool tool) => tool switch
    {
        Tool.Rectangle => "Shift+1", Tool.Line => "Shift+2", Tool.Arrow => "Shift+3",
        Tool.Ellipse => "Shift+4", Tool.Pen => "Shift+5", Tool.Highlight => "Shift+6",
        Tool.Number => "Shift+7", Tool.Text => "Shift+8", Tool.Mosaic => "Shift+9",
        Tool.Blur => "Shift+0", Tool.Watermark => "Shift+-", Tool.Magnifier => "Shift+=",
        _ => ""
    };

    private void SelectTool(Tool selectionTool)
    {
        tool = selectionTool;
        if (selectionTool != Tool.None)
            selectedMark = null;
        foreach (var button in toolButtons.Values.Distinct())
        {
            button.Foreground = Ink;
            button.Background = Brushes.Transparent;
        }
        if (toolButtons.TryGetValue(tool, out var selected))
        {
            selected.Foreground = Accent;
            selected.Background = Tint;
        }
        BuildParameters();
    }

    /// <summary>重建属性栏。切换工具和选中已有文字标注时都要跑一次。</summary>
    private void BuildParameters()
    {
        parameters.Children.Clear();
        parameters.Visibility = tool == Tool.None && !CanRecolor(selectedMark) ? Visibility.Collapsed : Visibility.Visible;
        switch (tool)
        {
            case Tool.None:
                if (CanRecolor(selectedMark)) Palette();
                break;
            case Tool.Rectangle:
            case Tool.Ellipse:
                FillToggle();
                LineStyle();
                AddWidth();
                if (tool == Tool.Rectangle)
                    AddNumber("圆角", () => markRounding, 0, 120, value => markRounding = value, _ => RadiusIcon());
                Palette();
                break;
            case Tool.Pen:
            case Tool.Highlight:
                LineStyle();
                AddWidth();
                Palette();
                break;
            case Tool.Text:
            case Tool.Watermark:
                Weight();
                FontMenu();
                AddNumber("字号", () => fontSize, 8, 180, value => { fontSize = value; ApplyTextStyle(); }, _ => LetterIcon("A"), 50);
                Palette();
                break;
            case Tool.Number:
                AddNumber("字号", () => fontSize, 8, 180, value => { fontSize = value; ApplyTextStyle(); }, _ => LetterIcon("A"), 50);
                Palette();
                break;
            case Tool.Mosaic:
            case Tool.Blur:
            case Tool.Inpaint:
                AddMode(() => maskBrush, value => maskBrush = value);
                AddWidth();
                if (recordingTools == null) MaskKind();
                break;
            case Tool.Eraser:
                AddMode(() => eraseBrush, value => eraseBrush = value);
                AddWidth();
                var clear = Param(ClearIcon(), "清除所有标注", 32);
                clear.Click += (_, _) => { Remember(); marks.Clear(); selectedMark = null; Refresh(); };
                parameters.Children.Add(clear);
                break;
            default:
                if (tool == Tool.Arrow)
                    ArrowMenu();
                LineStyle();
                AddWidth();
                Palette();
                break;
        }
        Refresh();
    }

    /// <summary>属性栏按钮：固定宽度，只放图标，说明全放 ToolTip，宽度不变整排就不会跟着跳。</summary>
    private Button Param(UIElement content, string tip, double width = 30)
    {
        var button = Control(content, tip, null);
        button.Width = width;
        button.MinWidth = width;
        button.Height = 30;
        button.Padding = new Thickness(0);
        button.Margin = new Thickness(1, 0, 1, 0);
        return button;
    }

    private static string LineName(DashStyle style) => style == DashStyles.Dot ? "点线"
        : style == DashStyles.Dash ? "虚线" : style == DashStyles.DashDot ? "点划线"
        : style == DashStyles.DashDotDot ? "双点划线" : "实线";

    private void FillToggle()
    {
        var button = Param(FillIcon(filled), "", 32);
        void Sync()
        {
            button.Content = FillIcon(filled);
            button.ToolTip = filled ? "已填充 · 点击改成空心" : "空心 · 点击改成填充";
        }
        Sync();
        button.Click += (_, _) => { filled = !filled; Sync(); Refresh(); };
        parameters.Children.Add(button);
    }

    private void Weight()
    {
        var boldGlyph = new TextBlock
        {
            Text = "B", FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = Ink,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
        };
        var boldButton = Param(boldGlyph, "", 28);
        void SyncBold()
        {
            boldGlyph.Opacity = bold ? 1 : .36;
            boldButton.Background = bold ? Tint : Brushes.Transparent;
            boldButton.ToolTip = bold ? "粗体（已开，点击关闭）" : "粗体（点击开启）";
        }
        SyncBold();
        boldButton.Click += (_, _) => { bold = !bold; SyncBold(); ApplyTextStyle(); Refresh(); };
        parameters.Children.Add(boldButton);

        var italicGlyph = new TextBlock
        {
            Text = "I", FontSize = 14, FontFamily = new FontFamily("Times New Roman"),
            FontStyle = FontStyles.Italic, FontWeight = FontWeights.Bold,
            Foreground = Ink, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var italicButton = Param(italicGlyph, "", 28);
        void SyncItalic()
        {
            italicGlyph.Opacity = italic ? 1 : .36;
            italicButton.Background = italic ? Tint : Brushes.Transparent;
            italicButton.ToolTip = italic ? "斜体（已开，点击关闭）" : "斜体（点击开启）";
        }
        SyncItalic();
        italicButton.Click += (_, _) => { italic = !italic; SyncItalic(); ApplyTextStyle(); Refresh(); };
        parameters.Children.Add(italicButton);
    }

    private void FontMenu()
    {
        var glyph = new TextBlock
        {
            Text = "Aa", FontSize = 11.5, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center
        };
        var button = Param(Chevroned(glyph), "字体：" + font, 44);
        var menu = new ContextMenu { PlacementTarget = toolbar, Placement = PlacementMode.Top, VerticalOffset = -6, Style = Theme("CaptureMenu") };
        foreach (string name in new[] { "宋体", "微软雅黑", "Segoe UI" })
        {
            string choice = name;
            menu.Items.Add(Item(choice, () =>
            {
                font = choice;
                button.ToolTip = "字体：" + choice;
                ApplyTextStyle();
                Refresh();
            }));
        }
        button.Click += (_, _) => menu.IsOpen = true;
        parameters.Children.Add(button);
    }

    private void ArrowMenu()
    {
        var sample = ArrowSample(arrowStyle);
        var button = Param(Chevroned(sample), "箭头样式 · " + ArrowNames[(int)arrowStyle], 48);
        var menu = new ContextMenu { PlacementTarget = toolbar, Placement = PlacementMode.Top, VerticalOffset = -6, Style = Theme("CaptureMenu") };
        foreach (ArrowStyle style in Enum.GetValues<ArrowStyle>())
        {
            ArrowStyle choice = style;
            string name = ArrowNames[(int)choice];
            var item = new MenuItem
            {
                Header = StyleRow(ArrowSample(choice, 48, 18), name),
                Style = Theme("CaptureMenuItem"),
                Padding = new Thickness(8, 4, 16, 4)
            };
            System.Windows.Automation.AutomationProperties.SetName(item, name);
            item.Click += (_, _) =>
            {
                arrowStyle = choice;
                button.Content = Chevroned(ArrowSample(choice));
                button.ToolTip = "箭头样式 · " + name;
                Refresh();
            };
            if (choice == arrowStyle)
            {
                item.Background = Tint;
                item.Foreground = Accent;
            }
            menu.Items.Add(item);
        }
        button.Click += (_, _) => menu.IsOpen = true;
        parameters.Children.Add(button);
    }

    /// <summary>菜单项：左边是画出来的示意，右边是名字。光看一条 30px 的线分不清点线还是点划线。</summary>
    private static Border StyleRow(UIElement sample, string label) => new()
    {
        Child = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new Border
                {
                    Width = 56, Height = 20, Child = sample,
                    VerticalAlignment = VerticalAlignment.Center
                },
                new TextBlock
                {
                    Text = label, Margin = new Thickness(10, 0, 0, 0), FontSize = 12.5,
                    VerticalAlignment = VerticalAlignment.Center
                }
            }
        }
    };

    /// <summary>
    /// 自检用：把箭头 / 线型菜单里的行单独画出来。弹出层是独立窗口，抓不到，
    /// 只能把同一套 StyleRow 摊开渲染，核对示意是否正确。
    /// </summary>
    internal static FrameworkElement MenuPreview()
    {
        var panel = new StackPanel { Width = 230, Background = Paper };
        panel.Children.Add(new TextBlock
        {
            Text = "箭头样式", FontSize = 10.5, Foreground = Subtle, Margin = new Thickness(12, 10, 12, 4)
        });
        foreach (ArrowStyle style in Enum.GetValues<ArrowStyle>())
            panel.Children.Add(new Border
            {
                Child = StyleRow(ArrowSample(style, 48, 18), ArrowNames[(int)style]),
                Padding = new Thickness(8, 4, 16, 4)
            });
        panel.Children.Add(new TextBlock
        {
            Text = "线条样式", FontSize = 10.5, Foreground = Subtle, Margin = new Thickness(12, 12, 12, 4)
        });
        foreach (var (name, dash) in new (string, DashStyle)[]
                 {
                     ("实线", DashStyles.Solid), ("虚线", DashStyles.Dash), ("点线", DashStyles.Dot),
                     ("点划线", DashStyles.DashDot), ("双点划线", DashStyles.DashDotDot)
                 })
            panel.Children.Add(new Border
            {
                Child = StyleRow(LineSample(dash), name),
                Padding = new Thickness(8, 4, 16, 4)
            });
        return panel;
    }
    private void MaskKind()    {
        var button = Param(Chevroned(MosaicIcon()), "遮盖方式", 44);
        var menu = new ContextMenu { PlacementTarget = toolbar, Placement = PlacementMode.Top, VerticalOffset = -6, Style = Theme("CaptureMenu") };
        menu.Items.Add(StyleItem("马赛克", MosaicIcon(), () => SelectTool(Tool.Mosaic), tool == Tool.Mosaic));
        menu.Items.Add(StyleItem("模糊", BlurIcon(), () => SelectTool(Tool.Blur), tool == Tool.Blur));
        menu.Items.Add(StyleItem("智能擦除", InpaintIcon(), () => SelectTool(Tool.Inpaint), tool == Tool.Inpaint));
        button.Click += (_, _) => menu.IsOpen = true;
        parameters.Children.Add(button);
    }

    /// <summary>菜单项和别处一致：左边图形，右边名字。</summary>
    private MenuItem StyleItem(string name, UIElement icon, Action action, bool active)
    {
        var item = new MenuItem
        {
            Header = StyleRow(icon, name),
            Style = Theme("CaptureMenuItem"), Padding = new Thickness(8, 4, 16, 4)
        };
        System.Windows.Automation.AutomationProperties.SetName(item, name);
        item.Click += (_, _) => action();
        if (active)
        {
            item.Background = Tint;
            item.Foreground = Accent;
        }
        return item;
    }

    private void AddMode(Func<bool> read, Action<bool> apply)
    {
        var box = Param(BoxSelectIcon(), "", 32);
        var free = Param(BrushIcon(read()), "", 32);

        void Sync()
        {
            bool brushNow = read();
            box.Foreground = brushNow ? Ink : Accent;
            box.Background = brushNow ? Brushes.Transparent : Tint;
            box.ToolTip = brushNow ? "切到框选模式" : "框选模式（当前）";
            free.Content = BrushIcon(brushNow);
            free.Foreground = brushNow ? Accent : Ink;
            free.Background = brushNow ? Tint : Brushes.Transparent;
            free.ToolTip = brushNow ? "笔刷模式（当前）" : "切到笔刷模式";
        }

        box.Click += (_, _) => { apply(false); Sync(); Refresh(); };
        free.Click += (_, _) => { apply(true); Sync(); Refresh(); };
        Sync();
        parameters.Children.Add(box);
        parameters.Children.Add(free);
    }

    private void AddWidth() => AddNumber("线宽", () => thickness, 1, 64, value => thickness = value, _ => WidthIcon());

    private void LineStyle()
    {
        var button = Param(Chevroned(LineSample(dash)), "线条样式 · " + LineName(dash), 48);
        var menu = new ContextMenu { PlacementTarget = toolbar, Placement = PlacementMode.Top, VerticalOffset = -6, Style = Theme("CaptureMenu") };
        foreach (var (name, style) in new (string, DashStyle)[]
                 {
                     ("实线", DashStyles.Solid), ("虚线", DashStyles.Dash), ("点线", DashStyles.Dot),
                     ("点划线", DashStyles.DashDot), ("双点划线", DashStyles.DashDotDot)
                 })
        {
            DashStyle choice = style;
            string label = name;
            var item = new MenuItem
            {
                Header = StyleRow(LineSample(choice), label),
                Style = Theme("CaptureMenuItem"), Padding = new Thickness(8, 4, 16, 4)
            };
            System.Windows.Automation.AutomationProperties.SetName(item, label);
            item.Click += (_, _) =>
            {
                dash = choice;
                button.Content = Chevroned(LineSample(dash));
                button.ToolTip = "线条样式 · " + label;
                Refresh();
            };
            if (choice == dash)
            {
                item.Background = Tint;
                item.Foreground = Accent;
            }
            menu.Items.Add(item);
        }
        button.Click += (_, _) => menu.IsOpen = true;
        parameters.Children.Add(button);
    }

    private void Palette()
    {
        parameters.Children.Add(new Border
        {
            Width = 1, Height = 20, Background = Hairline, Margin = new Thickness(7, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        var frames = new List<(Color Swatch, Border Frame)>();
        var swatches = new[] { Color.FromRgb(211, 70, 43), Color.FromRgb(228, 193, 91),
                Color.FromRgb(110, 171, 95), Color.FromRgb(95, 144, 224), Color.FromRgb(25, 26, 27), Colors.White }
            .Where(swatch => swatch != color).Prepend(color);
        foreach (Color swatch in swatches)
        {
            Color pick = swatch;
            var box = new Border
            {
                Background = new SolidColorBrush(pick), CornerRadius = new CornerRadius(7), Width = 20, Height = 20,
                BorderThickness = new Thickness(1), BorderBrush = pick == Colors.White ? Hairline : Brushes.Transparent
            };
            var frame = new Border
            {
                Child = box, CornerRadius = new CornerRadius(10), Padding = new Thickness(2),
                BorderThickness = new Thickness(1.5), BorderBrush = pick == color ? Accent : Brushes.Transparent
            };
            frames.Add((pick, frame));
            var button = Param(frame, pick == Colors.White ? "白色" : pick.ToString(), 28);
            button.Click += (_, _) =>
            {
                color = pick;
                foreach (var entry in frames)
                    entry.Frame.BorderBrush = entry.Swatch == pick ? Accent : Brushes.Transparent;
                ApplySelectedColor();
                Refresh();
            };
            parameters.Children.Add(button);
        }
        var plus = new TextBlock
        {
            Text = "＋", FontSize = 13, Foreground = Subtle, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var custom = Param(plus, "自定义颜色", 28);
        custom.Click += (_, _) =>
        {
            using var picker = new System.Windows.Forms.ColorDialog();
            picker.Color = System.Drawing.Color.FromArgb(color.R, color.G, color.B);
            if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                return;
            color = Color.FromRgb(picker.Color.R, picker.Color.G, picker.Color.B);
            foreach (var entry in frames)
                entry.Frame.BorderBrush = Brushes.Transparent;
            ApplySelectedColor();
            Refresh();
        };
        parameters.Children.Add(custom);
    }

    private void AddNumber(string label, Func<double> read, double min, double max, Action<double> apply,
        Func<double, UIElement> icon, double width = 46)
    {
        var number = new TextBlock
        {
            Text = read().ToString("0"), FontSize = 11.5, Foreground = Ink,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), MinWidth = 12
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(Bare(icon(read())));
        row.Children.Add(number);
        var button = Param(row, $"{label} {number.Text}", width);
        button.Click += (_, _) => Tune(button, label, read(), min, max, value =>
        {
            apply(value);
            number.Text = value.ToString("0");
            button.ToolTip = $"{label} {number.Text}";
        });
        parameters.Children.Add(button);
    }

    private void Tune(Button anchor, string label, double value, double min, double max,
        Action<double> apply, bool refreshParameters = false)
    {
        var valueText = new TextBlock { Text = value.ToString("0"), Foreground = Accent, FontSize = 13 };
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
        DockPanel.SetDock(valueText, Dock.Right);
        heading.Children.Add(valueText);
        heading.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = Ink });
        var slider = new Slider
        {
            Minimum = min, Maximum = max, Value = value, Width = 170,
            TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 8
        };
        var content = new StackPanel { Margin = new Thickness(11), Children = { heading, slider } };
        var flyout = new Popup
        {
            PlacementTarget = anchor, Placement = PlacementMode.Top, StaysOpen = false,
            AllowsTransparency = true, VerticalOffset = -6, Child = Strip(content)
        };
        slider.ValueChanged += (_, change) =>
        {
            apply(change.NewValue);
            valueText.Text = change.NewValue.ToString("0");
            Refresh();
        };
        flyout.Closed += (_, _) =>
        {
            if (refreshParameters)
                SelectTool(tool);
        };
        slider.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape || e.Key == Key.Enter)
            {
                flyout.IsOpen = false;
                e.Handled = true;
            }
        };
        flyout.IsOpen = true;
        slider.Focus();
    }

    private static Style Theme(string key) => (Style)Application.Current.Resources[key];

    private static Border Strip(Panel content) => new()
    {
        Child = content, CornerRadius = new CornerRadius(12), Background = Paper,
        BorderBrush = Hairline, BorderThickness = new Thickness(1), Padding = new Thickness(5, 4, 5, 4),
        Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = .23 }
    };

    private static FrameworkElement Divider() => new Border
    {
        Height = 22, Width = 1, Background = Hairline, Margin = new Thickness(4, 0, 4, 0),
        VerticalAlignment = VerticalAlignment.Center
    };

    private Button IconButton(FontFamily font, int glyph, string label, string tip, Action? action)
    {
        var button = Control(null, tip, action);
        Adorn(button, font, glyph, label);
        button.Width = label.Length > 2 ? 54 : 45;
        button.Height = 48;
        button.Padding = new Thickness(1, 2, 1, 2);
        return button;
    }

    private static void Adorn(Button button, FontFamily font, int glyph, string label,
        double iconSize = 19, double labelSize = 11.5)
    {
        button.Content = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    // Mdl2（Segoe MDL2 Assets）是系统字体，码位原样用；自家图标走代号翻译。
                    Text = font == Icons ? IconGlyph.Text(glyph) : char.ConvertFromUtf32(glyph),
                    FontFamily = font, FontSize = iconSize,
                    HorizontalAlignment = HorizontalAlignment.Center
                },
                new TextBlock
                {
                    Text = label, FontSize = labelSize, FontWeight = FontWeights.Medium, Margin = new Thickness(0, 3, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            }
        };
    }

    /// <summary>识别与翻译合并成一个按钮，左键直接文字识别，右键弹出其它识别方式。</summary>
    private Button RecognizeButton()
    {
        var button = IconButton(Icons, 0xe9ce, "识别", "文字识别；右键可选翻译、表格、二维码等", null);
        var menu = new ContextMenu { PlacementTarget = toolbar, Placement = PlacementMode.Top, VerticalOffset = -6, Style = Theme("CaptureMenu") };
        menu.Items.Add(new MenuItem { Header = "识别与翻译", IsEnabled = false, Style = Theme("CaptureMenuItem") });
        foreach (var (label, action) in new (string, Action)[]
                 {
                     ("文字识别", () => Recognize("文字识别")),
                     ("图片翻译", () => Recognize("图片翻译")),
                     ("表格识别", () => Recognize("表格识别")),
                     ("二维码识别", () => Recognize("二维码识别")),
                     ("公式识别", () => Recognize("公式识别")),
                     ("文档识别", () => Recognize("文档识别"))
                 })
            menu.Items.Add(Item(label, () => Run(action)));
        button.Click += (_, _) => Run(() => Recognize("文字识别"));
        button.MouseRightButtonUp += (_, e) => { menu.IsOpen = true; e.Handled = true; };
        return button;
    }

    private Button MoreButton(IReadOnlyDictionary<string, Func<FrameworkElement>> slots, bool recording = false, bool annotationOnly = false)
    {
        var button = IconButton(Icons, 0xe65c, "更多", "更多导出与批量操作", null);
        var menu = new ContextMenu
        {
            PlacementTarget = button, Placement = PlacementMode.Custom, Style = Theme("CaptureMenu"),
            CustomPopupPlacementCallback = PlaceMoreMenu
        };
        foreach (var slot in ToolbarLayout.Order.Where(slot => ToolbarLayout.IsInMore(slot.Id) && slots.ContainsKey(slot.Id)))
        {
            if (slot.Id == "regionOptions") { menu.Items.Add(RegionOptions(button)); continue; }
            if (slot.Id == "arrangeMarks")
            {
                var arrange = new MenuItem { Header = "排列全部标注", Style = Theme("CaptureMenuItem") };
                foreach (var (label, action) in ArrangementActions())
                    arrange.Items.Add(Item(label, () => Run(action)));
                menu.Items.Add(arrange);
                continue;
            }
            var element = slots[slot.Id]();
            var toolButton = element as Button ?? (element as Panel)?.Children.OfType<Button>().FirstOrDefault();
            if (toolButton == null)
                continue;
            var labelText = slot.Id switch
            {
                "measure" => "测量距离和角度  M",
                "measureScale" => "设置比例尺",
                "pixelZoom" => "像素放大镜  Z",
                "editOverlay" => "编辑覆盖译文",
                "delete" when recording => "清空",
                _ => slot.Name
            };
            var entry = Item(labelText, () => toolButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            menu.Opened += (_, _) => entry.IsEnabled = toolButton.IsEnabled;
            menu.Items.Add(entry);
        }
        if (recording || annotationOnly)
            menu.Items.Add(Item("全部清除标注", () => Run(ClearMarks)));
        button.Click += (_, _) => menu.IsOpen = true;
        return button;
    }

    private (string Label, Action Action)[] ArrangementActions() =>
        new[] { "左对齐", "顶对齐", "水平等距", "垂直等距" }
            .Select(op => (op, (Action)(() => ArrangeMarks(op)))).ToArray();

    private MenuItem RegionOptions(Button button)
    {
        var selectionOptions = new MenuItem { Header = "选区设置", Style = Theme("CaptureMenuItem") };
        selectionOptions.Items.Add(Item("圆角…", () => Tune(button, "圆角", rounding, 0, 120, value => rounding = value)));
        var aspect = Item("锁定宽高比", () =>
        {
            ratio = ratio > 0 ? 0 : selection.Width / selection.Height;
            Refresh();
        });
        selectionOptions.SubmenuOpened += (_, _) => aspect.Header = ratio > 0 ? "解除宽高比锁定" : "锁定宽高比";
        selectionOptions.Items.Add(aspect);
        selectionOptions.Items.Add(Item("阴影…", () => Tune(button, "阴影宽度", shadow, 0, 50, value => { shadow = value; border = 0; })));
        selectionOptions.Items.Add(Item("边框…", () => Tune(button, "边框宽度", border, 0, 50, value => { border = value; shadow = 0; })));
        selectionOptions.Items.Add(Item("清除边框和阴影", () => { border = shadow = 0; Refresh(); }));
        selectionOptions.Items.Add(Item("刷新截图  F5", ReloadCapture));
        return selectionOptions;
    }

    private Button RegionButton()
    {
        var button = IconButton(Mdl2, 0xe713, "选区设置", "圆角、比例、阴影、边框与刷新", null);
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = PlaceMoreMenu, Style = Theme("CaptureMenu") };
        var options = RegionOptions(button);
        var items = options.Items.Cast<MenuItem>().ToArray();
        options.Items.Clear();
        foreach (var item in items) menu.Items.Add(item);
        menu.Opened += (_, _) => items[1].Header = ratio > 0 ? "解除宽高比锁定" : "锁定宽高比";
        button.Click += (_, _) => menu.IsOpen = true;
        return button;
    }

    private static CustomPopupPlacement[] PlaceMoreMenu(Size popup, Size target, Point offset)
    {
        double x = (target.Width - popup.Width) / 2;
        return [
            new CustomPopupPlacement(new Point(x, -popup.Height - 8), PopupPrimaryAxis.Horizontal),
            new CustomPopupPlacement(new Point(x, target.Height + 8), PopupPrimaryAxis.Horizontal)
        ];
    }

    private Button MenuText(string label, string name, params (string Label, Action Action)[] items) =>
        Menu(Control(label + "  ⌄", name, null), items);

    private Button Menu(Button button, (string Label, Action Action)[] items)
    {
        var menu = new ContextMenu { PlacementTarget = toolbar, Placement = PlacementMode.Top, VerticalOffset = -6, Style = Theme("CaptureMenu") };
        foreach (var (label, action) in items)
            menu.Items.Add(Item(label, () => Run(action)));
        button.Click += (_, _) => menu.IsOpen = true;
        return button;
    }

    private static MenuItem Item(string label, Action action)
    {
        var item = new MenuItem { Header = label, Style = Theme("CaptureMenuItem") };
        item.Click += (_, _) => action();
        return item;
    }

    private Button Control(object? content, string label, Action? action)
    {
        var button = new Button
        {
            Content = content, ToolTip = label, Height = 34, Padding = new Thickness(8, 0, 8, 0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Ink,
            Style = Theme("CaptureButton"), VerticalAlignment = VerticalAlignment.Center
        };
        System.Windows.Automation.AutomationProperties.SetName(button, label);
        if (action != null)
            button.Click += (_, _) => Run(action);
        return button;
    }
}
