using System.Collections.Concurrent;
using NexusDesktop.Colony.Agents;

namespace NexusDesktop.Colony.Training;

/// <summary>
/// Generation after generation: new temperaments from the best of every kind, a trial for each, and the good ones are kept.
/// One that looks good is tried twice more before it is
/// kept, and those kept are tried again now and then: else the lucky would win.
/// The same seed always gives the same colonies, however many run at once.
/// </summary>
public sealed class Trainer(Progress progress, int size, int threads, TrialPlan? plan = null)
{
    /// <summary>The first ones are far apart, to have something of many kinds to begin with.</summary>
    const int FirstWild = 2;
    const int MoreTrials = 2;

    readonly TrialPlan _plan = plan ?? (progress.Quick ? TrialPlan.Quick : TrialPlan.Full);

    public Progress Progress => progress;

    /// <summary>One generation. Stopped in the middle it leaves everything as it was before.</summary>
    /// <returns>How many colonies were new or better than what there was of their kind.</returns>
    public int Next(CancellationToken stop = default)
    {
        var by = new Random(HashCode(progress.Seed, progress.Generation));
        long id = progress.NextId;
        var known = progress.Archive.All.ToList();

        // a quarter of the trials goes to those that have had the fewest so far
        var again = known.Append(progress.Normal).Where(c => c.Runs.Count < 12).OrderBy(c => c.Runs.Count).ThenBy(c => c.Id).Take(size / 4).ToList();
        if (progress.Normal.Runs.Count == 0 && !again.Contains(progress.Normal)) again.Insert(0, progress.Normal);
        var fresh = new List<Candidate>();
        while (again.Count + fresh.Count < size)
        {
            Temperament t;
            if (progress.Generation < FirstWild || known.Count == 0) t = Breeding.Mutant(Breeding.Mutant(Temperament.Default, by, 2), by, 2);
            else
            {
                t = known[by.Next(known.Count)].Temperament;
                if (known.Count > 1 && by.Next(3) == 0) t = Breeding.Child(t, known[by.Next(known.Count)].Temperament, by);
                t = Breeding.Mutant(t, by);
            }
            fresh.Add(new Candidate(id++, t));
        }

        var first = again.Concat(fresh).ToList();
        var results = Try(first, 0, stop);
        // nothing that is already kept may change before all of it is done
        for (int i = again.Count; i < first.Count; i++) first[i].Add(results[i]);
        var promising = fresh.Where(progress.Archive.Wants).SelectMany(c => Enumerable.Repeat(c, MoreTrials)).ToList();
        var more = Try(promising, first.Count, stop);

        for (int i = 0; i < again.Count; i++) again[i].Add(results[i]);
        for (int i = 0; i < promising.Count; i++) promising[i].Add(more[i]);
        progress.Archive.Sort();
        int taken = fresh.Where(c => c.Runs.Count > 1).OrderByDescending(c => c.Score).Count(progress.Archive.Offer);
        progress.NextId = id;
        progress.Trials += first.Count + promising.Count;
        progress.Generation++;
        return taken;
    }

    TrialResult[] Try(List<Candidate> who, int place, CancellationToken stop)
    {
        var results = new TrialResult[who.Count];
        Parallel.ForEach(Partitioner.Create(Enumerable.Range(0, who.Count), EnumerablePartitionerOptions.NoBuffering),
            new ParallelOptions { MaxDegreeOfParallelism = threads, CancellationToken = stop },
            i => results[i] = Trial.Run(who[i].Temperament, SeedOf(progress.Generation, place + i), _plan, stop));
        return results;
    }

    /// <summary>Every trial has its own grass, weather and luck, so nobody can get used to one.</summary>
    ulong SeedOf(int generation, int place) => progress.Seed * 1_000_003 + (ulong)generation * 100_003 + (ulong)place + 1;

    static int HashCode(ulong seed, int generation) => (int)(seed * 7919 + (ulong)generation * 104_729 & 0x7FFFFFFF);
}
