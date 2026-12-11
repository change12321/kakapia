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
        using var bitmap = new Drawing.Bitmap(bounds.Width, bounds.Height, Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(bounds.Location, Drawing.Point.Empty, bounds.Size);
        var data = bitmap.LockBits(new Drawing.Rectangle(Drawing.Point.Empty, bitmap.Size),
            Drawing.Imaging.ImageLockMode.ReadOnly, Drawing.Imaging.PixelFormat.Format32bppRgb);
        try
        {
            BitmapSource image;
            int stride = Math.Abs(data.Stride);
            int bytes = checked(stride * data.Height);
            if (data.Stride > 0)
                image = BitmapSource.Create(data.Width, data.Height, 96, 96, PixelFormats.Bgr32, null, data.Scan0, bytes, stride);
            else
            {
                var pixels = new byte[bytes];
                for (int line = 0; line < data.Height; line++)
                    Marshal.Copy(IntPtr.Add(data.Scan0, line * data.Stride), pixels, line * stride, stride);
                image = BitmapSource.Create(data.Width, data.Height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
            }
            image.Freeze();
            return image;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

}
