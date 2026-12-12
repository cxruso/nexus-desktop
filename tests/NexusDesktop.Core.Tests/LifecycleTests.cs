using NexusDesktop.Core.Config;
using NexusDesktop.Core.Lifecycle;
using NexusDesktop.Core.Telemetry;

namespace NexusDesktop.Core.Tests;

public class GamingRulesTests
{
    static readonly string[] Steam = { @"C:\Program Files (x86)\Steam\steamapps\common\" };
    static readonly ProcessInfo Deadlock = new("deadlock.exe", @"C:\Program Files (x86)\Steam\steamapps\common\Deadlock\game\bin\win64\deadlock.exe");
    static readonly ProcessInfo ChatGpt = new("ChatGPT.exe", @"C:\Program Files\WindowsApps\ChatGPT\ChatGPT.exe");

    static GamingSnapshot Snap(ProcessInfo? fg, bool covers = false, bool exclusive = false, params ProcessInfo[] running) =>
        new(fg, covers, exclusive, false, running.ToList(), Steam);

    [Fact]
    public void Fullscreen_non_game_is_not_gaming()   // Phase 2: ChatGPT triggered QUNS_BUSY
    {
        var v = GamingRules.Evaluate(Snap(ChatGpt, covers: true, running: ChatGpt), new GamingSettings());
        Assert.False(v.ForegroundGame);
        Assert.False(v.BackgroundGame);
    }

    [Fact]
    public void Fullscreen_steam_game_is_a_foreground_game()
    {
        var v = GamingRules.Evaluate(Snap(Deadlock, covers: true, running: Deadlock), new GamingSettings());
        Assert.True(v.ForegroundGame);
        Assert.Contains("Steam", v.Reason);
    }

    [Fact]
    public void Windowed_or_minimised_steam_game_is_a_background_game()
    {
        var v = GamingRules.Evaluate(Snap(ChatGpt, running: new[] { ChatGpt, Deadlock }), new GamingSettings());
        Assert.False(v.ForegroundGame);
        Assert.True(v.BackgroundGame);
    }

    [Fact]
    public void Exclusive_fullscreen_counts_for_any_program()
    {
        var other = new ProcessInfo("emulator.exe", @"D:\emu\emulator.exe");
        Assert.True(GamingRules.Evaluate(Snap(other, exclusive: true, running: other), new GamingSettings()).ForegroundGame);
    }

    [Fact]
    public void NeverGames_overrides_everything_and_names_ignore_exe_suffix()
    {
        var g = new GamingSettings { NeverGames = { "deadlock" } };
        var v = GamingRules.Evaluate(Snap(Deadlock, covers: true, exclusive: true, running: Deadlock), g);
        Assert.False(v.ForegroundGame);
        Assert.False(v.BackgroundGame);
    }

    [Fact]
    public void AlwaysGames_works_without_fullscreen_or_steam()
    {
        var p = new ProcessInfo("Stellaris.exe", @"D:\Games\Stellaris\stellaris.exe");
        var g = new GamingSettings { AlwaysGames = { "stellaris.exe" }, DetectSteamLibrary = false };
        Assert.True(GamingRules.Evaluate(Snap(p, running: p), g).ForegroundGame);
    }

    [Fact]
    public void Steam_detection_can_be_turned_off()
    {
        var g = new GamingSettings { DetectSteamLibrary = false };
        var v = GamingRules.Evaluate(Snap(Deadlock, covers: true, running: Deadlock), g);
        Assert.False(v.ForegroundGame || v.BackgroundGame);
    }
}

public class LifecyclePolicyTests
{
    static readonly PerformanceSettings Perf = new() { SuspendAfterSeconds = 10, UnloadAfterHiddenMinutes = 10, AmbientAnimation = true };
    static readonly GamingSettings Gaming = new();

