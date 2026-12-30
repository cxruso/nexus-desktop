using System.Diagnostics;
using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.Persistence;
using NexusDesktop.Colony.Training;

const string usage = """
    Breeds ant colonies and keeps the best of each kind. Can be ended at any time with Ctrl+C and goes on from there
    when it is started again with the same folder.

      --folder <path>   where the results go (default: colony-training)
      --minutes <n>     begin no new generation after so long (default: until Ctrl+C)
      --threads <n>     how many colonies at once (default: all processors but one)
      --size <n>        colonies per generation (default: 3 per thread, at least 12)
      --seed <n>        for a new training: another seed gives other colonies (default 1)
      --quick           for a new training: very short trials, only to see that it works
    """;

string folder = "colony-training";
double minutes = double.PositiveInfinity;
int threads = Math.Max(1, Environment.ProcessorCount - 1), size = 0;
ulong seed = 1;
bool quick = false;
for (int i = 0; i < args.Length; i++)
{
    string? value = i + 1 < args.Length ? args[i + 1] : null;
    switch (args[i])
    {
        case "--folder" when value != null: folder = value; i++; break;
        case "--minutes" when double.TryParse(value, out minutes) && minutes > 0: i++; break;
        case "--threads" when int.TryParse(value, out threads) && threads is > 0 and <= 256: i++; break;
        case "--size" when int.TryParse(value, out size) && size is >= 4 and <= 10_000: i++; break;
        case "--seed" when ulong.TryParse(value, out seed): i++; break;
        case "--quick": quick = true; break;
        default: Console.Error.WriteLine(usage); return 1;
    }
}
if (size == 0) size = Math.Max(12, 3 * threads);

Directory.CreateDirectory(folder);
string file = Path.Combine(folder, "progress.json");
Progress progress;
try { progress = File.Exists(file) ? Progress.Load(file) : new Progress { Seed = seed, Quick = quick }; }
catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or IOException or ArgumentException)
{
    Console.Error.WriteLine($"{file} can't be used: {ex.Message}. It was left as it is.");
    return 1;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
var since = Stopwatch.StartNew();

Console.WriteLine(progress.Generation == 0 ? "A new training." : $"Going on after generation {progress.Generation}, {progress.Trials} trials.");
Console.WriteLine($"{size} colonies per generation, {threads} at once. Ctrl+C ends it; only the generation it is in is lost.");

var trainer = new Trainer(progress, size, threads);
var clock = new Stopwatch();
try
{
    while (!stop.IsCancellationRequested && since.Elapsed.TotalMinutes < minutes)
    {
        clock.Restart();
        int taken = trainer.Next(stop.Token);
        progress.Save(file);
        var best = progress.Archive.Count > 0 ? progress.Archive.Best : progress.Normal;
        Console.WriteLine($"generation {progress.Generation,4}  {clock.Elapsed.TotalSeconds,4:0} s  kept {taken,2}  kinds {progress.Archive.Count,2} of {Kind.Count}  best {best.Score:0.000} ({best.Runs.Count} trials)  normal {progress.Normal.Score:0.000} ({progress.Normal.Runs.Count})");
    }
}
catch (OperationCanceledException) { }

if (progress.Archive.Count == 0) { Console.WriteLine("No generation was finished, so there is nothing to show yet."); return 0; }
Report(progress);
Grow(progress, Path.Combine(folder, "kinds"));
return 0;

static void Report(Progress p)
{
    Console.WriteLine();
    Console.WriteLine($"{"",-46} score  living  watching  ants  busy  outside  variety  trials");
    foreach (var (name, c) in p.Archive.All.Select(c => (c.Kind.ToString(), c)).Prepend(("NORMAL: " + p.Normal.Kind, p.Normal)))
    {
        if (c.Runs.Count == 0) continue;
        Console.WriteLine($"{name,-46} {c.Score:0.000}   {c.Runs.Average(Score.LivesWell):0.00}     {c.Runs.Average(Score.GoodToWatch):0.00}     {c.Mean.Ants,4:0}  {c.Mean.Busy,4:0%}    {c.Mean.Outside,4:0%}     {c.Mean.Variety:0.00}     {c.Runs.Count,3}");
        var differs = Enum.GetValues<Trait>().Where(t => Math.Abs(c.Temperament[t] - Temperament.Default[t]) > 0.25f).OrderByDescending(t => Math.Abs(Math.Log2((c.Temperament[t] + 0.01) / (Temperament.Default[t] + 0.01))));
        if (c != p.Normal) Console.WriteLine($"    {string.Join(", ", differs.Take(6).Select(t => t == Trait.Individuality ? $"ants differ {c.Temperament[t]:0.0}" : $"{t} x{c.Temperament[t]:0.0}"))}");
    }
}

// a colony of each kind to look at in the viewer, grown up enough to show what it is like
static void Grow(Progress p, string folder)
{
    Directory.CreateDirectory(folder);
    // kinds from an earlier run that have no colony any more
    var kept = p.Archive.All.Select(c => c.Kind.FileName).ToHashSet();
    foreach (var kind in Kind.All.Where(k => !kept.Contains(k.FileName))) File.Delete(Path.Combine(folder, kind.FileName + ".nxcl"));
    Parallel.ForEach(p.Archive.All.ToList(), c =>
    {
        var s = Trial.Young(c.Temperament, 1, 20);
        s.Run(30L * 3600 / 20 * 20);
        s.Enqueue(new NexusDesktop.Colony.SetPace(10));
        s.Step();
        using var to = File.Create(Path.Combine(folder, c.Kind.FileName + ".nxcl"));
        ColonyFormat.Write(s, to);
    });
    Console.WriteLine();
    Console.WriteLine($"A colony of each kind is in {Path.GetFullPath(folder)}. Watch them with the viewer: --folder \"{Path.GetFullPath(folder)}\"");
}
