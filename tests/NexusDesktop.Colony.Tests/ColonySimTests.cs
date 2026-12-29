using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Tests;

public class ColonySimTests
{
    [Fact]
    public void The_same_seed_gives_the_same_colony_and_another_seed_another()
    {
        ColonySim a = Scene.New(), b = Scene.New(), c = Scene.New(seed: 8);
        a.Run(2_000); b.Run(2_000); c.Run(2_000);
        Assert.Equal(Scene.Print(a), Scene.Print(b));
        Assert.NotEqual(Scene.Print(a), Scene.Print(c));
    }

    [Fact]
    public void Replaying_the_commands_gives_the_same_colony()
    {
        var a = Scene.New();
        a.Run(333);
        a.Enqueue(new SetClimate(1, new Climate(18, 0.3f, 1)));
        a.Enqueue(new SetMaterial(1, 5, 5, 20, 20, Material.Stone));
        a.Run(1);
        a.Enqueue(new AddAnts(2, 5.5f, 5.5f, Caste.Major, 10));
        a.Run(700);

        var b = new ColonySim(a.Seed);
        ColonySim.Replay(b, a.Log, a.Tick);
        Assert.Equal(a.Tick, b.Tick);
        Assert.Equal(Scene.Print(a), Scene.Print(b));
        Assert.Throws<ArgumentException>(() => ColonySim.Replay(b, a.Log, a.Tick + 1));    // already past them
    }

    [Fact]
    public void An_ant_elsewhere_does_not_change_what_the_others_do()
    {
        ColonySim a = Scene.New(), b = Scene.New();
        b.Enqueue(new AddAnts(2, 20.5f, 20.5f, Caste.Worker, 1));
        a.Run(500); b.Run(500);
        Assert.Equal(a.Ants.Length + 1, b.Ants.Length);
        for (int i = 0; i < a.Ants.Length; i++) if (a.Ants[i].Enclosure == 1) Assert.Equal((a.Ants[i].X, a.Ants[i].Y), (b.Ants[i].X, b.Ants[i].Y));
    }

    [Fact]
    public void Ants_move_and_never_end_up_in_a_wall()
    {
        var s = Scene.New(ants: 200);
        s.Run(1);
        var (x, y) = (s.Ants[0].X, s.Ants[0].Y);
        for (int i = 0; i < 3_000; i++)
        {
            s.Step();
            foreach (var a in s.Ants) Assert.True(s.FindEnclosure(a.Enclosure)!.IsOpen(a.X, a.Y));
        }
        Assert.NotEqual((x, y), (s.Ants[0].X, s.Ants[0].Y));
    }

    [Fact]
    public void Every_ant_decides_five_times_a_second_and_they_take_turns()
    {
        for (long id = 1; id <= 8; id++)
            Assert.Equal(5, Enumerable.Range(0, ColonyClock.TicksPerSecond).Count(t => ColonyClock.Decides(id, t)));
        for (long t = 0; t < 4; t++) Assert.Equal(2, Enumerable.Range(1, 8).Count(id => ColonyClock.Decides(id, t)));
    }

    [Fact]
    public void Commands_wait_for_the_next_tick()
    {
        var s = new ColonySim(1);
        s.Enqueue(new AddEnclosure(20, 20, Climate.Default));
        Assert.Empty(s.Enclosures);
        s.Step();
        Assert.Single(s.Enclosures);
        Assert.Equal(new LoggedCommand(0, new AddEnclosure(20, 20, Climate.Default)), s.Log[0]);
    }

    [Fact]
    public void Filling_leaves_ants_and_food_a_place_to_stand()
    {
        var s = new ColonySim(1);
        s.Enqueue(new AddEnclosure(20, 20, Climate.Default));
        s.Enqueue(new AddFood(1, 3.5f, 3.5f, FoodKind.Sugar, 5));
        s.Enqueue(new AddAnts(1, 9.5f, 9.5f, Caste.Worker, 3));
        s.Enqueue(new SetMaterial(1, int.MinValue, 0, int.MaxValue, int.MaxValue, Material.Soil));   // ends left of the grid
        s.Enqueue(new SetMaterial(1, -5, -5, int.MaxValue, int.MaxValue, Material.Soil));
        s.Step();
        var e = s.Enclosures[0];
        Assert.Equal(2, e.Materials.ToArray().Count(m => m == Material.Open));
        Assert.Equal(Material.Open, e.MaterialAt(3, 3));
        Assert.Equal(Material.Glass, e.MaterialAt(0, 0));
        s.Run(400);
        foreach (var a in s.Ants) Assert.Equal((9, 9), ((int)a.X, (int)a.Y));
    }

    [Fact]
    public void Impossible_commands_are_refused_and_change_nothing()
    {
        var s = Scene.New();
        s.Step();
        var refused = new List<string>();
        s.Refused = (_, why) => refused.Add(why);
        var bad = new ColonyCommand[]
        {
            new AddEnclosure(2, 20, Climate.Default),
            new AddEnclosure(20, 5000, Climate.Default),
            new AddEnclosure(20, 20, new Climate(float.NaN, 0.5f, 0.5f)),
            new SetClimate(9, Climate.Default),
            new SetClimate(1, new Climate(20, 2, 0.5f)),
            new SetMaterial(1, 5, 5, 0, 3, Material.Soil),
            new SetMaterial(1, 5, 5, 3, 3, Material.Glass),
            new AddFood(1, 5.5f, 50.5f, FoodKind.Sugar, 5),               // in the soil
            new AddFood(1, float.NaN, 5, FoodKind.Sugar, 5),
            new AddFood(1, 5.5f, 5.5f, FoodKind.Sugar, 0),
            new AddFood(1, 5.5f, 5.5f, (FoodKind)9, 5),
            new AddAnts(1, 5.5f, 5.5f, Caste.Worker, ColonySim.MaxAnts),
            new AddAnts(1, 5.5f, 5.5f, (Caste)9, 1),
            new AddAnts(7, 5.5f, 5.5f, Caste.Worker, 1),
        };
        foreach (var c in bad) s.Enqueue(c);
        s.Step();
        Assert.Equal(bad.Length, refused.Count);

        var same = Scene.New();
        same.Run(2);
        Assert.Equal(Scene.Print(same), Scene.Print(s));
    }

    [Fact]
    public void All_enclosures_together_stay_within_what_can_be_saved()
    {
        var s = new ColonySim(1);
        int refused = 0;
        s.Refused = (_, _) => refused++;
        for (int i = 0; i < 5; i++) s.Enqueue(new AddEnclosure(1024, 1024, Climate.Default));
        s.Step();
        Assert.Equal(4, s.Enclosures.Count);
        Assert.Equal(1, refused);
    }
}
