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
    static int Carried(ColonySim s) { int n = 0; foreach (var a in s.Ants) if (a.Carries is Load.Sugar or Load.Protein) n++; return n; }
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
    public void Food_behind_a_wall_is_not_smelled_until_there_is_a_way_round()
    {
        var s = new ColonySim(4);
        s.Enqueue(new AddEnclosure(40, 24, Climate.Default));
        s.Enqueue(new SetMaterial(1, 1, 1, 38, 22, Material.Dug));
        s.Enqueue(new SetMaterial(1, 20, 1, 2, 22, Material.Stone));
        s.Enqueue(new AddFood(1, 23.5f, 22.5f, FoodKind.Sugar, 5));
        s.Enqueue(new AddAnts(1, 10.5f, 12.5f, Caste.Worker, 10));
        for (int i = 0; i < 12_000; i++)
        {
            s.Step();
            foreach (var a in s.Ants) Assert.Equal(0L, a.Target);
        }
        s.Enqueue(new SetMaterial(1, 20, 15, 2, 2, Material.Open));       // a hole, some way up
        s.Run(24_000);
        Assert.True(s.Food.Where(f => !f.Stored).Sum(f => f.Loads) < 5);
    }

    [Fact]
    public void Food_on_a_blade_of_grass_is_reached_from_the_blade_beside_it()
    {
        // two blades three cells apart, the food up on one and the ant up on the other
        var s = new ColonySim(4);
        s.Enqueue(new AddEnclosure(40, 24, Climate.Default));
        s.Enqueue(new SetMaterial(1, 1, 18, 38, 5, Material.Soil));
        s.Enqueue(new SetMaterial(1, 15, 11, 1, 7, Material.Leaf));
        s.Enqueue(new SetMaterial(1, 18, 11, 1, 7, Material.Leaf));
        s.Enqueue(new AddFood(1, 18.5f, 12.5f, FoodKind.Protein, 1));
        s.Enqueue(new AddAnts(1, 15.5f, 12.5f, Caste.Major, 1));
        s.Step();
        var e = s.Enclosures[0];
        var way = e.Ways;
        Assert.True(way.Steps(15, 12, 18, 12) > 10);
        Assert.Equal(-1, way.Steps(18, 5, 18, 12));                       // in the air
        float x = 15.5f, y = 12.5f;
        for (int i = 0; i < 40 && (x, y) != (18.5f, 12.5f); i++)
        {
            (x, y) = way.Next(x, y, 18.5f, 12.5f, e.Reachable((int)x, (int)y));
            Assert.True(e.CanStand(x, y));
        }
        Assert.Equal((18.5f, 12.5f), (x, y));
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

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Ants_get_somewhere_and_nobody_looks_dead(int seed)
    {
        var s = Headquarters((ulong)seed, 150);
        s.Enqueue(new AddAnts(1, 150.5f, 138.5f, Caste.Major, 12));
        s.Enqueue(new AddFood(1, 58.5f, 80.5f, FoodKind.Sugar, 60));
        s.Enqueue(new AddFood(1, 224.5f, 80.5f, FoodKind.Protein, 40));
        s.Step();
        int walked = 0, nowhere = 0;
        var still = new Dictionary<long, (float X, float Y, long Since)>();
        long longest = 0;
        for (int half = 0; half < 60; half++)                             // half-minutes, until long after the food is gone
        {
            var tracks = s.Ants.ToArray().ToDictionary(a => a.Id, a => (L: a.X, R: a.X, T: a.Y, B: a.Y, X: a.X, Y: a.Y, Way: 0f));
            for (int t = 0; t < 600; t++)
            {
                s.Step();
                foreach (var a in s.Ants)
                {
                    var k = tracks[a.Id];
                    tracks[a.Id] = (MathF.Min(k.L, a.X), MathF.Max(k.R, a.X), MathF.Min(k.T, a.Y), MathF.Max(k.B, a.Y), a.X, a.Y, k.Way + MathF.Abs(a.X - k.X) + MathF.Abs(a.Y - k.Y));
                    if (a.Caste == Caste.Queen) continue;
                    if (!still.TryGetValue(a.Id, out var l) || MathF.Abs(l.X - a.X) + MathF.Abs(l.Y - a.Y) > 1) still[a.Id] = (a.X, a.Y, s.Tick);
                    else longest = Math.Max(longest, s.Tick - l.Since);
                }
            }
            foreach (var k in tracks.Values)
            {
                if (k.Way < 50) continue;
                walked++;
                if (k.R - k.L <= 14 && k.B - k.T <= 14) nowhere++;
            }
        }
        // before ants noticed that they were getting nowhere it was one in eight
        Assert.True(nowhere < walked * 0.03, $"{nowhere} of {walked} half-minutes of walking led nowhere");
        Assert.True(longest < 6 * 60 * ColonyClock.TicksPerSecond, $"an ant stood still for {longest / ColonyClock.TicksPerSecond} s");
    }

    [Fact]
    public void An_empty_handed_ant_leaves_a_trail_that_leads_to_nothing()
    {
        var s = Headquarters(6, 150);
        s.Enqueue(new AddFood(1, 58.5f, 80.5f, FoodKind.Sugar, 40));
        s.Step();
        while (s.Food.Any(f => !f.Stored)) s.Step();
        // newcomers still come to look while the trail fades, but none of them stays
        var since = new Dictionary<long, long>();
        long longest = 0;
        for (int t = 0; t < 5 * 60 * ColonyClock.TicksPerSecond; t++)
        {
            s.Step();
            foreach (var a in s.Ants)
            {
                if (MathF.Abs(a.X - 58) > 12 || a.Y < 88 || a.Y > 108) { since.Remove(a.Id); continue; }
                since.TryAdd(a.Id, s.Tick);
                longest = Math.Max(longest, s.Tick - since[a.Id]);
            }
        }
        Assert.True(longest < 60 * ColonyClock.TicksPerSecond, $"an ant hung about for {longest / ColonyClock.TicksPerSecond} s where the food was");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Followers_reach_the_end_of_a_trail_instead_of_losing_it_halfway(int seed)
    {
        var s = Headquarters((ulong)seed, 120);
        s.Enqueue(new AddFood(1, 40.5f, 80.5f, FoodKind.Sugar, 60));
        s.Step();
        var before = new Dictionary<long, long>();
        int gaveUp = 0, halfway = 0;
        for (int t = 0; t < 15 * 1_200; t++)
        {
            s.Step();
            foreach (var a in s.Ants)
            {
                if (a.IgnoresUntil > before.GetValueOrDefault(a.Id) && s.Enclosures[0].MaterialAt((int)a.X, (int)a.Y) != Material.Dug)
                {
                    gaveUp++;
                    if (MathF.Abs(a.X - 40.5f) > 15) halfway++;
                }
                before[a.Id] = a.IgnoresUntil;
            }
        }
        Assert.True(gaveUp > 20);                                         // the food does run out
        Assert.True(halfway <= gaveUp / 10, $"{halfway} of {gaveUp} gave up on the way");
    }

    [Fact]
    public void Ants_go_left_as_often_as_right()
    {
        int left = 0, right = 0;
        for (ulong seed = 1; seed <= 6; seed++)
        {
            // the same to both sides: a flat field with a shaft and a chamber in the middle
            var s = new ColonySim(seed);
            s.Enqueue(new AddEnclosure(121, 60, Climate.Default));
            s.Enqueue(new SetMaterial(1, 1, 20, 119, 39, Material.Soil));
            s.Enqueue(new SetMaterial(1, 58, 20, 5, 30, Material.Open));
            s.Enqueue(new SetMaterial(1, 50, 46, 21, 9, Material.Open));
            s.Enqueue(new AddAnts(1, 60.5f, 52.5f, Caste.Queen, 1));
            s.Enqueue(new AddAnts(1, 60.5f, 50.5f, Caste.Worker, 100));
            var inside = new HashSet<long>();
            for (int t = 0; t < 20 * 1_200; t++)
            {
                s.Step();
                foreach (var a in s.Ants)
                    if (a.X > 50 && a.X < 71) inside.Add(a.Id);
                    else if (inside.Remove(a.Id)) { if (a.X < 60) left++; else right++; }
            }
        }
        Assert.True(left + right > 200, $"only {left + right} went out");
        Assert.InRange(left / (double)(left + right), 0.4, 0.6);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void One_find_does_not_empty_the_nest_and_the_other_is_found_meanwhile(int seed)
    {
        var s = Headquarters((ulong)seed, 140);
        s.Enqueue(new AddFood(1, 58.5f, 80.5f, FoodKind.Sugar, 60));
        s.Enqueue(new AddFood(1, 224.5f, 80.5f, FoodKind.Protein, 40));
        s.Step();
        int most = 0;
        double bothFound = 0;
        for (int second = 1; second <= 15 * 60; second++)
        {
            s.Run(20);
            int busy = 0;
            foreach (var a in s.Ants) if (a.Behaviour == Behaviour.FollowTrail || a.Carries != Load.None || a.Target != 0) busy++;
            most = Math.Max(most, busy);
            int left(FoodKind k) => s.Food.Where(f => !f.Stored && f.Kind == k).Sum(f => f.Loads);
            if (bothFound == 0 && left(FoodKind.Sugar) < 60 && left(FoodKind.Protein) < 40) bothFound = second / 60.0;
        }
        Assert.InRange(most, 10, 70);                                     // it was over 90 of them
        Assert.InRange(bothFound, 0.01, 7);                               // it took 8 minutes and more
        Assert.InRange(s.StoredLoads, 90, 100);
    }

    [Fact]
    public void The_air_gets_staler_inwards_and_leads_out()
    {
        var s = Headquarters(1, 30);
        s.Run(100);
        foreach (var a in s.Ants)
        {
            var air = s.SensesOf(a.Id)!.Value.Air;
            if (s.Enclosures[0].MaterialAt((int)a.X, (int)a.Y) == Material.Dug) { Assert.InRange(air.Level, 0f, 1f); if (a.Y > 110) Assert.True(air.Level < 0.95f && air.Slope > 0); }
            else Assert.Equal(1, air.Level);
        }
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
