using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using NexusDesktop.Core.Bridge;
using NexusDesktop.Core.Config;
using NexusDesktop.Core.Lifecycle;
using NexusDesktop.Core.Logging;
using NexusDesktop.Core.SkyEvents;
using NexusDesktop.Host.Rendering;

namespace NexusDesktop.Host.SkyEvents;

/// <summary>
/// The host end of the sky events (D85): runs <see cref="SkyEventEngine"/> once a second with the room's visibility,
/// keeps sky-events.json, and tells the pages which event runs and where it is in its time. The pages generate and draw
/// it; they add no randomness and decide nothing about when. Phase 6 (D89): the tray and the settings window start,
/// cancel and replay showcases and switch natural events and the showcase's lead-in through the public members here.
/// </summary>
internal sealed class SkyEventService : IDisposable
{
    const int SaveEveryMs = 60_000, ResendEveryMs = 5_000;
    readonly string _path;
    readonly Func<IEnumerable<MonitorView>> _views;
    readonly Func<RoomConfig> _config;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    readonly Stopwatch _clock = Stopwatch.StartNew();
    SkyEventEngine _engine;
    double _last;
    long _lastSaveMs, _lastSendMs;
    bool _dirty, _wasVisible;

    /// <summary>Something changed that the tray or the settings window shows (an event started or ended, a switch).</summary>
    public event Action Changed;

    public SkyEventService(string path, Func<IEnumerable<MonitorView>> views, Func<RoomConfig> config)
    {
        _path = path;
        _views = views;
        _config = config;
        var now = DateTime.UtcNow;
        var state = SkyEventStore.Load(path, (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue), now, out var problem);
        if (problem != null) Log.Warn($"sky events: {Path.GetFileName(path)}: {problem}; {(state.Current == null && state.VisibleSinceLast == 0 ? "starting fresh" : "kept the rest")}");
        _engine = new SkyEventEngine(state);
        if (_engine.Resume(now)) Log.Info("sky event: its afterglow ended while the app was not running");
        Log.Info($"sky events: {(_engine.State.NaturalOff ? "natural events off" : $"next natural event after {Hours(_engine.State.NextGap - _engine.State.VisibleSinceLast)} more visible time")}{Describe(_engine.Current)}");
        _timer.Tick += (_, _) => Tick();
    }

    public void Start() { _last = _clock.Elapsed.TotalSeconds; _timer.Start(); }

    /// <summary>A monitor that runs the ambient animation when it is on (performance.ambientMonitors).</summary>
    bool InAmbientSet(MonitorView v) => v.Primary || _config().Performance.AmbientMonitors == AmbientMonitorModes.All;

    static bool Shown(MonitorView v) => v.PageReady && !v.Suspended;

    /// <summary>The room is shown and animating somewhere: an Active view that runs the ambient animation (D89: a
    /// monitor outside ambientMonitors draws only on changes, so an event there would run on unseen).</summary>
    bool Visible => _views().Any(v => Shown(v) && v.State == ViewState.Active && InAmbientSet(v));

    /// <summary>Where a showcase can be seen: it animates with ambient animation off too (Static), on the monitors that
    /// would animate (D89).</summary>
    bool ShowcaseVisible => _views().Any(v => Shown(v) && v.State is ViewState.Active or ViewState.Static && InAmbientSet(v));

    bool Advancing(SkyEvent c) => c != null && (SkyEventEngine.Seen(c, Visible, ShowcaseVisible) || c.InAfterglow);

