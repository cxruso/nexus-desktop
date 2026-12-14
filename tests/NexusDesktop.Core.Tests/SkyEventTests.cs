using NexusDesktop.Core.Bridge;
using NexusDesktop.Core.SkyEvents;

namespace NexusDesktop.Core.Tests;

public class SkyEventTests
{
    static readonly DateTime T0 = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
    const double H = 3600;

    static SkyEventEngine Engine(uint seed = 12345) => new(SkyEventEngine.Fresh(seed, T0));

    /// <summary>Runs visible (or not) in steps of <paramref name="step"/> seconds for <paramref name="seconds"/>.</summary>
    static List<SkyEventChange> Run(SkyEventEngine e, double seconds, bool visible, double step = 60)
    {
        var changes = new List<SkyEventChange>();
        for (double t = 0; t < seconds; t += step) changes.Add(e.Tick(step, visible, T0.AddSeconds(t)));
        return changes;
    }

    [Fact]
    public void The_gap_between_natural_events_is_8_to_16_hours_of_visible_time()
    {
        for (uint s = 1; s < 200; s++)
        {
            var st = SkyEventEngine.Fresh(s, T0);
            Assert.InRange(st.NextGap, 8 * H, 16 * H);
        }
        // the gaps spread over the whole range, not clustered
        var gaps = Enumerable.Range(1, 400).Select(s => SkyEventEngine.Fresh((uint)s * 2654435761u, T0).NextGap).ToList();
        Assert.True(gaps.Min() < 9 * H && gaps.Max() > 15 * H);
    }

    [Fact]
    public void Hidden_time_does_not_count_and_a_due_event_starts_only_when_visible()
    {
        var e = Engine();
        double gap = e.State.NextGap;
        Run(e, 20 * H, visible: false, step: 600);
        Assert.Equal(0, e.State.VisibleSinceLast);
        Assert.Null(e.Current);

        Run(e, gap - 120, visible: true);
        Assert.Null(e.Current);
        var changes = Run(e, 240, visible: true);
        Assert.Contains(SkyEventChange.Started, changes);
        Assert.NotNull(e.Current);
        Assert.False(e.Current!.Showcase);
        Assert.InRange(e.State.NextGap, 8 * H, 16 * H);
    }

    [Fact]
    public void The_event_clock_freezes_while_hidden_until_the_afterglow_which_runs_on()
    {
        var e = Engine();
        e.StartShowcase(42, new SkyEventOptions(), 1, T0);
        long id = e.Current!.Id;
        Run(e, 100, visible: true, step: 1);
        Assert.Equal(100, e.Current!.Tau, 6);
        Run(e, 500, visible: false, step: 1);
        Assert.Equal(100, e.Current!.Tau, 6);   // stages A-E wait for the user

        Assert.True(e.ReportInfo(id, afterglowFrom: 250, end: 1200, "test"));
        Run(e, 150, visible: true, step: 1);
        Assert.True(e.Current!.InAfterglow);
        Run(e, 300, visible: false, step: 1);   // the afterglow goes on while hidden
        Assert.Equal(550, e.Current!.Tau, 6);
        var changes = Run(e, 700, visible: false, step: 1);
        Assert.Contains(SkyEventChange.Ended, changes);
        Assert.Null(e.Current);
        Assert.Equal("ended", e.State.History[^1].Ending);
    }

    [Fact]
    public void A_showcase_does_not_touch_the_natural_schedule()
    {
        var e = Engine();
        Run(e, 2 * H, visible: true);
        double counted = e.State.VisibleSinceLast, gap = e.State.NextGap;
        e.StartShowcase(null, new SkyEventOptions(Jets: "tilted"), 2, T0);
        Run(e, 10 * 60, visible: true);
        Assert.Equal(gap, e.State.NextGap);
        Assert.Equal(counted + 10 * 60, e.State.VisibleSinceLast, 6);   // still counting during the showcase
        Assert.True(e.Cancel());
        Assert.Equal("cancelled", e.State.History[^1].Ending);
        Assert.Equal(gap, e.State.NextGap);
    }

