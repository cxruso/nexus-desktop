using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.Persistence;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Tests;

/// <summary>The dead are taken out of the nest, and brood to where it belongs.</summary>
public class TidyingTests
{
    static ColonySim Headquarters(ulong seed, float pace = 20)
    {
        var s = new ColonySim(seed) { Refused = (c, why) => throw new InvalidOperationException($"{c}: {why}") };
        foreach (var c in Terrarium.Headquarters(seed)) s.Enqueue(c);
        s.Enqueue(new AddAnts(1, 122.5f, 156.5f, Caste.Worker, 60));
        s.Enqueue(new AddFood(1, 90.5f, 80.5f, FoodKind.Sugar, 60));
        s.Enqueue(new AddFood(1, 160.5f, 80.5f, FoodKind.Protein, 60));
        s.Enqueue(new SetNature(1, Nature.Default));
        s.Enqueue(new SetPace(pace));
        s.Step();
        return s;
    }

    static void RunHours(ColonySim s, double hours) => s.Run((long)(hours * 3600 / s.Pace * ColonyClock.TicksPerSecond));
    static bool InNest(ColonySim s, float x, float y) => s.Enclosures[0].MaterialAt((int)x, (int)y) == Material.Dug;
    static float QueenScent(ColonySim s, float x, float y) { float v = s.Enclosures[0].Read(FieldId.BroodQueen, x, y); return v / (v + 1); }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void The_dead_are_carried_out_and_not_to_the_water(int seed)
    {
        var s = Headquarters((ulong)seed);
        RunHours(s, 12);
        int looked = 0, inNest = 0, outside = 0, byWater = 0;
        for (int i = 0; i < 120; i++)
        {
            RunHours(s, 0.2);
            looked++;
            foreach (var c in s.Corpses)
            {
                if (c.CarriedBy != 0) continue;
                if (InNest(s, c.X, c.Y)) inNest++; else outside++;
                if (MathF.Abs(c.X - s.Dishes[0].X) < 6) byWater++;
            }
        }
        Assert.True(outside > 5 * inNest, $"{inNest} in the nest, {outside} outside");
        Assert.True(inNest < 2 * looked, $"{inNest} in {looked} looks");
        Assert.True(byWater * 10 < outside, $"{byWater} of {outside} by the water");
    }

    [Fact]
    public void Pupae_are_brought_away_from_the_queen_and_eggs_and_larvae_are_kept_with_her()
    {
        var s = Headquarters(2);
        RunHours(s, 12);
        int quiet = 0, crowded = 0, kept = 0, astray = 0;
        for (int i = 0; i < 100; i++)
        {
            RunHours(s, 0.25);
            foreach (var b in s.Brood)
            {
                if (b.CarriedBy != 0) continue;
                bool near = QueenScent(s, b.X, b.Y) > 0.3f;
                if (b.Stage == Stage.Pupa) { if (near) crowded++; else quiet++; } else if (near) kept++; else astray++;
            }
        }
        Assert.True(quiet > 3 * crowded && quiet > 50, $"{quiet} quiet, {crowded} by the queen");
        Assert.True(kept > 20 * astray, $"{kept} kept, {astray} astray");
    }

    [Fact]
    public void Carried_and_carrier_always_belong_together()
    {
        var s = Headquarters(3);
        bool dead = false, brood = false;
        for (int i = 0; i < 30_000; i++)
        {
            s.Run(3);
            var carriers = s.Ants.ToArray().Where(a => a.Carries is Load.Corpse or Load.Brood).ToDictionary(a => a.Id);
            var held = new HashSet<long>();
            foreach (var c in s.Corpses) if (c.CarriedBy != 0) { dead = true; Check(c.CarriedBy, -c.AntId, Load.Corpse, c.X, c.Y); }
            foreach (var b in s.Brood) if (b.CarriedBy != 0) { brood = true; Check(b.CarriedBy, b.Id, Load.Brood, b.X, b.Y); }

            void Check(long by, long what, Load load, float x, float y)
            {
                Assert.True(held.Add(by), "one ant with two");
                Assert.True(carriers.TryGetValue(by, out var a) && a.Fetches == what && a.Carries == load && a.X == x && a.Y == y);
            }
        }
        Assert.True(dead && brood);
        var t = s.Tally;
        Assert.Equal(t.EggsLaid, s.Brood.Length + t.Born + t.BroodLost);
    }

    [Fact]
    public void Carriers_are_not_on_their_way_for_ever()
    {
        var s = Headquarters(5);
        var since = new Dictionary<long, long>();
        long longest = 0;
        for (int i = 0; i < 20_000; i++)
        {
            s.Run(4);
            foreach (var a in s.Ants)
                if (a.Carries is not (Load.Corpse or Load.Brood)) since.Remove(a.Id);
                else { since.TryAdd(a.Id, s.Tick); longest = Math.Max(longest, s.Tick - since[a.Id]); }
        }
        Assert.InRange(longest, 100, 300 * ColonyClock.TicksPerSecond);
    }

    [Fact]
    public void A_colony_in_the_middle_of_it_is_saved_and_goes_on_the_same()
    {
        var s = Headquarters(6);
        RunHours(s, 12);
        bool Busy(Load l) => s.Ants.ToArray().Any(a => a.Carries == l);
        for (int i = 0; i < 20_000 && !(Busy(Load.Corpse) && Busy(Load.Brood)); i++) s.Run(10);
        Assert.True(Busy(Load.Corpse) && Busy(Load.Brood));
        var m = new MemoryStream();
        ColonyFormat.Write(s, m);
        var again = ColonyFormat.Read(new MemoryStream(m.ToArray()));
        Assert.Equal(Scene.Print(s), Scene.Print(again));
        s.Run(3_000); again.Run(3_000);
        Assert.Equal(Scene.Print(s), Scene.Print(again));
    }

    [Fact]
    public void Brood_does_not_grow_where_it_smells_of_the_dead()
    {
        var s = Headquarters(2);
        RunHours(s, 6);
        var e = s.Enclosures[0];
        for (int i = 0; i < 100; i++)
        {
            foreach (var b in s.Brood) e.TopUp(FieldId.Waste, b.X, b.Y, 50);
            s.Run(20);
        }
        var before = s.Brood.ToArray().ToDictionary(b => b.Id, b => (b.Stage, b.Grown));
        Assert.NotEmpty(before);
        for (int i = 0; i < 10; i++)
        {
            foreach (var b in s.Brood) e.TopUp(FieldId.Waste, b.X, b.Y, 50);
            s.Run(20);
        }
        foreach (var b in s.Brood) if (before.TryGetValue(b.Id, out var was)) Assert.Equal(was, (b.Stage, b.Grown));
    }
}
