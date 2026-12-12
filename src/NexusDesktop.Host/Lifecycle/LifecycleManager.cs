using Microsoft.Web.WebView2.Core;
using NexusDesktop.Core.Config;
using NexusDesktop.Core.Lifecycle;
using NexusDesktop.Core.Logging;
using NexusDesktop.Core.Telemetry;
using NexusDesktop.Host.Input;
using NexusDesktop.Host.Rendering;
using NexusDesktop.Windows.Desktop;
using NexusDesktop.Windows.Gaming;
using NexusDesktop.Windows.Input;
using static NexusDesktop.Windows.Native.Win32;

namespace NexusDesktop.Host.Lifecycle;

internal enum GamingOverride { Auto, None, Foreground, Background }

/// <summary>
/// Collects signals (window changes, coverage, games, power, lock, Explorer), asks <see cref="LifecyclePolicy"/> what
/// should happen, and applies the answer to the renderer, raw input and telemetry. Runs on the UI thread; evaluations
/// never overlap (a request during one is folded into a follow-up pass).
/// </summary>
internal sealed class LifecycleManager : IDisposable
{
    readonly RendererHost _renderer;
    readonly TelemetryHub _telemetry;
    readonly RawMouseInput _input;
    readonly InputForwarder _forwarder;
    readonly GameSignalCollector _games = new();
    readonly FailureTracker _failures = new();
    readonly RoomWatchdog _watchdog = new();
    HashSet<int> _watched = new();
    readonly Func<RoomConfig> _config;
    readonly IntPtr _hostWindow;
    readonly System.Windows.Forms.Timer _debounce = new() { Interval = 150 };
    readonly System.Windows.Forms.Timer _safety = new() { Interval = 2000 };
    readonly List<IntPtr> _hooks = new();
    readonly WinEventProc _hookProc;
    readonly Dictionary<int, DateTime> _coveredSince = new();
    DateTime? _allHiddenSince;
    bool _busy, _pending, _disposed;
    string _lastReason = "";

    public bool Paused { get; private set; }
    public bool SessionLocked { get; set; }
    public bool DisplaysOff { get; set; }
    public int? CommandMonitor { get; private set; }
    public GamingOverride GamingOverride { get; set; }
    public LifecycleDecision LastDecision { get; private set; }
    public GamingVerdict LastGaming { get; private set; } = GamingVerdict.None;
    public bool LockedOut => _failures.LockedOut;

    /// <summary>Raised when telemetry may need to start or stop polling.</summary>
    public Action TelemetryDemandChanged { get; set; }
    /// <summary>Raised once when repeated failures make the app give up (tray notification).</summary>
    public Action<string> GaveUp { get; set; }

    public LifecycleManager(RendererHost renderer, TelemetryHub telemetry, RawMouseInput input, InputForwarder forwarder,
        Func<RoomConfig> config, IntPtr hostWindow)
    {
        _renderer = renderer; _telemetry = telemetry; _input = input; _forwarder = forwarder; _config = config; _hostWindow = hostWindow;
        _hookProc = OnWinEvent;
        _renderer.ProcessFailed = OnProcessFailed;
    }

    public void Start()
    {
        foreach (var (a, b) in new[] {
            (EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND), (EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND),
            (EVENT_OBJECT_SHOW, EVENT_OBJECT_HIDE), (EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE),
            (EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED) })
            _hooks.Add(SetWinEventHook(a, b, IntPtr.Zero, _hookProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS));
        _debounce.Tick += (_, _) => { _debounce.Stop(); _ = EvaluateAsync(); };
        _safety.Tick += (_, _) => { CheckWatchdog(); _ = EvaluateAsync(); };
        _safety.Start();
        _ = EvaluateAsync();
    }

    /// <summary>Coalesces bursts of window events into one evaluation 150 ms after the last one.</summary>
    public void RequestEvaluate() { _debounce.Stop(); _debounce.Start(); }

    public void SetPaused(bool paused)
    {
        Paused = paused;
        if (!paused) _failures.Reset();
        Log.Info(paused ? "paused by user" : "resumed by user");
        _ = EvaluateAsync();
    }

    public void SetCommandMonitor(int? index)
    {
        CommandMonitor = index;
        _ = EvaluateAsync();
    }

