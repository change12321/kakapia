using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace Kakapia;

/// <summary>一套 OpenAI 兼容连接：地址、密钥、两个模型名。切换方案整组恢复。</summary>
internal sealed record ApiProfile(string Name, string Base = "", string Key = "",
    string ChatModel = "", string VisionModel = "");

internal sealed record HotkeyBinding(uint Modifiers, int Key)
{
    internal bool Enabled => Key != 0;
    internal string Label => DesktopSettings.Label(Modifiers, Key);
}

internal sealed record DesktopSettings
{
    internal static readonly string SettingsFile = Path.Combine(UserData.Root, "desktop.json");

    internal static string TrayBindingsFile => Path.Combine(Path.GetDirectoryName(SettingsFile)!, "tray-hotkeys.txt");

    private const string DefaultsProperty = "ExplicitDefaultsVersion";
    private const string ProtectionProperty = "CredentialProtection";
    private const string ProtectionVersion = "DPAPI-CurrentUser-v1";
    private static readonly string[] CredentialFields =
    [
        nameof(ApiKey), nameof(VisionApiKey), nameof(DeepLKey), nameof(BaiduAppId), nameof(BaiduKey),
        nameof(YoudaoAppKey), nameof(YoudaoSecret), nameof(TencentSecretId),
        nameof(TencentSecretKey), nameof(OcrSpaceKey), nameof(GoogleVisionKey), nameof(MicrosoftKey)
    ];

