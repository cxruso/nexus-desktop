using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Tests;

public class FieldTests
{
    static float[] Passable(int w, int h, Func<int, int, bool> wall)
    {
        var p = new float[w * h];
        for (int y = 1; y < h - 1; y++) for (int x = 1; x < w - 1; x++) p[y * w + x] = wall(x, y) ? 0 : 1;
        return p;
    }

    [Fact]
    public void Spreading_alone_neither_makes_nor_loses_scent()
    {
        var p = Passable(40, 30, (x, y) => x == 20 && y != 7);     // two rooms and a door
        float[] a = new float[1200], b = new float[1200];
        a[5 * 40 + 5] = 1000;
        for (int i = 0; i < 200; i++) { FieldMath.Step(a, b, p, 40, 30, 0.25f, 1, 0); (a, b) = (b, a); }
        // what is lost is only the thin edge below FieldMath.Smallest
        Assert.InRange(a.Sum(v => (double)v), 999.5, 1000.01);
        Assert.True(a[5 * 40 + 6] < 1000);
    }

    [Fact]
    public void Scent_does_not_pass_a_wall_but_does_pass_a_door()
    {
        float Beyond(Func<int, int, bool> wall)
        {
            var p = Passable(24, 16, wall);
            float[] a = new float[24 * 16], b = new float[24 * 16];
            a[8 * 24 + 8] = 1000;
            for (int i = 0; i < 400; i++) { FieldMath.Step(a, b, p, 24, 16, 0.25f, 1, 0); (a, b) = (b, a); }
            for (int y = 0; y < 16; y++) Assert.Equal(0, wall(12, y) ? a[y * 24 + 12] : 0);
            return Enumerable.Range(0, 16).Sum(y => a[y * 24 + 14]);
        }
        Assert.Equal(0, Beyond((x, _) => x == 12));
        Assert.True(Beyond((x, y) => x == 12 && y != 8) > 1);
    }

    [Theory]
    [InlineData(8, 8)]
    [InlineData(17, 9)]
    [InlineData(67, 21)]
    public void The_fast_calculation_gives_exactly_what_the_plain_one_does(int w, int h)
    {
        var rng = Rng.For(3, w);
        var p = Passable(w, h, (_, _) => rng.NextFloat() < 0.3f);
        float[] a = new float[w * h], fast = new float[w * h], plain = new float[w * h];
        for (int i = 0; i < a.Length; i++) a[i] = p[i] * rng.Range(-5, 50);
        for (int step = 0; step < 5; step++)
        {
            bool any = FieldMath.Step(a, fast, p, w, h, 0.2f, 0.93f, 0.01f);
            Array.Clear(plain);
            for (int y = 1; y < h - 1; y++)
                for (int x = 1; x < w - 1; x++)
                {
                    int i = y * w + x;
                    float v = a[i];
                    float flow = p[i - 1] * (a[i - 1] - v) + p[i + 1] * (a[i + 1] - v) + p[i - w] * (a[i - w] - v) + p[i + w] * (a[i + w] - v);
                    v = p[i] * ((v + 0.2f * flow) * 0.93f + 0.01f);
                    plain[i] = MathF.Abs(v) > FieldMath.Smallest ? v : 0;
                }
            Assert.Equal(plain, fast);
            Assert.Equal(plain.Any(v => v != 0), any);
            (a, fast) = (fast, a);
        }
    }

    /// <summary>Dug all over: scents cling to what ants can walk on.</summary>
    static Enclosure Room(int size)
    {
        var e = new Enclosure(1, size, size, Climate.Default);
        for (int y = 1; y < size - 1; y++) for (int x = 1; x < size - 1; x++) e.SetMaterial(x, y, Material.Dug);
        return e;
    }