    [Fact]
    public void A_natural_event_due_during_a_showcase_waits_for_it_to_end()
    {
        var e = Engine();
        Run(e, e.State.NextGap - 60, visible: true);
        var sc = e.StartShowcase(7, new SkyEventOptions(), 1, T0);
        Run(e, 300, visible: true);
        Assert.Equal(sc.Id, e.Current!.Id);   // still the showcase
        e.Cancel();
        // not back to back: it waits another 1-5 minutes of visible time (D85)
        Assert.DoesNotContain(SkyEventChange.Started, Run(e, SkyEventEngine.MinWaitAfterShowcase - 1, visible: true, step: 1));
        var changes = Run(e, SkyEventEngine.MaxWaitAfterShowcase, visible: true, step: 1);
        Assert.Contains(SkyEventChange.Started, changes);
        Assert.False(e.Current!.Showcase);
    }

    [Fact]
    public void Natural_events_off_starts_none_and_lets_a_running_one_finish()
    {
        var e = Engine();
        Run(e, 3 * H, visible: true);
        double counted = e.State.VisibleSinceLast;
        e.SetNatural(false);
        Run(e, 20 * H, visible: true, step: 600);
        Assert.Null(e.Current);
        Assert.Equal(counted, e.State.VisibleSinceLast);   // the counter waits
        e.SetNatural(true);
        Run(e, e.State.NextGap - counted + 120, visible: true);
        Assert.NotNull(e.Current);
        var id = e.Current!.Id;
        e.ReportInfo(id, 300, 900, null);
        e.SetNatural(false);   // while one runs: it carries on to its end
        Run(e, 600, visible: true, step: 1);
        Assert.Equal(id, e.Current!.Id);
        Run(e, 400, visible: true, step: 1);
        Assert.Null(e.Current);
        Assert.Equal("ended", e.State.History[^1].Ending);
        Run(e, 20 * H, visible: true, step: 600);
        Assert.Null(e.Current);
        // a showcase still runs with natural events off
        Assert.True(e.StartShowcase(5, new SkyEventOptions(), 1, T0).Showcase);
    }

    [Fact]
    public void A_showcase_skips_the_lead_in_only_when_asked()
    {
        var e = Engine();
        Assert.Equal(0, e.StartShowcase(5, new SkyEventOptions(), 1, T0).Tau);
        e.SetShowcaseSkipsLeadIn(true);
        Assert.Equal(SkyEventEngine.LeadIn - SkyEventEngine.SkippedLeadIn, e.StartShowcase(6, new SkyEventOptions(), 1, T0).Tau);
        // natural events always have their lead-in
        e.Cancel();
        Run(e, e.State.NextGap + 600, visible: true, step: 600);
        Assert.False(e.Current!.Showcase);
        Assert.InRange(e.Current!.Tau, 0, 600);
    }

    [Fact]
    public void A_showcase_runs_where_it_animates_a_natural_event_only_where_the_room_animates()
    {
        // ambient animation off (or a monitor outside ambientMonitors): not visible, but a showcase is shown (D89)
        var e = Engine();
        e.StartShowcase(9, new SkyEventOptions(), 1, T0);
        for (int i = 0; i < 100; i++) e.Tick(1, visible: false, T0, showcaseVisible: true);
        Assert.Equal(100, e.Current!.Tau, 6);
        Assert.Equal(0, e.State.VisibleSinceLast);   // nor does the natural counter count
        e.Cancel();

        var n = Engine();
        Run(n, n.State.NextGap + 60, visible: true);
        var tau = n.Current!.Tau;
        for (int i = 0; i < 100; i++) n.Tick(1, visible: false, T0, showcaseVisible: true);
        Assert.Equal(tau, n.Current!.Tau, 6);   // a natural event waits for the animation
    }

    [Fact]
    public void A_showcases_choices_are_checked_kept_and_saved_for_a_replay()
    {
        Assert.Throws<ArgumentException>(() => Engine().StartShowcase(1, new SkyEventOptions(Star: "X"), 1, T0));
        Assert.Throws<ArgumentException>(() => Engine().StartShowcase(1, new SkyEventOptions(From: "behind"), 1, T0));
        var f = Path.Combine(Path.GetTempPath(), $"sky-{Guid.NewGuid():N}.json");
        try
        {
            var e = Engine();
            var o = new SkyEventOptions(Jets: "facing", Star: "WR", Flare: "faint", Afterglow: "long", Blast: "big", From: "above");
            e.StartShowcase(7, o, 1, T0);
            Assert.Equal("jets facing, star WR, faint flare, long afterglow, big blast, from above", o.Describe());
            e.Cancel();
            Assert.Equal(o, e.State.History[^1].Options);
            e.StartShowcase(8, new SkyEventOptions(), 1, T0);
            e.Cancel();
            Assert.Null(e.State.History[^1].Options);   // no choices: nothing to keep
            SkyEventStore.Save(f, e.Snapshot(T0));
            var again = SkyEventStore.Load(f, 1, T0, out var problem);
            Assert.Null(problem);
            Assert.Equal(o, again.History[^2].Options);
        }
        finally { File.Delete(f); File.Delete(f + ".tmp"); }
    }

