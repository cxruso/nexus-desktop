using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony;

/// <summary>Something the user (or a training scenario) does to the colony's surroundings. Applied at the start of a tick.</summary>
public abstract record ColonyCommand;

/// <summary>A new empty enclosure. Ids count up from 1 in the order enclosures are added.</summary>
public sealed record AddEnclosure(int Width, int Height, Climate Climate) : ColonyCommand;

public sealed record SetClimate(int Enclosure, Climate Climate) : ColonyCommand;

/// <summary>
/// Fills a rectangle of cells. Open makes soil and stone dug and leaves air alone; Dug gives air a back wall too.
/// Cells with an ant or food in them stay open; the glass border never changes.
/// </summary>
public sealed record SetMaterial(int Enclosure, int X, int Y, int Width, int Height, Material Material) : ColonyCommand;

public sealed record AddFood(int Enclosure, float X, float Y, FoodKind Kind, int Loads) : ColonyCommand;

public sealed record AddAnts(int Enclosure, float X, float Y, Caste Caste, int Count) : ColonyCommand;

/// <summary>A command and the tick it was applied in.</summary>
public readonly record struct LoggedCommand(long Tick, ColonyCommand Command);
