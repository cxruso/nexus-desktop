using NexusDesktop.Colony.Persistence;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Tests;

public class PersistenceTests
{
    static byte[] Bytes(ColonySim s) { var m = new MemoryStream(); ColonyFormat.Write(s, m); return m.ToArray(); }
    static ColonySim Read(byte[] b) => ColonyFormat.Read(new MemoryStream(b));

    [Fact]
    public void A_loaded_colony_is_the_same_and_goes_on_the_same()
    {
        var a = Scene.New();
        a.Run(777);
        var b = Read(Bytes(a));
        Assert.Equal(Scene.Print(a), Scene.Print(b));
        foreach (var s in new[] { a, b })
        {
            s.Enqueue(new AddFood(1, 5.5f, 5.5f, FoodKind.Sugar, 3));
            s.Enqueue(new AddEnclosure(16, 16, Climate.Default));
            s.Run(1_000);
        }
        Assert.Equal(Scene.Print(a), Scene.Print(b));
    }

    [Fact]
    public void An_empty_colony_can_be_saved() => Assert.Equal(5UL, Read(Bytes(new ColonySim(5))).Seed);

    [Fact]
    public void A_save_and_the_commands_after_it_give_the_same_colony()
    {
        var a = Scene.New();
        a.Run(100);
        var save = Bytes(a);
        var live = Read(save);
        live.Run(50);
        live.Enqueue(new SetClimate(2, new Climate(10, 0.1f, 0)));
        live.Run(300);
        var again = Read(save);
        ColonySim.Replay(again, live.Log, live.Tick);
        Assert.Equal(Scene.Print(live), Scene.Print(again));
    }

    [Fact]
    public void Damage_is_always_noticed()
    {
        var s = Scene.New();
        s.Run(200);
        var good = Bytes(s);
        Assert.Throws<InvalidDataException>(() => Read(Array.Empty<byte>()));
        Assert.Throws<InvalidDataException>(() => Read("not a colony, just some text in a file that is long enough"u8.ToArray()));
        Assert.Throws<InvalidDataException>(() => Read(good[..(good.Length / 2)]));
        for (int i = 0; i < good.Length; i += Math.Max(1, good.Length / 400))
        {
            var bad = (byte[])good.Clone();
            bad[i] ^= 0x10;
            // compressed data has a few bits that mean nothing: then it is still exactly the same colony
            ColonySim? read = null;
            try { read = Read(bad); } catch (InvalidDataException) { }
            if (read != null) Assert.Equal(Scene.Print(s), Scene.Print(read));
        }
        var newer = (byte[])good.Clone();
        newer[4] = 99;
        Assert.Contains("another version", Assert.Throws<InvalidDataException>(() => Read(newer)).Message);
    }

    static void InTempFolder(Action<string> test)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"colony-{Guid.NewGuid():N}");
        try { test(Path.Combine(dir, "colony.nxcl")); }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void The_store_falls_back_to_the_previous_save() => InTempFolder(file =>
    {
        var store = new ColonyStore(file);
        Assert.False(store.Exists);
        var none = store.Load();
        Assert.Null(none.Colony);
        Assert.Empty(none.Problems);

        var s = Scene.New();
        s.Run(10); store.Save(s);
        var first = Scene.Print(s);
        s.Run(10); store.Save(s);
        Assert.Equal(Scene.Print(s), Scene.Print(new ColonyStore(file).Load().Colony!));

        File.WriteAllText(file, "damaged");
        var r = new ColonyStore(file).Load();
        Assert.True(r.FromBackup);
        Assert.Single(r.Problems);
        Assert.Equal(first, Scene.Print(r.Colony!));
    });

    [Fact]
    public void Saving_over_a_damaged_file_keeps_it_and_the_good_backup() => InTempFolder(file =>
    {
        var store = new ColonyStore(file);
        var s = Scene.New();
        s.Run(10); store.Save(s);
        var first = Scene.Print(s);
        s.Run(10); store.Save(s);
        File.WriteAllText(file, "damaged");

        store = new ColonyStore(file);
        var back = store.Load().Colony!;
        back.Run(5);
        store.Save(back);
        Assert.Equal(Scene.Print(back), Scene.Print(store.Load().Colony!));
        Assert.Equal(first, Scene.Print(ColonyFormat.Read(new MemoryStream(File.ReadAllBytes(store.BackupPath)))));
        Assert.Equal("damaged", File.ReadAllText(Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.damaged-*"))));
    });
}
