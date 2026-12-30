using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Agents;

/// <summary>What an ant wants to do with its jaws. The world decides whether it can.</summary>
public enum AntAct { None, Claim, Cut, Store, Eat, TakeSugar, TakeProtein, Feed, PutBack, Draw, GiveSip, PutWaterDown, Dig, DropSoil, PickUp, LayDown, CleanSelf, CleanOther, PassFood, Care }

/// <summary>
/// The hand-written ants: they decide by simple rules, from what they sense and nothing else. They show that the world
/// lets a colony work at all, are what networks must beat, and later their teacher.
/// </summary>
public static class RuleAnts
{
    const int Second = ColonyClock.TicksPerSecond;
    /// <summary>The chance per decision that the most eager ant sets out: to scout, and at the strongest call for help.</summary>
    const float ScoutsOut = 0.0003f, Recruits = 0.008f;

    public static AntAct Decide(ref Ant a, in Senses s, long tick, Temperament t) => a.Caste switch
    {
        Caste.Queen => Queen(ref a, s, tick),
        Caste.Soldier => Soldier(ref a, s, tick, t),
        _ => Worker(ref a, s, tick, t),
    };

    static AntAct Worker(ref Ant a, in Senses s, long tick, Temperament t)
    {
        ref readonly var trail = ref s.Scents[(int)FieldId.FoodTrail];
        ref readonly var home = ref s.Scents[(int)FieldId.Home];
        bool trusts = tick >= a.IgnoresUntil;

        if (a.Carries is Load.SugarBite or Load.ProteinBite) return Tend(ref a, s, tick);
        if (a.Carries == Load.Water) return BringWater(ref a, s, tick);
        if (a.Carries == Load.Soil) return CarrySoil(ref a, s, tick);
        if (a.Carries == Load.Corpse) return CarryDead(ref a, s, tick);
        if (a.Carries == Load.Brood) return CarryBrood(ref a, s, tick);
        if (a.Carries != Load.None)
        {
            Start(ref a, Behaviour.Forage, tick);
            var by = GoHome(ref a, s, 0.85f, tick);
            if (s.AtHome) Because(ref a, Reason.LooksForPile); else Because(ref a, Reason.CarriesHome, by, a.FoodMark);
            // to a pile of the same, or sooner or later it starts one
            if (!s.AtHome || (!s.PileNear && a.Rng.NextFloat() > 0.01f)) return AntAct.None;
            // unloaded and straight back out, if it knows that there is more
            a.Scouts = false;
            Because(ref a, a.FoodMark > 0 ? Reason.StoresAndGoesBack : Reason.StoresAndRests);
            Start(ref a, a.FoodMark > 0 ? Behaviour.FollowTrail : Behaviour.Rest, tick);
            return AntAct.Store;
        }

        if (GoesToEat(ref a, s, tick, out var bite)) return bite;
        if (a.Behaviour is Behaviour.Eat) Start(ref a, s.Underground ? Behaviour.Rest : Behaviour.Forage, tick);
        if (GoesForWater(ref a, s, tick, t, out var sip)) return sip;
        if (a.Behaviour is Behaviour.Tend || (a.Behaviour is Behaviour.Rest && WantsToTend(ref a, s, t)))
        {
            var care = Tend(ref a, s, tick);
            if (a.Behaviour is Behaviour.Tend) return care;
        }

        if (Tidies(ref a, s, tick, t, out var tidy)) return tidy;
        if (a.Caste == Caste.Major && StandsGuard(ref a, s, tick, t)) return AntAct.None;
        if (a.Behaviour is Behaviour.Dig || (a.Behaviour is Behaviour.Rest && WantsToDig(ref a, s, tick, t))) return Dig(ref a, s, tick);

        if (Everyday(ref a, s, tick, t, out var habit)) return habit;

        if (a.Behaviour != Behaviour.Rest && s.Food.Id != 0 && trusts)
        {
            if (a.Target != 0 && a.BusyUntil == 0 && tick - a.TargetTick > 20 * Second)
            {
                a.IgnoresUntil = tick + 90 * Second;                      // it can smell it but not get there
                a.Target = 0;
                Because(ref a, Reason.CannotReachFood);
                return AntAct.None;
            }
            Motor.GoTo(ref a, s.Food);
            Because(ref a, Reason.GoesToFood, Cue.FoodSmell, s.Food.Distance);
            if (a.Target == 0) return AntAct.Claim;
            if (s.Food.Distance > 1.2f) return AntAct.None;
            Motor.Rest(ref a);
            Because(ref a, Reason.CutsFood);
            return AntAct.Cut;
        }

        bool lost = false;
        switch (a.Behaviour)
        {
            case Behaviour.Rest:
                // the eager close to the queen, the others further off; where it is packed anywhere will do that is still home
                bool cramped = s.Crowding > Cramped, settled = s.Underground && a.HomeMark > 100 * (0.5f + 0.45f * a.Eagerness) * (cramped ? 0.3f : 1);
                if (!settled)
                {
                    Because(ref a, Reason.HeadsHome, GoHome(ref a, s, 0.7f, tick));
                    // no nest to be found: better off looking for food
                    if (home.Level < 0.005f && tick - a.BehaviourTick > 180 * Second) { Start(ref a, Behaviour.Forage, tick); Because(ref a, Reason.NoNestToFind); }
                    return AntAct.None;
                }
                Settle(ref a, tick, cramped);
                // seldom by itself, and then as a scout; or because a loaded nestmate has just come in, to follow its trail
                // the older the more it goes out; few scouts while there is plenty of both in store, many when it is hungry itself or smells
                // a hungry larva, and there is nothing to be had
                float eager = (0.1f + 0.9f * a.Eagerness * a.Eagerness) * (0.4f + 1.2f * a.AgeShare), luck = a.Rng.NextFloat() / eager;
                float plenty = Plenty * t.Of(a.Id, Trait.Hoarding);
                float scouts = ScoutsOut * t.Of(a.Id, Trait.Scouting) * (0.1f + (s.SugarStored < plenty ? 0.35f : 0) + (s.ProteinStored < plenty ? 0.15f : 0))
                    * (a.Energy < Life.HungryBelow(a) && s.SugarPile.Id == 0 ? 30 : s.Larva.Id != 0 && s.ProteinPile.Id == 0 ? 10 : 1);
                if (tick < a.TiredUntil && a.Energy >= Life.HungryBelow(a)) scouts = 0;
                float recruited = Recruits * t.Of(a.Id, Trait.Recruiting) * s.Scents[(int)FieldId.Recruitment].Level;
                float call = s.Scents[(int)FieldId.Recruitment].Level;
                Because(ref a, Reason.Rests, Cue.None, PerMinute(eager * (scouts + recruited)), call);
                if (luck < scouts + recruited)
                {
                    Start(ref a, Behaviour.Forage, tick);
                    a.Scouts = luck < scouts;
                    if (a.Scouts) Because(ref a, Reason.SetsOutToScout, Cue.None, PerMinute(eager * scouts)); else Because(ref a, Reason.AnswersCall, Cue.None, call);
                }
                return AntAct.None;

            case Behaviour.FollowTrail:
                if (trail.Level < 0.05f) { Start(ref a, Behaviour.Forage, tick); Because(ref a, Reason.LosesTrail); lost = true; break; }
                Motor.Follow(ref a, trail, 0.85f);
                Because(ref a, Reason.FollowsTrail, Cue.FoodTrail, trail.Level);
                // the end of the trail and nothing there: after a few seconds without getting closer it stops believing in it
                if (!Progresses(ref a, trail, tick) && tick - a.BestTick > 6 * Second)
                {
                    // in the nest it has only lost the way, outside the food is gone
                    a.IgnoresUntil = tick + (s.Underground ? 8 : 90) * Second;
                    Because(ref a, Reason.TrailEnds, Cue.None, s.Underground ? 1 : 0);
                    Start(ref a, Behaviour.Forage, tick);
                }
                return AntAct.None;
        }

        // foraging (or exploring, which a worker does not do by itself)
        float joins = 0.05f + 0.4f * (1 - a.Eagerness);
        if (trusts && !a.Scouts && trail.Level > joins) { Start(ref a, Behaviour.FollowTrail, tick); Because(ref a, Reason.PicksUpTrail, Cue.None, trail.Level, joins); return AntAct.None; }
        // where a trail led to nothing it looks about for a bit and then goes home, rather than add to a crowd out there
        bool searched = !trusts && !s.Underground && a.IgnoresUntil - tick < (90 - 20) * Second;
        if (searched || tick - a.BehaviourTick > (120 + 240 * a.Eagerness) * Second * t.Of(a.Id, Trait.Persistence))
        {
            if (searched) Because(ref a, Reason.FindsNothing); else Because(ref a, Reason.HasSearchedEnough, Cue.None, (tick - a.BehaviourTick) / (float)Second);
            a.TiredUntil = tick + 240 * Second;
            Start(ref a, Behaviour.Rest, tick);
            return AntAct.None;
        }
        // out by the fresh air, on away from the nest, and after a while wherever it leads
        if (s.Underground) Motor.Follow(ref a, s.Air, 0.6f);
        else if (trusts && tick - a.BehaviourTick < 60 * Second) Motor.Follow(ref a, home, 0.12f, away: true);
        else Motor.Explore(ref a, 0.6f);
        if (!lost)
        {
            if (s.Underground) Because(ref a, Reason.LeavesNest, Cue.FreshAir);
            else if (!trusts) Because(ref a, Reason.SearchesAround);
            else Because(ref a, a.Scouts ? Reason.Scouts : Reason.LooksForFood, tick - a.BehaviourTick < 60 * Second ? Cue.AwayFromHome : Cue.None);
        }
        return AntAct.None;
    }

