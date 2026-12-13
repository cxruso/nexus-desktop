using System.Text.Json.Serialization;

namespace NexusDesktop.Core.SkyEvents;

/// <summary>Choices for a showcase event (all optional: null lets the seed decide).</summary>
public sealed record SkyEventOptions(string? Jets = null, string? Kind = null)
{
    public static readonly string[] JetModes = { "auto", "off", "tilted", "aligned", "facing" };
    public static readonly string[] Kinds = { "full", "partial", "giant" };
    [JsonIgnore] public bool IsValid => (Jets == null || Array.IndexOf(JetModes, Jets) >= 0) && (Kind == null || Array.IndexOf(Kinds, Kind) >= 0);
}

/// <summary>
/// One event: what the page needs to regenerate it (kind, seed, generator version, options) and where it is in its
/// own time. Tau is event time in seconds; AfterglowFrom and End come from the page once it has generated the event.
/// </summary>
public sealed record SkyEvent(
    long Id, string Kind, int Seed, int GeneratorVersion, bool Showcase, double Rate, double Tau,
    SkyEventOptions Options, DateTime StartedUtc, double? AfterglowFrom = null, double? End = null, string? Summary = null)
{
    /// <summary>In the afterglow, time runs on whether or not the desktop is visible (the user's hybrid choice, D84).</summary>
    [JsonIgnore] public bool InAfterglow => AfterglowFrom is double a && Tau >= a;
}

/// <summary>A finished event, for the settings window and the log.</summary>
public sealed record SkyEventHistoryEntry(long Id, string Kind, int Seed, bool Showcase, DateTime StartedUtc, string Ending, string? Summary);

/// <summary>Everything the scheduler keeps across restarts (sky-events.json).</summary>
public sealed record SkyEventState(
    double VisibleSinceLast, double NextGap, uint Rng, long NextId, SkyEvent? Current,
    IReadOnlyList<SkyEventHistoryEntry> History, DateTime SavedUtc);

/// <summary>What one tick changed.</summary>
public enum SkyEventChange { None, Started, Advanced, Ended }

/// <summary>
/// The rules for the sky events (tidal disruptions, D84/D85), as a pure state machine. The host feeds it elapsed
/// time and whether the room is visible; it decides when a natural event is due, moves the running event's clock and
/// ends it. No randomness except its own stored generator, so every rule can be tested.
/// </summary>
public sealed class SkyEventEngine
{
    public const string KindTde = "tde";
    public const int GeneratorVersion = 4;   // with tde-generator.js's GENERATOR_VERSION (3: orbits placed by the Phase 7 choreography; 4: a minute longer approach)
    /// <summary>Gap between natural events in desktop-visible seconds: 8 to 16 hours, uniform (the user, D84).</summary>
    public const double MinGap = 8 * 3600, MaxGap = 16 * 3600;
    public const double MinRate = 0.25, MaxRate = 64;
    /// <summary>An event whose page never reported its length is ended after this much event time.</summary>
    public const double UnreportedLimit = 2400;
    /// <summary>Longest an event can be (the generator's afterglow is at most 30 min after a flare at ~250 s).</summary>
    public const double MaxEnd = 3 * 3600;
    const int HistoryLength = 20;

    SkyEventState _s;

    public SkyEventEngine(SkyEventState state) { _s = state; }

    /// <summary>A first-run state: no event, the first gap drawn from <paramref name="rngSeed"/>.</summary>
    public static SkyEventState Fresh(uint rngSeed, DateTime nowUtc)
    {
        uint rng = rngSeed == 0 ? 0x9E3779B9u : rngSeed;
        double gap = DrawGap(ref rng);
        return new SkyEventState(0, gap, rng, 1, null, Array.Empty<SkyEventHistoryEntry>(), nowUtc);
    }

    public SkyEventState State => _s;
    public SkyEvent? Current => _s.Current;

    /// <summary>
    /// Elapsed wall time <paramref name="dt"/> seconds; <paramref name="visible"/>: the room is shown and animating.
    /// The natural counter runs only while visible and no natural event runs (a showcase doesn't stop it, D85). A due
    /// event starts only while visible and nothing else runs.
    /// </summary>
    public SkyEventChange Tick(double dt, bool visible, DateTime nowUtc)
    {
        if (!(dt > 0) || !double.IsFinite(dt)) return SkyEventChange.None;
        dt = Math.Min(dt, 3600);
        var change = SkyEventChange.None;
        var cur = _s.Current;

        if (cur != null && (visible || cur.InAfterglow))
        {
            var tau = cur.Tau + dt * cur.Rate;
            cur = cur with { Tau = tau };
            _s = _s with { Current = cur };
            change = SkyEventChange.Advanced;
            if (cur.End is double end && tau >= end) { Finish("ended"); change = SkyEventChange.Ended; }
            else if (cur.End == null && tau >= UnreportedLimit) { Finish("no length reported"); change = SkyEventChange.Ended; }
        }

        cur = _s.Current;
        if (visible && (cur == null || cur.Showcase))
            _s = _s with { VisibleSinceLast = _s.VisibleSinceLast + dt };

        if (visible && _s.Current == null && _s.VisibleSinceLast >= _s.NextGap)
        {
            uint rng = _s.Rng;
            int seed = DrawSeed(ref rng);
            double gap = DrawGap(ref rng);
            _s = _s with { Rng = rng, VisibleSinceLast = 0, NextGap = gap };
            Begin(seed, showcase: false, rate: 1, new SkyEventOptions(), nowUtc);
            change = SkyEventChange.Started;
        }
        return change;
    }

