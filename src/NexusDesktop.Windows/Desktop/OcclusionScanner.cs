using System.Drawing;
using static NexusDesktop.Windows.Native.Win32;

namespace NexusDesktop.Windows.Desktop;

public sealed record Coverage(bool[] Covered, string[] CoveredBy);

/// <summary>Per monitor: is the desktop hidden behind windows? (One window covering at least 90 % of the monitor.)</summary>
public static class OcclusionScanner
{
    public const double CoverThreshold = 0.90;
    static readonly HashSet<string> Ignored = new() { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };

    public static Coverage Scan(IReadOnlyList<Rectangle> monitors, ISet<IntPtr> ownWindows)
    {
        var covered = new bool[monitors.Count];
        var by = new string[monitors.Count];
        EnumWindows((h, l) =>
        {
            if (ownWindows.Contains(h) || !IsWindowVisible(h) || IsIconic(h) || IsCloaked(h)) return true;
            if ((GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return true;
            var cls = ClassOf(h);
            if (Ignored.Contains(cls)) return true;
            var b = FrameBounds(h);
            if (b.Width <= 0 || b.Height <= 0) return true;
            for (int i = 0; i < monitors.Count; i++)
            {
                if (covered[i]) continue;
                var inter = Rectangle.Intersect(b, monitors[i]);
                long area = (long)inter.Width * inter.Height, mon = (long)monitors[i].Width * monitors[i].Height;
                if (area >= mon * CoverThreshold) { covered[i] = true; by[i] = cls; }
            }
            return covered.Any(c => !c); // stop once every monitor is covered
        }, IntPtr.Zero);
        return new(covered, by);
    }

    /// <summary>True if the window fills a whole monitor (including the taskbar area), as fullscreen games do.</summary>
    public static bool CoversAMonitor(IntPtr hwnd, IReadOnlyList<Rectangle> monitors)
    {
        if (hwnd == IntPtr.Zero || IsIconic(hwnd)) return false;
        GetWindowRect(hwnd, out var r);
        var wr = r.ToRect();
        return monitors.Any(m => wr.Contains(m));
    }
}