    static LifecycleInputs In(GamingVerdict? g = null, bool shell = true, bool paused = false, bool lockout = false, bool locked = false,
        TimeSpan? allHidden = null, params MonitorSignal[] m) =>
        new(shell, paused, lockout, locked, false, g ?? GamingVerdict.None, allHidden ?? TimeSpan.Zero,
            m.Length > 0 ? m : new[] { Mon(0), Mon(1) });

    static MonitorSignal Mon(int i, bool covered = false, double hiddenSecs = 0, bool command = false, bool enabled = true) =>
        new(i, enabled, covered, command, TimeSpan.FromSeconds(hiddenSecs));

    static LifecycleDecision D(LifecycleInputs i, PerformanceSettings? p = null) => LifecyclePolicy.Decide(i, p ?? Perf, Gaming);

    [Fact]
    public void Visible_desktop_is_active() => Assert.Equal(new[] { ViewState.Active, ViewState.Active }, D(In()).Views);

    [Fact]
    public void Holds_everything_while_explorer_is_down() => Assert.True(D(In(shell: false)).Hold);

    [Fact]
    public void Foreground_game_unloads_every_monitor()   // decision D4, Phase 2 Deadlock measurements
    {
        var d = D(In(new GamingVerdict(true, false, "deadlock")));
        Assert.False(d.Loaded);
        Assert.All(d.Views, v => Assert.Equal(ViewState.Unloaded, v));
    }

    [Fact]
    public void Command_mode_overrides_a_foreground_game()
    {
        var d = D(In(new GamingVerdict(true, false, "x"), m: new[] { Mon(0, command: true), Mon(1, covered: true) }));
        Assert.True(d.Loaded);
        Assert.Equal(ViewState.Active, d.Views[0]);
    }

    [Fact]
    public void Background_game_makes_visible_monitors_static()
    {
        var d = D(In(new GamingVerdict(false, true, "x"), m: new[] { Mon(0), Mon(1, covered: true) }));
        Assert.Equal(new[] { ViewState.Static, ViewState.Hidden }, d.Views);
    }

    [Fact]
    public void Covered_monitor_is_hidden_then_suspended()
    {
        Assert.Equal(ViewState.Hidden, D(In(m: new[] { Mon(0, covered: true, hiddenSecs: 3) })).Views[0]);
        Assert.Equal(ViewState.Suspended, D(In(m: new[] { Mon(0, covered: true, hiddenSecs: 11) })).Views[0]);
    }

    [Fact]
    public void Long_hidden_desktop_unloads_unless_disabled()
    {
        var all = new[] { Mon(0, true, 700), Mon(1, true, 700) };
        Assert.False(D(In(allHidden: TimeSpan.FromMinutes(11), m: all)).Loaded);
        Assert.True(D(In(allHidden: TimeSpan.FromMinutes(11), m: all), new PerformanceSettings { UnloadAfterHiddenMinutes = 0 }).Loaded);
    }

    [Fact]
    public void Lock_suspends_without_unloading()
    {
        var d = D(In(locked: true));
        Assert.True(d.Loaded);
        Assert.All(d.Views, v => Assert.Equal(ViewState.Suspended, v));
    }

    [Fact]
    public void Pause_and_failure_lockout_unload()
    {
        Assert.False(D(In(paused: true)).Loaded);
        Assert.False(D(In(lockout: true)).Loaded);
        Assert.False(D(In(lockout: true, m: new[] { Mon(0, command: true) })).Loaded); // command mode does not override a lockout
    }

    [Fact]
    public void Disabled_monitor_gets_no_renderer()
    {
        var d = D(In(m: new[] { Mon(0), Mon(1, enabled: false) }));
        Assert.Equal(new[] { ViewState.Active, ViewState.Unloaded }, d.Views);
        Assert.False(D(In(m: new[] { Mon(0, enabled: false) })).Loaded);
    }

