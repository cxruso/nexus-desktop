using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Viewer;

/// <summary>
/// The real terrarium with a young colony in it and something to find. Life goes ten times as fast as it will in the room,
/// or there would be nothing to see of it for hours.
/// </summary>
static class DemoTerrarium
{
    public static ColonySim New(ulong seed)
    {
        var s = new ColonySim(seed);
        foreach (var c in Terrarium.Headquarters(seed)) s.Enqueue(c);
        s.Enqueue(new AddAnts(1, 122.5f, 156.5f, Caste.Worker, 50));
        s.Enqueue(new AddAnts(1, 150.5f, 138.5f, Caste.Major, 4));
        s.Enqueue(new AddAnts(1, 122.5f, 110.5f, Caste.Soldier, 3));
        s.Enqueue(new AddFood(1, 58.5f, 80.5f, FoodKind.Sugar, 60));
        s.Enqueue(new AddFood(1, 224.5f, 80.5f, FoodKind.Protein, 40));
        s.Enqueue(new SetNature(1, Nature.Default));
        s.Enqueue(new SetPace(10));
        return s;
    }
}
