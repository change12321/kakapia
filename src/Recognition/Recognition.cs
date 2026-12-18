using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ZXing;
using Rectangle = System.Windows.Shapes.Rectangle;
using TextBox = System.Windows.Controls.TextBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Kakapia;

internal sealed partial class CaptureWindow
{
    private bool recognizing;
    private System.Windows.Forms.Screen? recognitionDisplay;

    private static void ShowRecognitionCard(FloatCard card, System.Windows.Forms.Screen? recognitionDisplay, Point? anchor = null)
    {
        if (recognitionDisplay is { } display)
        {
            var area = display.WorkingArea;
            double scale = MonitorDpi(area) / 96.0;
            card.Root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = card.Root.DesiredSize;
            var bounds = App.TranslationBounds(area, scale, size.Width, size.Height, []);
            if (anchor is Point p)
            {
                bounds.X = Math.Clamp((int)Math.Round(p.X),area.Left,area.Right-bounds.Width);
                bounds.Y = Math.Clamp((int)Math.Round(p.Y),area.Top,area.Bottom-bounds.Height);
            }
            if (size.Width * scale > area.Width || size.Height * scale > area.Height)
            {
                card.Window.Content = null;
                card.Window.Content = new Viewbox { Child = card.Root, StretchDirection = StretchDirection.DownOnly,
                    MaxWidth = area.Width / scale, MaxHeight = area.Height / scale };
            }
            var handle = new System.Windows.Interop.WindowInteropHelper(card.Window).EnsureHandle();
            SetWindowPos(handle, IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010 | 0x0004);
        }
        ((App)Application.Current).AllowShortReuse(card.Window);
        card.Window.Show();
    }
    private sealed record TextBoxResult(string Value, double X, double Y, double Width, double Height);

    private Rect overlayArea;
    private BitmapSource? cachedTranslation;

    private void Recognize(string mode)
    {
        if (mode == "图片翻译" && cachedTranslation != null && overlayArea == selection && translatedOverlayStatus != null)
        {
            translatedOverlay = translatedOverlay == null ? cachedTranslation : null;
            Toast(translatedOverlay == null ? "已恢复原文 · 再点翻译查看译文" : "已显示译文 · 再点翻译查看原文", closeCapture: false);
            Refresh();
            return;
        }
        RecognizeImage(Result(), mode);
    }

    private async void RecognizeImage(BitmapSource image, string mode)
    {
        if (recognizing)
            return;
        recognitionDisplay = IsLoaded && !selection.IsEmpty && PresentationSource.FromVisual(surface) != null
            ? System.Windows.Forms.Screen.FromRectangle(ScreenSelection())
            : System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        recognizing = true;
        var sourceSelection = selection;
        var sourceFrame = frame;
        var settings = ((App)Application.Current).Settings;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        bool fullScreen = mode == "全屏翻译";
        bool imageTranslation = fullScreen || mode == "图片翻译";
        busy = imageTranslation ? "正在识别并翻译，请稍候…" : "正在识别，请稍候…";
        if (IsLoaded)
            Refresh();
        try
        {
            if (mode == "二维码识别")
            {
                var code = await Task.Run(() => DecodeCode(image));
                if (string.IsNullOrWhiteSpace(code))
                    throw new InvalidOperationException("这张图里没有扫到二维码或条形码。");
                if (!IsLoaded) return;
                if (TryOpenScan(code, ((App)Application.Current).Settings.AutoOpenQrLinks))
                {
                    Close();
                    ResultWindows.ScheduleCleanup();
                    return;
                }
                ShowText("二维码识别", image, [], code, "文本|*.txt", "二维码.txt",
                    $"{CodeKind(code)} · {watch.ElapsedMilliseconds} ms", link: code);
                return;
            }

            // 图片翻译要把译文贴回原位置，必须拿到每行坐标：
            // Paddle 与各家云 OCR 都带坐标，视觉模型只回文字，这种情况回退本地版面。
            var (rows, recognized, engineName) = await ReadImage(image, settings, imageTranslation);
            if (fullScreen && (!IsVisible || rows.Length == 0))
            {
                if (IsVisible) throw new InvalidOperationException("没有识别到可定位的文字。");
                return;
            }

            int characters = recognized.Replace(" ", "").Replace("\r", "").Replace("\n", "").Length;
            string stats = $"{(rows.Length > 0 ? $"{rows.Length} 行 · " : "")}{characters} 字 · {watch.ElapsedMilliseconds} ms · {engineName}";
            switch (mode)
            {
                case "图片翻译":
                case "全屏翻译":
                    var translationSettings = fullScreen ? TranslationChoices.ForSingleMode(settings, replace: false) : settings;
                    if (!fullScreen && (sourceSelection != selection || sourceFrame != frame || !IsLoaded)) return;
                    bool panels = !fullScreen && settings.Layout == TranslateLayout.Panels;
                    var (placed, origins, parts) = await TranslateLayoutAsync(rows, recognized, translationSettings);
                    rows = placed;
                    string translatedText = string.Join("\n", parts);
                    if (fullScreen ? !IsVisible : sourceSelection != selection || sourceFrame != frame || !IsLoaded) return;
                    string translator = RemoteServices.TranslatorName(translationSettings.Translator);
                    string note = $"{rows.Length} 段 · {watch.ElapsedMilliseconds} ms · {engineName} + {translator}";
                    if (panels)
                    {
                        if (rows.Length == 0 || parts.Length != rows.Length)
                        {
                            // Don't split a sentence by character count when a provider merges paragraphs.
                            origins = [recognized];
                            parts = [translatedText.Trim()];
                            rows = [rows.SelectMany(row => row).ToArray()];
                        }
                        ShowPanels(image, rows, origins, parts, note);
                    }
                    else
                    {
                        var values=parts.Length==rows.Length?parts:AlignLines(translatedText,rows);
                        var rendered=ComposeTranslation(image,rows,values);
                        editable=(image,rows,origins,values);
                        ApplyTranslatedOverlay(rendered,note);
                    }
                    break;
                case "表格识别":
                {
                    var cells = TableCells(rows, recognized);
                    string shape = cells.Length > 0 ? $"{cells.Length} 行 × {cells[0].Length} 列 · " : "";
                    ShowText("表格识别", image, rows, TableText(rows, recognized), "制表符分隔表格|*.tsv",
                        "表格.tsv", shape + stats + " · 已按列对齐，可直接粘进表格软件",
                        markdown: TableMarkdown(rows, recognized));
                    break;
                }
                case "公式识别":
                    ShowText("公式识别", image, rows, RecognizeFormula(image, rows, recognized), "LaTeX|*.tex",
                        "公式.tex", stats);
                    break;
                case "文档识别":
                    ShowText("文档识别", image, rows, recognized, "可编辑文档|*.rtf", "文档.rtf", stats + " · 可保存为 RTF");
                    break;
                default:
                    ShowText("文字识别", image, rows, recognized, "文本|*.txt", "识别结果.txt", stats);
                    break;
            }
        }
        catch (Exception ex)
        {
            if (fullScreen && IsVisible)
            {
                Close();
                MessageBox.Show(ex.Message, "kakapia · 全屏翻译");
            }
            else if (!fullScreen && IsLoaded)
                ShowError(mode, ex.Message, mode);
        }
        finally
        {
            recognizing = false;
            busy = null;
            if (IsLoaded && IsVisible) Refresh();
        }
    }

    private static async Task<(TextBoxResult[][], string, string)> ReadImage(BitmapSource image, DesktopSettings settings, bool imageTranslation)
    {
        var read = await ReadPrimary(image, settings, imageTranslation);
        if (string.IsNullOrWhiteSpace(read.Item2)) throw new InvalidOperationException("没有识别到文字");
        return read;
    }

