using NexusDesktop.Colony.Agents;

namespace NexusDesktop.Colony.World;

/// <summary>
/// The colony's headquarters: soil with a founding nest, a grassy top, a small jungle tree, a fallen log, a stone and
/// a water dish.
/// Only the shapes that ants can climb: how it looks in the room is for the models that go over them.
/// </summary>
public static class Terrarium
{
    public const int Width = 256, Height = 192;
    /// <summary>The column the water dish stands in.</summary>
    public const int Dish = 144;
    const int Box = 1;

    /// <summary>The commands for a new colony; they expect to be its first.</summary>
    public static IEnumerable<ColonyCommand> Headquarters(ulong seed)
    {
        yield return new AddEnclosure(Width, Height, Climate.Default);
        for (int x = 1; x < Width - 1; x++) yield return Cells(x, Ground(x), 1, Height, Material.Soil);

        // stones in the ground and one on it
        foreach (var c in Blob(52, 140, 13, 7, Material.Stone)) yield return c;
        foreach (var c in Blob(214, 158, 17, 9, Material.Stone)) yield return c;
        foreach (var c in Blob(34, Ground(34) - 4, 12, 9, Material.Stone)) yield return c;

        // the fallen log
        for (int x = 66; x <= 100; x++)
        {
            int thick = x is 66 or 100 ? 4 : 6;
            yield return Cells(x, Ground(x) - thick, 1, thick, Material.Wood);
        }

        // the tree: a trunk that leans a little, branches, and leaves at their ends
        const int foot = 188;
        int bottom = Ground(foot);
        (float X, float Y) Trunk(float up) => (foot + 9 * MathF.Sin(up * 1.9f) - 4 * up, bottom - 76 * up);
        foreach (var c in Limb(Trunk, 0, 1, 5.5f, 2.2f)) yield return c;
        foreach (var (from, dx, dy, leaf) in new[] { (0.42f, -34f, -13f, 9f), (0.55f, 30f, -12f, 10f), (0.74f, -26f, -14f, 9f), (0.86f, 24f, -9f, 8f) })
        {
            var (sx, sy) = Trunk(from);
            foreach (var c in Limb(t => (sx + dx * t, sy + dy * t * t), 0, 1, 1.8f, 1)) yield return c;
            foreach (var c in Blob((int)(sx + dx), (int)(sy + dy), leaf, leaf * 0.45f, Material.Leaf)) yield return c;
        }
        var (tx, ty) = Trunk(1);
        foreach (var c in Blob((int)tx, (int)ty, 15, 7, Material.Leaf)) yield return c;

        // grass, thinner under the tree and not where the nest opens
        var rng = Rng.For(seed, -1);
        for (float x = 4; x < Width - 4; x += rng.Range(3, 9))
        {
            if (x is > 112 and < 133 or > 64 and < 102 or > 20 and < 48 or > 178 and < 198) continue;
            float lean = rng.Range(-0.35f, 0.35f);
            int tall = (int)rng.Range(4, 12), root = Ground((int)x);
            if (MathF.Abs(x - Dish) < 11) continue;                      // where the dish stands
            for (int i = 0; i < tall; i++)
            {
                // where it leans over, both cells: ants can't step across a corner
                int here = (int)(x + lean * i), next = (int)(x + lean * (i + 1));
                yield return Cells(Math.Min(here, next), root - 1 - i, 1 + Math.Abs(next - here), 1, Material.Leaf);
            }
        }

        // the water dish
        yield return new AddDish(Box, Dish + 0.5f, 90.5f);

        // the founding nest
        yield return Cells(120, 90, 5, 62, Material.Open);
        yield return Cells(96, 124, 26, 4, Material.Open);
        yield return Cells(80, 118, 20, 12, Material.Open);
        yield return Cells(124, 136, 24, 4, Material.Open);
        yield return Cells(146, 130, 22, 13, Material.Open);
        yield return Cells(106, 150, 34, 14, Material.Open);

        yield return new AddAnts(Box, 122.5f, 160.5f, Caste.Queen, 1);
    }

    /// <summary>The first soil row of a column: gently uneven ground.</summary>
    public static int Ground(int x) => (int)(102 + 2.6f * MathF.Sin(x * 0.045f) + 1.7f * MathF.Sin(x * 0.11f + 1));

    static SetMaterial Cells(int x, int y, int w, int h, Material m) => new(Box, x, y, w, h, m);

    static IEnumerable<SetMaterial> Blob(int cx, int cy, float rx, float ry, Material m)
    {
        for (int y = (int)-ry; y <= (int)ry; y++)
        {
            int half = (int)(rx * MathF.Sqrt(1 - y * y / (ry * ry)));
            yield return Cells(cx - half, cy + y, 2 * half + 1, 1, m);
        }
    }

    static IEnumerable<SetMaterial> Limb(Func<float, (float X, float Y)> at, float from, float to, float thick, float thin)
    {
        const int steps = 90;
        for (int i = 0; i <= steps; i++)
        {
            float t = from + (to - from) * i / steps, half = thick + (thin - thick) * t;
            var (x, y) = at(t);
            int size = Math.Max(2, (int)MathF.Round(half));    // thinner would leave gaps at the corners
            yield return Cells((int)(x - half / 2), (int)(y - half / 2), size, size, Material.Wood);
        }
    }
}
