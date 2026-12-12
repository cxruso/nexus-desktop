using System.Drawing;
using System.Windows.Forms;
using NexusDesktop.Core.Logging;
using static NexusDesktop.Windows.Native.Win32;

namespace NexusDesktop.Windows.Desktop;

public enum DesktopLayout { Unknown, Raised24H2, Classic }

/// <summary>Where wallpaper windows go. All of this depends on undocumented Explorer behaviour (decision D2).</summary>
public sealed record DesktopTarget(IntPtr Progman, IntPtr Parent, IntPtr InsertAfter, DesktopLayout Layout)
{
    public bool IsValid => Parent != IntPtr.Zero && Layout != DesktopLayout.Unknown;
}

public static class DesktopAttachment
{
    /// <summary>True when Explorer's desktop and taskbar both exist (false during an Explorer restart).</summary>
    public static bool ShellAvailable => FindWindow("Progman", null) != IntPtr.Zero && FindWindow("Shell_TrayWnd", null) != IntPtr.Zero;

    public static DesktopTarget Prepare()
    {
        var progman = FindWindow("Progman", null);
        if (progman == IntPtr.Zero) return new(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, DesktopLayout.Unknown);

        // Undocumented: asks Explorer to create the wallpaper WorkerW / split the desktop layers.
        SendMessageTimeout(progman, 0x052C, (IntPtr)0xD, (IntPtr)1, SMTO_NORMAL, 1000, out _);
        SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, SMTO_NORMAL, 1000, out _);

        var defView = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (defView != IntPtr.Zero) return new(progman, progman, defView, DesktopLayout.Raised24H2);

        // Classic (pre-24H2): the icon view lives in a top-level WorkerW; the wallpaper WorkerW comes right after it.
        IntPtr host = IntPtr.Zero;
        EnumWindows((h, l) =>
        {
            if (FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero) return true;
            host = FindWindowEx(IntPtr.Zero, h, "WorkerW", null);
            return false;
        }, IntPtr.Zero);
        return new(progman, host, IntPtr.Zero, host == IntPtr.Zero ? DesktopLayout.Unknown : DesktopLayout.Classic);
    }

    /// <summary>True if our windows are still inside the desktop Explorer currently shows.</summary>
    public static bool StillAttached(DesktopTarget t, IEnumerable<IntPtr> windows)
    {
        if (t == null || !IsWindow(t.Parent)) return false;
        return windows.All(h => h != IntPtr.Zero && IsWindow(h) && GetParent(h) == t.Parent);
    }

    public static string Describe()
    {
        var progman = FindWindow("Progman", null);
        if (progman == IntPtr.Zero) return "Progman: none";
        var parts = new List<string>();
        foreach (var c in Children(progman))
        {
            if (GetParent(c) != progman) continue;
            GetWindowRect(c, out var r);
            parts.Add($"{ClassOf(c)}(0x{c:X}{(IsWindowVisible(c) ? "" : ",hidden")},{r.Left},{r.Top},{r.Right - r.Left}x{r.Bottom - r.Top})");
        }
        return $"Progman 0x{progman:X} children (top->bottom): " + string.Join(" > ", parts);
    }

    /// <summary>Forces Explorer to repaint the wallpaper (after our windows are gone).</summary>
    public static void Repaint()
    {
        var progman = FindWindow("Progman", null);
        if (progman != IntPtr.Zero)
            RedrawWindow(progman, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN | RDW_UPDATENOW | RDW_FRAME);
    }

    /// <summary>True when the point is over bare desktop (no window of another program on top).</summary>
    public static bool IsDesktopAt(POINT pt)
    {
        var w = WindowFromPoint(pt);
        if (w == IntPtr.Zero) return false;
        var cls = ClassOf(GetAncestor(w, GA_ROOT));
        return cls == "Progman" || cls == "WorkerW";
    }
}

/// <summary>A child window inside the desktop layer covering one monitor. WebView2 renders into it.</summary>
public sealed class DesktopChildWindow : NativeWindow, IDisposable
{
    public Rectangle ScreenBounds { get; }
    public int MonitorIndex { get; }

    public DesktopChildWindow(int monitorIndex, Rectangle screenBounds) { MonitorIndex = monitorIndex; ScreenBounds = screenBounds; }

    public void Create(DesktopTarget t)
    {
        var pt = new POINT { X = ScreenBounds.X, Y = ScreenBounds.Y };
        ScreenToClient(t.Parent, ref pt);
        var cp = new CreateParams
        {
            Caption = $"NexusDesktop.Monitor{MonitorIndex}",
            X = pt.X, Y = pt.Y, Width = ScreenBounds.Width, Height = ScreenBounds.Height,
            Style = WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
            // WS_EX_LAYERED (alpha 255) is required for a child of Progman on 24H2 to be composed at all.
            ExStyle = WS_EX_LAYERED,
            Parent = t.Parent,
        };
        try { CreateHandle(cp); }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Log.Warn($"monitor {MonitorIndex}: creating the child window failed (win32 {ex.NativeErrorCode}); using popup + SetParent");
            cp.Parent = IntPtr.Zero;
            cp.Style = WS_POPUP | WS_CLIPCHILDREN;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            CreateHandle(cp);
            SetWindowLong(Handle, GWL_STYLE, WS_CHILD | WS_CLIPCHILDREN | WS_CLIPSIBLINGS);
            if (SetParent(Handle, t.Parent) == IntPtr.Zero)
                throw new InvalidOperationException($"SetParent failed ({System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        }
        if (!SetLayeredWindowAttributes(Handle, 0, 255, LWA_ALPHA))
            Log.Warn($"monitor {MonitorIndex}: SetLayeredWindowAttributes failed ({System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        SetWindowPos(Handle, t.InsertAfter, pt.X, pt.Y, ScreenBounds.Width, ScreenBounds.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    public bool Alive => Handle != IntPtr.Zero && IsWindow(Handle);

    public void Dispose()
    {
        try { if (Handle != IntPtr.Zero) DestroyHandle(); } catch { }
    }
}
