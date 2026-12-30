using System.Runtime.InteropServices;
using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony;

/// <summary>Hunger, eggs, brood, age and death, and what the terrarium gives by itself.</summary>
public sealed partial class ColonySim
{
    public const int MaxBrood = 5_000, MaxCorpses = 5_000;
    public const float MaxPace = 1_000;

    readonly List<Brood> _brood = new();
    readonly List<Corpse> _corpses = new();
    readonly Surroundings _around = new();
    readonly List<WaterDish> _dishes = new();
    readonly SortedDictionary<int, Nature> _nature = new();
    Rng _world;
    Tally _tally;
    bool _someoneDied;

    /// <summary>
    /// How fast life goes: 1 as in <see cref="Life"/>, 0 not at all (nobody gets hungry, older or born). A new colony
    /// starts at 0, see <see cref="SetPace"/>. Walking and scents are not affected.
    /// </summary>
    public float Pace { get; private set; }
    public ReadOnlySpan<Brood> Brood => CollectionsMarshal.AsSpan(_brood);
    public IReadOnlyList<Corpse> Corpses => _corpses;
    public Tally Tally => _tally;
    public IReadOnlyDictionary<int, Nature> Nature => _nature;
    public IReadOnlyList<WaterDish> Dishes => _dishes;
    internal long NextBroodId { get; private set; } = 1;
    internal long NextDishId { get; private set; } = 1;
    public const int MaxDishes = 100;
    internal Rng World => _world;

    internal void LoadLife(float pace, long nextBrood, Rng world, Tally tally, IEnumerable<Brood> brood, IEnumerable<Corpse> corpses, IEnumerable<KeyValuePair<int, Nature>> nature, long nextDish, IEnumerable<WaterDish> dishes)
    {
        NextDishId = nextDish; _dishes.AddRange(dishes);
        Pace = pace; NextBroodId = nextBrood; _world = world; _tally = tally;
        _brood.AddRange(brood); _corpses.AddRange(corpses);
        foreach (var (id, n) in nature) _nature[id] = n;
    }

    /// <summary>What ants can notice of food, brood and the queen; the same for all of them in one tick.</summary>
    void LookAround()
    {
        _around.Clear();
        _around.Food = _food; _around.Dishes = _dishes;
        foreach (var f in _food) if (f.Stored) _around.Lying.Add((f.Enclosure, f.X, f.Y));
        foreach (ref readonly var b in Brood)
        {
            if (b.CarriedBy != 0) { _around.Held[b.CarriedBy] = b.Stage; continue; }
            _around.Lying.Add((b.Enclosure, b.X, b.Y));
            if (b.Care < Life.WantsCareBelow) _around.Neglected.Add((b.Id, b.Enclosure, b.X, b.Y));
            if (b.Stage == Stage.Pupa) _around.Pupae.Add((b.Enclosure, b.X, b.Y));
            if (IsMisplaced(b)) _around.Misplaced.Add((b.Id, b.Enclosure, b.X, b.Y));
            if (b.Hungry) _around.HungryLarvae.Add((b.Id, b.Enclosure, b.X, b.Y));
            if (b.Thirsty) _around.Thirsty.Add((-b.Id, b.Enclosure, b.X, b.Y, false));
        }
        foreach (var c in _corpses)
            if (c.CarriedBy == 0) _around.Dead.Add((c.AntId, c.Enclosure, c.X, c.Y, FindEnclosure(c.Enclosure)!.MaterialAt((int)c.X, (int)c.Y) == Material.Dug));
        foreach (ref readonly var a in Ants)
        {
            if (a.Fetches != 0) _around.Fetched.Add(a.Fetches);
            _around.Ants.Add((a.Id, a.X, a.Y, a.Dust, a.Energy, a.Behaviour == Behaviour.Rest && a.Speed < 1));
            bool dry = a.Water < Life.TakesWaterBelow;
            if (dry) _around.Thirsty.Add((a.Id, a.Enclosure, a.X, a.Y, a.Caste == Caste.Queen));
            _around.Dry.Add((byte)(!dry ? 0 : a.Caste == Caste.Queen ? 100 : 1));
            if (a.Target != 0) CollectionsMarshal.GetValueRefOrAddDefault(_around.Claims, a.Target, out _)++;
            if (a.Tends != 0) CollectionsMarshal.GetValueRefOrAddDefault(_around.Tended, a.Tends, out _)++;
            if (a.Caste != Caste.Queen) continue;
            // what she lacks most first
            bool protein = a.Protein < Life.QueenHungryBelow, sugar = a.Energy < Life.QueenHungryBelow;
            if (protein && a.Protein <= a.Energy) _around.HungryQueens.Add((a.Id, a.Enclosure, a.X, a.Y, FoodKind.Protein));
            if (sugar) _around.HungryQueens.Add((a.Id, a.Enclosure, a.X, a.Y, FoodKind.Sugar));
            if (protein && a.Protein > a.Energy) _around.HungryQueens.Add((a.Id, a.Enclosure, a.X, a.Y, FoodKind.Protein));
        }
    }

