using System.Globalization;

namespace NexusDesktop.Colony.Agents;

/// <summary>Which rule an ant last acted on. Only for looking at: nothing an ant does depends on it, and it isn't saved.</summary>
public enum Reason : byte
{
    None,
    // moments, when it changes its mind
    SetsOutToScout, AnswersCall, PicksUpTrail, LosesTrail, TrailEnds, FindsNothing, HasSearchedEnough, CannotReachFood,
    StoresAndGoesBack, StoresAndRests, NoNestToFind,
    NothingToEat, PutsBiteBack, DiedOld, Starved,
    IsThirsty, NoticesThirst, FindsNoWater, PutsWaterDown, DiedOfThirst,
    FeelsCramped, FindsNoPlaceToDig, DropsSoil,
    // what it goes on doing
    Eats, GoesHomeToEat, FetchesBite, FeedsLarva, FeedsQueen,
    Rests, HeadsHome, LeavesNest, Scouts, LooksForFood, SearchesAround, FollowsTrail, GoesToFood, CutsFood, CarriesHome, LooksForPile,
    LooksForWater, FollowsWaterTrail, GoesToWater, BringsWater, SharesWater, LooksForThirsty,
    GoesToDig, LooksForSoil, Digs, CarriesSoil,
    GoesToDead, CarriesDead, GoesToBrood, CarriesBroodHome, CarriesPupa,
    CleansItself, CleansNestmate, PassesOnFood, CaresForBrood, StandsGuard,
    Patrols, QueenStays, QueenShifts,
}

/// <summary>What an ant finds its way by.</summary>
public enum Cue : byte { None, QueenScent, HomeMarks, SenseOfDirection, FoodTrail, FreshAir, AwayFromHome, FoodSmell }

