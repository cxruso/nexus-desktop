namespace NexusDesktop.Colony.World;

/// <summary>
/// One glass box of the formicarium: a grid of cells seen from the side, row 0 at the top. Positions inside it are in
/// cells, (0,0) at the top left. The outermost ring of cells is always glass.
/// </summary>
public sealed class Enclosure
{
    public const int MinSize = 8, MaxSize = 1024;

    readonly Material[] _materials;
    readonly float[][] _fields;
    readonly bool[] _inUse;         // false: the field is 0 everywhere and is skipped
    readonly float[] _conducts;     // 1 where heat and damp can be (everything but glass)
    readonly float[] _standing;     // 1 where an ant finds a foothold, which is also where scents are
    readonly ulong[] _standingBits; // the same as bits, row by row, for looking at many cells at once
    readonly int _words;
    readonly float[] _daylight;     // the share of the enclosure's light that gets there, 0..1
    readonly int[] _lightSteps;     // how many cells it had to come, -1: none gets there
    readonly ulong _grain;          // which earth this is, see IsSoft
    bool _daylightOld = true;
    float[] _next;

    public int Id { get; }
    public int Width { get; }
    public int Height { get; }
    public Climate Climate { get; private set; }

    internal Enclosure(int id, int width, int height, Climate climate, ulong grain = 0)
    {
        if (!SizeOk(width, height)) throw new ArgumentOutOfRangeException(nameof(width), $"an enclosure is {MinSize} to {MaxSize} cells wide and high");
        _grain = grain; Id = id; Width = width; Height = height; Climate = climate;
        int n = width * height;
        _materials = new Material[n];
        _conducts = new float[n]; _next = new float[n];
        _standing = new float[n]; _words = width / 64 + 2; _standingBits = new ulong[_words * height]; _daylight = new float[n]; _lightSteps = new int[n];
        Ways = new(this);
        _fields = new float[FieldRule.Count][];
        _inUse = new bool[FieldRule.Count];
        for (int f = 0; f < _fields.Length; f++) _fields[f] = new float[n];
        for (int i = 0; i < n; i++) SetCell(i, IsBorder(i % width, i / width) ? Material.Glass : Material.Open);
        FindFootholds(0, 0, width, height);
        Fill(FieldId.Temperature, climate.Temperature);
        Fill(FieldId.Humidity, climate.Humidity);
    }

    public static bool SizeOk(int width, int height) => width is >= MinSize and <= MaxSize && height is >= MinSize and <= MaxSize;

    public ReadOnlySpan<Material> Materials => _materials;
    public ReadOnlySpan<float> Field(FieldId id) => _fields[(int)id];

