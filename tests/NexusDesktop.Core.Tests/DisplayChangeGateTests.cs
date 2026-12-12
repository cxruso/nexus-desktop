using NexusDesktop.Core.Lifecycle;
using Xunit;

namespace NexusDesktop.Core.Tests;

public class DisplayChangeGateTests
{
    const string Two = "DISPLAY1 0,0 1920x1080 96dpi primary; DISPLAY2 1920,-476 1920x1080 96dpi";
    const string One = "DISPLAY1 0,0 1920x1080 96dpi primary";
    const string Scaled = "DISPLAY1 0,0 1920x1080 120dpi primary; DISPLAY2 1920,-476 1920x1080 96dpi";

    [Fact]
    public void The_first_change_rebuilds()
        => Assert.True(new DisplayChangeGate().ShouldRebuild(Two, 0));

    [Fact]
    public void A_repeat_notice_with_the_same_screens_soon_after_is_skipped()
    {
        var g = new DisplayChangeGate();
        Assert.True(g.ShouldRebuild(Two, 10_000));
        Assert.False(g.ShouldRebuild(Two, 13_000));     // the second notice of a wake, 3 s later
        Assert.Equal(3.0, g.SecondsSinceRebuild(13_000));
    }

    [Fact]
    public void A_real_change_always_rebuilds()
    {
        var g = new DisplayChangeGate();
        Assert.True(g.ShouldRebuild(Two, 0));
        Assert.True(g.ShouldRebuild(One, 2_000));       // second monitor gone
        Assert.True(g.ShouldRebuild(Two, 4_000));       // and back
        Assert.True(g.ShouldRebuild(Scaled, 6_000));    // scale change only
    }

    [Fact]
    public void The_same_screens_later_than_the_window_rebuild_again()
    {
        var g = new DisplayChangeGate();
        Assert.True(g.ShouldRebuild(Two, 0));
        Assert.False(g.ShouldRebuild(Two, DisplayChangeGate.RepeatWindowMs));
        Assert.True(g.ShouldRebuild(Two, DisplayChangeGate.RepeatWindowMs + 1));
    }
}
