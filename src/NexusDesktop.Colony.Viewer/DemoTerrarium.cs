using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Viewer;

/// <summary>Something to look at: ground with a ready-made nest, since ants can't dig yet. Not the real terrarium.</summary>
static class DemoTerrarium
{
    public static ColonySim New(ulong seed)
    {
        var s = new ColonySim(seed);
        void Dig(int x, int y, int w, int h) => s.Enqueue(new SetMaterial(1, x, y, w, h, Material.Open));
        void Rock(int x, int y, int w, int h) => s.Enqueue(new SetMaterial(1, x, y, w, h, Material.Stone));

        s.Enqueue(new AddEnclosure(256, 192, Climate.Default));
        s.Enqueue(new SetMaterial(1, 1, 64, 254, 127, Material.Soil));
        Rock(30, 58, 22, 14); Rock(196, 120, 30, 16); Rock(60, 150, 18, 10);
        Dig(120, 64, 5, 90);                                   // shaft
        Dig(84, 92, 36, 4); Dig(66, 86, 22, 14);               // left tunnel and chamber
        Dig(125, 110, 40, 4); Dig(160, 102, 26, 16);           // right
        Dig(104, 150, 40, 18);                                 // bottom
        s.Enqueue(new AddFood(1, 210.5f, 62.5f, FoodKind.Sugar, 60));
        s.Enqueue(new AddFood(1, 80.5f, 62.5f, FoodKind.Protein, 40));
        s.Enqueue(new AddAnts(1, 122.5f, 158.5f, Caste.Queen, 1));
        s.Enqueue(new AddAnts(1, 122.5f, 156.5f, Caste.Worker, 130));
        s.Enqueue(new AddAnts(1, 172.5f, 110.5f, Caste.Major, 12));
        s.Enqueue(new AddAnts(1, 122.5f, 66.5f, Caste.Soldier, 8));
        return s;
    }
}
