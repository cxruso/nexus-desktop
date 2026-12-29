namespace NexusDesktop.Colony.Agents;

/// <summary>The numbers are in saved colonies: only ever add at the end.</summary>
public enum Caste : byte { Worker = 0, Major = 1, Soldier = 2, Queen = 3 }

/// <summary>
/// One ant. Only what the skeleton uses: hunger, health, what it carries and the network's memory come with the steps
/// that need them. A struct in one array, so change it in place (ref), never through a copy.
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
    public Rng Rng;
}
