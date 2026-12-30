using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Persistence;

/// <summary>
/// A saved colony as bytes: "NXCL", the version, the checksum of the contents, then the contents, compressed.
/// Reading never trusts the file: anything damaged or impossible is an <see cref="InvalidDataException"/>.
/// Versions 1 to 5 were only ever used while this was first written, so they are not read any more.
/// When the contents change, raise <see cref="Version"/> and keep reading the older ones.
/// </summary>
public static class ColonyFormat
{
    public const int Version = 11;
    const int Oldest = 6;
    static readonly byte[] Magic = "NXCL"u8.ToArray();

    public static void Write(ColonySim sim, Stream to)
    {
        var contents = Contents(sim);
        to.Write(Magic);
        to.Write(BitConverter.GetBytes(Version));
        to.Write(SHA256.HashData(contents));
        using var z = new BrotliStream(to, CompressionLevel.Fastest, leaveOpen: true);
        z.Write(contents);
    }

    /// <summary>A fingerprint of the whole state: equal exactly when two colonies are the same in every detail.</summary>
    public static string Fingerprint(ColonySim sim) => Convert.ToHexString(SHA256.HashData(Contents(sim)));

    public static ColonySim Read(Stream from)
    {
        try
        {
            Span<byte> head = stackalloc byte[4 + 4 + 32];
            from.ReadExactly(head);
            if (!head[..4].SequenceEqual(Magic)) throw new InvalidDataException("not a saved colony");
            int version = BitConverter.ToInt32(head[4..8]);
            if (version is < Oldest or > Version) throw new InvalidDataException($"saved by another version (format {version}, this one reads {Oldest} to {Version})");

            using var hash = SHA256.Create();
            using var z = new BrotliStream(from, CompressionMode.Decompress, leaveOpen: true);
            using var hashed = new CryptoStream(z, hash, CryptoStreamMode.Read);
            using var r = new BinaryReader(hashed);
            var sim = ReadContents(r, version);
            if (hashed.ReadByte() != -1) throw new InvalidDataException("there is more in the file than a colony");
            if (!head[8..].SequenceEqual(hash.Hash)) throw new InvalidDataException("the file is damaged (checksum)");
            return sim;
        }
        catch (EndOfStreamException ex) { throw new InvalidDataException("the file is cut short", ex); }
        catch (InvalidOperationException ex) { throw new InvalidDataException("the file is damaged", ex); }   // Brotli
    }

