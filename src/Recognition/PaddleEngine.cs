using System;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Media;
using System.Threading;
using RapidOcrNet;
using Microsoft.ML.OnnxRuntime;
using SkiaSharp;

namespace Kakapia;

/// <summary>
/// 本机 PaddleOCR（RapidOcrNet 驱动随包的 PP-OCRv5 模型）。
/// 识别块切得干净——图标一般单独成块或直接忽略——所以除了当识别引擎，
/// 也用来给微信 OCR 的“图标幻觉”补正文。
/// </summary>
internal static class PaddleEngine
{
    private static readonly object Gate = new();
    private static RapidOcr? engine;
    private static long lastOperation;
    private static readonly Timer idleTimer = new(_ => ReleaseIfIdle(), null, Timeout.Infinite, Timeout.Infinite);
    internal static volatile int IdleMilliseconds = 8_000;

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
            engine.Dispose();
            engine = null;
        }
    }

    /// <summary>读整张图的文字块，带原图像素坐标。</summary>
    internal static OcrLine[] Read(BitmapSource image)
    {
        lock (Gate)
        {
            if (engine == null)
            {
                string root = Path.Combine(AppContext.BaseDirectory, "Models");
                var instance = new RapidOcr();
                try
                {
                    using var options = new SessionOptions
                    {
                        IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount, 1, 4),
                        InterOpNumThreads = 1,
                        EnableCpuMemArena = false
                    };
                    instance.InitModels(Path.Combine(root, "ch_PP-OCRv5_mobile_det.onnx"),
                        Path.Combine(root, "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx"),
                        Path.Combine(root, "ch_PP-OCRv5_rec_mobile.onnx"), Path.Combine(root, "ppocrv5_dict.txt"), options);
                    engine = instance;
                }
                catch
                {
                    instance.Dispose();
                    throw;
                }
            }
            try
            {
                var pixels = image.Format == PixelFormats.Bgra32
                    ? image : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
                using var bitmap = new SKBitmap(pixels.PixelWidth, pixels.PixelHeight,
                    SKColorType.Bgra8888, SKAlphaType.Unpremul);
                pixels.CopyPixels(Int32Rect.Empty, bitmap.GetPixels(), bitmap.ByteCount, bitmap.RowBytes);
                return engine.Detect(bitmap, RapidOcrOptions.Default with { TextScore = 0.5f }).TextBlocks
                .Where(block => !string.IsNullOrWhiteSpace(block.Text) && block.BoxPoints is { Length: > 0 })
                .Select(block => new OcrLine(block.Text.Trim(),
                    block.BoxPoints.Min(point => point.X), block.BoxPoints.Min(point => point.Y),
                    block.BoxPoints.Max(point => point.X) - block.BoxPoints.Min(point => point.X),
                    block.BoxPoints.Max(point => point.Y) - block.BoxPoints.Min(point => point.Y)))
                .ToArray();
            }
            finally
            {
                lastOperation = Environment.TickCount64;
                idleTimer.Change(IdleMilliseconds, Timeout.Infinite);
            }
        }
    }
}