    void Tick()
    {
        double now = _clock.Elapsed.TotalSeconds, dt = now - _last;
        _last = now;
        bool visible = Visible;
        var change = _engine.Tick(dt, visible, DateTime.UtcNow, ShowcaseVisible);
        var cur = _engine.Current;
        switch (change)
        {
            case SkyEventChange.Started:
                Log.Info($"sky event {cur!.Id}: natural event starts (seed {cur.Seed}); next one after {Hours(_engine.State.NextGap)} of visible time");
                _dirty = true; Broadcast(); Changed?.Invoke(); break;
            case SkyEventChange.Ended:
                Log.Info($"sky event {_engine.State.History[^1].Id}: {_engine.State.History[^1].Ending}");
                _dirty = true; Broadcast(); Changed?.Invoke(); break;
        }
        // the pages extrapolate between messages; resend while one runs, and when its clock starts or stops
        bool advancing = Advancing(cur), seen = cur != null && SkyEventEngine.Seen(cur, visible, ShowcaseVisible);
        if (cur != null && advancing != _wasVisible) Broadcast();
        else if (cur != null && seen && Log.Ms - _lastSendMs >= ResendEveryMs) Broadcast(shownOnly: true);   // hidden pages are left alone
        _wasVisible = advancing;
        if (visible || cur != null) _dirty = true;
        if (_dirty && Log.Ms - _lastSaveMs >= SaveEveryMs) Save();
    }

    /// <summary>Sends the current event (or none) to every ready page, or only to those shown and drawing.</summary>
    void Broadcast(bool shownOnly = false)
    {
        _lastSendMs = Log.Ms;
        foreach (var v in _views().Where(v => v.PageReady && (!shownOnly || (!v.Suspended && v.State is ViewState.Active or ViewState.Static)))) v.Post(Message(v));
    }

    /// <summary>A page (re)loaded: tell it what runs.</summary>
    public void SendTo(MonitorView v) => v.Post(Message(v));

    /// <summary>animate: this page animates the event although its ambient animation is off (a showcase, D89).</summary>
    string Message(MonitorView v)
    {
        var c = _engine.Current;
        return JsonSerializer.Serialize(new
        {
            type = "skyEvent",
            ev = c == null ? null : new
            {
                id = c.Id, kind = c.Kind, seed = c.Seed, generator = c.GeneratorVersion, showcase = c.Showcase,
                rate = c.Rate, tau = c.Tau, running = Advancing(c), jets = c.Options.Jets, encounter = c.Options.Kind,
                star = c.Options.Star, flare = c.Options.Flare, afterglow = c.Options.Afterglow, blast = c.Options.Blast, from = c.Options.From,
                animate = c.Showcase && InAmbientSet(v),
            },
        });
    }

    // ---- for the tray and the settings window (D89)

    public SkyEvent Current => _engine.Current;
    public SkyEventState State => _engine.State;
    /// <summary>Hours of animated desktop time until the next natural event (null while natural events are off).</summary>
    public double? HoursToNext => _engine.State.NaturalOff ? null : Math.Max(0, _engine.State.NextGap - _engine.State.VisibleSinceLast) / 3600;

    /// <summary>Starts a showcase (seed null: a new one). Returns it.</summary>
    public SkyEvent StartShowcase(int? seed, SkyEventOptions options = null, double rate = 1, string from = "")
    {
        options ??= new SkyEventOptions();
        var ev = _engine.StartShowcase(seed, options, rate, DateTime.UtcNow);
        Log.Info($"sky event {ev.Id}: showcase starts{from} (seed {ev.Seed}{(rate != 1 ? $", rate {ev.Rate}" : "")}{(options.Any ? ", " + options.Describe() : "")}{(ev.Tau > 0 ? ", lead-in skipped" : "")})");
        Save(); Broadcast(); Changed?.Invoke();
        return ev;
    }

    /// <summary>Ends the running event (the pages fade it out). False if none runs.</summary>
    public bool Cancel(string from = "")
    {
        if (!_engine.Cancel()) return false;
        Log.Info($"sky event {_engine.State.History[^1].Id}: cancelled{from}");
        Save(); Broadcast(); Changed?.Invoke();
        return true;
    }

