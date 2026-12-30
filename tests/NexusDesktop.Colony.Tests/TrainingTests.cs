using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.Training;

namespace NexusDesktop.Colony.Tests;

public class TrainingTests
{
    static readonly TrialResult Good = new(1, 200, 0.92, 0.85, 0.75, 0.2, 0.1, 0.5, 0.4, 2);
    static readonly TrialPlan Tiny = new(4, 1, 1, 1, 1, 2);

    static CancellationToken Stop => TestContext.Current.CancellationToken;

    static Candidate Of(long id, params TrialResult[] runs)
    {
        var c = new Candidate(id, Temperament.Default);
        foreach (var r in runs) c.Add(r);
        return c;
    }

    [Fact]
    public void No_colony_that_dies_out_beats_one_that_lives()
    {
        var poor = new TrialResult(1, 30, 0.5, 0.2, 0.2, 0.02, 0, 0, 0, 0);
        var grand = Good with { Survived = 0.99, Ants = 900 };
        Assert.True(Score.Of(poor) > Score.Of(grand));
        Assert.True(Score.Of(grand) > Score.Of(grand with { Survived = 0.3 }));
    }

    [Fact]
    public void Bustle_counts_only_up_to_a_point_and_the_size_of_the_nest_not_at_all()
    {
        Assert.Equal(Score.Of(Good), Score.Of(Good with { Busy = 0.34 }));
        Assert.True(Score.Of(Good with { Busy = 0.6 }) < Score.Of(Good));
        Assert.True(Score.Of(Good with { Busy = 0.05 }) < Score.Of(Good));
        Assert.Equal(Score.Of(Good), Score.Of(Good with { Dug = 50 }));
        Assert.InRange(Score.Of(Good), 0, 1);
    }

    [Fact]
    public void Each_kind_has_its_own_best_colony()
    {
        var a = new Archive();
        var weakButOther = Of(2, Good with { Outside = 0.3, Ants = 40 });
        Assert.True(a.Offer(Of(1, Good)));
        Assert.True(a.Offer(weakButOther));
        Assert.False(a.Offer(Of(3, Good with { Ants = 100 })));
        Assert.True(a.Offer(Of(4, Good with { Ants = 400 })));
        Assert.False(a.Offer(Of(5, Good with { Ants = 900, Survived = 0.9 })));
        Assert.Equal([4L, 2L], a.All.Select(c => c.Id));
        Assert.Equal(4, a.Best.Id);
    }

    [Fact]
    public void A_lucky_first_trial_is_not_trusted()
    {
        var a = new Archive();
        a.Offer(Of(1, Enumerable.Repeat(Good, 9).ToArray()));
        Assert.False(a.Wants(Of(2, Good with { Ants = 205 })));
        Assert.True(a.Wants(Of(3, Enumerable.Repeat(Good with { Ants = 205 }, 9).ToArray())));
        // and one that dies out even once in many lives is not kept at all
        Assert.False(a.Wants(Of(4, [.. Enumerable.Repeat(Good with { Ants = 900 }, 9), Good with { Survived = 0.9 }])));
    }

    [Fact]
    public void Colonies_that_do_worse_when_tried_again_make_room()
    {
        var a = new Archive();
        var one = Of(1, Good with { Ants = 400 });
        a.Offer(one);
        one.Add(Good with { Survived = 0.5 });
        a.Sort();
        Assert.Equal(0, a.Count);
    }

    [Fact]
    public void Mutants_are_always_possible_colonies()
    {
        var by = new Random(1);
        var t = Temperament.Default;
        for (int i = 0; i < 3_000; i++)
        {
            t = Breeding.Mutant(t, by, 3);
            for (int k = 0; k < Temperament.Count; k++) Assert.True(Temperament.IsValid((Trait)k, t[(Trait)k]));
        }
        var child = Breeding.Child(t, Temperament.Default, by);
        for (int k = 0; k < Temperament.Count; k++) Assert.Contains(child[(Trait)k], new[] { t[(Trait)k], Temperament.Default[(Trait)k] });
    }

    [Fact]
    public void The_same_trial_gives_the_same_result()
    {
        var t = Temperament.Default.With(Trait.Scouting, 2);
        var one = Trial.Run(t, 7, Tiny, Stop);
        Assert.Equal(one, Trial.Run(t, 7, Tiny, Stop));
        Assert.NotEqual(one, Trial.Run(t, 8, Tiny, Stop));
        Assert.Equal(1, one.Survived);
        Assert.InRange(one.Busy, 0.01, 0.9);
        Assert.InRange(one.Outside, 0.001, 0.9);
    }

    [Fact]
    public void A_training_goes_on_where_it_ended_whatever_the_number_of_threads()
    {
        string file = Path.GetTempFileName();
        try
        {
            var plan = Tiny;
            var through = new Progress { Seed = 5 };
            var trainer = new Trainer(through, 4, 1, plan);
            trainer.Next(Stop); trainer.Next(Stop);

            var first = new Progress { Seed = 5 };
            new Trainer(first, 4, 4, plan).Next(Stop);
            first.Save(file);
            var second = Progress.Load(file);
            new Trainer(second, 4, 3, plan).Next(Stop);

            Assert.Equal(through.Trials, second.Trials);
            Assert.Equal(through.Normal.Runs, second.Normal.Runs);
            Assert.Equal(through.Archive.All.Select(c => (c.Id, c.Kind, c.Score)), second.Archive.All.Select(c => (c.Id, c.Kind, c.Score)));
            foreach (var (a, b) in through.Archive.All.Zip(second.Archive.All)) foreach (var t in Enum.GetValues<Trait>()) Assert.Equal(a.Temperament[t], b.Temperament[t]);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Stopped_in_the_middle_nothing_has_changed()
    {
        var p = new Progress { Seed = 5 };
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => new Trainer(p, 4, 2, Tiny).Next(stop.Token));
        Assert.Equal((0, 1L, 0L, 0, 0), (p.Generation, p.NextId, p.Trials, p.Archive.Count, p.Normal.Runs.Count));
    }
}