/// <summary>Why an ant does what it does. What <paramref name="A"/> and <paramref name="B"/> are depends on the reason, see <see cref="Explain"/>.</summary>
public readonly record struct Thought(Reason Reason, Cue Cue = Cue.None, float A = 0, float B = 0)
{
    /// <summary>In words: what it does, and why.</summary>
    public (string What, string Why) Explain()
    {
        string by = Cue switch
        {
            Cue.QueenScent => "It smells the queen and follows that.",
            Cue.HomeMarks => "It follows the home marks to where they are stronger.",
            Cue.SenseOfDirection => "The home marks got it no closer for a while, so it goes by its sense of direction.",
            _ => "",
        };
        return Reason switch
        {
            Reason.None => ("Has not decided anything yet", ""),
            Reason.SetsOutToScout => ("Sets out to scout", $"Nobody called: it went by itself. At its eagerness that happens about {Often(A)}."),
            Reason.AnswersCall => ("Answers a call for help", $"A nestmate came in with food. The call was {Strength(A)}."),
            Reason.PicksUpTrail => ("Picks up a food trail", $"It smells a trail that is {Percent(A)} strong. At its eagerness it joins one from {Percent(B)}."),
            Reason.LosesTrail => ("Loses the trail", "It has become too faint to follow."),
            Reason.TrailEnds => A > 0
                ? ("Loses its way on the trail", "It got no closer for 6 seconds, still inside the nest. It goes on outside.")
                : ("Stops believing the trail", "It got no closer for 6 seconds and found no food with room at it. It leaves trails alone for 90 seconds."),
            Reason.FindsNothing => ("Gives up and goes home", "It looked about for 20 seconds where the trail ended and found nothing."),
            Reason.HasSearchedEnough => ("Has searched long enough", $"It has been out for {Minutes(A)} without finding anything. That is how long it keeps at it."),
            Reason.CannotReachFood => ("Gives up on food it can't reach", "It smelled it for 20 seconds but found no way there."),
            Reason.StoresAndGoesBack => ("Puts its load down and goes back", "There was more left at the food when it took this piece."),
            Reason.StoresAndRests => ("Puts its load down and rests", "It carried the last piece, or its marks had faded: nothing to go back for."),
            Reason.NoNestToFind => ("Goes looking for food instead", "It has looked for a nest for 3 minutes and smells no home anywhere."),
            Reason.NothingToEat => ("Finds nothing to eat at home", $"It is at {Percent(A)} of its strength and smells no sugar in the stores."),
            Reason.PutsBiteBack => ("Puts a bite back", "Whoever it was for has had enough in the meantime."),
            Reason.DiedOld => ("Has died of old age", $"It lived for {N(A)} hours."),
            Reason.Starved => ("Has starved", "It went without food for too long."),
            Reason.IsThirsty => ("Sets out for water", $"It is getting dry, at {Percent(A)} of what it can hold."),
            Reason.NoticesThirst => ("Sets out for water", A >= 1 ? "It is not dry itself, but the queen or many larvae next to it are thirsty." : $"It is not dry itself, but notices thirsty ants or larvae around it ({Percent(A)})."),
            Reason.FindsNoWater => ("Gives up looking for water", $"It found none in time and is at {Percent(A)} of what it can hold. It tries again in a few minutes."),
            Reason.PutsWaterDown => ("Lets the rest of its water go", "Nobody near the queen is thirsty."),
            Reason.DiedOfThirst => ("Has died of thirst", "It went without water for too long."),
            Reason.LooksForWater => ("Looks for water", Cue == Cue.FreshAir ? "It goes out first, towards fresher air." : "It smells no water and no trail to any."),
            Reason.FollowsWaterTrail => ("Follows the water trail", $"Others came this way with water. The trail is {Percent(A)} strong here."),
            Reason.GoesToWater => ("Goes to the water", $"It smells it, {N(A)} cells away."),
            Reason.BringsWater => ("Brings a droplet home", $"It has drunk and shares this with the others. {by}".Trim()),
            Reason.SharesWater => ("Shares out its water", $"Somebody next to it is thirsty. It has {N(A)} sips left."),
            Reason.LooksForThirsty => ("Looks for somebody thirsty", $"It has {N(A)} sips to give."),
            Reason.FeelsCramped => ("Sets out to dig", B > 0.05f ? $"There are {N(A)} ants around it, and it smells that others are digging." : $"There are {N(A)} ants around it: too tight. Nobody digs here yet, so it begins."),
            Reason.FindsNoPlaceToDig => ("Gives up digging", "It found no soil it could take without breaking through. It leaves it to others for 5 minutes."),
            Reason.DropsSoil => ("Drops its grain of soil", A > 0 ? "It goes for another one." : "It has done its share for now."),
            Reason.GoesToDig => ("Goes to where they dig", A > 0 ? $"The scent of digging is {Percent(A)} strong here." : $"It goes back for more. {by}".Trim()),
            Reason.LooksForSoil => ("Looks for a place to dig", "It feels along the walls."),
            Reason.Digs => ("Loosens a grain of soil", A > 0 ? "It begins a new tunnel here." : "This is where the others dig. It takes 4 seconds."),
            Reason.CarriesSoil => ("Carries soil out", Cue == Cue.FreshAir ? "It goes towards fresher air, which leads out." : "It lets go of it some way from the nest."),
            Reason.GoesToDead => ("Goes to a dead nestmate", $"It smells one, {N(A)} cells away. The dead must not lie by the brood."),
            Reason.CarriesDead => ("Carries a dead nestmate out", Cue == Cue.FreshAir ? "It goes towards fresher air, which leads out." : "It lays it down some way from the nest, best where others lie already."),
            Reason.GoesToBrood => ("Goes to move some brood", $"It lies {N(A)} cells away, in the wrong place."),
            Reason.CarriesBroodHome => (A < 0.5f ? "Carries an egg to the queen" : A < 1.5f ? "Carries a larva to the queen" : "Carries a pupa back", $"{(A > 1.5f ? "It found no quiet chamber for it." : "It is fed and looked after there.")} {by}".Trim()),
            Reason.CarriesPupa => ("Carries a pupa to a quiet chamber", "A pupa needs no food, only peace: away from the crowd around the queen, and in the dark."),
            Reason.CleansItself => ("Cleans itself", $"It is {Percent(A)} dusty, and dust makes it slow. It can't reach its own back."),
            Reason.CleansNestmate => ("Cleans a nestmate", "The other one is dusty where it can't reach itself."),
            Reason.PassesOnFood => ("Passes on food", $"It is well fed, at {Percent(A)}, and the one next to it has far less."),
            Reason.CaresForBrood => ("Licks and turns some brood", "Nobody has looked after it for a while. It grows better when somebody does."),
            Reason.StandsGuard => ("Stands guard", A > 0 ? "It stands where the nest opens, for a few minutes." : "It goes up to where the nest opens."),
            Reason.Eats => (B > 0 ? "Eats from the stores" : "Eats what it has found", $"It is hungry: at {Percent(A)} of its strength when it decided to."),
            Reason.GoesHomeToEat => ("Goes home to eat", $"It is hungry, at {Percent(A)} of its strength. {by}".Trim()),
            Reason.FetchesBite => ("Fetches a bite of " + (B > 0 ? "sugar" : "protein"), A > 0 ? "The queen is hungry." : "It smells a hungry larva."),
            Reason.FeedsLarva => ("Feeds a larva", "It takes the bite of protein to the nearest hungry one."),
            Reason.FeedsQueen => ("Feeds the queen", A > 0 ? "Sugar keeps her going." : "She makes her eggs from protein."),
            Reason.Rests => ("Rests in the nest", B > 0.02f
                ? $"It is home. It hears a call for help that is {Strength(B)}: the chance that it goes within a minute is {Percent(A)}."
                : $"It is home and nobody calls. At its eagerness it sets out about {Often(A)}."),
            Reason.HeadsHome => ("Heads home to rest", by),
            Reason.LeavesNest => ("Leaves the nest", "It goes towards fresher air, which leads out."),
            Reason.Scouts => ("Scouts for new food", Cue == Cue.AwayFromHome
                ? "It keeps away from the home marks to get somewhere new, and leaves trails to others."
                : "It has got well away and now goes wherever its way leads. It leaves trails to others."),
            Reason.LooksForFood => ("Looks for food", "It smells neither food nor a trail strong enough to join."),
            Reason.SearchesAround => ("Looks about where the trail ended", "It searches close by. After 20 seconds without luck it goes home."),
            Reason.FollowsTrail => ("Follows a food trail", $"The trail is {Percent(A)} strong here. It goes to where it is stronger."),
            Reason.GoesToFood => ("Goes to food it smells", $"It is {N(A)} cells away and there is still a place at it."),
            Reason.CutsFood => ("Cuts off a piece", "It has reached the food. Cutting takes 3 seconds."),
            Reason.CarriesHome => ("Carries food home", (by + (A > 0 ? " It marks the way, because there is more." : " It leaves no trail: there is nothing more to fetch.")).Trim()),
            Reason.LooksForPile => ("Looks for a place to unload", "It is home, but not yet next to a pile of what it carries."),
            Reason.Patrols => ("Walks its rounds", "Soldiers walk about near the nest and rest in turns. They don't look for food."),
            Reason.QueenStays => ("Stays in her chamber", $"The workers bring her what she needs. Protein for eggs: {Percent(A)}, strength: {Percent(B)}."),
            Reason.QueenShifts => ("Shifts her place a little", "She does that now and then, and never goes far from her own scent."),
            _ => (Reason.ToString(), ""),
        };
    }

    static string N(float v) => v.ToString("0", CultureInfo.InvariantCulture);
    static string Percent(float v) => v is > 0 and < 0.01f ? "less than 1%" : N(v * 100) + "%";
    static string Strength(float v) => (v > 0.6f ? "strong" : v > 0.25f ? "fair" : "faint") + $" ({Percent(v)})";
    static string Minutes(float seconds) => seconds < 90 ? $"{N(seconds)} seconds" : $"{N(seconds / 60)} minutes";

    /// <summary>A chance per minute as how often that is.</summary>
    static string Often(float perMinute)
    {
        if (perMinute <= 0) return "never";
        float every = -1 / MathF.Log(1 - MathF.Min(perMinute, 0.999f));
        return every < 1.5f ? "every minute" : every < 90 ? $"every {N(every)} minutes" : $"every {N(every / 60)} hours";
    }
}