    /// <summary>
    /// In the light or outside; an egg or larva away from the queen, who is where they are fed; a pupa in the crowd around her.
    /// Without a queen there is no right place.
    /// </summary>
    bool IsMisplaced(in Brood b)
    {
        var e = FindEnclosure(b.Enclosure)!;
        if (!e.HasAny(FieldId.BroodQueen)) return false;
        float scent = e.Read(FieldId.BroodQueen, b.X, b.Y), queen = scent / (scent + 1);
        if (e.LightAt(b.X, b.Y) > 0.02f) return true;
        return b.Stage == Stage.Pupa ? queen > 0.3f : queen < 0.3f;
    }

    /// <summary>Whoever carries somebody takes it along; when one of the two is gone, that is over.</summary>
    void CarryAlong()
    {
        for (int i = 0; i < _corpses.Count; i++)
        {
            var c = _corpses[i];
            if (c.CarriedBy == 0) continue;
            int by = FindAnt(c.CarriedBy);
            if (by < 0 || _ants[by].Fetches != -c.AntId || _ants[by].Carries != Load.Corpse) c.CarriedBy = 0; else { c.X = _ants[by].X; c.Y = _ants[by].Y; }
            _corpses[i] = c;
        }
        foreach (ref var b in CollectionsMarshal.AsSpan(_brood))
        {
            if (b.CarriedBy == 0) continue;
            int by = FindAnt(b.CarriedBy);
            if (by < 0 || _ants[by].Fetches != b.Id || _ants[by].Carries != Load.Brood) b.CarriedBy = 0; else { b.X = _ants[by].X; b.Y = _ants[by].Y; }
        }
    }

    bool IsHeld(in Ant a)
    {
        if (a.Carries == Load.Corpse) { foreach (var c in _corpses) if (c.AntId == -a.Fetches) return c.CarriedBy == a.Id; return false; }
        foreach (ref readonly var b in Brood) if (b.Id == a.Fetches) return b.CarriedBy == a.Id;
        return false;
    }

    /// <summary>By id, in which order they are; -1 if there is none.</summary>
    int FindAnt(long id)
    {
        int low = 0, high = _ants.Count - 1;
        while (low <= high)
        {
            int middle = (low + high) / 2;
            long there = _ants[middle].Id;
            if (there == id) return middle;
            if (there < id) low = middle + 1; else high = middle - 1;
        }
        return -1;
    }

