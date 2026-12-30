using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.Persistence;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Tests;

public class WaterTests
{
    static ColonySim Headquarters(ulong seed, float pace, int workers = 60, bool dish = true)
    {
        var s = new ColonySim(seed) { Refused = (c, why) => throw new InvalidOperationException($"{c}: {why}") };
        foreach (var c in Terrarium.Headquarters(seed)) if (dish || c is not AddDish) s.Enqueue(c);
        s.Enqueue(new AddAnts(1, 122.5f, 156.5f, Caste.Worker, workers));
        s.Enqueue(new AddFood(1, 90.5f, 80.5f, FoodKind.Sugar, 60));
        s.Enqueue(new AddFood(1, 160.5f, 80.5f, FoodKind.Protein, 60));
        s.Enqueue(new SetNature(1, Nature.Default));
        s.Enqueue(new SetPace(pace));
        s.Step();
        return s;
    }

    static void RunHours(ColonySim s, double hours) => s.Run((long)(hours * 3600 / s.Pace * ColonyClock.TicksPerSecond));
    static Ant Queen(ColonySim s) => s.Ants.ToArray().Single(a => a.Caste == Caste.Queen);

    [Theory]
    [InlineData(1, 8)]
    [InlineData(2, 20)]
    public void The_colony_finds_the_dish_and_keeps_the_queen_and_the_larvae_from_drying_out(int seed, float pace)
    {
        var s = Headquarters((ulong)seed, pace);
        RunHours(s, 8);
        for (int i = 0; i < 24; i++)
        {
            RunHours(s, 0.5);
            Assert.True(Queen(s).Water > 0.2f, $"the queen is at {Queen(s).Water}");
            int dry = 0; foreach (var a in s.Ants) if (a.Water <= 0) dry++;
            Assert.True(dry <= s.Ants.Length / 20, $"{dry} of {s.Ants.Length} are dry");
        }
        Assert.Equal(0L, s.Tally.DiedOfThirst);
        Assert.True(s.Dishes[0].Sips < WaterDish.Full);
    }

    [Fact]
    public void Water_is_only_ever_drunk_never_made()
    {
        var s = Headquarters(3, 10);
        double Sips() => s.Dishes.Sum(d => (double)d.Sips) + s.Ants.ToArray().Sum(a => a.Sips + a.Water / Life.SipFillsAnt);
        double left = Sips();
        for (int i = 0; i < 6_000; i++)
        {
            s.Run(10);
            // the newly born bring what they were made of
            double now = Sips(), born = 2 * s.Tally.Born;
            Assert.True(now - born <= left + 0.01, $"{left} sips, then {now - born} at tick {s.Tick}");
            left = now - born;
            foreach (var a in s.Ants) Assert.Equal(a.Carries == Load.Water, a.Sips > 0);
        }
    }

    [Fact]
    public void A_dish_forgotten_for_twenty_hours_weakens_the_colony_and_a_new_one_saves_it()
    {
        var s = Headquarters(2, 20);
        RunHours(s, 16);
        s.Enqueue(new RemoveDish(1));
        RunHours(s, 20);
        Assert.Equal(0f, Queen(s).Water);
        long eggs = s.Tally.EggsLaid;
        RunHours(s, 1);
        Assert.Equal(eggs, s.Tally.EggsLaid);                             // dry, she lays none
        Assert.True(s.Tally.DiedOfThirst < 10, $"{s.Tally}");
        Assert.True(s.Ants.Length > 30);
        s.Enqueue(new AddDish(1, Terrarium.Dish + 0.5f, 90.5f));
        RunHours(s, 10);
        Assert.True(Queen(s).Water > 0.2f);
        Assert.True(s.Tally.EggsLaid > eggs);
    }

    [Fact]
    public void Without_any_water_they_die_of_thirst_in_the_end()
    {
        var journal = new Journal();
        var s = Headquarters(4, 40, dish: false);
        s.Journal = journal;
        RunHours(s, 45);
        Assert.True(s.Tally.DiedOfThirst > 0, $"{s.Tally}");
        Assert.True(Enumerable.Range(1, 400).Any(id => journal.Of(id) is { Count: > 0 } j && j[^1].Thought.Reason == Reason.DiedOfThirst));
    }

    [Fact]
    public void A_dish_can_be_filled_and_taken_away_and_stands_on_the_ground()
    {
        int refused = 0;
        var s = Headquarters(1, 20);
        s.Refused = (_, _) => refused++;
        RunHours(s, 6);
        Assert.True(s.Dishes[0].Sips < WaterDish.Full);
        var e = s.Enclosures[0];
        Assert.False(e.IsOpen(s.Dishes[0].X, s.Dishes[0].Y + 1));
        s.Enqueue(new FillDish(1));
        s.Enqueue(new FillDish(9));
        s.Enqueue(new RemoveDish(9));
        s.Enqueue(new AddDish(1, 20.5f, 180.5f));                         // in the soil
        s.Enqueue(new AddDish(7, 20.5f, 20.5f));
        s.Step();
        Assert.Equal(4, refused);
        Assert.True(s.Dishes.Count == 1 && s.Dishes[0].Sips > WaterDish.Full - 20);
        float y = s.Dishes[0].Y;
        s.Enqueue(new SetMaterial(1, Terrarium.Dish - 3, (int)y + 1, 8, 4, Material.Open));
        s.Step();
        Assert.Equal(y + 4, s.Dishes[0].Y);
        s.Enqueue(new RemoveDish(1));
        s.Step();
        Assert.Equal(0, s.Dishes.Count);
    }

    [Fact]
    public void Dishes_and_droplets_are_saved()
    {
        var s = Headquarters(5, 20);
        for (int i = 0; i < 2_000 && !s.Ants.ToArray().Any(a => a.Carries == Load.Water); i++) s.Run(100);
        Assert.True(s.Ants.ToArray().Any(a => a.Carries == Load.Water));
        var m = new MemoryStream();
        ColonyFormat.Write(s, m);
        var again = ColonyFormat.Read(new MemoryStream(m.ToArray()));
        Assert.Equal(Scene.Print(s), Scene.Print(again));
        s.Run(3_000); again.Run(3_000);
        Assert.Equal(Scene.Print(s), Scene.Print(again));
    }
}