    /// <summary>Loads of a kind in the stores around it from which on an ant finds them well filled.</summary>
    const int Plenty = 8;
    /// <summary>Loads of protein below which the larvae come before the queen.</summary>
    const int Scarce = 3;

    /// <summary>
    /// A hungry ant goes home to the stores, or eats what it finds outside. When there is nothing at home it goes out
    /// after all: a colony that runs short sends out more and more, without anybody knowing that it does.
    /// </summary>
    static bool GoesToEat(ref Ant a, in Senses s, long tick, out AntAct act)
    {
        act = AntAct.None;
        bool eating = a.Behaviour == Behaviour.Eat, meal = s.Meal.Id != 0;
        if (eating ? a.Energy > 0.85f : a.Energy > Life.HungryBelow(a)) return false;
        if (!meal && tick < a.NoMealUntil) return false;
        Start(ref a, Behaviour.Eat, tick);
        a.Tends = 0;
        if (meal)
        {
            Motor.GoTo(ref a, s.Meal);
            Because(ref a, Reason.Eats, Cue.FoodSmell, a.Energy, s.Underground ? 1 : 0);
            if (s.Meal.Distance <= 1.2f) act = AntAct.Eat;
            else if (tick - a.BehaviourTick > 60 * Second) { a.NoMealUntil = tick + 60 * Second; return false; }
            return true;
        }
        bool there = s.Scents[(int)FieldId.BroodQueen].Level >= 0.95f;
        if (tick - a.BehaviourTick < (there ? 30 : 90) * Second)
        {
            // at the queen's and no store to be smelled: a look further down before it gives up
            var by = Cue.FreshAir;
            if (there) Motor.Follow(ref a, s.Air, 0.4f, away: true); else by = GoHome(ref a, s, 0.7f, tick);
            Because(ref a, Reason.GoesHomeToEat, by, a.Energy);
            return true;
        }
        a.NoMealUntil = tick + 180 * Second;
        if (a.Caste is Caste.Worker or Caste.Major) { Start(ref a, Behaviour.Forage, tick); a.Scouts = false; }
        Because(ref a, Reason.NothingToEat, Cue.None, a.Energy);
        return true;
    }

