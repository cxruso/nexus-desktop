using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony;

/// <summary>
/// One colony and everything around it. The same seed and the same commands at the same ticks always give the same
/// colony (on one machine and one build).
/// One thread owns it: that thread alone calls <see cref="Step"/>, reads the state and saves. Only
/// <see cref="Enqueue"/> may be called from anywhere.
/// </summary>
public sealed class ColonySim
{
    public const int MaxAnts = 20_000, MaxEnclosures = 64, MaxFoodItems = 10_000, MaxLoads = 100_000;
    /// <summary>In all enclosures together: about 150 MB of cells.</summary>
    public const long MaxCells = 4L * 1024 * 1024;

    readonly List<Enclosure> _enclosures = new();
    readonly List<Ant> _ants = new();
    readonly List<FoodItem> _food = new();
    readonly ConcurrentQueue<ColonyCommand> _queue = new();
    readonly List<LoggedCommand> _log = new();
    readonly SpatialHash _near = new();

    public ulong Seed { get; }
    /// <summary>Ticks done so far.</summary>
    public long Tick { get; private set; }
    public double Seconds => Tick / (double)ColonyClock.TicksPerSecond;

    public IReadOnlyList<Enclosure> Enclosures => _enclosures;
    /// <summary>In order of id, oldest first. Valid until the next <see cref="Step"/>.</summary>
    public ReadOnlySpan<Ant> Ants => CollectionsMarshal.AsSpan(_ants);
    public IReadOnlyList<FoodItem> Food => _food;

    /// <summary>
    /// Every command applied since this object was made (new or loaded). A save and the log after it give the same
    /// colony again, see <see cref="Replay"/>.
    /// </summary>
    public IReadOnlyList<LoggedCommand> Log => _log;

    /// <summary>Told about a command that could not be applied, and why. Called on the thread that calls <see cref="Step"/>.</summary>
    public Action<ColonyCommand, string>? Refused { get; set; }

    internal int NextEnclosureId { get; private set; } = 1;
    internal long NextAntId { get; private set; } = 1;
    internal long NextFoodId { get; private set; } = 1;

    public ColonySim(ulong seed) => Seed = seed;

    /// <summary>From a saved colony; the caller has checked the parts.</summary>
    internal ColonySim(ulong seed, long tick, int nextEnclosure, long nextAnt, long nextFood,
        IEnumerable<Enclosure> enclosures, IEnumerable<Ant> ants, IEnumerable<FoodItem> food) : this(seed)
    {
        Tick = tick; NextEnclosureId = nextEnclosure; NextAntId = nextAnt; NextFoodId = nextFood;
        _enclosures.AddRange(enclosures); _ants.AddRange(ants); _food.AddRange(food);
    }

    /// <summary>Queues a change; it happens at the start of the next tick. May be called from any thread.</summary>
    public void Enqueue(ColonyCommand command) => _queue.Enqueue(command ?? throw new ArgumentNullException(nameof(command)));

    public Enclosure? FindEnclosure(int id)
    {
        foreach (var e in _enclosures) if (e.Id == id) return e;
        return null;
    }

    /// <summary>Moves the colony one tick (1/20 s of its time) forward.</summary>
    public void Step()
    {
        // only what is queued now: a caller that keeps adding must not hold up the tick
        for (int n = _queue.Count; n > 0 && _queue.TryDequeue(out var c); n--)
        {
            _log.Add(new(Tick, c));
            if (Apply(c) is string problem) Refused?.Invoke(c, problem);
        }

        _near.Rebuild(_enclosures, Ants);
        var ants = CollectionsMarshal.AsSpan(_ants);
        // decide first, all from the same moment; then act
        foreach (ref var a in ants)
        {
            if (!ColonyClock.Decides(a.Id, Tick)) continue;
            var senses = Senses.Of(a, FindEnclosure(a.Enclosure)!, _near);
            Stroll.Decide(ref a, senses, Tick);
        }
        foreach (ref var a in ants)
        {
            var e = FindEnclosure(a.Enclosure)!;
            Motor.Act(ref a, e);
            if (ColonyClock.Decides(a.Id, Tick)) Stroll.Mark(a, e);
        }

        DropFood();

        Tick++;
        if (Tick % ColonyClock.ScentEvery == 0) foreach (var e in _enclosures) e.StepFields(climate: false);
        if (Tick % ColonyClock.ClimateEvery == 0) foreach (var e in _enclosures) e.StepFields(climate: true);
    }

    /// <summary>What an ant notices where it is. The other ants are as they were at the start of the last tick.</summary>
    public Senses? SensesOf(long antId)
    {
        foreach (ref readonly var a in Ants) if (a.Id == antId) return Senses.Of(a, FindEnclosure(a.Enclosure)!, _near);
        return null;
    }

    /// <summary>Food with nothing under it falls, one cell a tick.</summary>
    void DropFood()
    {
        for (int i = 0; i < _food.Count; i++)
        {
            var f = _food[i];
            if (FindEnclosure(f.Enclosure)!.IsOpen(f.X, f.Y + 1)) _food[i] = f with { Y = f.Y + 1 };
        }
    }