    [Fact]
    public void Ambient_off_means_static() =>
        Assert.Equal(ViewState.Static, D(In(), new PerformanceSettings { AmbientAnimation = false }).Views[0]);
}

public class FailureTrackerTests
{
    [Fact]
    public void Locks_out_after_three_failures_within_the_window()
    {
        var now = new DateTime(2026, 1, 1);
        var t = new FailureTracker(3, TimeSpan.FromMinutes(5), () => now);
        Assert.False(t.Record()); now = now.AddMinutes(6);
        Assert.False(t.Record()); now = now.AddMinutes(1);
        Assert.False(t.Record()); Assert.False(t.LockedOut);   // first one expired
        now = now.AddMinutes(1);
        Assert.True(t.Record());
        Assert.True(t.LockedOut);
        t.Reset();
        Assert.False(t.LockedOut);
    }
}

public class TelemetryHubTests
{
    sealed class FakeSource : ITelemetrySource
    {
        public int Samples;
        public double Value = 10;
        public bool Throw;
        public string Name => "fake";
        public IReadOnlyCollection<string> Channels { get; } = new[] { "cpu.total", "cpu.temp" };
        public TimeSpan Interval => TimeSpan.FromSeconds(1);
        public IEnumerable<Reading> Sample()
        {
            Samples++;
            if (Throw) throw new InvalidOperationException("sensor gone");
            return new[] { new Reading("cpu.total", Value), new Reading("cpu.temp", null) };
        }
    }

    static (TelemetryHub, FakeSource, List<(int, Reading)>, Action<double>) Make()
    {
        var now = new DateTime(2026, 1, 1);
        var hub = new TelemetryHub(() => now);
        var src = new FakeSource();
        hub.AddSource(src);
        var got = new List<(int, Reading)>();
        hub.Publish = (m, r) => got.Add((m, r));
        return (hub, src, got, secs => now = now.AddSeconds(secs));
    }

    [Fact]
    public void Does_not_poll_without_a_visible_subscriber()
    {
        var (hub, src, _, _) = Make();
        hub.Subscribe(0, new[] { "cpu.total" });
        hub.Tick();
        Assert.Equal(0, src.Samples);
        Assert.False(hub.HasWork);
        hub.SetVisible(0, true);
        Assert.True(hub.HasWork);
        hub.Tick();
        Assert.Equal(1, src.Samples);
    }

    [Fact]
    public void Publishes_only_changes_and_respects_interval()
    {
        var (hub, src, got, advance) = Make();
        hub.Subscribe(0, new[] { "cpu.total" });
        hub.SetVisible(0, true);
        hub.Tick();                      // first value
        hub.Tick();                      // not due
        advance(1.1); hub.Tick();        // due, same value -> nothing
        src.Value = 50; advance(1.1); hub.Tick();
        Assert.Equal(3, src.Samples);
        Assert.Equal(new double?[] { 10, 50 }, got.Where(g => g.Item2.Channel == "cpu.total").Select(g => g.Item2.Value));
        Assert.DoesNotContain(got, g => g.Item2.Channel == "cpu.temp"); // not subscribed
    }

    [Fact]
    public void Unknown_channel_is_reported_unavailable_immediately()
    {
        var (hub, _, got, _) = Make();
        hub.Subscribe(1, new[] { "fan.speed" });
        Assert.Contains(got, g => g.Item1 == 1 && g.Item2.Channel == "fan.speed" && g.Item2.Value == null);
    }

    [Fact]
    public void Failing_source_reports_unavailable_without_throwing()
    {
        var (hub, src, got, _) = Make();
        src.Throw = true;
        hub.Subscribe(0, new[] { "cpu.total" });
        hub.SetVisible(0, true);
        hub.Tick();
        Assert.Contains(got, g => g.Item2.Channel == "cpu.total" && g.Item2.Value == null);
    }

    [Fact]
    public void Becoming_visible_resends_last_values()
    {
        var (hub, _, got, _) = Make();
        hub.Subscribe(0, new[] { "cpu.total" });
        hub.Subscribe(1, new[] { "cpu.total" });
        hub.SetVisible(0, true);
        hub.Tick();
        got.Clear();
        hub.SetVisible(1, true);
        Assert.Equal(new[] { (1, new Reading("cpu.total", 10)) }, got);
    }
}
