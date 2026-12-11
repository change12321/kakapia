using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Kakapia;

internal enum ThemeKind { Dark, Light }

/// <summary>
/// 深浅两套主题的切换器。
///
/// 界面里的颜色都从这里发出：启动时把一套画刷按名字塞进 Application.Resources，
/// 页面只引用名字。切换主题时不去替换资源字典，而是直接改那些画刷的 Color ——
/// 已经引用过它们的控件（包括代码里临时拼出来的卡片）会一起重绘，
/// 省掉整棵视图树重建，也不会把正在点的按钮换成另一个对象。
///
/// 画刷必须在这里用代码建，不能写在 XAML 里：编译进 BAML 的 Freezable 会被冻结，
/// 冻结之后 Color 就设不进去了，主题只能切一半。
/// </summary>
internal static class Theme
{
    internal static ThemeKind Mode { get; private set; } = ThemeKind.Dark;

    internal static bool IsLight => Mode == ThemeKind.Light;

    private sealed record Swatch(string Key, string Dark, string Light);

    private sealed record StopSpec(double Offset, string Dark, string Light);

    private sealed record GradientSpec(string Key, bool Radial, StopSpec[] Stops);

    private sealed record EffectSpec(string Key, string Dark, double DarkOpacity, string Light,
        double LightOpacity, double Blur, double Depth);

    /// <summary>颜色主表：键 →（深色, 浅色）。页面里只引用键，别写死色值。</summary>
    private static readonly Swatch[] Palette =
    [
        // 表面层级：由外到内依次抬升
        new("SurfaceWindow", "#0B0C10", "#F5F6FA"),
        new("SurfaceInset", "#0F1116", "#F0F2F7"),
        new("SurfacePanel", "#12141A", "#FFFFFF"),
        new("SurfaceSoft", "#171A22", "#F4F5F9"),
        new("SurfaceHover", "#1A1D26", "#EDEFF7"),
        new("SurfaceActive", "#1C2030", "#E5E8F6"),
        new("SegActive", "#232837", "#FFFFFF"),

        // 分割线 / 描边
        new("LineHair", "#1D2029", "#ECEFF4"),
        new("LineSoft", "#222532", "#E2E6EF"),
        new("LineMid", "#2C3247", "#CFD5E3"),
        new("LineStrong", "#3D4460", "#B4BCCE"),

        // 文字层级
        new("Ink", "#EDEFF5", "#14161C"),
        new("Ink2", "#DDE1EC", "#2B303D"),
        new("Ink3", "#8A91A4", "#5A6275"),
        new("Ink4", "#6C7386", "#5F6779"),
        new("Ink5", "#5A6070", "#757D8F"),
        new("CapInk", "#B7BDCE", "#4E5566"),

        // 品牌紫
        new("Accent", "#8B7BFF", "#6C5CE7"),
        new("AccentText", "#B9AFFF", "#5346C9"),
        new("AccentDeep", "#5867E0", "#5546DB"),
        new("AccentTint", "#1D2338", "#EDEBFE"),
        new("AccentTint2", "#252B49", "#E3E0FE"),
        new("AccentLine", "#2A2F49", "#DBD7FB"),
        new("OnAccent", "#FFFFFF", "#FFFFFF"),

        // 首页主视觉里的示意窗口
        new("MockWindow", "#171A26", "#FFFFFF"),
        new("MockLine", "#232840", "#E9ECF3"),
        new("MockLineStrong", "#2E3450", "#DBDFEA"),
        new("MockDot", "#3B4157", "#C7CDDA"),
        new("MockSelection", "#1D2340", "#EAE7FF"),
        new("MockChip", "#22273B", "#F1F3F8"),
        new("MockText", "#8B93AD", "#6D7587"),
        new("MockHandle", "#EDEFF5", "#6C5CE7"),

        // 语义色
        new("Success", "#5FD08A", "#12915A"),
        new("SuccessBright", "#4ADE80", "#16A34A"),
        new("SuccessInk", "#5F8A6E", "#0E7F50"),
        new("SuccessTint", "#16261C", "#E7F8EF"),
        new("SuccessLine", "#1F3A2A", "#BEE9D3"),
        new("Warn", "#F5B54B", "#A9700F"),
        new("WarnInk", "#B09A5F", "#8A6418"),
        new("WarnTint", "#2A2214", "#FDF4E4"),
        new("WarnLine", "#45361F", "#F0DDB6"),
        new("Teal", "#68D3C4", "#0F9488"),
        new("TealTint", "#16292A", "#E2F6F3"),
        new("Pink", "#E290E2", "#A845A8"),
        new("PinkTint", "#2C2030", "#FAE9FA"),
        new("Blue", "#7FA6D8", "#2C6FD1"),
        new("BlueTint", "#1B2334", "#E8F0FC"),

        // 控件零件
        new("SliderThumb", "#E8ECF5", "#FFFFFF"),
        new("SwitchKnob", "#8B91A1", "#FFFFFF"),
        new("ScrollThumb", "#3A4050", "#C2C9D8"),
        new("ScrollThumbHover", "#4C5473", "#A8B0C4"),
        new("TooltipBg", "#1B1E2A", "#FFFFFF"),
        new("TooltipLine", "#2C3247", "#E2E6EF"),

        // 截图、贴图编辑和录屏共用的标注工具条。
        new("CaptureInk", "#E7EBF4", "#202A39"),
        new("CaptureMuted", "#A4AFBF", "#5B687B"),
        new("CaptureBlue", "#A8C3FF", "#2169E7"),
        new("CaptureTint", "#263A60", "#E7F0FF"),
        new("CaptureBorder", "#384252", "#DFE6EF"),
        new("CapturePaper", "#1C212C", "#FCFDFF"),
        new("CaptureWell", "#151922", "#F3F6FB"),
        new("CaptureHoverLine", "#7091C5", "#91AEDE"),

        // 浮窗：截图后弹出的识别/录屏卡片。深色下压图好看，浅色下别弄得像块黑板
        new("FloatSurface", "#14171F", "#FFFFFF"),
        new("FloatBorder", "#2E3545", "#E2E6EF"),
        new("FloatInk", "#E7EBF4", "#14161C"),
        new("FloatMuted", "#8B93A5", "#5A6275"),
        new("FloatDivider", "#2B3140", "#E9ECF2"),
        new("FloatField", "#0F1218", "#F4F5F9"),
        new("FloatInputLine", "#262C39", "#DFE3EC"),
        new("FloatBtn", "#1B202A", "#F4F5F9"),
        new("FloatGhostLine", "#2C3342", "#E2E6EF"),
        new("FloatGhostHover", "#232A37", "#E9ECF4"),
        new("FloatBox", "#0F1218", "#FFFFFF"),
        new("FloatBoxLine", "#2E3546", "#CFD5E3"),
        new("FloatBoxHover", "#4A5470", "#B4BCCE"),
        new("FloatAccent", "#4F5BD5", "#5B4FD8"),
        new("FloatAccentHover", "#5F6BE0", "#6C5CE7"),
        new("FloatRow", "#151821", "#FFFFFF"),
        new("FloatRowLine", "#222733", "#E9ECF3"),
        new("FloatRowActive", "#1D222F", "#F0EFFD"),
        new("FloatRowActiveLine", "#333C55", "#BEB6F6"),
        new("FloatPane", "#0D1016", "#F1F3F8")
    ];

