using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Tests;

public class WalkingTests
{
    /// <summary>A room dug all over, so ants can walk everywhere in it.</summary>
    static Enclosure Room(int w = 64, int h = 48)
    {
        var e = new Enclosure(1, w, h, Climate.Default);
        for (int y = 1; y < h - 1; y++) for (int x = 1; x < w - 1; x++) e.SetMaterial(x, y, Material.Dug);
        return e;
    }

    static Ant At(float x, float y, long id = 1) => new() { Id = id, Enclosure = 1, X = x, Y = y, Rng = Rng.For(5, id) };

    static Senses Feel(in Ant a, Enclosure e)
    {
        var hash = new SpatialHash();
        hash.Rebuild(new[] { e }, new[] { a });
        return Senses.Of(a, e, hash);
    }

    [Fact]
    public void Ants_hold_on_to_the_ground_to_stones_and_in_tunnels_but_not_in_the_air_or_on_glass()
    {
        var e = new Enclosure(1, 32, 32, Climate.Default);
        for (int x = 1; x < 31; x++) for (int y = 20; y < 31; y++) e.SetMaterial(x, y, Material.Soil);
        Assert.True(e.CanStand(10, 19.5f));
        Assert.False(e.CanStand(10, 18.5f));
        Assert.False(e.CanStand(1.5f, 10));                               // at the glass wall
        Assert.False(e.CanStand(10, 20.5f));                              // in the soil
        e.SetMaterial(10, 10, Material.Stone);
        Assert.True(e.CanStand(9.5f, 9.5f));                              // the corner of a stone
        for (int y = 20; y < 26; y++) for (int x = 14; x < 22; x++) e.SetMaterial(x, y, Material.Open);
        Assert.Equal(Material.Dug, e.MaterialAt(17, 23));
        Assert.True(e.CanStand(17.5f, 23.5f));                            // the middle of a chamber
        e.SetMaterial(10, 10, Material.Open);
        Assert.False(e.CanStand(8.5f, 9.5f));
        Assert.True(new Enclosure(1, 16, 16, Climate.Default).CanStand(8, 14.5f));    // the glass floor
    }

    [Fact]
    public void Without_a_foothold_ants_and_food_fall_to_the_ground()
    {
        var s = new ColonySim(1);
        s.Enqueue(new AddEnclosure(32, 32, Climate.Default));
        s.Enqueue(new SetMaterial(1, 1, 20, 30, 11, Material.Soil));
        s.Enqueue(new AddAnts(1, 10.5f, 4.5f, Caste.Worker, 5));
        s.Enqueue(new AddFood(1, 20.5f, 4.5f, FoodKind.Sugar, 5));
        s.Run(60);
        Assert.Equal(19.5f, s.Food[0].Y);
        foreach (var a in s.Ants) Assert.True(s.Enclosures[0].CanStand(a.X, a.Y));
        // dug away under them: both go down with it
        s.Enqueue(new SetMaterial(1, 1, 20, 30, 6, Material.Open));
        s.Run(60);
        Assert.Equal(25.5f, s.Food[0].Y);
    }

    [Fact]
    public void An_ant_goes_to_a_point_also_round_a_stone()
    {
        var e = Room();
        for (int y = 20; y < 26; y++) e.SetMaterial(30, y, Material.Stone);
        foreach (var (fx, fy) in new[] { (5.5f, 5.5f), (20.5f, 23.5f), (60.5f, 45.5f), (40.5f, 2.5f) })
        {
            var a = At(fx, fy);
            for (int t = 0; t < 600; t++) { if (t % 4 == 0) Motor.GoTo(ref a, 40.5f, 23.5f); Motor.Act(ref a, e); }
            Assert.InRange(MathF.Sqrt((a.X - 40.5f) * (a.X - 40.5f) + (a.Y - 23.5f) * (a.Y - 23.5f)), 0, 0.5f);
            Assert.Equal(0, a.Speed);
        }
    }

