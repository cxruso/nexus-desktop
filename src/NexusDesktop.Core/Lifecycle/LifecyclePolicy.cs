using NexusDesktop.Core.Config;

namespace NexusDesktop.Core.Lifecycle;

/// <summary>What one monitor's renderer should be doing. Ordered from cheapest to most expensive.</summary>
public enum ViewState
{
    /// <summary>No renderer for this monitor at all.</summary>
    Unloaded,
    /// <summary>Renderer process frozen (TrySuspend); keeps memory, uses no CPU/GPU.</summary>
    Suspended,
    /// <summary>Covered by windows: not drawing, can resume instantly.</summary>
    Hidden,
    /// <summary>Visible, draws only on change (input, data); no ambient animation.</summary>
    Static,
    /// <summary>Visible, ambient animation allowed.</summary>
    Active,
}

public sealed record MonitorSignal(int Index, bool Enabled, bool Covered, bool InCommandMode, TimeSpan HiddenFor);

public sealed record LifecycleInputs(
    bool ShellAvailable,
    bool UserPaused,
    bool FailureLockout,
    bool SessionLocked,
    bool DisplaysOff,
    GamingVerdict Gaming,
    /// <summary>How long every monitor has been continuously covered (zero if any is visible).</summary>
    TimeSpan AllHiddenFor,
    IReadOnlyList<MonitorSignal> Monitors);

public sealed record LifecycleDecision(bool Hold, bool Loaded, IReadOnlyList<ViewState> Views, string Reason);

/// <summary>
/// Pure decision function for rendering and resource use. Everything that costs CPU, GPU or memory is decided here,
/// so the rules can be unit-tested and changed in one place.
/// </summary>
public static class LifecyclePolicy
{
    public static LifecycleDecision Decide(LifecycleInputs i, PerformanceSettings perf, GamingSettings gaming)
    {
        // While Explorer restarts, every signal is unreliable (Phase 2: false "fullscreen" reports). Change nothing.
        if (!i.ShellAvailable) return new(true, false, Array.Empty<ViewState>(), "shell unavailable, holding state");

        bool command = i.Monitors.Any(m => m.InCommandMode);
        string? unloadReason =
            i.FailureLockout ? "renderer failed repeatedly; staying on the normal wallpaper" :
            i.UserPaused ? "paused by user" :
            i.Gaming.ForegroundGame && !command ? $"game in foreground ({i.Gaming.Reason})" :
            perf.UnloadAfterHiddenMinutes > 0 && !command && i.AllHiddenFor >= TimeSpan.FromMinutes(perf.UnloadAfterHiddenMinutes)
                ? $"desktop hidden for {perf.UnloadAfterHiddenMinutes}+ minutes" : null;
        if (unloadReason != null || i.Monitors.All(m => !m.Enabled))
            return new(false, false, i.Monitors.Select(_ => ViewState.Unloaded).ToList(), unloadReason ?? "no monitor enabled");

        if (i.SessionLocked || i.DisplaysOff)
            return new(false, true, i.Monitors.Select(m => m.Enabled ? ViewState.Suspended : ViewState.Unloaded).ToList(),
                i.SessionLocked ? "session locked" : "displays off");

        var views = new List<ViewState>();
        foreach (var m in i.Monitors)
        {
            if (!m.Enabled) views.Add(ViewState.Unloaded);
            else if (m.InCommandMode) views.Add(ViewState.Active);
            else if (m.Covered) views.Add(m.HiddenFor >= TimeSpan.FromSeconds(perf.SuspendAfterSeconds) ? ViewState.Suspended : ViewState.Hidden);
            else if (i.Gaming.BackgroundGame && gaming.StaticWhileGameInBackground) views.Add(ViewState.Static);
            else views.Add(perf.AmbientAnimation ? ViewState.Active : ViewState.Static);
        }
        var reason = i.Gaming.BackgroundGame ? $"game in background ({i.Gaming.Reason})" : command ? "command mode" : "normal";
        return new(false, true, views, reason);
    }
}