    private static async Task<(TextBoxResult[][], string, string)> ReadPrimary(BitmapSource image, DesktopSettings settings, bool imageTranslation)
    {
        TextBoxResult[][] rows = [];
        string recognized;
        string engineName;
        if (settings.Ocr == OcrBackend.Paddle || (imageTranslation && settings.Ocr == OcrBackend.Vision))
        {
            var blocks = await Task.Run(() => DetectText(image));
            if (blocks.Length == 0)
                throw new InvalidOperationException("没有找到可识别的文字。");
            rows = GroupLines(blocks);
            recognized = JoinRows(rows);
            engineName = "本地 PaddleOCR";
        }
        else
        {
            engineName = RemoteServices.OcrName(settings.Ocr);
            var reading = await RemoteServices.OcrAsync(settings, image);
            recognized = reading.Text;
            rows = LineRows(reading.Lines);
            if (imageTranslation && rows.Length == 0)
            {
                var blocks = await Task.Run(() => DetectText(image));
                rows = GroupLines(blocks);
                recognized = JoinRows(rows);
                engineName += " · 坐标取本地版面";
            }
        }

        return (rows, recognized, engineName);
    }

    private static async Task<(TextBoxResult[][], string[], string[])> TranslateLayoutAsync(
        TextBoxResult[][] rows, string source, DesktopSettings settings)
    {
        if (rows.Length == 0) return (rows, [source], [await RemoteServices.TranslateSelectedAsync(settings, source)]);
        rows = GroupLines(rows.SelectMany(r => r).ToArray());
        // Tables repeat column starts. A web page can have just one row of independent buttons.
        bool columns = rows.Count(r => r.Length >= 2) >= 2;
        bool controls = rows.Any(r => r.Zip(r.Skip(1)).Any(t => t.Second.X-t.First.X-t.First.Width>Math.Max(10,t.First.Height*.65)));
        if (columns || controls) rows = rows.SelectMany(r => r.Select(cell => new[] { cell })).ToArray();
        var origins = rows.Select(r => string.Join(" ", r.Select(c => c.Value))).ToArray();
        bool list = origins.Count(s => Regex.IsMatch(s, @"[:：=±]|\d\s*(?:kN|mm|MPa)\b", RegexOptions.IgnoreCase)) >= 2;
        bool chat = origins.Any(s=>s.StartsWith('@') || Regex.IsMatch(s,@"^\d{1,2}:\d\d\b"));
        bool engineering = origins.Any(s=>Regex.IsMatch(s,@"(?i)\b(?:F[XYZ]|M[XYZ])\s*=|[±Φφ]|\d\s*(?:KN|MPa)\b"));
        if (!columns && !controls && !list && !engineering)
        {
            if (chat || origins.Any(s=>s.Length>28)) (rows, origins) = Paragraphs(rows, origins);
        }

        // Keep the original engineering assignment, including OCR punctuation and unit case.
        var keys = origins.Select(s => Regex.Replace(s, @"(?i)\s*[:：]?\s*\b(?:F[XYZ]|M[XYZ]|[HBLQPNV])\s*=\s*[±+\-]?\s*\d[\d.,]*\s*[a-z°%/³²]*\s*$",""))
            .Select((s,i) => string.IsNullOrWhiteSpace(s) ? origins[i] : s).ToArray();
        var unique = keys.Distinct().ToArray();
        var mapped = new Dictionary<string,string>();
        foreach (var s in unique)
            if (RemoteServices.Term(settings,s) is { } term) mapped[s] = term;
            else if (!s.Any(char.IsLetter) ||
                (settings.TargetLanguage == "中文" && s.All(c => !char.IsLetter(c) || (c >= '一' && c <= '鿿'))) ||
                Regex.IsMatch(s, @"^(?:[A-Z]{1,5}\s*=\s*)?[±+\-]?\d[\d.,]*(?:\s*(?:[a-zA-Z°%/³²]+))?$|^[A-Z]{1,6}\d[\w./-]*$"))
                mapped[s] = s;
        foreach (var batch in unique.Where(s => !mapped.ContainsKey(s)).ToArray().Chunk(10))
        {
            string[] values = [];
            if (batch.Length > 3)
            {
                var output = await RemoteServices.TranslateSelectedAsync(settings, string.Join("\n", batch));
                values = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            }
            if (values.Length == batch.Length)
                for (int i = 0; i < batch.Length; i++) mapped[batch[i]] = values[i];
            else
                foreach (var group in batch.Chunk(3))
                {
                    var results = await Task.WhenAll(group.Select(s => RemoteServices.TranslateSelectedAsync(settings,s)));
                    for (int i = 0; i < group.Length; i++) mapped[group[i]] = results[i].Trim();
                }
        }
        return (rows, origins, keys.Select((s,i) => mapped[s] + origins[i][s.Length..]).ToArray());
    }

    private static Uri? WebAddress(string value)
    {
        string text = value.Trim();
        if (text.Length > 4096 || text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\')) return null;
        if (text.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
            && uri.Host.Length > 0 && uri.UserInfo.Length == 0 ? uri : null;
    }

    private static bool TryOpenScan(string value, bool enabled, Action<Uri>? launch = null)
    {
        if (!enabled || WebAddress(value) is not { } address) return false;
        try
        {
            if (launch != null) launch(address);
            else OpenWebLink(address);
            return true;
        }
        catch (Exception) { return false; } // Keep the result available for manual opening.
    }

    private static void OpenWebLink(Uri address) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address.AbsoluteUri)
            { UseShellExecute = true });

    private static string CodeKind(string value)
    {
        if (WebAddress(value) != null)
            return "网址";
        if (value.StartsWith("WIFI:", StringComparison.OrdinalIgnoreCase))
            return "Wi-Fi 配置";
        if (value.StartsWith("BEGIN:VCARD", StringComparison.OrdinalIgnoreCase))
            return "名片";
        return "文本";
    }

    private static string JoinRows(TextBoxResult[][] rows) =>
        string.Join(Environment.NewLine, rows.Select(row => string.Join(" ", row.Select(block => block.Value))));

    /// <summary>表格模式：按坐标把单元格对齐到列上，粘进 Excel 才是"一格一列"。</summary>
    private static string[][] TableCells(TextBoxResult[][] rows, string recognized)
    {
        if (rows.Length > 0 && rows.Sum(row => row.Length) > 1)
            return AlignCells(rows);

        List<string[]> table = [];
        foreach (string line in recognized.Split('\n'))
            table.Add(SplitCells(line));
        int width = table.Count == 0 ? 0 : table.Max(row => row.Length);
        return [.. table.Select(row => row.Concat(Enumerable.Repeat("", Math.Max(0, width - row.Length))).ToArray())];

        static string[] SplitCells(string line) => Regex
            .Split(line.TrimEnd('\r').Trim(), @"\s{2,}|\t")
            .Where(part => part.Length > 0).Select(part => part.Trim()).ToArray();
    }

    /// <summary>
    /// 以所有单元格的 X 坐标聚类出列。原来是把每行按顺序塞进数组，
    /// 一旦某行的格子被识别漏了（比如只有"16832"一个），后面的列就整体左移，粘进 Excel 全错位。
    /// </summary>
    private static string[][] AlignCells(TextBoxResult[][] rows)
    {
        var lines = rows.Select(row => row.OrderBy(block => block.X).ToArray()).ToArray();
        var flat = lines.SelectMany(row => row).ToArray();
        if (flat.Length == 0)
            return [.. rows.Select(row => row.Select(block => block.Value).ToArray())];

        double glyph = Median(flat.Select(block => block.Width / Math.Max(1, block.Value.Trim().Length)));
        double tolerance = Math.Max(6, glyph * 2.2);

        var anchors = new List<double>();
        foreach (double x in flat.Select(block => block.X).OrderBy(value => value))
            if (anchors.Count == 0 || x - anchors[^1] > tolerance)
                anchors.Add(x);

        var table = new List<string[]>(lines.Length);
        foreach (var line in lines)
        {
            var cells = new string[anchors.Count];
            Array.Fill(cells, "");
            foreach (var block in line)
            {
                int column = 0;
                for (int index = 1; index < anchors.Count; index++)
                    if (Math.Abs(anchors[index] - block.X) < Math.Abs(anchors[column] - block.X))
                        column = index;
                string text = block.Value.Trim();
                cells[column] = cells[column].Length == 0 ? text : cells[column] + " " + text;
            }
            table.Add(cells);
        }
        return [.. table];
    }

