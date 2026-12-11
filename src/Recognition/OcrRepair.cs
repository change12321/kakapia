using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace Kakapia;

/// <summary>
/// 微信 OCR 有个毛病：界面上的小图标、开关、徽标会被读成几个随机汉字，
/// 还和真文字并成同一行（例如「识别漵紙撃翻译」「左边釃宽选釦舾砬龄喲胺项」）。
/// 引擎本身给不出字符置信度，所以这里拿本机 PaddleOCR 的干净切块来对照：
/// 对得上的整行改用 Paddle 的文本，对不上的只把可疑字符剔掉。
/// 只在真的出现可疑字符时才唤起 Paddle，正常的文档截图不会多付这份时间。
/// </summary>
internal static partial class OcrRepair
{
    private static readonly HashSet<char> Common = [.. CommonHanzi];

    /// <summary>这一行里有没有「不像是正文」的字符。</summary>
    internal static bool Suspect(string text)
    {
        int odd = 0, letters = 0;
        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
                continue;
            letters++;
            if (IsOdd(c))
                odd++;
        }
        // 大半都是可疑字符，说明这行本来就是繁体 / 日文 / 特殊符号，别动它。
        return letters > 0 && odd > 0 && odd * 2 < letters;
    }

    /// <summary>按 Paddle 的干净切块修一遍；没可疑字符就原样返回。</summary>
    internal static async Task<OcrReading> RepairAsync(OcrReading reading, BitmapSource image)
    {
        if (!reading.Lines.Any(line => Suspect(line.Text)))
            return reading;
        OcrLine[] reference;
        try
        {
            reference = await Task.Run(() => PaddleEngine.Read(image)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Paddle 起不来也不能把识别结果废掉，退回只剔可疑字符。
            reference = [];
        }
        var repaired = new List<OcrLine>(reading.Lines.Count);
        foreach (var line in reading.Lines)
        {
            if (!Suspect(line.Text))
            {
                repaired.Add(line);
                continue;
            }
            var hits = reference
                .Where(candidate => Overlaps(line, candidate) && !Suspect(candidate.Text))
                .OrderBy(candidate => candidate.X)
                .ToList();
            if (hits.Count > 0)
            {
                // 坐标还用微信这一行的：它切行更准，Paddle 只补文本。
                string text = string.Join(" ", hits.Select(hit => hit.Text)).Trim();
                if (text.Length > 0)
                    repaired.Add(line with { Text = text });
                continue;
            }
            string cleaned = Strip(line.Text);
            if (cleaned.Trim().Length > 0)
                repaired.Add(line with { Text = cleaned });
        }
        return new OcrReading(
            string.Join(Environment.NewLine, repaired.Select(line => line.Text)), repaired);
    }

    /// <summary>只留正文：去掉图标字形、私有区、制表符、装饰符号和生僻汉字。</summary>
    internal static string Strip(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
            if (!IsOdd(c))
                builder.Append(c);
        return builder.ToString().Trim();
    }

    private static bool Overlaps(OcrLine left, OcrLine right)
    {
        double x1 = Math.Max(left.X, right.X);
        double x2 = Math.Min(left.X + left.Width, right.X + right.Width);
        double y1 = Math.Max(left.Y, right.Y);
        double y2 = Math.Min(left.Y + left.Height, right.Y + right.Height);
        if (x2 <= x1 || y2 <= y1)
            return false;
        double smaller = Math.Min(left.Width * left.Height, right.Width * right.Height);
        return smaller > 0 && (x2 - x1) * (y2 - y1) / smaller >= 0.5;
    }

    private static bool IsOdd(char c)
    {
        if (char.IsControl(c))
            return c is not ('\t' or '\r' or '\n');
        if (c is >= '\uE000' and <= '\uF8FF') return true;   // 私有区：图标字体的字形本体
        if (c is >= '\u2190' and <= '\u21FF') return true;   // 箭头
        if (c is >= '\u2460' and <= '\u24FF') return true;   // ①② Ⓐ
        if (c is >= '\u2500' and <= '\u257F') return true;   // 制表符 ║
        if (c is >= '\u25A0' and <= '\u25FF') return true;   // 几何图形
        if (c is >= '\u3400' and <= '\u4DBF') return true;   // CJK 扩展 A
        if (c is >= '\uF900' and <= '\uFAFF') return true;   // 兼容汉字
        return c is >= '\u4E00' and <= '\u9FFF' && !Common.Contains(c);
    }
}