    static byte[] Contents(ColonySim sim)
    {
        var m = new MemoryStream();
        using var w = new BinaryWriter(m);
        w.Write(sim.Seed); w.Write(sim.Tick);
        w.Write(sim.NextEnclosureId); w.Write(sim.NextAntId); w.Write(sim.NextFoodId);

        w.Write(sim.Enclosures.Count);
        w.Write(FieldRule.Count);
        foreach (var e in sim.Enclosures)
        {
            w.Write(e.Id); w.Write(e.Width); w.Write(e.Height);
            w.Write(e.Climate.Temperature); w.Write(e.Climate.Humidity); w.Write(e.Climate.Light);
            w.Write(MemoryMarshal.AsBytes(e.Materials));
            for (int f = 0; f < FieldRule.Count; f++) w.Write(MemoryMarshal.AsBytes(e.Field((FieldId)f)));
        }

        w.Write(sim.Ants.Length);
        foreach (ref readonly var a in sim.Ants)
        {
            w.Write(a.Id); w.Write((byte)a.Caste); w.Write(a.Enclosure);
            w.Write(a.X); w.Write(a.Y); w.Write(a.Heading); w.Write(a.Speed); w.Write(a.BornTick);
            w.Write((byte)a.Behaviour); w.Write(a.BehaviourTick); w.Write(a.WantHeading); w.Write(a.WantSpeed);
            w.Write(a.Eagerness); w.Write((byte)a.Carries); w.Write(a.HomeMark); w.Write(a.FoodMark);
            w.Write(a.Target); w.Write(a.TargetTick); w.Write(a.BusyUntil); w.Write(a.IgnoresUntil);
            w.Write(a.HomeX); w.Write(a.HomeY); w.Write(a.Best); w.Write(a.BestTick); w.Write(a.DetourUntil); w.Write(a.StirsUntil); w.Write(a.Scouts); w.Write(a.FoundMark);
            w.Write(a.AgeHours); w.Write(a.LifeHours); w.Write(a.Energy); w.Write(a.Health); w.Write(a.Protein); w.Write(a.EggReady); w.Write(a.Tends); w.Write(a.NoMealUntil); w.Write(a.Water); w.Write(a.Sips); w.Write(a.NoWaterUntil); w.Write(a.NoDigUntil); w.Write(a.DigDone); w.Write(a.Fetches); w.Write(a.Dust); w.Write(a.TiredUntil);
            Write(w, a.Rng);
        }

        w.Write(sim.Food.Count);
        foreach (var f in sim.Food)
        {
            w.Write(f.Id); w.Write(f.Enclosure); w.Write(f.X); w.Write(f.Y); w.Write((byte)f.Kind); w.Write(f.Loads); w.Write(f.Stored); w.Write((byte)f.Eaten);
        }

        w.Write(sim.Pace); w.Write(sim.NextBroodId); Write(w, sim.World);
        var t = sim.Tally;
        w.Write(t.EggsLaid); w.Write(t.Born); w.Write(t.DiedOld); w.Write(t.Starved); w.Write(t.BroodLost); w.Write(t.DiedOfThirst);
        w.Write(sim.Brood.Length);
        foreach (ref readonly var b in sim.Brood)
        {
            w.Write(b.Id); w.Write(b.Enclosure); w.Write(b.X); w.Write(b.Y); w.Write((byte)b.Stage); w.Write((byte)b.Caste); w.Write(b.Grown); w.Write(b.Fed); w.Write(b.Water); w.Write(b.Suffers); w.Write(b.CarriedBy); w.Write(b.Care);
        }
        w.Write(sim.Corpses.Count);
        foreach (var c in sim.Corpses) { w.Write(c.AntId); w.Write(c.Enclosure); w.Write(c.X); w.Write(c.Y); w.Write((byte)c.Caste); w.Write(c.Hours); w.Write(c.CarriedBy); }
        w.Write(sim.Nature.Count);
        foreach (var (id, n) in sim.Nature) { w.Write(id); w.Write(n.Nectar); w.Write(n.Insects); }
        w.Write(sim.NextDishId); w.Write(sim.Dishes.Count);
        foreach (var d in sim.Dishes) { w.Write(d.Id); w.Write(d.Enclosure); w.Write(d.X); w.Write(d.Y); w.Write(d.Sips); }
        w.Write(sim.SoilDug);
        w.Write(Temperament.Count);
        for (int i = 0; i < Temperament.Count; i++) w.Write(sim.Temperament[(Trait)i]);
        w.Flush();
        return m.ToArray();
    }

    static void Write(BinaryWriter w, Rng rng) { var (state, increment) = rng.State; w.Write(state); w.Write(increment); }

