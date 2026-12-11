using System.Linq;
using System.Text.RegularExpressions;

namespace Kakapia;

internal static class TranslationLanguages
{
    private static readonly (string Name, string Code)[] Entries =
    [
        ("中文", "zh"), ("英文", "en"), ("日语", "ja"), ("韩语", "ko"),
        ("俄语", "ru"), ("法语", "fr"), ("德语", "de"), ("西班牙语", "es"),
        ("葡萄牙语", "pt")
    ];

    internal static string[] Names { get; } = Entries.Select(entry => entry.Name).ToArray();

    internal const string Auto = "自动识别";
    internal static string[] Sources { get; } = [Auto, .. Names];
    internal static string NormalizeSource(string? name) => Names.Contains(name) ? name! : Auto;
    internal static string SourceCode(string? name) => NormalizeSource(name) == Auto ? "auto" : Code(name);

    internal static string Normalize(string? name) => Names.Contains(name) ? name! : "中文";

    internal static string Code(string? name) =>
        Entries.First(entry => entry.Name == Normalize(name)).Code;

    internal static string MyMemoryPair(string text, string target, string sourceCode = "auto")
    {
        string source = sourceCode != "auto" ? (sourceCode == "zh" ? "zh-CN" : sourceCode)
            : Regex.IsMatch(text, @"[\u3040-\u30ff]") ? "ja"
            : Regex.IsMatch(text, @"[\uac00-\ud7af]") ? "ko"
            : Regex.IsMatch(text, @"\p{IsCyrillic}") ? "ru"
            : Regex.IsMatch(text, @"[\u3400-\u9fff]") ? "zh-CN" : "en";
        return source + "|" + (target == "zh" ? "zh-CN" : target);
    }
}
