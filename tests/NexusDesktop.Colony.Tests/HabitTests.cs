using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.Persistence;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Tests;

/// <summary>What ants do when nothing needs doing. It goes by the clock, so the slower life goes, the more it matters.</summary>
public class HabitTests
{
    static ColonySim Headquarters(ulong seed, float pace, int soldiers = 6)
    {
        var s = new ColonySim(seed) { Refused = (c, why) => throw new InvalidOperationException($"{c}: {why}") };
        foreach (var c in Terrarium.Headquarters(seed)) s.Enqueue(c);
        s.Enqueue(new AddAnts(1, 122.5f, 156.5f, Caste.Worker, 80));
        s.Enqueue(new AddAnts(1, 122.5f, 156.5f, Caste.Soldier, soldiers));
        s.Enqueue(new AddFood(1, 90.5f, 80.5f, FoodKind.Sugar, 60));
        s.Enqueue(new AddFood(1, 160.5f, 80.5f, FoodKind.Protein, 60));
        s.Enqueue(new SetNature(1, Nature.Default));
        s.Enqueue(new SetPace(pace));
        s.Step();
        return s;
    }

    static Dictionary<Behaviour, int> Watch(ColonySim s, int samples, int every, Caste caste = Caste.Worker)
    {
        var n = Enum.GetValues<Behaviour>().ToDictionary(b => b, _ => 0);
        for (int i = 0; i < samples; i++) { s.Run(every); foreach (var a in s.Ants) if (a.Caste == caste) n[a.Behaviour]++; }
        return n;
    }

    [Fact]
    public void At_normal_speed_there_is_more_going_on_than_looking_for_food()
    {
        var s = Headquarters(1, 20);
        s.Run(36_000);                                                    // ten hours of life, for some brood
        s.Enqueue(new SetPace(1));
        s.Run(12_000);
        var n = Watch(s, 1_500, 40);
        double busy = n.Sum(x => x.Value) - n[Behaviour.Rest], all = n.Sum(x => x.Value);
        Assert.InRange(busy / all, 0.1, 0.4);
        Assert.True((n[Behaviour.Forage] + n[Behaviour.FollowTrail]) / busy < 0.75, $"{n[Behaviour.Forage] / busy:P0} of what they do is looking for food");
        foreach (var b in new[] { Behaviour.Groom, Behaviour.CheckBrood, Behaviour.ShareFood }) Assert.True(n[b] > 20, $"{b}: {n[b]}");
    }

    [Fact]
    public void Ants_keep_each_other_clean()
    {
        var s = Headquarters(2, 1);
        s.Run(40_000);
        float dust = 0; int resting = 0;
        foreach (var a in s.Ants) if (a.Behaviour == Behaviour.Rest) { dust += a.Dust; resting++; }
        Assert.InRange(dust / resting, 0.02f, 0.35f);
        // nobody cleans its own back
        var journal = new Journal();
        s.Journal = journal;
        s.Run(6_000);
        var reasons = s.Ants.ToArray().SelectMany(a => journal.Of(a.Id)).Select(e => e.Thought.Reason).ToHashSet();
        Assert.Contains(Reason.CleansItself, reasons);
        Assert.Contains(Reason.CleansNestmate, reasons);
    }

    [Fact]
    public void Passing_on_food_makes_none_and_ends_with_both_fed()
    {
        var s = Headquarters(3, 0);
        s.Run(2_000);
        double before = s.Ants.ToArray().Sum(a => (double)a.Energy);
        float spread = s.Ants.ToArray().Where(a => a.Caste == Caste.Worker).Max(a => a.Energy) - s.Ants.ToArray().Where(a => a.Caste == Caste.Worker).Min(a => a.Energy);
        s.Run(40_000);
        var ants = s.Ants.ToArray();
        // at pace 0 nobody uses anything up, and nobody is hungry enough to eat
        Assert.Equal(before, ants.Sum(a => (double)a.Energy), 2);
        Assert.True(ants.Where(a => a.Caste == Caste.Worker).Max(a => a.Energy) - ants.Where(a => a.Caste == Caste.Worker).Min(a => a.Energy) <= spread);
    }

    [Fact]
    public void Somebody_stands_guard_where_the_nest_opens()
    {
        var s = Headquarters(4, 1, soldiers: 12);
        s.Run(20_000);
        int guards = 0, there = 0;
        for (int i = 0; i < 300; i++)
        {
            s.Run(100);
            foreach (var a in s.Ants)
            {
                if (a.Behaviour != Behaviour.Guard) continue;
                guards++;
                if (MathF.Abs(a.X - 122.5f) < 12 && a.Y < 112) there++;
            }
        }
        Assert.True(guards > 100, $"{guards}");
        Assert.True(there > guards / 2, $"{there} of {guards} at the opening");
    }

    [Fact]
    public void Brood_that_is_looked_after_grows_faster()
    {
        var s = Headquarters(5, 10);
        s.Run(20_000);
        int seen = 0, cared = 0;
        var fast = new List<double>(); var slow = new List<double>();
        for (int i = 0; i < 400; i++)
        {
            var before = s.Brood.ToArray().Where(b => b.Stage == Stage.Egg).ToDictionary(b => b.Id);
            s.Run(20);
            foreach (var b in s.Brood)
            {
                seen++;
                if (b.Care > 0.3f) cared++;
                Assert.InRange(b.Care, 0f, 1f);
                if (!before.TryGetValue(b.Id, out var was) || b.Grown <= was.Grown) continue;
                if (was.Care > 0.55f) fast.Add(b.Grown - was.Grown); else if (was.Care == 0 && b.Care == 0) slow.Add(b.Grown - was.Grown);
            }
        }
        Assert.True(cared > seen / 10, $"{cared} of {seen}");
        Assert.True(fast.Count > 10 && slow.Count > 10, $"{fast.Count} {slow.Count}");
        Assert.InRange(slow.Average() / fast.Average(), 0.75, 0.85);
    }

    [Fact]
    public void Nature_gives_insects_although_nobody_wants_the_nectar()
    {
        var s = new ColonySim(1);
        foreach (var c in Terrarium.Headquarters(1)) s.Enqueue(c);
        s.Enqueue(new AddFood(1, 90.5f, 80.5f, FoodKind.Sugar, 200));
        s.Enqueue(new SetNature(1, Nature.Default));
        s.Enqueue(new SetPace(20));
        s.Run(3 * 3_600);
        Assert.Equal(200, s.Food.Where(f => f.Kind == FoodKind.Sugar).Sum(f => f.Loads));
        Assert.True(s.Food.Where(f => f.Kind == FoodKind.Protein).Sum(f => f.Loads) >= 3);
    }
}
