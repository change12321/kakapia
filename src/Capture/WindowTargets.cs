using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace Kakapia;

internal sealed class WindowTargets
{
    private readonly List<Rectangle> bounds = [];

    internal static WindowTargets Read(Rectangle desktop)
    {
        var targets = new WindowTargets();
        var className = new StringBuilder(256);
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || IsIconic(window)
                || (ReadDwmFlag(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0))
                return true;

            GetClassName(window, className, className.Capacity);
            if (className.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                return true;

            if (ReadDwmRect(window, 9, out var rect, Marshal.SizeOf<NativeRect>()) != 0
                && !GetWindowRect(window, out rect))
                return true;

            var visible = Rectangle.Intersect(desktop, Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom));
            if (visible.Width >= 3 && visible.Height >= 3)
                targets.bounds.Add(visible);

            return true;
        }, IntPtr.Zero);
        return targets;
    }

    internal Rectangle Find(int x, int y)
    {
        foreach (var rect in bounds)
        {
            if (rect.Contains(x, y))
                return rect;
        }

        return Rectangle.Empty;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        internal int Left, Top, Right, Bottom;
    }

    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int ReadDwmRect(IntPtr window, int attribute, out NativeRect rect, int size);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int ReadDwmFlag(IntPtr window, int attribute, out int flag, int size);
}
