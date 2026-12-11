namespace Kakapia;

/// <summary>
/// 翻译的「专业领域」。走大模型（OpenAI 兼容接口）时会把一句领域约束拼进 system prompt；
/// 云端机翻接口（百度 / 有道 / DeepL / 谷歌）本身没有这个参数，那边只当提示，不起作用。
/// </summary>
internal static class TranslationDomains
{
    internal const string General = "通用";

    internal static readonly string[] Names = [General, "计算机", "医学", "法律", "金融", "工程", "学术"];

    /// <summary>拼进提示词的领域约束；通用或空返回空串，自定义的方向给一句通用约束。</summary>
    internal static string Prompt(string? name)
    {
        string value = (name ?? "").Trim();
        if (value.Length == 0 || value == General)
            return "";
        string known = Known(value);
        if (known.Length > 0)
            return known;
        return $"按「{value}」领域的术语习惯和语体翻译，专有名词、编号与代码保持原样。";
    }

    private static string Known(string name) => name switch
    {
        "计算机" => "按计算机/软件领域习惯翻译，代码、命令、函数名与标识符保持原样。",
        "医学" => "按医学/临床术语翻译，药名、剂量、检查项与缩写保持原样。",
        "法律" => "按法律文书语体翻译，条款编号、当事人与专有名词保持原样。",
        "金融" => "按金融/财报语体翻译，金额、比率、股票与币种代码保持原样。",
        "工程" => "按工程技术语体翻译，规格、公差、单位与图纸标注保持原样。",
        "学术" => "按学术论文语体翻译，术语前后一致，公式与引用保持原样。",
        _ => ""
    };
}
