using NexusDesktop.Core.Config;
using NexusDesktop.Core.Logging;

namespace NexusDesktop.Core.Actions;

public sealed record ActionResult(bool Ok, string Message);

/// <summary>Runs one configured action on Windows. Implemented by NexusDesktop.Windows (ShellLauncher).</summary>
public interface IActionExecutor
{
    ActionResult Execute(ActionDef action);
}

/// <summary>
/// The only way a renderer request becomes a side effect: the id must exist in the current config,
/// requests are rate-limited, and viewpoint actions never reach Windows (the renderer handles them).
/// </summary>
public sealed class ActionDispatcher
{
    readonly IActionExecutor _executor;
    readonly Func<DateTime> _now;
    readonly Queue<DateTime> _recent = new();
    Dictionary<string, ActionDef> _actions = new();

    public int MaxPerSecond { get; init; } = 5;

    public ActionDispatcher(IActionExecutor executor, Func<DateTime>? clock = null)
    {
        _executor = executor;
        _now = clock ?? (() => DateTime.UtcNow);
    }

    public void SetConfig(RoomConfig c) => _actions = c.Actions.ToDictionary(a => a.Id, StringComparer.Ordinal);

    public ActionResult Invoke(string actionId, string origin)
    {
        if (!_actions.TryGetValue(actionId, out var a))
        {
            Log.Warn($"action '{actionId}' from {origin} rejected: not in the config");
            return new(false, "unknown action");
        }
        if (a.Type is ActionTypes.Viewpoint or ActionTypes.Lights) return new(true, "handled by renderer");

        var now = _now();
        while (_recent.Count > 0 && (now - _recent.Peek()).TotalSeconds >= 1) _recent.Dequeue();
        if (_recent.Count >= MaxPerSecond)
        {
            Log.Warn($"action '{actionId}' from {origin} rejected: rate limit ({MaxPerSecond}/s)");
            return new(false, "too many requests");
        }
        _recent.Enqueue(now);

        try
        {
            var r = _executor.Execute(a);
            Log.Info($"action '{a.Id}' ({a.Type}) from {origin}: {(r.Ok ? "ok" : "failed")} {r.Message}");
            return r;
        }
        catch (Exception ex)
        {
            Log.Error($"action '{a.Id}' from {origin} threw", ex);
            return new(false, "failed: " + ex.Message);
        }
    }
}