    /// <summary>The chance per decision that an ant goes for water when all around it are thirsty.</summary>
    const float FetchesFor = 0.0006f;

    /// <summary>
    /// A dry ant goes to drink, and now and then one goes that notices thirst around it. By the water trail if there is
    /// one, else it looks about. Workers and majors bring a droplet back.
    /// </summary>
    static bool GoesForWater(ref Ant a, in Senses s, long tick, Temperament t, out AntAct act)
    {
        act = AntAct.None;
        ref readonly var trail = ref s.Scents[(int)FieldId.WaterTrail];
        if (a.Behaviour != Behaviour.FetchWater)
        {
            if (tick < a.NoWaterUntil || a.Target != 0) return false;
            bool self = a.Water < Life.ThirstyBelow(a);
            if (!self && (a.Behaviour != Behaviour.Rest || a.Caste == Caste.Soldier || s.ThirstNear <= 0
                || a.Rng.NextFloat() >= FetchesFor * t.Of(a.Id, Trait.FetchingWater) * s.ThirstNear * (0.4f + 1.2f * a.AgeShare))) return false;
            Start(ref a, Behaviour.FetchWater, tick);
            a.Tends = 0;
            Because(ref a, self ? Reason.IsThirsty : Reason.NoticesThirst, Cue.None, self ? a.Water : s.ThirstNear);
            return true;
        }
        if (s.Water.Id != 0)
        {
            Motor.GoTo(ref a, s.Water);
            Because(ref a, Reason.GoesToWater, Cue.None, s.Water.Distance);
            if (s.Water.Distance <= WaterDish.Half * 0.7f) act = AntAct.Draw;
            else if (tick - a.BehaviourTick > 240 * Second) Start(ref a, Behaviour.Rest, tick);
            return true;
        }
        if (tick - a.BehaviourTick > (120 + 180 * a.Eagerness) * Second)
        {
            a.NoWaterUntil = tick + 420 * Second;                         // there is food to be found too
            Start(ref a, Behaviour.Rest, tick);
            Because(ref a, Reason.FindsNoWater, Cue.None, a.Water);
            return true;
        }
        if (tick >= a.IgnoresUntil && trail.Level > 0.03f)
        {
            Motor.Follow(ref a, trail, 0.85f);
            Because(ref a, Reason.FollowsWaterTrail, Cue.None, trail.Level);
            // where it is strongest there is no water: the dish is empty or gone
            if (!Progresses(ref a, trail, tick) && tick - a.BestTick > 6 * Second) { a.IgnoresUntil = tick + (s.Underground ? 8 : 60) * Second; a.Best = 0; a.BestTick = a.IgnoresUntil; }
            return true;
        }
        if (s.Underground) Motor.Follow(ref a, s.Air, 0.6f);
        else if (tick - a.BehaviourTick < 60 * Second) Motor.Follow(ref a, s.Scents[(int)FieldId.Home], 0.12f, away: true);
        else Motor.Explore(ref a, 0.6f);
        Because(ref a, Reason.LooksForWater, s.Underground ? Cue.FreshAir : Cue.None);
        return true;
    }

