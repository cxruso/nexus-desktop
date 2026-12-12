using System.Text.Json;

namespace NexusDesktop.Core.Config;

/// <summary>
/// The built-in room: the user sits at the centre (one seat shared by every viewpoint) and five sections stand on a ring
/// around the seat, facing it. Viewpoints only differ in where the user looks.
/// Content is placed on the section models' screens and keys (Phase 4). Everything here is ordinary config data.
/// </summary>
public static class DefaultRoom
{
    const double Radius = 3.5;        // the ring the sections stand on, and the look direction of every viewpoint
    const double CommandDistance = 1.5; // the main desk stands closer, like a desk you sit at (user decision, Phase 4)
    const double CommandModelCentreShift = 0.14;
    static readonly double[] Seat = { 0, 1.2, 0 };   // seated eye height, centre of the room

    public static RoomConfig Create()
    {
        var c = new RoomConfig();

        // angle 0 = straight ahead (-z); positive = to the right
        var sections = new (string id, string label, double angle, string key, double distance)[]
        {
            ("command", "Central command", 0, "1", CommandDistance),
            ("development", "Development", -72, "2", Radius),
            ("monitoring", "System monitoring", 72, "3", Radius),
            ("entertainment", "Entertainment", 144, "4", Radius),
            ("archive", "Archive", -144, "5", Radius),
        };
        foreach (var (id, label, angle, key, distance) in sections)
        {
            double r = angle * Math.PI / 180, dx = Math.Sin(r), dz = -Math.Cos(r);
            c.Viewpoints.Add(new Viewpoint
            {
                Id = id, Label = label, Key = key,
                Position = (double[])Seat.Clone(),
                Target = new[] { R(dx * Radius), 1.1, R(dz * Radius) },
            });
            // the command desk model's middle (main monitor, its stand, the keypad) is at its own X = -0.14 (its left end
            // was extended): shifted right by that, it is centred on the seat's view (D57)
            double shiftX = id == "command" ? CommandModelCentreShift : 0;
            c.Sections.Add(new Section { Id = id, Label = label, Origin = new[] { R(dx * distance + shiftX), 0, R(dz * distance) }, RotationY = -angle, Viewpoint = id });
        }

        // The command desk's apps (the user's choice, in priority order), found by their Start-menu names
        var apps = new (string id, string name)[]
        {
            ("vivaldi", "Vivaldi"), ("discord", "Discord"), ("spotify", "Spotify"),
            ("claude", "Claude"), ("steam", "Steam"), ("steelseries", "SteelSeries GG"),
        };
        foreach (var (id, name) in apps) Action($"app-{id}", ActionTypes.App, name, name);
        // Windows tools on the desk's left keys (the user's choice, in this order)
        Action("app-settings", ActionTypes.App, "Settings", "Settings");
        Action("app-explorer", ActionTypes.App, "File Explorer", "File Explorer");
        Action("app-notepad", ActionTypes.App, "Notepad", "Notepad");
        Action("app-calculator", ActionTypes.App, "Calculator", "Calculator");
        Action("terminal", ActionTypes.App, "Terminal", "Terminal");
        Action("vscode", ActionTypes.App, "Visual Studio Code", "VS Code");
        // VirtualBox's installer adds no Start-menu entry here, so it is launched from its standard install folder
        Action("virtualbox", "launch", "%ProgramFiles%\\Oracle\\VirtualBox\\VirtualBox.exe", "VirtualBox");
        Action("documents", "open", "%USERPROFILE%\\Documents", "Documents");
        Action("downloads", "open", "%USERPROFILE%\\Downloads", "Downloads");
        Action("recycle-bin", "launch", "shell:RecycleBinFolder", "Recycle Bin");
        // websites (the user's choice), opened in the default browser
        Action("web-youtube", ActionTypes.Url, "https://www.youtube.com/", "YouTube");
        Action("web-twitch", ActionTypes.Url, "https://www.twitch.tv/", "Twitch");
        Action("web-katsomo", ActionTypes.Url, "https://www.katsomo.fi/", "Katsomo");
        Action("web-x", ActionTypes.Url, "https://x.com/", "X");
        foreach (var (id, label, _, _, _) in sections) Action($"goto-{id}", "viewpoint", id, label);
        Action("lights-cycle", ActionTypes.Lights, "cycle", "Lights");
        // the now-playing display's buttons (the user's request)
        Action("media-play-pause", ActionTypes.Media, "play-pause", "Play / pause");
        Action("media-next", ActionTypes.Media, "next", "Next track");
        // the audio dial's centre: SteelSeries Sonar's output, headset <-> speakers (the user's request, D74)
        Action("audio-toggle-output", ActionTypes.Audio, "toggle-output", "Headset / speakers");
        // the keypad's power key: Windows' own Shut Down dialog (the user's request, D78; it took Calculator's key)
        Action("system-shutdown-dialog", ActionTypes.System, "shutdown-dialog", "Shut down…");

        void Action(string id, string type, string target, string label) => c.Actions.Add(new ActionDef { Id = id, Type = type, Target = target, Label = label });
        string LabelOf(string actionId) => c.Actions.First(z => z.Id == actionId).Label;

        // Content sits on the section models' screens and keys (props.surface names the model node, from the model's
        // manifest; props.region is [left, top, right, bottom] of the screen's usable area). The positions here are
        // only used when a section has no model: roughly where those screens are.
        var s = c.Sections.ToDictionary(x => x.Id);

        // Central command: the apps as icon tiles across the desk's long screen. All eight desk keys are used: four
        // Windows tools on the left, the turns to the other sections on the right. The clock stays in the window.
        var cmd = s["command"];
        for (int i = 0; i < apps.Length; i++)
            cmd.Objects.Add(Tile($"command-{apps[i].id}", $"app-{apps[i].id}", R(-0.14 + (i - 2.5) * 0.283), 0.98, -0.26,
                "SCREEN_COMMAND", new[] { R(i / 6.0), 0, R((i + 1) / 6.0), 1 }, iconOnly: true));   // icons only (the user's choice)
        double back = CommandDistance - Radius;
        // The clock and the now-playing display each get a small monitor on the desk (requested from the user's AI:
        // SCREEN_COMMAND_CLOCK right of the main screen, SCREEN_COMMAND_MEDIA left of it). Until the desk has them, the
        // clock stays in the window and the music display floats left of the main screen, turned toward the seat.
        cmd.Objects.Add(Obj("command-clock", "clock", "", -1.9, 2.1, R(-0.4 + back),
            props: new() { ["surface"] = "SCREEN_COMMAND_CLOCK", ["region"] = new[] { 0, 0, 1, 1 } }));
        var media = Obj("command-media", "nowplaying", "Now playing", -1.34, 0.9, -0.24,
            channels: new() { "media.title", "media.artist", "media.playing", "media.position", "media.duration", "media.volume" },
            props: new() { ["surface"] = "SCREEN_COMMAND_MEDIA", ["region"] = new[] { 0, 0, 1, 1 },
                ["playPause"] = "media-play-pause", ["next"] = "media-next", ["volume"] = true });
        media.RotationY = 15;
        cmd.Objects.Add(media);
        // the audio dial (the user's design, D74): a round flush screen left of the keypad, requested from the user's AI
        // (SCREEN_AUDIO_DIAL). Until the desk has it, the dial lies on the desk where the screen will be, drawing its
        // own glass and outline.
        cmd.Objects.Add(Obj("command-audio-dial", "audiodial", "Audio", -0.68, 0.6535, 0.25,
            channels: new() { "audio.volume", "audio.muted", "audio.output" },
            props: new() { ["surface"] = "SCREEN_AUDIO_DIAL", ["region"] = new[] { 0, 0, 1, 1 }, ["toggle"] = "audio-toggle-output" }));
        // the keys: a 3x3 grid of tiles on the desk's flush keypad screen (v6 model, D56), in props.key order, row by
        // row from the far edge; symbols are the asset pack's own white line icons, so all keys share one style
        var keys = new (string id, string action, string label, string shortLabel, string symbol)[]
        {
            ("key-settings", "app-settings", "Settings", "Settings", "icon-settings.png"),
            ("key-explorer", "app-explorer", "File Explorer", "Explorer", "icon-folder.png"),
            ("key-notepad", "app-notepad", "Notepad", "Notepad", "icon-note.png"),
            ("key-power", "system-shutdown-dialog", "Shut down…", "Power", "icon-power.png"),
            ("nav-development", "goto-development", s["development"].Label, "Development", "icon-development.png"),
            ("nav-monitoring", "goto-monitoring", s["monitoring"].Label, "Monitoring", "icon-monitoring.png"),
            ("nav-entertainment", "goto-entertainment", s["entertainment"].Label, "Entertainment", "icon-entertainment.png"),
            ("nav-archive", "goto-archive", s["archive"].Label, "Archive", "icon-archive.png"),
            // the light switch: a ninth key at the right end, requested from the user's AI. Until the desk has it, the
            // switch lies flat on the tray's free right end (where the config puts it), drawn by the room if the
            // pack has no icon-lights.png yet.
            ("key-lights", "lights-cycle", "Lights", "Lights", "icon-lights.png"),
        };
        for (int key = 0; key < keys.Length; key++)
        {
            var props = new Dictionary<string, object>
            {
                ["surface"] = "SCREEN_KEYPAD", ["key"] = key, ["short"] = keys[key].shortLabel, ["symbol"] = keys[key].symbol,
            };
            if (keys[key].id == "key-lights") props["fallbackSymbol"] = "lightbulb";
            // without the model's manifest the keys stay here: the same grid, lying on the desk
            cmd.Objects.Add(Obj(keys[key].id, "key", keys[key].label, R(-0.14 + (key % 3 - 1) * 0.18), 0.66,
                0.25 + (key / 3 - 1) * 0.18, action: keys[key].action, props: props));
        }

        // Development: four tiles filling the main monitor (no title: the user wanted the room for the icons);
        // a live readout on the second one
        var dev = s["development"];
        var devApps = new[] { "app-claude", "vscode", "terminal", "virtualbox" };   // the user's choice, in this order
        for (int i = 0; i < devApps.Length; i++)
            dev.Objects.Add(Tile($"development-{devApps[i].Replace("app-", "")}", devApps[i], R(-0.56 + (i - 1.5) * 0.267), 1.28, -0.15,
                "SCREEN_DEVELOPMENT_MAIN", new[] { R(i / 4.0), 0.04, R((i + 1) / 4.0), 0.96 }));
        var statItems = new List<Dictionary<string, object>>
        {
            new() { ["label"] = "CPU", ["channel"] = "cpu.total", ["unit"] = "%", ["max"] = 100 },
            new() { ["label"] = "GPU", ["channel"] = "gpu.util", ["unit"] = "%", ["max"] = 100 },
            new() { ["label"] = "RAM", ["channel"] = "mem.used", ["unit"] = "%", ["max"] = 100 },
            new() { ["label"] = "VRAM", ["channel"] = "gpu.mem.used", ["unit"] = "MB", ["maxChannel"] = "gpu.mem.total" },
        };
        dev.Objects.Add(Obj("development-stats", "stats", "System", 0.63, 1.44, -0.16,
            channels: new() { "cpu.total", "gpu.util", "mem.used", "gpu.mem.used", "gpu.mem.total" },
            props: new() { ["surface"] = "SCREEN_DEVELOPMENT_AUX", ["title"] = "System", ["items"] = statItems }));

        // System monitoring: one readout per screen of the wall (no title, the user's choice)
        var mon = s["monitoring"];
        Metric(mon, "metric-cpu", "CPU", "UPPER_1", "cpu.total", "%", 100);
        Metric(mon, "metric-gpu", "GPU", "UPPER_2", "gpu.util", "%", 100);
        Metric(mon, "metric-ram", "RAM", "UPPER_3", "mem.used", "%", 100);
        Metric(mon, "metric-vram", "VRAM", "UPPER_4", "gpu.mem.used", "MB", 0, maxChannel: "gpu.mem.total");
        Metric(mon, "metric-gpu-temp", "GPU temp", "LOWER_1", "gpu.temp", "°C", 100);
        // (CPU temperature needs a kernel driver on Windows and showed only "not available"; the user had it replaced)
        Metric(mon, "metric-gpu-power", "GPU power", "LOWER_2", "gpu.power", "W", 0, maxChannel: "gpu.power.limit");
        Metric(mon, "metric-disk-c", "Disk C:", "LOWER_3", "disk.c.used", "%", 100);
        mon.Objects.Add(Obj("metric-net", "metric", "Network", 0.9, 1.12, -0.03, channels: new() { "net.down", "net.up" },
            props: new() { ["unit"] = "B/s", ["format"] = "rate", ["surface"] = "SCREEN_MONITORING_LOWER_4" }));

        // Entertainment: two rows of three tiles filling the wide screen, apps first, then websites (no title)
        var ent = s["entertainment"];
        var entTiles = new[] { "app-steam", "app-spotify", "web-youtube", "web-twitch", "web-katsomo", "web-x" };
        for (int i = 0; i < entTiles.Length; i++)
        {
            int col = i % 3, row = i / 3;
            double top = row == 0 ? 0.03 : 0.51, bottom = row == 0 ? 0.49 : 0.97;
            ent.Objects.Add(Tile($"entertainment-{entTiles[i].Substring(entTiles[i].IndexOf('-') + 1)}", entTiles[i],
                R(0.14 + (col - 1) * 0.51), row == 0 ? 1.32 : 1.04, -0.15, "SCREEN_ENTERTAINMENT", new[] { R(col / 3.0), top, R((col + 1) / 3.0), bottom }));
        }

        // Archive: three tiles filling the cabinet's screen (no title)
        var arc = s["archive"];
        var arcApps = new[] { "downloads", "recycle-bin", "documents" };
        for (int i = 0; i < arcApps.Length; i++)
            arc.Objects.Add(Tile($"archive-{arcApps[i]}", arcApps[i], R(0.54 + (i - 1) * 0.297), 1.6, -0.11,
                "SCREEN_ARCHIVE", new[] { R(i / 3.0), 0.05, R((i + 1) / 3.0), 0.95 }));
        // the cabinet's four drawers, top first: empty link folders (D53), filled from the settings window
        foreach (var d in DrawerFolders.DefaultDrawers())
            arc.Objects.Add(d);

        c.Monitors.Add(new MonitorSettings { Index = 0, Viewpoint = "command" });
        // the user's choice (D41): the room runs on the main monitor only; the second keeps the normal desktop.
        // Set enabled to true in room.json to bring it back there (it then starts at the monitoring station).
        c.Monitors.Add(new MonitorSettings { Index = 1, Enabled = false, Viewpoint = "monitoring" });
        return c;

        RoomObject Tile(string id, string action, double x, double y, double z, string surface, double[] region, bool iconOnly = false)
        {
            var props = new Dictionary<string, object> { ["surface"] = surface, ["region"] = region };
            if (iconOnly) props["iconOnly"] = true;
            return Obj(id, "app", LabelOf(action), x, y, z, action: action, props: props);
        }
    }


    static void Metric(Section s, string id, string label, string screen, string channel, string unit, double max, string? maxChannel = null)
    {
        var props = new Dictionary<string, object> { ["unit"] = unit, ["surface"] = "SCREEN_MONITORING_" + screen };
        if (max > 0) props["max"] = max;
        var channels = new List<string> { channel };
        if (maxChannel != null) { props["maxChannel"] = maxChannel; channels.Add(maxChannel); }
        int col = screen[^1] - '1';
        s.Objects.Add(Obj(id, "metric", label, R(-0.9 + col * 0.6), screen.StartsWith("UPPER") ? 1.79 : 1.12, -0.03, channels: channels, props: props));
    }
    static RoomObject Obj(string id, string type, string label, double x, double y, double z, string? action = null,
        double scale = 1, List<string>? channels = null, Dictionary<string, object>? props = null) => new()
    {
        Id = id, Type = type, Label = label, Position = new[] { x, y, z }, Action = action, Scale = scale,
        Channels = channels ?? new(),
        Props = (props ?? new()).ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value)),
    };

    static double R(double v) => Math.Round(v, 3);
}
