using NexusDesktop.Colony.Needs;

namespace NexusDesktop.Colony.Tests;

public class NeedsAndRngTests
{
    [Fact]
    public void Every_need_has_a_cue_that_reaches_a_network_input() => Assert.Empty(ColonyNeeds.Check(ColonyNeeds.All));

    [Fact]
    public void The_check_notices_a_missing_need_and_a_cue_without_an_input()
    {
        Assert.Contains("WasteBuildUp: listed 0 times", ColonyNeeds.Check(ColonyNeeds.All.Where(e => e.Need != ColonyNeed.WasteBuildUp).ToList()));
        var deaf = ColonyNeeds.All.Select(e => e.Need == ColonyNeed.NestTooSmall ? e with { Inputs = new AntInput[0] } : e).ToList();
        Assert.Contains("NestTooSmall: the cue reaches no network input", ColonyNeeds.Check(deaf));
    }

    [Fact]
    public void The_random_numbers_never_change_between_versions()
    {
        // saved colonies depend on this exact sequence: if this fails, the generator was changed
        var r = Rng.For(42, 1);
        Assert.Equal(new uint[] { 2078521421, 3735703511, 1580462064, 3820955618 }, new[] { r.NextUInt(), r.NextUInt(), r.NextUInt(), r.NextUInt() });
    }

    [Fact]
    public void Neighbouring_ants_draw_unrelated_even_numbers()
    {
        double sum = 0, together = 0;
        const int n = 20_000;
        for (int i = 0; i < n; i++)
        {
            Rng a = Rng.For(1, i), b = Rng.For(1, i + 1);
            float x = a.NextFloat(), y = b.NextFloat();
            Assert.InRange(x, 0f, 0.9999999f);
            sum += x; together += (x - 0.5) * (y - 0.5);
        }
        Assert.InRange(sum / n, 0.49, 0.51);
        Assert.InRange(together / n * 12, -0.03, 0.03);                   // correlation
    }

    [Fact]
    public void A_restored_generator_continues_where_it_was()
    {
        var a = Rng.For(9, 9);
        a.NextUInt();
        var (state, increment) = a.State;
        var b = Rng.Restore(state, increment);
        for (int i = 0; i < 100; i++) Assert.Equal(a.NextUInt(), b.NextUInt());
    }
}
