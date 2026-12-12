#nullable enable
using NexusDesktop.Core.Audio;
using NexusDesktop.Core.Actions;
using NexusDesktop.Core.Logging;
using NexusDesktop.Core.Telemetry;

namespace NexusDesktop.Windows.Audio;

/// <summary>
/// D74, the audio dial's data. Channels: audio.volume (Sonar's master volume, 0..100, or without Sonar the default
/// playback device's Windows volume; null without either), audio.muted (1/0), audio.output (text "headset" or
/// "speakers": where Sonar sends its playback
/// channels; null when Sonar cannot be reached or is not in Classic mode). Read in the background at most once a
/// second, so a change made elsewhere (the taskbar, Sonar's own app) shows within about a second. Sample() never blocks.
/// </summary>
public sealed class AudioSource : ITelemetrySource
{
    public string Name => "audio";
    public IReadOnlyCollection<string> Channels { get; } = new[] { "audio.volume", "audio.muted", "audio.output" };
    public TimeSpan Interval => TimeSpan.FromSeconds(0.5);

    readonly object _lock = new();
    Task? _refresh;
    DateTime _refreshedAt;
    float? _level; bool _muted;
    string? _output;
    string? _sonarProblem;   // logged once per new problem

    public IEnumerable<Reading> Sample()
    {
        if ((_refresh == null || _refresh.IsCompleted) && DateTime.UtcNow - _refreshedAt > TimeSpan.FromSeconds(0.9))
        {
            _refreshedAt = DateTime.UtcNow;
            _refresh = Task.Run(RefreshAsync);
        }
        float? level; bool muted; string? output;
        lock (_lock) { level = _level; muted = _muted; output = _output; }
        yield return new("audio.volume", level is float l ? Math.Round(l * 100) : null);
        yield return new("audio.muted", level == null ? null : muted ? 1 : 0);
        yield return output == null ? new("audio.output", null) : new("audio.output", 1, output);
    }

    async Task RefreshAsync()
    {
        float? level = null; bool muted = false;
        string? output = null;
        try
        {
            var routing = await SonarClient.ReadAsync();
            output = routing.Current is { } d ? (AudioOutputRules.IsHeadset(d) ? "headset" : "speakers") : null;
            var (volume, m) = await SonarClient.ReadMasterAsync();
            level = (float)volume; muted = m;
            if (_sonarProblem != null) Log.Info("audio: Sonar reachable again; the dial shows its master volume");
            _sonarProblem = null;
        }
        catch (Exception ex)
        {
            if (ex.Message != _sonarProblem) Log.Info($"audio: output unknown, the dial shows the Windows volume ({ex.Message})");
            _sonarProblem = ex.Message;
        }
        if (level == null)
        {
            try { if (SystemVolume.Get() is var (l, m)) { level = l; muted = m; } }
            catch (Exception ex) { Log.Debug($"audio: cannot read the volume ({ex.Message})"); }
        }
        lock (_lock) { _level = level; _muted = muted; _output = output; }
    }
}

/// <summary>
/// D74: the dial's volume. Sonar's master volume while Sonar is reachable (what the user hears: it scales every
/// channel, keeping the Sonar mix); otherwise the Windows volume of the default playback device. The ring sends many
/// values while dragged: only the latest one is applied, by one worker at a time.
/// </summary>
public static class DialVolume
{
    static int _pending = -1, _running;

    public static void Request(int percent)
    {
        Interlocked.Exchange(ref _pending, Math.Clamp(percent, 0, 100));
        if (Interlocked.CompareExchange(ref _running, 1, 0) == 0) Task.Run(WorkerAsync);
    }

    static async Task WorkerAsync()
    {
        try
        {
            int p;
            while ((p = Interlocked.Exchange(ref _pending, -1)) >= 0)
            {
                bool done = false;
                try { done = await SonarClient.SetMasterAsync(p / 100.0); }
                catch (Exception ex) { Log.Debug($"audio: Sonar's volume not set ({ex.Message}); setting the Windows volume"); }
                if (!done) SystemVolume.Request(p);
            }
        }
        finally
        {
            Volatile.Write(ref _running, 0);
            if (Volatile.Read(ref _pending) >= 0 && Interlocked.CompareExchange(ref _running, 1, 0) == 0) _ = Task.Run(WorkerAsync);
        }
    }
}

/// <summary>D74: the audio action. Swaps (or sets) Sonar's output between the headset and the speakers.</summary>
public static class AudioOutput
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    public static ActionResult Run(string target)
    {
        var task = Task.Run(() => RunAsync(target));
        try
        {
            if (!task.Wait(Timeout)) return new(false, $"Sonar did not answer within {Timeout.TotalSeconds:0} s");
            return task.Result;
        }
        catch (AggregateException ex) { return new(false, $"Sonar: {ex.InnerException?.Message ?? ex.Message}"); }
    }

    static async Task<ActionResult> RunAsync(string target)
    {
        var routing = await SonarClient.ReadAsync();
        var current = routing.Current;
        var to = AudioOutputRules.Target(target, routing.Devices, current);
        if (to == null) return new(false, $"Sonar lists no {(target == "toggle-output" ? "other" : target)} device");
        int ok = await SonarClient.SetOutputAsync(to.Id);
        return ok == AudioOutputRules.Channels.Length
            ? new(true, $"Sonar output: {to.Name}")
            : new(false, $"Sonar moved {ok} of {AudioOutputRules.Channels.Length} channels to {to.Name}");
    }
}
