using NexusDesktop.Core.Logging;

namespace NexusDesktop.Core.Telemetry;

/// <summary>
/// One reading. Value is null when the source cannot provide it (e.g. CPU temperature without a driver).
/// Text carries a text reading (e.g. the playing song's title); the renderer then receives the text as the value.
/// </summary>
public readonly record struct Reading(string Channel, double? Value, string? Text = null);

/// <summary>A group of channels read together (one system call usually serves several channels).</summary>
public interface ITelemetrySource
{
    string Name { get; }
    IReadOnlyCollection<string> Channels { get; }
    TimeSpan Interval { get; }
    IEnumerable<Reading> Sample();
}

/// <summary>
/// Polls sources only while at least one *visible* subscriber wants one of their channels, and publishes only
/// values that changed. Subscribers are monitor indexes. Driven by <see cref="Tick"/> from the host's timer.
/// </summary>
public sealed class TelemetryHub
{
    readonly List<ITelemetrySource> _sources = new();
    readonly Dictionary<int, HashSet<string>> _subs = new();
    readonly HashSet<int> _visible = new();
    readonly Dictionary<string, Reading> _last = new();
    readonly Dictionary<ITelemetrySource, DateTime> _nextDue = new();
    readonly Dictionary<ITelemetrySource, int> _errors = new();
    readonly Func<DateTime> _now;

    /// <summary>Publish callback: (subscriber, reading). Called on the Tick caller's thread.</summary>
    public Action<int, Reading>? Publish { get; set; }

    public TelemetryHub(Func<DateTime>? clock = null) => _now = clock ?? (() => DateTime.UtcNow);

    public void AddSource(ITelemetrySource s) { _sources.Add(s); _nextDue[s] = DateTime.MinValue; }

    public IReadOnlyCollection<string> KnownChannels => _sources.SelectMany(s => s.Channels).ToList();

    public void Subscribe(int subscriber, IEnumerable<string> channelList)
    {
        var channels = channelList.ToHashSet();
        if (!_subs.TryGetValue(subscriber, out var set)) _subs[subscriber] = set = new();
        foreach (var c in channels)
        {
            if (!set.Add(c)) continue;
            if (_last.TryGetValue(c, out var v)) Publish?.Invoke(subscriber, v); // immediate last value
            else if (!_sources.Any(s => s.Channels.Contains(c))) Publish?.Invoke(subscriber, new Reading(c, null)); // unknown: unavailable
        }
        foreach (var s in _sources.Where(s => channels.Overlaps(s.Channels))) _nextDue[s] = DateTime.MinValue;
    }

    public void Unsubscribe(int subscriber, IEnumerable<string> channels)
    {
        if (_subs.TryGetValue(subscriber, out var set)) foreach (var c in channels) set.Remove(c);
    }

    public void RemoveSubscriber(int subscriber) { _subs.Remove(subscriber); _visible.Remove(subscriber); }

    public void Clear() { _subs.Clear(); _visible.Clear(); _last.Clear(); }

    /// <summary>Only visible subscribers cause polling. Becoming visible re-sends current values.</summary>
    public void SetVisible(int subscriber, bool visible)
    {
        if (visible ? !_visible.Add(subscriber) : !_visible.Remove(subscriber)) return;
        if (visible && _subs.TryGetValue(subscriber, out var set))
            foreach (var c in set) if (_last.TryGetValue(c, out var v)) Publish?.Invoke(subscriber, v);
    }

    /// <summary>True if any visible subscriber wants a channel, i.e. the host's timer needs to run.</summary>
    public bool HasWork => _visible.Any(v => _subs.TryGetValue(v, out var s) && s.Count > 0);

    public void Tick()
    {
        var wanted = new HashSet<string>(_visible.Where(_subs.ContainsKey).SelectMany(v => _subs[v]));
        if (wanted.Count == 0) return;
        var now = _now();
        foreach (var src in _sources)
        {
            if (!wanted.Overlaps(src.Channels) || now < _nextDue[src]) continue;
            _nextDue[src] = now + src.Interval;
            List<Reading> readings;
            try { readings = src.Sample().ToList(); _errors[src] = 0; }
            catch (Exception ex)
            {
                int n = _errors.GetValueOrDefault(src) + 1;
                _errors[src] = n;
                if (n == 1 || n % 60 == 0) Log.Warn($"telemetry source {src.Name} failed ({n}x): {ex.Message}");
                readings = src.Channels.Select(c => new Reading(c, null)).ToList();
            }
            foreach (var r in readings)
            {
                if (_last.TryGetValue(r.Channel, out var prev) && prev.Text == r.Text && Same(prev.Value, r.Value)) continue;
                _last[r.Channel] = r;
                foreach (var v in _visible)
                    if (_subs.TryGetValue(v, out var set) && set.Contains(r.Channel)) Publish?.Invoke(v, r);
            }
        }
    }

    static bool Same(double? a, double? b) => a == null ? b == null : b != null && Math.Abs(a.Value - b.Value) < 1e-9 + Math.Abs(a.Value) * 0.001;
}