    public bool Contains(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;
    bool IsBorder(int x, int y) => x == 0 || y == 0 || x == Width - 1 || y == Height - 1;

    public Material MaterialAt(int x, int y) => Contains(x, y) ? _materials[y * Width + x] : Material.Glass;
    public bool IsOpen(float x, float y) => MaterialAt((int)MathF.Floor(x), (int)MathF.Floor(y)) is not (Material.Soil or Material.Stone or Material.Glass);
    static bool IsPassable(Material m) => m is not (Material.Soil or Material.Stone or Material.Glass);

    /// <summary>
    /// Whether an ant can hold on here: in anything dug, on plants, next to soil or stone (also diagonally), or on the glass floor.
    /// The glass walls are too smooth to climb. Anywhere else in the open it falls.
    /// </summary>
    public bool CanStand(float x, float y)
    {
        int cx = (int)MathF.Floor(x), cy = (int)MathF.Floor(y);
        return Contains(cx, cy) && _standing[cy * Width + cx] != 0;
    }

    internal Ways Ways { get; }

    /// <summary>
    /// The footholds an ant in cell (x, y) can get to in three steps, as bits: bit 8 * row + column of a 7 x 7 square
    /// with its own cell in the middle (row 3, column 3). Found along the ground: over bumps and round corners too.
    /// </summary>
    internal ulong Reachable(int x, int y)
    {
        ulong stand = 0;
        for (int r = 0; r < 7; r++)
        {
            int cy = y + r - 3, cx = x - 3;
            if (cy <= 0 || cy >= Height - 1) continue;
            int cut = Math.Max(0, -cx);                                   // columns left of the grid
            cx += cut;
            int at = cy * _words + cx / 64, shift = cx % 64;
            ulong row = _standingBits[at] >> shift;
            if (shift > 57) row |= _standingBits[at + 1] << (64 - shift);
            stand |= ((row << cut) & 0x7F) << (8 * r);
        }
        ulong reached = 1UL << 27;
        for (int step = 0; step < 3; step++)
        {
            // the empty eighth column keeps a row from running into the next
            ulong wide = reached | reached << 1 | reached >> 1;
            reached |= (wide | wide << 8 | wide >> 8) & stand;
        }
        return reached;
    }

    /// <summary>0 (dark) to 1. Full in the open, and halved every <see cref="LightHalves"/> cells into a tunnel.</summary>
    public float LightAt(float x, float y)
    {
        int cx = (int)MathF.Floor(x), cy = (int)MathF.Floor(y);
        return Contains(cx, cy) ? Daylight[cy * Width + cx] * Climate.Light : 0;
    }

    public const float LightHalves = 6;

    /// <summary>The share of the enclosure's light in every cell. Worked out again only after something was dug or filled.</summary>
    public ReadOnlySpan<float> Daylight { get { if (_daylightOld) FindDaylight(); return _daylight; } }

    /// <summary>False when the field is 0 everywhere.</summary>
    public bool HasAny(FieldId id) => _inUse[(int)id];

    /// <summary>The field's value in the cell at this position; 0 outside.</summary>
    public float Read(FieldId id, float x, float y)
    {
        int cx = (int)MathF.Floor(x), cy = (int)MathF.Floor(y);
        return Contains(cx, cy) ? _fields[(int)id][cy * Width + cx] : 0;
    }

    /// <summary>Adds scent to a cell. Ignored where no ant could stand.</summary>
    internal void Deposit(FieldId id, float x, float y, float amount)
    {
        if (FieldRule.Of(id).Climate) throw new ArgumentException($"{id} is not a scent");
        if (amount <= 0 || !CanStand(x, y)) return;
        _fields[(int)id][(int)y * Width + (int)x] += amount;
        _inUse[(int)id] = true;
    }

    /// <summary>Marks a cell up to a strength: a trail walked often gets no stronger than its strongest mark.</summary>
    internal void TopUp(FieldId id, float x, float y, float level) => Deposit(id, x, y, level - Read(id, x, y));

    /// <summary>Changes one cell; opening a solid one makes it dug. The glass border stays, and glass cannot be placed. Scents in a cell that is filled are gone.</summary>
    internal bool SetMaterial(int x, int y, Material m)
    {
        if (!Contains(x, y) || IsBorder(x, y) || m == Material.Glass) return false;
        int i = y * Width + x;
        if (m == Material.Open && _materials[i] is (Material.Soil or Material.Stone or Material.Dug)) m = Material.Dug;     // what was solid leaves its back wall
        if (m == _materials[i]) return true;
        bool light = _daylightOld;
        SetCell(i, m);
        if (!light) _daylightOld = !Relight(i);
        FindFootholds(x - 1, y - 1, 3, 3);
        Ways.Forget(x, y);
        if (!IsPassable(m))
            for (int f = 0; f < _fields.Length; f++) if (!FieldRule.Of((FieldId)f).Climate) _fields[f][i] = 0;
        return true;
    }

    internal void SetClimate(Climate c) => Climate = c;

    /// <summary>One update of the scents, or of temperature and humidity.</summary>
    internal void StepFields(bool climate)
    {
        for (int f = 0; f < _fields.Length; f++)
        {
            var id = (FieldId)f;
            var rule = FieldRule.Of(id);
            if (rule.Climate != climate || (!climate && !_inUse[f])) continue;
            float keep = rule.Keep;
            float target = id == FieldId.Temperature ? Climate.Temperature : id == FieldId.Humidity ? Climate.Humidity : 0;
            _inUse[f] = FieldMath.Step(_fields[f], _next, climate ? _conducts : _standing, Width, Height, rule.Share, keep, (1 - keep) * target);
            (_fields[f], _next) = (_next, _fields[f]);
        }
    }

    void SetCell(int i, Material m)
    {
        _materials[i] = m;
        _conducts[i] = m == Material.Glass ? 0 : 1;
        _daylightOld = true;
    }

    void FindFootholds(int left, int top, int width, int height)
    {
        for (int y = Math.Max(1, top); y < Math.Min(Height - 1, top + height); y++)
            for (int x = Math.Max(1, left); x < Math.Min(Width - 1, left + width); x++)
            {
                int i = y * Width + x;
                bool holds = _materials[i] is Material.Dug or Material.Wood or Material.Leaf || (_materials[i] == Material.Open && _materials[i + Width] == Material.Glass);
                if (_materials[i] == Material.Open)
                    for (int dy = -1; dy <= 1 && !holds; dy++)
                        for (int dx = -1; dx <= 1; dx++) holds |= _materials[i + dy * Width + dx] is Material.Soil or Material.Stone;
                _standing[i] = holds ? 1 : 0;
                ref var word = ref _standingBits[y * _words + x / 64];
                word = holds ? word | 1UL << (x % 64) : word & ~(1UL << (x % 64));
            }
    }

    void FindDaylight()
    {
        _daylightOld = false;
        var steps = _lightSteps;
        var queue = new Queue<int>();
        for (int i = 0; i < steps.Length; i++)
        {
            steps[i] = _materials[i] is Material.Open or Material.Wood or Material.Leaf ? 0 : -1;
            if (steps[i] == 0) queue.Enqueue(i);
        }
        ReadOnlySpan<int> sides = [-1, 1, -Width, Width];
        while (queue.TryDequeue(out var i))
            foreach (int side in sides)
            {
                int n = i + side;                                               // never outside: the border is glass
                if (steps[n] < 0 && _materials[n] == Material.Dug) { steps[n] = steps[i] + 1; queue.Enqueue(n); }
            }
        for (int i = 0; i < steps.Length; i++) _daylight[i] = Share(steps[i]);
    }

    static float Share(int steps) => steps < 0 ? 0 : MathF.Pow(0.5f, steps / LightHalves);

    /// <summary>
    /// The light after one cell changed, without working all of it out again: one more dug cell can only let light further
    /// in. False when that is not enough: a way for the light may have been closed.
    /// </summary>
    bool Relight(int i)
    {
        ReadOnlySpan<int> sides = [-1, 1, -Width, Width];
        if (_materials[i] == Material.Dug)
        {
            if (_lightSteps[i] == 0) return false;                        // it was open air
            _relit.Clear();
            int nearest = int.MaxValue;
            foreach (int side in sides) if (_lightSteps[i + side] >= 0) nearest = Math.Min(nearest, _lightSteps[i + side]);
            if (nearest == int.MaxValue) return true;
            _lightSteps[i] = nearest + 1; _daylight[i] = Share(nearest + 1);
            _relit.Enqueue(i);
            while (_relit.TryDequeue(out int at))
                foreach (int side in sides)
                {
                    int n = at + side;
                    if (_materials[n] != Material.Dug || (_lightSteps[n] >= 0 && _lightSteps[n] <= _lightSteps[at] + 1)) continue;
                    _lightSteps[n] = _lightSteps[at] + 1; _daylight[n] = Share(_lightSteps[n]);
                    _relit.Enqueue(n);
                }
            return true;
        }
        if (IsPassable(_materials[i])) return false;
        foreach (int side in sides) if (_materials[i + side] == Material.Dug) return false;
        _lightSteps[i] = -1; _daylight[i] = 0;
        return true;
    }

    readonly Queue<int> _relit = new();

    // --- digging ---

    /// <summary>
    /// Whether an ant would take the soil in this cell. What it feels around the spot decides, up to three cells into the
    /// earth: not where it would break through to the open or into another tunnel, not by plants or glass. With little open around
    /// it, it is the end of a tunnel: that is dug on, which makes tunnels about three cells wide. Where the earth is soft
    /// they take all of it, which makes chambers. <paramref name="starts"/>: it wants to begin a new tunnel, from any wall.
    /// </summary>
    internal bool WouldDig(int x, int y, bool starts)
    {
        if (x < 4 || y < 4 || x >= Width - 4 || y >= Height - 4 || _materials[y * Width + x] != Material.Soil) return false;
        ulong open = 0;
        int count = 0;
        for (int r = 0; r < 7; r++)
            for (int c = 0; c < 7; c++)
            {
                var m = _materials[(y + r - 3) * Width + x + c - 3];
                if (m is Material.Open or Material.Wood or Material.Leaf) return false;
                if (m != Material.Dug) continue;
                open |= 1UL << (8 * r + c);
                count++;
            }
        // what sticks out into a tunnel goes too
        if (!IsSoft(x, y) && OpenBeside(x, y) < 5 && (count > (starts ? WallOpen : TunnelOpen) || !IsClearAhead(x, y))) return false;
        // all that is open around here must belong together, or this would be a breakthrough
        ulong joined = open & (ulong)-(long)open;                         // from any one of them
        while (true)
        {
            ulong wide = joined | joined << 1 | joined >> 1;
            ulong next = joined | ((wide | wide << 8 | wide >> 8) & open);
            if (next == joined) return (open & ~joined) == 0;
            joined = next;
        }
    }

    /// <summary>No other tunnel or chamber close ahead: they keep a good wall between them.</summary>
    bool IsClearAhead(int x, int y)
    {
        var (ox, oy) = Onward(x, y);
        foreach (float turn in Ahead)
        {
            float c = MathF.Cos(turn), s = MathF.Sin(turn), dx = ox * c - oy * s, dy = ox * s + oy * c;
            for (int k = 3; k <= 7; k++) if (MaterialAt((int)MathF.Round(x + dx * k), (int)MathF.Round(y + dy * k)) is Material.Dug or Material.Open) return false;
        }
        return true;
    }

    static readonly float[] Ahead = { 0, -0.6f, 0.6f };

    /// <summary>Of the 49 cells around a spot, how many are open at most at the end of a tunnel and at a flat wall.</summary>
    const int TunnelOpen = 15, WallOpen = 24;

    /// <summary>
    /// The earth has softer pockets, flat ones about the size of a chamber, in other places in every colony. They follow from
    /// <see cref="_grain"/>, so there is nothing to save.
    /// </summary>
    public bool IsSoft(int x, int y)
    {
        // every block of earth has at most one, well inside it, so that there is a wall between two of them
        const int w = 30, h = 20;
        var rng = Rng.For(_grain, -2_000_000_000L - (x / w * 1_000 + y / h) * 100L - Id);
        if (rng.NextFloat() > 0.7f) return false;
        float cx = x / w * w + rng.Range(11, 19), cy = y / h * h + rng.Range(7, 13), rx = rng.Range(7, 10), ry = rng.Range(3.5f, 5.5f);
        float dx = (x + 0.5f - cx) / rx, dy = (y + 0.5f - cy) / ry;
        return dx * dx + dy * dy < 1;
    }

    /// <summary>Which way the tunnel ends point at this spot: away from the middle of what is open around it. 0, 0 for a spot open on all sides.</summary>
    internal (float X, float Y) Onward(int x, int y)
    {
        float sx = 0, sy = 0;
        for (int cy = Math.Max(1, y - 5); cy <= Math.Min(Height - 2, y + 5); cy++)
            for (int cx = Math.Max(1, x - 5); cx <= Math.Min(Width - 2, x + 5); cx++)
                if (_materials[cy * Width + cx] == Material.Dug) { sx -= cx - x; sy -= cy - y; }
        float far = MathF.Sqrt(sx * sx + sy * sy);
        return far < 1 ? (0, 0) : (sx / far, sy / far);
    }

    /// <summary>0..1: how much room there is around a cell, of the 49 closest. A tunnel is about 0.4, the middle of a chamber 1.</summary>
    internal float Room(int x, int y)
    {
        int n = 0;
        for (int dy = -3; dy <= 3; dy++) for (int dx = -3; dx <= 3; dx++) if (MaterialAt(x + dx, y + dy) == Material.Dug) n++;
        return n / 49f;
    }

    internal int OpenBeside(int x, int y)
    {
        int n = 0;
        for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) if (MaterialAt(x + dx, y + dy) == Material.Dug) n++;
        return n;
    }

