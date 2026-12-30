using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Agents;

/// <summary>
/// The numbers of life, in hours of colony time at pace 1. Together they decide how big a colony can get: births per hour
/// times how long a worker lives, as far as the food goes.
/// </summary>
public static class Life
{
    // from egg to ant about two and a half hours, if it is warm and the larva is fed
    public const double EggHours = 0.7, LarvaHours = 1, PupaHours = 0.8;
    /// <summary>A full larva is empty after this. It then stops growing and waits, and is dead after <see cref="StarvesAfter"/>.</summary>
    public const double LarvaFullHours = 0.7, StarvesAfter = 4;
    /// <summary>A full ant is empty after this: resting, walking, and the queen.</summary>
    public const double RestingHours = 12, WalkingHours = 4, QueenHours = 8;
    /// <summary>An empty ant dies after this, and a fed one recovers in it.</summary>
    public const double WeakeningHours = 1.5;
    /// <summary>
    /// An ant that has drunk its fill is dry after this, the queen a bit sooner. Dry, an ant walks slowly and a queen lays
    /// nothing; it takes long to die of it, so a dish forgotten for a day or two does not end the colony.
    /// </summary>
    public const double DryHours = 12, QueenDryHours = 9, DiesOfThirstHours = 20;
    /// <summary>A larva is dry after this and waits with growing until it gets a sip.</summary>
    public const double LarvaDryHours = 1.2;
    public const float DrySpeed = 0.6f;
    /// <summary>What a queen lays when she wants for nothing.</summary>
    public const double EggsPerHour = 36;
    /// <summary>A dead ant is gone after this.</summary>
    public const double CorpseHours = 3;
    /// <summary>It begins to smell after this: time enough to take it out.</summary>
    public const double SmellsAfterHours = 0.3;
    /// <summary>
    /// Brood stops growing where it smells of the dead more than this, and dies of it as of other hardship. One dead ant is
    /// enough for what lies within some six cells.
    /// </summary>
    public const float Stench = 1.5f;

    /// <summary>A load is this many bites. One bite nearly fills an ant, half fills a larva, or is the protein of two eggs.</summary>
    public const int BitesPerLoad = 10;
    public const float BiteFillsAnt = 0.6f, BiteFillsLarva = 0.5f, BiteFillsQueen = 0.3f, BiteProtein = 0.1f, EggProtein = 0.05f;

    /// <summary>Below this an ant wants to eat: 0.3 to 0.45, each its own.</summary>
    public static float HungryBelow(in Ant a) => 0.3f + 0.15f * a.Eagerness;
    /// <summary>Below this a larva is fed, and the queen of either kind.</summary>
    public const float LarvaHungryBelow = 0.55f, QueenHungryBelow = 0.75f;

    /// <summary>A droplet is this many sips. One is half of what an ant holds, and all a larva does.</summary>
    public const int SipsPerDroplet = 8;
    public const float SipFillsAnt = 0.5f;
    /// <summary>Below this somebody takes a sip when offered one.</summary>
    public const float TakesWaterBelow = 0.5f;
    /// <summary>Below this an ant goes to the water itself: 0.2 to 0.35, each its own.</summary>
    public static float ThirstyBelow(in Ant a) => 0.2f + 0.15f * a.Eagerness;

    // Everyday things go by the clock and not by the pace of life, so that there is always something going on.
    /// <summary>How much slower the dustiest ant is.</summary>
    public const float DustSlows = 0.25f;
    /// <summary>What an ant gathers per second in the nest and outside, per grain it digs, and from a dead nestmate.</summary>
    public const float DustInside = 0.001f, DustOutside = 0.002f, DustPerGrain = 0.1f, DustOfTheDead = 0.4f;
    /// <summary>Per decision. By itself an ant doesn't get cleaner than <see cref="OutOfReach"/>: for its back it needs another.</summary>
    public const float CleansSelf = 0.004f, CleansOther = 0.006f, OutOfReach = 0.15f;
    /// <summary>What an ant passes on at once, and how much more it must have to do so.</summary>
    public const float FoodPassedOn = 0.15f, SharesFrom = 0.25f;
    /// <summary>
    /// Seconds until nothing is left of being looked after, from which level (0..1) on brood wants it again, and how much slower
    /// it grows when nobody does.
    /// </summary>
    public const float CaredForSeconds = 120, WantsCareBelow = 0.3f, NeglectSlows = 0.2f;

    public static double Lifespan(Caste c) => c switch { Caste.Queen => 1_500, Caste.Major => 38, Caste.Soldier => 34, _ => 30 };

    /// <summary>How fast brood grows at a temperature: best at 26 °C, not at all below 12 and above 38.</summary>
    public static float Warmth(float celsius) => Math.Clamp(1 - (celsius < 26 ? (26 - celsius) / 14 : (celsius - 26) / 12), 0, 1);
}

/// <summary>The numbers are in saved colonies: only ever add at the end.</summary>
public enum Stage : byte { Egg = 0, Larva = 1, Pupa = 2 }

/// <summary>An ant to be.</summary>
public struct Brood
{
    public long Id;
    public int Enclosure;
    public float X, Y;
    public Stage Stage;
    /// <summary>What it will be.</summary>
    public Caste Caste;
    /// <summary>0..1 through its stage.</summary>
    public double Grown;
    /// <summary>0..1, larvae only.</summary>
    public float Fed;
    /// <summary>0..1, larvae only.</summary>
    public float Water;
    /// <summary>0..1: how lately somebody has licked and turned it.</summary>
    public float Care;
    /// <summary>Hours it has gone hungry, too cold, too hot or too dry.</summary>
    public double Suffers;
    /// <summary>The ant that carries it; 0 when it lies.</summary>
    public long CarriedBy;

    public readonly bool Thirsty => Stage == Stage.Larva && Water < Life.TakesWaterBelow;
    public readonly bool Hungry => Stage == Stage.Larva && Fed < Life.LarvaHungryBelow;
}

/// <summary>A dead ant, there for a while.</summary>
public struct Corpse
{
    public long AntId;
    public int Enclosure;
    public float X, Y;
    public Caste Caste;
    public double Hours;
    /// <summary>The ant that carries it; 0 when it lies.</summary>
    public long CarriedBy;
}

/// <summary>What has happened in a colony so far.</summary>
public record struct Tally(long EggsLaid, long Born, long DiedOld, long Starved, long BroodLost, long DiedOfThirst = 0);

/// <summary>What a terrarium gives by itself, in loads per hour at pace 1: nectar on the leaves, now and then a small insect.</summary>
public readonly record struct Nature(float Nectar, float Insects)
{
    /// <summary>Enough for a colony of about two hundred.</summary>
    public static readonly Nature Default = new(11, 4);
    public bool IsValid => Nectar is >= 0 and <= 1_000 && Insects is >= 0 and <= 1_000;
}