    public void SetNatural(bool on)
    {
        if (_engine.State.NaturalOff == !on) return;
        _engine.SetNatural(on);
        Log.Info(on ? $"sky events: natural events on; the next after {Hours(_engine.State.NextGap - _engine.State.VisibleSinceLast)} more visible time"
                    : $"sky events: natural events off{(_engine.Current is { Showcase: false } ? "; the running one finishes" : "")}");
        Save(); Changed?.Invoke();
    }

    /// <summary>The range between natural events, in hours of desktop time (D96). The wait under way is drawn again; the
    /// time already counted stays. Throws ArgumentOutOfRangeException for a range the user cannot set.</summary>
    public void SetGap(double minHours, double maxHours, string from = "")
    {
        if (!_engine.SetGap(minHours, maxHours)) return;
        Log.Info($"sky events: natural events every {GapText()} of desktop time{from}; the next after {Hours(Math.Max(0, _engine.State.NextGap - _engine.State.VisibleSinceLast))} more visible time");
        Save(); Changed?.Invoke();
    }

    /// <summary>The range between natural events, for people: "8-16 h", or "10 h" when both ends are the same.</summary>
    public string GapText() => _engine.GapMinHours == _engine.GapMaxHours
        ? FormattableString.Invariant($"{_engine.GapMinHours:0.#} h")
        : FormattableString.Invariant($"{_engine.GapMinHours:0.#}-{_engine.GapMaxHours:0.#} h");

    public double GapMinHours => _engine.GapMinHours;
    public double GapMaxHours => _engine.GapMaxHours;

    public void SetShowcaseSkipsLeadIn(bool on)
    {
        if (_engine.State.ShowcaseSkipsLeadIn == on) return;
        _engine.SetShowcaseSkipsLeadIn(on);
        Log.Info($"sky events: a showcase {(on ? "skips" : "keeps")} the lead-in");
        Save(); Changed?.Invoke();
    }

    /// <summary>One line on what runs (for the tray and the settings window).</summary>
    public string StatusText()
    {
        var c = _engine.Current;
        if (c == null) return HoursToNext is double h ? FormattableString.Invariant($"No event. Next natural one in about {h:0.#} h of desktop time (every {GapText()})") : "No event. Natural events are off";
        var at = c.Tau < SkyEventEngine.LeadIn ? "lead-in" : c.InAfterglow ? "afterglow" : "running";
        var left = c.End is double e ? FormattableString.Invariant($", {Math.Max(0, e - c.Tau) / 60:0} min left") : "";
        return $"{(c.Showcase ? "Showcase" : "Natural event")}, seed {c.Seed}: {at}{left}{(Advancing(c) ? "" : " (waiting for the desktop)")}";
    }

    public void OnInfo(MonitorView v, SkyEventInfoMessage m)
    {
        if (!_engine.ReportInfo(m.Id, m.AfterglowFrom, m.End, m.Summary)) return;   // a later page, or a stale event
        Log.Info(FormattableString.Invariant($"sky event {m.Id}: generated on monitor {v.Index}: {m.Summary}; afterglow from {m.AfterglowFrom:0} s, ends at {m.End:0} s"));
        Save();
    }