    public void Run(long ticks) { for (long i = 0; i < ticks; i++) Step(); }

    /// <summary>
    /// Runs <paramref name="start"/> (a new colony, or a loaded save) to a tick, applying the commands at the ticks
    /// they were first applied in.
    /// </summary>
    public static void Replay(ColonySim start, IEnumerable<LoggedCommand> log, long untilTick)
    {
        foreach (var (tick, command) in log)
        {
            if (tick < start.Tick) throw new ArgumentException($"the log has a command at tick {tick}, but the colony is already at {start.Tick}");
            if (tick >= untilTick) break;
            start.Run(tick - start.Tick);
            start.Enqueue(command);
        }
        start.Run(untilTick - start.Tick);
    }

    /// <summary>Applies one command, or returns why it can't be. Nothing is changed in that case.</summary>
    string? Apply(ColonyCommand command)
    {
        switch (command)
        {
            case AddEnclosure c:
                if (!Enclosure.SizeOk(c.Width, c.Height)) return $"an enclosure is {Enclosure.MinSize} to {Enclosure.MaxSize} cells wide and high";
                if (!c.Climate.IsValid) return "impossible climate";
                if (_enclosures.Count >= MaxEnclosures) return $"there are already {MaxEnclosures} enclosures";
                if (_enclosures.Sum(e => (long)e.Width * e.Height) + (long)c.Width * c.Height > MaxCells) return $"all enclosures together have at most {MaxCells} cells";
                _enclosures.Add(new Enclosure(NextEnclosureId++, c.Width, c.Height, c.Climate));
                return null;

            case SetClimate c:
                if (FindEnclosure(c.Enclosure) is not { } climateOf) return NoEnclosure(c.Enclosure);
                if (!c.Climate.IsValid) return "impossible climate";
                climateOf.SetClimate(c.Climate);
                return null;

            case SetMaterial c:
                if (FindEnclosure(c.Enclosure) is not { } dug) return NoEnclosure(c.Enclosure);
                if (c.Material is Material.Glass || !Enum.IsDefined(c.Material)) return "glass and unknown materials can't be placed";
                if (c.Width <= 0 || c.Height <= 0) return "an empty rectangle";
                Fill(dug, c);
                return null;

            case AddFood c:
                if (FindEnclosure(c.Enclosure) is not { } fed) return NoEnclosure(c.Enclosure);
                if (!fed.IsOpen(c.X, c.Y)) return "food needs an open cell";
                if (!Enum.IsDefined(c.Kind)) return "unknown kind of food";
                if (c.Loads is < 1 or > MaxLoads) return $"food has 1 to {MaxLoads} loads";
                if (_food.Count >= MaxFoodItems) return $"there are already {MaxFoodItems} pieces of food";
                _food.Add(new FoodItem(NextFoodId++, c.Enclosure, c.X, c.Y, c.Kind, c.Loads));
                return null;

            case AddAnts c:
                if (FindEnclosure(c.Enclosure) is not { } home) return NoEnclosure(c.Enclosure);
                if (!home.IsOpen(c.X, c.Y)) return "ants need an open cell";
                if (!Enum.IsDefined(c.Caste)) return "unknown caste";
                if (c.Count < 1 || c.Count > MaxAnts - _ants.Count) return $"a colony has at most {MaxAnts} ants";
                for (int i = 0; i < c.Count; i++)
                {
                    var a = new Ant { Id = NextAntId++, Caste = c.Caste, Enclosure = c.Enclosure, X = c.X, Y = c.Y, BornTick = Tick };
                    a.Rng = Rng.For(Seed, a.Id);
                    a.Heading = a.WantHeading = a.Rng.Range(0, MathF.Tau);
                    a.BehaviourTick = Tick;
                    _ants.Add(a);
                }
                return null;

            default: return $"unknown command {command.GetType().Name}";
        }
    }

    static string NoEnclosure(int id) => $"there is no enclosure {id}";

    void Fill(Enclosure e, SetMaterial c)
    {
        var occupied = new HashSet<(int, int)>();
        if (c.Material is not (Material.Open or Material.Dug))
        {
            foreach (ref readonly var a in Ants) if (a.Enclosure == e.Id) occupied.Add(((int)a.X, (int)a.Y));
            foreach (var f in _food) if (f.Enclosure == e.Id) occupied.Add(((int)f.X, (int)f.Y));
        }
        // clipped to the grid first, in long, so a huge rectangle neither overflows nor takes for ever
        long x0 = Math.Max(0, c.X), x1 = Math.Min(e.Width, (long)c.X + c.Width), y0 = Math.Max(0, c.Y), y1 = Math.Min(e.Height, (long)c.Y + c.Height);
        for (long y = y0; y < y1; y++)
            for (long x = x0; x < x1; x++)
                if (!occupied.Contains(((int)x, (int)y))) e.SetMaterial((int)x, (int)y, c.Material);
    }
}