    /// <summary>Takes up the dead ant or the brood it has come for.</summary>
    void PickUp(ref Ant a)
    {
        if (a.Carries != Load.None) return;
        if (a.Fetches < 0)
        {
            long id = -a.Fetches;
            int i = _corpses.FindIndex(c => c.AntId == id);
            if (i < 0 || _corpses[i].CarriedBy != 0 || !Near(a, _corpses[i].Enclosure, _corpses[i].X, _corpses[i].Y)) { a.Fetches = 0; return; }
            _corpses[i] = _corpses[i] with { CarriedBy = a.Id };
            a.Carries = Load.Corpse;
            a.Dust = Math.Min(1, a.Dust + Life.DustOfTheDead);
        }
        else
            foreach (ref var b in CollectionsMarshal.AsSpan(_brood))
            {
                if (b.Id != a.Fetches) continue;
                if (b.CarriedBy != 0 || !Near(a, b.Enclosure, b.X, b.Y)) { a.Fetches = 0; return; }
                b.CarriedBy = a.Id;
                a.Carries = Load.Brood;
                break;
            }
        a.FoodMark = 0;
        a.BehaviourTick = Tick;
    }

    /// <summary>Eating, fetching bites and feeding. True when the act was one of those.</summary>
    bool DoWithFood(ref Ant a, AntAct act, in Senses s)
    {
        switch (act)
        {
            case AntAct.Eat:
                if (a.Carries == Load.None && Bite(a, s.Meal.Id, FoodKind.Sugar)) a.Energy = Math.Min(1, a.Energy + Life.BiteFillsAnt);
                return true;

            case AntAct.TakeSugar or AntAct.TakeProtein:
                var kind = act == AntAct.TakeSugar ? FoodKind.Sugar : FoodKind.Protein;
                if (a.Carries == Load.None && Bite(a, kind == FoodKind.Sugar ? s.SugarPile.Id : s.ProteinPile.Id, kind)) a.Carries = kind == FoodKind.Sugar ? Load.SugarBite : Load.ProteinBite;
                return true;

            case AntAct.PutBack:
                int pile = a.Carries is Load.SugarBite or Load.ProteinBite ? FindPile(a.Enclosure, a.X, a.Y, a.Carries == Load.SugarBite ? FoodKind.Sugar : FoodKind.Protein, 0, 0) : -1;
                if (pile >= 0 && _food[pile].Eaten > 0) _food[pile] = _food[pile] with { Eaten = _food[pile].Eaten - 1 };
                a.Carries = Load.None;
                return true;

            case AntAct.Feed:
                if (a.Tends > 0 && a.Carries == Load.ProteinBite)
                {
                    foreach (ref var b in CollectionsMarshal.AsSpan(_brood))
                    {
                        if (b.Id != a.Tends) continue;
                        if (b.Stage != Stage.Larva || !Near(a, b.Enclosure, b.X, b.Y)) break;
                        b.Fed = Math.Min(1, b.Fed + Life.BiteFillsLarva);
                        a.Carries = Load.None;
                        break;
                    }
                }
                else if (a.Tends < 0 && a.Carries is Load.SugarBite or Load.ProteinBite)
                {
                    foreach (ref var q in CollectionsMarshal.AsSpan(_ants))
                    {
                        if (q.Id != -a.Tends) continue;
                        if (!Near(a, q.Enclosure, q.X, q.Y)) break;
                        if (a.Carries == Load.SugarBite) q.Energy = Math.Min(1, q.Energy + Life.BiteFillsQueen); else q.Protein = Math.Min(1, q.Protein + Life.BiteProtein);
                        a.Carries = Load.None;
                        break;
                    }
                }
                a.Tends = 0;
                return true;

            case AntAct.Draw:
                for (int i = 0; i < _dishes.Count; i++)
                {
                    var d = _dishes[i];
                    if (d.Id != s.Water.Id || d.Sips < 1) continue;
                    float drinks = Math.Min(d.Sips, (1 - a.Water) / Life.SipFillsAnt);
                    a.Water = Math.Min(1, a.Water + drinks * Life.SipFillsAnt);
                    float left = d.Sips - drinks;
                    if (left >= Life.SipsPerDroplet && a.Caste is Caste.Worker or Caste.Major)
                    {
                        left -= Life.SipsPerDroplet;
                        a.Carries = Load.Water; a.Sips = Life.SipsPerDroplet; a.FoodMark = a.FoundMark = FullMark;
                    }
                    else a.Behaviour = Behaviour.Rest;
                    _dishes[i] = d with { Sips = left };
                    break;
                }
                return true;

            case AntAct.GiveSip:
                if (a.Carries != Load.Water) return true;
                bool given = false;
                if (s.Thirsty.Id > 0)
                {
                    foreach (ref var other in CollectionsMarshal.AsSpan(_ants))
                        if (other.Id == s.Thirsty.Id && Near(a, other.Enclosure, other.X, other.Y)) { other.Water = Math.Min(1, other.Water + Life.SipFillsAnt); given = true; }
                }
                else
                    foreach (ref var b in CollectionsMarshal.AsSpan(_brood))
                        if (b.Id == -s.Thirsty.Id && Near(a, b.Enclosure, b.X, b.Y)) { b.Water = 1; given = true; }
                if (given && --a.Sips == 0) a.Carries = Load.None;
                return true;

            case AntAct.CleanSelf:
                a.Dust = Math.Max(Math.Min(a.Dust, Life.OutOfReach), a.Dust - Life.CleansSelf);
                return true;

            case AntAct.CleanOther or AntAct.PassFood:
                int nestmate = FindAnt(a.Fetches);
                if (nestmate < 0 || a.Fetches == a.Id || !Near(a, _ants[nestmate].Enclosure, _ants[nestmate].X, _ants[nestmate].Y)) return true;
                ref var friend = ref CollectionsMarshal.AsSpan(_ants)[nestmate];
                if (act == AntAct.CleanOther) friend.Dust = Math.Max(0, friend.Dust - Life.CleansOther);
                else if (a.Energy - friend.Energy > Life.SharesFrom)
                {
                    float part = Math.Min(Life.FoodPassedOn, 1 - friend.Energy);
                    a.Energy -= part; friend.Energy += part;
                    a.Behaviour = Behaviour.Rest; a.BehaviourTick = Tick; a.Fetches = 0;
                }
                return true;

            case AntAct.Care:
                foreach (ref var b in CollectionsMarshal.AsSpan(_brood))
                    if (b.Id == a.Fetches && Near(a, b.Enclosure, b.X, b.Y))
                    {
                        // up to four seconds, then it is done
                        b.Care += Life.WantsCareBelow / 20;
                        if (b.Care >= Life.WantsCareBelow) b.Care = 1;
                    }
                return true;

            case AntAct.PickUp:
                PickUp(ref a);
                return true;

            case AntAct.LayDown:
                if (a.Carries is Load.Corpse or Load.Brood) { a.Carries = Load.None; a.Fetches = 0; a.Behaviour = Behaviour.Rest; a.BehaviourTick = Tick; }
                return true;

            case AntAct.PutWaterDown:
                if (a.Carries == Load.Water) { a.Carries = Load.None; a.Sips = 0; }
                return true;

            default: return false;
        }
    }

