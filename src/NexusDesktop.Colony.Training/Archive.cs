using System.Text.Json;
using NexusDesktop.Colony.Agents;

namespace NexusDesktop.Colony.Training;

/// <summary>A temperament and everything it went through. One trial says little: luck plays a great part.</summary>
public sealed class Candidate(long id, Temperament temperament)
{
    /// <summary>How far the scores of one temperament are apart from trial to trial, as measured.</summary>
    const double Luck = 0.04;

    readonly List<TrialResult> _runs = new();

    public long Id { get; } = id;
    public Temperament Temperament { get; } = temperament;
    public IReadOnlyList<TrialResult> Runs => _runs;
    public TrialResult Mean { get; private set; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
    /// <summary>The average of its trials, less what may be luck: the fewer trials, the less it is trusted.</summary>
    public double Score { get; private set; }
    public Kind Kind => Kind.Of(Mean);

    public void Add(TrialResult run)
    {
        _runs.Add(run);
        Mean = TrialResult.Mean(_runs);
        Score = _runs.Average(Training.Score.Of) - Luck / Math.Sqrt(_runs.Count);
    }
}

/// <summary>What a colony is like to look at, however well it does: how much goes on above the ground, whether its ants are alike, and how much they dig.</summary>
public readonly record struct Kind(int Outside, int Individual, int Digs)
{
    public static readonly double[] OutsideFrom = [0.08, 0.13], IndividualFrom = [0.47], DigsFrom = [3];

    public static IEnumerable<Kind> All =>
        from o in Enumerable.Range(0, OutsideFrom.Length + 1) from i in Enumerable.Range(0, IndividualFrom.Length + 1) from d in Enumerable.Range(0, DigsFrom.Length + 1)
        select new Kind(o, i, d);

    public static int Count => All.Count();

    public static Kind Of(TrialResult r) => new(Step(r.Outside, OutsideFrom), Step(r.Individual, IndividualFrom), Step(r.Dug, DigsFrom));

    static int Step(double value, double[] from) => from.Count(f => value >= f);

    public override string ToString() => $"{new[] { "homely", "balanced", "outgoing" }[Outside]}, {new[] { "all-rounders", "specialists" }[Individual]}, {new[] { "small nest", "big nest" }[Digs]}";
    public string FileName => ToString().Replace(", ", "_").Replace(' ', '-');
}

/// <summary>The best colony found so far of each kind. So a quiet colony never has to beat a busy one, and there is something to choose from.</summary>
public sealed class Archive
{
    readonly Dictionary<Kind, Candidate> _best = new();

    public IEnumerable<Candidate> All => _best.OrderBy(b => (b.Key.Outside, b.Key.Individual, b.Key.Digs)).Select(b => b.Value);
    public int Count => _best.Count;
    public Candidate Best => _best.Values.MaxBy(c => (c.Score, -c.Id)) ?? throw new InvalidOperationException("the archive is empty");

    /// <summary>Whether it would be taken, going by what is known of it so far.</summary>
    public bool Wants(Candidate c) => c.Runs.Count > 0 && c.Mean.Survived == 1 && !(_best.TryGetValue(c.Kind, out var other) && other != c && other.Score >= c.Score);

    /// <summary>Takes it if it survived and is the best of its kind. True if it was taken.</summary>
    public bool Offer(Candidate c)
    {
        if (!Wants(c)) return false;
        _best[c.Kind] = c;
        return true;
    }

    /// <summary>To be called after more trials of colonies that are in here: each goes to where it belongs now, if it is good enough there.</summary>
    public void Sort()
    {
        var all = All.ToList();
        _best.Clear();
        foreach (var c in all) Offer(c);
    }
}

/// <summary>How far the training has come. In a file, so that it can go on another day.</summary>
public sealed class Progress
{
    public ulong Seed { get; init; }
    public bool Quick { get; init; }
    public int Generation { get; set; }
    public long NextId { get; set; } = 1;
    public long Trials { get; set; }
    public Archive Archive { get; } = new();
    /// <summary>The hand-written rules as they are: what the others are compared with.</summary>
    public Candidate Normal { get; set; } = new(0, Temperament.Default);

    sealed record SavedCandidate(long Id, Dictionary<Trait, float> Temperament, List<TrialResult> Runs);
    sealed record Saved(int Format, ulong Seed, bool Quick, int Generation, long NextId, long Trials, SavedCandidate Normal, List<SavedCandidate> Best);

    /// <summary>Changes whenever results can't be compared with older ones any more: other rules, trials or scores.</summary>
    const int Format = 2;
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    /// <summary>First beside it, then over it: there is always a whole file.</summary>
    public void Save(string path)
    {
        var saved = new Saved(Format, Seed, Quick, Generation, NextId, Trials, Pack(Normal), Archive.All.Select(Pack).ToList());
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(saved, Json));
        File.Move(path + ".new", path, overwrite: true);
    }

    public static Progress Load(string path)
    {
        var s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("the file is empty");
        if (s.Format != Format) throw new InvalidDataException("it was made by another version of the training; use another folder");
        var p = new Progress { Seed = s.Seed, Quick = s.Quick, Generation = s.Generation, NextId = s.NextId, Trials = s.Trials, Normal = Unpack(s.Normal) };
        foreach (var c in s.Best) p.Archive.Offer(Unpack(c));
        return p;
    }

    static SavedCandidate Pack(Candidate c) => new(c.Id, Enum.GetValues<Trait>().ToDictionary(t => t, t => c.Temperament[t]), c.Runs.ToList());

    static Candidate Unpack(SavedCandidate s)
    {
        var t = Temperament.Default;
        foreach (var (trait, value) in s.Temperament) t = t.With(trait, value);
        var c = new Candidate(s.Id, t);
        foreach (var r in s.Runs) c.Add(r);
        return c;
    }
}
