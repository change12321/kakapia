using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kakapia;

internal enum OcrBackend
{
    Paddle = 0,
    Vision = 2,
    Baidu = 3,
    Tencent = 4,
    OcrSpace = 5,
    Youdao = 6,
    GoogleVision = 7,
    WeChat = 8
}

internal enum TranslateBackend
{
    MyMemory = 0,
    OpenAI = 2,
    DeepL = 3,
    Baidu = 4,
    Youdao = 5,
    Google = 6,
    Microsoft = 7,
    Transmart = 8,
    Yandex = 9,
    ICiba = 10,
    MTranServer = 11,
    TencentCloud = 12
}

internal enum TranslateLayout { Overlay, Panels }

/// <summary>设置页里的一张服务卡片：属于识别还是翻译、要填哪几个字段。</summary>
internal sealed record ProviderField(string Label, string Key, bool Secret, string Hint);

internal sealed record ProviderInfo(bool IsOcr, string Id, string Name, string Tag, string Description,
    string Accent, IReadOnlyList<ProviderField> Fields);

/// <summary>
/// 内置的识别 / 翻译服务，全部直连：
/// 识别用随包的 PaddleOCR，或任意云 OCR / 视觉模型；
/// 翻译走免费直连（MyMemory、腾讯交互、谷歌、金山）、
/// 需要密钥的云（百度、有道、腾讯云、DeepL）或任意 OpenAI 兼容接口。
/// 不依赖任何本机第三方程序。
/// </summary>
internal static class RemoteServices
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(45) };
    private static readonly HttpClient Memo = new() { Timeout = TimeSpan.FromSeconds(15) };

    // ---------- 服务目录：设置页照着这个渲染卡片 ----------

    private static readonly ProviderField TencentId = new("SecretId", "TencentSecretId", false, "腾讯云访问密钥 ID");
    private static readonly ProviderField TencentSecret = new("SecretKey", "TencentSecretKey", true, "腾讯云访问密钥 Key");
    private static readonly ProviderField YoudaoKey = new("AppKey", "YoudaoAppKey", false, "有道智云应用 ID");
    private static readonly ProviderField YoudaoSecret = new("AppSecret", "YoudaoAppSecret", true, "有道智云应用密钥");

    private static readonly ProviderField BaiduId = new("API Key", "BaiduAppId", false, "百度智能云应用的 API Key");
    private static readonly ProviderField BaiduSecret = new("Secret Key", "BaiduKey", true, "和 API Key 一起在百度智能云创建");

    // 顺序就是卡片顺序：自定义接口 → 内置 / 免费能直接用的 → 需要自己申请密钥的。
    private static readonly ProviderInfo[] OcrProviders =
    [
        new(false, nameof(OcrBackend.Vision), "视觉模型", "走你的接口",
            "走你的接口，无坐标", "#8B7BFF", []),
        new(false, nameof(OcrBackend.Paddle), "内置 PaddleOCR", "离线",
            "离线，带每行坐标", "#5B8DEF", []),
        new(false, nameof(OcrBackend.WeChat), "微信 OCR", "离线自带",
            "随包引擎，中文最准", "#07C160", []),
        new(false, nameof(OcrBackend.OcrSpace), "OCR.Space", "免费额度",
            "每月免费 2.5 万次", "#F2683C", [new("API Key", "OcrSpaceKey", true, "在 ocr.space 免费注册")]),
        new(false, nameof(OcrBackend.Baidu), "百度 OCR", "需密钥",
            "中文最稳，带坐标", "#2C6FD1", [BaiduId, BaiduSecret]),
        new(false, nameof(OcrBackend.Tencent), "腾讯 OCR", "需密钥",
            "印刷体，带坐标", "#1D8CE0", [TencentId, TencentSecret]),
        new(false, nameof(OcrBackend.Youdao), "有道 OCR", "需密钥",
            "通用文字，带坐标", "#D93B3B", [YoudaoKey, YoudaoSecret]),
        new(false, nameof(OcrBackend.GoogleVision), "谷歌 OCR", "需密钥",
            "需能访问谷歌", "#4285F4",
            [new("接口地址", "GoogleVisionUrl", false, "默认 https://vision.googleapis.com"),
             new("API Key", "GoogleVisionKey", true, "Google Cloud 控制台的 API 密钥")])
    ];

    private static readonly ProviderInfo[] TranslateProviders =
    [
        new(true, nameof(TranslateBackend.OpenAI), "自定义接口", "走你的接口",
            "任意兼容模型", "#8B7BFF", []),
        new(true, nameof(TranslateBackend.MyMemory), "MyMemory", "免费",
            "免费公共接口，需联网", "#4B9E7B", []),
        new(true, nameof(TranslateBackend.Transmart), "腾讯翻译", "免费",
            "免费，易被网络拦", "#1D8CE0", []),
        new(true, nameof(TranslateBackend.Google), "谷歌翻译", "免费",
            "免费，国内需填代理", "#4285F4", []),
        new(true, nameof(TranslateBackend.ICiba), "金山词霸", "免费",
            "免费，短句偏词典", "#C8452F", []),
        new(true, nameof(TranslateBackend.Baidu), "百度翻译", "需密钥",
            "稳，需开放平台密钥", "#2C6FD1", [BaiduId, BaiduSecret]),
        new(true, nameof(TranslateBackend.Youdao), "有道翻译", "需密钥",
            "多语种，需智云密钥", "#D93B3B", [YoudaoKey, YoudaoSecret]),
        new(true, nameof(TranslateBackend.TencentCloud), "腾讯云翻译", "需密钥",
            "需腾讯云密钥", "#1D8CE0", [TencentId, TencentSecret]),
        new(true, nameof(TranslateBackend.Microsoft), "微软翻译", "需密钥",
            "Azure 免费层 200 万字符/月", "#0078D4",
            [new("微软密钥", "MicrosoftKey", true, "Azure 门户 → 翻译资源 → 密钥与终结点"),
             new("区域", "MicrosoftRegion", false, "如 eastasia；全局资源可留空")]),
        new(true, nameof(TranslateBackend.DeepL), "DeepL", "需密钥",
            "质量最好，免费版 :fx", "#0F2B46", [new("DeepL 密钥", "DeepLKey", true, "免费版以 :fx 结尾")])
    ];

    internal static IReadOnlyList<ProviderInfo> Providers(bool ocr) => ocr ? OcrProviders : TranslateProviders;

    internal static ProviderInfo Provider(TranslateBackend backend) =>
        TranslateProviders.FirstOrDefault(item => item.Id == backend.ToString())
        ?? TranslateProviders.First(item => item.Id == nameof(TranslateBackend.OpenAI));

    internal static ProviderInfo Provider(OcrBackend backend) => OcrProviders.First(item => item.Id == backend.ToString());

    internal static string TranslatorName(TranslateBackend backend) => Provider(backend).Name;


    internal static string OcrName(OcrBackend backend) => Provider(backend).Name;

    /// <summary>按字段名取值，设置页与就绪判断共用。</summary>
    internal static string FieldValue(DesktopSettings settings, string key) => key switch
    {
        "BaiduAppId" => settings.BaiduAppId,
        "BaiduKey" => settings.BaiduKey,
        "YoudaoAppKey" => settings.YoudaoAppKey,
        "YoudaoAppSecret" => settings.YoudaoSecret,
        "TencentSecretId" => settings.TencentSecretId,
        "TencentSecretKey" => settings.TencentSecretKey,
        "OcrSpaceKey" => settings.OcrSpaceKey,
        "GoogleVisionKey" => settings.GoogleVisionKey,
        "GoogleVisionUrl" => settings.GoogleVisionUrl,
        "MTranServerUrl" => settings.MTranServerUrl,
        "DeepLKey" => settings.DeepLKey,
        "MicrosoftKey" => settings.MicrosoftKey,
        "MicrosoftRegion" => settings.MicrosoftRegion,
        _ => ""
    };

    internal static DesktopSettings WithField(DesktopSettings settings, string key, string value) => key switch
    {
        "BaiduAppId" => settings with { BaiduAppId = value },
        "BaiduKey" => settings with { BaiduKey = value },
        "YoudaoAppKey" => settings with { YoudaoAppKey = value },
        "YoudaoAppSecret" => settings with { YoudaoSecret = value },
        "TencentSecretId" => settings with { TencentSecretId = value },
        "TencentSecretKey" => settings with { TencentSecretKey = value },
        "OcrSpaceKey" => settings with { OcrSpaceKey = value },
        "GoogleVisionKey" => settings with { GoogleVisionKey = value },
        "GoogleVisionUrl" => settings with { GoogleVisionUrl = value },
        "MTranServerUrl" => settings with { MTranServerUrl = value },
        "DeepLKey" => settings with { DeepLKey = value },
        "MicrosoftKey" => settings with { MicrosoftKey = value },
        "MicrosoftRegion" => settings with { MicrosoftRegion = value },
        _ => settings
    };

    // ---------- 就绪判断：给设置页显示「还缺什么」 ----------

    /// <summary>当前识别方式所缺的配置项；返回空串表示可以直接用。</summary>
    internal static string OcrRequirement(DesktopSettings settings)
    {
        var missing = settings.Ocr == OcrBackend.Vision ? MissingVision(settings) : new List<string>();
        foreach (var field in Provider(settings.Ocr).Fields)
            if (FieldValue(settings, field.Key).Trim().Length == 0 && !missing.Contains(field.Label))
                missing.Add(field.Label);
        return Join(missing);
    }

    /// <summary>当前翻译方式所缺的配置项；免费直连的几家返回空串（要联网）。</summary>
    internal static string TranslateRequirement(DesktopSettings settings)
    {
        var missing = settings.Translator == TranslateBackend.OpenAI ? MissingChat(settings) : new List<string>();
        foreach (var field in Provider(settings.Translator).Fields)
            if (FieldValue(settings, field.Key).Trim().Length == 0 && !missing.Contains(field.Label))
                missing.Add(field.Label);
        return Join(missing);
    }

    private static List<string> MissingChat(DesktopSettings settings)
    {
        var missing = new List<string>();
        string baseUrl = settings.ApiBase.Trim();
        if (baseUrl.Length == 0)
            missing.Add("接口地址");
        else if (settings.ApiKey.Trim().Length == 0 && !IsLocalEndpoint(baseUrl))
            missing.Add("API Key");
        return missing;
    }

    /// <summary>
    /// 本机或局域网地址不需要密钥：Ollama、LM Studio、llama.cpp、MTransServer 都是这种。
    /// 公网服务才要求 Key。
    /// </summary>
    internal static bool IsLocalEndpoint(string baseUrl)
    {
        string url = baseUrl.Trim();
        if (url.Length == 0)
            return false;
        if (!url.Contains("://", StringComparison.Ordinal))
            url = "http://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;
        string host = uri.Host.ToLowerInvariant();
        if (host is "localhost" or "127.0.0.1" or "::1" or "0.0.0.0" or "host.docker.internal"
            || host.EndsWith(".local", StringComparison.Ordinal))
            return true;
        if (!System.Net.IPAddress.TryParse(host, out var address))
            return false;
        if (System.Net.IPAddress.IsLoopback(address))
            return true;
        byte[] bytes = address.GetAddressBytes();
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && bytes.Length == 4)
            return bytes[0] == 10
                || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 169 && bytes[1] == 254);
        return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal;
    }

    private static List<string> MissingVision(DesktopSettings settings)
    {
        var (address, key) = VisionEndpoint(settings);
        var missing = MissingChat(settings with { ApiBase = address, ApiKey = key });
        if (settings.VisionModel.Trim().Length == 0)
            missing.Add("视觉模型名");
        return missing;
    }

    private static string Join(List<string> items) => string.Join("、", items);

    // ---------- 实际调用 ----------

    internal static Task<string> TranslateAsync(DesktopSettings settings, string text, Action<string>? progress = null) => settings.Translator switch
    {
        TranslateBackend.OpenAI => ChatAsync(settings, settings.ChatModel,
            new object[]
            {
                new { role = "system", content = TranslatePrompt(settings) + Term(settings,text,true) },
                new { role = "user", content = text }
            }, "翻译接口", "文本模型", progress),
        TranslateBackend.DeepL => DeepLAsync(settings, text),
        TranslateBackend.MyMemory => MyMemoryAsync(settings, text),
        TranslateBackend.TencentCloud => Cloud.TencentTranslate(settings, text),
        _ => Cloud.Translate(settings, text)
    };

    /// <summary>识别：Paddle 在本机跑，视觉模型只回文字，其它云服务回文字 + 每行坐标。</summary>
    internal static async Task<OcrReading> OcrAsync(DesktopSettings settings, BitmapSource image)
    {
        if (settings.Ocr == OcrBackend.Vision)
            return new OcrReading(await VisionAsync(settings, image).ConfigureAwait(false), []);
        if (settings.Ocr == OcrBackend.WeChat)
        {
            var local = await WeChatOcrEngine.RecognizeAsync(image).ConfigureAwait(false);
            return await OcrRepair.RepairAsync(local, image).ConfigureAwait(false);
        }
        if (settings.Ocr == OcrBackend.Paddle)
            throw new InvalidOperationException("PaddleOCR 在本机运行，不需要远程接口。");
        return await Cloud.Recognize(settings, image).ConfigureAwait(false);
    }

    /// <summary>自检用：用一张小样图真跑一次识别，返回一句人话结果。</summary>
    internal static async Task<string> CheckOcrAsync(DesktopSettings settings, BitmapSource sample)
    {
        if (settings.Ocr == OcrBackend.Paddle)
            return "内置 PaddleOCR 离线运行，无需联网";
        if (settings.Ocr == OcrBackend.WeChat)
        {
            if (!WeChatOcrEngine.Installed)
                throw new InvalidOperationException(WeChatOcrEngine.MissingHint);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var local = await WeChatOcrEngine.RecognizeAsync(sample).ConfigureAwait(true);
            return $"{WeChatOcrEngine.State()}，试读「{Short(local.Text.Replace('\n', ' '), 16)}」（{watch.ElapsedMilliseconds} ms）";
        }
        if (settings.Ocr == OcrBackend.Vision)
        {
            string text = await VisionAsync(settings, sample).ConfigureAwait(true);
            return $"视觉模型已连通，试读「{Short(text.Replace('\n', ' '), 16)}」";
        }
        var reading = await Cloud.Recognize(settings, sample).ConfigureAwait(true);
        if (reading.Text.Trim().Length == 0)
            throw new InvalidOperationException($"{OcrName(settings.Ocr)} 已连通，但样图没读出文字。");
        return $"{OcrName(settings.Ocr)} 已连通，试读「{Short(reading.Text.Replace('\n', ' '), 16)}」";
    }

    /// <summary>自检用：真发一次 hello，验证密钥、地址、模型名三层都对。</summary>
    internal static async Task<string> CheckTranslateAsync(DesktopSettings settings)
    {
        string sample = (await TranslateAsync(settings, "hello").ConfigureAwait(true)).Trim();
        if (sample.Length == 0)
            throw new InvalidOperationException($"{TranslatorName(settings.Translator)} 返回了空译文。");
        return $"{TranslatorName(settings.Translator)} 已连通，hello → {Short(sample, 14)}";
    }

    /// <summary>
    /// 实际翻译只请求用户选中的服务。
    /// </summary>
    private static readonly AsyncLocal<CancellationToken> requestCancellation = new();
    internal static CancellationToken RequestCancellation => requestCancellation.Value;

    internal static async Task<string> TranslateSelectedAsync(DesktopSettings settings, string text,
        CancellationToken cancellation = default, Action<string>? onFallback = null,
        Lazy<Task<string>>? sharedFallback = null, DesktopSettings? defaults = null, Action<string>? progress = null)
    {
        cancellation.ThrowIfCancellationRequested();
        if (Term(settings,text) is { } term) return term;
        try { return await TranslateOnce(settings, text, cancellation, progress).ConfigureAwait(false); }
        catch (Exception primary) when (!cancellation.IsCancellationRequested && !string.IsNullOrEmpty(settings.FallbackService))
        {
            cancellation.ThrowIfCancellationRequested();
            var choice = TranslationChoices.Available(settings).FirstOrDefault(x => x.Id == settings.FallbackService);
            if (choice == null) throw;
            var backup = choice.Apply(defaults ?? settings);
            if (backup.Translator == settings.Translator && backup.ApiBase == settings.ApiBase && backup.ChatModel == settings.ChatModel && backup.ApiKey == settings.ApiKey) throw;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                var value = await (sharedFallback?.Value ?? TranslateOnce(backup, text, cancellation)).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                onFallback?.Invoke(choice.Name);
                return value;
            }
            catch (Exception secondary) when (!cancellation.IsCancellationRequested)
            {
                throw new InvalidOperationException($"主服务失败：{primary.Message}。备用服务 {choice.Name} 失败：{secondary.Message}", secondary);
            }
        }
    }

    private static async Task<string> TranslateOnce(DesktopSettings settings, string text, CancellationToken cancellation, Action<string>? progress = null)
    {
        var previous = requestCancellation.Value;
        requestCancellation.Value = cancellation;
        try
        {
            string result = await TranslateAsync(settings, text, progress).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(result))
                throw new InvalidOperationException($"{TranslatorName(settings.Translator)} 返回了空译文。");
            return result;
        }
        finally { requestCancellation.Value = previous; }
    }

    /// <summary>
    /// 读 OpenAI 兼容服务的模型名列表（GET {base}/models）。
    /// llama.cpp、vLLM、Ollama、LM Studio 都有这个端点，省得手写模型名写错。
    /// </summary>
    internal static async Task<List<string>> ListModelsAsync(DesktopSettings settings)
    {
        string baseUrl = settings.ApiBase.Trim();
        if (baseUrl.Length == 0)
            throw new InvalidOperationException("先填接口地址，再拉模型。");
        string url = baseUrl;
        if (url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            url = url[..^"/chat/completions".Length];
        url = url.TrimEnd('/');
        if (!url.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
            url += "/models";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        bool hasKey = settings.ApiKey.Trim().Length > 0;
        if (hasKey)
            request.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());
        string body;
        int status;
        try
        {
            using var response = await Http.SendAsync(request, RequestCancellation).ConfigureAwait(false);
            status = (int)response.StatusCode;
            body = await response.Content.ReadAsStringAsync(RequestCancellation).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException($"连不上 {url}：{Cloud.Explain(ex)}");
        }
        if (status == 401)
            throw new InvalidOperationException(hasKey
                ? $"读模型列表返回 401：API Key 被拒绝，llama.cpp 用的是启动参数 --api-key 的值。"
                : $"读模型列表返回 401：这个服务开了鉴权，先在 API Key 里填上服务端的 --api-key 值。");
        if (status is < 200 or >= 300)
            throw new InvalidOperationException($"{url} 返回 {status}：{Cut(body)}");

        var names = new List<string>();
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                foreach (var item in data.EnumerateArray())
                    if (item.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } name)
                        names.Add(name);
            if (names.Count == 0 && root.TryGetProperty("models", out var models)
                && models.ValueKind == JsonValueKind.Array)
                foreach (var item in models.EnumerateArray())
                {
                    if (item.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } named)
                        names.Add(named);
                    else if (item.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } keyed)
                        names.Add(keyed);
                }
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("模型列表不是 JSON：" + Cut(body));
        }
        names.Sort(StringComparer.OrdinalIgnoreCase);
        return names;
    }

    /// <summary>不需要密钥的那几家各真跑一次，用来在设置页标出「哪家能用」。</summary>
    internal static async Task<IReadOnlyList<(TranslateBackend Backend, bool Ok, string Detail)>>
        CheckFreeTranslatesAsync(DesktopSettings settings)
    {
        var tasks = Cloud.Keyless.Select(async backend =>
        {
            var work = Cloud.ProbeTranslateAsync(settings, backend);
            var finished = await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(15)))
                .ConfigureAwait(true);
            if (finished != work)
                return (backend, false, "15 秒内没有回应");
            var result = await work.ConfigureAwait(true);
            return (backend, result.Ok, result.Detail);
        });
        return await Task.WhenAll(tasks).ConfigureAwait(true);
    }

    /// <summary>自检样图：白底黑字，只用来确认视觉模型确实能读图。</summary>
    internal static BitmapSource ProbeImage()
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 260, 96));
            var text = new FormattedText("HELLO 123",
                CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                34, Brushes.Black, 1.0);
            dc.DrawText(text, new Point(18, 28));
        }
        var bitmap = new RenderTargetBitmap(260, 96, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    internal static string? Term(DesktopSettings settings, string text, bool prompt = false)
    {
        if (settings.TargetLanguage != "中文" || string.IsNullOrWhiteSpace(settings.ChineseGlossary)) return null;
        var hits = new List<string>();
        foreach (var row in settings.ChineseGlossary.Split('\n',StringSplitOptions.RemoveEmptyEntries))
        {
            var p = row.Split('=',2,StringSplitOptions.TrimEntries);
            if (p.Length != 2 || p[0].Length == 0 || p[1].Length == 0) continue;
            if (!prompt && text.Trim().Equals(p[0],StringComparison.OrdinalIgnoreCase)) return p[1];
            if (prompt && text.Contains(p[0],StringComparison.OrdinalIgnoreCase)) hits.Add(row);
            if (hits.Count == 24) break;
        }
        return hits.Count == 0 ? null : "\n以下是术语对应表，仅用于翻译：\n" + string.Join("\n", hits);
    }

    internal static string TranslatePrompt(DesktopSettings settings)
    {
        string domain = TranslationDomains.Prompt(settings.TranslationDomain);
        return $"你是翻译引擎。{(TranslationLanguages.SourceCode(settings.SourceLanguage) == "auto" ? "自动识别原文语言" : "原文语言为" + settings.SourceLanguage)}，把用户给的内容翻译成{settings.TargetLanguage}；保持原有行数与换行，只输出译文，" +
            "不要解释、不要引号、不要重复原文；遇到已经是目标语种的行原样返回。" +
            (domain.Length == 0 ? "" : "专业方向要求：" + domain);
    }

    /// <summary>视觉模型用的接口：单独填了就用它，没填沿用文本接口。</summary>
    internal static (string Base, string Key) VisionEndpoint(DesktopSettings settings)
    {
        string text = settings.ApiBase.Trim();
        string address = settings.VisionApiBase.Trim();
        if (address.Length == 0) address = text;
        string key = settings.VisionApiKey.Trim();
        // Never carry a text credential to a separate endpoint, even on the same host.
        if (key.Length == 0 && address.TrimEnd('/').Equals(text.TrimEnd('/'), StringComparison.Ordinal))
            key = settings.ApiKey.Trim();
        return (address, key);
    }

    private static async Task<string> VisionAsync(DesktopSettings settings, BitmapSource image)
    {
        byte[] png;
        using (var stream = new MemoryStream())
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            encoder.Save(stream);
            png = stream.ToArray();
        }
        var parts = new object[]
        {
            new { type = "text", text = "逐行输出图片里的全部文字，保持原有行序与换行，不要解释、不要翻译。" },
            new { type = "image_url", image_url = new { url = "data:image/png;base64," + Convert.ToBase64String(png) } }
        };
        // 视觉模型可以单独配一套接口：填了就用它，没填沿用文本接口。
        var (visionBase, visionKey) = VisionEndpoint(settings);
        var vision = settings with { ApiBase = visionBase, ApiKey = visionKey };
        return await ChatAsync(vision, settings.VisionModel, new object[]
        {
            new { role = "user", content = parts }
        }, "视觉接口", "视觉模型名").ConfigureAwait(false);
    }

    private static async Task<string> ChatAsync(DesktopSettings settings, string model, object messages,
        string what, string modelField, Action<string>? progress = null)
    {
        string baseUrl = settings.ApiBase.Trim();
        bool hasKey = settings.ApiKey.Trim().Length > 0;
        if (baseUrl.Length == 0)
            throw new InvalidOperationException(
                "「设置 → 自定义 API」还没有填接口地址。本机模型可填 http://127.0.0.1:11434/v1 这类地址，不需要密钥。");
        if (!hasKey && !IsLocalEndpoint(baseUrl))
            throw new InvalidOperationException(
                $"{what}在公网，需要填 API Key；只有本机 / 局域网模型（Ollama、LM Studio、llama.cpp）可以留空。");
        if (model.Trim().Length == 0)
            throw new InvalidOperationException($"「设置 → 自定义 API」还缺 {modelField}，填好后重试。");

        var payload = new Dictionary<string, object>
        {
            ["model"] = model.Trim(),
            ["temperature"] = 0.2,
            ["messages"] = messages
        };
        if (progress != null) payload["stream"] = true;
        string json = JsonSerializer.Serialize(payload);
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint(baseUrl))
        {
            Content = new StringContent(json, new UTF8Encoding(false), "application/json")
        };
        if (hasKey)
            request.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", settings.ApiKey.Trim());
        string body;
        int status;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(RequestCancellation);
            limit.CancelAfter(Http.Timeout);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            status = (int)response.StatusCode;
            if (progress != null && status is 400 or 422)
                return await ChatAsync(settings, model, messages, what, modelField).ConfigureAwait(false);
            if (progress != null && response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            {
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false));
                var output = new StringBuilder();
                long next = 0;
                while (await reader.ReadLineAsync(limit.Token).ConfigureAwait(false) is { } line)
                {
                    if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                    var data = line[5..].Trim();
                    if (data == "[DONE]") return output.ToString().Trim();
                    if (data.Length == 0) continue;
                    using var chunk = JsonDocument.Parse(data);
                    if (!chunk.RootElement.TryGetProperty("choices", out var items) || items.GetArrayLength() == 0) continue;
                    var item = items[0];
                    if (item.TryGetProperty("delta", out var delta)) output.Append(ReadContent(delta));
                    if (item.TryGetProperty("finish_reason", out var end) && end.ValueKind == JsonValueKind.String)
                        return output.ToString().Trim();
                    if (output.Length > 0 && Environment.TickCount64 >= next)
                    {
                        progress(output.ToString());
                        next = Environment.TickCount64 + 60;
                    }
                }
                throw new IOException("流式翻译中断，请重试。");
            }
            body = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException(
                $"连不上 {baseUrl}：{Cloud.Explain(ex)}　（本机模型请确认服务已启动、地址和端口对）");
        }
        if (status == 401)
        {
            string reason = ErrorText(body);
            string note = reason.Length == 0 ? "" : $"（服务端说：{reason}）";
            throw new InvalidOperationException(hasKey
                ? $"{what}返回 401：API Key 被拒绝{note}。本机 llama.cpp 用的是启动参数 --api-key 的值，要一模一样。"
                : $"{what}返回 401：这个服务开了鉴权{note}。本机 llama.cpp 带 --api-key 启动时，"
                  + "把那个值填进 API Key；不想用 Key 就重启服务、去掉这个参数。");
        }
        if (status == 404)
            throw new InvalidOperationException(
                $"{what}返回 404：地址或模型名不对。地址要填到 /v1，模型名照服务里显示的写（区分大小写）；"
                + "llama.cpp 可以用下面的「拉取模型」直接读列表。");
        if (status is < 200 or >= 300)
            throw new InvalidOperationException($"{what}返回 {status}：{Cut(body)}");

        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            throw new InvalidOperationException($"{what}没有返回内容：{Cut(body)}");
        var message = choices[0].GetProperty("message");
        string content = ReadContent(message);
        if (content.Trim().Length == 0)
            throw new InvalidOperationException($"{what}返回了空内容，确认模型名是对话 / 多模态模型。");
        return content.Trim();
    }

    private static string ReadContent(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var content))
            return string.Empty;
        if (content.ValueKind == JsonValueKind.String)
            return content.GetString() ?? string.Empty;
        if (content.ValueKind == JsonValueKind.Array)
        {
            var parts = new List<string>();
            foreach (var part in content.EnumerateArray())
                if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("text", out var text))
                    parts.Add(text.GetString() ?? string.Empty);
            return string.Concat(parts);
        }
        return string.Empty;
    }

    private static string Endpoint(string baseUrl)
    {
        string url = baseUrl.Trim();
        return url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? url
            : url.TrimEnd('/') + "/chat/completions";
    }

    private static async Task<string> DeepLAsync(DesktopSettings settings, string text)
    {
        string key = settings.DeepLKey.Trim();
        if (key.Length == 0)
            throw new InvalidOperationException("还没有填 DeepL 密钥，请到「设置 → 自定义 API」补上。");
        string host = key.EndsWith(":fx", StringComparison.OrdinalIgnoreCase)
            ? "https://api-free.deepl.com" : "https://api.deepl.com";
        var fields = new Dictionary<string, string>
        {
            ["auth_key"] = key,
            ["text"] = text,
            ["target_lang"] = TranslationLanguages.Code(settings.TargetLanguage).ToUpperInvariant(),
            ["preserve_formatting"] = "1"
        };
        string source = TranslationLanguages.SourceCode(settings.SourceLanguage);
        if (source != "auto") fields["source_lang"] = source.ToUpperInvariant();
        using var content = new FormUrlEncodedContent(fields);
        try
        {
            using var response = await Http.PostAsync(host + "/v2/translate", content, RequestCancellation).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(RequestCancellation).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"DeepL 返回 {(int)response.StatusCode}：{Cut(body)}");
            using var document = JsonDocument.Parse(body);
            var translations = document.RootElement.GetProperty("translations");
            return translations[0].GetProperty("text").GetString()?.Trim()
                ?? throw new InvalidOperationException("DeepL 返回了空译文。");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException("连不上 DeepL：" + Clean(ex.Message));
        }
    }

    private static async Task<string> MyMemoryAsync(DesktopSettings settings, string text)
    {
        string target = TranslationLanguages.Code(settings.TargetLanguage);
        var result = new StringBuilder();
        foreach (string line in text.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                result.AppendLine();
                continue;
            }
            string pair = TranslationLanguages.MyMemoryPair(trimmed, target, TranslationLanguages.SourceCode(settings.SourceLanguage));
            string targetCode = target == "zh" ? "zh-CN" : target;
            if (pair == targetCode + "|" + targetCode)
            {
                result.AppendLine(line);
                continue;
            }
            try
            {
                foreach (string part in System.Text.RegularExpressions.Regex
                    .Matches(trimmed, @".{1,140}").Select(match => match.Value))
                {
                    if (System.Text.RegularExpressions.Regex.IsMatch(part, @"^[\s\d\p{P}\p{S}]+$"))
                    {
                        result.Append(part);
                        continue;
                    }
                    string url = "https://api.mymemory.translated.net/get?q=" + Uri.EscapeDataString(part)
                        + "&langpair=" + Uri.EscapeDataString(pair);
                    using var data = JsonDocument.Parse(await Memo.GetStringAsync(url, RequestCancellation).ConfigureAwait(false));
                    var root = data.RootElement;
                    if (root.GetProperty("responseStatus").GetInt32() != 200)
                        throw new InvalidOperationException(root.GetProperty("responseDetails").ToString());
                    result.Append(System.Net.WebUtility.HtmlDecode(root.GetProperty("responseData")
                        .GetProperty("translatedText").GetString()));
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                or JsonException or InvalidOperationException)
            {
                RequestCancellation.ThrowIfCancellationRequested();
                // 单行失败保留原文，避免整张图失败。
                result.Append(trimmed);
            }
            result.AppendLine();
        }
        return result.ToString().TrimEnd('\r', '\n');
    }

    private static string Cut(string body)
    {
        string flat = body.Replace("\r", " ").Replace("\n", " ").Trim();
        return flat.Length <= 160 ? flat : flat[..160] + "…";
    }

    /// <summary>从 {"error":{"message":"Invalid API Key"}} 里取一句能直接展示的原因。</summary>
    private static string ErrorText(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return string.Empty;
            if (root.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.String)
                    return Short(error.GetString() ?? "", 60);
                if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var message))
                    return Short(message.GetString() ?? "", 60);
            }
            return root.TryGetProperty("message", out var plain) ? Short(plain.GetString() ?? "", 60) : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private static string Clean(string message) => message.Replace("\r", " ").Replace("\n", " ").Trim();

    private static string Short(string text, int limit)
    {
        string flat = Clean(text);
        return flat.Length <= limit ? flat : flat[..limit] + "…";
    }
}
