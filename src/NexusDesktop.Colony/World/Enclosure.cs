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
    readonly float[] _open;         // 1 where ants and scents can be
    readonly float[] _conducts;     // 1 where heat and damp can be (everything but glass)
    readonly bool[] _standing;      // where an ant finds a foothold
    readonly float[] _daylight;     // the share of the enclosure's light that gets there, 0..1
    bool _daylightOld = true;
    float[] _next;

    public int Id { get; }
    public int Width { get; }
    public int Height { get; }
    public Climate Climate { get; private set; }

    internal Enclosure(int id, int width, int height, Climate climate)
    {
        if (!SizeOk(width, height)) throw new ArgumentOutOfRangeException(nameof(width), $"an enclosure is {MinSize} to {MaxSize} cells wide and high");
        Id = id; Width = width; Height = height; Climate = climate;
        int n = width * height;
        _materials = new Material[n];
        _open = new float[n]; _conducts = new float[n]; _next = new float[n];
        _standing = new bool[n]; _daylight = new float[n];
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
    public bool IsOpen(float x, float y) => MaterialAt((int)MathF.Floor(x), (int)MathF.Floor(y)) is Material.Open or Material.Dug;
    static bool IsPassable(Material m) => m is Material.Open or Material.Dug;

    /// <summary>
    /// Whether an ant can hold on here: in anything dug, next to soil or stone (also diagonally), or on the glass floor.
    /// The glass walls are too smooth to climb. Anywhere else in the open it falls.
    /// </summary>
    public bool CanStand(float x, float y)
    {
        int cx = (int)MathF.Floor(x), cy = (int)MathF.Floor(y);
        return Contains(cx, cy) && _standing[cy * Width + cx];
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

    /// <summary>Adds scent to an open cell. Ignored in a wall.</summary>
    internal void Deposit(FieldId id, float x, float y, float amount)
    {
        if (FieldRule.Of(id).Climate) throw new ArgumentException($"{id} is not a scent");
        if (amount <= 0 || !IsOpen(x, y)) return;
        _fields[(int)id][(int)y * Width + (int)x] += amount;
        _inUse[(int)id] = true;
    }

    /// <summary>Changes one cell; opening a solid one makes it dug. The glass border stays, and glass cannot be placed. Scents in a cell that is filled are gone.</summary>
    internal bool SetMaterial(int x, int y, Material m)
    {
        if (!Contains(x, y) || IsBorder(x, y) || m == Material.Glass) return false;
        int i = y * Width + x;
        if (m == Material.Open && _materials[i] != Material.Open) m = Material.Dug;     // what was solid leaves its back wall
        if (m == _materials[i]) return true;
        SetCell(i, m);
        FindFootholds(x - 1, y - 1, 3, 3);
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
            _inUse[f] = FieldMath.Step(_fields[f], _next, climate ? _conducts : _open, Width, Height, rule.Share, keep, (1 - keep) * target);
            (_fields[f], _next) = (_next, _fields[f]);
        }
    }

    void SetCell(int i, Material m)
    {
        _materials[i] = m;
        _open[i] = IsPassable(m) ? 1 : 0;
        _conducts[i] = m == Material.Glass ? 0 : 1;
        _daylightOld = true;
    }

    void FindFootholds(int left, int top, int width, int height)
    {
        for (int y = Math.Max(1, top); y < Math.Min(Height - 1, top + height); y++)
            for (int x = Math.Max(1, left); x < Math.Min(Width - 1, left + width); x++)
            {
                int i = y * Width + x;
                bool holds = _materials[i] == Material.Dug || (_materials[i] == Material.Open && _materials[i + Width] == Material.Glass);
                if (_materials[i] == Material.Open)
                    for (int dy = -1; dy <= 1 && !holds; dy++)
                        for (int dx = -1; dx <= 1; dx++) holds |= _materials[i + dy * Width + dx] is Material.Soil or Material.Stone;
                _standing[i] = holds;
            }
    }

    void FindDaylight()
    {
        _daylightOld = false;
        var steps = new int[_materials.Length];
        var queue = new Queue<int>();
        for (int i = 0; i < steps.Length; i++)
        {
            steps[i] = _materials[i] == Material.Open ? 0 : -1;
            if (steps[i] == 0) queue.Enqueue(i);
        }
        ReadOnlySpan<int> sides = [-1, 1, -Width, Width];
        while (queue.TryDequeue(out var i))
            foreach (int side in sides)
            {
                int n = i + side;                                               // never outside: the border is glass
                if (steps[n] < 0 && _materials[n] == Material.Dug) { steps[n] = steps[i] + 1; queue.Enqueue(n); }
            }
        for (int i = 0; i < steps.Length; i++) _daylight[i] = steps[i] < 0 ? 0 : MathF.Pow(0.5f, steps[i] / LightHalves);
    }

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
    }

    internal Span<float> FieldForLoading(FieldId id) { _inUse[(int)id] = true; return _fields[(int)id]; }
}
