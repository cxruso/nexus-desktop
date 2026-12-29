using System.Numerics;

namespace NexusDesktop.Colony.World;

/// <summary>One update of one field: spreads it to the four neighbours, then fades it.</summary>
public static class FieldMath
{
    /// <summary>
    /// Anything weaker is set to 0. Without this a fading scent never quite ends, and such tiny numbers are very slow
    /// to calculate with.
    /// </summary>
    public const float Smallest = 1e-5f;

    /// <summary>
    /// For each cell: value + share * (the sum of differences to its passable neighbours), then * keep + add.
    /// <paramref name="passable"/> is 1 or 0 per cell, and 0 along the whole border, so no neighbour is ever outside.
    /// Nothing flows into or out of a cell with 0, so walls hold a scent in. Returns false when all of it is 0.
    /// Several cells are done at once; each is calculated on its own, so the result does not depend on how many.
    /// </summary>
    public static bool Step(ReadOnlySpan<float> from, Span<float> to, ReadOnlySpan<float> passable, int width, int height,
        float share, float keep, float add)
    {
        int n = width * height, lanes = Vector<float>.Count;
        if (from.Length != n || to.Length != n || passable.Length != n) throw new ArgumentException("field size does not match the grid");
        var any = Vector<float>.Zero;
        bool some = false;
        to.Clear();
        for (int y = 1; y < height - 1; y++)
        {
            int start = y * width + 1, len = width - 2;
            var c = from.Slice(start, len); var l = from.Slice(start - 1, len); var r = from.Slice(start + 1, len);
            var u = from.Slice(start - width, len); var d = from.Slice(start + width, len);
            var pc = passable.Slice(start, len); var pl = passable.Slice(start - 1, len); var pr = passable.Slice(start + 1, len);
            var pu = passable.Slice(start - width, len); var pd = passable.Slice(start + width, len);
            var o = to.Slice(start, len);

            int x = 0;
            var vShare = new Vector<float>(share); var vKeep = new Vector<float>(keep);
            var vAdd = new Vector<float>(add); var vSmall = new Vector<float>(Smallest);
            for (; x <= len - lanes; x += lanes)
            {
                var v = At(c, x);
                var flow = At(pl, x) * (At(l, x) - v) + At(pr, x) * (At(r, x) - v) + At(pu, x) * (At(u, x) - v) + At(pd, x) * (At(d, x) - v);
                v = At(pc, x) * ((v + vShare * flow) * vKeep + vAdd);
                v = Vector.ConditionalSelect(Vector.GreaterThan(Vector.Abs(v), vSmall), v, Vector<float>.Zero);
                v.CopyTo(o.Slice(x, lanes));
                any = Vector.Max(any, Vector.Abs(v));
            }
            for (; x < len; x++)
            {
                var v = c[x];
                var flow = pl[x] * (l[x] - v) + pr[x] * (r[x] - v) + pu[x] * (u[x] - v) + pd[x] * (d[x] - v);
                v = pc[x] * ((v + share * flow) * keep + add);
                o[x] = MathF.Abs(v) > Smallest ? v : 0;
                some |= o[x] != 0;
            }
        }
        return some || Vector.GreaterThanAny(any, Vector<float>.Zero);
    }

    static Vector<float> At(ReadOnlySpan<float> s, int i) => new(s.Slice(i, Vector<float>.Count));
}
