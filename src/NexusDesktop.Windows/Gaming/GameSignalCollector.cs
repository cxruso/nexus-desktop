using System.Diagnostics;
using System.Drawing;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using NexusDesktop.Core.Lifecycle;
using NexusDesktop.Core.Logging;
using static NexusDesktop.Windows.Native.Win32;

namespace NexusDesktop.Windows.Gaming;

/// <summary>
/// Collects the raw signals for <see cref="GamingRules"/>. The foreground check is cheap and runs on every evaluation;
/// the list of running programs is refreshed at most every <see cref="RunningRefresh"/>.
/// </summary>
public sealed class GameSignalCollector
{
    public static readonly TimeSpan RunningRefresh = TimeSpan.FromSeconds(5);
    static readonly HashSet<string> ShellClasses = new() { "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd" };

    readonly int _ownPid = Environment.ProcessId;
    IReadOnlyList<ProcessInfo> _running = Array.Empty<ProcessInfo>();
    DateTime _runningAt = DateTime.MinValue;
    IReadOnlyList<string> _steamLibraries;

    public IReadOnlyList<string> SteamLibraries => _steamLibraries ??= FindSteamLibraries();

    public GamingSnapshot Collect(IReadOnlyList<Rectangle> monitors, ISet<IntPtr> ownWindows)
    {
        ProcessInfo fg = null;
        bool covers = false;
        var fgw = GetForegroundWindow();
        if (fgw != IntPtr.Zero && !ownWindows.Contains(fgw) && !ShellClasses.Contains(ClassOf(fgw)))
        {
            uint pid = WindowProcessId(fgw);
            if (pid != 0 && pid != _ownPid)
            {
                var path = ProcessPath(pid);
                fg = new ProcessInfo(path != null ? Path.GetFileName(path) : $"pid{pid}", path);
                covers = Desktop.OcclusionScanner.CoversAMonitor(fgw, monitors);
            }
        }
        int quns = 0;
        SHQueryUserNotificationState(out quns);

        if (DateTime.UtcNow - _runningAt > RunningRefresh) { _running = RunningWithWindows(); _runningAt = DateTime.UtcNow; }
        return new GamingSnapshot(fg, covers, quns == QUNS_RUNNING_D3D_FULL_SCREEN, quns == QUNS_PRESENTATION_MODE, _running, SteamLibraries);
    }

    /// <summary>Programs that own a visible top-level window (cheap: one EnumWindows pass, one path query per process).</summary>
    IReadOnlyList<ProcessInfo> RunningWithWindows()
    {
        var pids = new HashSet<uint>();
        EnumWindows((h, l) => { if (IsWindowVisible(h)) pids.Add(WindowProcessId(h)); return true; }, IntPtr.Zero);
        pids.Remove((uint)_ownPid);
        var list = new List<ProcessInfo>();
        foreach (var pid in pids)
        {
            var path = ProcessPath(pid);
            if (path != null) list.Add(new ProcessInfo(Path.GetFileName(path), path));
        }
        return list;
    }

    /// <summary>Steam library "common" folders from Steam's own libraryfolders.vdf (read-only).</summary>
    static IReadOnlyList<string> FindSteamLibraries()
    {
        var result = new List<string>();
        try
        {
            var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
            var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            var roots = new List<string> { steam };
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                    roots.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            foreach (var r in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var common = Path.GetFullPath(Path.Combine(r, "steamapps", "common")) + Path.DirectorySeparatorChar;
                if (Directory.Exists(common)) result.Add(common);
            }
        }
        catch (Exception ex) { Log.Warn("could not read Steam libraries: " + ex.Message); }
        Log.Info($"steam libraries: {(result.Count == 0 ? "none" : string.Join(", ", result))}");
        return result;
    }
}