    private static readonly GradientSpec[] Gradients =
    [
        new("AccentGradient", false,
        [
            new(0, "#5A6BE0", "#5B4DD6"),
            new(1, "#8A6CF0", "#7C5CE8")
        ]),
        new("HeroWash", false,
        [
            new(0, "#1B1F36", "#F2F1FE"),
            new(0.6, "#151827", "#F7F7FD"),
            new(1, "#11131C", "#FCFCFF")
        ]),
        new("TileGlow", false,
        [
            new(0, "#22263C", "#F6F5FF"),
            new(1, "#161922", "#F2F4FA")
        ]),
        // 背景里那两团晕开的紫光，外圈透明
        new("WashLeft", true,
        [
            new(0, "#5A6BE0", "#8F82FF"),
            new(1, "#005A6BE0", "#008F82FF")
        ]),
        new("WashRight", true,
        [
            new(0, "#8A6CF0", "#A99BFF"),
            new(1, "#008A6CF0", "#00A99BFF")
        ]),
        new("FloatBackdrop", false,
        [
            new(0, "#1A1E2A", "#FCFDFF"),
            new(1, "#11141C", "#F1F3F9")
        ])
    ];

    /// <summary>阴影：白发紫光、黑投影，浅色底上都得收着点。</summary>
    private static readonly EffectSpec[] Effects =
    [
        new("PrimaryGlow", "#5A6BE0", 0.5, "#6C5CE7", 0.3, 24, 5),
        new("PopShadow", "#000000", 0.65, "#1B2438", 0.16, 30, 6)
    ];