    private static double Median(IEnumerable<double> values)
    {
        var ordered = values.OrderBy(value => value).ToArray();
        if (ordered.Length == 0)
            return 8;
        return ordered[ordered.Length / 2];
    }

    private static string TableText(TextBoxResult[][] rows, string recognized) =>
        string.Join(Environment.NewLine, TableCells(rows, recognized).Select(row => string.Join("\t", row)));

    private static string TableMarkdown(TextBoxResult[][] rows, string recognized)
    {
        var cells = TableCells(rows, recognized);
        if (cells.Length == 0)
            return "";
        var builder = new StringBuilder();
        builder.AppendLine("| " + string.Join(" | ", cells[0]) + " |");
        builder.AppendLine("| " + string.Join(" | ", cells[0].Select(_ => "---")) + " |");
        foreach (var row in cells.Skip(1))
            builder.AppendLine("| " + string.Join(" | ", row) + " |");
        return builder.ToString();
    }

    /// <summary>翻译服务可能把一行拆成多行或漏掉空行，这里按识别行数对齐，避免整段失败。</summary>
    private static string[] AlignLines(string translation, TextBoxResult[][] rows)
    {
        var lines = translation.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0 || rows.Length == 0)
            throw new InvalidOperationException("没有可覆盖的译文或文字坐标。");
        if (lines.Length == rows.Length) return lines;

