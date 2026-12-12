using NexusDesktop.Core.Logging;
using NexusDesktop.Windows.Native;

namespace NexusDesktop.Host.Rendering;

/// <summary>
/// WebView2 refuses (net::ERR_ACCESS_DENIED) to serve virtual-host files whose full path is 260 characters or longer,
/// even where Windows long paths work (measured in Phase 3: 259 loads, 260 fails). A deep install folder would leave
/// the room black, so the host checks the renderer folder at startup and falls back to its 8.3 short path.
/// </summary>
internal static class RendererFolder
{
    const int Limit = 259;

    public sealed record Result(string Dir, string Problem);

    public static Result Resolve(string dir)
    {
        if (!File.Exists(Path.Combine(dir, "index.html"))) return new(dir, $"renderer files are missing ({dir})");
        int longest = LongestFile(dir);
        if (longest <= Limit) return new(dir, null);

        var shortDir = Win32.ShortPath(dir);
        if (shortDir != null && longest - dir.Length + shortDir.Length <= Limit)
        {
            Log.Info($"renderer folder path is too long for WebView2 ({longest} > {Limit} chars); using the short path {shortDir}");
            return new(shortDir, null);
        }
        return new(dir, $"the install folder path is too long: renderer files reach {longest} characters, WebView2 serves at most {Limit}. Install Nexus Desktop in a shorter folder.");
    }

    /// <summary>
    /// A data folder served to the renderer (the user's assets, the app icons), created if missing. Its files are
    /// added later, so the check cannot be done once: the short path is used whenever the folder leaves less than
    /// 64 characters for file names. Returns null (nothing served) if the folder cannot be created.
    /// </summary>
    public static string ResolveData(string dir, string what = "assets")
    {
        try { Directory.CreateDirectory(dir); }
        catch (Exception ex) { Log.Warn($"{what} folder {dir} cannot be created ({ex.Message}); the room does without"); return null; }
        int longest = Math.Max(dir.Length + 64, LongestFile(dir));
        if (longest <= Limit) return dir;
        var shortDir = Win32.ShortPath(dir);
        if (shortDir != null && shortDir.Length < dir.Length) { Log.Info($"{what} folder path is long; serving it via the short path {shortDir}"); return shortDir; }
        Log.Warn($"{what} folder path is long ({dir.Length} chars) and has no short path; files beyond {Limit} characters will not load");
        return dir;
    }

    static int LongestFile(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetFullPath(f).Length).DefaultIfEmpty(0).Max();
}