    private sealed class GradientSlot(string key, GradientBrush brush, Color[] dark, Color[] light)
    {
        internal string Key { get; } = key;
        internal GradientBrush Brush { get; } = brush;
        internal Color[] Dark { get; } = dark;
        internal Color[] Light { get; } = light;
    }

    private sealed class EffectSlot(string key, DropShadowEffect effect, Color dark, double darkOpacity,
        Color light, double lightOpacity)
    {
        internal string Key { get; } = key;
        internal DropShadowEffect Effect { get; } = effect;
        internal Color Dark { get; } = dark;
        internal double DarkOpacity { get; } = darkOpacity;
        internal Color Light { get; } = light;
        internal double LightOpacity { get; } = lightOpacity;
    }

    private static readonly Dictionary<string, SolidColorBrush> brushes = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Color> darkColors = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Color> lightColors = new(StringComparer.Ordinal);
    private static readonly List<GradientSlot> gradientSlots = [];
    private static readonly List<EffectSlot> effectSlots = [];

    private static GradientBrush CreateGradient(bool radial)
    {
        if (radial)
            return new RadialGradientBrush();
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        return brush;
    }

    /// <summary>深色色值 → 资源键，代码里按 RGB 取画刷时用。</summary>
    private static readonly Dictionary<uint, string> byRgb = new();

    /// <summary>色板里没有的临时颜色，自己单独缓存一份。</summary>
    private static readonly Dictionary<uint, SolidColorBrush> custom = new();

    private static bool built;

    /// <summary>代码里拼界面时取画刷：能对上色板就返回共享的那把，跟着主题一起变色。</summary>
    internal static SolidColorBrush Brush(byte r, byte g, byte b)
    {
        Build();
        uint rgb = Rgb(Color.FromRgb(r, g, b));
        if (byRgb.TryGetValue(rgb, out string? key) && brushes.TryGetValue(key, out var themed))
            return themed;

        if (!custom.TryGetValue(rgb, out var brush))
        {
            var dark = Color.FromRgb(r, g, b);
            brush = new SolidColorBrush(IsLight ? Invert(dark) : dark);
            custom[rgb] = brush;
        }
        return brush;
    }

    /// <summary>按名字取色板里的共享画刷：代码里拼界面时用它，切主题会跟着变。</summary>
    internal static Brush Named(string key)
    {
        Build();
        return brushes.TryGetValue(key, out var brush) ? brush : Brushes.Transparent;
    }

    /// <summary>桌面色：浮窗底色渐变这类需要自己拼画刷的地方用。</summary>
    internal static Brush Gradient(string key)
    {
        Build();
        foreach (var slot in gradientSlots)
            if (slot.Key == key)
                return slot.Brush;
        return Brushes.Transparent;
    }

    internal static void Apply(ThemeKind mode)
    {
        Build();
        Mode = mode;
        bool light = mode == ThemeKind.Light;

        // 母版画刷是代码里的界面在用，先改它们
        foreach (var (key, brush) in brushes)
            brush.Color = light ? lightColors[key] : darkColors[key];

        foreach (var slot in gradientSlots)
        {
            var source = light ? slot.Light : slot.Dark;
            for (int i = 0; i < slot.Brush.GradientStops.Count && i < source.Length; i++)
                slot.Brush.GradientStops[i].Color = source[i];
        }

        foreach (var slot in effectSlots)
        {
            slot.Effect.Color = light ? slot.Light : slot.Dark;
            slot.Effect.Opacity = light ? slot.LightOpacity : slot.DarkOpacity;
        }

        foreach (var (rgb, brush) in custom)
        {
            var dark = FromRgb(rgb);
            brush.Color = light ? Invert(dark) : dark;
        }

        Publish();
    }