    /// <summary>Home with it, and a sip for everybody thirsty near the queen, starting with her, until it is gone.</summary>
    static AntAct BringWater(ref Ant a, in Senses s, long tick)
    {
        Start(ref a, Behaviour.BringWater, tick);
        if (!s.AtHome)
        {
            Because(ref a, Reason.BringsWater, GoHome(ref a, s, 0.85f, tick));
            a.BehaviourTick = tick;
            return AntAct.None;
        }
        if (s.Thirsty.Id != 0)
        {
            Motor.GoTo(ref a, s.Thirsty);
            Because(ref a, Reason.SharesWater, Cue.None, a.Sips);
            if (s.Thirsty.Distance > 1.4f) return AntAct.None;
            a.BehaviourTick = tick;
            // the last of it went at once: there must be more who are thirsty
            if (a.Sips <= 1) Start(ref a, s.ThirstNear > 0 ? Behaviour.FetchWater : Behaviour.Rest, tick);
            return AntAct.GiveSip;
        }
        Because(ref a, Reason.LooksForThirsty, GoHome(ref a, s, 0.5f, tick), a.Sips);
        if (tick - a.BehaviourTick < 15 * Second) return AntAct.None;
        Start(ref a, Behaviour.Rest, tick);
        Because(ref a, Reason.PutsWaterDown);
        return AntAct.PutWaterDown;
    }

    /// <summary>The chances per decision of a resting ant to clean itself when it is dusty all over, a nestmate that is, to pass on food, and to see to brood.</summary>
    const float Cleans = 0.02f, CleansOthers = 0.012f, PassesOn = 0.004f, Cares = 0.007f;

    /// <summary>
    /// What ants do when nothing needs doing: they clean themselves and each other, pass on food, lick and turn the brood.
    /// None of it depends on how fast life goes.
    /// </summary>
    static bool Everyday(ref Ant a, in Senses s, long tick, Temperament t, out AntAct act)
    {
        act = AntAct.None;
        if (a.Behaviour == Behaviour.Rest)
        {
            if (!s.Underground || a.Caste == Caste.Queen) return false;
            float luck = a.Rng.NextFloat();
            if ((luck -= Cleans * t.Of(a.Id, Trait.Cleaning) * MathF.Max(0, a.Dust - Life.OutOfReach)) < 0) { Start(ref a, Behaviour.Groom, tick); a.Fetches = a.Id; }
            else if (s.Dusty.Id != 0 && (luck -= CleansOthers * t.Of(a.Id, Trait.Cleaning)) < 0) { Start(ref a, Behaviour.Groom, tick); a.Fetches = s.Dusty.Id; }
            else if (s.Hungrier.Id != 0 && (luck -= PassesOn * t.Of(a.Id, Trait.Sharing)) < 0) { Start(ref a, Behaviour.ShareFood, tick); a.Fetches = s.Hungrier.Id; }
            else if (s.Neglected.Id != 0 && a.Caste != Caste.Soldier && (luck -= Cares * t.Of(a.Id, Trait.Nursing) * (1.3f - a.AgeShare)) < 0) { Start(ref a, Behaviour.CheckBrood, tick); a.Fetches = s.Neglected.Id; }
            else return false;
        }
        long since = tick - a.BehaviourTick;
        switch (a.Behaviour)
        {
            case Behaviour.Groom when a.Fetches == a.Id && a.Dust > Life.OutOfReach + 0.01f && since < 40 * Second:
                Motor.Rest(ref a);
                Because(ref a, Reason.CleansItself, Cue.None, a.Dust);
                act = AntAct.CleanSelf;
                return true;
            case Behaviour.Groom when a.Fetches != a.Id && s.Dusty.Id != 0 && since < 20 * Second:
                a.Fetches = s.Dusty.Id;
                if (s.Dusty.Distance > 1.4f) Motor.GoTo(ref a, s.Dusty); else { Motor.Rest(ref a); act = AntAct.CleanOther; }
                Because(ref a, Reason.CleansNestmate);
                return true;
            case Behaviour.ShareFood when s.Hungrier.Id != 0 && since < 10 * Second:
                a.Fetches = s.Hungrier.Id;
                if (s.Hungrier.Distance > 1.4f) Motor.GoTo(ref a, s.Hungrier); else { Motor.Rest(ref a); if (since > 4 * Second) act = AntAct.PassFood; }
                Because(ref a, Reason.PassesOnFood, Cue.None, a.Energy);
                return true;
            case Behaviour.CheckBrood when s.Neglected.Id != 0 && since < 25 * Second:
                a.Fetches = s.Neglected.Id;
                if (s.Neglected.Distance > 1.4f) Motor.GoTo(ref a, s.Neglected); else { Motor.Rest(ref a); act = AntAct.Care; }
                Because(ref a, Reason.CaresForBrood);
                return true;
            case Behaviour.Groom or Behaviour.ShareFood or Behaviour.CheckBrood:
                a.Fetches = 0;
                Start(ref a, Behaviour.Rest, tick);
                return false;
            default: return false;
        }
    }

