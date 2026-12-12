#nullable enable
using NexusDesktop.Core.Actions;
using NexusDesktop.Core.Logging;
using Windows.Media.Control;

namespace NexusDesktop.Windows.Telemetry;

/// <summary>
/// The now-playing display's buttons: play/pause and next track, sent to Spotify's session in Windows' media controls
/// (the same session MediaSource reads, and what the keyboard's media keys control). Local only: no Spotify account,
/// API key or network. Only Spotify's session is controlled, so a video in the browser is never paused by mistake.
/// </summary>
public static class MediaControl
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    /// <summary>Runs a media action's target (ActionTypes.MediaTargets). Waits at most 2 s for Windows to answer.</summary>
    public static ActionResult Run(string target)
    {
        // the WinRT calls run on the thread pool, so the caller's (UI) thread only waits, it is never needed to finish
        var task = Task.Run(() => RunAsync(target));
        if (!task.Wait(Timeout)) return new(false, $"Windows media controls did not answer within {Timeout.TotalSeconds:0} s");
        return task.Result;
    }

    /// <summary>
    /// D75: plays Spotify's track from this many seconds (the timeline clicked, or a drag let go). Runs in the
    /// background; the result goes to the log, and the display shows Spotify's own position again within a second or two.
    /// </summary>
    public static void Seek(double seconds) => _ = Task.Run(async () =>
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = manager.GetSessions().FirstOrDefault(MediaSource.IsSpotify);
            if (session == null) { Log.Info("media: seek ignored, Spotify has no media session"); return; }
            var timeline = session.GetTimelineProperties();
            var length = timeline.EndTime - timeline.StartTime;
            var at = TimeSpan.FromSeconds(seconds);
            if (length > TimeSpan.Zero && at > length) at = length;
            // positions count from the timeline's start (0 for Spotify)
            bool ok = await session.TryChangePlaybackPositionAsync((timeline.StartTime + at).Ticks);
            Log.Info(ok ? $"media: Spotify seek to {at:m\\:ss}" : $"media: Spotify refused a seek to {at:m\\:ss}");
        }
        catch (Exception ex) { Log.Warn($"media: seek failed ({ex.Message})"); }
    });

    static async Task<ActionResult> RunAsync(string target)
    {
        var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        var session = manager.GetSessions().FirstOrDefault(MediaSource.IsSpotify);
        if (session == null) return new(false, "Spotify has no media session (not running, or nothing loaded)");
        bool ok = target switch
        {
            "play-pause" => await session.TryTogglePlayPauseAsync(),
            "next" => await session.TrySkipNextAsync(),
            _ => throw new ArgumentException($"unknown media target '{target}'"),
        };
        return ok ? new(true, $"Spotify: {target}") : new(false, $"Spotify refused {target}");
    }
}
