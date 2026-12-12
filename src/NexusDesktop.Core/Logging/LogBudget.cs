namespace NexusDesktop.Core.Logging;

/// <summary>
/// How many page log lines the host writes (D70): a burst of up to <see cref="Burst"/> lines (a page's start-up says a
/// lot at once), refilled at <see cref="PerSecond"/> a second, so a page stuck in a loop of errors cannot flood the
/// log. Lines over the budget are counted and reported once there is room again.
/// </summary>
public sealed class LogBudget
{
    public const int Burst = 200;
    public const int PerSecond = 20;

    double _tokens = Burst;
    long _lastMs = -1;

    public int Dropped { get; private set; }

    /// <summary>True if this line may be written. <paramref name="droppedBefore"/>: lines dropped since the last one written.</summary>
    public bool Take(long nowMs, out int droppedBefore)
    {
        if (_lastMs >= 0) _tokens = Math.Min(Burst, _tokens + (nowMs - _lastMs) * PerSecond / 1000.0);
        _lastMs = nowMs;
        droppedBefore = 0;
        if (_tokens < 1) { Dropped++; return false; }
        _tokens -= 1;
        droppedBefore = Dropped;
        Dropped = 0;
        return true;
    }
}
