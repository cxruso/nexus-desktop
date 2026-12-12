using System.Runtime.InteropServices;
using NexusDesktop.Core.Logging;

namespace NexusDesktop.Windows.Launching;

/// <summary>
/// Finds installed apps by the name the Start menu shows ("Vivaldi", "Claude"): Explorer's Apps folder lists classic
/// programs and Store apps alike, each with a parsing name that "shell:AppsFolder\&lt;name&gt;" launches. Using the
/// Start-menu name keeps room configs portable (no per-machine paths or package ids).
/// Read-only; must be used on an STA thread (the host's UI thread).
/// </summary>
public static class AppsFolder
{
    static Dictionary<string, string> _byName;
    static DateTime _loaded;

    /// <summary>The "shell:AppsFolder\..." path for the app with this Start-menu name, or null if none is installed.</summary>
    public static string Resolve(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        // a miss re-reads the folder (the app may have been installed since), at most every 10 seconds
        if (_byName == null || (!_byName.ContainsKey(name) && (DateTime.UtcNow - _loaded).TotalSeconds > 10)) Load();
        return _byName.TryGetValue(name, out var id) ? @"shell:AppsFolder\" + id : null;
    }

    /// <summary>Every Start-menu app name, sorted (re-read each call: for the settings window's picker).</summary>
    public static List<string> Names()
    {
        Load();
        return _byName.Keys.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static void Load()
    {
        var t0 = Log.Ms;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        object shell = null, folder = null, items = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true));
            folder = shell.GetType().InvokeMember("NameSpace", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { "shell:AppsFolder" });
            items = folder.GetType().InvokeMember("Items", System.Reflection.BindingFlags.InvokeMethod, null, folder, null);
            int count = (int)items.GetType().InvokeMember("Count", System.Reflection.BindingFlags.GetProperty, null, items, null);
            for (int i = 0; i < count; i++)
            {
                object item = items.GetType().InvokeMember("Item", System.Reflection.BindingFlags.InvokeMethod, null, items, new object[] { i });
                try
                {
                    var n = (string)item.GetType().InvokeMember("Name", System.Reflection.BindingFlags.GetProperty, null, item, null);
                    var p = (string)item.GetType().InvokeMember("Path", System.Reflection.BindingFlags.GetProperty, null, item, null);
                    if (!string.IsNullOrEmpty(n) && !string.IsNullOrEmpty(p)) map.TryAdd(n, p);
                }
                finally { if (item != null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item); }
            }
        }
        catch (Exception ex) { Log.Warn($"Start-menu apps could not be listed: {ex.Message}"); }
        finally
        {
            foreach (var o in new[] { items, folder, shell })
                if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
        }
        _byName = map;
        _loaded = DateTime.UtcNow;
        Log.Info($"Start-menu apps listed: {map.Count} in {Log.Ms - t0} ms");
    }
}
