namespace NexusDesktop.Colony.Agents;

/// <summary>What colonies can differ in. The numbers are in saved colonies: only ever add at the end.</summary>
public enum Trait : byte
{
    /// <summary>How readily an ant goes out searching by itself.</summary>
    Scouting = 0,
    /// <summary>How readily it follows one that has come in with food.</summary>
    Recruiting = 1,
    /// <summary>How full the stores must be before it finds them well filled.</summary>
    Hoarding = 2,
    /// <summary>How long it searches before it gives up.</summary>
    Persistence = 3,
    FetchingWater = 4,
    /// <summary>Feeding the queen and the larvae.</summary>
    Feeding = 5,
    /// <summary>Licking and turning the brood.</summary>
    Nursing = 6,
    /// <summary>Taking brood to where it is better off.</summary>
    MovingBrood = 7,
    /// <summary>Itself and others.</summary>
    Cleaning = 8,
    /// <summary>Passing on food.</summary>
    Sharing = 9,
    Guarding = 10,
    /// <summary>Taking out the dead.</summary>
    ClearingUp = 11,
    Digging = 12,
    /// <summary>How much the ants of a colony differ from each other in all of the above; 0: they don't.</summary>
    Individuality = 13,
}

/// <summary>
/// A colony's temperament: how much more or less readily its ants do each thing than the hand-written rules say. 1 is as
/// they say, 2 is twice as readily. It changes what they are inclined to, never what they can do. It never changes itself.
/// </summary>
public sealed class Temperament
{
    public const int Count = 14;
    /// <summary>For all traits but <see cref="Trait.Individuality"/>, which goes from 0 to 2.</summary>
    public const float Least = 1 / 16f, Most = 16;
    public const float MostIndividual = 2;

    public static readonly Temperament Default = new(Normal());
    readonly float[] _values;

    Temperament(float[] values) => _values = values;

    public float this[Trait trait] => _values[(int)trait];

    public Temperament With(Trait trait, float value)
    {
        if (!IsValid(trait, value)) throw new ArgumentOutOfRangeException(nameof(value), $"{trait} can't be {value}");
        var values = (float[])_values.Clone();
        values[(int)trait] = value;
        return new(values);
    }

    public static bool IsValid(Trait trait, float value) => Enum.IsDefined(trait) && (trait == Trait.Individuality ? value is >= 0 and <= MostIndividual : value is >= Least and <= Most);

    /// <summary>
    /// How readily this one ant does it. Each ant has its own leaning in each thing, for life: at an individuality of 1
    /// it is between half and twice what the colony has.
    /// </summary>
    public float Of(long ant, Trait trait)
    {
        float value = _values[(int)trait], differ = _values[(int)Trait.Individuality];
        return differ == 0 ? value : value * MathF.Pow(2, differ * Leaning(ant, trait));
    }

    /// <summary>-1 to 1, as good as random, but always the same for the same ant and trait.</summary>
    static float Leaning(long ant, Trait trait)
    {
        ulong h = (ulong)ant * 0x9E3779B97F4A7C15 + (ulong)(trait + 1) * 0xD1B54A32D192ED03;
        h = (h ^ (h >> 30)) * 0xBF58476D1CE4E5B9;
        h = (h ^ (h >> 27)) * 0x94D049BB133111EB;
        return (float)((h ^ (h >> 31)) >> 40) / (1 << 23) - 1;
    }

    static float[] Normal()
    {
        var v = new float[Count];
        Array.Fill(v, 1);
        v[(int)Trait.Individuality] = 0;
        return v;
    }
}
