using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Tests;

public class ForagingTests
{
    static ColonySim Headquarters(ulong seed, int workers)
    {
        var s = new ColonySim(seed) { Refused = (c, why) => throw new InvalidOperationException($"{c}: {why}") };
        foreach (var c in Terrarium.Headquarters(seed)) s.Enqueue(c);
        s.Enqueue(new AddAnts(1, 122.5f, 156.5f, Caste.Worker, workers));
        s.Run(1_200);
        return s;
    }

    static int Outside(ColonySim s) => s.Food.Where(f => !f.Stored).Sum(f => f.Loads);
    static int Carried(ColonySim s) { int n = 0; foreach (var a in s.Ants) if (a.Carries != Load.None) n++; return n; }
    static float Trail(ColonySim s) { float n = 0; foreach (var v in s.Enclosures[0].Field(FieldId.FoodTrail)) n = MathF.Max(n, v); return n; }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void The_colony_finds_food_brings_all_of_it_home_and_then_the_trail_fades(int seed)
    {
        var s = Headquarters((ulong)seed, 150);
        s.Enqueue(new AddFood(1, 45.5f, 80.5f, FoodKind.Sugar, 30));
        s.Enqueue(new AddFood(1, 160.5f, 80.5f, FoodKind.Protein, 30));
        s.Step();
        bool trail = false;
        for (int minute = 0; minute < 60 && s.StoredLoads < 60; minute++)
        {
            for (int i = 0; i < 60; i++) { s.Run(20); Assert.Equal(60, Outside(s) + Carried(s) + s.StoredLoads); }
            trail |= Trail(s) > 10;
        }
        Assert.Equal(60, s.StoredLoads);
        Assert.True(trail);
        Assert.InRange(s.Food.Count, 1, 8);                               // piles, not litter
        foreach (var f in s.Food) Assert.Equal(Material.Dug, s.Enclosures[0].MaterialAt((int)f.X, (int)f.Y));
        s.Run(1_200 * 15);
        Assert.InRange(Trail(s), 0, 0.001f);
        Assert.Equal(60, s.StoredLoads);                                  // nobody takes the store for a find
    }

    [Fact]
    public void Only_so_many_go_for_the_same_piece()
    {
        var s = new ColonySim(4);
        s.Enqueue(new AddEnclosure(64, 48, Climate.Default));
        s.Enqueue(new SetMaterial(1, 1, 1, 62, 46, Material.Dug));
        s.Enqueue(new AddFood(1, 32.5f, 46.5f, FoodKind.Sugar, 40));
        s.Enqueue(new AddFood(1, 12.5f, 46.5f, FoodKind.Sugar, 2));
        s.Enqueue(new AddAnts(1, 30.5f, 42.5f, Caste.Worker, 60));
        int most = 0;
        for (int i = 0; i < 4_000; i++)
        {
            s.Step();
            foreach (var f in s.Food)
            {
                int n = 0;
                foreach (var a in s.Ants) if (a.Target == f.Id) n++;
                Assert.True(n <= Math.Min(FoodItem.Places, Math.Max(f.Loads, 1)), $"{n} ants for {f.Loads} loads");
                most = Math.Max(most, n);
            }
        }
        Assert.True(most > 2);
    }

    [Fact]
    public void Food_behind_a_wall_is_given_up()
    {
        var s = new ColonySim(4);
        s.Enqueue(new AddEnclosure(40, 24, Climate.Default));
        s.Enqueue(new SetMaterial(1, 1, 1, 38, 22, Material.Dug));
        s.Enqueue(new SetMaterial(1, 20, 1, 2, 22, Material.Stone));
        s.Enqueue(new AddFood(1, 23.5f, 22.5f, FoodKind.Sugar, 5));
        s.Enqueue(new AddAnts(1, 10.5f, 12.5f, Caste.Worker, 10));
        bool tried = false, gaveUp = false;
        for (int i = 0; i < 12_000; i++)
        {
            s.Step();
            foreach (var a in s.Ants)
            {
                tried |= a.Target != 0; gaveUp |= a.IgnoresUntil > s.Tick;
                Assert.True(a.Target == 0 || s.Tick - a.TargetTick < 25 * ColonyClock.TicksPerSecond);
            }
        }
        Assert.True(tried && gaveUp);
        Assert.Equal(5, s.Food[0].Loads);
    }

    [Fact]
    public void In_the_terrarium_every_foothold_can_be_reached_from_the_nest()
    {
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var s = Headquarters(seed, 1);
            var e = s.Enclosures[0];
            Assert.Equal((Terrarium.Width, Terrarium.Height), (e.Width, e.Height));
            var seen = new HashSet<(int, int)> { (122, 160) };
            var queue = new Queue<(int X, int Y)>(seen);
            while (queue.TryDequeue(out var p))
                foreach (var n in new[] { (p.X + 1, p.Y), (p.X - 1, p.Y), (p.X, p.Y + 1), (p.X, p.Y - 1) })
                    if (e.CanStand(n.Item1, n.Item2) && seen.Add(n)) queue.Enqueue(n);
            int all = 0;
            for (int y = 0; y < e.Height; y++) for (int x = 0; x < e.Width; x++) if (e.CanStand(x, y)) all++;
            Assert.Equal(all, seen.Count);
            Assert.True(e.Materials.ToArray().Count(m => m is Material.Wood or Material.Leaf) > 1_000);
        }
    }

    [Fact]
    public void Food_falls_through_grass_but_stays_where_it_is_put_on_a_plant()
    {
        var s = new ColonySim(1);
        s.Enqueue(new AddEnclosure(32, 32, Climate.Default));
        s.Enqueue(new SetMaterial(1, 1, 24, 30, 7, Material.Soil));
        s.Enqueue(new SetMaterial(1, 10, 15, 6, 4, Material.Leaf));
        s.Enqueue(new AddFood(1, 12.5f, 5.5f, FoodKind.Sugar, 5));
        s.Enqueue(new AddFood(1, 12.5f, 16.5f, FoodKind.Protein, 5));
        s.Run(5);
        Assert.Equal(23.5f, s.Food[0].Y);
        Assert.Equal(16.5f, s.Food[1].Y);
        // take the plant away and it falls: what was a plant is air again
        s.Enqueue(new SetMaterial(1, 10, 15, 6, 4, Material.Open));
        s.Run(5);
        Assert.Equal(Material.Open, s.Enclosures[0].MaterialAt(12, 16));
        Assert.Equal(23.5f, s.Food[1].Y);
    }

    [Fact]
    public void A_colony_saved_in_the_middle_of_foraging_goes_on_the_same()
    {
        var a = Headquarters(5, 100);
        a.Enqueue(new AddFood(1, 45.5f, 80.5f, FoodKind.Sugar, 30));
        a.Run(6_000);
        var m = new MemoryStream();
        Persistence.ColonyFormat.Write(a, m);
        m.Position = 0;
        var b = Persistence.ColonyFormat.Read(m);
        a.Run(2_000); b.Run(2_000);
        Assert.Equal(Scene.Print(a), Scene.Print(b));
    }

    [Fact]
    public void The_queen_stays_in_her_chamber()
    {
        var s = Headquarters(3, 20);
        s.Run(1_200 * 60);
        var q = s.Ants[0];
        Assert.Equal(Caste.Queen, q.Caste);
        Assert.InRange(q.Y, 146, 164);
    }
}