    static bool Near(in Ant a, int enclosure, float x, float y) =>
        a.Enclosure == enclosure && (a.X - x) * (a.X - x) + (a.Y - y) * (a.Y - y) <= CutReach * CutReach;

    /// <summary>Takes one bite of a piece of food or a pile the ant is at.</summary>
    bool Bite(in Ant a, long foodId, FoodKind kind)
    {
        int i = foodId == 0 ? -1 : FindFood(foodId);
        if (i < 0 || _food[i].Kind != kind || !Within(a, _food[i], CutReach)) return false;
        var f = _food[i];
        if (f.Eaten + 1 < Life.BitesPerLoad) _food[i] = f with { Eaten = f.Eaten + 1 };
        else if (f.Loads > 1) _food[i] = f with { Loads = f.Loads - 1, Eaten = 0 };
        else _food.RemoveAt(i);
        return true;
    }

    /// <summary>One decision's worth of hunger, age and, for a queen, eggs.</summary>
    void Live(ref Ant a, Enclosure e)
    {
        if (Pace <= 0 || a.Health <= 0) return;
        double hours = Pace * ColonyClock.DecisionEvery * (double)ColonyClock.TickSeconds / 3600;
        a.AgeHours += hours;
        double full = a.Caste == Caste.Queen ? Life.QueenHours : a.Speed > 0.5f ? Life.WalkingHours : Life.RestingHours;
        a.Energy = (float)Math.Max(0, a.Energy - hours / full);
        a.Water = (float)Math.Max(0, a.Water - hours / (a.Caste == Caste.Queen ? Life.QueenDryHours : Life.DryHours));
        if (a.Water <= 0) a.WantSpeed *= Life.DrySpeed;
        a.Health = (float)Math.Min(1, a.Health + (a.Energy <= 0 ? -hours / Life.WeakeningHours : a.Water <= 0 ? -hours / Life.DiesOfThirstHours : hours / Life.WeakeningHours));
        if (a.AgeHours >= a.LifeHours) { a.Health = 0; a.Thought = new(Reason.DiedOld, Cue.None, (float)a.AgeHours); }
        else if (a.Health <= 0) { a.Health = 0; a.Thought = new(a.Energy <= 0 ? Reason.Starved : Reason.DiedOfThirst, Cue.None, (float)a.AgeHours); }
        if (a.Health <= 0) { _someoneDied = true; return; }

        if (a.Caste != Caste.Queen || a.Protein < Life.EggProtein || a.Energy < 0.2f || a.Water <= 0 || _brood.Count >= MaxBrood) return;
        // she lays less when larvae around her go hungry, and nothing when a third do: more mouths would only make it worse
        int larvae = 0, hungry = 0;
        foreach (ref readonly var b in Brood)
            if (b.Stage == Stage.Larva && b.Enclosure == a.Enclosure && MathF.Abs(b.X - a.X) < Senses.NestReach && MathF.Abs(b.Y - a.Y) < Senses.NestReach)
            { larvae++; if (b.Fed < 0.3f) hungry++; }
        float ease = larvae == 0 ? 1 : Math.Max(0, 1 - 3 * hungry / (float)larvae);
        a.EggReady += hours * Life.EggsPerHour * a.Protein * Math.Min(1, 1.5 * a.Energy) * ease * Life.Warmth(e.Read(FieldId.Temperature, a.X, a.Y));
        if (a.EggReady < 1) return;
        a.EggReady = 0;
        a.Protein -= Life.EggProtein;
        float x = a.X + a.Rng.Range(-7, 7);
        if (!e.IsOpen(x, a.Y) || e.MaterialAt((int)x, (int)a.Y) != e.MaterialAt((int)a.X, (int)a.Y)) x = a.X;
        float kindOf = a.Rng.NextFloat();
        _brood.Add(new Brood { Id = NextBroodId++, Enclosure = a.Enclosure, X = x, Y = a.Y, Caste = kindOf < 0.06f ? Caste.Soldier : kindOf < 0.14f ? Caste.Major : Caste.Worker });
        _tally.EggsLaid++;
    }