    /// <summary>Monitor layout changed: rebuild every view with the new geometry.</summary>
    public async Task RebuildAsync(string reason)
    {
        _forwarder.Reset();
        _input.SetEnabled(false);
        await _renderer.UnloadAsync(reason, waitForExit: false);
        _coveredSince.Clear();
        await EvaluateAsync();
    }

    public async Task EvaluateAsync()
    {
        if (_disposed) return;
        if (_busy) { _pending = true; return; }
        _busy = true;
        try
        {
            do { _pending = false; await StepAsync(); } while (_pending && !_disposed);
        }
        catch (Exception ex) { Log.Error("lifecycle evaluation failed", ex); }
        finally { _busy = false; }
    }

    async Task StepAsync()
    {
        var cfg = _config();
        var screens = Screen.AllScreens;
        var specs = screens.Select((s, i) => new MonitorSpec(i, s.Bounds, s.Primary)).ToList();
        bool shell = DesktopAttachment.ShellAvailable;

        // Explorer restarted (or replaced the desktop window): our windows died or are orphaned. Re-attach.
        if (shell && _renderer.Loaded && !DesktopAttachment.StillAttached(_renderer.Target, _renderer.Views.Select(v => v.Handle)))
        {
            var t0 = Log.Ms;
            Log.Warn("desktop layer changed (Explorer restarted?): re-attaching");
            _forwarder.Reset();
            _input.SetEnabled(false);
            await _renderer.UnloadAsync("explorer restart", waitForExit: false);
            shell = await WaitForDesktopAsync();
            Log.Info($"desktop available again after {Log.Ms - t0} ms");
        }

        var bounds = specs.Select(s => s.Bounds).ToList();
        var own = _renderer.OwnWindows();
        own.Add(_hostWindow);
        var coverage = OcclusionScanner.Scan(bounds, own);
        var snapshot = _games.Collect(bounds, own);
        LastGaming = GamingOverride switch
        {
            GamingOverride.None => GamingVerdict.None,
            GamingOverride.Foreground => new GamingVerdict(true, false, "forced (dev)"),
            GamingOverride.Background => new GamingVerdict(false, true, "forced (dev)"),
            _ => GamingRules.Evaluate(snapshot, cfg.Gaming),
        };

        var now = DateTime.UtcNow;
        var signals = new List<MonitorSignal>();
        foreach (var s in specs)
        {
            bool enabled = cfg.Monitors.FirstOrDefault(m => m.Index == s.Index)?.Enabled ?? true;
            bool command = CommandMonitor == s.Index;
            bool covered = coverage.Covered[s.Index] && !command;
            if (covered) { if (!_coveredSince.ContainsKey(s.Index)) _coveredSince[s.Index] = now; }
            else _coveredSince.Remove(s.Index);
            signals.Add(new MonitorSignal(s.Index, enabled, covered, command, covered ? now - _coveredSince[s.Index] : TimeSpan.Zero));
        }
        bool allHidden = signals.Where(m => m.Enabled).All(m => m.Covered);
        _allHiddenSince = allHidden ? _allHiddenSince ?? now : null;

        var d = LifecyclePolicy.Decide(new LifecycleInputs(shell, Paused, _failures.LockedOut, SessionLocked, DisplaysOff, LastGaming,
            _allHiddenSince is DateTime t ? now - t : TimeSpan.Zero, signals), cfg.Performance, cfg.Gaming);
        LastDecision = d;
        if (d.Reason != _lastReason)
        {
            Log.Info($"lifecycle: {d.Reason} -> {(d.Hold ? "hold" : d.Loaded ? string.Join(",", d.Views) : "unloaded")}");
            _lastReason = d.Reason;
        }
        if (d.Hold) return;

        if (!d.Loaded)
        {
            if (_renderer.Loaded)
            {
                _forwarder.Reset();
                _input.SetEnabled(false);
                await _renderer.UnloadAsync(d.Reason, waitForExit: true);
                foreach (var s in specs) _telemetry.SetVisible(s.Index, false);
                TelemetryDemandChanged?.Invoke();
            }
            return;
        }

        if (!_renderer.Loaded)
        {
            var wanted = specs.Where((s, i) => d.Views[i] != ViewState.Unloaded).ToList();
            if (!await _renderer.LoadAsync(wanted, d.Reason))
            {
                if (_failures.Record()) GaveUp?.Invoke("the room could not be attached to the desktop");
                return;
            }
        }

        if (CommandMonitor is int cm)
        {
            if (_renderer.CommandView == null)
            {
                var cv = _renderer.Views.FirstOrDefault(v => v.Index == cm);
                if (cv != null) { _forwarder.Reset(); _renderer.EnterCommandMode(cv); }
            }
        }
        else if (_renderer.CommandView != null) _renderer.ExitCommandMode();

        foreach (var v in _renderer.Views)
        {
            int i = specs.FindIndex(s => s.Index == v.Index);
            var state = i >= 0 ? d.Views[i] : ViewState.Hidden;
            await _renderer.ApplyAsync(v, state);
            _telemetry.SetVisible(v.Index, state is ViewState.Active or ViewState.Static);
        }
        _input.SetEnabled(_renderer.Views.Any(v => v != _renderer.CommandView && v.State is ViewState.Active or ViewState.Static));
        TelemetryDemandChanged?.Invoke();
    }