    /// <summary>The chance per decision that a resting soldier, or an old major, takes a turn at the way into the nest.</summary>
    const float Guards = 0.0012f;

    /// <summary>Up by the fresh air to where it gets light, and there it stands for some minutes. Not where others stand already.</summary>
    static bool StandsGuard(ref Ant a, in Senses s, long tick, Temperament t)
    {
        if (a.Behaviour == Behaviour.Rest)
        {
            if (!s.Underground || a.Rng.NextFloat() >= Guards * t.Of(a.Id, Trait.Guarding) * (a.Caste == Caste.Soldier ? 1 : a.AgeShare > 0.6f ? 0.25f : 0)) return false;
            Start(ref a, Behaviour.Guard, tick);
        }
        if (a.Behaviour != Behaviour.Guard) return false;
        bool there = s.Air.Level > 0.93f;
        if (tick - a.BehaviourTick > (120 + 240 * a.Eagerness) * Second || (there && s.Crowding > 0.35f)) { Start(ref a, Behaviour.Rest, tick); return false; }
        Because(ref a, Reason.StandsGuard, Cue.None, there ? 1 : 0);
        if (!there) Motor.Follow(ref a, s.Air, 0.8f);
        else if (!s.Underground) Motor.Head(ref a, MathF.Atan2(a.HomeY - a.Y, a.HomeX - a.X), 0.8f);
        else if (tick < a.StirsUntil) { Motor.Explore(ref a); a.WantSpeed *= 0.3f; }
        else { Motor.Rest(ref a); if (a.Rng.NextFloat() < 0.02f) a.StirsUntil = tick + Second; }
        return true;
    }

    /// <summary>The chance per decision that a resting ant sees to a dead nestmate, or to brood in the wrong place.</summary>
    const float ClearsUp = 0.006f, Moves = 0.004f;

    /// <summary>Takes the dead out, the older the more readily, and brood to where it belongs, the younger the more readily.</summary>
    static bool Tidies(ref Ant a, in Senses s, long tick, Temperament t, out AntAct act)
    {
        act = AntAct.None;
        bool dead = a.Behaviour == Behaviour.ClearDead, brood = a.Behaviour == Behaviour.MoveBrood;
        if (a.Behaviour == Behaviour.Rest)
        {
            dead = s.Dead.Id != 0 && a.Rng.NextFloat() < ClearsUp * t.Of(a.Id, Trait.ClearingUp) * (0.2f + 1.2f * a.AgeShare);
            brood = !dead && s.Stray.Id != 0 && a.Rng.NextFloat() < Moves * t.Of(a.Id, Trait.MovingBrood) * (1.2f - a.AgeShare);
        }
        if (!dead && !brood) return false;
        Start(ref a, dead ? Behaviour.ClearDead : Behaviour.MoveBrood, tick);
        var it = dead ? s.Dead : s.Stray;
        if (it.Id == 0 || tick - a.BehaviourTick > 40 * Second)
        {
            // somebody else has it, or it can't get there
            a.Fetches = 0;
            Start(ref a, Behaviour.Rest, tick);
            return false;
        }
        a.Fetches = dead ? -it.Id : it.Id;
        Motor.GoTo(ref a, it);
        Because(ref a, dead ? Reason.GoesToDead : Reason.GoesToBrood, Cue.None, it.Distance);
        if (it.Distance <= 1.2f) act = AntAct.PickUp;
        return true;
    }

    /// <summary>Out by the fresh air and away from the nest, and there it lays it down, rather where others lie already.</summary>
    static AntAct CarryDead(ref Ant a, in Senses s, long tick)
    {
        Start(ref a, Behaviour.ClearDead, tick);
        Because(ref a, Reason.CarriesDead, s.Underground ? Cue.FreshAir : Cue.AwayFromHome);
        if (s.Underground)
        {
            Motor.Follow(ref a, s.Air, 0.85f);
            a.BehaviourTick = tick;
            return AntAct.None;
        }
        Motor.Follow(ref a, s.Scents[(int)FieldId.Home], 0.25f, away: true);
        long outside = tick - a.BehaviourTick;
        // not by the water
        return outside > 5 * Second && s.Water.Id == 0 && (a.Rng.NextFloat() < (s.DeadHere ? 0.3f : 0.02f) || outside > 25 * Second) ? AntAct.LayDown : AntAct.None;
    }

