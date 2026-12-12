using System.Drawing;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using NexusDesktop.Core.Lifecycle;
using NexusDesktop.Core.Logging;
using NexusDesktop.Windows.Desktop;

namespace NexusDesktop.Host.Rendering;

internal sealed record MonitorSpec(int Index, Rectangle Bounds, bool Primary);

/// <summary>
/// Owns the WebView2 environment and one <see cref="MonitorView"/> per enabled monitor.
/// Load/unload are serialized; state changes are applied per view. Command mode moves one view into a normal window.
/// </summary>
internal sealed class RendererHost : IDisposable
{
    readonly string _rendererDir, _dataDir, _assetsDir, _iconsDir;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly List<MonitorView> _views = new();
    CoreWebView2Environment _env;
    TaskCompletionSource<bool> _browserExited;
    Form _commandForm;

    public DesktopTarget Target { get; private set; }
    public IReadOnlyList<MonitorView> Views => _views;
    public bool Loaded => _views.Count > 0;
    public MonitorView CommandView { get; private set; }
    public IntPtr CommandWindow => _commandForm?.Handle ?? IntPtr.Zero;

    /// <summary>Raised for every renderer message (already on the UI thread).</summary>
    public Action<MonitorView, string> MessageReceived { get; set; }
    /// <summary>Raised when a renderer, GPU or browser process fails.</summary>
    public Action<MonitorView, CoreWebView2ProcessFailedEventArgs> ProcessFailed { get; set; }
    /// <summary>Raised when the user closes the command-mode window.</summary>
    public Action CommandWindowClosed { get; set; }

    public RendererHost(string rendererDir, string webViewDataDir, string assetsDir, string iconsDir)
    {
        _rendererDir = rendererDir;
        _assetsDir = assetsDir;
        _iconsDir = iconsDir;
        _dataDir = webViewDataDir;
    }

