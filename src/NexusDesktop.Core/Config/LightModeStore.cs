namespace NexusDesktop.Core.Config;

/// <summary>
/// The room's light mode (on, moody, off), remembered across restarts in a one-word file in the app's data folder.
/// Kept by the host rather than the page's localStorage: the browser is shut down when the room unloads (a game, a
/// rebuild, exit) and loses storage it had not written to disk yet.
/// </summary>
public sealed class LightModeStore
{
    public static readonly string[] Modes = { "on", "moody", "off" };
    readonly string _path;
    string _mode;

    public LightModeStore(string path)
    {
        _path = path;
        string? saved = null;
        try { if (File.Exists(path)) saved = File.ReadAllText(path).Trim(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        _mode = Array.IndexOf(Modes, saved) >= 0 ? saved! : "on";
    }

    public string Mode => _mode;

    /// <summary>Sets and saves the mode; false (nothing changed) for an unknown mode or the current one.</summary>
    public bool Set(string mode)
    {
        if (Array.IndexOf(Modes, mode) < 0 || mode == _mode) return false;
        _mode = mode;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, mode);
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Logging.Log.Warn($"light mode not saved: {ex.Message}"); }
        return true;
    }
}