    /// <summary>Once a second: brood grows, the dead crumble, the terrarium gives.</summary>
    void StepLife()
    {
        // by the clock, whatever the pace
        foreach (ref var b in CollectionsMarshal.AsSpan(_brood)) b.Care = Math.Max(0, b.Care - 1 / Life.CaredForSeconds);
        if (Pace <= 0) return;
        double hours = Pace / 3600.0;
        for (int i = 0; i < _brood.Count; i++)
        {
            ref var b = ref CollectionsMarshal.AsSpan(_brood)[i];
            var e = FindEnclosure(b.Enclosure)!;
            while (b.CarriedBy == 0 && e.IsOpen(b.X, b.Y + 1)) b.Y++;
            float temperature = e.Read(FieldId.Temperature, b.X, b.Y), warmth = Life.Warmth(temperature);
            bool bad = warmth <= 0 || (b.Stage != Stage.Pupa && e.Read(FieldId.Humidity, b.X, b.Y) < 0.2f) || e.Read(FieldId.Waste, b.X, b.Y) > Life.Stench;
            if (b.Stage == Stage.Larva) { b.Fed = (float)Math.Max(0, b.Fed - hours / Life.LarvaFullHours); bad |= b.Fed <= 0; }
            b.Suffers = bad ? b.Suffers + hours : 0;
            if (b.Suffers > Life.StarvesAfter) { _brood.RemoveAt(i--); _tally.BroodLost++; continue; }
            if (b.Stage == Stage.Larva) b.Water = (float)Math.Max(0, b.Water - hours / Life.LarvaDryHours);
            if (bad || (b.Stage == Stage.Larva && b.Water <= 0)) continue;
            b.Grown += hours * warmth * (1 - Life.NeglectSlows * (1 - Math.Min(1, 2 * b.Care))) / (b.Stage == Stage.Egg ? Life.EggHours : b.Stage == Stage.Larva ? Life.LarvaHours : Life.PupaHours);
            if (b.Grown < 1) continue;
            if (b.Stage == Stage.Pupa)
            {
                if (_ants.Count >= MaxAnts) { b.Grown = 1; continue; }
                var born = b;
                _brood.RemoveAt(i--);
                Hatch(born);
                continue;
            }
            b.Stage++; b.Grown = 0;
            if (b.Stage == Stage.Larva) { b.Fed = 0.6f; b.Water = 1; }
        }

        for (int i = 0; i < _corpses.Count; i++)
        {
            var c = _corpses[i];
            var e = FindEnclosure(c.Enclosure)!;
            while (c.CarriedBy == 0 && e.IsOpen(c.X, c.Y + 1)) c.Y++;
            c.Hours += hours;
            if (c.Hours > Life.CorpseHours) { _corpses.RemoveAt(i--); continue; }
            _corpses[i] = c;
            if (c.Hours > Life.SmellsAfterHours) e.TopUp(FieldId.Waste, c.X, c.Y, 5);
        }

        foreach (var (id, nature) in _nature)
        {
            var e = FindEnclosure(id)!;
            int sugar = 0, protein = 0;
            foreach (var f in _food)
                if (f.Stored || f.Enclosure != id) continue; else if (f.Kind == FoodKind.Sugar) sugar += f.Loads; else protein += f.Loads;
            // each only while there is not enough of it about: it would pile up
            if (_world.NextFloat() < nature.Nectar * hours / 4.5 && sugar < EnoughLying) Give(e, FoodKind.Sugar, 3 + (int)(_world.NextFloat() * 4));
            if (_world.NextFloat() < nature.Insects * hours / 4 && protein < EnoughLying) Give(e, FoodKind.Protein, 3 + (int)(_world.NextFloat() * 3));
        }
    }

