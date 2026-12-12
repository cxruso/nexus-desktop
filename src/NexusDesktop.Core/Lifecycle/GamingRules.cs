using NexusDesktop.Core.Config;

namespace NexusDesktop.Core.Lifecycle;

/// <summary>A running program with a visible window. Path may be null when Windows would not tell us.</summary>
public sealed record ProcessInfo(string ExeName, string? ExePath);

/// <summary>Raw signals collected on Windows (NexusDesktop.Windows.GameSignalCollector).</summary>
public sealed record GamingSnapshot(
    ProcessInfo? Foreground,
    bool ForegroundCoversMonitor,
    bool ExclusiveFullscreen,          // SHQueryUserNotificationState == QUNS_RUNNING_D3D_FULL_SCREEN
    bool PresentationMode,             // QUNS_PRESENTATION_MODE
    IReadOnlyList<ProcessInfo> Running,
    IReadOnlyList<string> SteamLibraries);

public sealed record GamingVerdict(bool ForegroundGame, bool BackgroundGame, string Reason)
{
    public static readonly GamingVerdict None = new(false, false, "");
}

/// <summary>
/// Decides whether a game is running. Phase 2 showed "QUNS busy" alone gives false positives (ChatGPT),
/// so it is not used; a covering window already hides its monitor through occlusion.
/// </summary>
public static class GamingRules
{
    public static GamingVerdict Evaluate(GamingSnapshot s, GamingSettings g)
    {
        bool Never(ProcessInfo p) => g.NeverGames.Any(n => Same(n, p.ExeName));
        bool Always(ProcessInfo p) => g.AlwaysGames.Any(n => Same(n, p.ExeName));
        bool InSteam(ProcessInfo p) => g.DetectSteamLibrary && p.ExePath != null &&
            s.SteamLibraries.Any(root => p.ExePath.StartsWith(root, StringComparison.OrdinalIgnoreCase));

        string? fgReason = null;
        var fg = s.Foreground;
        if (fg != null && !Never(fg))
        {
            if (Always(fg)) fgReason = $"{fg.ExeName} is in alwaysGames";
            else if (s.ExclusiveFullscreen) fgReason = $"{fg.ExeName} runs exclusive fullscreen (D3D)";
            else if (s.ForegroundCoversMonitor && InSteam(fg)) fgReason = $"{fg.ExeName} is fullscreen and installed in a Steam library";
        }

        // Not a foreground game, but a known game is running (minimised, alt-tabbed or windowed).
        var bg = fgReason == null ? s.Running.FirstOrDefault(p => !Never(p) && (Always(p) || InSteam(p))) : null;
        bool background = bg != null;
        var reason = fgReason ?? (background ? $"{bg!.ExeName} is running in the background" : "");
        return new GamingVerdict(fgReason != null, background, reason);
    }

    static bool Same(string a, string b) =>
        string.Equals(Strip(a), Strip(b), StringComparison.OrdinalIgnoreCase);

    static string Strip(string n) => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;
}
