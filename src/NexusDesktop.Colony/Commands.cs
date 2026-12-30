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

/// <summary>How fast life goes: 1 is normal, 0 stops it, see <see cref="ColonySim.Pace"/>.</summary>
public sealed record SetPace(float Pace) : ColonyCommand;

/// <summary>What the ants are inclined to from now on; every colony starts with <see cref="Agents.Temperament.Default"/>.</summary>
public sealed record SetTemperament(Temperament Temperament) : ColonyCommand;

/// <summary>What an enclosure gives by itself.</summary>
public sealed record SetNature(int Enclosure, Nature Nature) : ColonyCommand;

/// <summary>A full dish of water, on the ground below that point.</summary>
public sealed record AddDish(int Enclosure, float X, float Y) : ColonyCommand;
public sealed record FillDish(long Dish) : ColonyCommand;
public sealed record RemoveDish(long Dish) : ColonyCommand;

/// <summary>A command and the tick it was applied in.</summary>
public readonly record struct LoggedCommand(long Tick, ColonyCommand Command);