    static ColonySim ReadContents(BinaryReader r, int version)
    {
        var seed = r.ReadUInt64();
        var tick = r.ReadInt64();
        Check(tick >= 0, "a negative time");
        int nextEnclosure = r.ReadInt32(); long nextAnt = r.ReadInt64(), nextFood = r.ReadInt64();

        int count = Count(r, ColonySim.MaxEnclosures, "enclosures");
        int fields = r.ReadInt32();
        Check(fields is >= 0 && fields <= FieldRule.Count, "fields this version does not know");
        var enclosures = new Dictionary<int, Enclosure>();
        var ordered = new List<Enclosure>();
        long cells = 0; int lastEnclosure = 0;
        for (int i = 0; i < count; i++)
        {
            int id = r.ReadInt32(), width = r.ReadInt32(), height = r.ReadInt32();
            var climate = new Climate(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            Check(id > lastEnclosure && id < nextEnclosure && Enclosure.SizeOk(width, height) && climate.IsValid, "an impossible enclosure");
            lastEnclosure = id;
            cells += width * height;
            Check(cells <= ColonySim.MaxCells, "more cells than a colony can have");
            var e = new Enclosure(id, width, height, climate, seed);
            var materials = new byte[width * height];
            r.BaseStream.ReadExactly(materials);
            e.LoadCells(materials);
            for (int f = 0; f < fields; f++)
            {
                var values = e.FieldForLoading((FieldId)f);
                r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(values));
                foreach (var v in values) Check(float.IsFinite(v), "an impossible field value");
            }
            enclosures[id] = e; ordered.Add(e);
        }

        var ants = new Ant[Count(r, ColonySim.MaxAnts, "ants")];
        long last = 0;
        foreach (ref var a in ants.AsSpan())
        {
            a.Id = r.ReadInt64(); a.Caste = (Caste)r.ReadByte(); a.Enclosure = r.ReadInt32();
            a.X = r.ReadSingle(); a.Y = r.ReadSingle(); a.Heading = r.ReadSingle(); a.Speed = r.ReadSingle(); a.BornTick = r.ReadInt64();
            a.Behaviour = (Behaviour)r.ReadByte(); a.BehaviourTick = r.ReadInt64(); a.WantHeading = r.ReadSingle(); a.WantSpeed = r.ReadSingle();
            a.Eagerness = r.ReadSingle(); a.Carries = (Load)r.ReadByte(); a.HomeMark = r.ReadSingle(); a.FoodMark = r.ReadSingle();
            a.Target = r.ReadInt64(); a.TargetTick = r.ReadInt64(); a.BusyUntil = r.ReadInt64(); a.IgnoresUntil = r.ReadInt64();
            a.HomeX = r.ReadSingle(); a.HomeY = r.ReadSingle(); a.Best = r.ReadSingle(); a.BestTick = r.ReadInt64();
            a.DetourUntil = r.ReadInt64(); a.StirsUntil = r.ReadInt64(); a.Scouts = r.ReadBoolean(); a.FoundMark = r.ReadSingle();
            a.AgeHours = r.ReadDouble(); a.LifeHours = r.ReadDouble(); a.Energy = r.ReadSingle(); a.Health = r.ReadSingle(); a.Protein = r.ReadSingle(); a.EggReady = r.ReadDouble();
            a.Tends = r.ReadInt64(); a.NoMealUntil = r.ReadInt64();
            a.Water = 1;
            if (version >= 7) { a.Water = r.ReadSingle(); a.Sips = r.ReadByte(); a.NoWaterUntil = r.ReadInt64(); }
            if (version >= 8) { a.NoDigUntil = r.ReadInt64(); a.DigDone = r.ReadInt64(); }
            if (version >= 9) a.Fetches = r.ReadInt64();
            if (version >= 10) { a.Dust = r.ReadSingle(); a.TiredUntil = r.ReadInt64(); }
            a.Rng = Rng.Restore(r.ReadUInt64(), r.ReadUInt64());
            Check(a.Id > last && a.Id < nextAnt && Enum.IsDefined(a.Caste) && float.IsFinite(a.Heading) && float.IsFinite(a.Speed)
                && float.IsFinite(a.WantHeading) && float.IsFinite(a.WantSpeed) && Enum.IsDefined(a.Behaviour)
                && a.Eagerness is >= 0 and <= 1 && Enum.IsDefined(a.Carries) && a.HomeMark is >= 0 and <= 1e6f && a.FoodMark is >= 0 and <= 1e6f
                && a.FoundMark is >= 0 and <= 1e6f && float.IsFinite(a.HomeX) && float.IsFinite(a.HomeY) && float.IsFinite(a.Best)
                && a.AgeHours is >= 0 and <= 1e6 && a.LifeHours is > 0 and <= 1e6 && a.Energy is >= 0 and <= 1 && a.Health is > 0 and <= 1 && a.Protein is >= 0 and <= 1 && a.EggReady is >= 0 and <= 1e3
                && a.Water is >= 0 and <= 1 && a.Sips <= Life.SipsPerDroplet && (a.Carries == Load.Water) == (a.Sips > 0) && a.Dust is >= 0 and <= 1
                && a.BornTick >= 0 && a.BornTick <= tick && a.BehaviourTick >= 0 && a.BehaviourTick <= tick && enclosures.TryGetValue(a.Enclosure, out var home) && home.IsOpen(a.X, a.Y), "an impossible ant");
            last = a.Id;
        }

        var food = new List<FoodItem>();
        int pieces = Count(r, ColonySim.MaxFoodItems, "pieces of food");
        last = 0;
        for (int i = 0; i < pieces; i++)
        {
            var f = new FoodItem(r.ReadInt64(), r.ReadInt32(), r.ReadSingle(), r.ReadSingle(), (FoodKind)r.ReadByte(), r.ReadInt32(), r.ReadBoolean(), r.ReadByte());
            Check(f.Eaten < Life.BitesPerLoad && f.Id > last && f.Id < nextFood && Enum.IsDefined(f.Kind) && f.Loads is >= 1 and <= ColonySim.MaxLoads
                && enclosures.TryGetValue(f.Enclosure, out var box) && box.IsOpen(f.X, f.Y), "an impossible piece of food");
            last = f.Id;
            food.Add(f);
        }
        float pace = r.ReadSingle();
        long nextBrood = r.ReadInt64();
        var world = Rng.Restore(r.ReadUInt64(), r.ReadUInt64());
        var tally = new Tally(r.ReadInt64(), r.ReadInt64(), r.ReadInt64(), r.ReadInt64(), r.ReadInt64(), version >= 7 ? r.ReadInt64() : 0);
        Check(pace is >= 0 and <= ColonySim.MaxPace, "an impossible pace");
        bool Fits(int enclosure, float x, float y) => enclosures.TryGetValue(enclosure, out var at) && at.IsOpen(x, y);
        var brood = new Brood[Count(r, ColonySim.MaxBrood, "brood")];
        last = 0;
        foreach (ref var b in brood.AsSpan())
        {
            b.Id = r.ReadInt64(); b.Enclosure = r.ReadInt32(); b.X = r.ReadSingle(); b.Y = r.ReadSingle(); b.Stage = (Stage)r.ReadByte(); b.Caste = (Caste)r.ReadByte();
            b.Grown = r.ReadDouble(); b.Fed = r.ReadSingle(); b.Water = version >= 7 ? r.ReadSingle() : 1; b.Suffers = r.ReadDouble(); b.CarriedBy = version >= 9 ? r.ReadInt64() : 0; b.Care = version >= 10 ? r.ReadSingle() : 0;
            Check(b.Care is >= 0 and <= 1 && b.Id > last && b.Id < nextBrood && Enum.IsDefined(b.Stage) && Enum.IsDefined(b.Caste) && b.Grown is >= 0 and <= 1 && b.Fed is >= 0 and <= 1 && b.Water is >= 0 and <= 1 && b.Suffers is >= 0 and <= 1e6
                && Fits(b.Enclosure, b.X, b.Y), "impossible brood");
            last = b.Id;
        }
        var corpses = new Corpse[Count(r, ColonySim.MaxCorpses, "dead ants")];
        foreach (ref var c in corpses.AsSpan())
        {
            c.AntId = r.ReadInt64(); c.Enclosure = r.ReadInt32(); c.X = r.ReadSingle(); c.Y = r.ReadSingle(); c.Caste = (Caste)r.ReadByte(); c.Hours = r.ReadDouble(); c.CarriedBy = version >= 9 ? r.ReadInt64() : 0;
            Check(Enum.IsDefined(c.Caste) && c.Hours is >= 0 and <= 1e6 && Fits(c.Enclosure, c.X, c.Y), "an impossible dead ant");
        }
        var nature = new Dictionary<int, Nature>();
        for (int n = Count(r, ColonySim.MaxEnclosures, "enclosures with a nature"); n > 0; n--)
        {
            int id = r.ReadInt32();
            var given = new Nature(r.ReadSingle(), r.ReadSingle());
            Check(enclosures.ContainsKey(id) && given.IsValid && nature.TryAdd(id, given), "an impossible nature");
        }
        long nextDish = 1;
        var dishes = new List<WaterDish>();
        if (version >= 7)
        {
            nextDish = r.ReadInt64();
            last = 0;
            for (int n = Count(r, ColonySim.MaxDishes, "dishes"); n > 0; n--)
            {
                var d = new WaterDish(r.ReadInt64(), r.ReadInt32(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                Check(d.Id > last && d.Id < nextDish && d.Sips is >= 0 and <= WaterDish.Full && Fits(d.Enclosure, d.X, d.Y), "an impossible dish");
                last = d.Id;
                dishes.Add(d);
            }
        }
        long soilDug = version >= 8 ? r.ReadInt64() : 0;
        Check(soilDug >= 0, "an impossible amount of soil dug");
        var temperament = Temperament.Default;
        for (int t = 0, traits = version >= 11 ? Count(r, Temperament.Count, "traits") : 0; t < traits; t++)
        {
            float value = r.ReadSingle();
            Check(Temperament.IsValid((Trait)t, value), "an impossible temperament");
            temperament = temperament.With((Trait)t, value);
        }
        var sim = new ColonySim(seed, tick, nextEnclosure, nextAnt, nextFood, ordered, ants, food);
        sim.LoadLife(pace, nextBrood, world, tally, brood, corpses, nature, nextDish, dishes);
        sim.SoilDug = soilDug;
        sim.Temperament = temperament;
        return sim;
    }

    static int Count(BinaryReader r, int max, string what)
    {
        int n = r.ReadInt32();
        Check(n >= 0 && n <= max, $"an impossible number of {what}");
        return n;
    }

    static void Check(bool ok, string problem) { if (!ok) throw new InvalidDataException($"the file has {problem}"); }
}
