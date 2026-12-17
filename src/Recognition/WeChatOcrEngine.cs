using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace Kakapia;

/// <summary>
/// 微信 OCR：把微信自带的 WeChatOCR.exe 和 FPOCR 模型（wco_data 目录）随包带着，
/// 走 mmmojo 通道在后台驱动它，不联网、不用装微信、不用登录。
/// 中文识别比 Paddle 准，一行一块坐标，正好能给图片翻译贴回原位。
/// 封装来自 https://github.com/ZGGSONG/WeChatOcr （作者声明仅供学习，勿商用）。
/// </summary>
internal static class WeChatOcrEngine
{
    private static readonly object Gate = new();
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(25);
    private static WeChatOcr.ImageOcr? engine;
    private static string? lastError;
    private static long lastOperation;
    internal static volatile int IdleMilliseconds = 8_000;
    private static readonly Timer idleTimer = new(_ => ReleaseIfIdle(), null, Timeout.Infinite, Timeout.Infinite);

    private static void ReleaseIfIdle()
    {
        lock (Gate)
        {
            if (engine == null) return;
            long remaining = IdleMilliseconds - (Environment.TickCount64 - lastOperation);
            if (remaining > 0)
            {
                idleTimer.Change((int)remaining, Timeout.Infinite);
                return;
            }
            Restart();
        }
    }

    internal static string DataRoot => Path.Combine(AppContext.BaseDirectory, "wco_data");
    internal static string ExePath => Path.Combine(DataRoot, "WeChatOCR.exe");

    /// <summary>引擎文件在不在。只查文件，不启动进程。</summary>
    internal static bool Installed =>
        File.Exists(ExePath) && File.Exists(Path.Combine(DataRoot, "mmmojo_64.dll"));

    internal static string MissingHint =>
        "没找到 wco_data\\WeChatOCR.exe。微信 OCR 靠随包的引擎文件运行，把 wco_data 目录放回程序目录即可。";

    /// <summary>设置页里显示的一句话状态。</summary>
    internal static string State()
    {
        if (!Installed)
            return "缺 wco_data 引擎文件";
        if (lastError is { Length: > 0 })
            return lastError;
        var started = Volatile.Read(ref engine) != null;
        return started ? "已启动，离线可用" : "离线可用（首次识别约 1 秒）";
    }

    /// <summary>退出前收尾：把 WeChatOCR.exe 子进程一起带走，别留后台。</summary>
    internal static void Shutdown()
    {
        lock (Gate)
        {
            idleTimer.Change(Timeout.Infinite, Timeout.Infinite);
            var running = engine;
            engine = null;
            if (running == null)
                return;
            try
            {
                running.Dispose();
            }
            catch
            {
                // 退出阶段不抛：子进程会随 mmmojo 环境一起结束。
            }
        }
    }

    /// <summary>跑一次识别，返回带坐标的行。</summary>
    internal static Task<OcrReading> RecognizeAsync(BitmapSource image, CancellationToken token = default)
    {
        var copy = image.IsFrozen ? image : (BitmapSource)image.GetAsFrozen();
        return Task.Run(() => Run(copy, token), token);
    }

    private static OcrReading Run(BitmapSource image, CancellationToken token)
    {
        if (!Installed)
            throw new InvalidOperationException(MissingHint);
        token.ThrowIfCancellationRequested();

        lock (Gate)
        {
            if (engine == null)
                engine = Create();
            var active = engine;
            var slot = new TaskCompletionSource<WeChatOcr.WeChatOcrResult?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            string temp = Path.Combine(Path.GetTempPath(),
                "kakapia-wx-" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                Encode(image, temp);
                // 同一时刻只发一张：微信引擎是单通道，回调按 taskId 回到这里。
                active.Run(temp, (_, result) => slot.TrySetResult(result));
                if (!slot.Task.Wait(Patience, token))
                {
                    lastError = "上一次识别超时，已重启引擎";
                    Restart();
                    throw new TimeoutException("微信 OCR 25 秒没返回，已重启引擎，请再试一次。");
                }
                var reading = Convert(slot.Task.Result);
                if (reading.Text.Trim().Length == 0)
                    throw new InvalidOperationException("微信 OCR 没读出文字，换一张试试或改选内置 PaddleOCR。");
                lastError = null;
                return reading;
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (TimeoutException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 引擎崩了（子进程被杀、dll 被拦）就重建，下一张还是一条好汉。
                lastError = "引擎异常，已重建：" + ex.Message;
                Restart();
                throw new InvalidOperationException("微信 OCR 启动失败：" + ex.Message, ex);
            }
            finally
            {
                lastOperation = Environment.TickCount64;
                idleTimer.Change(IdleMilliseconds, Timeout.Infinite);
                try
                {
                    File.Delete(temp);
                }
                catch
                {
                    // 临时文件删不掉不要紧，下次覆盖时再清。
                }
            }
        }
    }

    private static WeChatOcr.ImageOcr Create()
    {
        // wco_data 跟着 exe 走；DataLocation 必须在本机任何 mmmojo 调用之前设定。
        WeChatOcr.DataLocation.SetBaseDirectory(AppContext.BaseDirectory);
        return new WeChatOcr.ImageOcr();
    }

    private static void Restart()
    {
        var dead = engine;
        engine = null;
        if (dead == null)
            return;
        try
        {
            dead.Dispose();
        }
        catch
        {
            // 重建失败不拦调用方，剩下的交给下一次 Create。
        }
    }

    /// <summary>把微信的整行结果翻成统一结构：一行一块，坐标是原图像素。</summary>
    private static OcrReading Convert(WeChatOcr.WeChatOcrResult? result)
    {
        var lines = new List<OcrLine>();
        foreach (var item in result?.OcrResult?.SingleResult ?? [])
        {
            if (item == null || string.IsNullOrWhiteSpace(item.SingleStrUtf8))
                continue;
            double width = item.Right - item.Left;
            double height = item.Bottom - item.Top;
            if (width <= 0 || height <= 0)
                continue;
            // 微信自己给的置信度，低于 0.3 的基本是背景噪点。
            if (item.SingleRate > 0 && item.SingleRate < 0.3f)
                continue;
            lines.Add(new OcrLine(item.SingleStrUtf8.Trim(), item.Left, item.Top, width, height));
        }
        lines = [.. lines.OrderBy(line => line.Y).ThenBy(line => line.X)];
        return new OcrReading(string.Join(Environment.NewLine, lines.Select(line => line.Text)), lines);
    }

    private static void Encode(BitmapSource image, string path)
    {
        // 微信的识别模型按 24/32 位无 alpha 的位图训练：带 alpha 的 PNG 进去，
        // 图标和小字容易被识别成随机汉字，这里先落到 Bgr32 再编码。
        BitmapSource frame = image;
        if (image.Format != System.Windows.Media.PixelFormats.Bgr24
            && image.Format != System.Windows.Media.PixelFormats.Bgr32)
            frame = new FormatConvertedBitmap(image, System.Windows.Media.PixelFormats.Bgr32, null, 0);
        using var stream = File.Create(path);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(frame));
        encoder.Save(stream);
    }
}
