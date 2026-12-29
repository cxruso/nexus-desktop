namespace NexusDesktop.Colony;

/// <summary>
/// How often each part of the simulation runs. One tick is always 1/20 s of colony time, however fast ticks are
/// computed: the room runs 20 a second, the trainer as many as it can.
/// </summary>
public static class ColonyClock
{
    public const int TicksPerSecond = 20;
    public const float TickSeconds = 1f / TicksPerSecond;

    /// <summary>Each ant decides every 4th tick (5 a second). Ants take turns by id, so the work is spread evenly.</summary>
    public const int DecisionEvery = 4;

    /// <summary>Scents spread and fade twice a second.</summary>
    public const int ScentEvery = 10;
    public const float ScentSeconds = ScentEvery * TickSeconds;

    /// <summary>Temperature and humidity move every 2 s.</summary>
    public const int ClimateEvery = 40;
    public const float ClimateSeconds = ClimateEvery * TickSeconds;

    public static bool Decides(long antId, long tick) => (antId + tick) % DecisionEvery == 0;
}
