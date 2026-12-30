using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.Persistence;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Tests;

public class LifeTests
{
    /// <summary>The real terrarium at a pace, with nothing in it but what is asked for.</summary>
    static ColonySim Headquarters(ulong seed, float pace, int workers, int sugar = 0, int protein = 0, bool nature = false)
    {
        var s = new ColonySim(seed) { Refused = (c, why) => throw new InvalidOperationException($"{c}: {why}") };
        foreach (var c in Terrarium.Headquarters(seed)) s.Enqueue(c);
        if (workers > 0) s.Enqueue(new AddAnts(1, 122.5f, 156.5f, Caste.Worker, workers));
        if (sugar > 0) s.Enqueue(new AddFood(1, 90.5f, 80.5f, FoodKind.Sugar, sugar));
        if (protein > 0) s.Enqueue(new AddFood(1, 150.5f, 80.5f, FoodKind.Protein, protein));
        if (nature) s.Enqueue(new SetNature(1, Nature.Default));
        s.Enqueue(new SetPace(pace));
        s.Step();
        return s;
    }

    static void RunHours(ColonySim s, double hours) => s.Run((long)(hours * 3600 / s.Pace * ColonyClock.TicksPerSecond));
    static Ant Queen(ColonySim s) => s.Ants.ToArray().Single(a => a.Caste == Caste.Queen);
    static long Bites(ColonySim s) =>
        s.Food.Sum(f => (long)f.Loads * Life.BitesPerLoad - f.Eaten)
        + s.Ants.ToArray().Sum(a => a.Carries switch { Load.Sugar or Load.Protein => Life.BitesPerLoad, Load.SugarBite or Load.ProteinBite => 1, _ => 0 });

    /// <summary>Nobody appears or disappears without being counted.</summary>
    static void AddsUp(ColonySim s, int atFirst)
    {
        var t = s.Tally;
        Assert.Equal(atFirst + t.Born - t.DiedOld - t.Starved - t.DiedOfThirst, (long)s.Ants.Length);
        Assert.Equal(t.EggsLaid, s.Brood.Length + t.Born + t.BroodLost);
    }

    [Fact]
    public void At_pace_0_nobody_gets_hungry_older_or_born()
    {
        var s = Headquarters(1, 0, 40, sugar: 20, protein: 20, nature: true);
        var before = s.Ants.ToArray();
        s.Run(20_000);
        Assert.Equal(before.Select(a => (a.Id, a.AgeHours, a.Protein)), s.Ants.ToArray().Select(a => (a.Id, a.AgeHours, a.Protein)));
        // they may pass on food, but nobody uses any up
        Assert.Equal(before.Sum(a => (double)a.Energy), s.Ants.ToArray().Sum(a => (double)a.Energy), 2);
        Assert.Equal(new Tally(), s.Tally);
        Assert.Equal(40, s.StoredLoads + s.Food.Where(f => !f.Stored).Sum(f => f.Loads) + s.Ants.ToArray().Count(a => a.Carries != Load.None));
    }