    void Save()
    {
        try { SkyEventStore.Save(_path, _engine.Snapshot(DateTime.UtcNow)); _dirty = false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"sky events not saved: {ex.Message}"); }
        _lastSaveMs = Log.Ms;
    }

    /// <summary>Dev pipe: sky-event status | start [seed] [rate] [jets=..] [kind=..] | cancel | rate &lt;x&gt; | seek &lt;s&gt; |
    /// due (make the natural event due now) | natural on|off | skip on|off (the showcase's lead-in) | gap &lt;min h&gt; &lt;max h&gt;.</summary>
    public string Command(string[] p)
    {
        var sub = p.Length > 1 ? p[1] : "status";
        switch (sub)
        {
            case "status":
                return JsonSerializer.Serialize(new
                {
                    visible = Visible, showcaseVisible = ShowcaseVisible, status = StatusText(), natural = !_engine.State.NaturalOff,
                    skipLeadIn = _engine.State.ShowcaseSkipsLeadIn, visibleSinceLastH = _engine.State.VisibleSinceLast / 3600, nextGapH = _engine.State.NextGap / 3600,
                    gapMinH = _engine.GapMinHours, gapMaxH = _engine.GapMaxHours,
                    current = _engine.Current, history = _engine.State.History.TakeLast(5),
                });
            case "start":
                {
                    int? seed = null; double rate = 1; string jets = null, kind = null, star = null, flare = null, afterglow = null, blast = null, side = null;
                    foreach (var a in p.Skip(2))
                    {
                        if (a.StartsWith("jets=")) jets = a[5..];
                        else if (a.StartsWith("kind=")) kind = a[5..];
                        else if (a.StartsWith("star=")) star = a[5..];
                        else if (a.StartsWith("flare=")) flare = a[6..];
                        else if (a.StartsWith("afterglow=")) afterglow = a[10..];
                        else if (a.StartsWith("blast=")) blast = a[6..];
                        else if (a.StartsWith("from=")) side = a[5..];
                        else if (a.StartsWith("rate=")) rate = double.Parse(a[5..], CultureInfo.InvariantCulture);
                        else seed = int.Parse(a, CultureInfo.InvariantCulture);
                    }
                    var ev = StartShowcase(seed, new SkyEventOptions(jets, kind, star, flare, afterglow, blast, side), rate, " from the pipe");
                    return $"started {ev.Id} seed {ev.Seed}";
                }
            case "cancel":
                return Cancel(" from the pipe") ? "cancelled" : "no event";
            case "natural":
                SetNatural(p.Length < 3 || p[2] != "off"); return _engine.State.NaturalOff ? "natural off" : "natural on";
            case "skip":
                SetShowcaseSkipsLeadIn(p.Length < 3 || p[2] != "off"); return _engine.State.ShowcaseSkipsLeadIn ? "skip on" : "skip off";
            case "gap":
                try
                {
                    double lo = double.Parse(p[2], CultureInfo.InvariantCulture), hi = p.Length > 3 ? double.Parse(p[3], CultureInfo.InvariantCulture) : lo;
                    SetGap(lo, hi, " from the pipe");
                    return FormattableString.Invariant($"gap {GapText()}, next after {(_engine.State.NextGap - _engine.State.VisibleSinceLast) / 3600:0.00} h");
                }
                catch (Exception ex) when (ex is ArgumentOutOfRangeException or FormatException or IndexOutOfRangeException) { return "bad gap: " + ex.Message; }
            case "rate":
                if (!_engine.SetRate(double.Parse(p[2], CultureInfo.InvariantCulture))) return "no event";
                Broadcast(); return $"rate {_engine.Current!.Rate}";
            case "seek":
                if (!_engine.Seek(double.Parse(p[2], CultureInfo.InvariantCulture))) return "no event";
                Broadcast(); return $"tau {_engine.Current!.Tau}";
            case "due":
                {
                    // development only: count the rest of the gap as seen; the next visible second starts the event
                    var s = _engine.State;
                    _engine = new SkyEventEngine(s with { VisibleSinceLast = s.NextGap });
                    return "due";
                }
            default: return "sky-event status | start [seed] [rate=x] [jets=auto|off|tilted|aligned|facing] [star=M|K|G|F/A|B|O|WR|giant] [flare=faint|bright] [afterglow=short|long] [blast=normal|big] [from=left|right|above|below] | cancel | rate <x> | seek <s> | due | natural on|off | skip on|off | gap <min h> [max h]";
        }
    }

    static string Hours(double s) => FormattableString.Invariant($"{s / 3600:0.0} h");
    static string Describe(SkyEvent c) => c == null ? "" : FormattableString.Invariant($"; event {c.Id} (seed {c.Seed}) resumes at {c.Tau:0} s");

    public void Dispose()
    {
        _timer.Stop();
        Save();
        _timer.Dispose();
    }
}
