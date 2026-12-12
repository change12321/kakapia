using System;
using System.IO;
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

    private static string FilePath => Path.Combine(UserData.Root, "languages.txt");
    private static (string Name, string Code)[] custom = Load();
    internal static string[] Names { get; private set; } = Entries.Concat(custom).Select(entry => entry.Name).ToArray();
    internal static string CustomText => string.Join(Environment.NewLine, custom.Select(x => x.Name + "=" + x.Code));

    internal static (string Name, string Code)[] Parse(string text)
    {
        var list = new System.Collections.Generic.List<(string Name, string Code)>();
        foreach (string line in text.Split(['\n', ';', '；'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = line.Split('=', StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || !Regex.IsMatch(pair[0], @"^[\p{L}\p{M}0-9 ()（）-]{1,24}$") ||
                !Regex.IsMatch(pair[1], @"^[a-zA-Z]{2,3}(-[a-zA-Z0-9]{2,8}){0,2}$") ||
                pair[0] == Auto || Entries.Concat(list).Any(x => x.Name == pair[0] || x.Code.Equals(pair[1], StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"语言格式错误或重复：{line}。示例：意大利语=it");
            list.Add((pair[0], pair[1]));
        }
        return list.ToArray();
    }

    private static (string Name, string Code)[] Load()
    {
        try { return File.Exists(FilePath) ? Parse(File.ReadAllText(FilePath)) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return []; }
    }

    internal static void SaveCustom(string text, DesktopSettings settings)
    {
        var next = Parse(text);
        var names = Entries.Concat(next).Select(x => x.Name).ToArray();
        if (new[] {settings.TargetLanguage, settings.SourceLanguage, settings.ReplaceTargetLanguage}
            .Any(n => Names.Contains(n) && !names.Contains(n)))
            throw new InvalidOperationException("请先切换正在使用的语种，再删除该语言。");
        Directory.CreateDirectory(UserData.Root);
        string temp = FilePath + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, FilePath, true);
        custom = next;
        Names = names;
        Sources = [Auto, .. names];
    }

    internal const string Auto = "自动识别";
    internal static string[] Sources { get; private set; } = [Auto, .. Names];
    internal static string NormalizeSource(string? name) => Names.Contains(name) ? name! : Auto;
    internal static string SourceCode(string? name) => NormalizeSource(name) == Auto ? "auto" : Code(name);

    internal static string Normalize(string? name) => Names.Contains(name) ? name! : "中文";

    internal static string Code(string? name) =>
        Entries.Concat(custom).First(entry => entry.Name == Normalize(name)).Code;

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