    [Fact]
    public void Eggs_become_larvae_pupae_and_ants_in_about_two_and_a_half_hours()
    {
        var s = Headquarters(1, 10, 40, sugar: 30, protein: 60);
        double egg = -1, larva = -1, pupa = -1, ant = -1;
        for (double h = 0; h < 6 && ant < 0; h += 0.05)
        {
            RunHours(s, 0.05);
            foreach (var b in s.Brood)
            {
                if (egg < 0) egg = h;
                if (larva < 0 && b.Stage == Stage.Larva) larva = h;
                if (pupa < 0 && b.Stage == Stage.Pupa) pupa = h;
            }
            if (s.Tally.Born > 0) ant = h;
        }
        Assert.True(egg >= 0 && egg < larva && larva < pupa && pupa < ant, $"{egg} {larva} {pupa} {ant}");
        Assert.InRange(ant - egg, 2.4, 4.5);
        Assert.True(s.Ants[^1].AgeHours < 0.1);
        AddsUp(s, 41);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_colony_lives_and_grows_on_what_the_terrarium_gives(int seed)
    {
        var s = Headquarters((ulong)seed, 20, 40, sugar: 30, protein: 20, nature: true);
        RunHours(s, 24);
        Assert.InRange(s.Ants.Length, 80, 500);
        Assert.True(s.Tally.Starved < 5, $"{s.Tally}");
        AddsUp(s, 41);
        RunHours(s, 36);                                                  // all of the first have died by now
        Assert.InRange(s.Ants.Length, 60, 500);
        // all that lies about can be walked to, whatever has been dug and heaped up: else it would pile up until nature gives no more
        var e = s.Enclosures[0];
        var seen = new HashSet<(int, int)> { (122, 140) };
        var next = new Queue<(int X, int Y)>(seen.Select(c => (c.Item1, c.Item2)));
        while (next.TryDequeue(out var c))
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    if (e.CanStand(c.X + dx, c.Y + dy) && seen.Add((c.X + dx, c.Y + dy))) next.Enqueue((c.X + dx, c.Y + dy));
        foreach (var f in s.Food) Assert.Contains(((int)f.X, (int)f.Y), seen);
    }

    [Fact]
    public void A_colony_without_food_stops_laying_starves_and_the_world_goes_on()
    {
        var s = Headquarters(2, 20, 30);
        RunHours(s, 8);
        long eggs = s.Tally.EggsLaid;
        Assert.True(eggs <= 1 / Life.EggProtein, $"{eggs} eggs from what she started with");
        RunHours(s, 22);
        Assert.Equal(eggs, s.Tally.EggsLaid);
        Assert.Equal(0, s.Ants.Length);
        Assert.Equal(0, s.Brood.Length);
        Assert.True(s.Tally.Starved > 15, $"{s.Tally}");
        AddsUp(s, 31);
        RunHours(s, 2);
        Assert.Empty(s.Corpses);
    }

    [Fact]
    public void Food_is_only_ever_eaten_never_made()
    {
        var s = Headquarters(3, 10, 60, sugar: 30, protein: 30);
        long left = Bites(s);
        Assert.Equal(600L, left);
        for (int i = 0; i < 6_000; i++)
        {
            s.Run(10);
            long now = Bites(s);
            // ants that starve may drop a load, but that is the same load
            Assert.True(now <= left, $"{left} bites, then {now} at tick {s.Tick}");
            left = now;
        }
        Assert.True(left < 400);
    }

    [Fact]
    public void Without_protein_larvae_die_but_ants_live_on_sugar()
    {
        var s = Headquarters(1, 20, 30, sugar: 60);
        RunHours(s, 9);
        Assert.Equal(0L, s.Tally.Born);
        Assert.True(s.Tally.BroodLost > 5, $"{s.Tally}");
        Assert.Equal(0L, s.Tally.Starved);
        Assert.True(Queen(s).Protein < 0.2f, $"{Queen(s).Protein}");
        Assert.True(Queen(s).Energy > 0.4f, $"{Queen(s).Energy}");
    }

    [Fact]
    public void Nobody_gets_older_than_its_lifespan_and_the_old_leave_what_they_carry()
    {
        var journal = new Journal();
        var s = Headquarters(4, 20, 60, sugar: 80, protein: 40);
        s.Journal = journal;
        var known = new Dictionary<long, Reason>();
        for (int i = 0; i < 30_000; i++)
        {
            s.Run(4);
            foreach (var a in s.Ants) Assert.True(a.AgeHours <= a.LifeHours + 0.01 && a.Health > 0);
            foreach (var c in s.Corpses) known.TryAdd(c.AntId, journal.Of(c.AntId)[^1].Thought.Reason);
        }
        Assert.True(s.Tally.DiedOld > 20, $"{s.Tally}");
        Assert.Equal(s.Tally.DiedOld, (long)known.Values.Count(r => r == Reason.DiedOld));       // the last thing the journal says of them
        Assert.Equal(s.Tally.Starved, (long)known.Values.Count(r => r == Reason.Starved));
    }

    [Fact]
    public void The_journal_forgets_all_but_the_last_of_the_dead()
    {
        var journal = new Journal();
        var s = Headquarters(1, 1_000, 600);
        s.Journal = journal;
        s.Run(6_000);
        Assert.True(s.Tally.DiedOld + s.Tally.Starved > Journal.Dead);
        Assert.InRange(Enumerable.Range(1, 2_000).Count(id => journal.Of(id).Count > 0), Journal.Dead, Journal.Dead + s.Ants.Length);
    }

    [Fact]
    public void The_young_look_after_the_brood_and_the_old_go_out()
    {
        var s = Headquarters(5, 20, 60, sugar: 60, protein: 80, nature: true);
        var tends = new List<double>(); var outside = new List<double>();
        for (int i = 0; i < 2_000; i++)
        {
            s.Run(40);
            foreach (var a in s.Ants)
            {
                if (a.Caste != Caste.Worker) continue;
                if (a.Behaviour == Behaviour.Tend) tends.Add(a.AgeShare);
                else if (a.Behaviour is Behaviour.Forage or Behaviour.FollowTrail) outside.Add(a.AgeShare);
            }
        }
        Assert.True(tends.Count > 100 && outside.Count > 100);
        Assert.True(tends.Average() + 0.08 < outside.Average(), $"{tends.Average():0.00} {outside.Average():0.00}");
    }

    [Fact]
    public void The_queen_stays_where_she_settled()
    {
        var s = Headquarters(2, 20, 40, sugar: 30, protein: 20, nature: true);
        s.Run(2_000);
        var at = Queen(s);
        for (int i = 0; i < 40; i++)
        {
            s.Run(2_000);
            var q = Queen(s);
            Assert.True(MathF.Abs(q.X - at.X) + MathF.Abs(q.Y - at.Y) < 10, $"{at.X},{at.Y} to {q.X},{q.Y}");
        }
    }

    [Fact]
    public void Brood_does_not_grow_in_the_cold()
    {
        var s = Headquarters(1, 10, 40, sugar: 30, protein: 60);
        RunHours(s, 1.5);
        Assert.True(s.Brood.Length > 0);
        // life stands still until the cold is down in the nest
        s.Enqueue(new SetClimate(1, new Climate(5, 0.7f, 1)));
        s.Enqueue(new SetPace(0));
        var e = s.Enclosures[0];
        for (int i = 0; i < 100 && e.Read(FieldId.Temperature, 122.5f, 160.5f) > 11; i++) s.Run(2_000);
        Assert.True(e.Read(FieldId.Temperature, 122.5f, 160.5f) <= 11);
        s.Enqueue(new SetPace(10));
        s.Step();
        long born = s.Tally.Born; int stages = 0; foreach (var b in s.Brood) stages += (int)b.Stage;
        long eggs = s.Tally.EggsLaid;
        RunHours(s, 1.5);
        int after = 0; foreach (var b in s.Brood) after += (int)b.Stage;
        Assert.Equal(born, s.Tally.Born);
        Assert.Equal(eggs, s.Tally.EggsLaid);
        Assert.True(after <= stages);
    }

    [Fact]
    public void A_colony_with_brood_is_saved_loaded_and_replayed_the_same()
    {
        var a = Headquarters(6, 20, 40, sugar: 30, protein: 40, nature: true);
        RunHours(a, 14);
        Assert.True(a.Brood.Length > 0 && a.Corpses.Count + a.Tally.DiedOld > 0 && a.Food.Count > 0);
        var m = new MemoryStream();
        ColonyFormat.Write(a, m);
        var b = ColonyFormat.Read(new MemoryStream(m.ToArray()));
        Assert.Equal(Scene.Print(a), Scene.Print(b));
        b.Run(100); b.Enqueue(new SetPace(5)); b.Run(300); b.Enqueue(new SetNature(1, default)); b.Run(6_000);
        var c = ColonyFormat.Read(new MemoryStream(m.ToArray()));
        ColonySim.Replay(c, b.Log, b.Tick);
        Assert.Equal(Scene.Print(b), Scene.Print(c));
        Assert.Equal(5f, c.Pace);
    }

    [Fact]
    public void An_impossible_pace_or_nature_is_refused()
    {
        var refused = 0;
        var s = Headquarters(1, 1, 0);
        s.Refused = (_, _) => refused++;
        foreach (var pace in new[] { -1f, float.NaN, float.PositiveInfinity, ColonySim.MaxPace * 2 }) s.Enqueue(new SetPace(pace));
        s.Enqueue(new SetNature(1, new Nature(-1, 0)));
        s.Enqueue(new SetNature(1, new Nature(0, float.NaN)));
        s.Enqueue(new SetNature(9, Nature.Default));
        s.Step();
        Assert.Equal(7, refused);
        Assert.Equal(1f, s.Pace);
        Assert.Empty(s.Nature);
    }

    [Fact]
    public void Nature_gives_what_it_should_and_stops_when_enough_lies_about()
    {
        var s = Headquarters(1, 20, 0, nature: true);
        RunHours(s, 3);
        Assert.InRange(s.Food.Sum(f => f.Loads), 10, 50);
        foreach (var f in s.Food) Assert.NotEqual(Material.Dug, s.Enclosures[0].MaterialAt((int)f.X, (int)f.Y));
        RunHours(s, 7);                                                   // the queen alone lives on what she has
        Assert.InRange(s.Food.Sum(f => f.Loads), 38, 60);
    }
}
