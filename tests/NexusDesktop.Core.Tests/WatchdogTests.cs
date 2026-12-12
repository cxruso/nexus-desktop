using NexusDesktop.Core.Bridge;
using NexusDesktop.Core.Lifecycle;
using NexusDesktop.Core.Logging;
using Xunit;

namespace NexusDesktop.Core.Tests;

public class WatchdogTests
{
    static ViewObservation Shown(bool ready = true, long load = 0, long alive = -1, bool gl = false, int streak = 0)
        => new(true, ready, load, alive, gl, streak);

    [Fact]
    public void A_page_that_never_becomes_ready_is_reloaded_after_20_s_shown()
    {
        var w = new RoomWatchdog();
        Assert.Null(w.Check(0, Shown(ready: false), 1_000));
        Assert.Null(w.Check(0, Shown(ready: false), 21_000));      // 20 s since it was first seen shown
        Assert.NotNull(w.Check(0, Shown(ready: false), 21_001));
    }

    [Fact]
    public void Time_not_shown_never_counts_and_suspended_views_are_never_judged()
    {
        var w = new RoomWatchdog();
        Assert.Null(w.Check(0, Shown(ready: false), 0));
        // suspended for a minute: not judged, and the clock restarts when shown again
        Assert.Null(w.Check(0, Shown(ready: false) with { Watched = false }, 30_000));
        Assert.Null(w.Check(0, Shown(ready: false) with { Watched = false }, 60_000));
        Assert.Null(w.Check(0, Shown(ready: false), 61_000));
        Assert.Null(w.Check(0, Shown(ready: false), 80_000));
        Assert.NotNull(w.Check(0, Shown(ready: false), 81_100));
    }

    [Fact]
    public void A_reload_restarts_the_clock_through_the_load_time()
    {
        var w = new RoomWatchdog();
        Assert.Null(w.Check(0, Shown(ready: false), 0));
        Assert.Null(w.Check(0, Shown(ready: false, load: 15_000), 30_000));   // reloaded at 15 s
        Assert.NotNull(w.Check(0, Shown(ready: false, load: 15_000), 35_100));
    }

    [Fact]
    public void A_silent_page_is_reloaded_after_30_s_without_a_heartbeat()
    {
        var w = new RoomWatchdog();
        Assert.Null(w.Check(0, Shown(alive: 5_000), 0));
        Assert.Null(w.Check(0, Shown(alive: 5_000), 35_000));
        Assert.Equal("page silent for 30 s", w.Check(0, Shown(alive: 5_000), 35_100));
        // a ready page that never sent one counts from when it was shown
        var w2 = new RoomWatchdog();
        Assert.Null(w2.Check(1, Shown(), 10_000));
        Assert.NotNull(w2.Check(1, Shown(), 40_100));
    }

    [Fact]
    public void Lost_webgl_gets_15_s_to_come_back_and_failed_frames_three_heartbeats()
    {
        var w = new RoomWatchdog();
        Assert.Null(w.Check(0, Shown(alive: 0, gl: true), 1_000));
        Assert.Null(w.Check(0, Shown(alive: 10_000, gl: false), 10_000));     // restored: the clock resets
        Assert.Null(w.Check(0, Shown(alive: 12_000, gl: true), 12_000));
        Assert.Null(w.Check(0, Shown(alive: 27_000, gl: true), 27_000));
        Assert.Equal("WebGL context lost for 15 s", w.Check(0, Shown(alive: 27_100, gl: true), 27_100));

        Assert.Null(new RoomWatchdog().Check(0, Shown(alive: 0, streak: 2), 1_000));
        Assert.NotNull(new RoomWatchdog().Check(0, Shown(alive: 0, streak: 3), 1_000));
    }

    [Fact]
    public void Log_budget_lets_a_start_up_burst_through_then_limits_and_reports_what_it_dropped()
    {
        var b = new LogBudget();
        int written = 0, dropped = 0;
        for (int i = 0; i < 250; i++) if (b.Take(1_000, out _)) written++;
        Assert.Equal(LogBudget.Burst, written);
        Assert.Equal(50, b.Dropped);
        Assert.True(b.Take(1_100, out dropped));      // 100 ms later: two lines' worth again
        Assert.Equal(50, dropped);
        Assert.True(b.Take(1_100, out dropped));
        Assert.Equal(0, dropped);
        Assert.False(b.Take(1_100, out _));
    }

    [Fact]
    public void Alive_message_needs_its_two_fields()
    {
        Assert.True(BridgeProtocol.TryParse("{\"type\":\"alive\",\"drawErrors\":2,\"glLost\":true}", out var m, out _));
        var a = Assert.IsType<AliveMessage>(m);
        Assert.Equal(2, a.DrawErrors); Assert.True(a.GlLost);
        Assert.False(BridgeProtocol.TryParse("{\"type\":\"alive\",\"drawErrors\":-1,\"glLost\":false}", out _, out _));
        Assert.False(BridgeProtocol.TryParse("{\"type\":\"alive\",\"drawErrors\":0,\"glLost\":\"no\"}", out _, out _));
        Assert.False(BridgeProtocol.TryParse("{\"type\":\"alive\"}", out _, out _));
    }
}