    static async Task<bool> WaitForDesktopAsync()
    {
        for (int i = 0; i < 80; i++) // up to 20 s
        {
            var pm = FindWindow("Progman", null);
            bool raised = pm != IntPtr.Zero && FindWindowEx(pm, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero;
            if (raised || (DesktopAttachment.ShellAvailable && i > 8)) { await Task.Delay(500); return true; }
            await Task.Delay(250);
        }
        Log.Warn("desktop did not come back within 20 s");
        return DesktopAttachment.ShellAvailable;
    }

    /// <summary>
    /// D70: every 2 s, each shown view's page must be ready, answering, with a WebGL context, and drawing. If not,
    /// its page is reloaded; that counts as a renderer failure (three in five minutes: back to the normal wallpaper).
    /// Suspended and hidden views are never judged or reloaded (D58).
    /// </summary>
    void CheckWatchdog()
    {
        var seen = new HashSet<int>();
        foreach (var v in _renderer.Views.ToList())
        {
            seen.Add(v.Index);
            bool watched = v.Alive && !v.Suspended && v.State is ViewState.Active or ViewState.Static;
            var reason = _watchdog.Check(v.Index,
                new ViewObservation(watched, v.PageReady, v.PageLoadStartedMs, v.LastAliveMs, v.GlLost, v.DrawErrorStreak), Log.Ms);
            if (reason == null) continue;
            _watchdog.Forget(v.Index);
            Log.Warn($"monitor {v.Index}: watchdog: {reason}");
            if (_failures.Record())
            {
                Log.Error("renderer failed 3 times within 5 minutes: unloading and staying on the normal wallpaper until resumed from the tray");
                GaveUp?.Invoke("the room stopped drawing repeatedly");
                _ = EvaluateAsync();
                return;
            }
            _renderer.ReloadView(v);
        }
        foreach (var i in _watched.Except(seen).ToList()) _watchdog.Forget(i);
        _watched = seen;
    }

    void OnProcessFailed(MonitorView v, CoreWebView2ProcessFailedEventArgs e)
    {
        Log.Warn($"monitor {v.Index}: {e.ProcessFailedKind} (reason {e.Reason}, exit code {e.ExitCode})");
        if (_failures.Record())
        {
            Log.Error("renderer failed 3 times within 5 minutes: unloading and staying on the normal wallpaper until resumed from the tray");
            GaveUp?.Invoke("the 3D renderer failed repeatedly");
            _ = EvaluateAsync();
            return;
        }
        switch (e.ProcessFailedKind)
        {
            case CoreWebView2ProcessFailedKind.RenderProcessExited:
            case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
                _renderer.ReloadView(v);
                break;
            case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                _ = RebuildAsync("browser process failed");
                break;
            default:
                // GPU/utility process failures: Chromium restarts them itself; the page restores its WebGL context.
                break;
        }
    }

    void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (ev != EVENT_SYSTEM_FOREGROUND && (idObject != 0 || idChild != 0)) return;
        if (hwnd == IntPtr.Zero || GetAncestor(hwnd, GA_ROOT) != hwnd) return;
        RequestEvaluate();
    }

    public void Dispose()
    {
        _disposed = true;
        _debounce.Stop(); _safety.Stop();
        foreach (var h in _hooks) UnhookWinEvent(h);
        _hooks.Clear();
    }
}