    /// <summary>With so many loads of a kind lying about, nature gives no more of it.</summary>
    const int EnoughLying = 25;

    /// <summary>Nectar on some leaf, or an insect somewhere on the ground, but not down the nest.</summary>
    void Give(Enclosure e, FoodKind kind, int loads)
    {
        if (_food.Count >= MaxFoodItems) return;
        for (int tries = 0; tries < 300; tries++)
        {
            int x = 1 + (int)(_world.NextFloat() * (e.Width - 2)), y = 1 + (int)(_world.NextFloat() * (e.Height - 2));
            if (kind == FoodKind.Sugar)
            {
                if (e.MaterialAt(x, y) != Material.Leaf) continue;
            }
            else
            {
                y = 1;
                if (e.MaterialAt(x, y) != Material.Open) continue;
                while (e.IsOpen(x, y + 1)) y++;
                if (e.MaterialAt(x, y) == Material.Dug) continue;
            }
            _food.Add(new FoodItem(NextFoodId++, e.Id, x + 0.5f, y + 0.5f, kind, loads));
            return;
        }
    }

    void Hatch(in Brood b)
    {
        var a = NewAnt(b.Caste, b.Enclosure, b.X, b.Y);
        a.AgeHours = 0;
        a.Energy = 0.7f;
        _ants.Add(a);
        _tally.Born++;
    }

