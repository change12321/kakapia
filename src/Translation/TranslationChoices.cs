using System;
using System.Linq;

namespace Kakapia;

internal sealed record TranslationChoice(string Id, string Name, TranslateBackend Backend, ApiProfile? Profile = null)
{
    internal DesktopSettings Apply(DesktopSettings settings) => Profile is { } profile
        ? settings with { Translator = Backend, ApiBase = profile.Base, ApiKey = profile.Key,
            ChatModel = profile.ChatModel, VisionModel = profile.VisionModel }
        : settings with { Translator = Backend };

    internal DesktopSettings ForBackTranslation(DesktopSettings settings, string source, string target)
        => Apply(settings with { SourceLanguage = target, TargetLanguage = source });

    public override string ToString() => Name;
}

internal static class TranslationChoices
{
    private const string ProfilePrefix = "profile:";

    internal static TranslationChoice[] Available(DesktopSettings settings) =>
    [
        .. RemoteServices.Providers(false).Select(provider =>
            new TranslationChoice(provider.Id, provider.Name, Enum.Parse<TranslateBackend>(provider.Id))),
        .. settings.ApiProfiles.Select(profile =>
            new TranslationChoice(ProfilePrefix + profile.Name, profile.Name + " · API 方案", TranslateBackend.OpenAI, profile))
    ];

    internal static string[] SelectedIds(DesktopSettings settings) =>
        settings.TextTranslationServices?.Distinct(StringComparer.Ordinal).ToArray() ?? [settings.Translator.ToString()];

    internal static DesktopSettings ForSingleMode(DesktopSettings settings, bool replace)
    {
        // 替换翻译可以单独指定译文语种；没指定就跟着默认目标语种走。
        if (replace && TranslationLanguages.Names.Contains(settings.ReplaceTargetLanguage))
            settings = settings with { TargetLanguage = settings.ReplaceTargetLanguage };
        string? id = replace ? settings.ReplaceTranslationService : settings.ScreenTranslationService;
        if (string.IsNullOrEmpty(id))
            return settings;
        var choice = Available(settings).FirstOrDefault(item => item.Id == id)
            ?? throw new InvalidOperationException("此功能指定的服务已被移除，请到「设置 → 识别与翻译」重新选择。");
        return choice.Apply(settings);
    }

    internal static DesktopSettings ChangeProfileReference(DesktopSettings settings, string from, string? to)
    {
        string oldId = ProfilePrefix + from;
        string? newId = to == null ? null : ProfilePrefix + to;
        string? Update(string? id) => id == oldId ? newId : id;
        return settings with
        {
            TextTranslationServices = settings.TextTranslationServices?
                .Select(Update).OfType<string>().Distinct(StringComparer.Ordinal).ToList(),
            FallbackService = Update(settings.FallbackService),
            ReplaceTranslationService = to == null ? settings.ReplaceTranslationService : Update(settings.ReplaceTranslationService),
            ScreenTranslationService = to == null ? settings.ScreenTranslationService : Update(settings.ScreenTranslationService)
        };
    }
}