        // Some engines return paragraphs instead of OCR lines. Preserve a separate heading
        // when the first OCR block is separated from the rest by a visible gap.
        var result = new string[rows.Length];
        var rects = rows.Select(row => LineRect(row, new Rect(0, 0, int.MaxValue, int.MaxValue))).ToArray();
        int start = rows.Length > 1 && lines.Length > 1 &&
            rects[1].Top - rects[0].Bottom > rects[0].Height * .55 ? 1 : 0;
        if (start == 1) result[0] = lines[0];
        string text = string.Join(" ", lines.Skip(start));
        int[] offsets = System.Globalization.StringInfo.ParseCombiningCharacters(text);
        double total = rects.Skip(start).Sum(rect => Math.Max(1, rect.Width));
        double used = 0;
        int cursor = 0;
        for (int i = start; i < rows.Length; i++)
        {
            used += Math.Max(1, rects[i].Width);
            int end = i == rows.Length - 1 ? offsets.Length :
                Math.Clamp((int)Math.Round(offsets.Length * used / total), cursor, offsets.Length);
            if (end < offsets.Length && end > cursor && char.IsAsciiLetterOrDigit(text[offsets[end]])
                && char.IsAsciiLetterOrDigit(text[offsets[end - 1]]))
            {
                for (int k = end - 1; k > Math.Max(cursor, end - 9); k--)
                    if (char.IsWhiteSpace(text[offsets[k]])) { end = k + 1; break; }
            }
            while (end < offsets.Length && "，。！？；：、,.!?;:）】”".Contains(text[offsets[end]]))
                end++;
            int left = cursor == offsets.Length ? text.Length : offsets[cursor];
            int right = end == offsets.Length ? text.Length : offsets[end];
            result[i] = text[left..right].Trim();
            cursor = end;
        }
        return result;
    }

    private static TextBoxResult[] DetectText(BitmapSource image)
    {
        int w = image.PixelWidth, h = image.PixelHeight;
        OcrLine[] lines;
        double scale = 1;
        if ((long)w*h <= 2500000)
        {
            var gray = new FormatConvertedBitmap(image,PixelFormats.Gray8,null,0);
            var data = new byte[w*h];
            gray.CopyPixels(data,w,0);
            int[] histogram = new int[256];
            foreach (byte value in data) histogram[value]++;
            int low = 0, high = 255, limit = data.Length / 500;
            for (int n = 0; low < 255 && (n += histogram[low]) <= limit; low++) {}
            for (int n = 0; high > 0 && (n += histogram[high]) <= limit; high--) {}
            bool dark = histogram.Take(75).Sum() > data.Length * .65;
            bool tiny = Math.Max(w,h) <= 640 || (h < 100 && w < 1200);
            if (high > low + 12 && (dark || tiny || high-low < 115))
            {
                for (int i = 0; i < data.Length; i++)
                {
                    int v = Math.Clamp((data[i]-low)*255/(high-low),0,255);
                    data[i] = (byte)(dark ? 255-v : v);
                }
                BitmapSource prepared = BitmapSource.Create(w,h,96,96,PixelFormats.Gray8,null,data,w);
                if (tiny)
                {
                    scale = 2;
                    prepared = new TransformedBitmap(prepared,new ScaleTransform(scale,scale));
                }
                lines = PaddleEngine.Read(prepared);
                if (lines.Length == 0) { scale = 1; lines = PaddleEngine.Read(image); }
            }
            else lines = PaddleEngine.Read(image);
        }
        else lines = PaddleEngine.Read(image);
        return lines.Select(line => new TextBoxResult(line.Text,line.X/scale,line.Y/scale,line.Width/scale,line.Height/scale)).ToArray();
    }

    /// <summary>云 OCR 给的就是行级结果，直接一行一个框，不再二次聚类。</summary>
    private static TextBoxResult[][] LineRows(IReadOnlyList<OcrLine> lines) => lines
        .Where(line => line.Width > 0 && line.Height > 0 && line.Text.Trim().Length > 0)
        .Select(line => new[]
        {
            new TextBoxResult(line.Text.Trim(), line.X, line.Y, line.Width, line.Height)
        })
        .ToArray();

    private static TextBoxResult[][] GroupLines(TextBoxResult[] boxes)    {
        List<List<TextBoxResult>> rows = [];
        foreach (var box in boxes.OrderBy(item => item.Y + item.Height / 2))
        {
            double center = box.Y + box.Height / 2;
            var row = rows.LastOrDefault();
            if (row == null || Math.Abs((row[0].Y + row[0].Height / 2) - center) > Math.Max(3, Math.Min(row[0].Height, box.Height) * .55))
                rows.Add([box]);
            else
                row.Add(box);
        }
        return rows.Select(row => row.OrderBy(item => item.X).ToArray()).ToArray();
    }

    private static string DecodeCode(BitmapSource bitmap)
    {
        var gray = new FormatConvertedBitmap(bitmap, PixelFormats.Gray8, null, 0);
        var pixels = new byte[checked(gray.PixelWidth * gray.PixelHeight)];
        gray.CopyPixels(pixels, gray.PixelWidth, 0);
        var reader = new BarcodeReaderGeneric { AutoRotate = true };
        reader.Options.TryHarder = true;
        reader.Options.TryInverted = true;
        string? Scan(byte[] data, int w, int h) => reader.Decode(new RGBLuminanceSource(data, w, h,
            RGBLuminanceSource.BitmapFormat.Gray8))?.Text;
        int width = gray.PixelWidth, height = gray.PixelHeight;
        var result = Scan(pixels, width, height);
        if (!string.IsNullOrWhiteSpace(result)) return result;
        // Restore a missing quiet zone and enlarge tiny modules without interpolation.
        if (pixels.Length <= 12000000)
        {
            int factor = Math.Max(width,height) < 480 ? 3 : 1;
            int w = width * factor + 64, h = height * factor + 64;
            var padded = new byte[checked(w*h)];
            foreach (bool inverted in new[] { false, true })
            {
                Array.Fill(padded, (byte)255);
                for (int y = 0; y < height * factor; y++)
                    for (int x = 0; x < width * factor; x++)
                    {
                        byte b = pixels[y/factor*width + x/factor];
                        padded[(y+32)*w+x+32] = inverted ? (byte)(255-b) : b;
                    }
                result = Scan(padded,w,h);
                if (!string.IsNullOrWhiteSpace(result)) return result;
            }
        }
        throw new InvalidOperationException("未识别到码，请框住完整图案并在四周留白。");
    }

    // ---------- 图片翻译：把译文贴回原位置 ----------

    private static Rect LineRect(TextBoxResult[] row, Rect bounds)
    {
        if (row.Length == 0)
            return Rect.Empty;
        double x = row.Min(box => box.X);
        double y = row.Min(box => box.Y);
        double right = row.Max(box => box.X + box.Width);
        double bottom = row.Max(box => box.Y + box.Height);
        var line = new Rect(x, y, Math.Max(1, right - x), Math.Max(1, bottom - y));
        line.Inflate(2, 1);
        line.Intersect(bounds);
        return line.IsEmpty ? Rect.Empty : line;
    }

    /// <summary>取文字框外一圈像素里最多的颜色，作为擦除底色。</summary>
    private static Color SampleBackground(byte[] pixels, int stride, int width, int height, Rect line)
    {
        var ring = line;
        ring.Inflate(4, 3);
        ring.Intersect(new Rect(0, 0, width, height));
        if (ring.IsEmpty)
            return Color.FromRgb(0x24, 0x26, 0x2b);
        var counts = new Dictionary<int, int>();
        int left = (int)Math.Floor(ring.Left), right = (int)Math.Ceiling(ring.Right);
        int top = (int)Math.Floor(ring.Top), bottom = (int)Math.Ceiling(ring.Bottom);
        for (int y = top; y < bottom; y++)
        {
            bool insideRows = y > line.Top + 1 && y < line.Bottom - 1;
            for (int x = left; x < right; x++)
            {
                if (insideRows && x > line.Left + 1 && x < line.Right - 1)
                    continue;
                int offset = y * stride + x * 4;
                int key = pixels[offset] | pixels[offset + 1] << 8 | pixels[offset + 2] << 16;
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }
        }
        if (counts.Count == 0)
            return Color.FromRgb(0x24, 0x26, 0x2b);
        int dominant = counts.MaxBy(pair => pair.Value).Key;
        int blue = dominant & 255, green = (dominant >> 8) & 255, red = dominant >> 16;
        return Color.FromRgb((byte)red, (byte)green, (byte)blue);
    }

    private static double Luminance(Color color) => .299 * color.R + .587 * color.G + .114 * color.B;

    // OCR boxes often include padding, badges or the line above. Measure the ink band
    // nearest the row centre, excluding long horizontal rules.
    private static (double Height, double Center) InkBand(byte[] pixels, int stride, Rect box, Color bg)
    {
        int start = -1, best = 0;
        double center = box.Top + box.Height / 2, chosen = center;
        double score = 0;
        int end = (int)box.Bottom;
        for (int y = (int)box.Top; y <= end; y++)
        {
            int count = 0;
            if (y < end)
                for (int x = (int)box.Left; x < (int)box.Right; x++)
                {
                    int p = y * stride + x * 4;
                    if (Math.Abs(pixels[p]-bg.B) + Math.Abs(pixels[p+1]-bg.G) + Math.Abs(pixels[p+2]-bg.R) > 135) count++;
                }
            if (count >= Math.Max(1, box.Width * .012) && count < box.Width * .94)
            {
                if (start < 0) start = y;
                continue;
            }
            if (start < 0) continue;
            double mid = (start + y) / 2.0;
            double weight = y - start - Math.Abs(mid - center) * .65;
            if (weight > score) { best = y - start; chosen = mid; score = weight; }
            start = -1;
        }
        return best >= Math.Max(5, box.Height * .28) ? (best, chosen) : (box.Height * .54, center);
    }

    private static BitmapSource ComposeTranslation(BitmapSource image, TextBoxResult[][] rows, string[] translated)
    {
        BitmapSource bgra = image.Format == PixelFormats.Bgra32 ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        // Reuse a scratch buffer for just the sampled word, even on a 4K desktop.
        byte[] pixels = [];
        var typeface = new Typeface("Microsoft YaHei");
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bounds = new Rect(0, 0, image.PixelWidth, image.PixelHeight);
            dc.DrawImage(image, bounds);
            var labels = new List<(Rect Line, string Value, Color Ink, double Size)>();
            for (int index = 0; index < rows.Length && index < translated.Length; index++)
            {
                string text = translated[index].Trim();
                Rect line = LineRect(rows[index], bounds);
                if (line.IsEmpty || line.Width < 3 || line.Height < 3)
                    continue;
                var blocks = rows[index];
                if (text == string.Join(" ", blocks.Select(b => b.Value))) continue;
                double median = blocks.Select(b => b.Height).Order().ElementAt(blocks.Length / 2);
                var sample = LineRect([blocks.MaxBy(b => b.Width)!], bounds);
                if (sample.IsEmpty) sample = line;
                int left = Math.Max(0,(int)sample.Left-5), top = Math.Max(0,(int)sample.Top-4);
                int width = Math.Min(image.PixelWidth,(int)Math.Ceiling(sample.Right)+5)-left;
                int heightPx = Math.Min(image.PixelHeight,(int)Math.Ceiling(sample.Bottom)+4)-top;
                int stride = checked(width*4);
                int required = checked(stride*heightPx);
                if (pixels.Length < required) pixels = new byte[required];
                bgra.CopyPixels(new Int32Rect(left,top,width,heightPx),pixels,stride,0);
                sample.Offset(-left,-top);
                Color background = SampleBackground(pixels, stride, width, heightPx, sample);
                var band = InkBand(pixels, stride, sample, background);
                band.Center += top;
                double font = Math.Min(median * .68, band.Height * 1.06);
                var fill = line;
                if (blocks.Length == 1)
                {
                    // Centre a label on the original glyphs without painting across adjacent controls.
                    fill.Inflate(-1,-.5);
                    double height = Math.Min(line.Height, Math.Max(band.Height + 4, font * 1.42));
                    line = new Rect(line.Left + 1, Math.Clamp(band.Center - height / 2, line.Top, Math.Max(line.Top, line.Bottom - height)),
                        line.Width - 2, height);
                }
                var ink = Luminance(background) > 135 ? Color.FromRgb(0x15,0x17,0x1b) : Color.FromRgb(0xf6,0xf7,0xfa);
                // Keep coloured CAD lettering and links when the source has sufficient contrast.
                double strongest = 84;
                for (int y = (int)sample.Top; y < sample.Bottom; y++)
                    for (int x = (int)sample.Left; x < sample.Right; x++)
                    {
                        int p = y * stride + x * 4;
                        var c = Color.FromRgb(pixels[p+2],pixels[p+1],pixels[p]);
                        double contrast = Math.Abs(Luminance(c)-Luminance(background));
                        if (contrast > strongest) { strongest = contrast; ink = c; }
                    }
                // Use the original box for erasure, independently of the fitted text size.
                fill.Intersect(bounds);
                if (blocks.Length==1 && required<=4_000_000)
                {
                    // Mask foreground glyphs, leaving low-contrast texture and continuous ruling intact.
                    int x0=Math.Max(0,(int)fill.Left-left), x1=Math.Min(width,(int)Math.Ceiling(fill.Right)-left);
                    int y0=Math.Max(0,(int)fill.Top-top), y1=Math.Min(heightPx,(int)Math.Ceiling(fill.Bottom)-top);
                    var hits=new int[width];
                    var bands=new int[heightPx];
                    bool ForegroundPixel(int offset)=> Math.Abs(pixels[offset]-background.B)+Math.Abs(pixels[offset+1]-background.G)+Math.Abs(pixels[offset+2]-background.R)>62;
                    for (int y=0;y<heightPx;y++)
                        for (int x=0;x<width;x++)
                            if(ForegroundPixel(y*stride+x*4)){hits[x]++;bands[y]++;}
                    var patch=new byte[required];
                    for(int y=y0;y<y1;y++)
                        for(int x=x0;x<x1;x++)
                        {
                            int p=y*stride+x*4;
                            if(!ForegroundPixel(p)||hits[x]>=heightPx-1||bands[y]>=width-1)continue;
                            patch[p]=background.B;patch[p+1]=background.G;patch[p+2]=background.R;patch[p+3]=255;
                        }
                    dc.DrawImage(BitmapSource.Create(width,heightPx,96,96,PixelFormats.Bgra32,null,patch,stride),new Rect(left,top,width,heightPx));
                }
                else dc.DrawRectangle(new SolidColorBrush(background), null, fill);

                if (text.Length > 0) labels.Add((line, text, ink, Math.Max(6, font)));
            }
            foreach (var (line, text, ink, size) in labels)
            {
                var brush = new SolidColorBrush(ink);
                FormattedText Layout(double fontSize)
                {
                    var formatted = Text(text, typeface, fontSize, brush);
                    formatted.MaxTextWidth = Math.Max(1, line.Width - 2);
                    formatted.LineHeight = fontSize * 1.38;
                    formatted.Trimming = TextTrimming.None;
                    return formatted;
                }
                var label = Layout(size);
                if (label.Height > line.Height)
                {
                    double low = Math.Min(4, line.Height / 1.4), high = size;
                    for (int pass = 0; pass < 9; pass++)
                    {
                        double mid = (low + high) / 2;
                        if (Layout(mid).Height <= line.Height) low = mid;
                        else high = mid;
                    }
                    label = Layout(low);
                }
                dc.PushClip(new RectangleGeometry(line));
                dc.DrawText(label, new Point(line.X + 1, line.Y + Math.Max(0, (line.Height - label.Height) / 2)));
                dc.Pop();
            }
        }
        var bitmap = new RenderTargetBitmap(image.PixelWidth, image.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>
    /// 把译文直接盖回当前截图的原位：不另开窗口、不销毁截图窗口。
    /// 覆盖层参与 OnRender 和导出，所以 Enter 复制 / Ctrl+S 保存拿到的就是"带译文的那张图"。
    /// </summary>
    internal void ApplyTranslatedOverlay(BitmapSource translated, string status)
    {
        overlayArea = selection;
        translatedOverlay = cachedTranslation = translated;
        translatedOverlayStatus = status;
        Toast("已显示译文 · 再点翻译查看原文", closeCapture: false);
        surface.Cursor = Cursors.Arrow;
        Refresh();
        surface.InvalidateVisual();
    }


    /// <summary>左右对照：左边原图（框可点选），右边逐行原文与译文。</summary>
    private void ShowPanels(BitmapSource image, TextBoxResult[][] rows, string[] origins, string[] translated, string status)
    {
        if (!IsLoaded)
            return;
        var card = PanelsCard(image, rows, origins, translated, status);
        AddRefresh(card, image, "图片翻译", "", "");
        ShowRecognitionCard(card, recognitionDisplay);
        Close();
        ResultWindows.ScheduleCleanup();
    }

    private static (TextBoxResult[][] Boxes, string[] Text) Paragraphs(TextBoxResult[][] rows, string[] origins)
    {
        List<TextBoxResult[]> boxes = [];
        List<string> paragraphs = [];
        int start = 0;
        for (int i = 1; i <= rows.Length; i++)
        {
            if (i < rows.Length && rows[i - 1].Length > 0 && rows[i].Length > 0)
            {
                var last = rows[i - 1][0];
                var next = rows[i][0];
                double h = Math.Max(1, Math.Max(last.Height, next.Height));
                bool bullet = Regex.IsMatch(origins[i], @"^\s*(?:[•●▪]|[-*]\s|\d+[、.)]\s*)");
                bool heading = origins[i].TrimStart().StartsWith('@') ||
                    (i == 1 && last.Width < next.Width * .6 && next.Y - last.Y > h * 1.28);
                if (!heading && !bullet && next.Y - last.Y < h * 1.65 && Math.Abs(next.X - last.X) < h * 2.4)
                    continue;
            }
            boxes.Add(rows[start..i].SelectMany(row => row).ToArray());
            string joined = string.Join(" ", origins[start..i]);
            joined = Regex.Replace(joined, @"(?<=[a-z])- (?=[a-z])", "-");
            paragraphs.Add(Regex.Replace(joined, @"(?<=[一-鿿]) (?=[一-鿿])", ""));
            start = i;
        }
        return (boxes.ToArray(), paragraphs.ToArray());
    }

    private static FloatCard PanelsCard(BitmapSource image, TextBoxResult[][] rows, string[] origins, string[] translated, string status)
    {
        // Reassemble OCR cells into visual rows for the comparison pane and TSV clipboard.
        bool tabular = false;
        if (rows.Length > 1 && rows.All(r => r.Length == 1) && rows.Length == translated.Length)
        {
            var grouped = GroupLines(rows.Select(r => r[0]).ToArray());
            if (grouped.Length < rows.Length)
            {
                var indices = new Dictionary<TextBoxResult,int>(System.Collections.Generic.ReferenceEqualityComparer.Instance);
                for (int i = 0; i < rows.Length; i++) indices[rows[i][0]] = i;
                origins = grouped.Select(r => string.Join("\t",r.Select(c => c.Value))).ToArray();
                translated = grouped.Select(r => string.Join("\t",r.Select(c => translated[indices[c]]))).ToArray();
                rows = grouped;
                tabular = true;
                status = $"{rows.Length} 行 · 表格对照";
            }
        }
        var card = CreateCard("图片翻译", status + " · 左右对照", result: true);
        var pane = BuildImagePane(image, rows, 400, 360, null, .0);
        var stack = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = stack, Width = 420, Height = 360,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var texts = new List<string>();
        for (int index = 0; index < rows.Length; index++)
        {
            string origin = index < origins.Length ? origins[index] : "";
            string target = index < translated.Length ? translated[index] : "";
            texts.Add(target);
            stack.Children.Add(PairRow(pane, index, origin, target));
        }

        var body = new Grid { Width = 852 };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.Children.Add(pane.Root);
        Grid.SetColumn(scroll, 2);
        body.Children.Add(scroll);
        card.Body.Children.Add(body);

        var showOriginal = CardToggle("显示原文", true);
        showOriginal.Click += (_, _) =>
        {
            foreach (Border item in stack.Children)
                ((StackPanel)item.Child).Children[1].Visibility = showOriginal.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        };
        card.Actions.Children.Add(showOriginal);
        card.Actions.Children.Add(ResultAction(tabular ? "复制表格" : "复制译文", () =>
        {
            Clipboard.SetText(string.Join(tabular ? "\r\n" : "\r\n\r\n", texts));
            card.Status.Text = $"已复制 {texts.Count} 段译文";
            card.Status.Visibility = Visibility.Visible;
        }));
        card.Actions.Children.Add(ResultAction("复制图片", () => Clipboard.SetImage(image)));
        card.Actions.Children.Add(ResultAction("保存图片", () =>
        {
            var path = ExportDialog("PNG 图片|*.png", $"翻译_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            if (path.ShowDialog(card.Window) != true)
                return;
            WritePng(image, path.FileName);
            card.Status.Text = "已保存 " + Path.GetFileName(path.FileName);
            card.Status.Visibility = Visibility.Visible;
        }));
        card.Actions.Children.Add(ResultAction("关闭", () => card.Window.Close(), primary: true));
        return card;
    }

    private static Border PairRow(ImagePane pane, int index, string origin, string target)
    {
        var content = new StackPanel { Margin = new Thickness(12, 9, 12, 10) };
        content.Children.Add(new TextBox
        {
            Text = target, FontSize = 14, Foreground = FloatInk, IsReadOnly = true, BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(0)
        });
        WordDictionary.Attach((TextBox)content.Children[0], (App)Application.Current);
        var original = new TextBox
        {
            Text = origin, FontSize = 11.5, Foreground = FloatMuted, IsReadOnly = true, Background = Brushes.Transparent,
            Padding = new Thickness(0), BorderThickness = new Thickness(0),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0)
        };
        WordDictionary.Attach(original, (App)Application.Current);
        content.Children.Add(original);
        var rest = Kakapia.Theme.Named("FloatRow");
        var restLine = Kakapia.Theme.Named("FloatRowLine");
        var row = new Border
        {
            Child = content, CornerRadius = new CornerRadius(8), Background = rest,
            BorderThickness = new Thickness(1), BorderBrush = restLine,
            Margin = new Thickness(0, 0, 0, 5), Cursor = Cursors.Hand
        };
        row.MouseEnter += (_, _) =>
        {
            row.Background = Kakapia.Theme.Named("FloatRowActive");
            row.BorderBrush = Kakapia.Theme.Named("FloatRowActiveLine");
            pane.Flash(index, true);
        };
        row.MouseLeave += (_, _) =>
        {
            row.Background = rest;
            row.BorderBrush = restLine;
            pane.Flash(index, false);
        };
        return row;
    }

    private sealed class ImagePane
    {
        public Border Root = null!;
        private readonly List<Rectangle> boxes = [];
        private readonly List<Brush> fills = [];

        public void Add(Rectangle box)
        {
            boxes.Add(box);
            fills.Add(box.Fill);
        }

        public void Flash(int index, bool active)
        {
            if (index < 0 || index >= boxes.Count)
                return;
            boxes[index].Fill = active
                ? new SolidColorBrush(Color.FromArgb(92, 93, 107, 232))
                : fills[index];
            boxes[index].StrokeThickness = active ? 2 : 1;
        }
    }

    /// <summary>左侧原图：按识别行画可点的细框，点一行就在右侧定位到对应文字。</summary>
    private static ImagePane BuildImagePane(BitmapSource image, TextBoxResult[][] rows,
        double maxWidth, double maxHeight, Action<int>? pick, double strokeOpacity)
    {
        double scale = Math.Min(1, Math.Min(maxWidth / image.PixelWidth, (maxHeight - 38) / image.PixelHeight));
        double width = Math.Max(1, image.PixelWidth * scale);
        double height = Math.Max(1, image.PixelHeight * scale);
        var inner = new Grid { Width = width, Height = height };
        inner.Children.Add(new Image { Source = image, Width = width, Height = height, Stretch = Stretch.Fill });
        var overlay = new Canvas { Width = width, Height = height, Background = Brushes.Transparent };
        inner.Children.Add(overlay);

        // 缩放用 LayoutTransform，ScrollViewer 才能跟着算出真实可滚动范围。
        var zoom = new ScaleTransform(1, 1);
        inner.LayoutTransform = zoom;
        var ratio = new TextBlock { FontSize = 12, Foreground = FloatMuted, MinWidth = 48,
            TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var scroller = new ScrollViewer
        {
            Content = inner, Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            PanningMode = PanningMode.Both
        };
        var pane = new ImagePane();
        void SetZoom(double value, Point? pointer = null)
        {
            var anchor = pointer ?? new Point(scroller.ViewportWidth / 2, scroller.ViewportHeight / 2);
            var local = scroller.TranslatePoint(anchor, inner);
            double next = Math.Clamp(value, .25, Math.Max(6, 1 / scale));
            zoom.ScaleX = zoom.ScaleY = next;
            ratio.Text = $"{next * scale * 100:0.#}%";
            scroller.UpdateLayout();
            scroller.ScrollToHorizontalOffset(local.X * next - anchor.X);
            scroller.ScrollToVerticalOffset(local.Y * next - anchor.Y);
        }
        scroller.PreviewMouseWheel += (_, e) =>
        {
            SetZoom(zoom.ScaleX * Math.Pow(1.15, e.Delta / 120d), e.GetPosition(scroller));
            e.Handled = true;
        };
        ratio.Text = $"{scale * 100:0.#}%";
        // 放大之后按住左键拖着看：原来只能靠滚动条，图一大就很难挪。
        Point? panFrom = null;
        double panLeft = 0, panTop = 0;
        inner.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                SetZoom(1);
                e.Handled = true;
                return;
            }
            panFrom = e.GetPosition(scroller);
            panLeft = scroller.HorizontalOffset;
            panTop = scroller.VerticalOffset;
            scroller.CaptureMouse();
            scroller.Cursor = Cursors.SizeAll;
        };
        scroller.MouseMove += (_, e) =>
        {
            if (panFrom is not { } start)
                return;
            var now = e.GetPosition(scroller);
            scroller.ScrollToHorizontalOffset(panLeft - (now.X - start.X));
            scroller.ScrollToVerticalOffset(panTop - (now.Y - start.Y));
        };
        scroller.MouseLeftButtonUp += (_, _) =>
        {
            if (panFrom == null)
                return;
            panFrom = null;
            scroller.ReleaseMouseCapture();
            scroller.Cursor = Cursors.Arrow;
        };
        scroller.LostMouseCapture += (_, _) => { panFrom = null; scroller.Cursor = Cursors.Arrow; };
        var stack = new Grid { Width = maxWidth, Height = maxHeight };
        stack.RowDefinitions.Add(new RowDefinition());
        stack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, ToolTip = "滚轮缩放 · 按住左键拖动 · 双击适配" };
        void AddButton(string label, Action action)
        {
            var button = new Button { Content = label, Style = Theme("FloatGhost"), Height = 26,
                Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(2, 0, 2, 0) };
            button.Click += (_, _) => action();
            controls.Children.Add(button);
        }
        AddButton("−", () => SetZoom(zoom.ScaleX / 1.2));
        controls.Children.Add(ratio);
        AddButton("＋", () => SetZoom(zoom.ScaleX * 1.2));
        AddButton("原大", () => SetZoom(1 / scale));
        AddButton("适配", () => SetZoom(1));
        Grid.SetRow(controls, 1);
        stack.Children.Add(scroller);
        stack.Children.Add(controls);
        pane.Root = new Border
        {
            Child = stack, CornerRadius = new CornerRadius(10), BorderBrush = FloatBorder,
            BorderThickness = new Thickness(1), ClipToBounds = true, Background = Kakapia.Theme.Named("FloatPane"),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
        };
        if (rows.Length > 0)
        {
            var bounds = new Rect(0, 0, image.PixelWidth, image.PixelHeight);
            for (int index = 0; index < rows.Length; index++)
            {
                Rect line = LineRect(rows[index], bounds);
                if (line.IsEmpty)
                    continue;
                var box = new Rectangle
                {
                    Width = Math.Max(3, line.Width * scale), Height = Math.Max(3, line.Height * scale),
                    Fill = new SolidColorBrush(Color.FromArgb(22, 93, 107, 232)),
                    Stroke = new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(strokeOpacity * 255, 0, 255), 255, 255, 255)),
                    StrokeThickness = 1, RadiusX = 2, RadiusY = 2,
                    Cursor = pick == null ? Cursors.Arrow : Cursors.Hand,
                    ToolTip = pick == null ? null : string.Join(" ", rows[index].Select(item => item.Value))
                };
                Canvas.SetLeft(box, line.X * scale);
                Canvas.SetTop(box, line.Y * scale);
                if (pick != null)
                {
                    int target = index;
                    box.MouseEnter += (_, _) =>
                    {
                        box.Fill = new SolidColorBrush(Color.FromArgb(66, 93, 107, 232));
                        box.StrokeThickness = 2;
                    };
                    box.MouseLeave += (_, _) =>
                    {
                        box.Fill = new SolidColorBrush(Color.FromArgb(22, 93, 107, 232));
                        box.StrokeThickness = 1;
                    };
                    box.MouseLeftButtonDown += (_, _) => pick(target);
                }
                pane.Add(box);
                overlay.Children.Add(box);
            }
        }
        return pane;
    }

    private static void SelectLine(TextBox editor, TextBoxResult[][] rows, int index)
    {
        if (index < 0 || index >= rows.Length)
            return;
        int start = 0;
        for (int line = 0; line < index; line++)
            start += string.Join(" ", rows[line].Select(item => item.Value)).Length + Environment.NewLine.Length;
        editor.Focus();
        editor.Select(start, string.Join(" ", rows[index].Select(item => item.Value)).Length);
        editor.ScrollToLine(index);
    }

    // ---------- 识别结果：左图右文 ----------

    private static void AddRefresh(FloatCard card, BitmapSource image, string title, string filter, string fileName, TextBox? editor = null)
    {
        bool working = false;
        string? initial = editor?.Text;
        OcrBackend? overrideOcr=null;
        Button button = null!;
        button = ResultAction(title == "图片翻译" ? "重新翻译" : title == "二维码识别" ? "重新扫码" : "重新识别", Run);
        button.ToolTip = "F5 · 使用当前设置重新处理原图";
        if(title!="二维码识别")
        {
            var engines=new ContextMenu {Style=Theme("CaptureMenu")};
            engines.Items.Add(Item("当前设置",()=>{overrideOcr=null;Run();}));
            engines.Items.Add(Item("本地 PaddleOCR",()=>{overrideOcr=OcrBackend.Paddle;Run();}));
            engines.Items.Add(Item("微信 OCR",()=>{overrideOcr=OcrBackend.WeChat;Run();}));
            button.ContextMenu=engines;
            button.ToolTip="F5 重新处理 · 右键切换识别引擎";
        }
        card.Actions.Children.Insert(0, button);
        card.Window.PreviewKeyDown += (_, e) => { if (e.Key == Key.F5) { e.Handled = true; Run(); } };
        async void Run()
        {
            if (working) return;
            if (editor != null && editor.Text != initial && MessageBox.Show(card.Window,
                "重新识别会覆盖已编辑的文字，继续吗？",title,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
            working = true;
            button.IsEnabled = false;
            if (editor != null) editor.IsReadOnly = true;
            card.Status.Visibility = Visibility.Visible;
            card.Status.Text = "正在重新处理原图…";
            try
            {
                var settings = ((App)Application.Current).Settings;
                if(overrideOcr is {} backend)settings=settings with{Ocr=backend};
                bool qr = title == "二维码识别", translate = title == "图片翻译";
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var (rows,text,engine) = qr ? (Array.Empty<TextBoxResult[]>(),await Task.Run(() => DecodeCode(image)),"扫码")
                    : await ReadImage(image,settings,translate);
                if (!card.Window.IsVisible) return;
                if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("没有识别到文字，已保留上次结果。");
                if (qr && TryOpenScan(text, ((App)Application.Current).Settings.AutoOpenQrLinks))
                {
                    card.Window.Close();
                    return;
                }
                FloatCard next;
                TextBox? nextEditor = null;
                if (translate)
                {
                    var (placed,original,parts) = await TranslateLayoutAsync(rows,text,settings);
                    if (!card.Window.IsVisible) return;
                    next = PanelsCard(image,placed,original,parts,$"{engine} · {watch.ElapsedMilliseconds} ms");
                }
                else
                {
                    bool table = title == "表格识别";
                    string value = table ? TableText(rows,text) : title == "公式识别" ? RecognizeFormula(image,rows,text) : text;
                    (next,nextEditor) = OcrCard(title,image,rows,value,filter,fileName,
                        $"{(qr ? CodeKind(text) : engine)} · {value.Length} 字 · {watch.ElapsedMilliseconds} ms",
                        qr ? text : null,table ? TableMarkdown(rows,text) : null);
                }
                AddRefresh(next,image,title,filter,fileName,nextEditor);
                ShowRecognitionCard(next,System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(card.Window).Handle),
                    card.Window.PointToScreen(new Point()));
                card.Window.Close();
            }
            catch (Exception ex) { card.Status.Text = ex.Message; }
            finally
            {
                working = false;
                button.IsEnabled = true;
                if (editor != null) editor.IsReadOnly = false;
            }
        }
    }

    private void ShowText(string title, BitmapSource image, TextBoxResult[][] rows, string value,
        string filter, string fileName, string status, string? link = null, string? markdown = null)
    {
        var (card, editor) = OcrCard(title, image, rows, value, filter, fileName, status, link, markdown);
        AddRefresh(card, image, title, filter, fileName, editor);
        ShowRecognitionCard(card, recognitionDisplay);
        editor.Focus();
        editor.SelectAll();
        if (IsLoaded) Close();
        ResultWindows.ScheduleCleanup();
    }

    private static string OcrTranslationInput(TextBox editor) =>
        editor.SelectionLength > 0 ? editor.SelectedText : editor.Text;

    private static (FloatCard Card, TextBox Editor) OcrCard(string title, BitmapSource image, TextBoxResult[][] rows,
        string value, string filter, string fileName, string status, string? link = null, string? markdown = null)
    {
        var card = CreateCard(title, status, result: true);
        var editor = new TextBox
        {
            Text = value, UndoLimit = 32, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Width = 410, Height = 360,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Style = Theme("FloatInput"),
            FontSize = 13.5, Padding = new Thickness(12, 10, 12, 10)
        };
        // 行距：TextBox 自己没暴露 LineHeight，但里面那层 TextBoxView 认 TextBlock 的附加属性。
        WordDictionary.Attach(editor, (App)Application.Current);
        TextBlock.SetLineHeight(editor, 24);
        TextBlock.SetLineStackingStrategy(editor, LineStackingStrategy.BlockLineHeight);
        bool linked = rows.Length > 0 && value == JoinRows(rows);
        var pane = BuildImagePane(image, rows, 412, 360, linked ? index => SelectLine(editor, rows, index) : null, .42);
        var body = new Grid { Width = 852 };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.Children.Add(pane.Root);
        Grid.SetColumn(editor, 2);
        body.Children.Add(editor);
        card.Body.Children.Add(body);
        if (linked)
            card.Body.Children.Add(new TextBlock
            {
                Text = "点原图上的任意一行，右侧会选中对应文字；右侧可直接改写。",
                FontSize = 10.5, Foreground = FloatMuted, Margin = new Thickness(0, 8, 0, 0)
            });

        var translate = ResultAction("翻译", () =>
        {
            string input = OcrTranslationInput(editor);
            if (string.IsNullOrWhiteSpace(input))
            {
                card.Status.Text = "请先输入或选中要翻译的文字";
                card.Status.Visibility = Visibility.Visible;
                return;
            }
            ((App)System.Windows.Application.Current).ShowTranslationWindow(selection: input);
        }, primary: true);
        translate.ToolTip = "翻译选中的文字，未选择时翻译全文";
        translate.Focusable = false;
        card.Actions.Children.Add(ResultAction("复制", () =>
        {
            Clipboard.SetText(editor.Text);
            card.Status.Text = $"已复制 {editor.Text.Length} 个字符到剪贴板";
            card.Status.Visibility = Visibility.Visible;
        }));
        if (markdown != null)
            card.Actions.Children.Add(ResultAction("复制表格", () =>
            {
                Clipboard.SetText(markdown);
                card.Status.Text = "已复制为 Markdown 表格，可直接粘进文档";
                card.Status.Visibility = Visibility.Visible;
            }));
        if (link != null && WebAddress(link) is { } address)
        {
            void OpenAddress()
            {
                try
                {
                    OpenWebLink(address);
                }
                catch (Exception ex)
                {
                    card.Status.Text = "打不开链接：" + ex.Message;
                    card.Status.Visibility = Visibility.Visible;
                }
            }
            var anchor = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(address.AbsoluteUri))
            {
                ToolTip = address.AbsoluteUri, Foreground = editor.Foreground
            };
            anchor.Click += (_, _) => OpenAddress();
            var line = new TextBlock { Width = 852, Margin = new Thickness(0, 10, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis, Foreground = FloatMuted };
            line.Inlines.Add($"访问 {address.IdnHost}   ↗   ");
            line.Inlines.Add(anchor);
            var app = (App)Application.Current;
            var auto = new CheckBox { Content = "下次直接打开网页", IsChecked = app.Settings.AutoOpenQrLinks,
                Foreground = editor.Foreground, Margin = new Thickness(14,10,0,0),
                ToolTip = "开启后请仅扫描可信来源的二维码。可在设置 → 二维码关闭。" };
            auto.Click += (_, _) =>
            {
                try { app.UpdateSettings(app.Settings with { AutoOpenQrLinks = auto.IsChecked == true }); }
                catch (Exception ex) { auto.IsChecked = app.Settings.AutoOpenQrLinks; card.Status.Text = ex.Message; }
            };
            var linkRow = new DockPanel { Width = 852 };
            DockPanel.SetDock(auto, Dock.Right);
            linkRow.Children.Add(auto);
            line.Width = double.NaN;
            linkRow.Children.Add(line);
            card.Body.Children.Add(linkRow);
            card.Actions.Children.Add(ResultAction("打开链接", OpenAddress));
        }
        card.Actions.Children.Add(ResultAction("保存", () =>
        {
            var path = ExportDialog(filter, fileName);
            if (path.ShowDialog(card.Window) != true)
                return;
            try
            {
                if (Path.GetExtension(path.FileName).Equals(".rtf", StringComparison.OrdinalIgnoreCase))
                {
                    var document = new FlowDocument(new Paragraph(new Run(editor.Text)));
                    using var output = File.Create(path.FileName);
                    new TextRange(document.ContentStart, document.ContentEnd).Save(output, DataFormats.Rtf);
                }
                else
                    File.WriteAllText(path.FileName, editor.Text, new UTF8Encoding(true));
                card.Status.Text = "已保存 " + Path.GetFileName(path.FileName);
                card.Status.Visibility = Visibility.Visible;
            }
            catch (IOException ex) { card.Status.Text = ex.Message; card.Status.Visibility = Visibility.Visible; }
        }));
        card.Actions.Children.Add(translate);
        return (card, editor);
    }

    /// <summary>识别失败也走同一套深色卡片，不再弹系统 MessageBox；可原地重试。</summary>
    private void ShowError(string title, string message, string? retryMode = null)
    {
        var card = CreateCard(title, message);
        var hint = new TextBlock
        {
            Text = retryMode == null
                ? "确认设置后重新操作一次即可。" : "点「重试」再识别一次，或换一个更小、更清晰的区域。",
            FontSize = 11.5, Foreground = FloatMuted, TextWrapping = TextWrapping.Wrap, Width = 420
        };
        card.Body.Children.Add(hint);
        if (retryMode != null)
            card.Actions.Children.Add(CardAction("重试", () =>
            {
                card.Window.Close();
                Recognize(retryMode);
            }));
        card.Actions.Children.Add(CardAction("关闭", () => card.Window.Close(), primary: true));
        ((App)Application.Current).AllowShortReuse(card.Window);
        card.Window.Show();
    }

    private static string ToLatex(string text) => DisplayMath(NormalizeMath(text));

    private static string DisplayMath(string formula) => @"\[" + Environment.NewLine + formula + Environment.NewLine + @"\]";

    private static string NormalizeMath(string text)
    {
        string normalized = text.Replace("×", @"\times ").Replace("÷", @"\div ").Replace("≤", @"\le ")
            .Replace("≥", @"\ge ").Replace("≠", @"\ne ").Replace("π", @"\pi ").Replace("∞", @"\infty ")
            .Replace("²", "^{2}").Replace("³", "^{3}").Replace("−", "-");
        normalized = Regex.Replace(normalized, @"√\s*(\([^)]+\)|[a-zA-Z0-9]+)", match =>
            @"\sqrt{" + match.Groups[1].Value.Trim('(', ')') + "}");
        return normalized;
    }

    private static string RecognizeFormula(BitmapSource image, TextBoxResult[][] rows, string recognized)
    {
        if (rows.Length != 2)
            return ToLatex(recognized);
        var numerator = rows[0];
        var denominator = rows[1];
        double upperBottom = numerator.Max(box => box.Y + box.Height);
        double lowerTop = denominator.Min(box => box.Y);
        double left = Math.Min(numerator.Min(box => box.X), denominator.Min(box => box.X));
        double right = Math.Max(numerator.Max(box => box.X + box.Width), denominator.Max(box => box.X + box.Width));
        double topCenter = (numerator[0].X + numerator.Max(box => box.X + box.Width)) / 2;
        double bottomCenter = (denominator[0].X + denominator.Max(box => box.X + box.Width)) / 2;
        if (right - left < 10 || lowerTop - upperBottom < 2 || Math.Abs(topCenter - bottomCenter) > (right - left) * .3
            || !HasFractionRule(image, new Rect(left, upperBottom, right - left, lowerTop - upperBottom)))
            return ToLatex(recognized);

        string top = NormalizeMath(string.Join(" ", numerator.Select(box => box.Value)));
        string bottom = NormalizeMath(string.Join(" ", denominator.Select(box => box.Value)));
        return DisplayMath(@"\frac{" + top + "}{" + bottom + "}");
    }

    private static bool HasFractionRule(BitmapSource bitmap, Rect gap)
    {
        int x = Math.Max(0, (int)Math.Floor(gap.Left));
        int y = Math.Max(0, (int)Math.Ceiling(gap.Top));
        int width = Math.Min(bitmap.PixelWidth - x, (int)Math.Floor(gap.Width));
        int height = Math.Min(bitmap.PixelHeight - y, (int)Math.Floor(gap.Bottom) - y);
        if (width < 10 || height < 3)
            return false;
        var gray = new FormatConvertedBitmap(bitmap, PixelFormats.Gray8, null, 0);
        var samples = new byte[checked(width * height)];
        gray.CopyPixels(new Int32Rect(x, y, width, height), samples, width, 0);
        for (int row = 1; row < height - 1; row++)
        {
            int darkLine = 0;
            int lightLine = 0;
            int offset = row * width;
            for (int column = 0; column < width; column++)
            {
                int p = offset + column;
                int above = samples[p - width] - samples[p];
                int below = samples[p + width] - samples[p];
                if (above > 45 && below > 45) darkLine++;
                if (above < -45 && below < -45) lightLine++;
            }
            if (Math.Max(darkLine, lightLine) >= width * .72)
                return true;
        }
        return false;
    }
}