    /// <summary>
    /// Eggs and larvae to the queen, where they are fed. Pupae need nothing but quiet: away from her, not into the light,
    /// and there into a chamber, rather one with other pupae.
    /// </summary>
    static AntAct CarryBrood(ref Ant a, in Senses s, long tick)
    {
        Start(ref a, Behaviour.MoveBrood, tick);
        float queen = s.Scents[(int)FieldId.BroodQueen].Level;
        long since = tick - a.BehaviourTick;
        if (s.Holds != Stage.Pupa || since > 75 * Second)
        {
            // also a pupa for which it has found no better place
            Because(ref a, Reason.CarriesBroodHome, GoHome(ref a, s, 0.85f, tick), (int)s.Holds);
            return queen > 0.85f || (since > 150 * Second && s.Underground) ? AntAct.LayDown : AntAct.None;
        }
        Because(ref a, Reason.CarriesPupa);
        if (!s.Underground || s.Light > 0.01f) Motor.Follow(ref a, s.Air, 0.8f, away: true);
        else if (queen > QuietBelow) Motor.Follow(ref a, s.Scents[(int)FieldId.BroodQueen], 0.45f, away: true);
        else Motor.Explore(ref a, 0.7f);
        // a chamber if it finds one, else a tunnel will do
        bool quiet = s.Underground && queen < QuietBelow && s.Light < 0.01f && s.Room > (since > 40 * Second ? 0.35f : 0.6f);
        return quiet && a.Rng.NextFloat() < (s.PupaeHere ? 0.3f : 0.03f) ? AntAct.LayDown : AntAct.None;
    }

    /// <summary>Where the queen smells less than this, it is not her chamber any more.</summary>
    const float QuietBelow = 0.1f;

    /// <summary>The chance per decision to begin digging where it is packed, and to join in where others do.</summary>
    const float Begins = 0.0002f, JoinsIn = 0.002f;
    /// <summary>Up to this much crowding nobody minds.</summary>
    const float Cramped = 0.45f;

    /// <summary>Too many about where it rests: it makes room, if it is well fed. So a nest grows with its colony, and nobody has to know how big either is.</summary>
    static bool WantsToDig(ref Ant a, in Senses s, long tick, Temperament t)
    {
        if (!s.Underground || s.Crowding <= Cramped || tick < a.NoDigUntil || a.Energy < 0.6f || a.Caste is not (Caste.Worker or Caste.Major)) return false;
        float work = s.Scents[(int)FieldId.Digging].Level, tight = (s.Crowding - Cramped) / (1 - Cramped);
        float chance = tight * t.Of(a.Id, Trait.Digging) * (work > 0.05f ? JoinsIn * work : s.SoilNear ? Begins : 0);
        if (chance <= 0 || a.Rng.NextFloat() >= chance) return false;
        Because(ref a, Reason.FeelsCramped, Cue.None, s.AntsNear, work);
        return true;
    }

    /// <summary>To where the digging scent is strongest, which is where earth was taken last, and there it takes a grain.</summary>
    static AntAct Dig(ref Ant a, in Senses s, long tick)
    {
        if (a.Behaviour != Behaviour.Dig) { Start(ref a, Behaviour.Dig, tick); return AntAct.None; }
        ref readonly var work = ref s.Scents[(int)FieldId.Digging];
        bool there = work.Level < 0.05f || work.Slope < 0.03f || tick - a.BestTick > 2 * Second;
        if (s.DigSpot.X != 0 && there)
        {
            Motor.Rest(ref a);
            Because(ref a, Reason.Digs, Cue.None, work.Level < 0.05f ? 1 : 0);
            return AntAct.Dig;
        }
        // begun nowhere for a while, or at the end of the trail with nothing left to take there
        if (tick - a.BehaviourTick > 90 * Second || (s.Underground && tick - (work.Level < 0.05f ? a.BehaviourTick : a.BestTick) > 10 * Second))
        {
            a.NoDigUntil = tick + 300 * Second;
            Start(ref a, Behaviour.Rest, tick);
            Because(ref a, Reason.FindsNoPlaceToDig);
            return AntAct.None;
        }
        if (work.Level >= 0.05f)
        {
            bool closer = Progresses(ref a, work, tick);
            // at the end there is often no room, or nothing to dig right here: a few steps about
            if (closer || tick - a.BestTick < 2 * Second) Motor.Follow(ref a, work, 0.85f); else Motor.Follow(ref a, work, 0.3f);
            Because(ref a, Reason.GoesToDig, Cue.None, work.Level);
        }
        else if (!s.Underground) Because(ref a, Reason.GoesToDig, GoHome(ref a, s, 0.85f, tick));
        else { Motor.Explore(ref a); Because(ref a, Reason.LooksForSoil); }
        return AntAct.None;
    }