    [Fact]
    public void Following_a_scent_leads_to_where_it_comes_from_and_away_leads_away()
    {
        var e = Room();
        for (int i = 0; i < 1_500; i++) { e.Deposit(FieldId.FoodTrail, 40.5f, 24.5f, 40); e.StepFields(climate: false); }
        float Distance(in Ant a) => MathF.Sqrt((a.X - 40.5f) * (a.X - 40.5f) + (a.Y - 24.5f) * (a.Y - 24.5f));
        for (long id = 1; id <= 20; id++)
        {
            var a = At(28.5f, 14.5f + id, id);
            for (int t = 0; t < 400; t++)
            {
                if (t % 4 == 0) Motor.Follow(ref a, Feel(a, e).Scents[(int)FieldId.FoodTrail], 0.8f);
                Motor.Act(ref a, e);
            }
            Assert.InRange(Distance(a), 0, 5);
            for (int t = 0; t < 200; t++)
            {
                if (t % 4 == 0) Motor.Follow(ref a, Feel(a, e).Scents[(int)FieldId.FoodTrail], 0.8f, away: true);
                Motor.Act(ref a, e);
            }
            Assert.True(Distance(a) > 8);
        }
    }

    [Fact]
    public void Explorers_get_everywhere_and_do_not_pile_up_at_the_walls()
    {
        var e = Room(66, 50);
        var been = new HashSet<(int, int)>();
        int samples = 0, atWall = 0;
        for (long id = 1; id <= 60; id++)
        {
            var a = At(33, 25, id);
            for (int t = 0; t < 6_000; t++)
            {
                if (t % 4 == 0) Motor.Explore(ref a);
                Motor.Act(ref a, e);
                if (t < 1_000 || t % 10 != 0) continue;
                samples++;
                been.Add(((int)a.X / 4, (int)a.Y / 4));
                if (a.X < 3 || a.Y < 3 || a.X > 63 || a.Y > 47) atWall++;
            }
        }
        Assert.True(been.Count >= 200, $"{been.Count} of about 210 patches");
        // the strip along the walls is 14 % of the room; ants do like edges a little
        Assert.InRange(atWall / (double)samples, 0.08, 0.30);
    }

    [Fact]
    public void An_ant_walks_over_steps_and_stones_on_the_ground()
    {
        var e = new Enclosure(1, 80, 40, Climate.Default);
        for (int x = 1; x < 79; x++) for (int y = 30 - (x > 25 && x < 50 ? 3 : 0); y < 39; y++) e.SetMaterial(x, y, Material.Soil);
        for (int x = 36; x < 42; x++) for (int y = 20; y < 27; y++) e.SetMaterial(x, y, Material.Stone);
        int across = 0;
        for (long id = 1; id <= 40; id++)
        {
            var a = At(3.5f, 29.5f, id);
            for (int t = 0; t < 12_000 && a.X < 70; t++) { if (t % 4 == 0) Motor.Explore(ref a); Motor.Act(ref a, e); Assert.True(e.CanStand(a.X, a.Y)); }
            if (a.X >= 70) across++;
        }
        Assert.True(across >= 30, $"only {across} of 40 got across in ten minutes");
    }

    [Fact]
    public void Senses_are_local_and_between_0_and_1()
    {
        var s = Scene.New();
        s.Run(1_000);
        foreach (var a in s.Ants)
        {
            var n = s.SensesOf(a.Id)!.Value;
            foreach (var v in new[] { n.Temperature, n.Humidity, n.Light, n.Crowding }) Assert.InRange(v, 0f, 1f);
            for (int f = 0; f < Scents.Count; f++) { Assert.InRange(n.Scents[f].Level, 0f, 1f); Assert.InRange(n.Scents[f].Slope, 0f, 1f); }
            Assert.InRange(n.AntsNear, 0, Senses.Packed);
        }
        Assert.Null(s.SensesOf(999));
    }

