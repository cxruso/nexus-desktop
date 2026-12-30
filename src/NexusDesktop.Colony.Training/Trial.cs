using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Training;

/// <summary>
/// What a colony goes through, in hours of its life: it grows up, then its dish runs dry, then nothing grows and nothing
/// falls from the tree for a while. Three times, before, between and after these, it is watched for some minutes at the
/// speed it will have in the room: one time only would show what it happens to be busy with just then.
/// </summary>
public sealed record TrialPlan(int GrowsUp, int Dry, int Famine, int Recovers, int SettleMinutes, int WatchMinutes)
{
    public static readonly TrialPlan Full = new(45, 10, 10, 10, 4, 20);
    /// <summary>To see that everything works; too short to judge anything by.</summary>
    public static readonly TrialPlan Quick = new(8, 3, 3, 2, 1, 4);

    public int Hours => GrowsUp + Dry + Recovers + Famine + Recovers;
}

/// <summary>What came out of a trial. Shares are 0 to 1.</summary>
/// <param name="Survived">How much of it the colony lived to see; 1 is all.</param>
/// <param name="Ants">Workers and majors, on average over its life.</param>
/// <param name="Brood">Of the brood that came to an end, the share that became ants.</param>
/// <param name="HeldDry">How well it came through the dry dish: 1 is no losses at all.</param>
/// <param name="HeldFamine">The same for the famine.</param>
/// <param name="Busy">The share of ants not resting, while watched.</param>
/// <param name="Outside">The share of ants that are up on the ground, over its whole life but for the troubles.</param>
/// <param name="Variety">How evenly their time goes to different things: 0 is one thing only.</param>
/// <param name="Individual">How much single ants keep to things of their own: 0 is everybody does the same.</param>
/// <param name="Dug">Grains of soil dug for each ant born.</param>
public sealed record TrialResult(double Survived, double Ants, double Brood, double HeldDry, double HeldFamine,
    double Busy, double Outside, double Variety, double Individual, double Dug)
{
    public static TrialResult Mean(IReadOnlyCollection<TrialResult> of) => new(of.Average(r => r.Survived), of.Average(r => r.Ants), of.Average(r => r.Brood),
        of.Average(r => r.HeldDry), of.Average(r => r.HeldFamine), of.Average(r => r.Busy), of.Average(r => r.Outside), of.Average(r => r.Variety), of.Average(r => r.Individual), of.Average(r => r.Dug));
}

public static class Trial
{
    /// <summary>How fast life goes until the colony is watched.</summary>
    const float Fast = 20;
    /// <summary>With fewer workers than this, or no queen, it has failed.</summary>
    const int TooFew = 10;

    /// <summary>A young colony in the headquarters terrarium, like the viewer's.</summary>
    public static ColonySim Young(Temperament temperament, ulong seed, float pace)
    {
        var s = new ColonySim(seed);
        foreach (var c in Terrarium.Headquarters(seed)) s.Enqueue(c);
        s.Enqueue(new SetTemperament(temperament));
        s.Enqueue(new AddAnts(1, 122.5f, 156.5f, Caste.Worker, 50));
        s.Enqueue(new AddAnts(1, 150.5f, 138.5f, Caste.Major, 4));
        s.Enqueue(new AddAnts(1, 122.5f, 110.5f, Caste.Soldier, 3));
        s.Enqueue(new AddFood(1, 58.5f, 80.5f, FoodKind.Sugar, 60));
        s.Enqueue(new AddFood(1, 224.5f, 80.5f, FoodKind.Protein, 40));
        s.Enqueue(new SetNature(1, Nature.Default));
        s.Enqueue(new SetPace(pace));
        return s;
    }

