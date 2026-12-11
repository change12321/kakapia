using System;
using System.IO;
using System.Windows.Input;

namespace Kakapia;

/// <summary>
/// 截图时的十字准星光标。
///
/// 系统自带的 Cursors.Cross 是一条纯黑细十字，压在深色截图上几乎看不见；框选阶段原来用的是
/// 斜向双箭头（SizeNWSE），跟"拉一个框"这件事也没关系。这里在内存里画一个 32×32 的 .cur：
/// 白芯 + 黑描边的十字，中心留 3px 空隙，正好能看清指针压住的那个像素。
/// 生成失败就退回系统十字，不影响截图。
/// </summary>
internal static class CaptureCursor
{
    private const int Size = 32;
    private const int Center = Size / 2;
    private const int Gap = 3;
    private const int Arm = 13;

    private static Cursor? cross;

    internal static Cursor Cross => cross ??= Build() ?? Cursors.Cross;

    private static Cursor? Build()
    {
        try
        {
            using var stream = new MemoryStream(WriteCursor());
            return new Cursor(stream);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static byte[] WriteCursor()
    {
        const int xorBytes = Size * Size * 4;
        const int maskBytes = Size * Size / 8;
        const int imageBytes = 40 + xorBytes + maskBytes;
        var file = new byte[22 + imageBytes];
        using var writer = new BinaryWriter(new MemoryStream(file));

        writer.Write((ushort)0);                    // reserved
        writer.Write((ushort)2);                    // type: cursor
        writer.Write((ushort)1);                    // one image
        writer.Write((byte)Size);                   // width
        writer.Write((byte)Size);                   // height
        writer.Write((byte)0);                      // palette colours
        writer.Write((byte)0);                      // reserved
        writer.Write((ushort)Center);               // hotspot x
        writer.Write((ushort)Center);               // hotspot y
        writer.Write((uint)imageBytes);
        writer.Write((uint)22);                     // first image offset

        writer.Write(40);                           // BITMAPINFOHEADER size
        writer.Write(Size);
        writer.Write(Size * 2);                     // XOR + AND planes
        writer.Write((ushort)1);                    // planes
        writer.Write((ushort)32);                   // bits per pixel
        writer.Write(0);                            // BI_RGB
        writer.Write(xorBytes + maskBytes);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);

        var pixels = new uint[Size * Size];         // 0xAARRGGBB, blank = transparent
        const uint ink = 0xFF000000, paper = 0xFFFFFFFF;

        for (int arm = 0; arm < 4; arm++)
        {
            int dx = arm == 0 ? 1 : arm == 1 ? -1 : 0;
            int dy = arm == 2 ? 1 : arm == 3 ? -1 : 0;
            for (int step = Gap; step <= Arm; step++)
            {
                int x = Center + dx * step;
                int y = Center + dy * step;
                Plot(pixels, x, y, paper);
                // 黑描边跟着白芯一起走，深浅背景上都看得见
                Plot(pixels, x + Math.Abs(dy), y + Math.Abs(dx), ink);
                Plot(pixels, x - Math.Abs(dy), y - Math.Abs(dx), ink);
            }
        }

        // 位图自下而上存放
        for (int y = Size - 1; y >= 0; y--)
            for (int x = 0; x < Size; x++)
                writer.Write(pixels[y * Size + x]);

        // AND 掩码全 0：完全交给 32 位 alpha 通道
        for (int i = 0; i < maskBytes; i++)
            writer.Write((byte)0);

        return file;
    }

    private static void Plot(uint[] pixels, int x, int y, uint color)
    {
        if (x < 0 || y < 0 || x >= Size || y >= Size)
            return;
        pixels[y * Size + x] = color;
    }
}