    void BuryTheDead()
    {
        if (!_someoneDied) return;
        _someoneDied = false;
        for (int i = 0; i < _ants.Count; i++)
        {
            var a = _ants[i];
            if (a.Health > 0) continue;
            Journal?.NoteDeath(a, Tick);
            if (a.Thought.Reason == Reason.Starved) _tally.Starved++; else if (a.Thought.Reason == Reason.DiedOfThirst) _tally.DiedOfThirst++; else _tally.DiedOld++;
            if (_corpses.Count < MaxCorpses) _corpses.Add(new Corpse { AntId = a.Id, Enclosure = a.Enclosure, X = a.X, Y = a.Y, Caste = a.Caste });
            // what it carried is there for others
            if (a.Carries is Load.Sugar or Load.Protein && _food.Count < MaxFoodItems)
                _food.Add(new FoodItem(NextFoodId++, a.Enclosure, a.X, a.Y, a.Carries == Load.Sugar ? FoodKind.Sugar : FoodKind.Protein, 1,
                    Stored: FindEnclosure(a.Enclosure)!.MaterialAt((int)a.X, (int)a.Y) == Material.Dug));
        }
        _ants.RemoveAll(a => a.Health <= 0);
    }
}

/// <summary>What there is to notice in one tick, for <see cref="Senses"/>.</summary>
public sealed class Surroundings
{
    public IReadOnlyList<FoodItem> Food = Array.Empty<FoodItem>();
    /// <summary>Food id: how many ants are going to it or cutting.</summary>
    public readonly Dictionary<long, int> Claims = new();
    /// <summary>Larva id, or minus a queen's id: how many ants are on their way to feed it.</summary>
    public readonly Dictionary<long, int> Tended = new();
    public readonly List<(long Id, int Enclosure, float X, float Y)> HungryLarvae = new();
    public IReadOnlyList<WaterDish> Dishes = Array.Empty<WaterDish>();
    /// <summary>Everybody who would take a sip: an ant's id, or minus a larva's.</summary>
    public readonly List<(long Id, int Enclosure, float X, float Y, bool Queen)> Thirsty = new();
    /// <summary>Per ant, in the order of the ants: 1 if it is thirsty, 100 for a queen.</summary>
    public readonly List<byte> Dry = new();
    /// <summary>Twice if she needs both.</summary>
    public readonly List<(long Id, int Enclosure, float X, float Y, FoodKind Needs)> HungryQueens = new();

    /// <summary>In the order of the ants.</summary>
    public readonly List<(long Id, float X, float Y, float Dust, float Energy, bool Rests)> Ants = new();
    public readonly List<(long Id, int Enclosure, float X, float Y)> Neglected = new();
    public readonly List<(long Id, int Enclosure, float X, float Y, bool InNest)> Dead = new();
    /// <summary>Brood that somebody should take elsewhere.</summary>
    public readonly List<(long Id, int Enclosure, float X, float Y)> Misplaced = new();
    public readonly List<(int Enclosure, float X, float Y)> Pupae = new();
    /// <summary>What somebody goes for or carries: brood by its id, the dead by minus theirs.</summary>
    public readonly HashSet<long> Fetched = new();
    /// <summary>Per ant that carries brood, of which stage.</summary>
    public readonly Dictionary<long, Stage> Held = new();
    /// <summary>All brood and stores, for whoever digs.</summary>
    public readonly List<(int Enclosure, float X, float Y)> Lying = new();

    /// <summary>Whether brood or stores lie at this cell or three beside it.</summary>
    public bool LiesNear(int enclosure, int x, int y)
    {
        foreach (var l in Lying) if (l.Enclosure == enclosure && MathF.Abs(l.X - x) < 4 && MathF.Abs(l.Y - y) < 4) return true;
        return false;
    }

    public void Clear()
    {
        Ants.Clear(); Neglected.Clear();
        Dead.Clear(); Misplaced.Clear(); Pupae.Clear(); Fetched.Clear(); Held.Clear();
        Lying.Clear(); Claims.Clear(); Tended.Clear(); HungryLarvae.Clear(); HungryQueens.Clear(); Thirsty.Clear(); Dry.Clear();
    }
}
