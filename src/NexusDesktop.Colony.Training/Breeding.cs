using NexusDesktop.Colony.Agents;

namespace NexusDesktop.Colony.Training;

/// <summary>New temperaments from those that did well.</summary>
public static class Breeding
{
    /// <summary>One to four traits changed, mostly a little.</summary>
    public static Temperament Mutant(Temperament of, Random by, double strength = 1)
    {
        for (int n = by.Next(1, 5); n > 0; n--)
        {
            var trait = (Trait)by.Next(Temperament.Count);
            double step = Bell(by) * strength;
            of = of.With(trait, trait == Trait.Individuality
                ? (float)Math.Clamp(of[trait] + 0.4 * step, 0, Temperament.MostIndividual)
                : (float)Math.Clamp(of[trait] * Math.Pow(2, 0.8 * step), Temperament.Least, Temperament.Most));
        }
        return of;
    }

    /// <summary>Each trait from one or the other.</summary>
    public static Temperament Child(Temperament one, Temperament other, Random by)
    {
        for (int t = 0; t < Temperament.Count; t++) if (by.Next(2) == 0) one = one.With((Trait)t, other[(Trait)t]);
        return one;
    }

    static double Bell(Random by) => Math.Sqrt(-2 * Math.Log(1 - by.NextDouble())) * Math.Cos(2 * Math.PI * by.NextDouble());
}