    [Fact]
    public void Scent_stays_on_the_ground_and_a_mark_does_not_add_up()
    {
        var e = new Enclosure(1, 32, 32, Climate.Default);
        for (int x = 1; x < 31; x++) e.SetMaterial(x, 20, Material.Soil);
        e.Deposit(FieldId.Home, 16.5f, 5.5f, 10);                         // in mid-air: nothing to mark
        Assert.False(e.HasAny(FieldId.Home));
        for (int i = 0; i < 5; i++) e.TopUp(FieldId.Home, 16.5f, 19.5f, 10);
        Assert.Equal(10, e.Read(FieldId.Home, 16.5f, 19.5f));
        for (int i = 0; i < 50; i++) e.StepFields(climate: false);
        Assert.Equal(0, e.Read(FieldId.Home, 17.5f, 19.5f));              // a trail stays where it was laid
        e.Deposit(FieldId.Waste, 16.5f, 19.5f, 10);
        for (int i = 0; i < 50; i++) e.StepFields(climate: false);
        Assert.True(e.Read(FieldId.Waste, 19.5f, 19.5f) > 0);             // other smells spread, along the ground
        Assert.Equal(0, e.Read(FieldId.Waste, 16.5f, 17.5f));
    }

    [Fact]
    public void A_scent_halves_in_its_half_life_and_in_the_end_is_gone()
    {
        var e = Room(32);
        e.Deposit(FieldId.Alarm, 16.5f, 16.5f, 100);
        double Left() { double s = 0; foreach (var v in e.Field(FieldId.Alarm)) s += v; return s; }
        void Seconds(int s) { for (int i = 0; i < s * ColonyClock.TicksPerSecond / ColonyClock.ScentEvery; i++) e.StepFields(climate: false); }
        Seconds(10);
        Assert.InRange(Left(), 49.8, 50.1);
        Seconds(10);
        Assert.InRange(Left(), 24.8, 25.1);
        Seconds(600);
        Assert.Equal(0, Left());
    }

    [Fact]
    public void Every_field_has_a_rule_that_stays_stable()
    {
        Assert.Equal(Enum.GetValues<FieldId>().Length, FieldRule.Count);
        foreach (var id in Enum.GetValues<FieldId>())
        {
            Assert.InRange(FieldRule.Of(id).Share, 0f, 0.25f);
            Assert.InRange(FieldRule.Of(id).Keep, 0f, 0.99999f);
        }
    }

    [Fact]
    public void The_enclosure_settles_at_its_new_climate()
    {
        var e = new Enclosure(1, 24, 24, new Climate(20, 0.4f, 0.5f));
        Assert.Equal(20, e.Read(FieldId.Temperature, 5, 5));
        e.SetClimate(new Climate(30, 0.8f, 0.5f));
        for (int i = 0; i < 300; i++) e.StepFields(climate: true);        // 10 min: temperature's half-life
        Assert.InRange(e.Read(FieldId.Temperature, 12, 12), 24.99f, 25.01f);
        for (int i = 0; i < 10_000; i++) e.StepFields(climate: true);
        Assert.InRange(e.Read(FieldId.Temperature, 12, 12), 29.95f, 30.05f);
        Assert.InRange(e.Read(FieldId.Humidity, 1, 1), 0.79f, 0.81f);
    }

    [Fact]
    public void Filling_a_cell_removes_its_scent_and_the_glass_never_changes()
    {
        var e = Room(16);
        e.Deposit(FieldId.Home, 5.5f, 5.5f, 3);
        Assert.Equal(3, e.Read(FieldId.Home, 5.1f, 5.9f));
        Assert.True(e.SetMaterial(5, 5, Material.Soil));
        Assert.Equal(0, e.Read(FieldId.Home, 5.5f, 5.5f));
        e.Deposit(FieldId.Home, 5.5f, 5.5f, 3);                           // in soil: ignored
        Assert.Equal(0, e.Read(FieldId.Home, 5.5f, 5.5f));
        Assert.False(e.SetMaterial(0, 5, Material.Open));
        Assert.False(e.SetMaterial(5, 5, Material.Glass));
        Assert.False(e.SetMaterial(99, 5, Material.Open));
        Assert.Equal(Material.Glass, e.MaterialAt(-1, 5));
        Assert.False(e.IsOpen(-0.5f, 5));
    }
}