    /// <summary>Out by the fresh air, away from the nest, and there it lets go of it where it does no harm.</summary>
    static AntAct CarrySoil(ref Ant a, in Senses s, long tick)
    {
        Start(ref a, Behaviour.CarrySoil, tick);
        Because(ref a, Reason.CarriesSoil, s.Underground ? Cue.FreshAir : Cue.AwayFromHome);
        if (s.Underground)
        {
            Motor.Follow(ref a, s.Air, 0.85f);
            a.BehaviourTick = tick;
            return AntAct.None;
        }
        Motor.Follow(ref a, s.Scents[(int)FieldId.Home], 0.25f, away: true);
        // after four seconds on average, some twenty cells; anywhere at all when it takes too long
        return tick - a.BehaviourTick > Second && (a.Rng.NextFloat() < 0.07f || tick - a.BehaviourTick > 20 * Second) ? AntAct.DropSoil : AntAct.None;
    }

    /// <summary>Whether it goes for another grain after this one.</summary>
    internal static void AfterDropping(ref Ant a, long tick)
    {
        bool again = a.Rng.NextFloat() < 0.85f;
        if (!again) a.NoDigUntil = tick + 600 * Second;
        Start(ref a, again ? Behaviour.Dig : Behaviour.Rest, tick);
        Because(ref a, Reason.DropsSoil, Cue.None, again ? 1 : 0);
    }

    /// <summary>Somebody needs feeding and there is something to feed them with. The young see to that far more readily.</summary>
    static bool WantsToTend(ref Ant a, in Senses s, Temperament t)
    {
        bool larva = s.Larva.Id != 0 && s.ProteinPile.Id != 0, queen = s.Queen.Id != 0 && (s.Queen.Kind == FoodKind.Sugar ? s.SugarPile : s.ProteinPile).Id != 0;
        return (larva || queen) && a.Rng.NextFloat() < 0.12f * t.Of(a.Id, Trait.Feeding) * (1.05f - a.AgeShare);
    }

    /// <summary>Fetches a bite and takes it to who needs it, again and again while anybody does.</summary>
    static AntAct Tend(ref Ant a, in Senses s, long tick)
    {
        Start(ref a, Behaviour.Tend, tick);
        if (a.Carries == Load.None)
        {
            // the queen first, if she needs something that is there: she is one, they are many. But when protein runs low
            // the larvae get it: eggs would only be more to feed
            bool queen = s.Queen.Id != 0 && (s.Queen.Kind == FoodKind.Sugar ? s.SugarPile.Id != 0 : s.ProteinPile.Id != 0 && (s.ProteinStored >= Scarce || s.Larva.Id == 0));
            var pile = queen && s.Queen.Kind == FoodKind.Sugar ? s.SugarPile : s.ProteinPile;
            if ((!queen && s.Larva.Id == 0) || pile.Id == 0 || tick - a.BehaviourTick > 60 * Second)
            {
                a.Tends = 0;
                Start(ref a, Behaviour.Rest, tick);
                return AntAct.None;
            }
            a.Tends = queen ? -s.Queen.Id : s.Larva.Id;
            Motor.GoTo(ref a, pile);
            Because(ref a, Reason.FetchesBite, Cue.FoodSmell, queen ? 1 : 0, pile.Kind == FoodKind.Sugar ? 1 : 0);
            return pile.Distance > 1.2f ? AntAct.None : pile.Kind == FoodKind.Sugar ? AntAct.TakeSugar : AntAct.TakeProtein;
        }

        bool sugar = a.Carries == Load.SugarBite, toQueen = s.Queen.Id != 0 && (a.Tends < 0 || sugar || s.Larva.Id == 0) && (s.Queen.Kind == FoodKind.Sugar) == sugar;
        var who = toQueen ? s.Queen : sugar ? default : s.Larva;
        if (who.Id == 0)
        {
            Motor.Rest(ref a);
            a.Tends = 0;
            Because(ref a, Reason.PutsBiteBack);
            return AntAct.PutBack;
        }
        a.Tends = toQueen ? -who.Id : who.Id;
        Motor.GoTo(ref a, who);
        Because(ref a, toQueen ? Reason.FeedsQueen : Reason.FeedsLarva, Cue.None, sugar ? 1 : 0);
        if (who.Distance > 1.2f) return AntAct.None;
        a.BehaviourTick = tick;                                           // that went well: on to the next
        return AntAct.Feed;
    }

