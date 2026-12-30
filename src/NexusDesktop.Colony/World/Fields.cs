namespace NexusDesktop.Colony.World;

/// <summary>What a cell is made of. The numbers are in saved colonies: only ever add at the end.</summary>
public enum Material : byte
{
    /// <summary>Air. Ants only get about in it along something solid, see <see cref="Enclosure.CanStand(float, float)"/>.</summary>
    Open = 0,
    Soil = 1,
    Stone = 2,
    Glass = 3,
    /// <summary>Open where there was soil or stone: a tunnel or chamber. What is left behind it is a wall to walk on.</summary>
    Dug = 4,
    /// <summary>Trunks, branches, logs. Ants climb about on it, seen from the front like everything here.</summary>
    Wood = 5,
    /// <summary>Leaves and grass, climbed like wood.</summary>
    Leaf = 6,
}

/// <summary>The values every cell holds. The numbers are in saved colonies: only ever add at the end.</summary>
public enum FieldId
{
    FoodTrail = 0,
    Home = 1,
    Alarm = 2,
    Recruitment = 3,
    Digging = 4,
    BroodQueen = 5,
    Waste = 6,
    Temperature = 7,
    /// <summary>0..1. In a soil cell this is how damp the soil is.</summary>
    Humidity = 8,
    WaterTrail = 9,
}

/// <summary>
/// How a field behaves. <see cref="Spread"/> is in cells² per second; <see cref="HalfLife"/> in seconds: a scent halves
/// in that time, a climate value closes half the gap to the enclosure's setting. Scents cling to what ants walk on and
/// spread only along it, climate also goes through air and soil.
/// </summary>
public readonly record struct FieldRule(float Spread, float HalfLife, bool Climate)
{
    /// <summary>
    /// Marks ants lay to find their way stay where they are laid. If they spread, they would thin out sooner on wide
    /// ground than on narrow, get weaker towards what they lead to, and have ants circle halfway.
    /// </summary>
    static readonly FieldRule[] Rules =
    {
        new(0, 45, false),        // FoodTrail: gone a few minutes after the food is
        new(0, 400, false),       // Home
        new(0.50f, 10, false),    // Alarm: quick to spread, quick to go
        new(0.25f, 60, false),    // Recruitment
        new(0, 90, false),        // Digging: the trail of earth carriers, strongest where they dig
        new(0.40f, 30, false),    // BroodQueen
        new(0.25f, 300, false),   // Waste
        new(0.12f, 600, true),    // Temperature
        new(0.08f, 900, true),    // Humidity
        new(0, 1800, false),      // WaterTrail: water stays where it is, and an empty dish is worth another look
    };

    public static int Count => Rules.Length;
    public static FieldRule Of(FieldId id) => Rules[(int)id];

    /// <summary>Seconds between two updates of this field.</summary>
    public float StepSeconds => Climate ? ColonyClock.ClimateSeconds : ColonyClock.ScentSeconds;

    /// <summary>The share that moves to each neighbour per update. Above 0.25 the calculation would blow up.</summary>
    public float Share => Spread * StepSeconds;

    /// <summary>What is left after one update.</summary>
    public float Keep => MathF.Pow(0.5f, StepSeconds / HalfLife);
}

/// <summary>The air an enclosure settles towards. Temperature in °C, humidity and light 0..1.</summary>
public readonly record struct Climate(float Temperature, float Humidity, float Light)
{
    public static readonly Climate Default = new(24, 0.6f, 0.5f);

    public bool IsValid => Temperature is >= -20 and <= 60 && Humidity is >= 0 and <= 1 && Light is >= 0 and <= 1;
}
