using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Kakapia;

internal static class ResultWindows
{
    private static DispatcherTimer? cleanup;
    private static int closed;
    private static long nextTrim;
    private static bool trimWhenInactive;

    internal static void Configure(Window window)
    {
        window.UseLayoutRounding = true;
        window.Topmost = false;
        window.SourceInitialized += (_, _) =>
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
            int rounded = 2;
            DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 33, ref rounded, sizeof(int));
        };
        window.Deactivated += (_, _) =>
        {
            if (trimWhenInactive) ScheduleCleanup();
        };
        window.Closed += (_, _) => { closed++; ScheduleCleanup(); };
    }

    // BitmapSource owns native memory. Coalesce a burst of closes into one idle collection.
    internal static void ScheduleCleanup()
    {
        if (cleanup == null)
        {
            cleanup = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
                { Interval = TimeSpan.FromMilliseconds(700) };
            cleanup.Tick += (_, _) =>
            {
                cleanup.Stop();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Default, blocking: false, compacting: false);
                int count = closed;
                closed = 0;
                // Return cold resident pages only after a batch of closes while the app is in the background.
                if (Application.Current == null) return;
                if (!System.Linq.Enumerable.Any(System.Linq.Enumerable.Cast<Window>(Application.Current.Windows), w => w.IsVisible))
                {
                    // The translation worker can stay warm briefly after its last window closes.
                    EmptyWorkingSet(new IntPtr(-1));
                    return;
                }
                if ((!trimWhenInactive && count < 3) || Environment.TickCount64 < nextTrim) return;
                trimWhenInactive = true;
                foreach (Window other in Application.Current.Windows)
                    if (other.IsActive || other.Topmost || other is CaptureWindow) return;
                trimWhenInactive = false;
                nextTrim = Environment.TickCount64 + 60000;
                EmptyWorkingSet(new IntPtr(-1));
            };
        }
        cleanup.Stop();
        cleanup.Start();
    }

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr process);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