    /// <summary>Showcase: starts an event now (replacing any running one). Seed null: a new random one. The natural
    /// counter and gap are left alone.</summary>
    public SkyEvent StartShowcase(int? seed, SkyEventOptions options, double rate, DateTime nowUtc)
    {
        if (!options.IsValid) throw new ArgumentException("unknown jets mode or kind", nameof(options));
        if (_s.Current != null) Finish("replaced by a showcase");
        int s;
        if (seed is int given) s = given;
        else { uint rng = _s.Rng; s = DrawSeed(ref rng); _s = _s with { Rng = rng }; }
        if (s <= 0) throw new ArgumentOutOfRangeException(nameof(seed), "seed must be positive");
        Begin(s, showcase: true, ClampRate(rate), options, nowUtc);
        return _s.Current!;
    }

    /// <summary>Ends the running event at once. False if none runs.</summary>
    public bool Cancel()
    {
        if (_s.Current == null) return false;
        Finish("cancelled");
        return true;
    }

    /// <summary>Changes the running event's speed (showcase and development). False if none runs.</summary>
    public bool SetRate(double rate)
    {
        if (_s.Current == null || !double.IsFinite(rate)) return false;
        _s = _s with { Current = _s.Current with { Rate = ClampRate(rate) } };
        return true;
    }

    /// <summary>Jumps the running event to event time <paramref name="tau"/> (development). False if none runs.</summary>
    public bool Seek(double tau)
    {
        if (_s.Current is not { } cur || !double.IsFinite(tau) || tau < 0) return false;
        _s = _s with { Current = cur with { Tau = Math.Min(tau, cur.End ?? MaxEnd) } };
        return true;
    }

    /// <summary>
    /// The page generated event <paramref name="id"/> and reports when its afterglow starts and when it ends. Only
    /// accepted for the running event and with sane numbers; the first report wins (every page generates the same).
    /// </summary>
    public bool ReportInfo(long id, double afterglowFrom, double end, string? summary)
    {
        if (_s.Current is not { } cur || cur.Id != id || cur.End != null) return false;
        if (!double.IsFinite(afterglowFrom) || !double.IsFinite(end) || afterglowFrom <= 0 || end <= afterglowFrom || end > MaxEnd) return false;
        _s = _s with { Current = cur with { AfterglowFrom = afterglowFrom, End = end, Summary = summary } };
        return true;
    }

    /// <summary>
    /// After a restart: an event in its afterglow moved on by the wall time the app was away (and may have ended);
    /// one before its afterglow waited, like a hidden desktop. Returns true if the event ended.
    /// </summary>
    public bool Resume(DateTime nowUtc)
    {
        var away = (nowUtc - _s.SavedUtc).TotalSeconds;
        if (_s.Current is not { } cur || !cur.InAfterglow || !(away > 0)) return false;
        return Tick(away, visible: false, nowUtc) == SkyEventChange.Ended;
    }

    public SkyEventState Snapshot(DateTime nowUtc) => _s with { SavedUtc = nowUtc };

    void Begin(int seed, bool showcase, double rate, SkyEventOptions options, DateTime nowUtc)
    {
        var ev = new SkyEvent(_s.NextId, KindTde, seed, GeneratorVersion, showcase, rate, 0, options, nowUtc);
        _s = _s with { Current = ev, NextId = _s.NextId + 1 };
    }

    void Finish(string ending)
    {
        var cur = _s.Current!;
        var h = new List<SkyEventHistoryEntry>(_s.History) { new(cur.Id, cur.Kind, cur.Seed, cur.Showcase, cur.StartedUtc, ending, cur.Summary) };
        if (h.Count > HistoryLength) h.RemoveRange(0, h.Count - HistoryLength);
        _s = _s with { Current = null, History = h };
    }

    static double ClampRate(double r) => double.IsFinite(r) ? Math.Clamp(r, MinRate, MaxRate) : 1;

    /// <summary>xorshift32: small, and its whole state fits in the file.</summary>
    static uint Next(ref uint x) { x ^= x << 13; x ^= x >> 17; x ^= x << 5; return x; }
    static double DrawGap(ref uint rng) => MinGap + (MaxGap - MinGap) * (Next(ref rng) / 4294967296.0);
    static int DrawSeed(ref uint rng) => (int)(Next(ref rng) % 2_000_000_000u) + 1;
}