    /// <summary>
    /// 往应用资源里放一份冻结的副本。
    /// XAML 那边用 DynamicResource 引用这些键，资源一换就重新取，界面跟着换肤；
    /// 资源字典会把放进去的 Freezable 封成只读，所以母版留在自己手里，只有副本进去。
    /// </summary>
    private static void Publish()
    {
        if (Application.Current is not { } app)
            return;

        var resources = app.Resources;
        foreach (var (key, brush) in brushes)
        {
            var copy = brush.Clone();
            copy.Freeze();
            resources[key] = copy;
        }

        foreach (var slot in gradientSlots)
        {
            var copy = slot.Brush.Clone();
            copy.Freeze();
            resources[slot.Key] = copy;
        }

        foreach (var slot in effectSlots)
        {
            var copy = slot.Effect.Clone();
            copy.Freeze();
            resources[slot.Key] = copy;
        }
    }

    /// <summary>把两套色值做成共享画刷放进应用资源，只在首次用到时建一次。</summary>
    private static void Build()
    {
        if (built || Application.Current is not { } app)
            return;
        built = true;

        foreach (var swatch in Palette)
        {
            var brush = new SolidColorBrush(Parse(swatch.Dark));
            brushes[swatch.Key] = brush;
            darkColors[swatch.Key] = brush.Color;
            lightColors[swatch.Key] = Parse(swatch.Light);
            byRgb.TryAdd(Rgb(brush.Color), swatch.Key);
        }

        foreach (var spec in Gradients)
        {
            GradientBrush brush = CreateGradient(spec.Radial);
            var dark = new Color[spec.Stops.Length];
            var light = new Color[spec.Stops.Length];
            for (int i = 0; i < spec.Stops.Length; i++)
            {
                dark[i] = Parse(spec.Stops[i].Dark);
                light[i] = Parse(spec.Stops[i].Light);
                brush.GradientStops.Add(new GradientStop(dark[i], spec.Stops[i].Offset));
            }
            gradientSlots.Add(new GradientSlot(spec.Key, brush, dark, light));
        }

        foreach (var spec in Effects)
        {
            var effect = new DropShadowEffect
            {
                Color = Parse(spec.Dark),
                Opacity = spec.DarkOpacity,
                BlurRadius = spec.Blur,
                ShadowDepth = spec.Depth
            };
            effectSlots.Add(new EffectSlot(spec.Key, effect, Parse(spec.Dark), spec.DarkOpacity,
                Parse(spec.Light), spec.LightOpacity));
        }

        Publish();
    }

    private static uint Rgb(Color color) => ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;

    private static Color FromRgb(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static Color Parse(string value) => (Color)ColorConverter.ConvertFromString(value)!;

    /// <summary>
    /// 色板里没登记的颜色：保持色相，按深色明度反推一个浅色明度。
    /// 正常路径走不到这里，留作兜底，免得以后新加的颜色在浅色下瞎眼。
    /// </summary>
    private static Color Invert(Color color)
    {
        (double hue, double saturation, double lightness) = ToHsl(color);
        if (saturation < 0.12)
            return FromHsl(hue, 0.06, Math.Clamp(0.95 - lightness * 0.92, 0.06, 0.95));
        return FromHsl(hue, Math.Clamp(saturation * 0.88, 0, 1), Math.Clamp(0.62 - (lightness - 0.5) * 0.9, 0.16, 0.72));
    }

    private static (double Hue, double Saturation, double Lightness) ToHsl(Color color)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double lightness = (max + min) / 2;
        double delta = max - min;
        if (delta < 0.0001)
            return (0, 0, lightness);
        double saturation = delta / (1 - Math.Abs(2 * lightness - 1));
        double hue = max == r ? ((g - b) / delta + (g < b ? 6 : 0))
            : max == g ? ((b - r) / delta + 2)
            : ((r - g) / delta + 4);
        return (hue / 6, saturation, lightness);
    }

    private static Color FromHsl(double hue, double saturation, double lightness)
    {
        double chroma = (1 - Math.Abs(2 * lightness - 1)) * saturation;
        double section = hue * 6;
        double second = chroma * (1 - Math.Abs(section % 2 - 1));
        (double r, double g, double b) = section switch
        {
            < 1 => (chroma, second, 0d),
            < 2 => (second, chroma, 0d),
            < 3 => (0d, chroma, second),
            < 4 => (0d, second, chroma),
            < 5 => (second, 0d, chroma),
            _ => (chroma, 0d, second)
        };
        double offset = lightness - chroma / 2;
        return Color.FromRgb(
            (byte)Math.Round(Math.Clamp(r + offset, 0, 1) * 255),
            (byte)Math.Round(Math.Clamp(g + offset, 0, 1) * 255),
            (byte)Math.Round(Math.Clamp(b + offset, 0, 1) * 255));
    }
}