    [Fact]
    public void A_file_from_before_phase_6_loads_with_natural_events_on()
    {
        var f = Path.Combine(Path.GetTempPath(), $"sky-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(f, "{\"visibleSinceLast\":10,\"nextGap\":40000,\"rng\":1,\"nextId\":3,\"history\":[],\"savedUtc\":\"2026-12-13T12:00:00Z\"}");
            var s = SkyEventStore.Load(f, 1, T0, out var problem);
            Assert.Null(problem);
            Assert.False(s.NaturalOff);
            Assert.False(s.ShowcaseSkipsLeadIn);

            var e = new SkyEventEngine(s);
            e.SetNatural(false); e.SetShowcaseSkipsLeadIn(true);
            SkyEventStore.Save(f, e.Snapshot(T0));
            var again = SkyEventStore.Load(f, 1, T0, out problem);
            Assert.Null(problem);
            Assert.True(again.NaturalOff);
            Assert.True(again.ShowcaseSkipsLeadIn);
        }
        finally { File.Delete(f); File.Delete(f + ".tmp"); }
    }

    [Fact]
    public void The_natural_counter_pauses_while_a_natural_event_runs()
    {
        var e = Engine();
        Run(e, e.State.NextGap + 60, visible: true);
        Assert.NotNull(e.Current);
        double before = e.State.VisibleSinceLast;
        Run(e, 600, visible: true);
        Assert.Equal(before, e.State.VisibleSinceLast);
    }

    [Fact]
    public void Rate_scales_event_time_and_is_clamped()
    {
        var e = Engine();
        e.StartShowcase(5, new SkyEventOptions(), 16, T0);
        Run(e, 10, visible: true, step: 1);
        Assert.Equal(160, e.Current!.Tau, 6);
        e.SetRate(1e9);
        Assert.Equal(SkyEventEngine.MaxRate, e.Current!.Rate);
        e.SetRate(0);
        Assert.Equal(SkyEventEngine.MinRate, e.Current!.Rate);
    }

    [Fact]
    public void Reports_are_accepted_once_for_the_running_event_with_sane_numbers()
    {
        var e = Engine();
        var ev = e.StartShowcase(9, new SkyEventOptions(), 1, T0);
        Assert.False(e.ReportInfo(ev.Id + 1, 200, 900, null));        // another event
        Assert.False(e.ReportInfo(ev.Id, 900, 200, null));            // ends before its afterglow
        Assert.False(e.ReportInfo(ev.Id, double.NaN, 900, null));
        Assert.False(e.ReportInfo(ev.Id, 200, 99999, null));          // far too long
        Assert.True(e.ReportInfo(ev.Id, 200, 900, "a"));
        Assert.False(e.ReportInfo(ev.Id, 210, 950, "b"));             // the first report wins
        Assert.Equal(900, e.Current!.End);
    }

    [Fact]
    public void An_event_whose_page_never_reports_is_ended()
    {
        var e = Engine();
        e.StartShowcase(3, new SkyEventOptions(), 64, T0);
        var changes = Run(e, SkyEventEngine.UnreportedLimit / 64 + 2, visible: true, step: 1);
        Assert.Contains(SkyEventChange.Ended, changes);
        Assert.Equal("no length reported", e.State.History[^1].Ending);
    }