    [Fact]
    public void A_wall_is_not_taken_for_a_place_without_scent()
    {
        var e = Room(24, 24);
        for (int y = 1; y < 23; y++) for (int x = 1; x < 23; x++) e.Deposit(FieldId.Home, x + 0.5f, y + 0.5f, 5);
        var scent = Feel(At(1.5f, 10.5f), e).Scents[(int)FieldId.Home];
        Assert.Equal(0, scent.Slope);
        Assert.InRange(scent.Level, 0.8f, 0.9f);
    }

    [Fact]
    public void Tunnels_get_darker_with_every_cell_and_a_blocked_one_is_dark()
    {
        var e = new Enclosure(1, 40, 40, new Climate(24, 0.5f, 0.8f));
        for (int x = 1; x < 39; x++) for (int y = 10; y < 39; y++) e.SetMaterial(x, y, Material.Soil);
        for (int y = 10; y < 30; y++) e.SetMaterial(20, y, Material.Open);
        Assert.Equal(0.8f, e.LightAt(5, 5));
        Assert.InRange(e.LightAt(20.5f, 15.5f), 0.399f, 0.401f);          // six cells in: half
        Assert.True(e.LightAt(20.5f, 29.5f) < 0.1f);
        Assert.Equal(0, e.LightAt(5, 20));                                // in the soil
        Assert.True(Feel(At(20.5f, 20.5f), e).Underground);
        Assert.True(Feel(At(20.5f, 20.5f), e).SoilNear);
        for (int y = 10; y < 30; y++) e.SetMaterial(20, y, y < 12 ? Material.Soil : Material.Open);
        Assert.Equal(0, e.LightAt(20.5f, 15.5f));                         // closed at the top: dark
        e.SetMaterial(20, 10, Material.Open); e.SetMaterial(20, 11, Material.Open);
        Assert.InRange(e.LightAt(20.5f, 15.5f), 0.399f, 0.401f);
    }

    [Fact]
    public void What_is_in_reach_is_what_can_be_walked_to_in_three_steps()
    {
        var rng = Rng.For(8, 8);
        var e = new Enclosure(1, 140, 24, Climate.Default);               // wider than two of the 64-bit words
        for (int y = 1; y < 23; y++) for (int x = 1; x < 139; x++) if (rng.NextFloat() < 0.55f) e.SetMaterial(x, y, Material.Dug);
        for (int y = 0; y < 24; y++)
            for (int x = 0; x < 140; x++)
            {
                if (!e.CanStand(x, y)) continue;
                var seen = new HashSet<(int X, int Y)> { (x, y) };
                for (int step = 0; step < 3; step++)
                    foreach (var p in seen.ToArray())
                        for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) if (e.CanStand(p.X + dx, p.Y + dy)) seen.Add((p.X + dx, p.Y + dy));
                ulong expected = 0;
                foreach (var p in seen) expected |= 1UL << (8 * (p.Y - y + 3) + p.X - x + 3);
                Assert.Equal(expected, e.Reachable(x, y));
            }
    }

    [Fact]
    public void An_ant_does_not_dither()
    {
        // ten seconds along one wall of a tunnel: it may turn round, not shake
        var e = new Enclosure(1, 80, 20, Climate.Default);
        for (int x = 1; x < 79; x++) for (int y = 1; y < 19; y++) e.SetMaterial(x, y, y is >= 8 and < 11 ? Material.Dug : Material.Soil);
        int flips = 0;
        for (long id = 1; id <= 20; id++)
        {
            var a = At(40.5f, 9.5f, id);
            float last = 0;
            for (int t = 0; t < 200; t++)
            {
                float x = a.X;
                if (t % 4 == 0) Motor.Explore(ref a);
                Motor.Act(ref a, e);
                float d = a.X - x;
                if (d * last < 0) flips++;
                if (d != 0) last = d;
            }
        }
        Assert.True(flips / 20.0 < 6, $"{flips / 20.0} changes of direction per ant in ten seconds");
    }
}
