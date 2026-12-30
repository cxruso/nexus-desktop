namespace NexusDesktop.Colony.World;

/// <summary>The numbers are in saved colonies: only ever add at the end.</summary>
public enum FoodKind : byte { Sugar = 0, Protein = 1 }

/// <summary>
/// A piece of food that stays where it is. Ants cut off one load at a time and carry it home, each on its own.
/// <paramref name="Stored"/>: a pile in the nest, which nobody takes for a find.
/// <paramref name="Eaten"/>: the bites gone from the last of its loads, 0 to 9.
/// </summary>
public sealed record FoodItem(long Id, int Enclosure, float X, float Y, FoodKind Kind, int Loads, bool Stored = false, int Eaten = 0)
{
    /// <summary>How many ants fit around it, on their way included.</summary>
    public const int Places = 6;
}