    [Fact]
    public void After_a_restart_only_an_afterglow_moves_on_by_the_time_away()
    {
        var e = Engine();
        var ev = e.StartShowcase(11, new SkyEventOptions(), 1, T0);
        e.ReportInfo(ev.Id, 300, 1500, null);
        e.Seek(400);
        var saved = e.Snapshot(T0);
        var again = new SkyEventEngine(saved);
        Assert.False(again.Resume(T0.AddSeconds(600)));
        Assert.Equal(1000, again.Current!.Tau, 6);
        Assert.True(new SkyEventEngine(saved).Resume(T0.AddHours(2)));   // long gone: ended

        var e2 = Engine();
        var ev2 = e2.StartShowcase(12, new SkyEventOptions(), 1, T0);
        e2.ReportInfo(ev2.Id, 300, 1500, null);
        e2.Seek(100);   // before the afterglow: waits like a hidden desktop
        var r2 = new SkyEventEngine(e2.Snapshot(T0));
        r2.Resume(T0.AddHours(5));
        Assert.Equal(100, r2.Current!.Tau, 6);
    }

    [Fact]
    public void Showcase_refuses_unknown_options()
    {
        var e = Engine();
        Assert.Throws<ArgumentException>(() => e.StartShowcase(1, new SkyEventOptions(Jets: "sideways"), 1, T0));
        Assert.Throws<ArgumentOutOfRangeException>(() => e.StartShowcase(-4, new SkyEventOptions(), 1, T0));
    }

    [Fact]
    public void The_same_stored_state_gives_the_same_next_seed()
    {
        var a = new SkyEventEngine(SkyEventEngine.Fresh(777, T0));
        var b = new SkyEventEngine(SkyEventEngine.Fresh(777, T0));
        Assert.Equal(a.StartShowcase(null, new SkyEventOptions(), 1, T0).Seed, b.StartShowcase(null, new SkyEventOptions(), 1, T0).Seed);
    }

    [Fact]
    public void The_store_round_trips_and_starts_fresh_from_a_damaged_file()
    {
        var f = Path.Combine(Path.GetTempPath(), $"sky-{Guid.NewGuid():N}.json");
        try
        {
            var e = Engine();
            var ev = e.StartShowcase(31676, new SkyEventOptions(Jets: "facing", Kind: "full"), 4, T0);
            e.ReportInfo(ev.Id, 250, 1300, "full, 1.1 Msun");
            Run(e, 30, visible: true, step: 1);
            SkyEventStore.Save(f, e.Snapshot(T0.AddMinutes(1)));

            var loaded = SkyEventStore.Load(f, 1, T0, out var problem);
            Assert.Null(problem);
            Assert.NotNull(loaded.Current);
            Assert.Equal(e.Current, loaded.Current with { Options = loaded.Current.Options });
            Assert.Equal("facing", loaded.Current.Options.Jets);
            Assert.Equal(e.State.NextGap, loaded.NextGap);
            Assert.Equal(e.State.Rng, loaded.Rng);

            File.WriteAllText(f, "{ not json");
            var fresh = SkyEventStore.Load(f, 1, T0, out problem);
            Assert.NotNull(problem);
            Assert.Null(fresh.Current);
            Assert.InRange(fresh.NextGap, 8 * H, 16 * H);

            File.WriteAllText(f, "{\"visibleSinceLast\":0,\"nextGap\":5,\"rng\":1,\"nextId\":1,\"history\":[],\"savedUtc\":\"2026-12-13T12:00:00Z\"}");
            SkyEventStore.Load(f, 1, T0, out problem);
            Assert.Contains("nextGap", problem!);
        }
        finally { File.Delete(f); File.Delete(f + ".tmp"); }
    }

    [Fact]
    public void The_bridge_accepts_a_sane_event_report_and_rejects_others()
    {
        Assert.True(BridgeProtocol.TryParse("{\"type\":\"skyEventInfo\",\"id\":3,\"afterglowFrom\":240.5,\"end\":1300,\"summary\":\"full\"}", out var m, out _));
        var info = Assert.IsType<SkyEventInfoMessage>(m);
        Assert.Equal(3, info.Id);
        Assert.Equal(240.5, info.AfterglowFrom);
        Assert.False(BridgeProtocol.TryParse("{\"type\":\"skyEventInfo\",\"id\":3,\"afterglowFrom\":\"x\",\"end\":1300}", out _, out _));
        Assert.False(BridgeProtocol.TryParse("{\"type\":\"skyEventInfo\",\"id\":-1,\"afterglowFrom\":2,\"end\":3}", out _, out _));
        Assert.True(BridgeProtocol.TryParse("{\"type\":\"skyEventInfo\",\"id\":3,\"afterglowFrom\":2,\"end\":3,\"summary\":\"" + new string('a', 900) + "\"}", out m, out _));
        Assert.Equal(300, ((SkyEventInfoMessage)m!).Summary!.Length);
    }

