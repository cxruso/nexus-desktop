namespace NexusDesktop.Core.Lifecycle;

/// <summary>What the host sees of one view at a watchdog check.</summary>
/// <param name="Watched">The view is shown (Active or Static, not suspended): only then must its page work. A suspended
/// page runs nothing and a hidden one may be throttled, so neither is judged (and never reloaded, D58).</param>
/// <param name="LoadStartedMs">When the page's current load began.</param>
/// <param name="LastAliveMs">The page's last heartbeat, or -1 for none since the load.</param>
/// <param name="GlLost">The last heartbeat said the WebGL context is lost.</param>
/// <param name="DrawErrorStreak">Heartbeats in a row that reported failed frames.</param>
public readonly record struct ViewObservation(bool Watched, bool PageReady, long LoadStartedMs, long LastAliveMs, bool GlLost, int DrawErrorStreak);

/// <summary>
/// Notices a room that is shown but draws nothing (D70): a page that never became ready, stopped answering, lost its
/// WebGL context for good, or fails every frame. Returns why the page should be reloaded; the host reloads it and
/// counts it with the renderer's other failures (three in five minutes: back to the normal wallpaper).
/// Time spent unwatched never counts: a view's clocks start when it is shown.
/// </summary>
public sealed class RoomWatchdog
{
    public const long NotReadyMs = 20_000;
    public const long SilentMs = 30_000;
    public const long GlLostMs = 15_000;
    public const int DrawErrorBeats = 3;

    readonly Dictionary<int, long> _watchedSince = new();
    readonly Dictionary<int, long> _glLostSince = new();

    /// <summary>Returns the reason to reload the view's page, or null if it is fine (or not shown).</summary>
    public string? Check(int view, ViewObservation o, long nowMs)
    {
        if (!o.Watched) { Forget(view); return null; }
        if (!_watchedSince.TryGetValue(view, out var since)) _watchedSince[view] = since = nowMs;
        var start = Math.Max(since, o.LoadStartedMs);

        if (!o.PageReady)
            return nowMs - start > NotReadyMs ? $"page not ready {NotReadyMs / 1000} s after it was shown" : null;

        if (nowMs - Math.Max(start, o.LastAliveMs) > SilentMs) return $"page silent for {SilentMs / 1000} s";

        if (o.GlLost)
        {
            if (!_glLostSince.TryGetValue(view, out var lost)) _glLostSince[view] = lost = nowMs;
            if (nowMs - lost > GlLostMs) return $"WebGL context lost for {GlLostMs / 1000} s";
        }
        else _glLostSince.Remove(view);

        if (o.DrawErrorStreak >= DrawErrorBeats) return $"drawing failed in {DrawErrorBeats} heartbeats in a row";
        return null;
    }

    /// <summary>After a reload or unload: the view starts with fresh clocks.</summary>
    public void Forget(int view) { _watchedSince.Remove(view); _glLostSince.Remove(view); }
}
