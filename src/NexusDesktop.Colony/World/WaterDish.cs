namespace NexusDesktop.Colony.World;

/// <summary>
/// A shallow dish of water on the ground, filled by the user. <paramref name="Sips"/>: what is left in it; an ant that is
/// dry through drinks two.
/// </summary>
public sealed record WaterDish(long Id, int Enclosure, float X, float Y, float Sips)
{
    /// <summary>A full dish: about 90 hours of running time for 250 ants, less than 30 for eight hundred.</summary>
    public const float Full = 8_000;
    /// <summary>Cells from its middle to its edge.</summary>
    public const float Half = 5;
}
