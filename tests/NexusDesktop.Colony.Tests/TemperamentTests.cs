using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.Persistence;

namespace NexusDesktop.Colony.Tests;

public class TemperamentTests
{
    static ColonySim Young(Temperament t)
    {
        var s = Training.Trial.Young(t, 3, 20);
        s.Run(20_000);
        return s;
    }

    [Fact]
    public void A_temperament_changes_what_a_colony_does()
    {
        // twenty hours of life each
        int Dug(float digging) { var s = Training.Trial.Young(Temperament.Default.With(Trait.Digging, digging), 3, 20); s.Run(72_000); return (int)s.SoilDug; }
        int little = Dug(Temperament.Least), much = Dug(8);
        Assert.True(much > 2 * little, $"{little} and {much} grains");
    }

    [Fact]
    public void Ants_differ_only_if_the_colony_is_like_that_and_then_for_life()
    {
        var alike = Temperament.Default.With(Trait.Nursing, 3);
        var differ = alike.With(Trait.Individuality, 1);
        for (long ant = 1; ant < 500; ant++)
        {
            Assert.Equal(3, alike.Of(ant, Trait.Nursing));
            Assert.InRange(differ.Of(ant, Trait.Nursing), 1.5f, 6f);
            Assert.Equal(differ.Of(ant, Trait.Nursing), differ.Of(ant, Trait.Nursing));
        }
        // on average nobody gains by it, and who likes one thing need not like the next
        Assert.InRange(Enumerable.Range(1, 5_000).Average(a => Math.Log2(differ.Of(a, Trait.Nursing) / 3)), -0.05, 0.05);
        Assert.InRange(Enumerable.Range(1, 5_000).Average(a => Math.Log2(differ.Of(a, Trait.Nursing) / 3) * Math.Log2(differ.Of(a, Trait.Digging))), -0.03, 0.03);
    }

    [Fact]
    public void It_is_saved_with_the_colony()
    {
        var s = Young(Temperament.Default.With(Trait.Scouting, 0.5f).With(Trait.Individuality, 0.7f));
        var again = ColonyFormat.Read(new MemoryStream(Save(s)));
        for (int t = 0; t < Temperament.Count; t++) Assert.Equal(s.Temperament[(Trait)t], again.Temperament[(Trait)t]);
        s.Run(2_000); again.Run(2_000);
        Assert.Equal(ColonyFormat.Fingerprint(s), ColonyFormat.Fingerprint(again));
    }

    static byte[] Save(ColonySim s) { var m = new MemoryStream(); ColonyFormat.Write(s, m); return m.ToArray(); }

    [Fact]
    public void Impossible_temperaments_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Temperament.Default.With(Trait.Digging, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Temperament.Default.With(Trait.Digging, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => Temperament.Default.With(Trait.Individuality, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => Temperament.Default.With((Trait)99, 1));
        Assert.Equal(Temperament.Count, Enum.GetValues<Trait>().Length);
    }
}
