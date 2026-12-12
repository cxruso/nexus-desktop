using System.Drawing;
using Microsoft.Web.WebView2.Core;
using NexusDesktop.Core.Lifecycle;
using NexusDesktop.Core.Logging;
using NexusDesktop.Windows.Desktop;

namespace NexusDesktop.Host.Rendering;

/// <summary>One monitor: a child window in the desktop layer with a WebView2 controller showing the renderer page.</summary>
internal sealed class MonitorView : IDisposable
{
    public const string HostName = "room.nexusdesktop";
    public const string AssetsHostName = "assets.nexusdesktop";
    public const string IconsHostName = "icons.nexusdesktop";

    public int Index { get; }
    public Rectangle Bounds { get; }
    public DesktopChildWindow Window { get; }
    public CoreWebView2Controller Controller { get; private set; }
    public ViewState State { get; set; } = ViewState.Hidden;
    public bool Suspended { get; set; }
    /// <summary>False until a state has been applied (and after a page reload), so the first apply always takes effect.</summary>
    public bool StateApplied { get; set; }
    public bool PageReady { get; set; }
    /// <summary>When the current page load started (creation or reload), for the "ready after" measurement.</summary>
    public long PageLoadStartedMs { get; set; } = Log.Ms;
    /// <summary>The watchdog's view of the page (D70): last heartbeat (-1: none since the load), lost WebGL context,
    /// heartbeats in a row that reported failed frames.</summary>
    public long LastAliveMs { get; set; } = -1;
    public bool GlLost { get; set; }
    public int DrawErrorStreak { get; set; }

    /// <summary>A new page load begins: clears what the old page reported.</summary>
    public void PageLoadStarting()
    {
        PageReady = false; PageLoadStartedMs = Log.Ms;
        LastAliveMs = -1; GlLost = false; DrawErrorStreak = 0;
    }
    public IntPtr Handle => Window.Handle;
    public bool Alive => Window.Alive && Controller != null;

    public bool Primary { get; }

    public MonitorView(int index, Rectangle bounds, bool primary)
    {
        Index = index;
        Primary = primary;
        Bounds = bounds;
        Window = new DesktopChildWindow(index, bounds);
    }

    public async Task InitAsync(CoreWebView2Environment env, string rendererDir, string assetsDir, string iconsDir,
        Action<MonitorView, string> onMessage, Action<MonitorView, CoreWebView2ProcessFailedEventArgs> onFailed)
    {
        Controller = await env.CreateCoreWebView2ControllerAsync(Window.Handle);
        Controller.DefaultBackgroundColor = Color.Black;
        Controller.Bounds = new Rectangle(0, 0, Bounds.Width, Bounds.Height);
        var core = Controller.CoreWebView2;
        var s = core.Settings;
        s.AreDefaultContextMenusEnabled = false;
        s.AreDevToolsEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsWebMessageEnabled = true;
        s.AreHostObjectsAllowed = false; // the renderer gets no host objects, only postMessage
        core.SetVirtualHostNameToFolderMapping(HostName, rendererDir, CoreWebView2HostResourceAccessKind.Deny);
        // The user's assets live in the data folder, a different origin: 'Allow' lets the room page fetch them
        // (models and settings are read with fetch, which 'DenyCors' would block). Only the room page can load here.
        if (assetsDir != null)
            core.SetVirtualHostNameToFolderMapping(AssetsHostName, assetsDir, CoreWebView2HostResourceAccessKind.Allow);
        // app icons for the launch tiles (written by IconCache), same rules as the assets
        if (iconsDir != null)
            core.SetVirtualHostNameToFolderMapping(IconsHostName, iconsDir, CoreWebView2HostResourceAccessKind.Allow);
        core.NavigationStarting += (_, e) =>
        {
            // any new room page starts unready, however it was started (load, reload, the page itself), so the
            // watchdog (D70) judges the page that is actually there
            if (e.Uri.StartsWith($"https://{HostName}/", StringComparison.OrdinalIgnoreCase)) { PageLoadStarting(); return; }
            e.Cancel = true;
            Log.Warn($"monitor {Index}: blocked navigation to {e.Uri}");
        };
        core.NewWindowRequested += (_, e) => { e.Handled = true; Log.Warn($"monitor {Index}: blocked new window {e.Uri}"); };
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.WebMessageReceived += (_, e) =>
        {
            string json;
            try { json = e.WebMessageAsJson; } catch { return; }
            onMessage(this, json);
        };
        core.ProcessFailed += (_, e) => onFailed(this, e);
        core.Navigate($"https://{HostName}/index.html?m={Index}");
    }

    public void Post(string json)
    {
        if (!Alive) return; // e.g. Explorer destroyed our window; the lifecycle manager rebuilds
        try { Controller?.CoreWebView2?.PostWebMessageAsJson(json); }
        catch (Exception ex) { Log.Debug($"monitor {Index}: post failed ({ex.Message})"); }
    }

    public int? BrowserProcessId
    {
        get { try { return (int?)Controller?.CoreWebView2?.BrowserProcessId; } catch { return null; } }
    }

    public void Dispose()
    {
        try { Controller?.Close(); } catch (Exception ex) { Log.Debug($"monitor {Index}: controller close failed ({ex.Message})"); }
        Controller = null;
        Window.Dispose();
    }
}
