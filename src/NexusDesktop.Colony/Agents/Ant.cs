namespace NexusDesktop.Colony.Agents;

/// <summary>The numbers are in saved colonies: only ever add at the end.</summary>
public enum Caste : byte { Worker = 0, Major = 1, Soldier = 2, Queen = 3 }

/// <summary>
/// What an ant is busy with. The rest of the design's eleven behaviours come with the steps that make them possible.
/// The numbers are in saved colonies: only ever add at the end.
/// </summary>
public enum Behaviour : byte { Explore = 0, Rest = 1 }

/// <summary>
/// One ant. Hunger, health, what it carries and the network's memory come with the steps that need them. A struct in one array, so change it in place (ref), never through a copy.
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
    public Rng Rng;
}
