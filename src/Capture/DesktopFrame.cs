using System;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Kakapia;

internal sealed record DesktopFrame(Drawing.Rectangle Bounds, BitmapSource Image)
{
    internal static DesktopFrame Take()
    {
        var bounds = Forms.SystemInformation.VirtualScreen;
        return new DesktopFrame(bounds, Read(bounds));
    }

    internal static BitmapSource Read(Drawing.Rectangle bounds)
    {
        int stride = checked(bounds.Width * 4);
        var info = new BitmapInfo
        {
            Size = 40, Width = bounds.Width, Height = -bounds.Height, Planes = 1, Bits = 32
        };
        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        IntPtr memory = IntPtr.Zero, image = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            memory = CreateCompatibleDC(screen);
            if (memory == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            image = CreateDIBSection(screen, ref info, 0, out var bits, IntPtr.Zero, 0);
            if (image == IntPtr.Zero || bits == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            previous = SelectObject(memory, image);
            if (previous == IntPtr.Zero || !BitBlt(memory, 0, 0, bounds.Width, bounds.Height, screen, bounds.Left, bounds.Top, 0x00CC0020))
                throw new System.ComponentModel.Win32Exception();
            GdiFlush();
            var result = BitmapSource.Create(bounds.Width, bounds.Height, 96, 96, PixelFormats.Bgr32, null,
                bits, checked(stride * bounds.Height), stride);
            result.Freeze();
            return result;
        }
        finally
        {
            if (previous != IntPtr.Zero) SelectObject(memory, previous);
            if (memory != IntPtr.Zero) DeleteDC(memory);
            if (image != IntPtr.Zero) DeleteObject(image);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential, Size = 40)]
    private struct BitmapInfo
    {
        internal int Size, Width, Height;
        internal ushort Planes, Bits;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
}
