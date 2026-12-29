namespace NexusDesktop.Colony.World;

/// <summary>The numbers are in saved colonies: only ever add at the end.</summary>
public enum FoodKind : byte { Sugar = 0, Protein = 1 }

/// <summary>A piece of food that stays where it is. Ants take it home one load at a time, each on its own.</summary>
public sealed record FoodItem(long Id, int Enclosure, float X, float Y, FoodKind Kind, int Loads);
