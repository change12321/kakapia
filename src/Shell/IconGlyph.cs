using System.Collections.Generic;

namespace Kakapia;

/// <summary>
/// 图标字形表。
///
/// 1.0.0 用的是 PixPin 的私有图标字体，字形落在 Unicode 私有区（0xE600–0xEF3C），
/// 那是别人家的资产，不能随开源仓库分发，所以 1.0.1 换成 MIT 许可的 Tabler Icons。
///
/// 换字体时不想把几十处调用点的数字全改一遍，就保留原来的码位当「代号」，
/// 统一在这里翻译成 Tabler 的码位；各视图只管传代号，字体名只在这一处指定。
/// </summary>
internal static class IconGlyph
{
    /// <summary>新图标字体（Assets/tabler-icons.ttf，MIT）。字体内部 family 名为 tabler-icons。</summary>
    internal const string Family = "./Assets/#tabler-icons";

    /// <summary>映射表里没有的代号统一落到这个字形，凸一眼就能发现漏配。</summary>
    internal const int Fallback = 0xF00C;       // tabler: help

    // 五个翻译入口各用一个不同的图标，别再五张卡长一个样。
    internal const int Translate = 0xEBBE;      // language
    internal const int Selection = 0xEE6D;      // cursor-text
    internal const int Replace = 0xEBC7;        // replace
    internal const int FullScreen = 0xEAEA;     // maximize
    internal const int Website = 0xEB54;        // world

    /// <summary>旧 PixPin 码位 → Tabler Icons 码位。</summary>
    private static readonly Dictionary<int, int> Legacy = new()
    {
        [0xe600] = 0xec40,      // 直线 / line
        [0xe603] = 0xeb04,      // 画笔 / pencil
        [0xe604] = 0xea6b,      // 椭圆 / circle
        [0xe607] = 0xea7a,      // 复制 / copy
        [0xe608] = 0xeb8b,      // 橡皮 / eraser
        [0xe60f] = 0xeaba,      // 马赛克 / grid-dots
        [0xe611] = 0xebc5,      // 文字 / typography
        [0xe613] = 0xed37,      // 矩形 / rectangle
        [0xe617] = 0xec9c,      // 贴图 / pin
        [0xe61a] = 0xead8,      // 长截图 / layout-rows
        [0xe61d] = 0xeb62,      // 保存 / device-floppy
        [0xe620] = 0xf015,      // 序号 / numbers
        [0xe623] = 0xec01,      // 工具条拖拽把手 / grip-vertical
        [0xe62a] = 0xea24,      // 箭头 / arrow-up-right
        [0xe62e] = 0xeb55,      // 取消 / x
        [0xe62f] = 0xeb22,      // 隐私提示 / shield-check
        [0xe63b] = 0xfd4c,      // 素材库 / library
        [0xe640] = 0xeb7c,      // 圆角 / border-radius
        [0xe645] = 0xef8c,      // 模糊 / blur
        [0xe647] = 0xed30,      // 比例 / aspect-ratio
        [0xe65c] = 0xea95,      // 更多 / dots
        [0xe65d] = 0xea5f,      // 下拉箭头 / chevron-down
        [0xe66b] = 0xeb13,      // 刷新 / refresh
        [0xe691] = 0xeaad,      // 打开目录 / folder
        [0xe694] = 0xebd6,      // 快捷键 / keyboard
        [0xe695] = 0xeb20,      // 设置 / settings
        [0xe69c] = 0xf201,      // 区域截图 / screenshot
        [0xe693] = 0xeba1,      // 表格 / table
        [0xe6a6] = 0xebcb,      // 智能去除 / wand
        [0xe6ba] = Translate,   // 翻译 / language
        [0xe6df] = 0xeb1c,      // 搜索 / search
        [0xe6e4] = 0xef3f,      // 高亮 / highlight
        [0xe7a6] = 0xed22,      // 录屏 / video
        [0xe831] = 0xef08,      // 水印 / writing
        [0xe848] = 0xeb56,      // 放大镜 / zoom-in
        [0xe8c0] = 0xea41,      // 边框 / border-outer
        [0xe9ce] = 0xf204       // 识别 / text-recognition
    };

    /// <summary>代号 → 实际字形。表里没有的原样返回，方便直接传 Tabler 码位。</summary>
    internal static int Resolve(int code) => Legacy.TryGetValue(code, out int glyph) ? glyph : code;

    /// <summary>五个翻译入口的图标，自检按这张表核对字形是否存在。</summary>
    internal static readonly int[] TranslationIcons = [Translate, Selection, Replace, FullScreen, Website];

    /// <summary>代号 → 可直接塞进 TextBlock.Text 的字符串。</summary>
    internal static string Text(int code) => char.ConvertFromUtf32(Resolve(code));

    /// <summary>自检用：这个代号有没有配错（表里没有、也不是 Tabler 的码位）。</summary>
    internal static bool Known(int code) => Legacy.ContainsKey(code);
}
