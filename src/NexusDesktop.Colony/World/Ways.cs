using System.Numerics;

namespace NexusDesktop.Colony.World;

/// <summary>
/// How to walk to a place close by. A smell comes round corners the way an ant has to go too: straight at it would end
/// at a wall, or up the wrong blade of grass. For every place asked for there is a small map of the steps to it,
/// kept until the ground changes. Only a memory of what follows from the cells, so it is not saved.
/// </summary>
sealed class Ways
{
    /// <summary>How far around a place its map reaches, in cells.</summary>
    public const int Radius = 16;
    const int Side = 2 * Radius + 1, MaxMaps = 4_000;
    const byte Never = 255;

    readonly Enclosure _e;
    readonly Dictionary<int, byte[]> _maps = new();
    readonly List<int> _old = new();
    readonly int[] _queue = new int[Side * Side];

    public Ways(Enclosure e) => _e = e;

    public void Forget() => _maps.Clear();

    /// <summary>Forgets the maps that a change in this cell could matter to.</summary>
    public void Forget(int x, int y)
    {
        _old.Clear();
        foreach (int key in _maps.Keys)
            if (Math.Abs(key % _e.Width - x) <= Radius + 1 && Math.Abs(key / _e.Width - y) <= Radius + 1) _old.Add(key);
        foreach (int key in _old) _maps.Remove(key);
    }

    /// <summary>Steps from a cell to a place along footholds; -1 if there is no way within <see cref="Radius"/>.</summary>
    public int Steps(int fromX, int fromY, int toX, int toY)
    {
        int c = fromX - toX + Radius, r = fromY - toY + Radius;
        if (c is < 0 or >= Side || r is < 0 or >= Side || !_e.Contains(toX, toY)) return -1;
        byte steps = To(toX, toY)[r * Side + c];
        return steps == Never ? -1 : steps;
    }

    /// <summary>
    /// Where to head for now: of the cells it can get to in three steps (<paramref name="reach"/>, see <see cref="Enclosure.Reachable"/>)
    /// the one closest to the place by foot, and of equals the one most in its direction.
    /// </summary>
    public (float X, float Y) Next(float fromX, float fromY, float toX, float toY, ulong reach)
    {
        int x = (int)fromX, y = (int)fromY, tx = (int)toX, ty = (int)toY;
        int now = Steps(x, y, tx, ty);
        if (now <= 3) return (toX, toY);
        float dx = toX - fromX, dy = toY - fromY, best = float.MinValue;
        var to = (toX, toY);
        for (ulong left = reach & ~(1UL << 27); left != 0; left &= left - 1)
        {
            int bit = BitOperations.TrailingZeroCount(left), cx = (bit & 7) - 3, cy = (bit >> 3) - 3;
            int steps = Steps(x + cx, y + cy, tx, ty);
            if (steps < 0 || steps >= now) continue;
            float score = -1_000 * steps + (cx * dx + cy * dy) / MathF.Sqrt((cx * cx + cy * cy) * (dx * dx + dy * dy) + 1e-6f);
            if (score > best) { best = score; to = (x + cx + 0.5f, y + cy + 0.5f); }
        }
        return to;
    }

    byte[] To(int toX, int toY)
    {
        int key = toY * _e.Width + toX;
        if (_maps.TryGetValue(key, out var map)) return map;
        if (_maps.Count >= MaxMaps) _maps.Clear();
        map = new byte[Side * Side];
        Array.Fill(map, Never);
        int head = 0, tail = 0;
        map[Radius * Side + Radius] = 0;
        _queue[tail++] = Radius * Side + Radius;
        while (head < tail)
        {
            int at = _queue[head++], r = at / Side, c = at % Side;
            if (map[at] >= Never - 1) continue;
            for (int nr = Math.Max(0, r - 1); nr <= Math.Min(Side - 1, r + 1); nr++)
                for (int nc = Math.Max(0, c - 1); nc <= Math.Min(Side - 1, c + 1); nc++)
                {
                    int n = nr * Side + nc;
                    if (map[n] != Never || !_e.CanStand(toX + nc - Radius + 0.5f, toY + nr - Radius + 0.5f)) continue;
                    map[n] = (byte)(map[at] + 1);
                    _queue[tail++] = n;
                }
        }
        return _maps[key] = map;
    }
}
