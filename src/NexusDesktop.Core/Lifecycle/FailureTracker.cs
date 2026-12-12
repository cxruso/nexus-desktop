namespace NexusDesktop.Core.Lifecycle;

/// <summary>Counts renderer failures in a sliding window; after too many, the app stops retrying (lockout).</summary>
public sealed class FailureTracker
{
    readonly int _max;
    readonly TimeSpan _window;
    readonly Func<DateTime> _now;
    readonly Queue<DateTime> _failures = new();

    public FailureTracker(int maxFailures = 3, TimeSpan? window = null, Func<DateTime>? clock = null)
    {
        _max = maxFailures;
        _window = window ?? TimeSpan.FromMinutes(5);
        _now = clock ?? (() => DateTime.UtcNow);
    }

    public bool LockedOut { get; private set; }

    /// <summary>Records a failure; returns true if this one caused the lockout.</summary>
    public bool Record()
    {
        var now = _now();
        _failures.Enqueue(now);
        while (_failures.Count > 0 && now - _failures.Peek() > _window) _failures.Dequeue();
        if (!LockedOut && _failures.Count >= _max) { LockedOut = true; return true; }
        return false;
    }

    /// <summary>Called when the user explicitly resumes.</summary>
    public void Reset() { _failures.Clear(); LockedOut = false; }
}
