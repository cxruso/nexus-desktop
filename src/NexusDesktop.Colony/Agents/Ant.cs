namespace NexusDesktop.Colony.Agents;

/// <summary>The numbers are in saved colonies: only ever add at the end.</summary>
public enum Caste : byte { Worker = 0, Major = 1, Soldier = 2, Queen = 3 }

/// <summary>
/// What an ant is busy with. The rest of the design's eleven behaviours come with the steps that make them possible.
/// The numbers are in saved colonies: only ever add at the end.
/// </summary>
public enum Behaviour : byte
{
    Explore = 0,
    /// <summary>Goes home if it is out, then stays put.</summary>
    Rest = 1,
    /// <summary>Looks for food away from the nest, takes a load, brings it home.</summary>
    Forage = 2,
    FollowTrail = 3,
    /// <summary>Goes to eat: home to the stores, or at food it has found.</summary>
    Eat = 4,
    /// <summary>Fetches bites from the stores for larvae and the queen.</summary>
    Tend = 5,
    /// <summary>Goes to drink, and to bring some home.</summary>
    FetchWater = 6,
    /// <summary>Carries a droplet home and shares it out.</summary>
    BringWater = 7,
    /// <summary>Goes to where the nest is being dug, or begins somewhere, and takes a grain of soil.</summary>
    Dig = 8,
    /// <summary>Takes it out and lets go of it some way from the nest.</summary>
    CarrySoil = 9,
    /// <summary>Takes a dead nestmate out of the nest.</summary>
    ClearDead = 10,
    /// <summary>Takes an egg, larva or pupa to where it is better off.</summary>
    MoveBrood = 11,
    /// <summary>Cleans itself, or a nestmate next to it.</summary>
    Groom = 12,
    /// <summary>Passes on some of what it has eaten.</summary>
    ShareFood = 13,
    /// <summary>Licks and turns brood where it lies.</summary>
    CheckBrood = 14,
    /// <summary>Stands by the way into the nest.</summary>
    Guard = 15,
}

/// <summary>What an ant holds in its jaws. The numbers are in saved colonies: only ever add at the end.</summary>
public enum Load : byte { None = 0, Sugar = 1, Protein = 2, SugarBite = 3, ProteinBite = 4, Water = 5, Soil = 6, Corpse = 7, Brood = 8 }

/// <summary>
/// One ant. The network's memory comes with the step that needs it. A struct in one array, so change it in place (ref), never through a copy.
/// </summary>
public struct Ant
{
    public long Id;
    public Caste Caste;
    public int Enclosure;
    /// <summary>In cells, within its enclosure.</summary>
    public float X, Y;
    /// <summary>Radians: 0 is right, a quarter turn is down.</summary>
    public float Heading;
    /// <summary>Cells per second.</summary>
    public float Speed;
    public long BornTick;
    public Behaviour Behaviour;
    /// <summary>When it began doing that.</summary>
    public long BehaviourTick;
    /// <summary>Where the last decision wants to go (radians) and how fast (cells per second); <see cref="Motor"/> does the walking.</summary>
    public float WantHeading, WantSpeed;
    /// <summary>0..1, for life: how little it takes to send it out for food. The nest never empties at once because of it.</summary>
    public float Eagerness;
    public Load Carries;
    /// <summary>The strength it marks its way with: full at the nest (at the food), less the further it has come.</summary>
    public float HomeMark, FoodMark;
    /// <summary>What <see cref="FoodMark"/> was at the food: how good the find is.</summary>
    public float FoundMark;
    /// <summary>The food it is going to or cutting; 0 for none. Others see that it is spoken for.</summary>
    public long Target;
    /// <summary>Since when.</summary>
    public long TargetTick;
    /// <summary>When it has finished cutting; 0 when it isn't.</summary>
    public long BusyUntil;
    /// <summary>It has been to the end of a trail for nothing, or after food it couldn't get to, and leaves both alone until then.</summary>
    public long IgnoresUntil;
    /// <summary>On this trip it looks for something new and leaves trails to others.</summary>
    public bool Scouts;
    /// <summary>Where it was last in the nest: it keeps track of which way that is, wherever it walks.</summary>
    public float HomeX, HomeY;
    /// <summary>The strongest the scent it follows has been, and when: without progress for a while it tries something else.</summary>
    public float Best;
    public long BestTick;
    /// <summary>Until then it goes by its sense of direction instead of by scent.</summary>
    public long DetourUntil;
    /// <summary>Until then it walks about a little in the middle of a rest.</summary>
    public long StirsUntil;
    /// <summary>In hours of life, and how many it has: see <see cref="Life"/>.</summary>
    public double AgeHours, LifeHours;
    /// <summary>0 (starving) to 1 (full).</summary>
    public float Energy;
    /// <summary>1, falling once it starves; dead at 0.</summary>
    public float Health;
    /// <summary>Queens only: what she has to make eggs of, 0..1, and how far the next one is.</summary>
    public float Protein;
    public double EggReady;
    /// <summary>The larva it is going to feed, or minus the queen's id; 0 for none.</summary>
    public long Tends;
    /// <summary>There was nothing to eat at home; until then it goes on without.</summary>
    public long NoMealUntil;
    /// <summary>0 (dry) to 1. Dry it is slow, and dies in the end.</summary>
    public float Water;
    /// <summary>What is left of the droplet it carries.</summary>
    public byte Sips;
    /// <summary>It has looked for water for nothing; until then it leaves it at that.</summary>
    public long NoWaterUntil;
    /// <summary>It found nothing to dig, or has done its share; until then it leaves it to others.</summary>
    public long NoDigUntil;
    /// <summary>The brood it goes for or carries, or minus the dead ant's id; 0 for none.</summary>
    public long Fetches;
    /// <summary>It has searched for food in vain; until then it leaves that to others.</summary>
    public long TiredUntil;
    /// <summary>0 (clean) to 1: from walking about outside, digging and the dead. Dusty, it is slower.</summary>
    public float Dust;
    /// <summary>When it has loosened the grain it is at; 0 when it isn't at one.</summary>
    public long DigDone;
    public Rng Rng;

    /// <summary>0 when born, 1 at the end. The young look after the brood, the old go out.</summary>
    public readonly float AgeShare => LifeHours > 0 ? (float)Math.Min(1, AgeHours / LifeHours) : 0;
    /// <summary>Why it does what it does, for whoever looks. Not saved: it is there again after the next decision.</summary>
    public Thought Thought;
}
