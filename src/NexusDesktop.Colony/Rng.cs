namespace NexusDesktop.Colony;

/// <summary>
/// A small random generator (PCG32) whose whole state is two numbers, so it is saved with whatever owns it.
/// Every ant has its own, derived from the colony's seed and the ant's id: what one ant draws never changes what
/// another one gets. System.Random is not used because its sequence may differ between .NET versions.
/// It is a mutable struct: keep it in a field and call it there, a copy would repeat the same numbers.
/// </summary>
public struct Rng
{
    ulong _state;
    readonly ulong _increment;

    /// <summary>The raw state, for saving. Give both back to <see cref="Restore"/>.</summary>
    public readonly (ulong State, ulong Increment) State => (_state, _increment);

    Rng(ulong state, ulong increment) { _state = state; _increment = increment; }

    public static Rng Restore(ulong state, ulong increment) => new(state, increment | 1);

    /// <summary>The generator for one stream (an ant's id) of a colony.</summary>
    public static Rng For(ulong seed, long stream)
    {
        var a = Mix(seed + 0x9E3779B97F4A7C15UL);
        var b = Mix(a ^ (ulong)stream);
        var r = new Rng(b, Mix(b + 0x9E3779B97F4A7C15UL) | 1);
        r.NextUInt();
        return r;
    }

    public uint NextUInt()
    {
        var old = _state;
        _state = unchecked(old * 6364136223846793005UL + _increment);
        var shifted = (uint)(((old >> 18) ^ old) >> 27);
        return uint.RotateRight(shifted, (int)(old >> 59));
    }

    /// <summary>0 (included) to 1 (excluded).</summary>
    public float NextFloat() => (NextUInt() >> 8) * (1f / (1 << 24));

    public float Range(float from, float to) => from + (to - from) * NextFloat();

    static ulong Mix(ulong z)
    {
        unchecked
        {
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }
}
