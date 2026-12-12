#nullable enable
using NexusDesktop.Core.Logging;
using NexusDesktop.Core.Telemetry;
using Windows.Media.Control;

namespace NexusDesktop.Windows.Telemetry;

/// <summary>
/// What Spotify is playing, from Windows' media sessions: the same information the volume-key media pop-up shows.
/// Read locally; no Spotify account or network access. Only Spotify's session is followed (the user's choice), so a
/// stream in the browser does not take over the display.
/// Channels: media.title and media.artist (text), media.playing (1 playing, 0 paused; null when Spotify has no
/// session), media.position and media.duration (seconds), media.volume (Spotify's Volume Mixer level, 0..100; null
/// when Spotify has no audio session yet, see SpotifyAudio).
/// Spotify reports its position only when something changes (a new track, a pause, a seek), so the position is
/// carried forward from that moment while it plays. The WinRT calls run in the background: Sample() never blocks.
/// </summary>
public sealed class MediaSource : ITelemetrySource
{
    public string Name => "media";
    public IReadOnlyCollection<string> Channels { get; } = new[] { "media.title", "media.artist", "media.playing", "media.position", "media.duration", "media.volume" };
    public TimeSpan Interval => TimeSpan.FromSeconds(1);

    readonly object _lock = new();
    GlobalSystemMediaTransportControlsSessionManager? _manager;
    Task? _refresh;
    DateTime _refreshedAt;
    bool _failedOnce;

    // the last state read from Windows
    bool _present, _playing;
    string? _title, _artist;
    TimeSpan _position, _duration;
    DateTimeOffset _positionAt;
    float? _volume;
    bool _volumeFailedOnce;

    public IEnumerable<Reading> Sample()
    {
        // refresh from Windows at most every second, in the background; this sample uses what is known now
        if ((_refresh == null || _refresh.IsCompleted) && DateTime.UtcNow - _refreshedAt > TimeSpan.FromSeconds(0.9))
        {
            _refreshedAt = DateTime.UtcNow;
            _refresh = Task.Run(RefreshAsync);
        }
        bool present, playing; string? title, artist; TimeSpan pos, dur; DateTimeOffset at; float? volume;
        lock (_lock) { present = _present; playing = _playing; title = _title; artist = _artist; pos = _position; dur = _duration; at = _positionAt; volume = _volume; }
        if (!present)
        {
            yield return new("media.playing", null);
            yield return new("media.title", null);
            yield return new("media.artist", null);
            yield return new("media.position", null);
            yield return new("media.duration", null);
            yield return new("media.volume", null);
            yield break;
        }
        yield return new("media.volume", volume is float v ? Math.Round(v * 100) : (double?)null);
        if (playing && at != default) pos += DateTimeOffset.UtcNow - at;
        if (dur > TimeSpan.Zero && pos > dur) pos = dur;
        if (pos < TimeSpan.Zero) pos = TimeSpan.Zero;
        yield return new("media.playing", playing ? 1 : 0);
        yield return new("media.title", 1, string.IsNullOrWhiteSpace(title) ? "" : title);
        yield return new("media.artist", 1, artist ?? "");
        yield return new("media.position", Math.Floor(pos.TotalSeconds));
        yield return new("media.duration", dur > TimeSpan.Zero ? Math.Round(dur.TotalSeconds) : null);
    }

    /// <summary>The session the display follows and the media buttons control: Spotify's.</summary>
    internal static bool IsSpotify(GlobalSystemMediaTransportControlsSession s) =>
        s.SourceAppUserModelId?.Contains("Spotify", StringComparison.OrdinalIgnoreCase) == true;

    async Task RefreshAsync()
    {
        try
        {
            _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = _manager.GetSessions().FirstOrDefault(IsSpotify);
            if (session == null) { lock (_lock) _present = false; return; }
            var props = await session.TryGetMediaPropertiesAsync();
            var timeline = session.GetTimelineProperties();
            var playback = session.GetPlaybackInfo();
            float? volume = null;
            try { volume = SpotifyAudio.GetVolume(); _volumeFailedOnce = false; }
            catch (Exception ex)
            {
                if (!_volumeFailedOnce) Log.Warn($"media: cannot read Spotify's volume ({ex.Message})");
                _volumeFailedOnce = true;
            }
            lock (_lock)
            {
                _volume = volume;
                _present = true;
                _playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                _title = props?.Title;
                _artist = props?.Artist;
                _position = timeline.Position - timeline.StartTime;
                _duration = timeline.EndTime - timeline.StartTime;
                _positionAt = timeline.LastUpdatedTime;
            }
            _failedOnce = false;
        }
        catch (Exception ex)
        {
            if (!_failedOnce) Log.Warn($"media: cannot read what is playing ({ex.Message})");
            _failedOnce = true;
            _manager = null;
            lock (_lock) _present = false;
        }
    }
}