    public uint Modifiers { get; init; } = 3;
    public int VirtualKey { get; init; } = 0x41;
    public Dictionary<TranslationAction, HotkeyBinding> TranslationHotkeys { get; init; } = [];
    public List<string>? TextTranslationServices { get; init; }
    public bool FollowSystem { get; init; }
    public bool WindowRecognition { get; init; } = true;
    public bool CaptureLens { get; init; }
    public bool RecordSound { get; init; }
    public bool RecordClicks { get; init; }
    public bool RecordKeys { get; init; }
    public bool RecordCountdown { get; init; }
    public bool RecordLens { get; init; }
    public bool AutoOpenQrLinks { get; init; }
    public bool KeepSearchIndex { get; init; }
    public int RecordingFps { get; init; } = 30;
    public int RecordingMbps { get; init; } = 8;
    public int AudioOffsetMs { get; init; }
    public bool HardwareVideo { get; init; }
    public string? FallbackService { get; init; }
    public bool GuideCompleted { get; init; }
    public bool CheckForUpdates { get; init; }
    public bool WordLookup { get; init; }
    public string? ReplaceTranslationService { get; init; }
    /// <summary>替换翻译用的目标语种；空串表示跟随默认 TargetLanguage。</summary>
    public string ReplaceTargetLanguage { get; init; } = "";
    /// <summary>翻译专业领域；只在走大模型时拼进提示词。</summary>
    public string TranslationDomain { get; init; } = TranslationDomains.General;
    public string? ScreenTranslationService { get; init; }
    public string? SourceLanguage { get; init; }
    public int PerformanceMode { get; init; } = 2;
    public bool OpenDashboard { get; init; } = true;
    /// <summary>界面主题：dark / light。默认沿用原来的深色。</summary>
    public string Theme { get; init; } = "dark";
    internal static string PicturesDirectory
    {
        get
        {
            string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures, Environment.SpecialFolderOption.DoNotVerify);
            return string.IsNullOrWhiteSpace(pictures)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures")
                : pictures;
        }
    }

    public string SaveDirectory { get; init; } = Path.Combine(PicturesDirectory, "kakapia");
    [JsonIgnore] public bool SaveDirectoryChosen { get; init; }
    [JsonIgnore] public OcrBackend? ChosenOcr { get; init; }
    [JsonIgnore] public TranslateBackend? ChosenTranslator { get; init; }

    internal static OcrBackend AvailableOcr(OcrBackend engine) =>
        engine == OcrBackend.WeChat && !WeChatOcrEngine.Installed ? OcrBackend.Paddle : engine;

    public OcrBackend Ocr { get; init; } = AvailableOcr(OcrBackend.WeChat);
    public TranslateBackend Translator { get; init; } = TranslateBackend.ICiba;
    public TranslateLayout Layout { get; init; } = TranslateLayout.Overlay;

    public string ApiBase { get; init; } = "";
    public string ApiKey { get; init; } = "";
    public string ChatModel { get; init; } = "";
    public string VisionModel { get; init; } = "";
    /// <summary>视觉模型仅在地址相同时可沿用文本接口密钥。</summary>
    public string VisionApiBase { get; init; } = "";
    public string VisionApiKey { get; init; } = "";
    public string DeepLKey { get; init; } = "";
    /// <summary>微软翻译（Azure Translator）：密钥 + 区域。全局资源区域可留空。</summary>
    public string MicrosoftKey { get; init; } = "";
    public string MicrosoftRegion { get; init; } = "";
    /// <summary>翻译窗口默认用段落对照视图。</summary>
    public bool ParagraphCompare { get; init; }
    public string TargetLanguage { get; init; } = "中文";
    public string ChineseGlossary { get; init; } = "";

    /// <summary>多套 OpenAI 兼容配置，切换时整组恢复，互不覆盖。</summary>
    public List<ApiProfile> ApiProfiles { get; init; } = [];
    public string ActiveProfile { get; init; } = "";
    /// <summary>视觉模型那一栏选中的方案；空表示沿用文本接口。</summary>
    public string ActiveVisionProfile { get; init; } = "";

    /// <summary>截图保存格式：png / jpg / webp，和质量（1–100，仅 jpg/webp 生效）。</summary>
    public string ImageFormat { get; init; } = "png";
    public int ImageQuality { get; init; } = 92;
    public bool KeepClipboard { get; init; }
    public int ClipboardKeep { get; init; } = 20;

    // 各家云服务的凭证，只存在本机配置文件里
    public string BaiduAppId { get; init; } = "";
    public string BaiduKey { get; init; } = "";
    public string YoudaoAppKey { get; init; } = "";
    public string YoudaoSecret { get; init; } = "";
    public string TencentSecretId { get; init; } = "";
    public string TencentSecretKey { get; init; } = "";
    public string OcrSpaceKey { get; init; } = "";
    public string GoogleVisionKey { get; init; } = "";
    public string GoogleVisionUrl { get; init; } = "https://vision.googleapis.com";
    public string MTranServerUrl { get; init; } = "http://127.0.0.1:8989";
    public string ProxyUrl { get; init; } = "";

    internal HotkeyBinding TranslationHotkey(TranslationAction action) =>
        TranslationHotkeys.TryGetValue(action, out var binding) && binding is { Modifiers: <= 7, Key: >= 0 and <= 255 }
            ? binding : DefaultTranslationHotkey(action);

    internal static HotkeyBinding DefaultTranslationHotkey(TranslationAction action) => new(1, action switch
    {
        TranslationAction.Open => 'Q',
        TranslationAction.Selection => 'W',
        _ => 'E'
    });

    public string Shortcut => Label(Modifiers, VirtualKey);

    public static string Label(uint modifiers, int key)
    {
        if (key == 0)
            return "未设置";
        string letter = new KeyConverter().ConvertToString(KeyInterop.KeyFromVirtualKey(key)) ?? "?";
        return ((modifiers & 2) != 0 ? "Ctrl+" : "") + ((modifiers & 1) != 0 ? "Alt+" : "")
            + ((modifiers & 4) != 0 ? "Shift+" : "") + letter;
    }

    public static DesktopSettings Read() => Read(SettingsFile);

    internal static DesktopSettings Read(string path)
    {
        bool migrate = false;
        DesktopSettings? loaded = null;
        try
        {
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject data)
            {
                migrate = !data.TryGetPropertyValue(ProtectionProperty, out var protection);
                if (!migrate)
                {
                    if (protection?.GetValue<string>() != ProtectionVersion)
                        throw new CryptographicException("无法识别配置的凭证加密格式。");
                }
                PruneHotkeys(data);
                if (!migrate)
                {
                    TransformCredentials(data, UnprotectCredential);
                }

                var value = data.Deserialize<DesktopSettings>();
                if (value != null && value.Modifiers <= 7 && value.VirtualKey is >= 0 and <= 255)
                {
                    bool legacy = !data.ContainsKey(DefaultsProperty);
                    OcrBackend? chosenOcr = data.ContainsKey(nameof(Ocr)) && Enum.IsDefined(value.Ocr)
                        && (!legacy || value.Ocr != OcrBackend.WeChat) ? value.Ocr : null;
                    bool previousBlankDefault = legacy && value.Translator == TranslateBackend.OpenAI
                        && string.IsNullOrWhiteSpace(value.ApiBase) && string.IsNullOrWhiteSpace(value.ActiveProfile)
                        && string.IsNullOrWhiteSpace(value.ApiKey) && string.IsNullOrWhiteSpace(value.ChatModel);
                    TranslateBackend? chosenTranslator = data.ContainsKey(nameof(Translator)) && Enum.IsDefined(value.Translator)
                        && value.Translator is not (TranslateBackend.MTranServer or TranslateBackend.Yandex)
                        && !previousBlankDefault ? value.Translator : null;
                    bool directoryChosen = data.ContainsKey(nameof(SaveDirectory)) && !string.IsNullOrWhiteSpace(value.SaveDirectory)
                        && Path.IsPathFullyQualified(value.SaveDirectory)
                        && (!legacy || !string.Equals(Path.TrimEndingDirectorySeparator(value.SaveDirectory),
                            Path.Combine(PicturesDirectory, "截图工具"), StringComparison.OrdinalIgnoreCase));
                    loaded = value with
                    {
                        Ocr = AvailableOcr(chosenOcr ?? OcrBackend.WeChat),
                        Translator = chosenTranslator ?? TranslateBackend.ICiba,
                        ChosenOcr = chosenOcr,
                        ChosenTranslator = chosenTranslator,
                        SaveDirectoryChosen = directoryChosen,
                        SaveDirectory = directoryChosen ? value.SaveDirectory : Path.Combine(PicturesDirectory, "kakapia"),
                        // 旧版默认开启，升级后请用户在设置里明确选择。
                        KeepClipboard = !migrate && value.KeepClipboard,
                        Layout = value.Layout == TranslateLayout.Panels ? TranslateLayout.Panels : TranslateLayout.Overlay,
                        ApiProfiles = FilterProfiles(value),
                        TargetLanguage = TranslationLanguages.Normalize(value.TargetLanguage),
                        TranslationDomain = Limit(value.TranslationDomain, 24),
                        ReplaceTargetLanguage = TranslationLanguages.Names.Contains(value.ReplaceTargetLanguage)
                            ? value.ReplaceTargetLanguage : "",
                        TranslationHotkeys = value.TranslationHotkeys ?? [],
                        SourceLanguage = TranslationLanguages.NormalizeSource(value.SourceLanguage),
                        ImageFormat = NormalizeFormat(value.ImageFormat),
                        ImageQuality = Math.Clamp(value.ImageQuality, 30, 100),
                        Theme = value.Theme == "light" ? "light" : "dark"
                    };
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A missing or unreadable settings file uses the first-run defaults.
        }
        if (loaded != null)
        {
            if (migrate)
                loaded.Save(path);
            return loaded;
        }

        return new DesktopSettings
        {
            Ocr = WeChatOcrEngine.Installed ? OcrBackend.WeChat : OcrBackend.Paddle,
            ApiProfiles = DefaultProfiles()
        };
    }

    public static string NormalizeFormat(string? format) => format?.ToLowerInvariant() switch
    {
        "jpg" or "jpeg" => "jpg",
        "bmp" => "bmp",
        _ => "png"
    };

    /// <summary>内置两套只是起始配置，用户能改名、加自己的、调顺序。</summary>
    public static List<ApiProfile> DefaultProfiles() =>
    [
        new("DeepSeek", "https://api.deepseek.com/v1"),
        new("OpenAI", "https://api.openai.com/v1")
    ];

    private static List<ApiProfile> FilterProfiles(DesktopSettings settings)
    {
        var profiles = settings.ApiProfiles?.Where(profile => profile !=
            new ApiProfile("硅基流动", "https://api.siliconflow.cn/v1")
            || profile.Name == settings.ActiveProfile).ToList();
        return profiles is { Count: > 0 } ? profiles : DefaultProfiles();
    }

    public void Save() => Save(SettingsFile);

    internal void Save(string path)
    {
        var data = JsonSerializer.SerializeToNode(this)!.AsObject();
        data[DefaultsProperty] = 1;
        if (ChosenOcr.HasValue) data[nameof(Ocr)] = (int)ChosenOcr.Value;
        else data.Remove(nameof(Ocr));
        if (ChosenTranslator.HasValue) data[nameof(Translator)] = (int)ChosenTranslator.Value;
        else data.Remove(nameof(Translator));
        if (!SaveDirectoryChosen) data.Remove(nameof(SaveDirectory));
        TransformCredentials(data, ProtectCredential);
        data[ProtectionProperty] = ProtectionVersion;

        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $"desktop-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, data.ToJsonString());
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    /// <summary>
    /// 旧配置里可能还留着已经删掉的功能热键（比如 1.0.2 去掉的全屏/网页翻译）。
    /// 枚举里没有的键会让反序列化直接抛异常、整份配置退回默认，所以先把它们剔掉。
    /// </summary>
    /// <summary>自定义的专业方向：去掉首尾空白、压掉换行、限长，空串按通用处理。</summary>
    private static string Limit(string? value, int max)
    {
        string text = (value ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();
        return text.Length <= max ? text : text[..max];
    }
    private static void PruneHotkeys(JsonObject data)
    {
        if (data[nameof(TranslationHotkeys)] is not JsonObject hotkeys)
            return;
        foreach (string key in hotkeys.Select(pair => pair.Key).ToArray())
        {
            if (!Enum.TryParse<TranslationAction>(key, out _))
                hotkeys.Remove(key);
        }
    }
    private static void TransformCredentials(JsonObject data, Func<string, string> transform)    {
        foreach (string field in CredentialFields)
            TransformCredential(data, field, transform);

        if (data[nameof(ApiProfiles)] is JsonArray profiles)
            foreach (var entry in profiles)
                if (entry is JsonObject profile)
                    TransformCredential(profile, nameof(ApiProfile.Key), transform);
    }

    private static void TransformCredential(JsonObject data, string name, Func<string, string> transform)
    {
        if (data[name] is JsonValue value && value.GetValue<string>() is { Length: > 0 } credential)
            data[name] = transform(credential);
    }

    private static string ProtectCredential(string value) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null,
            DataProtectionScope.CurrentUser));

    private static string UnprotectCredential(string value)
    {
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value), null,
                DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            throw new CryptographicException("无法解密凭证，请用保存该配置的 Windows 用户打开。", ex);
        }
    }
}