    /// <summary>
    /// Where earth let go of here comes to lie: it falls, and rolls on until it is on a gentle slope. Null where
    /// it would do harm: near the way into the nest, against wood, or against the glass.
    /// </summary>
    internal (int X, int Y)? Settles(int x, int y)
    {
        for (int tries = 0; tries < 40; tries++)
        {
            if (x < 3 || x >= Width - 3 || !IsAiry(x, y)) return null;
            while (IsAiry(x, y + 1)) y++;
            if (tries < 30 && RollsTo(x, y, -1)) { x--; continue; }
            if (tries < 30 && RollsTo(x, y, 1)) { x++; continue; }
            if (_materials[(y + 1) * Width + x] is not (Material.Soil or Material.Stone) || MaterialAt(x - 1, y) == Material.Wood || MaterialAt(x + 1, y) == Material.Wood) return null;
            for (int cx = Math.Max(1, x - KeepsClear); cx <= Math.Min(Width - 2, x + KeepsClear); cx++)
                for (int cy = Math.Max(1, y - 6); cy <= Math.Min(Height - 2, y + 6); cy++)
                    if (_materials[cy * Width + cx] == Material.Dug) return null;
            return (x, y);
        }
        return null;
    }

    /// <summary>Earth falls through grass, and covers it from below.</summary>
    bool IsAiry(int x, int y) => MaterialAt(x, y) is Material.Open or Material.Leaf;

    /// <summary>Two steps that way the ground is two or more lower, and nothing is in between.</summary>
    bool RollsTo(int x, int y, int side) => IsAiry(x + side, y) && IsAiry(x + 2 * side, y) && IsAiry(x + 2 * side, y + 1) && IsAiry(x + 2 * side, y + 2);

    /// <summary>Cells on both sides of the nest opening that stay free of earth.</summary>
    const int KeepsClear = 7;

    void Fill(FieldId id, float value)
    {
        var f = _fields[(int)id];
        for (int i = 0; i < f.Length; i++) f[i] = _conducts[i] * value;
        _inUse[(int)id] = value != 0;
    }

    // --- for saved colonies ---

    internal void LoadCells(ReadOnlySpan<byte> materials)
    {
        for (int i = 0; i < _materials.Length; i++)
        {
            var m = (Material)materials[i];
            if (!Enum.IsDefined(m) || (m == Material.Glass) != IsBorder(i % Width, i / Width)) throw new InvalidDataException("an enclosure has an impossible cell");
            SetCell(i, m);
        }
        FindFootholds(0, 0, Width, Height);
        Ways.Forget();
    }

    internal Span<float> FieldForLoading(FieldId id) { _inUse[(int)id] = true; return _fields[(int)id]; }
}
