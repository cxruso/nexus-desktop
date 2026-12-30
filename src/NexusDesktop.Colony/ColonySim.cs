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
public sealed partial class ColonySim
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

    /// <summary>What its ants are inclined to, see <see cref="SetTemperament"/>.</summary>
    public Temperament Temperament { get; internal set; } = Temperament.Default;

    /// <summary>Set one to be able to look up why ants did what they did. It changes nothing in the colony.</summary>
    public Journal? Journal { get; set; }

    internal int NextEnclosureId { get; private set; } = 1;
    internal long NextAntId { get; private set; } = 1;
    internal long NextFoodId { get; private set; } = 1;

    public ColonySim(ulong seed) { Seed = seed; _world = Rng.For(seed, -2); }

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
        LookAround();
        var ants = CollectionsMarshal.AsSpan(_ants);
        // decide first, all from the same moment; then act
        foreach (ref var a in ants)
        {
            if (!ColonyClock.Decides(a.Id, Tick)) continue;
            var e = FindEnclosure(a.Enclosure)!;
            var senses = Senses.Of(a, e, _near, _around);
            var act = RuleAnts.Decide(ref a, senses, Tick, Temperament);
            Journal?.Note(a, Tick);
            Do(ref a, e, act, senses);
            Live(ref a, e);
            a.Dust = Math.Min(1, a.Dust + (senses.Underground ? Life.DustInside : Life.DustOutside) * ColonyClock.DecisionEvery * ColonyClock.TickSeconds);
            a.WantSpeed *= 1 - Life.DustSlows * a.Dust;
        }
        foreach (ref var a in ants)
        {
            var e = FindEnclosure(a.Enclosure)!;
            Motor.Act(ref a, e);
            // marks get weaker with every step; counted here, because a mark that is too strong anywhere leads home astray
            float less = 1 - a.Speed * ColonyClock.TickSeconds * (0.6931472f / MarkHalves);
            a.HomeMark *= less; a.FoodMark *= less;
        }

        DropFood();
        DropDishes();
        BuryTheDead();
        CarryAlong();

        Tick++;
        if (Tick % ColonyClock.TicksPerSecond == 0) StepLife();
        if (Tick % ColonyClock.ScentEvery == 0) foreach (var e in _enclosures) e.StepFields(climate: false);
        if (Tick % ColonyClock.ClimateEvery == 0) foreach (var e in _enclosures) e.StepFields(climate: true);
    }

    /// <summary>What an ant notices where it is. The other ants are as they were at the start of the last tick.</summary>
    public Senses? SensesOf(long antId)
    {
        foreach (ref readonly var a in Ants) if (a.Id == antId) return Senses.Of(a, FindEnclosure(a.Enclosure)!, _near, _around);
        return null;
    }

    /// <summary>
    /// Carries out what an ant decided, as far as it is possible: the rules of the world, whoever does the deciding.
    /// Also lets it leave its marks.
    /// </summary>
    void Do(ref Ant a, Enclosure e, AntAct act, in Senses senses)
    {
        int at = a.Target == 0 ? -1 : FindFood(a.Target);
        if (act != AntAct.Dig) a.DigDone = 0;
        // what it carried is not there any more: the dead crumble, a pupa becomes an ant
        if (a.Carries is Load.Corpse or Load.Brood && !IsHeld(a)) { a.Carries = Load.None; a.Fetches = 0; }
        if (a.Fetches != 0 && a.Carries == Load.None && a.Behaviour is not (Behaviour.ClearDead or Behaviour.MoveBrood or Behaviour.Groom or Behaviour.ShareFood or Behaviour.CheckBrood)) a.Fetches = 0;
        if (at < 0 || a.Carries != Load.None || senses.Food.Id != a.Target || a.Behaviour is Behaviour.Eat) { a.Target = 0; a.BusyUntil = 0; }

        if (act == AntAct.Claim && a.Target == 0 && a.Carries == Load.None && senses.Food.Id != 0 && FindFood(senses.Food.Id) is >= 0 and var wanted)
        {
            // asked again here: ants deciding in the same tick can't all have the last place
            ref int taken = ref CollectionsMarshal.GetValueRefOrAddDefault(_around.Claims, senses.Food.Id, out _);
            if (taken < Math.Min(_food[wanted].Loads, FoodItem.Places)) { taken++; a.Target = senses.Food.Id; a.TargetTick = Tick; }
        }
        else if (act == AntAct.Cut && at >= 0 && a.Carries == Load.None && Within(a, _food[at], CutReach))
        {
            if (a.BusyUntil == 0) a.BusyUntil = Tick + CutTicks;
            else if (Tick >= a.BusyUntil)
            {
                var f = _food[at];
                if (f.Loads > 1) _food[at] = f with { Loads = f.Loads - 1 }; else _food.RemoveAt(at);
                a.Carries = f.Kind == FoodKind.Sugar ? Load.Sugar : Load.Protein;
                // the more is left, the stronger the trail; for the last piece there is none
                a.FoodMark = a.FoundMark = f.Loads > 1 ? FullMark * Math.Clamp(f.Loads / 40f, 0.1f, 1) : 0;
                a.Target = 0; a.BusyUntil = 0;
            }
        }
        else if (act == AntAct.Dig && a.Carries == Load.None && senses.DigSpot.X != 0)
        {
            // a grain takes its time; the spot may change meanwhile
            if (a.DigDone == 0) a.DigDone = Tick + DigTicks;
            else if (Tick >= a.DigDone)
            {
                a.DigDone = 0;
                var (x, y) = senses.DigSpot;
                if (e.MaterialAt(x, y) == Material.Soil && e.SetMaterial(x, y, Material.Open))
                {
                    a.Carries = Load.Soil;
                    a.FoodMark = a.FoundMark = FullMark;
                    SoilDug++;
                    a.Dust = Math.Min(1, a.Dust + Life.DustPerGrain);
                }
            }
        }
        else if (act == AntAct.DropSoil && a.Carries == Load.Soil) DropSoil(ref a, e);
        else if (act == AntAct.Store && a.Carries is Load.Sugar or Load.Protein && Store(a))
        {
            a.Carries = Load.None;
            // the call for help is as strong as the find was big: what it still knows of that is where its mark started
            if (a.FoodMark > 0) e.TopUp(FieldId.Recruitment, a.X, a.Y, 4 * a.FoundMark / FullMark);
            a.FoodMark = 0;
        }
        else DoWithFood(ref a, act, senses);

        // whoever smells a stronger home mark than its own knows a shorter way now. Its own fades faster than the ones on the
        // ground, or ants that linger would renew an old mark for ever and it would lead others astray
        if (senses.AtHome && a.Caste != Caste.Queen) { a.HomeX = a.X; a.HomeY = a.Y; }
        a.HomeMark = senses.AtHome ? FullMark : Math.Max(a.HomeMark * HomeMarkFades, e.Read(FieldId.Home, a.X, a.Y));
        e.TopUp(FieldId.Home, a.X, a.Y, a.HomeMark);
        if (a.Carries != Load.None && a.FoodMark > 0) 
        {
            // also with time, and faster than the trail itself fades: or an ant looking about for a place to unload would
            // mark the nest stronger than the way to the food
            a.FoodMark *= FoodMarkFades;
            e.TopUp(a.Carries switch { Load.Water => FieldId.WaterTrail, Load.Soil => FieldId.Digging, _ => FieldId.FoodTrail }, a.X, a.Y, a.FoodMark);
        }
        if (a.Caste == Caste.Queen) e.TopUp(FieldId.BroodQueen, a.X, a.Y, FullMark);
    }

    /// <summary>The strength of a mark right at the nest or the food, and the cells after which it is half that.</summary>
    const float FullMark = 100, MarkHalves = 40;
    /// <summary>What is left of them after one decision, standing still: halved in 25 s, and in two minutes.</summary>
    static readonly float FoodMarkFades = MathF.Pow(0.5f, ColonyClock.DecisionEvery * ColonyClock.TickSeconds / 25),
        HomeMarkFades = MathF.Pow(0.5f, ColonyClock.DecisionEvery * ColonyClock.TickSeconds / 120);
    /// <summary>Cells.</summary>
    const float CutReach = 1.5f;
    const int CutTicks = 3 * ColonyClock.TicksPerSecond;

    const int DigTicks = 4 * ColonyClock.TicksPerSecond;
    /// <summary>One grain in so many adds to the mound; the rest trickles away between the grass, or it would grow over everything.</summary>
    const int GrainsPerCell = 4;

    /// <summary>Cells of soil dug by ants so far.</summary>
    public long SoilDug { get; internal set; }

    /// <summary>Lets go of a grain, if this is a place for it. Not on anybody, nor on food or a dish.</summary>
    void DropSoil(ref Ant a, Enclosure e)
    {
        int side = MathF.Cos(a.Heading) >= 0 ? 1 : -1;
        if (e.MaterialAt((int)a.X, (int)a.Y) != Material.Open || e.Settles((int)a.X + side, (int)a.Y) is not var (x, y))
        {
            // up a tree with it: it just falls and is lost
            if (Tick - a.BehaviourTick > 20 * ColonyClock.TicksPerSecond) LetGo(ref a);
            return;
        }
        foreach (var d in _dishes) if (d.Enclosure == e.Id && MathF.Abs(d.X - x) <= WaterDish.Half + 3) return;
        if (a.Rng.NextFloat() < 1f / GrainsPerCell)
        {
            foreach (ref readonly var other in Ants) if (other.Enclosure == e.Id && (int)other.X == x && (int)other.Y == y) return;
            foreach (var f in _food) if (f.Enclosure == e.Id && MathF.Abs(f.X - x) < 2 && MathF.Abs(f.Y - y) < 3) return;
            foreach (var c in _corpses) if (c.Enclosure == e.Id && MathF.Abs(c.X - x) < 2 && MathF.Abs(c.Y - y) < 3) return;
            foreach (ref readonly var b in Brood) if (b.Enclosure == e.Id && (int)b.X == x && (int)b.Y == y) return;
            e.SetMaterial(x, y, Material.Soil);
        }
        LetGo(ref a);
    }

    void LetGo(ref Ant a)
    {
        a.Carries = Load.None; a.FoodMark = 0;
        RuleAnts.AfterDropping(ref a, Tick);
    }

    int FindFood(long id) { for (int i = 0; i < _food.Count; i++) if (_food[i].Id == id) return i; return -1; }

    static bool Within(in Ant a, FoodItem f, float reach) =>
        f.Enclosure == a.Enclosure && (f.X - a.X) * (f.X - a.X) + (f.Y - a.Y) * (f.Y - a.Y) <= reach * reach;

    /// <summary>A pile of this kind within reach with room for so many more; -1 if there is none.</summary>
    int FindPile(int enclosure, float x, float y, FoodKind kind, int loads, long not)
    {
        for (int i = 0; i < _food.Count; i++)
        {
            var f = _food[i];
            if (f.Stored && f.Id != not && f.Enclosure == enclosure && f.Kind == kind && f.Loads + loads <= MaxLoads
                && (f.X - x) * (f.X - x) + (f.Y - y) * (f.Y - y) <= Senses.PileReach * Senses.PileReach) return i;
        }
        return -1;
    }

    /// <summary>Puts a load on a pile of its kind close by, or starts one. False when there is no room for another pile.</summary>
    bool Store(in Ant a)
    {
        var kind = a.Carries == Load.Sugar ? FoodKind.Sugar : FoodKind.Protein;
        int pile = FindPile(a.Enclosure, a.X, a.Y, kind, 1, 0);
        if (pile >= 0) { _food[pile] = _food[pile] with { Loads = _food[pile].Loads + 1 }; return true; }
        if (_food.Count >= MaxFoodItems) return false;
        _food.Add(new FoodItem(NextFoodId++, a.Enclosure, a.X, a.Y, kind, 1, Stored: true));
        return true;
    }

    /// <summary>Loads brought into the nest so far and still there.</summary>
    public int StoredLoads { get { int n = 0; foreach (var f in _food) if (f.Stored) n += f.Loads; return n; } }

    /// <summary>Food with nothing under it drops to the ground, through grass too. What was put on a plant stays there, like fruit.</summary>
    void DropFood()
    {
        for (int i = 0; i < _food.Count; i++)
        {
            var f = _food[i];
            var e = FindEnclosure(f.Enclosure)!;
            if (e.MaterialAt((int)f.X, (int)f.Y) is Material.Wood or Material.Leaf) continue;
            float y = f.Y;
            while (e.IsOpen(f.X, y + 1)) y++;
            if (y == f.Y) continue;
            _food[i] = f = f with { Y = y };
            // a load let go of at the ceiling joins the pile it lands by
            if (f.Stored && FindPile(f.Enclosure, f.X, f.Y, f.Kind, f.Loads, f.Id) is >= 0 and var pile)
            {
                int eaten = _food[pile].Eaten + f.Eaten, whole = eaten >= Life.BitesPerLoad ? 1 : 0;
                _food[pile] = _food[pile] with { Loads = _food[pile].Loads + f.Loads - whole, Eaten = eaten - whole * Life.BitesPerLoad };
                _food.RemoveAt(i--);
            }
        }
    }

    /// <summary>A dish always stands on something.</summary>
    void DropDishes()
    {
        for (int i = 0; i < _dishes.Count; i++)
        {
            var d = _dishes[i];
            var e = FindEnclosure(d.Enclosure)!;
            float y = d.Y;
            while (e.IsOpen(d.X, y + 1)) y++;
            if (y != d.Y) _dishes[i] = d with { Y = y };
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
                _enclosures.Add(new Enclosure(NextEnclosureId++, c.Width, c.Height, c.Climate, Seed));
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
                    // of all ages, or they would all die together
                    var a = NewAnt(c.Caste, c.Enclosure, c.X, c.Y);
                    var own = Rng.For(Seed, -1_000 - a.Id);
                    a.AgeHours = (c.Caste == Caste.Queen ? 0.02 : 0.75) * own.NextFloat() * a.LifeHours;
                    a.Energy = own.Range(0.6f, 1);
                    a.Water = own.Range(0.6f, 1);
                    _ants.Add(a);
                }
                return null;

            case AddDish c:
                if (FindEnclosure(c.Enclosure) is not { } watered) return NoEnclosure(c.Enclosure);
                if (!watered.IsOpen(c.X, c.Y)) return "a dish needs an open cell";
                if (_dishes.Count >= MaxDishes) return $"there are already {MaxDishes} dishes";
                _dishes.Add(new WaterDish(NextDishId++, c.Enclosure, c.X, c.Y, WaterDish.Full));
                return null;

            case FillDish c:
                int full = _dishes.FindIndex(d => d.Id == c.Dish);
                if (full < 0) return $"there is no dish {c.Dish}";
                _dishes[full] = _dishes[full] with { Sips = WaterDish.Full };
                return null;

            case RemoveDish c:
                return _dishes.RemoveAll(d => d.Id == c.Dish) > 0 ? null : $"there is no dish {c.Dish}";

            case SetPace c:
                if (c.Pace is not (>= 0 and <= MaxPace)) return $"the pace is 0 to {MaxPace}";
                Pace = c.Pace;
                return null;

            case SetTemperament c:
                Temperament = c.Temperament;
                return null;

            case SetNature c:
                if (FindEnclosure(c.Enclosure) is null) return NoEnclosure(c.Enclosure);
                if (!c.Nature.IsValid) return "impossible nature";
                _nature[c.Enclosure] = c.Nature;
                return null;

            default: return $"unknown command {command.GetType().Name}";
        }
    }

    Ant NewAnt(Caste caste, int enclosure, float x, float y)
    {
        var a = new Ant { Id = NextAntId++, Caste = caste, Enclosure = enclosure, X = x, Y = y, BornTick = Tick };
        a.Rng = Rng.For(Seed, a.Id);
        a.Heading = a.WantHeading = a.Rng.Range(0, MathF.Tau);
        a.HomeX = a.X; a.HomeY = a.Y;
        a.Eagerness = a.Rng.NextFloat();
        a.Behaviour = Behaviour.Rest; a.BehaviourTick = Tick;
        a.Health = a.Energy = a.Water = 1;
        a.Protein = caste == Caste.Queen ? 1 : 0;
        a.LifeHours = Life.Lifespan(caste) * (0.75 + 0.5 * Rng.For(Seed, -1_000_000_000 - a.Id).NextFloat());
        return a;
    }

    static string NoEnclosure(int id) => $"there is no enclosure {id}";

    void Fill(Enclosure e, SetMaterial c)
    {
        var occupied = new HashSet<(int, int)>();
        if (c.Material is Material.Soil or Material.Stone)
        {
            foreach (ref readonly var a in Ants) if (a.Enclosure == e.Id) occupied.Add(((int)a.X, (int)a.Y));
            foreach (var f in _food) if (f.Enclosure == e.Id) occupied.Add(((int)f.X, (int)f.Y));
            foreach (ref readonly var b in Brood) if (b.Enclosure == e.Id) occupied.Add(((int)b.X, (int)b.Y));
            foreach (var d in _corpses) if (d.Enclosure == e.Id) occupied.Add(((int)d.X, (int)d.Y));
            foreach (var d in _dishes) if (d.Enclosure == e.Id) occupied.Add(((int)d.X, (int)d.Y));
        }
        // clipped to the grid first, in long, so a huge rectangle neither overflows nor takes for ever
        long x0 = Math.Max(0, c.X), x1 = Math.Min(e.Width, (long)c.X + c.Width), y0 = Math.Max(0, c.Y), y1 = Math.Min(e.Height, (long)c.Y + c.Height);
        for (long y = y0; y < y1; y++)
            for (long x = x0; x < x1; x++)
                if (!occupied.Contains(((int)x, (int)y))) e.SetMaterial((int)x, (int)y, c.Material);
    }
}
