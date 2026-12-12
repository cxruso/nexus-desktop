using NexusDesktop.Core.Config;
using NexusDesktop.Core.Logging;

namespace NexusDesktop.Windows.Launching;

/// <summary>
/// Keeps &lt;icons dir&gt;/&lt;action id&gt;.png in step with the config: the icon Windows shows for each app, program or folder
/// an action opens, or the user's own picture where the assets folder has tile-&lt;action id&gt;.png (any action,
/// websites included, which have no Windows icon). The renderer draws them on its launch tiles, falling back to the
/// label where there is none. Nothing is downloaded. Must run on an STA thread.
/// </summary>
public static class IconCache
{
    public const int Size = 256;

    const long MaxCustomBytes = 4 << 20;
    static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    /// <param name="customDir">Icons the user chose in the settings window (&lt;action id&gt;.png); these win over the
    /// asset pack's tile-*.png and the Windows icon.</param>
    public static void Refresh(RoomConfig c, string dir, string assetsDir = null, string customDir = null)
    {
        var t0 = Log.Ms;
        int made = 0;
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try { Directory.CreateDirectory(dir); }
        catch (Exception ex) { Log.Warn($"icons folder {dir} cannot be created ({ex.Message}); tiles show labels only"); return; }

        int custom = 0;
        foreach (var a in c.Actions)
        {
            if (customDir != null && TryCopyPng(Path.Combine(customDir, a.Id + ".png"), dir, a.Id)) { custom++; wanted.Add(a.Id + ".png"); continue; }
            if (assetsDir != null && TryCopyCustom(a, assetsDir, dir)) { custom++; wanted.Add(a.Id + ".png"); continue; }
            var item = ShellItemFor(a);
            if (item == null) continue;
            var file = Path.Combine(dir, a.Id + ".png");
            try
            {
                if (ShellIcons.SavePng(item, Size, file)) { made++; wanted.Add(Path.GetFileName(file)); }
                else Log.Info($"no icon for action '{a.Id}' ({item})");
            }
            catch (Exception ex) { Log.Warn($"icon for action '{a.Id}' failed: {ex.Message}"); }
        }
        // icons of actions no longer in the config
        foreach (var f in Directory.EnumerateFiles(dir, "*.png"))
            if (!wanted.Contains(Path.GetFileName(f))) try { File.Delete(f); } catch { /* in use; next time */ }
        Log.Info($"icons: {made} extracted, {custom} from the assets folder, in {Log.Ms - t0} ms");
    }

    /// <summary>The user's tile-&lt;id&gt;.png, if present and really a PNG of sane size, copied over the cache entry.</summary>
    static bool TryCopyCustom(ActionDef a, string assetsDir, string dir) =>
        TryCopyPng(Path.Combine(assetsDir, $"tile-{a.Id}.png"), dir, a.Id);   // (not icon-*: the asset pack has its own icon-*.png set)

    /// <summary>True if the file is a PNG of at most 4 MB (what the settings window and the asset folder may supply).</summary>
    public static bool IsUsablePng(string path, out string problem)
    {
        problem = null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) { problem = "not found"; return false; }
            if (info.Length > MaxCustomBytes) { problem = $"over {MaxCustomBytes >> 20} MB"; return false; }
            var head = new byte[8];
            using (var s = info.OpenRead()) if (s.Read(head, 0, 8) != 8 || !head.AsSpan().SequenceEqual(PngSignature)) { problem = "not a PNG"; return false; }
            return true;
        }
        catch (Exception ex) { problem = ex.Message; return false; }
    }

    static bool TryCopyPng(string src, string dir, string actionId)
    {
        try
        {
            var info = new FileInfo(src);
            if (!info.Exists) return false;
            if (info.Length > MaxCustomBytes) { Log.Warn($"{info.Name} is over {MaxCustomBytes >> 20} MB; not used"); return false; }
            var head = new byte[8];
            using (var s = info.OpenRead()) if (s.Read(head, 0, 8) != 8 || !head.AsSpan().SequenceEqual(PngSignature)) { Log.Warn($"{info.Name} is not a PNG; not used"); return false; }
            File.Copy(src, Path.Combine(dir, actionId + ".png"), true);
            return true;
        }
        catch (Exception ex) { Log.Warn($"{Path.GetFileName(src)} not used: {ex.Message}"); return false; }
    }

    /// <summary>The shell item whose Windows icon a launch, open or app action shows (null: none).</summary>
    public static string ShellItemFor(ActionDef a)
    {
        var target = Environment.ExpandEnvironmentVariables(a.Target ?? "");
        switch (a.Type)
        {
            case ActionTypes.App: return AppsFolder.Resolve(a.Target);
            case ActionTypes.Open: return File.Exists(target) || Directory.Exists(target) ? target : null;
            case ActionTypes.Launch:
                if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return target;
                return Path.IsPathRooted(target) && File.Exists(target) ? target : null;
            default: return null;
        }
    }
}
