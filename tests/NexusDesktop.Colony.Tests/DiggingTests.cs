using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.Persistence;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Tests;

public class DiggingTests
{
    static ColonySim Headquarters(ulong seed, int workers)
    {
        var s = new ColonySim(seed) { Refused = (c, why) => throw new InvalidOperationException($"{c}: {why}") };
        foreach (var c in Terrarium.Headquarters(seed)) s.Enqueue(c);
        s.Enqueue(new AddAnts(1, 122.5f, 156.5f, Caste.Worker, workers));
        s.Step();
        return s;
    }

    static int Count(ColonySim s, Material m) { int n = 0; foreach (var x in s.Enclosures[0].Materials) if (x == m) n++; return n; }
    static int Loads(ColonySim s) { int n = 0; foreach (var a in s.Ants) if (a.Carries == Load.Soil) n++; return n; }

    [Fact]
    public void A_packed_nest_is_dug_bigger_and_one_with_room_is_not()
    {
        var packed = Headquarters(2, 450);
        var roomy = Headquarters(2, 25);
        int before = Count(packed, Material.Dug);
        packed.Run(40_000); roomy.Run(40_000);
        Assert.True(Count(packed, Material.Dug) > before + 300, $"{Count(packed, Material.Dug) - before} cells");
        Assert.True(roomy.SoilDug < 40, $"{roomy.SoilDug} cells");
    }

    [Fact]
    public void Every_grain_is_accounted_for_and_the_nest_stays_whole()
    {
        var s = Headquarters(3, 400);
        var e = s.Enclosures[0];
        int soil = Count(s, Material.Soil), dug = Count(s, Material.Dug), stone = Count(s, Material.Stone), wood = Count(s, Material.Wood);
        var opening = Enumerable.Range(1, e.Width - 2).Select(x => { int y = 1; while (e.MaterialAt(x, y) is not (Material.Dug or Material.Soil or Material.Stone)) y++; return (x, m: e.MaterialAt(x, y)); })
            .Where(c => c.m == Material.Dug).Select(c => c.x).ToArray();
        for (int i = 0; i < 40; i++)
        {
            s.Run(1_000);
            Assert.Equal(dug + s.SoilDug, (long)Count(s, Material.Dug));
            Assert.Equal(stone, Count(s, Material.Stone));
            Assert.Equal(wood, Count(s, Material.Wood));
            int mound = Count(s, Material.Soil) - (int)(soil - s.SoilDug);
            Assert.InRange(mound, 0, (int)s.SoilDug - Loads(s));
            foreach (var a in s.Ants) Assert.True(e.IsOpen(a.X, a.Y));
            foreach (var f in s.Food) Assert.True(e.IsOpen(f.X, f.Y));
        }
        Assert.True(s.SoilDug > 300 && Count(s, Material.Soil) > soil - s.SoilDug + 30);
        // still one way in, where it was, and not covered: no tunnel broke through the ground
        for (int x = 1; x < e.Width - 1; x++)
            for (int y = 1; y < e.Height - 1; y++)
            {
                if (e.MaterialAt(x, y) != Material.Dug) continue;
                foreach (var (nx, ny) in new[] { (x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1) })
                    if (e.MaterialAt(nx, ny) is Material.Open or Material.Leaf) Assert.InRange(x, opening[0], opening[^1]);
            }
        foreach (int x in opening) Assert.False(e.MaterialAt(x, Terrarium.Ground(x) - 1) == Material.Soil);
    }

    [Fact]
    public void Everything_that_was_dug_can_be_walked_to()
    {
        var s = Headquarters(4, 400);
        s.Run(40_000);
        var e = s.Enclosures[0];
        var seen = new HashSet<(int, int)>(); var next = new Queue<(int X, int Y)>();
        next.Enqueue((122, 140)); seen.Add((122, 140));
        while (next.TryDequeue(out var c))
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    if (e.MaterialAt(c.X + dx, c.Y + dy) == Material.Dug && seen.Add((c.X + dx, c.Y + dy))) next.Enqueue((c.X + dx, c.Y + dy));
        Assert.Equal(Count(s, Material.Dug), seen.Count);
        Assert.True(s.SoilDug > 200);
    }

    [Fact]
    public void Nobody_digs_where_it_would_break_through()
    {
        var e = new Enclosure(1, 40, 40, Climate.Default);
        void Fill(int x, int y, int w, int h, Material m) { for (int i = 0; i < w; i++) for (int k = 0; k < h; k++) e.SetMaterial(x + i, y + k, m); }
        Fill(1, 12, 38, 27, Material.Soil);
        Fill(10, 20, 12, 3, Material.Open);                               // a tunnel
        Assert.True(e.WouldDig(22, 21, false));                           // on at its end
        Assert.False(e.WouldDig(16, 23, false) && !e.IsSoft(16, 23));     // its floor
        Assert.False(e.WouldDig(30, 30, false) && e.OpenBeside(30, 30) > 0);
        Fill(26, 20, 6, 3, Material.Open);                                // another one ahead, four cells of earth between
        Assert.False(e.WouldDig(22, 21, false) && !e.IsSoft(22, 21));
        Assert.False(e.WouldDig(25, 21, true) && !e.IsSoft(25, 21));
        Fill(23, 20, 2, 3, Material.Open);                                // and two cells
        Assert.False(e.WouldDig(22, 21, false) || e.WouldDig(22, 21, true));
        Fill(18, 14, 3, 6, Material.Open);                                // close under the grass
        Assert.False(e.WouldDig(19, 13, false) || e.WouldDig(19, 13, true) || e.WouldDig(17, 14, true));
    }

    [Fact]
    public void Light_and_ways_are_right_after_every_grain()
    {
        // both are only worked out where something changed; a saved and loaded colony works out all of it
        var s = Headquarters(5, 350);
        for (int i = 0; i < 4; i++)
        {
            s.Run(6_000);
            var m = new MemoryStream();
            ColonyFormat.Write(s, m);
            var fresh = ColonyFormat.Read(new MemoryStream(m.ToArray()));
            Assert.True(s.Enclosures[0].Daylight.SequenceEqual(fresh.Enclosures[0].Daylight));
            s.Run(500); fresh.Run(500);
            Assert.Equal(Scene.Print(s), Scene.Print(fresh));
        }
        Assert.True(s.SoilDug > 50);
    }

    [Fact]
    public void Carriers_let_go_of_their_grain_in_time()
    {
        var s = Headquarters(6, 400);
        var since = new Dictionary<long, long>();
        long longest = 0;
        for (int i = 0; i < 20_000; i++)
        {
            s.Run(2);
            foreach (var a in s.Ants)
                if (a.Carries != Load.Soil) since.Remove(a.Id);
                else { since.TryAdd(a.Id, s.Tick); longest = Math.Max(longest, s.Tick - since[a.Id]); }
        }
        Assert.InRange(longest, 100, 240 * ColonyClock.TicksPerSecond);
    }
}
