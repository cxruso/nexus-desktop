using System.Diagnostics;
using System.Runtime.InteropServices;
using NexusDesktop.Core.Actions;
using NexusDesktop.Core.Config;
using NexusDesktop.Core.Logging;

namespace NexusDesktop.Windows.Launching;

/// <summary>
/// Runs configured actions through Explorer's own ShellExecute (decision D3): the new program comes to the front and is
/// never elevated, even if this process were. Falls back to Process.Start only if Explorer cannot be reached.
/// Must be called on an STA thread (the host's UI thread).
/// </summary>
public sealed class ShellLauncher : IActionExecutor
{
    public ActionResult Execute(ActionDef a)
    {
        // media buttons start nothing: they go to Spotify's media session
        if (a.Type == ActionTypes.Media) return Telemetry.MediaControl.Run(a.Target);
        // the audio dial's swap: SteelSeries Sonar's output (D74)
        if (a.Type == ActionTypes.Audio) return Audio.AudioOutput.Run(a.Target);
        // the keypad's power key: Windows' own Shut Down dialog, opened by Explorer (D78)
        if (a.Type == ActionTypes.System)
        {
            if (a.Target != "shutdown-dialog") return new(false, $"unknown system target '{a.Target}'");
            try
            {
                WithDesktopShell(app => app.GetType().InvokeMember("ShutdownWindows", System.Reflection.BindingFlags.InvokeMethod, null, app, null));
                return new(true, "Shut Down dialog opened");
            }
            catch (Exception ex) { return new(false, $"Explorer could not open the Shut Down dialog ({ex.Message})"); }
        }
        var target = Environment.ExpandEnvironmentVariables(a.Target ?? "");
        var args = a.Args ?? "";
        switch (a.Type)
        {
            case ActionTypes.Open:
                if (!File.Exists(target) && !Directory.Exists(target)) return new(false, $"'{target}' does not exist");
                break;
            case ActionTypes.Url:
                if (!Uri.TryCreate(target, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
                    return new(false, "only http/https addresses can be opened");
                args = "";
                break;
            case ActionTypes.Launch:
                if (Path.IsPathRooted(target) && !File.Exists(target) && !Directory.Exists(target)) return new(false, $"'{target}' is not installed");
                break;
            case ActionTypes.App:
                target = AppsFolder.Resolve(a.Target) ?? "";
                if (target == "") return new(false, $"'{a.Target}' is not in the Start menu");
                args = "";
                break;
            default:
                return new(false, $"action type '{a.Type}' is not run by the launcher");
        }

        try
        {
            ShellExecuteViaExplorer(target, args);
            return new(true, "started via Explorer");
        }
        catch (Exception ex)
        {
            Log.Warn($"Explorer launch failed for '{a.Id}' ({ex.Message}); falling back to Process.Start (may open behind other windows)");
            using var p = Process.Start(new ProcessStartInfo(target, args) { UseShellExecute = true });
            return new(true, "started directly (fallback)");
        }
    }

    static void ShellExecuteViaExplorer(string file, string args) =>
        WithDesktopShell(app => app.GetType().InvokeMember("ShellExecute", System.Reflection.BindingFlags.InvokeMethod, null, app,
            new object[] { file, args, "", "", 1 /* SW_SHOWNORMAL */ }));

    /// <summary>Explorer's own desktop Shell object (Shell.Application inside Explorer's process): what it does
    /// happens in Explorer, with its rights and its right to come to the front.</summary>
    static void WithDesktopShell(Action<object> use)
    {
        object shellWindows = null, disp = null, browser = null, view = null, folderView = null, app = null;
        try
        {
            shellWindows = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), true));
            object loc = 0 /* CSIDL_DESKTOP */, root = null;
            disp = ((IShellWindows)shellWindows).FindWindowSW(ref loc, ref root, 8 /* SWC_DESKTOP */, out _, 1 /* SWFO_NEEDDISPATCH */)
                   ?? throw new InvalidOperationException("Explorer desktop window not found");
            var sidTop = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
            var iidBrowser = typeof(IShellBrowser).GUID;
            browser = ((IServiceProvider)disp).QueryService(ref sidTop, ref iidBrowser);
            view = ((IShellBrowser)browser).QueryActiveShellView();
            var iidDispatch = new Guid("00020400-0000-0000-C000-000000000046");
            folderView = ((IShellView)view).GetItemObject(0 /* SVGIO_BACKGROUND */, ref iidDispatch);
            app = folderView.GetType().InvokeMember("Application", System.Reflection.BindingFlags.GetProperty, null, folderView, null);
            use(app);
        }
        finally
        {
            foreach (var o in new[] { app, folderView, view, browser, disp, shellWindows })
                if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
        }
    }

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface IShellWindows
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)] object Item(object index);
        [return: MarshalAs(UnmanagedType.IUnknown)] object _NewEnum();
        void Register([MarshalAs(UnmanagedType.IDispatch)] object pid, int hwnd, int swClass, out int cookie);
        void RegisterPending(int threadId, ref object loc, ref object locRoot, int swClass, out int cookie);
        void Revoke(int cookie);
        void OnNavigate(int cookie, ref object loc);
        void OnActivated(int cookie, bool active);
        [return: MarshalAs(UnmanagedType.IDispatch)] object FindWindowSW(ref object loc, ref object locRoot, int swClass, out int hwnd, int options);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        [return: MarshalAs(UnmanagedType.Interface)] object QueryService(ref Guid sid, ref Guid iid);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellBrowser
    {
        void GetWindow(); void ContextSensitiveHelp();
        void InsertMenusSB(); void SetMenuSB(); void RemoveMenusSB(); void SetStatusTextSB(); void EnableModelessSB();
        void TranslateAcceleratorSB(); void BrowseObject(); void GetViewStateStream(); void GetControlWindow(); void SendControlMsg();
        IShellView QueryActiveShellView();
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellView
    {
        void GetWindow(); void ContextSensitiveHelp();
        void TranslateAccelerator(); void EnableModeless(); void UIActivate(); void Refresh(); void CreateViewWindow();
        void DestroyViewWindow(); void GetCurrentInfo(); void AddPropertySheetPages(); void SaveViewState(); void SelectItem();
        [return: MarshalAs(UnmanagedType.IDispatch)] object GetItemObject(uint item, ref Guid iid);
    }
}
