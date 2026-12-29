using NexusDesktop.Colony.Agents;

namespace NexusDesktop.Colony.World;

/// <summary>
/// Finds the ants near a point without looking at all of them. Built once per tick, before any ant acts, so every
/// ant sees the same moment whichever order they are handled in.
/// </summary>
public sealed class SpatialHash
{
    /// <summary>Cells per bucket side.</summary>
    public const int BucketSize = 8;

    readonly Dictionary<int, Region> _regions = new();
    int[] _items = Array.Empty<int>();     // indexes into the ant list, bucket after bucket
    int[] _bucketOf = Array.Empty<int>();
    float[] _x = Array.Empty<float>(), _y = Array.Empty<float>();
    int[] _starts = new int[1];

    readonly record struct Region(int Offset, int Columns, int Rows);

    public void Rebuild(IReadOnlyList<Enclosure> enclosures, ReadOnlySpan<Ant> ants)
    {
        _regions.Clear();
        int buckets = 0;
        foreach (var e in enclosures)
        {
            var r = new Region(buckets, (e.Width + BucketSize - 1) / BucketSize, (e.Height + BucketSize - 1) / BucketSize);
            _regions[e.Id] = r;
            buckets += r.Columns * r.Rows;
        }
        if (_starts.Length != buckets + 1) _starts = new int[buckets + 1]; else Array.Clear(_starts);
        if (_items.Length < ants.Length)
        {
            int size = Math.Max(ants.Length, _items.Length * 2);
            _items = new int[size]; _bucketOf = new int[size]; _x = new float[size]; _y = new float[size];
        }
        for (int i = 0; i < ants.Length; i++)
        {
            var r = _regions[ants[i].Enclosure];
            _x[i] = ants[i].X; _y[i] = ants[i].Y;
            int b = r.Offset + (int)ants[i].Y / BucketSize * r.Columns + (int)ants[i].X / BucketSize;
            _bucketOf[i] = b;
            _starts[b + 1]++;
        }
        for (int b = 0; b < buckets; b++) _starts[b + 1] += _starts[b];
        // backwards, so each bucket ends up in ant order; the counts become the start positions again
        for (int i = ants.Length - 1; i >= 0; i--) _items[--_starts[_bucketOf[i] + 1]] = i;
        for (int b = 0; b < buckets; b++) _starts[b] = _starts[b + 1];
        _starts[buckets] = ants.Length;
    }

    /// <summary>
    /// Writes the indexes of the ants within <paramref name="radius"/> cells into <paramref name="found"/> and returns
    /// how many there are. Stops when it is full. The order is always the same for the same colony.
    /// </summary>
    public int Near(int enclosure, float x, float y, float radius, Span<int> found)
    {
        if (!_regions.TryGetValue(enclosure, out var r) || !(radius >= 0)) return 0;
        int x0 = Bucket(x - radius, r.Columns), x1 = Bucket(x + radius, r.Columns);
        int y0 = Bucket(y - radius, r.Rows), y1 = Bucket(y + radius, r.Rows);
        int n = 0;
        for (int by = y0; by <= y1; by++)
            for (int bx = x0; bx <= x1; bx++)
            {
                int b = r.Offset + by * r.Columns + bx;
                for (int k = _starts[b]; k < _starts[b + 1]; k++)
                {
                    int i = _items[k];
                    float dx = _x[i] - x, dy = _y[i] - y;
                    if (dx * dx + dy * dy > radius * radius) continue;
                    if (n == found.Length) return n;
                    found[n++] = i;
                }
            }
        return n;
    }

    static int Bucket(float v, int count) => (int)Math.Clamp(MathF.Floor(v / BucketSize), 0, count - 1);
}
