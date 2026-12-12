namespace NexusDesktop.Core.Lifecycle;

/// <summary>
/// D72: Windows often sends display-change notices in bursts (a monitor waking or reconnecting: two notices about 3 s
/// apart), and the room used to rebuild for each. The host now waits <see cref="SettleMs"/> after the last notice, and
/// skips a rebuild when the screens are exactly as the room was rebuilt for moments ago (a repeat notice, nothing
/// changed). A notice after that window, or any real change (size, position, scale, a monitor added or removed),
/// still rebuilds, so a reconnect that needs a fresh start still gets one.
/// </summary>
public sealed class DisplayChangeGate
{
    public const int SettleMs = 1000;
    public const int RepeatWindowMs = 15000;

    string? _builtFor;
    long _builtAtMs;

    /// <summary>Called when the notices have settled. True: rebuild for <paramref name="layout"/> (and remember it).</summary>
    public bool ShouldRebuild(string layout, long nowMs)
    {
        if (_builtFor == layout && nowMs - _builtAtMs <= RepeatWindowMs) return false;
        _builtFor = layout;
        _builtAtMs = nowMs;
        return true;
    }

    /// <summary>Seconds since the last rebuild this gate allowed, for the log.</summary>
    public double SecondsSinceRebuild(long nowMs) => (nowMs - _builtAtMs) / 1000.0;
}
