using System.Collections.Concurrent;
using System.Text.Json;
using NexusDesktop.Core.Actions;
using NexusDesktop.Core.Bridge;
using NexusDesktop.Core.Config;
using NexusDesktop.Core.Logging;
using NexusDesktop.Core.Telemetry;
using NexusDesktop.Host.Rendering;

namespace NexusDesktop.Host.Bridge;

/// <summary>
/// The host end of the renderer bridge. Every message is validated by <see cref="BridgeProtocol"/> first;
/// this class only maps valid messages onto narrowly scoped host services.
/// </summary>
internal sealed class BridgeHost
{
    readonly ActionDispatcher _actions;
    readonly TelemetryHub _telemetry;
    readonly Dictionary<int, LogBudget> _logBudget = new();
    readonly ConcurrentDictionary<(int, string), string> _diagnostics = new();
    Func<RoomConfig> _config;
    readonly LightModeStore _lightMode;
    readonly HudLayoutStore _hud;
    readonly Func<IEnumerable<MonitorView>> _views;

    public Action ExitCommandModeRequested { get; set; }
    public Action OpenSettingsRequested { get; set; }
    public Action<string, int> OpenFeedItemRequested { get; set; }
    public Action<MonitorView> PageReady { get; set; }
    /// <summary>The volume slider moved (0..100); applied to Spotify's Volume Mixer level only.</summary>
    public Action<int> MediaVolumeRequested { get; set; }
    /// <summary>The audio dial's ring moved (0..100): Sonar's master volume, or the Windows volume without Sonar (D74).</summary>
    public Action<int> AudioVolumeRequested { get; set; }
    /// <summary>The now-playing timeline was clicked or dragged: seconds into Spotify's track (D75).</summary>
    public Action<double> MediaSeekRequested { get; set; }
    /// <summary>A page generated the running sky event and reports its length (D85).</summary>
    public Action<MonitorView, SkyEventInfoMessage> SkyEventInfoReceived { get; set; }

    public BridgeHost(ActionDispatcher actions, TelemetryHub telemetry, Func<RoomConfig> config, LightModeStore lightMode,
        HudLayoutStore hud, Func<IEnumerable<MonitorView>> views)
    {
        _hud = hud;
        _actions = actions;
        _telemetry = telemetry;
        _config = config;
        _lightMode = lightMode;
        _views = views;
    }

    public void OnMessage(MonitorView v, string json)
    {
        if (!BridgeProtocol.TryParse(json, out var msg, out var error))
        {
            Log.Warn($"monitor {v.Index}: rejected renderer message ({error})");
            return;
        }
        switch (msg)
        {
            case ReadyMessage r:
                v.PageReady = true;
                Log.Info($"monitor {v.Index}: renderer ready after {Log.Ms - v.PageLoadStartedMs} ms ({r.Info})");
                SendInit(v);
                PageReady?.Invoke(v);
                break;
            case LogMessage l:
                {
                    if (!_logBudget.TryGetValue(v.Index, out var budget)) _logBudget[v.Index] = budget = new LogBudget();
                    if (!budget.Take(Log.Ms, out var dropped)) return;
                    if (dropped > 0) Log.Warn($"monitor {v.Index}: {dropped} renderer log line(s) dropped (more than {LogBudget.PerSecond}/s)");
                    var level = l.Level switch { "debug" => LogLevel.Debug, "warn" => LogLevel.Warn, "error" => LogLevel.Error, _ => LogLevel.Info };
                    Log.Write(level, $"monitor {v.Index} renderer: {l.Text}");
                    break;
                }
            case AliveMessage al:
                // the watchdog's heartbeat (D70), every 5 s while the page runs
                v.LastAliveMs = Log.Ms;
                v.GlLost = al.GlLost;
                v.DrawErrorStreak = al.DrawErrors > 0 ? v.DrawErrorStreak + 1 : 0;
                break;
            case InvokeActionMessage a:
                {
                    var result = _actions.Invoke(a.ActionId, $"monitor {v.Index}");
                    v.Post(JsonSerializer.Serialize(new { type = "actionResult", requestId = a.RequestId, ok = result.Ok, message = result.Message }));
                    break;
                }
            case SubscribeMessage s:
                _telemetry.Subscribe(v.Index, s.Channels);
                break;
            case UnsubscribeMessage u:
                _telemetry.Unsubscribe(v.Index, u.Channels);
                break;
            case ExitCommandModeMessage:
                ExitCommandModeRequested?.Invoke();
                break;
            case OpenSettingsMessage:
                OpenSettingsRequested?.Invoke();
                break;
            case LightModeMessage lm:
                // remembered, and every other monitor's room follows (a hidden or unloaded one gets it with its init)
                if (!_lightMode.Set(lm.Mode)) break;
                Log.Info($"lights: {lm.Mode} (from monitor {v.Index})");
                foreach (var other in _views().Where(o => o != v && o.PageReady))
                    other.Post(JsonSerializer.Serialize(new { type = "lightMode", mode = lm.Mode }));
                break;
            case OpenFeedItemMessage o:
                OpenFeedItemRequested?.Invoke(o.Panel, o.Index);
                break;
            case HudLayoutMessage h:
                // remembered; another monitor's room (if any) gets it with its next init
                if (_hud.Set(h.Panel, h.Layout))
                    Log.Debug($"hud: {h.Panel} at {h.Layout.From:0.#}..{h.Layout.To:0.#} deg, {h.Layout.Bottom:0.##}..{h.Layout.Top:0.##} m{(h.Layout.Collapsed ? ", folded" : "")}");
                break;
            case MediaVolumeMessage mv:
                // many per second while dragging: no log line each; the setter applies only the latest
                MediaVolumeRequested?.Invoke(mv.Percent);
                break;
            case AudioVolumeMessage av:
                AudioVolumeRequested?.Invoke(av.Percent);
                break;
            case MediaSeekMessage seek:
                MediaSeekRequested?.Invoke(seek.Seconds);
                break;
            case SkyEventInfoMessage se:
                SkyEventInfoReceived?.Invoke(v, se);
                break;
            case DiagnosticsMessage d:
                _diagnostics[(v.Index, d.Kind)] = d.Json;
                break;
        }
    }

    public void SendInit(MonitorView v)
    {
        var view = RendererView.Build(_config(), v.Index, v.Primary);
        v.Post($"{{\"type\":\"init\",\"lightMode\":\"{_lightMode.Mode}\",\"hud\":{_hud.ToJson()},\"room\":{RendererView.ToJson(view)}}}");
    }

    public static void SendTelemetry(MonitorView v, Reading r) =>
        v.Post(JsonSerializer.Serialize(new { type = "telemetry", channel = r.Channel, value = r.Text != null ? (object)r.Text : r.Value }));

    /// <summary>Asks a renderer for diagnostics and waits briefly for the reply (dev control pipe only).</summary>
    public async Task<string> RequestDiagnosticsAsync(MonitorView v, string kind)
    {
        _diagnostics.TryRemove((v.Index, kind), out _);
        v.Post(JsonSerializer.Serialize(new { type = "diag", kind }));
        for (int i = 0; i < 30; i++)
        {
            if (_diagnostics.TryGetValue((v.Index, kind), out var s)) return s;
            await Task.Delay(50);
        }
        return "no reply (view hidden, suspended or not ready)";
    }
}
