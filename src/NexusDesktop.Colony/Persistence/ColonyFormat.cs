using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using NexusDesktop.Colony.Agents;
using NexusDesktop.Colony.World;

namespace NexusDesktop.Colony.Persistence;

/// <summary>
/// A saved colony as bytes: "NXCL", the version, the checksum of the contents, then the contents, compressed.
/// Reading never trusts the file: anything damaged or impossible is an <see cref="InvalidDataException"/>.
/// Versions 1 to 4 were only ever used while this was first written, so they are not read any more.
/// When the contents change, raise <see cref="Version"/> and keep reading the older ones.
/// </summary>
public static class ColonyFormat
{
    public const int Version = 5;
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
            if (version != Version) throw new InvalidDataException($"saved by another version (format {version}, this one reads {Version})");

            using var hash = SHA256.Create();
            using var z = new BrotliStream(from, CompressionMode.Decompress, leaveOpen: true);
            using var hashed = new CryptoStream(z, hash, CryptoStreamMode.Read);
            using var r = new BinaryReader(hashed);
            var sim = ReadContents(r);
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
            var (state, increment) = a.Rng.State;
            w.Write(state); w.Write(increment);
        }

        w.Write(sim.Food.Count);
        foreach (var f in sim.Food)
        {
            w.Write(f.Id); w.Write(f.Enclosure); w.Write(f.X); w.Write(f.Y); w.Write((byte)f.Kind); w.Write(f.Loads); w.Write(f.Stored);
        }
        w.Flush();
        return m.ToArray();
    }

    static ColonySim ReadContents(BinaryReader r)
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
            var e = new Enclosure(id, width, height, climate);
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
            a.Rng = Rng.Restore(r.ReadUInt64(), r.ReadUInt64());
            Check(a.Id > last && a.Id < nextAnt && Enum.IsDefined(a.Caste) && float.IsFinite(a.Heading) && float.IsFinite(a.Speed)
                && float.IsFinite(a.WantHeading) && float.IsFinite(a.WantSpeed) && Enum.IsDefined(a.Behaviour)
                && a.Eagerness is >= 0 and <= 1 && Enum.IsDefined(a.Carries) && a.HomeMark is >= 0 and <= 1e6f && a.FoodMark is >= 0 and <= 1e6f
                && a.FoundMark is >= 0 and <= 1e6f && float.IsFinite(a.HomeX) && float.IsFinite(a.HomeY) && float.IsFinite(a.Best)
                && a.BornTick >= 0 && a.BornTick <= tick && a.BehaviourTick >= 0 && a.BehaviourTick <= tick && enclosures.TryGetValue(a.Enclosure, out var home) && home.IsOpen(a.X, a.Y), "an impossible ant");
            last = a.Id;
        }

        var food = new List<FoodItem>();
        int pieces = Count(r, ColonySim.MaxFoodItems, "pieces of food");
        last = 0;
        for (int i = 0; i < pieces; i++)
        {
            var f = new FoodItem(r.ReadInt64(), r.ReadInt32(), r.ReadSingle(), r.ReadSingle(), (FoodKind)r.ReadByte(), r.ReadInt32(), r.ReadBoolean());
            Check(f.Id > last && f.Id < nextFood && Enum.IsDefined(f.Kind) && f.Loads is >= 1 and <= ColonySim.MaxLoads
                && enclosures.TryGetValue(f.Enclosure, out var box) && box.IsOpen(f.X, f.Y), "an impossible piece of food");
            last = f.Id;
            food.Add(f);
        }
        return new ColonySim(seed, tick, nextEnclosure, nextAnt, nextFood, ordered, ants, food);
    }

    static int Count(BinaryReader r, int max, string what)
    {
        int n = r.ReadInt32();
        Check(n >= 0 && n <= max, $"an impossible number of {what}");
        return n;
    }

    static void Check(bool ok, string problem) { if (!ok) throw new InvalidDataException($"the file has {problem}"); }
}