    [Fact]
    public void The_user_can_set_the_gap_and_the_same_number_twice_makes_it_fixed()
    {
        var e = Engine();
        Assert.Equal(8, e.GapMinHours); Assert.Equal(16, e.GapMaxHours);
        Assert.True(e.SetGap(2, 3));
        Assert.InRange(e.State.NextGap, 2 * H, 3 * H);
        Assert.False(e.SetGap(2, 3));   // unchanged: nothing redrawn
        Assert.True(e.SetGap(4, 4));
        Assert.Equal(4 * H, e.State.NextGap);
        // every following gap is exactly 4 h too
        for (int i = 0; i < 3; i++)
        {
            var changes = Run(e, 4 * H + 60, visible: true);
            Assert.Equal(1, changes.Count(c => c == SkyEventChange.Started));
            Assert.Equal(4 * H, e.State.NextGap);
            Assert.True(e.Cancel());
        }
    }

    [Fact]
    public void Changing_the_gap_keeps_the_time_already_counted()
    {
        var e = Engine();
        Run(e, 6 * H, visible: true);
        Assert.Null(e.Current);
        Assert.Equal(6 * H, e.State.VisibleSinceLast, 3);
        e.SetGap(4, 4);   // 6 h counted against a 4 h wait: due now
        Assert.Equal(6 * H, e.State.VisibleSinceLast, 3);
        Assert.Equal(SkyEventChange.Started, e.Tick(1, true, T0));
        Assert.Equal(0, e.State.VisibleSinceLast);
    }

    [Fact]
    public void Only_ranges_of_half_hours_from_half_an_hour_to_three_days_are_accepted()
    {
        var e = Engine();
        Assert.Throws<ArgumentOutOfRangeException>(() => e.SetGap(0, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => e.SetGap(5, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => e.SetGap(2, 73));
        Assert.Throws<ArgumentOutOfRangeException>(() => e.SetGap(double.NaN, 4));
        Assert.Equal(8, e.GapMinHours);   // nothing changed
        e.SetGap(2.3, 2.8);               // rounded to half hours
        Assert.Equal(2.5, e.GapMinHours); Assert.Equal(3, e.GapMaxHours);
        Assert.True(e.SetGap(0.5, 72));
        Assert.True(SkyEventEngine.ValidGap(0.5, 0.5));
        Assert.False(SkyEventEngine.ValidGap(1.25, 2));
    }

    [Fact]
    public void The_gap_is_kept_in_the_file_and_an_old_file_has_the_default()
    {
        var f = Path.Combine(Path.GetTempPath(), $"sky-{Guid.NewGuid():N}.json");
        try
        {
            var e = Engine();
            SkyEventStore.Save(f, e.Snapshot(T0));
            Assert.DoesNotContain("gapMin", File.ReadAllText(f));   // the default is not written: an old file reads the same
            var old = SkyEventStore.Load(f, 1, T0, out var problem);
            Assert.Null(problem);
            Assert.Equal(8, new SkyEventEngine(old).GapMinHours);

            e.SetGap(1, 2);
            SkyEventStore.Save(f, e.Snapshot(T0));
            var again = new SkyEventEngine(SkyEventStore.Load(f, 1, T0, out problem));
            Assert.Null(problem);
            Assert.Equal(1, again.GapMinHours); Assert.Equal(2, again.GapMaxHours);
            Assert.Equal(e.State.NextGap, again.State.NextGap);

            // a wait outside the file's own range, or a damaged range, starts fresh
            SkyEventStore.Save(f, e.Snapshot(T0) with { NextGap = 5 * H });
            SkyEventStore.Load(f, 1, T0, out problem);
            Assert.NotNull(problem);
            SkyEventStore.Save(f, e.Snapshot(T0) with { GapMinHours = 3, GapMaxHours = 2 });
            SkyEventStore.Load(f, 1, T0, out problem);
            Assert.NotNull(problem);
        }
        finally { File.Delete(f); File.Delete(f + ".tmp"); }
    }
}
