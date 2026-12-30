using System.Text.Json.Serialization;

namespace NexusDesktop.Core.SkyEvents;

/// <summary>
/// Choices for a showcase event (all optional: null lets the seed decide; D89): the jets, the star's type (as
/// tde-generator.js STAR_TYPES names), the flare (fainter: less of the star comes back; brighter: more), the afterglow
/// (short 5-10 min, long 20-30 min), the blast (normal, or the big one that about one event in ten has) and the side the
/// star comes in from (left, right, above, below; from above or below the page keeps the seed's own path when the window
/// would hardly show the forced one, D91). Kind is the
/// choice before Phase 6 (full, partial, giant), still read so a saved showcase comes back the same; not offered.
/// </summary>
public sealed record SkyEventOptions(string? Jets = null, string? Kind = null, string? Star = null, string? Flare = null,
    string? Afterglow = null, string? Blast = null, string? From = null)
{
    public static readonly string[] JetModes = { "auto", "off", "tilted", "aligned", "facing" };
    public static readonly string[] Kinds = { "full", "partial", "giant" };
    public static readonly string[] Stars = { "M", "K", "G", "F/A", "B", "O", "WR", "giant" };
    public static readonly string[] Flares = { "faint", "bright" };
    public static readonly string[] Afterglows = { "short", "long" };
    public static readonly string[] Blasts = { "normal", "big" };
    public static readonly string[] Sides = { "left", "right", "above", "below" };
    static bool In(string? v, string[] set) => v == null || Array.IndexOf(set, v) >= 0;
    [JsonIgnore] public bool IsValid => In(Jets, JetModes) && In(Kind, Kinds) && In(Star, Stars) && In(Flare, Flares) && In(Afterglow, Afterglows) && In(Blast, Blasts) && In(From, Sides);
    [JsonIgnore] public bool Any => Jets != null || Kind != null || Star != null || Flare != null || Afterglow != null || Blast != null || From != null;
    /// <summary>For the log: the choices made, or "".</summary>
    public string Describe() => string.Join(", ", new[] { Jets != null ? $"jets {Jets}" : null, Kind, Star != null ? $"star {Star}" : null,
        Flare != null ? $"{Flare} flare" : null, Afterglow != null ? $"{Afterglow} afterglow" : null, Blast != null ? $"{Blast} blast" : null, From != null ? $"from {From}" : null }.Where(x => x != null));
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

/// <summary>A finished event, for the settings window and the log; Options: a showcase's choices, so a replay is the same event.</summary>
public sealed record SkyEventHistoryEntry(long Id, string Kind, int Seed, bool Showcase, DateTime StartedUtc, string Ending, string? Summary,
    SkyEventOptions? Options = null);

/// <summary>Everything the scheduler keeps across restarts (sky-events.json). NaturalOff: no new natural events (a
/// running one finishes; the user, D89); ShowcaseSkipsLeadIn: a showcase starts just before the star (the user's
/// toggle, D89). Both are off in a file from before Phase 6. GapMinHours, GapMaxHours: the user's range between natural
/// events (D96); null in a file from before it: the default 8-16 h.</summary>
public sealed record SkyEventState(
    double VisibleSinceLast, double NextGap, uint Rng, long NextId, SkyEvent? Current,
    IReadOnlyList<SkyEventHistoryEntry> History, DateTime SavedUtc, bool NaturalOff = false, bool ShowcaseSkipsLeadIn = false,
    double? GapMinHours = null, double? GapMaxHours = null);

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
    public const int GeneratorVersion = 7;   // with tde-generator.js's GENERATOR_VERSION (3: orbits placed by the Phase 7 choreography; 4: a minute longer approach; 5: an integrated capture path; 6: the last 40 s kept in view; 7: 0-5 orbits spiralling in, always closing in and speeding up)
    /// <summary>The default gap between natural events in desktop-visible seconds: 8 to 16 hours, uniform (the user, D84).</summary>
    public const double MinGap = 8 * 3600, MaxGap = 16 * 3600;
    /// <summary>The range the user can set (D96): hours, in half-hour steps. The same number twice: always that long.</summary>
    public const double LeastGapHours = 0.5, MostGapHours = 72, GapStepHours = 0.5;
    public const double MinRate = 0.25, MaxRate = 64;
    /// <summary>An event whose page never reported its length is ended after this much event time.</summary>
    public const double UnreportedLimit = 2400;
    /// <summary>Longest an event can be (the generator's afterglow is at most 30 min after a flare at ~250 s).</summary>
    public const double MaxEnd = 3 * 3600;
    /// <summary>The page's lead-in before the star (tde-generator.js LEAD): host time = LeadIn + the star's own time.</summary>
    public const double LeadIn = 120;
    /// <summary>What is left of the lead-in when a showcase skips it: time for the page to compile the event's shader.</summary>
    public const double SkippedLeadIn = 5;
    /// <summary>A natural event that came due during a showcase waits this much visible time after it (1-5 min, D85).</summary>
    public const double MinWaitAfterShowcase = 60, MaxWaitAfterShowcase = 300;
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
    /// <paramref name="showcaseVisible"/> (default: the same): the room is shown where a showcase animates, which it
    /// does with ambient animation off too (D89). The natural counter runs only while visible, natural events are on
    /// and no natural event runs (a showcase doesn't stop it, D85). A due event starts only while visible and nothing
    /// else runs. The running event's clock moves while it can be seen (a showcase: showcaseVisible), and in its afterglow.
    /// </summary>
    public SkyEventChange Tick(double dt, bool visible, DateTime nowUtc, bool? showcaseVisible = null)
    {
        if (!(dt > 0) || !double.IsFinite(dt)) return SkyEventChange.None;
        dt = Math.Min(dt, 3600);
        var change = SkyEventChange.None;
        var cur = _s.Current;

        if (cur != null && (Seen(cur, visible, showcaseVisible) || cur.InAfterglow))
        {
            var tau = cur.Tau + dt * cur.Rate;
            cur = cur with { Tau = tau };
            _s = _s with { Current = cur };
            change = SkyEventChange.Advanced;
            if (cur.End is double end && tau >= end) { Finish("ended"); change = SkyEventChange.Ended; }
            else if (cur.End == null && tau >= UnreportedLimit) { Finish("no length reported"); change = SkyEventChange.Ended; }
        }

        cur = _s.Current;
        if (visible && !_s.NaturalOff && (cur == null || cur.Showcase))
            _s = _s with { VisibleSinceLast = _s.VisibleSinceLast + dt };

        if (visible && !_s.NaturalOff && _s.Current == null && _s.VisibleSinceLast >= _s.NextGap)
        {
            uint rng = _s.Rng;
            int seed = DrawSeed(ref rng);
            double gap = DrawGap(ref rng, GapMinHours, GapMaxHours);
            _s = _s with { Rng = rng, VisibleSinceLast = 0, NextGap = gap };
            Begin(seed, showcase: false, rate: 1, new SkyEventOptions(), nowUtc);
            change = SkyEventChange.Started;
        }
        return change;
    }

    /// <summary>Whether the running event can be seen: a showcase where it animates, a natural event where the room animates.</summary>
    public static bool Seen(SkyEvent ev, bool visible, bool? showcaseVisible) => ev.Showcase ? showcaseVisible ?? visible : visible;

    /// <summary>Natural events on or off. Off, none starts and the counter waits; a running one finishes (D89).</summary>
    public void SetNatural(bool on) => _s = _s with { NaturalOff = !on };

    /// <summary>The range between natural events now, in hours (the user's, or the default 8-16).</summary>
    public double GapMinHours => _s.GapMinHours ?? MinGap / 3600;
    public double GapMaxHours => _s.GapMaxHours ?? MaxGap / 3600;

    /// <summary>Whether a range is one the user can set: 0.5 to 72 h, half-hour steps, the minimum not above the maximum.</summary>
    public static bool ValidGap(double minHours, double maxHours) =>
        OnStep(minHours) && OnStep(maxHours) && minHours <= maxHours;

    static bool OnStep(double h) => double.IsFinite(h) && h >= LeastGapHours && h <= MostGapHours && Math.Abs(h / GapStepHours - Math.Round(h / GapStepHours)) < 1e-9;

    /// <summary>The user's range between natural events (D96), rounded to half hours. The wait under way is drawn again
    /// from the new range; the visible time already counted toward it is kept, so a shorter range can make the next
    /// event due at once. False if the range is the same as now; throws if it is not one the user can set.</summary>
    public bool SetGap(double minHours, double maxHours)
    {
        minHours = Math.Round(minHours / GapStepHours) * GapStepHours;
        maxHours = Math.Round(maxHours / GapStepHours) * GapStepHours;
        if (!ValidGap(minHours, maxHours)) throw new ArgumentOutOfRangeException(nameof(minHours), FormattableString.Invariant($"the range must be {LeastGapHours}-{MostGapHours} h in half hours, the minimum not above the maximum"));
        if (minHours == GapMinHours && maxHours == GapMaxHours) return false;
        uint rng = _s.Rng;
        double gap = DrawGap(ref rng, minHours, maxHours);
        _s = _s with { Rng = rng, NextGap = gap, GapMinHours = minHours, GapMaxHours = maxHours };
        return true;
    }

    /// <summary>Whether a showcase skips the lead-in (D89).</summary>
    public void SetShowcaseSkipsLeadIn(bool on) => _s = _s with { ShowcaseSkipsLeadIn = on };

    /// <summary>Showcase: starts an event now (replacing any running one). Seed null: a new random one. The natural
    /// counter and gap are left alone. With ShowcaseSkipsLeadIn it starts SkippedLeadIn seconds before the star.</summary>
    public SkyEvent StartShowcase(int? seed, SkyEventOptions options, double rate, DateTime nowUtc)
    {
        if (!options.IsValid) throw new ArgumentException("unknown jets mode or kind", nameof(options));
        if (_s.Current != null) Finish("replaced by a showcase");
        int s;
        if (seed is int given) s = given;
        else { uint rng = _s.Rng; s = DrawSeed(ref rng); _s = _s with { Rng = rng }; }
        if (s <= 0) throw new ArgumentOutOfRangeException(nameof(seed), "seed must be positive");
        Begin(s, showcase: true, ClampRate(rate), options, nowUtc);
        if (_s.ShowcaseSkipsLeadIn) _s = _s with { Current = _s.Current! with { Tau = LeadIn - SkippedLeadIn } };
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
        var h = new List<SkyEventHistoryEntry>(_s.History) { new(cur.Id, cur.Kind, cur.Seed, cur.Showcase, cur.StartedUtc, ending, cur.Summary, cur.Options is { Any: true } ? cur.Options : null) };
        if (h.Count > HistoryLength) h.RemoveRange(0, h.Count - HistoryLength);
        _s = _s with { Current = null, History = h };
        // a natural event that came due during a showcase waits a little more: not two events back to back. From the
        // showcase's seed, so the natural generator's state is not touched (D85)
        if (cur.Showcase)
        {
            double wait = MinWaitAfterShowcase + (MaxWaitAfterShowcase - MinWaitAfterShowcase) * ((uint)cur.Seed * 2654435761u / 4294967296.0);
            if (_s.VisibleSinceLast > _s.NextGap - wait) _s = _s with { VisibleSinceLast = Math.Max(0, _s.NextGap - wait) };
        }
    }

    static double ClampRate(double r) => double.IsFinite(r) ? Math.Clamp(r, MinRate, MaxRate) : 1;

    /// <summary>xorshift32: small, and its whole state fits in the file.</summary>
    static uint Next(ref uint x) { x ^= x << 13; x ^= x >> 17; x ^= x << 5; return x; }
    static double DrawGap(ref uint rng) => DrawGap(ref rng, MinGap / 3600, MaxGap / 3600);
    static double DrawGap(ref uint rng, double minHours, double maxHours) => 3600 * (minHours + (maxHours - minHours) * (Next(ref rng) / 4294967296.0));
    static int DrawSeed(ref uint rng) => (int)(Next(ref rng) % 2_000_000_000u) + 1;
}
