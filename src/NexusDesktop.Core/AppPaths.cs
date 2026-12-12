namespace NexusDesktop.Core;

/// <summary>Per-user storage locations. Nothing is written anywhere else (no registry, no Program Files).</summary>
public sealed record AppPaths(string ConfigDir, string DataDir, string? InstalledAssetsDir = null)
{
    public string RoomConfig => Path.Combine(ConfigDir, "room.json");
    public string LogDir => Path.Combine(DataDir, "logs");
    public string WebViewDataDir => Path.Combine(DataDir, "webview2");
    /// <summary>The room assets (models, textures, space, black hole); served to the renderer read-only. An installed
    /// copy keeps them in its own folder (assets\ beside the exe); otherwise they are in the data folder.</summary>
    public string AssetsDir => InstalledAssetsDir ?? Path.Combine(DataDir, "assets");
    /// <summary>Icons of the configured apps, extracted from Windows at startup; served to the renderer read-only.</summary>
    public string IconsDir => Path.Combine(DataDir, "icons");

    /// <param name="installedAssetsDir">The install's own assets folder, or null to use the data folder's.</param>
    public static AppPaths ForCurrentUser(string? installedAssetsDir = null) => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NexusDesktop"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexusDesktop"),
        installedAssetsDir);

    /// <summary>Everything under one folder; used by tests and by --portable development runs.</summary>
    public static AppPaths Portable(string root) => new(Path.Combine(root, "config"), Path.Combine(root, "data"));
}
