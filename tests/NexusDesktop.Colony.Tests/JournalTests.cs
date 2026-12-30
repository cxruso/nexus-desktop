using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Tests;

public class JournalTests
{
    static ColonySim Colony(Journal? journal)
    {
        var s = new ColonySim(1) { Journal = journal };
        foreach (var c in Terrarium.Headquarters(1)) s.Enqueue(c);
        s.Enqueue(new AddAnts(1, 122.5f, 156.5f, Caste.Worker, 100));
        s.Enqueue(new AddAnts(1, 150.5f, 138.5f, Caste.Major, 10));
        s.Enqueue(new AddAnts(1, 122.5f, 110.5f, Caste.Soldier, 5));
        s.Enqueue(new AddFood(1, 58.5f, 80.5f, FoodKind.Sugar, 25));
        return s;
    }

    [Fact]
    public void Watching_changes_nothing()
    {
        ColonySim with = Colony(new Journal()), without = Colony(null);
        with.Run(8_000); without.Run(8_000);
        Assert.Equal(Scene.Print(without), Scene.Print(with));
    }

    [Fact]
    public void Every_reason_can_be_said_in_words()
    {
        foreach (var reason in Enum.GetValues<Reason>())
            foreach (var cue in Enum.GetValues<Cue>())
                foreach (var v in new[] { 0f, 0.001f, 0.5f, 1f, 200f })
                {
                    var (what, why) = new Thought(reason, cue, v, v).Explain();
                    Assert.NotEqual(reason.ToString(), what);             // forgotten in Explain
                    Assert.False(string.IsNullOrWhiteSpace(what));
                    Assert.False((what + why).Contains("NaN") || (what + why).Contains("∞"));
                }
    }

    [Fact]
    public void What_it_says_is_what_the_ant_does()
    {
        var s = Colony(new Journal());
        for (int t = 0; t < 12_000; t++)
        {
            s.Step();
            foreach (var a in s.Ants)
            {
                if (s.Tick <= ColonyClock.DecisionEvery) continue;        // each has decided once
                var r = a.Thought.Reason;
                Assert.NotEqual(Reason.None, r);
                if (r is Reason.CarriesHome or Reason.LooksForPile) Assert.NotEqual(Load.None, a.Carries);
                if (r is Reason.Rests or Reason.HeadsHome) Assert.Equal(a.Behaviour, Behaviour.Rest);
                if (r == Reason.FollowsTrail) Assert.Equal(a.Behaviour, Behaviour.FollowTrail);
                if (r == Reason.Scouts) Assert.True(a.Scouts);
                if (r is Reason.QueenStays or Reason.QueenShifts) Assert.Equal(a.Caste, Caste.Queen);
            }
        }
    }

    [Fact]
    public void The_journal_tells_a_trip_from_beginning_to_end()
    {
        var journal = new Journal(1_000);
        var s = Colony(journal);
        s.Run(16_000);
        var stories = s.Ants.ToArray().Select(a => string.Join(" ", journal.Of(a.Id).Select(e => e.Thought.Reason))).ToList();
        Assert.True(stories.Any(x => x.Contains("PicksUpTrail FollowsTrail GoesToFood CutsFood CarriesHome LooksForPile StoresAndGoesBack FollowsTrail")));
        Assert.True(stories.Any(x => x.Contains("TrailEnds SearchesAround FindsNothing HeadsHome")));
        Assert.True(stories.Any(x => x.Contains("SetsOutToScout LeavesNest")));
    }

    [Fact]
    public void It_keeps_the_last_ones_in_order_and_leaves_out_blips()
    {
        var journal = new Journal();
        var s = Colony(journal);
        s.Run(20_000);
        foreach (var a in s.Ants)
        {
            var l = journal.Of(a.Id);
            Assert.InRange(l.Count, 1, 40);
            for (int i = 1; i < l.Count; i++)
            {
                Assert.True(l[i].Tick > l[i - 1].Tick);
                Assert.True((l[i].Thought.Reason, l[i].Thought.Cue) != (l[i - 1].Thought.Reason, l[i - 1].Thought.Cue));
            }
        }
        Assert.Empty(journal.Of(999));

        var few = new Journal();
        Ant sleeper = new() { Id = 1 };
        void At(long tick, Reason r) { sleeper.Thought = new(r); few.Note(sleeper, tick); }
        At(0, Reason.Rests); At(500, Reason.HeadsHome); At(510, Reason.Rests); At(900, Reason.HeadsHome); At(1_000, Reason.Rests);
        Assert.Equal(new long[] { 0, 900, 1_000 }, few.Of(1).Select(e => e.Tick));
    }
}
