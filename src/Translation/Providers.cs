using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace Kakapia;

/// <summary>识别结果的一行：文字 + 原图像素坐标。</summary>
internal sealed record OcrLine(string Text, double X, double Y, double Width, double Height);

/// <summary>一次识别的整体结果。没有坐标的引擎（纯视觉模型）Lines 为空。</summary>
internal sealed record OcrReading(string Text, IReadOnlyList<OcrLine> Lines);

/// <summary>
/// 各家云识别 / 云翻译的直连实现。签名全部在本地算：
/// 百度用 MD5(appid+q+salt+key)，有道用 v3 SHA256，腾讯用 TC3-HMAC-SHA256，
/// 金山用 path+参数+salt 的 MD5；谷歌 / 腾讯交互翻译走各自的公开接口。
/// 不经过任何中转服务，也不需要安装别的软件。
/// </summary>
internal static class Cloud
{
    private static readonly Dictionary<string, HttpClient> Clients = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (string Token, DateTimeOffset Expires)> Tokens = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    // ---------- HTTP ----------

    internal static HttpClient Client(DesktopSettings settings)
    {
        string key = settings.ProxyUrl.Trim();
        lock (Clients)
        {
            if (Clients.TryGetValue(key, out var cached))
                return cached;
            var handler = new SocketsHttpHandler
            {
                // 连接阶段单独限时：比 40 秒总超时更早暴露「域名被拦 / 端口没开」。
                ConnectTimeout = TimeSpan.FromSeconds(8),
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            };
            if (key.Length > 0)
            {
                string proxy = key.Contains("://", StringComparison.Ordinal) ? key : "http://" + key;
                if (Uri.TryCreate(proxy, UriKind.Absolute, out var uri))
                    handler.Proxy = new WebProxy(uri);
            }
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(40) };
            Clients[key] = client;
            return client;
        }
    }

    private static async Task<string> Send(HttpClient client, HttpRequestMessage request, string what)
    {
        try
        {
            using var response = await client.SendAsync(request, RemoteServices.RequestCancellation).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(RemoteServices.RequestCancellation).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(
                    $"{what}返回 {(int)response.StatusCode}：{Cut(body)}");
            return body;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException("连不上" + what + "：" + Explain(ex));
        }
    }

    /// <summary>
    /// 把 .NET 抛出来的英文/系统错误翻成一句能照着做的话。
    /// 典型情况是 TLS 被网关或代理掐断，此时外层只有一句
    /// "The SSL connection could not be established, see inner exception."，看不出到底怎么了。
    /// </summary>
    internal static string Explain(Exception ex)
    {
        var chain = new List<string>();
        for (var current = ex; current != null && chain.Count < 4; current = current.InnerException)
        {
            string message = (current.Message ?? string.Empty).Trim();
            if (message.Length > 0 && !chain.Exists(item => item.Contains(message, StringComparison.Ordinal)))
                chain.Add(message);
        }
        string all = string.Join(" ", chain);
        if (ex is TaskCanceledException
            || all.Contains("timed out", StringComparison.OrdinalIgnoreCase)
            || all.Contains("超时", StringComparison.Ordinal))
            return "请求超时，网络这一侧没有回应（换一家，或在「自定义 API」填代理）";
        if (all.Contains("SSL", StringComparison.OrdinalIgnoreCase)
            || all.Contains("TLS", StringComparison.OrdinalIgnoreCase)
            || all.Contains("身份验证失败", StringComparison.Ordinal)
            || all.Contains("transport stream", StringComparison.OrdinalIgnoreCase))
            return "TLS 握手中断：这个域名在你的网络里被拦（网关或代理），换一家或填代理";
        if (all.Contains("refused", StringComparison.OrdinalIgnoreCase)
            || all.Contains("积极拒绝", StringComparison.Ordinal)
            || all.Contains("拒绝", StringComparison.Ordinal))
            return "地址连得上但端口没有服务（检查 IP、端口，服务是否在运行）";
        if (all.Contains("resolve", StringComparison.OrdinalIgnoreCase)
            || all.Contains("解析", StringComparison.Ordinal)
            || all.Contains("No such host", StringComparison.OrdinalIgnoreCase))
            return "域名解析失败（DNS 或代理设置不对）";
        if (all.Contains("proxy", StringComparison.OrdinalIgnoreCase)
            || all.Contains("代理", StringComparison.Ordinal))
            return "代理连接失败（检查代理地址、端口是否开着）";
        return chain.Count == 0 ? "网络请求失败" : string.Join(" / ", chain);
    }

    /// <summary>
    /// 不需要密钥、且实测还能出结果的公共接口。
    /// </summary>
    internal static readonly TranslateBackend[] Keyless =
    [
        TranslateBackend.Google,
        TranslateBackend.Microsoft,
        TranslateBackend.MyMemory,
        TranslateBackend.ICiba,
        TranslateBackend.Transmart
    ];

    internal static bool IsFree(TranslateBackend backend) => Array.IndexOf(Keyless, backend) >= 0;

    /// <summary>单测一家：给它一句 hello，返回译文或失败原因。</summary>
    internal static async Task<(bool Ok, string Detail)> ProbeTranslateAsync(
        DesktopSettings settings, TranslateBackend backend)
    {
        try
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            // 必须走总入口，MyMemory / DeepL 这类是在 RemoteServices 里分发的，直接调 Cloud 会漏掉。
            string text = (await RemoteServices.TranslateAsync(settings with { Translator = backend }, "hello")
                .ConfigureAwait(false)).Trim();
            return text.Length == 0
                ? (false, "连上了但没返回译文")
                : (true, $"{elapsed.ElapsedMilliseconds} ms · hello → " + (text.Length > 12 ? text[..12] + "…" : text));
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException
            or TaskCanceledException or JsonException or IOException)
        {
            return (false, ex.Message.TrimEnd('：', '。', ' '));
        }
    }

    private static Task<string> GetAsync(DesktopSettings settings, string url, string what,
        IDictionary<string, string>? headers = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        foreach (var pair in headers ?? new Dictionary<string, string>())
            request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
        return Send(Client(settings), request, what);
    }

    private static Task<string> PostAsync(DesktopSettings settings, string url, string json, string what,
        IDictionary<string, string>? headers = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(json, new UTF8Encoding(false), "application/json")
        };
        foreach (var pair in headers ?? new Dictionary<string, string>())
            request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
        return Send(Client(settings), request, what);
    }

    private static Task<string> PostFormAsync(DesktopSettings settings, string url,
        IDictionary<string, string> form, string what, IDictionary<string, string>? headers = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(form)
        };
        foreach (var pair in headers ?? new Dictionary<string, string>())
            request.Headers.TryAddWithoutValidation(pair.Key, pair.Value);
        return Send(Client(settings), request, what);
    }

    // ---------- 识别 ----------

    internal static Task<OcrReading> Recognize(DesktopSettings settings, BitmapSource image)
    {
        byte[] png = Png(image);
        return settings.Ocr switch
        {
            OcrBackend.Baidu => BaiduOcr(settings, png),
            OcrBackend.Tencent => TencentOcr(settings, png),
            OcrBackend.OcrSpace => OcrSpace(settings, png),
            OcrBackend.Youdao => YoudaoOcr(settings, png),
            OcrBackend.GoogleVision => GoogleVision(settings, png),
            _ => throw new InvalidOperationException("这个识别方式在本机运行，不需要远程接口。")
        };
    }

    /// <summary>百度：先用 AK/SK 换 access_token（缓存 25 天），再调高精度基本版。</summary>
    private static async Task<OcrReading> BaiduOcr(DesktopSettings settings, byte[] png)
    {
        string token = await BaiduToken(settings).ConfigureAwait(false);
        string url = "https://aip.baidubce.com/rest/2.0/ocr/v1/accurate_basic?access_token="
            + Uri.EscapeDataString(token);
        string body = await PostFormAsync(settings, url, new Dictionary<string, string>
        {
            ["image"] = Convert.ToBase64String(png),
            ["detect_direction"] = "true",
            ["paragraph"] = "false",
            ["probability"] = "false"
        }, "百度识别").ConfigureAwait(false);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (root.TryGetProperty("error_code", out var code) && code.GetInt32() != 0)
            throw new InvalidOperationException($"百度识别返回 {code.GetInt32()}：{Text(root, "error_msg")}");

        var lines = new List<OcrLine>();
        if (root.TryGetProperty("words_result", out var words) && words.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in words.EnumerateArray())
            {
                string value = Text(item, "words");
                if (value.Length == 0 || !item.TryGetProperty("location", out var location))
                    continue;
                lines.Add(new OcrLine(value, Num(location, "left"), Num(location, "top"),
                    Num(location, "width"), Num(location, "height")));
            }
        }
        return new OcrReading(Join(lines), lines);
    }

    private static async Task<string> BaiduToken(DesktopSettings settings)
    {
        string id = settings.BaiduAppId.Trim();
        string key = settings.BaiduKey.Trim();
        if (id.Length == 0 || key.Length == 0)
            throw new InvalidOperationException("「设置 → 文字识别 → 百度」还缺 API Key / Secret Key。");
        string cacheKey = "baidu:" + id;
        lock (Gate)
        {
            if (Tokens.TryGetValue(cacheKey, out var hit) && hit.Expires > DateTimeOffset.UtcNow)
                return hit.Token;
        }
        string url = "https://aip.baidubce.com/oauth/2.0/token?grant_type=client_credentials"
            + "&client_id=" + Uri.EscapeDataString(id) + "&client_secret=" + Uri.EscapeDataString(key);
        string body = await PostFormAsync(settings, url, new Dictionary<string, string>(), "百度鉴权")
            .ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);
        string token = Text(document.RootElement, "access_token");
        if (token.Length == 0)
            throw new InvalidOperationException("百度鉴权失败：" + Cut(body));
        lock (Gate)
            Tokens[cacheKey] = (token, DateTimeOffset.UtcNow.AddDays(25));
        return token;
    }

    /// <summary>腾讯云 OCR：TC3-HMAC-SHA256 签名。</summary>
    private static async Task<OcrReading> TencentOcr(DesktopSettings settings, byte[] png)
    {
        string payload = "{\"ImageBase64\":\"" + Convert.ToBase64String(png) + "\"}";
        string body = await TencentCall(settings, "ocr.tencentcloudapi.com", "GeneralBasicOCR",
            "2018-11-19", "ap-shanghai", payload, "腾讯识别").ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);
        var response = document.RootElement.GetProperty("Response");
        if (response.TryGetProperty("Error", out var error))
            throw new InvalidOperationException("腾讯识别返回 " + Text(error, "Code") + "：" + Text(error, "Message"));

        var lines = new List<OcrLine>();
        if (response.TryGetProperty("TextDetections", out var detected) && detected.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in detected.EnumerateArray())
            {
                string value = Text(item, "DetectedText");
                if (value.Length == 0 || !item.TryGetProperty("Polygon", out var polygon))
                    continue;
                var points = polygon.EnumerateArray().ToArray();
                if (points.Length == 0)
                {
                    lines.Add(new OcrLine(value, 0, 0, 0, 0));
                    continue;
                }
                double minX = points.Min(point => Num(point, "X"));
                double minY = points.Min(point => Num(point, "Y"));
                double maxX = points.Max(point => Num(point, "X"));
                double maxY = points.Max(point => Num(point, "Y"));
                lines.Add(new OcrLine(value, minX, minY, maxX - minX, maxY - minY));
            }
        }
        return new OcrReading(Join(lines), lines);
    }

    /// <summary>OCR.Space：apikey 放在请求头，行坐标来自 TextOverlay。</summary>
    private static async Task<OcrReading> OcrSpace(DesktopSettings settings, byte[] png)
    {
        string key = settings.OcrSpaceKey.Trim();
        if (key.Length == 0)
            throw new InvalidOperationException("「设置 → 文字识别 → OCR.Space」还缺 API Key（免费档在 ocr.space 申请）。");
        string body = await PostFormAsync(settings, "https://api.ocr.space/parse/image",
            new Dictionary<string, string>
            {
                ["base64Image"] = "data:image/png;base64," + Convert.ToBase64String(png),
                ["language"] = "auto",
                ["isOverlayRequired"] = "true",
                ["scale"] = "true",
                ["OCREngine"] = "2"
            }, "OCR.Space", new Dictionary<string, string> { ["apikey"] = key }).ConfigureAwait(false);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (root.TryGetProperty("IsErroredOnProcessing", out var failed) && failed.ValueKind == JsonValueKind.True)
            throw new InvalidOperationException("OCR.Space：" + (Text(root, "ErrorMessage") is { Length: > 0 } message
                ? message : Cut(body)));

        var lines = new List<OcrLine>();
        if (root.TryGetProperty("ParsedResults", out var pages) && pages.ValueKind == JsonValueKind.Array)
        {
            foreach (var page in pages.EnumerateArray())
            {
                if (!page.TryGetProperty("TextOverlay", out var overlay)
                    || !overlay.TryGetProperty("Lines", out var rows)
                    || rows.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var row in rows.EnumerateArray())
                {
                    string value = Text(row, "LineText").Trim();
                    if (value.Length == 0)
                        continue;
                    double minX = double.MaxValue, minY = double.MaxValue;
                    double maxX = double.MinValue, maxY = double.MinValue;
                    if (row.TryGetProperty("Words", out var words) && words.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var word in words.EnumerateArray())
                        {
                            double left = Num(word, "Left"), top = Num(word, "Top");
                            double width = Num(word, "Width"), height = Num(word, "Height");
                            if (width <= 0 || height <= 0)
                                continue;
                            minX = Math.Min(minX, left);
                            minY = Math.Min(minY, top);
                            maxX = Math.Max(maxX, left + width);
                            maxY = Math.Max(maxY, top + height);
                        }
                    }
                    lines.Add(minX == double.MaxValue
                        ? new OcrLine(value, 0, 0, 0, 0)
                        : new OcrLine(value, minX, minY, maxX - minX, maxY - minY));
                }
            }
        }
        return new OcrReading(Join(lines), lines);
    }

    /// <summary>有道智云 OCR：v3 签名，坐标是 boundingBox 的八个数字。</summary>
    private static async Task<OcrReading> YoudaoOcr(DesktopSettings settings, byte[] png)
    {
        var form = new Dictionary<string, string>
        {
            ["img"] = Convert.ToBase64String(png),
            ["langType"] = "auto",
            ["detectType"] = "10012",
            ["imageType"] = "1",
            ["docType"] = "json"
        };
        YoudaoSign(settings, form["img"], form);
        string body = await PostFormAsync(settings, "https://openapi.youdao.com/ocrapi", form,
            "有道识别").ConfigureAwait(false);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (Text(root, "errorCode") is { Length: > 0 } code && code != "0")
            throw new InvalidOperationException($"有道识别返回 {code}：{Text(root, "msg")}");

        var lines = new List<OcrLine>();
        if (root.TryGetProperty("Result", out var result)
            && result.TryGetProperty("regions", out var regions)
            && regions.ValueKind == JsonValueKind.Array)
        {
            foreach (var region in regions.EnumerateArray())
            {
                if (!region.TryGetProperty("lines", out var rows) || rows.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var row in rows.EnumerateArray())
                {
                    string value = Text(row, "text").Trim();
                    if (value.Length == 0)
                        continue;
                    double[] box = Numbers(Text(row, "boundingBox"));
                    lines.Add(box.Length >= 8
                        ? new OcrLine(value, box[0], box[1], Math.Max(0, box[4] - box[0]), Math.Max(0, box[5] - box[1]))
                        : new OcrLine(value, 0, 0, 0, 0));
                }
            }
        }
        return new OcrReading(Join(lines), lines);
    }

    /// <summary>Google Cloud Vision：需要启用计费的项目密钥，国内一般要走代理。</summary>
    private static async Task<OcrReading> GoogleVision(DesktopSettings settings, byte[] png)
    {
        string key = settings.GoogleVisionKey.Trim();
        if (key.Length == 0)
            throw new InvalidOperationException("「设置 → 文字识别 → Google Vision」还缺 API Key。");
        string url = settings.GoogleVisionUrl.Trim().TrimEnd('/') + "/v1/images:annotate?key="
            + Uri.EscapeDataString(key);
        string payload = JsonSerializer.Serialize(new
        {
            requests = new[] { new { image = new { content = Convert.ToBase64String(png) }, features = new[] { new { type = "TEXT_DETECTION" } } } }
        });
        string body = await PostAsync(settings, url, payload, "Google Vision").ConfigureAwait(false);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (root.TryGetProperty("error", out var error))
            throw new InvalidOperationException("Google Vision：" + Text(error, "message"));

        var words = new List<OcrLine>();
        if (root.TryGetProperty("responses", out var responses)
            && responses.ValueKind == JsonValueKind.Array
            && responses.GetArrayLength() > 0
            && responses[0].TryGetProperty("textAnnotations", out var annotations)
            && annotations.ValueKind == JsonValueKind.Array)
        {
            // 第 0 项是整图文本，后面是词；按纵向重叠聚成行，避免整段挤成一行。
            foreach (var item in annotations.EnumerateArray().Skip(1))
            {
                string value = Text(item, "description");
                if (value.Length == 0 || !item.TryGetProperty("boundingPoly", out var poly)
                    || !poly.TryGetProperty("vertices", out var vertices))
                    continue;
                var points = vertices.EnumerateArray().ToArray();
                if (points.Length < 4)
                    continue;
                double minX = points.Min(p => Num(p, "x")), minY = points.Min(p => Num(p, "y"));
                double maxX = points.Max(p => Num(p, "x")), maxY = points.Max(p => Num(p, "y"));
                words.Add(new OcrLine(value, minX, minY, maxX - minX, maxY - minY));
            }
        }
        var lines = GroupWords(words);
        return new OcrReading(Join(lines), lines);
    }

    /// <summary>词级坐标按「纵向重叠」聚成行，再按 x 排序拼句子。</summary>
    private static List<OcrLine> GroupWords(List<OcrLine> words)
    {
        var lines = new List<OcrLine>();
        foreach (var group in words.OrderBy(word => word.Y + word.Height / 2)
                     .GroupBy(word => Math.Round((word.Y + word.Height / 2) / Math.Max(6, word.Height) * 2) / 2)
                     .OrderBy(group => group.Key))
        {
            var ordered = group.OrderBy(word => word.X).ToList();
            double x = ordered.Min(word => word.X), y = ordered.Min(word => word.Y);
            double right = ordered.Max(word => word.X + word.Width), bottom = ordered.Max(word => word.Y + word.Height);
            lines.Add(new OcrLine(string.Join(" ", ordered.Select(word => word.Text)), x, y, right - x, bottom - y));
        }
        return lines;
    }

    // ---------- 翻译 ----------

    internal static Task<string> Translate(DesktopSettings settings, string text) => settings.Translator switch
    {
        TranslateBackend.Baidu => BaiduTranslate(settings, text),
        TranslateBackend.Youdao => YoudaoTranslate(settings, text),
        TranslateBackend.Google => GoogleTranslate(settings, text),
        TranslateBackend.Microsoft => MicrosoftTranslate(settings, text),
        TranslateBackend.Transmart => TransmartTranslate(settings, text),
        TranslateBackend.Yandex => YandexTranslate(settings, text),
        TranslateBackend.ICiba => ICibaTranslate(settings, text),
        TranslateBackend.MTranServer => MTranServerTranslate(settings, text),
        _ => throw new InvalidOperationException("这个翻译方式在内置服务里处理。")
    };

    private static string Source(DesktopSettings settings) => TranslationLanguages.SourceCode(settings.SourceLanguage);

    private static string BaiduLanguage(string language) => language switch { "ja" => "jp", "ko" => "kor", "fr" => "fra", "es" => "spa", _ => language };

    private static string Target(DesktopSettings settings) => TranslationLanguages.Code(settings.TargetLanguage);

    /// <summary>百度翻译开放平台：MD5(appid + q + salt + 密钥)。</summary>
    private static async Task<string> BaiduTranslate(DesktopSettings settings, string text)
    {
        string id = settings.BaiduAppId.Trim();
        string key = settings.BaiduKey.Trim();
        if (id.Length == 0 || key.Length == 0)
            throw new InvalidOperationException("百度翻译还缺 AppID / 密钥，到「设置 → 翻译服务 → 百度」填上。");
        var lines = new List<string>();
        foreach (string line in SplitLines(text))
        {
            string salt = Random.Shared.Next(100000, 999999).ToString(CultureInfo.InvariantCulture);
            string sign = Md5(id + line + salt + key);
            string url = "https://fanyi-api.baidu.com/api/trans/vip/translate?q=" + Uri.EscapeDataString(line)
                + "&from=" + BaiduLanguage(Source(settings)) + "&to=" + BaiduLanguage(Target(settings)) + "&appid=" + Uri.EscapeDataString(id)
                + "&salt=" + salt + "&sign=" + sign;
            string body = await GetAsync(settings, url, "百度翻译").ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (Text(root, "error_code") is { Length: > 0 } code && code != "0" && code != "52000")
                throw new InvalidOperationException($"百度翻译返回 {code}：{Text(root, "error_msg")}");
            lines.Add(JoinTranslated(root, "trans_result", "dst"));
        }
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>有道智云：v3 签名 SHA256(appKey + input + salt + curtime + secret)。</summary>
    private static async Task<string> YoudaoTranslate(DesktopSettings settings, string text)
    {
        if (settings.YoudaoAppKey.Trim().Length == 0 || settings.YoudaoSecret.Trim().Length == 0)
            throw new InvalidOperationException("有道翻译还缺 AppKey / AppSecret，到「设置 → 翻译服务 → 有道」填上。");
        var lines = new List<string>();
        foreach (string line in SplitLines(text))
        {
            var form = new Dictionary<string, string>
            {
                ["q"] = line,
                ["from"] = Source(settings) == "zh" ? "zh-CHS" : Source(settings),
                ["to"] = Target(settings) == "zh" ? "zh-CHS" : Target(settings)
            };
            YoudaoSign(settings, line, form);
            string body = await PostFormAsync(settings, "https://openapi.youdao.com/api", form,
                "有道翻译").ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (Text(root, "errorCode") is { Length: > 0 } code && code != "0")
                throw new InvalidOperationException($"有道翻译返回 {code}：{Cut(body)}");
            lines.Add(root.TryGetProperty("translation", out var translation) && translation.ValueKind == JsonValueKind.Array
                ? string.Join(" ", translation.EnumerateArray().Select(item => item.GetString() ?? ""))
                : "");
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static void YoudaoSign(DesktopSettings settings, string query, Dictionary<string, string> form)
    {
        string appKey = settings.YoudaoAppKey.Trim();
        string appSecret = settings.YoudaoSecret.Trim();
        string salt = Guid.NewGuid().ToString("N");
        string curtime = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        form["appKey"] = appKey;
        form["salt"] = salt;
        form["curtime"] = curtime;
        form["signType"] = "v3";
        form["sign"] = Sha256(appKey + YoudaoInput(query) + salt + curtime + appSecret);
    }

    /// <summary>有道规定：超过 20 字的输入取前 10 + 长度 + 后 10。</summary>
    private static string YoudaoInput(string query) => query.Length <= 20
        ? query
        : query[..10] + query.Length + query[^10..];

    /// <summary>谷歌翻译网页接口：client=gtx 免费，国内需代理。</summary>
    private static async Task<string> GoogleTranslate(DesktopSettings settings, string text)
    {
        var lines = new List<string>();
        foreach (string line in SplitLines(text))
        {
            string url = "https://translate.google.com/translate_a/single?client=gtx&dt=t&dj=1&ie=UTF-8&oe=UTF-8"
                + "&sl=" + (Source(settings) == "zh" ? "zh-CN" : Source(settings)) + "&tl=" + (Target(settings) == "zh" ? "zh-CN" : Target(settings))
                + "&q=" + Uri.EscapeDataString(line);
            string body = await GetAsync(settings, url, "谷歌翻译").ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("sentences", out var sentences)
                || sentences.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("谷歌翻译没有返回结果：" + Cut(body));
            lines.Add(string.Concat(sentences.EnumerateArray()
                .Select(item => item.TryGetProperty("trans", out var trans) ? trans.GetString() ?? "" : "")));
        }
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>微软 Edge 翻译：先从 edge.microsoft.com/translate/auth 取匿名 JWT，再调 translate。</summary>
    private static async Task<string> MicrosoftTranslate(DesktopSettings settings, string text)
    {
        string key = settings.MicrosoftKey.Trim();
        if (key.Length == 0)
            throw new InvalidOperationException(
                "微软翻译需要在「翻译服务 → 微软翻译」里填 Azure 翻译资源的密钥；创建资源时选免费层 F0 即可（每月 200 万字符）。");

        string target = Target(settings) switch
        {
            "zh" => "zh-Hans",
            "zh-tw" or "zh-TW" => "zh-Hant",
            var other => other
        };
        string url = "https://api.cognitive.microsofttranslator.com/translate?api-version=3.0&to=" + target;
        var headers = new Dictionary<string, string> { ["Ocp-Apim-Subscription-Key"] = key };
        string region = settings.MicrosoftRegion.Trim();
        if (region.Length > 0)
            headers["Ocp-Apim-Subscription-Region"] = region;

        var lines = new List<string>();
        foreach (string line in SplitLines(text))
        {
            string payload = JsonSerializer.Serialize(new[] { new { Text = line } });
            string body = await PostAsync(settings, url, payload, "微软翻译", headers).ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() == 0)
                throw new InvalidOperationException("微软翻译没有返回结果：" + Cut(body));
            var translations = document.RootElement[0].GetProperty("translations");
            lines.Add(translations.EnumerateArray().First().GetProperty("text").GetString() ?? "");
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static async Task<string> EdgeToken(DesktopSettings settings)
    {
        lock (Gate)
        {
            if (Tokens.TryGetValue("edge", out var hit) && hit.Expires > DateTimeOffset.UtcNow.AddMinutes(1))
                return hit.Token;
        }
        string token = (await GetAsync(settings, "https://edge.microsoft.com/translate/auth", "微软翻译鉴权")
            .ConfigureAwait(false)).Trim().Trim('"');
        if (token.Length == 0)
            throw new InvalidOperationException("微软翻译鉴权失败，可能被网络拦了，填个代理再试。");
        DateTimeOffset expires = JwtExpiry(token) ?? DateTimeOffset.UtcNow.AddMinutes(8);
        lock (Gate)
            Tokens["edge"] = (token, expires);
        return token;
    }

    private static DateTimeOffset? JwtExpiry(string token)
    {
        try
        {
            string[] segments = token.Split('.');
            if (segments.Length < 2)
                return null;
            string payload = segments[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var document = JsonDocument.Parse(Convert.FromBase64String(payload));
            return document.RootElement.TryGetProperty("exp", out var exp)
                ? DateTimeOffset.FromUnixTimeSeconds(exp.GetInt64())
                : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>腾讯交互翻译（网页免费接口，和客户端同一个）。</summary>
    private static async Task<string> TransmartTranslate(DesktopSettings settings, string text)
    {
        string payload = JsonSerializer.Serialize(new
        {
            header = new
            {
                fn = "auto_translation_block",
                client_key = "browser-chrome-110.0.0-Mac OS-df4bd4c5-a65d-44b2-a40f-42f34f3535f2-1677486696487"
            },
            type = "plain",
            model_category = "normal",
            source = new { lang = Source(settings), text_block = text },
            target = new { lang = Target(settings) }
        });
        string body = await PostAsync(settings, "https://transmart.qq.com/api/imt", payload, "腾讯翻译",
            new Dictionary<string, string>
            {
                ["Referer"] = "https://yi.qq.com/zh-CN/index",
                ["User-Agent"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
                    + "(KHTML, like Gecko) Chrome/127.0.0.0 Safari/537.36"
            }).ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);
        string translated = Text(document.RootElement, "auto_translation");
        if (translated.Length == 0)
            throw new InvalidOperationException("腾讯翻译没有返回结果：" + Cut(body));
        return translated;
    }

    /// <summary>Yandex：网页版免费接口，只给目标语言让它自动识别源语言。</summary>
    private static async Task<string> YandexTranslate(DesktopSettings settings, string text)
    {
        string ucid = Guid.NewGuid().ToString("N");
        string url = "https://translate.yandex.net/api/v1.5/tr.json/translate?srv=android&format=text&ucid=" + ucid;
        var lines = new List<string>();
        foreach (string line in SplitLines(text))
        {
            string body = await PostFormAsync(settings, url, new Dictionary<string, string>
            {
                ["text"] = line,
                ["lang"] = Target(settings)
            }, "Yandex 翻译", new Dictionary<string, string>
            {
                ["User-Agent"] = "ru.yandex.translate/3.20.2024"
            }).ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            lines.Add(document.RootElement.TryGetProperty("text", out var array)
                && array.ValueKind == JsonValueKind.Array && array.GetArrayLength() > 0
                ? array[0].GetString() ?? ""
                : "");
        }
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>金山词霸（爱词霸）网页接口，免密钥，签名是公开的 salt。</summary>
    private static async Task<string> ICibaTranslate(DesktopSettings settings, string text)
    {
        const string path = "/dictionary/fy/batch";
        string timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        var query = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["client"] = "6",
            ["key"] = "1000006",
            ["timestamp"] = timestamp
        };
        string signature = Md5(path + string.Concat(query.Values) + "7ece94d9f9c202b0d2ec557dg4r9bc");
        string url = "https://dictionary.iciba.com" + path + "?client=6&key=1000006&timestamp=" + timestamp
            + "&signature=" + signature;
        string payload = JsonSerializer.Serialize(new
        {
            from = Source(settings),
            to = Target(settings),
            textList = SplitLines(text)
        });
        string body = await PostAsync(settings, url, payload, "金山翻译",
            new Dictionary<string, string>
            {
                ["Origin"] = "https://www.iciba.com",
                ["Referer"] = "https://www.iciba.com/",
                ["User-Agent"] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
                    + "(KHTML, like Gecko) Chrome/127.0.0.0 Safari/537.36"
            }).ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("金山翻译没有返回结果：" + Cut(body));
        var lines = new List<string>();
        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
                lines.Add(item.GetString() ?? "");
            else if (item.TryGetProperty("out", out var output))
                lines.Add(output.GetString() ?? "");
            else
                lines.Add("");
        }
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>MTransServer：本地部署的翻译服务，默认 8989。</summary>
    private static async Task<string> MTranServerTranslate(DesktopSettings settings, string text)
    {
        string url = settings.MTranServerUrl.Trim();
        if (url.Length == 0)
            throw new InvalidOperationException("还没有填 MTransServer 地址，通常是 http://127.0.0.1:8989。");
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            url = "http://" + url;
        url = url.TrimEnd('/') + "/translate";
        string payload = JsonSerializer.Serialize(new
        {
            from = Source(settings),
            to = Target(settings),
            text
        });
        string body = await PostAsync(settings, url, payload, "MTransServer").ConfigureAwait(false);
        using var document = JsonDocument.Parse(body);
        string result = Text(document.RootElement, "result");
        if (result.Length == 0)
            throw new InvalidOperationException("MTransServer 没有返回译文：" + Cut(body));
        return result;
    }

    // ---------- 腾讯云 TC3 签名 ----------

    private static async Task<string> TencentCall(DesktopSettings settings, string host, string action,
        string version, string region, string payload, string what)
    {
        string secretId = settings.TencentSecretId.Trim();
        string secretKey = settings.TencentSecretKey.Trim();
        if (secretId.Length == 0 || secretKey.Length == 0)
            throw new InvalidOperationException(what + "还缺 SecretId / SecretKey，到「设置 → 文字识别或翻译服务 → 腾讯云」填上。");

        const string contentType = "application/json; charset=utf-8";
        string timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        string authorization = Tc3(secretId, secretKey, host, contentType, timestamp, payload);

        var request = new HttpRequestMessage(HttpMethod.Post, "https://" + host)
        {
            Content = new StringContent(payload, new UTF8Encoding(false), "application/json")
        };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json")
        {
            CharSet = "utf-8"
        };
        request.Headers.TryAddWithoutValidation("Host", host);
        request.Headers.TryAddWithoutValidation("X-TC-Timestamp", timestamp);
        request.Headers.TryAddWithoutValidation("X-TC-Version", version);
        request.Headers.TryAddWithoutValidation("X-TC-Action", action);
        request.Headers.TryAddWithoutValidation("X-TC-Region", region);
        request.Headers.TryAddWithoutValidation("X-TC-RequestClient", "SDK_NET_BAREBONE");
        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        return await Send(Client(settings), request, what).ConfigureAwait(false);
    }

    /// <summary>腾讯云 TC3-HMAC-SHA256，与官方 SDK 的分步派生一致。</summary>
    internal static string Tc3(string secretId, string secretKey, string host, string contentType,
        string timestamp, string body)
    {
        const string algorithm = "TC3-HMAC-SHA256";
        string canonicalRequest = "POST\n/\n\n"
            + "content-type:" + contentType + "\nhost:" + host + "\n\n"
            + "content-type;host\n" + Sha256(body);
        string date = DateTimeOffset.FromUnixTimeSeconds(long.Parse(timestamp, CultureInfo.InvariantCulture))
            .UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string service = host.Split('.')[0];
        string scope = date + "/" + service + "/tc3_request";
        string toSign = algorithm + "\n" + timestamp + "\n" + scope + "\n" + Sha256(canonicalRequest);

        byte[] secretDate = Hmac(Encoding.UTF8.GetBytes("TC3" + secretKey), date);
        byte[] secretService = Hmac(secretDate, service);
        byte[] secretSigning = Hmac(secretService, "tc3_request");
        string signature = Convert.ToHexString(Hmac(secretSigning, toSign)).ToLowerInvariant();
        return algorithm + " Credential=" + secretId + "/" + scope
            + ", SignedHeaders=content-type;host, Signature=" + signature;
    }

    /// <summary>腾讯云文本翻译。</summary>
    internal static async Task<string> TencentTranslate(DesktopSettings settings, string text)
    {
        string target = TranslationLanguages.Code(settings.TargetLanguage);
        var lines = new List<string>();
        foreach (string line in SplitLines(text))
        {
            string payload = JsonSerializer.Serialize(new
            {
                SourceText = line,
                Source = Source(settings),
                Target = target,
                ProjectId = 0
            });
            string body = await TencentCall(settings, "tmt.tencentcloudapi.com", "TextTranslate",
                "2017-03-21", "ap-guangzhou", payload, "腾讯云翻译").ConfigureAwait(false);
            using var document = JsonDocument.Parse(body);
            var response = document.RootElement.GetProperty("Response");
            if (response.TryGetProperty("Error", out var error))
                throw new InvalidOperationException("腾讯云翻译返回 " + Text(error, "Code") + "：" + Text(error, "Message"));
            lines.Add(Text(response, "TargetText"));
        }
        return string.Join(Environment.NewLine, lines);
    }

    // ---------- 工具 ----------

    private static byte[] Png(BitmapSource image)
    {
        using var stream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(stream);
        return stream.ToArray();
    }

    internal static string Md5(string text) =>
        Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    internal static string Sha256(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToUpperInvariant();

    private static byte[] Hmac(byte[] key, string message)
    {
        using var mac = new HMACSHA256(key);
        return mac.ComputeHash(Encoding.UTF8.GetBytes(message));
    }

    private static IEnumerable<string> SplitLines(string text) =>
        text.Replace("\r\n", "\n").Split('\n').Select(line => line.TrimEnd());

    private static string Join(IEnumerable<OcrLine> lines) => string.Join(Environment.NewLine,
        lines.Select(line => line.Text));

    private static string JoinTranslated(JsonElement root, string arrayName, string field)
    {
        if (!root.TryGetProperty(arrayName, out var array) || array.ValueKind != JsonValueKind.Array)
            return "";
        return string.Join(Environment.NewLine,
            array.EnumerateArray().Select(item => Text(item, field)));
    }

    private static string Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? "",
                JsonValueKind.Number => value.ToString(),
                _ => ""
            }
            : "";

    private static double Num(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
            return 0;
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.GetDouble(),
            JsonValueKind.String => double.TryParse(value.GetString(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out double parsed) ? parsed : 0,
            _ => 0
        };
    }

    private static double[] Numbers(string csv) => csv
        .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(part => double.TryParse(part.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value : 0)
        .ToArray();

    private static string Cut(string body)
    {
        string flat = Flat(body);
        return flat.Length <= 160 ? flat : flat[..160] + "…";
    }

    private static string Flat(string text) => text.Replace("\r", " ").Replace("\n", " ").Trim();
}