    public async Task<bool> LoadAsync(IReadOnlyList<MonitorSpec> monitors, string reason)
    {
        await _gate.WaitAsync();
        var t0 = Log.Ms;
        try
        {
            if (_views.Count > 0) return true;
            Target = DesktopAttachment.Prepare();
            if (!Target.IsValid) { Log.Warn($"load ({reason}): desktop layer not found ({DesktopAttachment.Describe()})"); return false; }

            if (_env == null)
            {
                // Chromium's own occlusion tracking could mistake the icon layer for a covering window (decision D11).
                var opts = new CoreWebView2EnvironmentOptions("--disable-features=CalculateNativeWinOcclusion");
                _env = await CoreWebView2Environment.CreateAsync(null, _dataDir, opts);
                _env.BrowserProcessExited += OnBrowserExited;
            }

            foreach (var m in monitors)
            {
                var v = new MonitorView(m.Index, m.Bounds, m.Primary);
                v.Window.Create(Target);
                _views.Add(v);
            }
            foreach (var v in _views)
                await v.InitAsync(_env, _rendererDir, RendererFolder.ResolveData(_assetsDir), RendererFolder.ResolveData(_iconsDir, "icons"), (view, json) => MessageReceived?.Invoke(view, json), (view, e) => ProcessFailed?.Invoke(view, e));
            Log.Info($"load ({reason}): {_views.Count} view(s) in {Log.Ms - t0} ms, layout {Target.Layout}, runtime {_env.BrowserVersionString}, browser pid {_views[0].BrowserProcessId}");
            Log.Debug(DesktopAttachment.Describe());
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"load ({reason}) failed", ex);
            DisposeViews();
            return false;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Destroys all views. With waitForExit, waits (max 8 s) until the browser process is gone and its memory freed.</summary>
    public async Task UnloadAsync(string reason, bool waitForExit)
    {
        await _gate.WaitAsync();
        try
        {
            if (_views.Count == 0) return;
            var t0 = Log.Ms;
            ExitCommandModeCore();
            var pid = _views.Select(v => v.BrowserProcessId).FirstOrDefault(p => p != null);
            bool alive = false;
            try { alive = pid != null && !System.Diagnostics.Process.GetProcessById(pid.Value).HasExited; } catch { }
            // A view closed while suspended (TrySuspend) left its browser process unable to draw: every later page in
            // it ran (clicks, picks) but never presented a frame, so the desktop stayed black (D58). Wake suspended
            // views before closing them, and let that browser process exit so the next load starts a fresh one.
            bool wasSuspended = false;
            foreach (var v in _views.Where(v => v.Suspended && v.Controller != null))
            {
                try { v.Controller.CoreWebView2.Resume(); } catch (Exception ex) { Log.Warn($"monitor {v.Index}: resume before unload failed ({ex.Message})"); }
                v.Suspended = false;
                wasSuspended = true;
            }
            if (wasSuspended && !waitForExit) { waitForExit = true; Log.Info($"unload ({reason}): a view was suspended; waiting for a fresh browser process"); }
            _browserExited = new TaskCompletionSource<bool>();
            DisposeViews();
            var env = _env;
            _env = null; // dropping the environment lets the browser process exit
            GC.Collect();
            if (!waitForExit || !alive) { Unsubscribe(env); Log.Info($"unload ({reason}): done in {Log.Ms - t0} ms"); return; }
            var done = await Task.WhenAny(_browserExited.Task, Task.Delay(8000));
            Unsubscribe(env);
            Log.Info($"unload ({reason}): {(done == _browserExited.Task ? "browser exited" : "browser still running after 8 s")} after {Log.Ms - t0} ms");
        }
        finally { _gate.Release(); }
    }

    /// <summary>Reloads one view's page (after its renderer process crashed).</summary>
    public void ReloadView(MonitorView v)
    {
        try { v.PageLoadStarting(); v.Controller?.CoreWebView2?.Reload(); Log.Info($"monitor {v.Index}: page reloaded"); }
        catch (Exception ex) { Log.Warn($"monitor {v.Index}: reload failed ({ex.Message})"); }
    }

    public async Task ApplyAsync(MonitorView v, ViewState state)
    {
        if (v.Controller == null) return;
        var old = v.State;
        if (v.StateApplied && old == state && !(state == ViewState.Suspended && !v.Suspended)) return;
        v.State = state;
        v.StateApplied = true;
        try
        {
            switch (state)
            {
                case ViewState.Active:
                case ViewState.Static:
                    if (v.Suspended) { v.Controller.CoreWebView2.Resume(); v.Suspended = false; }
                    v.Controller.IsVisible = true;
                    break;
                case ViewState.Hidden:
                    v.Controller.IsVisible = false;
                    break;
                case ViewState.Suspended:
                    v.Controller.IsVisible = false;
                    if (!v.Suspended) v.Suspended = await v.Controller.CoreWebView2.TrySuspendAsync();
                    break;
            }
        }
        catch (Exception ex) { Log.Warn($"monitor {v.Index}: applying {state} failed ({ex.Message})"); }
        v.Post(JsonSerializer.Serialize(new { type = "lifecycle", state = state.ToString().ToLowerInvariant() }));
        if (old != state) Log.Info($"monitor {v.Index}: {old} -> {state}{(state == ViewState.Suspended ? $" (suspended={v.Suspended})" : "")}");
    }

    public bool EnterCommandMode(MonitorView v)
    {
        if (_commandForm != null || v?.Controller == null) return false;
        CommandView = v;
        _commandForm = new Form
        {
            FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = v.Bounds,
            ShowInTaskbar = true, Text = "Nexus Desktop – command mode (Esc to leave)", BackColor = Color.Black,
        };
        _commandForm.FormClosed += (_, _) => { if (_commandForm != null) CommandWindowClosed?.Invoke(); };
        _commandForm.Show();
        _commandForm.Activate();
        var t0 = Log.Ms;
        v.Controller.ParentWindow = _commandForm.Handle;
        v.Controller.Bounds = _commandForm.ClientRectangle;
        v.Controller.IsVisible = true;
        v.Controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
        v.Post("{\"type\":\"mode\",\"mode\":\"command\"}");
        Log.Info($"command mode on monitor {v.Index} ({Log.Ms - t0} ms)");
        return true;
    }

    /// <summary>A page that (re)loaded inside the command window starts in wallpaper input mode: switch it back.</summary>
    public void RestoreCommandMode(MonitorView v)
    {
        if (v == null || v != CommandView || v.Controller == null) return;
        v.Post("{\"type\":\"mode\",\"mode\":\"command\"}");
        v.Controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
    }

    public void ExitCommandMode()
    {
        ExitCommandModeCore();
    }

    void ExitCommandModeCore()
    {
        if (_commandForm == null) return;
        var v = CommandView; var f = _commandForm;
        _commandForm = null; CommandView = null;
        if (v?.Controller != null && v.Window.Alive)
        {
            v.Controller.ParentWindow = v.Handle;
            v.Controller.Bounds = new Rectangle(0, 0, v.Bounds.Width, v.Bounds.Height);
            v.Post("{\"type\":\"mode\",\"mode\":\"wallpaper\"}");
        }
        try { f.Close(); f.Dispose(); } catch { }
        Log.Info("command mode off");
    }

    /// <summary>Our window handles, so occlusion and game detection can ignore them.</summary>
    public HashSet<IntPtr> OwnWindows()
    {
        var set = new HashSet<IntPtr>(_views.Select(v => v.Handle));
        if (_commandForm != null) set.Add(_commandForm.Handle);
        return set;
    }

    void DisposeViews()
    {
        foreach (var v in _views) v.Dispose();
        _views.Clear();
    }

    public void Dispose()
    {
        ExitCommandModeCore();
        DisposeViews();
        Unsubscribe(_env);
        _env = null;
    }

    void OnBrowserExited(object sender, CoreWebView2BrowserProcessExitedEventArgs e)
    {
        Log.Info($"browser process exited (kind={e.BrowserProcessExitKind}, pid={e.BrowserProcessId})");
        _browserExited?.TrySetResult(true);
    }

    /// <summary>A quick reload can get a new environment object for the same running browser, so each dropped
    /// environment is unsubscribed (after any wait for the exit): one exit handler per browser, not one per reload.</summary>
    void Unsubscribe(CoreWebView2Environment env)
    {
        if (env != null) env.BrowserProcessExited -= OnBrowserExited;
    }
}