    /// <summary>The same temperament, seed and plan always give the same result.</summary>
    public static TrialResult Run(Temperament temperament, ulong seed, TrialPlan plan, CancellationToken stop = default)
    {
        var s = Young(temperament, seed, Fast);
        double ants = 0, outside = 0;
        int hours = 0, looks = 0;
        var watched = new List<Watched>();

        // false: the colony has failed
        bool Live(int more, bool water = true, bool nice = true)
        {
            for (int h = 0; h < more; h++, hours++)
            {
                stop.ThrowIfCancellationRequested();
                for (int i = 0; i < 6; i++)
                {
                    s.Run((long)(600 / Fast * ColonyClock.TicksPerSecond));
                    if (nice) { outside += Outside(s); looks++; }
                }
                if (water && s.Dishes.Count > 0 && s.Dishes[0].Sips < WaterDish.Full / 3) s.Enqueue(new FillDish(s.Dishes[0].Id));
                int n = Workers(s);
                if (n < TooFew || !HasQueen(s)) return false;
                ants += n;
            }
            return true;
        }

        void Look()
        {
            s.Enqueue(new SetPace(1));
            s.Run(plan.SettleMinutes * 60L * ColonyClock.TicksPerSecond);
            watched.Add(Watch(s, plan.WatchMinutes, stop));
            s.Enqueue(new SetPace(Fast));
        }

        TrialResult Result(double survived, double dry, double famine)
        {
            var t = s.Tally;
            double over = t.Born + t.BroodLost;
            return new(survived, ants / Math.Max(1, hours), over == 0 ? 0 : t.Born / over, dry, famine,
                Mean(w => w.Busy), outside / Math.Max(1, looks), Mean(w => w.Variety), Mean(w => w.Individual), s.SoilDug / Math.Max(1.0, t.Born));
        }

        double Mean(Func<Watched, double> of) => watched.Count == 0 ? 0 : watched.Average(of);

        TrialResult Failed(double dry = 0, double famine = 0) => Result(hours / (double)plan.Hours, dry, famine);

        if (!Live(plan.GrowsUp)) return Failed();
        Look();

        var before = (Ants: Workers(s), Lost: Lost(s));
        s.Enqueue(new RemoveDish(s.Dishes[0].Id));
        if (!Live(plan.Dry, water: false, nice: false)) return Failed();
        int least = Workers(s);
        s.Enqueue(new AddDish(1, Terrarium.Dish + 0.5f, 90.5f));
        if (!Live(plan.Recovers)) return Failed();
        double dry = Held(before, Math.Min(least, Workers(s)), Lost(s));
        Look();

        before = (Workers(s), Lost(s));
        s.Enqueue(new SetNature(1, new Nature(0, 0)));
        if (!Live(plan.Famine, nice: false)) return Failed(dry);
        least = Workers(s);
        s.Enqueue(new SetNature(1, Nature.Default));
        if (!Live(plan.Recovers)) return Failed(dry);
        double famine = Held(before, Math.Min(least, Workers(s)), Lost(s));
        Look();
        return Result(1, dry, famine);
    }

    /// <summary>Half for losing nobody, half for not shrinking.</summary>
    static double Held((int Ants, long Lost) before, int least, long lost) =>
        (Math.Max(0, 1 - (lost - before.Lost) / (double)before.Ants) + Math.Min(1, least / (double)before.Ants)) / 2;

    static long Lost(ColonySim s) => s.Tally.Starved + s.Tally.DiedOfThirst + s.Tally.BroodLost;

    static int Workers(ColonySim s)
    {
        int n = 0;
        foreach (ref readonly var a in s.Ants) if (a.Caste is Caste.Worker or Caste.Major) n++;
        return n;
    }

    static bool HasQueen(ColonySim s)
    {
        foreach (ref readonly var a in s.Ants) if (a.Caste == Caste.Queen) return true;
        return false;
    }

    static double Outside(ColonySim s)
    {
        int all = 0, up = 0;
        foreach (ref readonly var a in s.Ants)
        {
            if (a.Caste is not (Caste.Worker or Caste.Major)) continue;
            all++;
            if (s.FindEnclosure(a.Enclosure)!.MaterialAt((int)a.X, (int)a.Y) != Material.Dug) up++;
        }
        return all == 0 ? 0 : up / (double)all;
    }

    readonly record struct Watched(double Busy, double Variety, double Individual);

    static readonly int Things = Enum.GetValues<Behaviour>().Length;

    static Watched Watch(ColonySim s, int minutes, CancellationToken stop)
    {
        const int every = 5;                                              // seconds
        var by = new Dictionary<long, double[]>();
        double busy = 0, all = 0;
        for (int i = 0; i < minutes * 60 / every; i++)
        {
            stop.ThrowIfCancellationRequested();
            s.Run(every * ColonyClock.TicksPerSecond);
            foreach (ref readonly var a in s.Ants)
            {
                if (a.Caste is not (Caste.Worker or Caste.Major)) continue;
                all++;
                if (a.Behaviour == Behaviour.Rest) continue;
                busy++;
                if (!by.TryGetValue(a.Id, out var did)) by[a.Id] = did = new double[Things];
                did[(int)a.Behaviour]++;
            }
        }
        if (all == 0) return default;

        // each ant counts the same, and only if it did something for long enough to say what it does
        var budgets = by.Values.Where(d => d.Sum() >= 20).Select(d => { double sum = d.Sum(); return d.Select(x => x / sum).ToArray(); }).ToList();
        if (budgets.Count < 5) return new(busy / all, 0, 0);
        var colony = Enumerable.Range(0, Things).Select(i => budgets.Average(b => b[i])).ToArray();
        double together = Entropy(colony), alone = budgets.Average(Entropy);
        return new(busy / all, together / Math.Log(Things - 1), together < 1e-9 ? 0 : 1 - alone / together);
    }

    static double Entropy(double[] shares) => -shares.Where(p => p > 0).Sum(p => p * Math.Log(p));
}
