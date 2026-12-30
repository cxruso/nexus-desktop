using System.Collections.Concurrent;
using System.Diagnostics;

namespace NexusDesktop.Colony.Viewer;

/// <summary>
/// Runs a colony on its own thread at a chosen speed. Everything else that wants to look at it asks, and is answered
/// on that same thread between two ticks, so nobody ever sees half a tick.
/// </summary>
sealed class ColonyRunner : IDisposable
{
    /// <summary>The longest the colony is computed before questions are answered.</summary>
    const double SliceMs = 8;

    ColonySim _colony;
    readonly BlockingCollection<Action> _questions = new();
    readonly Thread _thread;
    readonly Queue<string> _notes = new();
    double _speed = 1;
    bool _paused, _ending;

    /// <summary>What was refused lately, newest last. Only read from within <see cref="Ask"/>.</summary>
    public IReadOnlyCollection<string> Notes => _notes;
    /// <summary>How much faster than real time it really runs, over the last half second.</summary>
    public double MeasuredSpeed { get; private set; }
    public double Speed => _speed;
    public bool Paused => _paused;

    public ColonyRunner(ColonySim colony)
    {
        _colony = Prepare(colony);
        _thread = new Thread(Loop) { IsBackground = true, Name = "colony" };
        _thread.Start();
    }

    ColonySim Prepare(ColonySim colony)
    {
        colony.Journal = new();
        colony.Refused = (c, why) => { _notes.Enqueue($"{c.GetType().Name}: {why}"); if (_notes.Count > 4) _notes.Dequeue(); };
        return colony;
    }

    /// <summary>Goes on with another colony; the one before is gone.</summary>
    public Task Show(ColonySim other) => Ask(_ => { _colony = Prepare(other); return 0; });

    public Task<T> Ask<T>(Func<ColonySim, T> question)
    {
        var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _questions.Add(() => { try { answer.SetResult(question(_colony)); } catch (Exception ex) { answer.SetException(ex); } });
        return answer.Task;
    }

    /// <summary>1 is real time, 0 as fast as possible.</summary>
    public Task SetSpeed(double speed, bool paused) => Ask(_ => { _speed = speed; _paused = paused; return 0; });

    public Task StepOnce() => Ask(c => { _paused = true; c.Step(); return 0; });

    void Loop()
    {
        var clock = Stopwatch.StartNew();
        double last = 0, due = 0, measuredAt = 0;
        long measuredTick = _colony.Tick;
        while (!_ending)
        {
            while (_questions.TryTake(out var q)) q();

            double now = clock.Elapsed.TotalSeconds;
            due += (now - last) * _speed * ColonyClock.TicksPerSecond;
            last = now;
            if (_paused) due = 0;
            else
            {
                double until = clock.Elapsed.TotalMilliseconds + SliceMs;
                while ((_speed == 0 || due >= 1) && clock.Elapsed.TotalMilliseconds < until) { _colony.Step(); due--; }
                // what it can't keep up with is dropped, or it would race on long after the speed was turned down
                if (_speed == 0) due = 0; else due = Math.Min(due, _speed * ColonyClock.TicksPerSecond * SliceMs / 1000 + 1);
            }

            if (now - measuredAt >= 0.5)
            {
                MeasuredSpeed = Math.Max(0, _colony.Tick - measuredTick) * (double)ColonyClock.TickSeconds / (now - measuredAt);
                measuredAt = now; measuredTick = _colony.Tick;
            }
            // nothing due: sleep until there is, or until someone asks
            if ((_paused || (_speed != 0 && due < 1)) && _questions.TryTake(out var next, _paused ? 50 : 5)) next();
        }
    }

    public void Dispose()
    {
        _questions.Add(() => _ending = true);
        _thread.Join(2_000);
    }
}
