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
}

/// <summary>What an ant holds in its jaws. The numbers are in saved colonies: only ever add at the end.</summary>
public enum Load : byte { None = 0, Sugar = 1, Protein = 2 }

/// <summary>
/// One ant. Hunger, health and the network's memory come with the steps that need them. A struct in one array, so change it in place (ref), never through a copy.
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
    public Rng Rng;
    /// <summary>Why it does what it does, for whoever looks. Not saved: it is there again after the next decision.</summary>
    public Thought Thought;
}
