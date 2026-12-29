using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.Persistence;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Tests;

/// <summary>A small colony with a bit of everything, for the tests.</summary>
static class Scene
{
    public static ColonySim New(ulong seed = 7, int ants = 60)
    {
        var sim = new ColonySim(seed) { Refused = (c, why) => throw new InvalidOperationException($"{c}: {why}") };
        sim.Enqueue(new AddEnclosure(96, 64, new Climate(26, 0.7f, 0.2f)));
        sim.Enqueue(new AddEnclosure(48, 32, Climate.Default));
        sim.Enqueue(new SetMaterial(1, 1, 30, 94, 33, Material.Soil));
        sim.Enqueue(new SetMaterial(1, 40, 30, 4, 20, Material.Open));
        sim.Enqueue(new AddFood(2, 10.5f, 8.5f, FoodKind.Protein, 40));
        sim.Enqueue(new AddAnts(1, 42.5f, 20.5f, Caste.Worker, ants));
        sim.Enqueue(new AddAnts(2, 20.5f, 20.5f, Caste.Soldier, 5));
        return sim;
    }

    public static string Print(ColonySim s) => ColonyFormat.Fingerprint(s);
}