    /// <summary>Walks about around the nest and rests in turns.</summary>
    static AntAct Soldier(ref Ant a, in Senses s, long tick, Temperament t)
    {
        if (GoesToEat(ref a, s, tick, out var bite)) return bite;
        if (a.Behaviour is Behaviour.Eat) Start(ref a, Behaviour.Rest, tick);
        if (GoesForWater(ref a, s, tick, t, out var sip)) return sip;
        if (StandsGuard(ref a, s, tick, t)) return AntAct.None;
        if (Everyday(ref a, s, tick, t, out var habit)) return habit;
        bool resting = a.Behaviour == Behaviour.Rest;
        if (a.Rng.NextFloat() < (resting ? 1 / 100f : 1 / 400f)) Start(ref a, resting ? Behaviour.Explore : Behaviour.Rest, tick);
        if (a.Behaviour != Behaviour.Rest) { Motor.Explore(ref a); Because(ref a, Reason.Patrols); }
        else if (s.Underground) { Settle(ref a, tick); Because(ref a, Reason.Rests, Cue.None, PerMinute(1 / 100f)); }
        else Because(ref a, Reason.HeadsHome, GoHome(ref a, s, 0.7f, tick));
        return AntAct.None;
    }

    /// <summary>
    /// Stays where she is, but for a few steps now and then. Those lead back to where she settled: everybody finds home by
    /// her scent, so a queen that strays from the stores takes the hungry with her.
    /// </summary>
    static AntAct Queen(ref Ant a, in Senses s, long tick)
    {
        bool resting = a.Behaviour == Behaviour.Rest;
        if (a.Rng.NextFloat() < (resting ? 1 / 1500f : 1 / 5f)) Start(ref a, resting ? Behaviour.Explore : Behaviour.Rest, tick);
        if (a.Behaviour == Behaviour.Rest) Motor.Rest(ref a);
        else Motor.Head(ref a, MathF.Atan2(a.HomeY - a.Y, a.HomeX - a.X), 0.5f);
        Because(ref a, a.Behaviour == Behaviour.Rest ? Reason.QueenStays : Reason.QueenShifts, Cue.None, a.Protein, a.Energy);
        return AntAct.None;
    }

    /// <summary>
    /// By the queen's scent as soon as there is any, which only ever leads to her; by the home marks before that. Those
    /// have bumps: an ant that gets no closer for a while goes by its sense of direction for a bit.
    /// </summary>
    static Cue GoHome(ref Ant a, in Senses s, float keenness, long tick)
    {
        ref readonly var queen = ref s.Scents[(int)FieldId.BroodQueen];
        ref readonly var marks = ref s.Scents[(int)FieldId.Home];
        if (queen.Slope > 0) { Motor.Follow(ref a, queen, keenness); a.BestTick = tick; return Cue.QueenScent; }
        if (tick < a.DetourUntil) { Motor.Head(ref a, MathF.Atan2(a.HomeY - a.Y, a.HomeX - a.X), 0.6f); return Cue.SenseOfDirection; }
        Motor.Follow(ref a, marks, keenness);
        if (Progresses(ref a, marks, tick) || tick - a.BestTick <= 5 * Second) return Cue.HomeMarks;
        a.DetourUntil = tick + (long)(a.Rng.Range(6, 14) * Second);
        a.Best = 0; a.BestTick = a.DetourUntil;
        return Cue.SenseOfDirection;
    }

    /// <summary>Whether the scent it follows is stronger here than anywhere on its way so far.</summary>
    static bool Progresses(ref Ant a, in Scent scent, long tick)
    {
        // back from 0..1 to how strong it is: near the source the level hardly changes any more
        float strength = scent.Level / MathF.Max(1e-6f, 1 - scent.Level);
        if (strength <= a.Best * 1.02f) return false;
        a.Best = strength; a.BestTick = tick;
        return true;
    }

    /// <summary>Rests, but not like a stone: now and then it walks a few steps, more often where it is packed. So they spread.</summary>
    static void Settle(ref Ant a, long tick, bool cramped = false)
    {
        if (tick >= a.StirsUntil && a.Rng.NextFloat() < (cramped ? 0.03f : 0.008f)) a.StirsUntil = tick + (long)(a.Rng.Range(1.5f, 6) * Second);
        if (tick < a.StirsUntil) { Motor.Explore(ref a); a.WantSpeed *= 0.6f; } else Motor.Rest(ref a);
    }

    static void Because(ref Ant a, Reason reason, Cue cue = Cue.None, float x = 0, float y = 0) => a.Thought = new(reason, cue, x, y);

    /// <summary>A chance per decision as a chance per minute.</summary>
    static float PerMinute(float chance) => 1 - MathF.Pow(1 - Math.Clamp(chance, 0, 1), 60f * Second / ColonyClock.DecisionEvery);

    static void Start(ref Ant a, Behaviour b, long tick)
    {
        if (a.Behaviour == b) return;
        a.Behaviour = b; a.BehaviourTick = tick;
        a.Best = 0; a.BestTick = tick;
    }
}