/// <summary>One change of mind: when, why, and where it was.</summary>
public readonly record struct JournalEntry(long Tick, Thought Thought, float X, float Y);

/// <summary>
/// Remembers the last changes of mind of every ant. It only watches: a colony with a journal does exactly what it does
/// without. Leave it out where nobody looks, as in training.
/// </summary>
public sealed class Journal(int perAnt = 40)
{
    /// <summary>What interrupts something for less than this is left out: an ant that shifts in its sleep has not changed its mind.</summary>
    const int Blip = 3 * ColonyClock.TicksPerSecond;

    /// <summary>So many of the dead are remembered, the latest.</summary>
    public const int Dead = 500;

    readonly Dictionary<long, List<JournalEntry>> _entries = new();
    readonly Queue<long> _dead = new();

    /// <summary>Oldest first; empty for an ant it doesn't know.</summary>
    public IReadOnlyList<JournalEntry> Of(long antId) => _entries.TryGetValue(antId, out var l) ? l : Array.Empty<JournalEntry>();

    internal void Note(in Ant a, long tick)
    {
        if (!_entries.TryGetValue(a.Id, out var l)) _entries[a.Id] = l = new List<JournalEntry>();
        if (l.Count > 0 && Same(l[^1].Thought, a.Thought)) return;
        if (l.Count > 1 && Same(l[^2].Thought, a.Thought) && tick - l[^1].Tick < Blip) { l.RemoveAt(l.Count - 1); return; }
        if (l.Count >= perAnt) l.RemoveAt(0);
        l.Add(new(tick, a.Thought, a.X, a.Y));
    }

    /// <summary>The last note of an ant that has died.</summary>
    internal void NoteDeath(in Ant a, long tick)
    {
        Note(a, tick);
        _dead.Enqueue(a.Id);
        if (_dead.Count > Dead) _entries.Remove(_dead.Dequeue());
    }

    /// <summary>The way home by the marks and then by the queen's scent is one way.</summary>
    static bool Same(in Thought a, in Thought b) =>
        a.Reason == b.Reason && (a.Cue == b.Cue || (a.Cue is (Cue.HomeMarks or Cue.QueenScent) && b.Cue is (Cue.HomeMarks or Cue.QueenScent)));
}
