using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using NexusDesktop.Core;
using NexusDesktop.Core.Actions;
using NexusDesktop.Core.Config;
using NexusDesktop.Core.Input;
using NexusDesktop.Core.Lifecycle;
using NexusDesktop.Core.Logging;
using NexusDesktop.Core.SkyEvents;
using NexusDesktop.Core.Telemetry;
using NexusDesktop.Host.Bridge;
using NexusDesktop.Host.Diagnostics;
using NexusDesktop.Host.Feeds;
using NexusDesktop.Host.Input;
using NexusDesktop.Host.Lifecycle;
using NexusDesktop.Host.Rendering;
using NexusDesktop.Host.SkyEvents;
using NexusDesktop.Windows.Desktop;
using NexusDesktop.Windows.Input;
using NexusDesktop.Windows.Launching;
using NexusDesktop.Windows.Telemetry;
using static NexusDesktop.Windows.Native.Win32;

namespace NexusDesktop.Host;

/// <param name="NoCommandStart">--no-command-start: ignore input.startInCommandMode (test runs that must not take over the screen).</param>
/// <param name="PerUserData">No --data: the copy that uses the user's own settings, the only one that may start with Windows.</param>
/// <param name="Autostart">--autostart: started by Windows at sign-in (only logged).</param>
internal sealed record HostOptions(AppPaths Paths, bool Dev, bool NoCommandStart = false, bool PerUserData = false, bool Autostart = false);

/// <summary>
/// Composition root: a hidden window that owns every component, the tray icon and the global hotkeys,
/// and routes Windows messages (raw input, hotkeys, Explorer restart, power, lock, display changes).
/// </summary>
internal sealed class AppHost : Form
{
    const int HotkeyCommand = 1, HotkeyKill = 2, HotkeySettings = 3;

    readonly HostOptions _opt;
    readonly ConfigStore _store;
    readonly TelemetryHub _telemetry = new();
    readonly System.Windows.Forms.Timer _telemetryTimer = new() { Interval = 250 };
    readonly System.Windows.Forms.Timer _displaySettle = new() { Interval = DisplayChangeGate.SettleMs };
    readonly DisplayChangeGate _displayGate = new();
    RoomConfig _config;
    ActionDispatcher _actions;
    RendererHost _renderer;
    BridgeHost _bridge;
    FeedService _feeds;
    RawMouseInput _input;
    InputForwarder _forwarder;
    LifecycleManager _lifecycle;
    ControlPipe _pipe;
    SkyEventService _sky;
    NotifyIcon _tray;
    ToolStripMenuItem _pauseItem;
    IntPtr _displayNotify;
    int _taskbarCreatedMsg;
    bool _exiting;
    string _commandHotkeyText = "none";

    public AppHost(HostOptions opt)
    {
        _opt = opt;
        _store = new ConfigStore(opt.Paths.RoomConfig);
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None;
    }

    public void Start()
    {
        _ = Handle; // create the hidden window
        Log.Info($"Nexus Desktop starting, pid {Environment.ProcessId}, Windows {Environment.OSVersion.Version}, dev={_opt.Dev}");
        Log.Info($"config: {_opt.Paths.RoomConfig}; data: {_opt.Paths.DataDir}");
        if (_opt.PerUserData)
        {
            if (StartupEntry.MigrateFromRunValue(Environment.ProcessPath) is string moved) Log.Info(moved);   // D80
            Log.Info($"start with Windows: {(StartupEntry.IsEnabled(Environment.ProcessPath) ? "on" : "off")}{(_opt.Autostart ? "; this start came from Windows" : "")}");
        }
        for (int i = 0; i < Screen.AllScreens.Length; i++) Log.Info($"monitor {i}: {Screen.AllScreens[i].DeviceName} {Screen.AllScreens[i].Bounds} primary={Screen.AllScreens[i].Primary}");

        var load = _store.Load();
        _config = load.Config;
        Log.Info($"config loaded from {load.Source}");
        foreach (var p in load.Problems) Log.Warn("config: " + p);

        _actions = new ActionDispatcher(new ShellLauncher());
        _actions.SetConfig(_config);
        IconCache.Refresh(_config, _opt.Paths.IconsDir, _opt.Paths.AssetsDir, CustomIconsDir);

        _telemetry.AddSource(new CpuSource());
        _telemetry.AddSource(new MemorySource());
        _telemetry.AddSource(new NvidiaGpuSource());
        _telemetry.AddSource(new DiskSource());
        _telemetry.AddSource(new NetworkSource());
        _telemetry.AddSource(new MediaSource());
        _telemetry.AddSource(new NexusDesktop.Windows.Audio.AudioSource());
        _telemetry.Publish = (monitor, reading) =>
        {
            var v = _renderer.Views.FirstOrDefault(x => x.Index == monitor);
            if (v != null) BridgeHost.SendTelemetry(v, reading);
        };
        _telemetryTimer.Tick += (_, _) => { _telemetry.Tick(); if (!_telemetry.HasWork) _telemetryTimer.Stop(); };
        _displaySettle.Tick += (_, _) => OnDisplaysSettled();

        var rendererFolder = RendererFolder.Resolve(Path.Combine(AppContext.BaseDirectory, "renderer"));
        if (rendererFolder.Problem != null) Log.Error(rendererFolder.Problem);
        _renderer = new RendererHost(rendererFolder.Dir, _opt.Paths.WebViewDataDir, _opt.Paths.AssetsDir, _opt.Paths.IconsDir);
        _bridge = new BridgeHost(_actions, _telemetry, () => _config,
            new LightModeStore(Path.Combine(_opt.Paths.DataDir, "light-mode.txt")),
            new HudLayoutStore(Path.Combine(_opt.Paths.DataDir, "hud-layout.json")), () => _renderer.Views);
        _renderer.MessageReceived = _bridge.OnMessage;
        // the rare sky events (D84/D85): scheduled and timed here, generated and drawn by the pages
        _sky = new SkyEventService(Path.Combine(_opt.Paths.DataDir, "sky-events.json"), () => _renderer.Views, () => _config);
        _bridge.SkyEventInfoReceived = _sky.OnInfo;
        _renderer.CommandWindowClosed = () => _lifecycle.SetCommandMonitor(null);
        _bridge.ExitCommandModeRequested = () => _lifecycle.SetCommandMonitor(null);
        _bridge.PageReady = v =>
        {
            _telemetry.RemoveSubscriber(v.Index); v.StateApplied = false; _renderer.RestoreCommandMode(v);
            foreach (var json in _feeds.CurrentJson()) v.Post(json);   // the holograms' current data
            _sky.SendTo(v);
            _ = _lifecycle.EvaluateAsync(); MaybeStartInCommandMode();
        };
        _bridge.OpenSettingsRequested = ShowSettings;
        // the window holograms' live data (D54): polled while a room page is loaded
        _feeds = new FeedService(() => _config, _opt.Paths.DataDir, () => _renderer.Views.Any(v => v.PageReady));
        _feeds.Changed = json => { foreach (var v in _renderer.Views.Where(v => v.PageReady)) v.Post(json); };
        _bridge.OpenFeedItemRequested = (panel, index) => _feeds.Open(panel, index);
        _bridge.MediaVolumeRequested = NexusDesktop.Windows.Telemetry.SpotifyAudio.Request;
        _bridge.AudioVolumeRequested = NexusDesktop.Windows.Audio.DialVolume.Request;
        _bridge.MediaSeekRequested = NexusDesktop.Windows.Telemetry.MediaControl.Seek;
        _startCommandPending = _config.Input.StartInCommandMode && !_opt.NoCommandStart;

        _input = new RawMouseInput(Handle);
        _forwarder = new InputForwarder(_renderer);
        _lifecycle = new LifecycleManager(_renderer, _telemetry, _input, _forwarder, () => _config, Handle)
        {
            TelemetryDemandChanged = () => { if (_telemetry.HasWork && !_telemetryTimer.Enabled) _telemetryTimer.Start(); },
            GaveUp = reason => Notify("Nexus Desktop paused", $"{char.ToUpper(reason[0])}{reason[1..]}. The normal desktop is shown. Use the tray menu to resume.", ToolTipIcon.Warning),
        };

        CreateTray();
        RegisterHotkeys();
        _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");
        WTSRegisterSessionNotification(Handle, 0);
        var g = GUID_CONSOLE_DISPLAY_STATE;
        _displayNotify = RegisterPowerSettingNotification(Handle, ref g, 0);

        if (load.Problems.Count > 0)
            Notify("Nexus Desktop: config problem", load.Source == ConfigSource.File ? load.Problems[0] : $"{load.Problems[0]} (see the log for details)", ToolTipIcon.Warning);

        if (rendererFolder.Problem != null) Notify("Nexus Desktop cannot show the room", rendererFolder.Problem, ToolTipIcon.Error);

        if (_opt.Dev) { _pipe = new ControlPipe(this, HandleDevCommandAsync); _pipe.Start(); }
        _lifecycle.Start();
        _sky.Start();
    }

    // ------------------------------------------------------------------ tray and hotkeys

    void CreateTray()
    {
        _tray = new NotifyIcon { Icon = SystemIcons.Application, Text = "Nexus Desktop", Visible = true };
        var menu = new ContextMenuStrip();
        menu.Items.Add("Command mode", null, (_, _) => ToggleCommandMode());
        menu.Items.Add("Settings…", null, (_, _) => ShowSettings());
        _pauseItem = new ToolStripMenuItem("Pause room (show normal desktop)", null, (_, _) => TogglePause());
        menu.Items.Add(_pauseItem);
        menu.Items.Add(SkyEventMenu());
        if (_opt.PerUserData)
        {
            // D69: per-user, off until switched on here; the tick is read from Windows each time the menu opens, so a
            // change in Task Manager shows too
            var startItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => SetStartWithWindows(!StartupEntry.IsEnabled(Environment.ProcessPath)));
            menu.Opening += (_, _) => startItem.Checked = StartupEntry.IsEnabled(Environment.ProcessPath);
            menu.Items.Add(startItem);
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Reload room config", null, (_, _) => _ = ReloadConfigAsync());
        menu.Items.Add("Open config folder", null, (_, _) => OpenFolder(_opt.Paths.ConfigDir));
        menu.Items.Add("Open log folder", null, (_, _) => OpenFolder(_opt.Paths.LogDir));
        menu.Items.Add("Reset room to defaults…", null, (_, _) => _ = ResetConfigAsync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApp("tray menu"));
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ToggleCommandMode();
    }

    /// <summary>The tray's "Sky event" submenu (D84/D89): showcases, and the switches. Filled each time it opens.</summary>
    ToolStripMenuItem SkyEventMenu()
    {
        var root = new ToolStripMenuItem("Sky event");
        root.DropDownItems.Add("-");   // a placeholder, so the arrow shows; replaced when it opens
        root.DropDownOpening += (_, _) =>
        {
            var items = root.DropDownItems;
            items.Clear();
            var cur = _sky.Current;
            var last = cur == null && _sky.State.History.Count > 0 ? _sky.State.History[^1] : null;
            items.Add(new ToolStripMenuItem(_sky.StatusText()) { Enabled = false });
            items.Add(new ToolStripSeparator());
            items.Add(new ToolStripMenuItem("Start a showcase", null, (_, _) => StartShowcase(null)));
            items.Add(new ToolStripMenuItem("Start from seed…", null, (_, _) => StartShowcaseFromSeed()));
            if (last != null) items.Add(new ToolStripMenuItem($"Replay the last event (seed {last.Seed})", null, (_, _) => StartShowcase(last.Seed, last.Options)));
            if (cur != null) items.Add(new ToolStripMenuItem($"Cancel the {(cur.Showcase ? "showcase" : "event")} (seed {cur.Seed})", null, (_, _) => _sky.Cancel(" from the tray")));
            items.Add(new ToolStripSeparator());
            var natural = new ToolStripMenuItem("Natural events", null, (_, _) => _sky.SetNatural(_sky.State.NaturalOff)) { Checked = !_sky.State.NaturalOff };
            natural.ToolTipText = "Rare events by themselves, every 8 to 16 hours of desktop time. Off: a running one still finishes.";
            items.Add(natural);
            var skip = new ToolStripMenuItem("Showcase skips the lead-in", null, (_, _) => _sky.SetShowcaseSkipsLeadIn(!_sky.State.ShowcaseSkipsLeadIn)) { Checked = _sky.State.ShowcaseSkipsLeadIn };
            skip.ToolTipText = "Start a showcase just before the star appears, without the two minutes of glitches first.";
            items.Add(skip);
        };
        return root;
    }

    void StartShowcase(int? seed, SkyEventOptions options = null)
    {
        try { _sky.StartShowcase(seed, options, from: " from the tray"); }
        catch (Exception ex) when (ex is ArgumentException) { Notify("Sky event", ex.Message, ToolTipIcon.Warning); }
    }

    void StartShowcaseFromSeed()
    {
        var last = _sky.Current?.Seed ?? (_sky.State.History.Count > 0 ? _sky.State.History[^1].Seed : (int?)null);
        var text = Settings.TextPrompt.Ask(null, "Sky event", "Seed (a whole number from 1 to 2000000000):", last?.ToString(CultureInfo.InvariantCulture));
        if (text == null) return;
        if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seed) && seed > 0) StartShowcase(seed);
        else Notify("Sky event", $"\"{text.Trim()}\" is not a seed: a whole number from 1 to 2000000000.", ToolTipIcon.Warning);
    }

    void RegisterHotkeys()
    {
        if (Hotkey.TryParse(_config.Input.CommandHotkey, out var cmd))
        {
            if (RegisterHotKey(Handle, HotkeyCommand, cmd.Modifiers | 0x4000 /* MOD_NOREPEAT */, cmd.VirtualKey)) _commandHotkeyText = cmd.Text;
            else Log.Warn($"command-mode hotkey {cmd.Text} is taken by another program; use the tray menu or change input.commandHotkey");
        }
        if (Hotkey.TryParse(_config.Input.KillHotkey, out var kill) && RegisterHotKey(Handle, HotkeyKill, kill.Modifiers | 0x4000, kill.VirtualKey))
            Log.Info($"hotkeys: command mode = {_commandHotkeyText}, exit = {kill.Text}");
        else Log.Warn($"exit hotkey {_config.Input.KillHotkey} could not be registered; the tray menu still works");
        if (Hotkey.TryParse(_config.Input.SettingsHotkey, out var set) && RegisterHotKey(Handle, HotkeySettings, set.Modifiers | 0x4000, set.VirtualKey))
            Log.Info($"hotkeys: settings = {set.Text}");
        else Log.Warn($"settings hotkey {_config.Input.SettingsHotkey} could not be registered; use the tray menu or Ctrl+, in command mode");
        if (_tray != null) _tray.Text = $"Nexus Desktop – {_commandHotkeyText}: command mode";
    }

    string CustomIconsDir => Path.Combine(_opt.Paths.DataDir, "custom-icons");
    Settings.SettingsForm _settings;

    /// <summary>The settings window (tray menu, or Ctrl+, in the room). One at a time.</summary>
    void ShowSettings()
    {
        if (_settings is { IsDisposed: false }) { _settings.WindowState = FormWindowState.Normal; _settings.Activate(); return; }
        _settings = new Settings.SettingsForm(() => _config, ModelScreens(), _store, _opt.Paths.IconsDir, CustomIconsDir, _opt.Paths.AssetsDir, ApplySettingsAsync, _sky);
        _settings.FormClosed += (_, _) => _settings = null;
        _settings.Show();
        _settings.Activate();
    }

    /// <summary>Every SCREEN_* node of the configured sections' models, from &lt;section&gt;-manifest.json.</summary>
    List<(string, string, double, double)> ModelScreens()
    {
        var list = new List<(string, string, double, double)>();
        foreach (var s in _config.Sections)
        {
            var file = Path.Combine(_opt.Paths.AssetsDir, $"{s.Id}-manifest.json");
            if (!File.Exists(file)) continue;
            try { foreach (var (node, w, h) in ScreenShortcuts.ReadManifest(File.ReadAllText(file))) list.Add((s.Id, node, w, h)); }
            catch (Exception ex) { Log.Warn($"{Path.GetFileName(file)}: screens not read ({ex.Message})"); }
        }
        return list;
    }

    /// <summary>The settings window saved room.json: use it, and reload the room pages (the windows stay as they are).</summary>
    Task ApplySettingsAsync(RoomConfig c)
    {
        _config = c;
        _actions.SetConfig(_config);
        _feeds.ConfigChanged();
        IconCache.Refresh(_config, _opt.Paths.IconsDir, _opt.Paths.AssetsDir, CustomIconsDir);
        foreach (var v in _renderer.Views.Where(v => v.Controller != null)) _renderer.ReloadView(v);
        Log.Info("config saved from the settings window; room reloading");
        return Task.CompletedTask;
    }

    bool _startCommandPending;
    const long StartCommandWindowMs = 60_000;

    /// <summary>input.startInCommandMode: on the first room page after start-up, open command mode on the main monitor
    /// (or the first monitor that has the room). Skipped if the room first loads more than a minute after start.</summary>
    void MaybeStartInCommandMode()
    {
        if (!_startCommandPending) return;
        _startCommandPending = false;
        if (Log.Ms > StartCommandWindowMs) { Log.Info("start in command mode: skipped (room loaded late)"); return; }
        if (_lifecycle.CommandMonitor != null) return;
        bool On(int i) => _config.Monitors.FirstOrDefault(m => m.Index == i)?.Enabled ?? true;
        var screens = Screen.AllScreens;
        int idx = Array.FindIndex(screens, sc => sc.Primary);
        if (idx < 0 || !On(idx)) idx = Enumerable.Range(0, screens.Length).FirstOrDefault(On, -1);
        if (idx < 0) return;
        Log.Info($"start in command mode on monitor {idx}");
        _lifecycle.SetCommandMonitor(idx);
    }

    void ToggleCommandMode()
    {
        if (_lifecycle.CommandMonitor != null) { _lifecycle.SetCommandMonitor(null); return; }
        var cur = Cursor.Position;
        int idx = Array.FindIndex(Screen.AllScreens, s => s.Bounds.Contains(cur));
        // the cursor's monitor if the room runs there, otherwise the first monitor that has the room
        bool On(int i) => _config.Monitors.FirstOrDefault(m => m.Index == i)?.Enabled ?? true;
        if (idx < 0 || !On(idx))
        {
            int first = Enumerable.Range(0, Screen.AllScreens.Length).FirstOrDefault(On, -1);
            if (first < 0) return;   // the room is on no monitor
            idx = first;
        }
        _lifecycle.SetCommandMonitor(idx);
    }

    void TogglePause()
    {
        _lifecycle.SetPaused(!_lifecycle.Paused);
        _pauseItem.Text = _lifecycle.Paused ? "Resume room" : "Pause room (show normal desktop)";
    }

    /// <summary>Start with Windows on or off (D69; a sign-in task since D80); only the copy that uses the user's own settings offers it.</summary>
    string SetStartWithWindows(bool on)
    {
        if (!_opt.PerUserData) return "not offered: this copy runs with --data";
        try
        {
            if (on) StartupEntry.Enable(Environment.ProcessPath); else StartupEntry.Disable();
            var state = StartupEntry.Describe();
            Log.Info($"start with Windows switched {(on ? "on" : "off")} ({state})");
            return state;
        }
        catch (Exception ex)
        {
            Log.Error("start with Windows: could not change the entry", ex);
            _tray?.ShowBalloonTip(5000, "Nexus Desktop", "Could not change the startup entry: " + ex.Message, ToolTipIcon.Warning);
            return "failed: " + ex.Message;
        }
    }

    async Task ReloadConfigAsync()
    {
        var load = _store.Load();
        if (load.Source != ConfigSource.File)
        {
            Notify("Room config not reloaded", load.Problems.FirstOrDefault() ?? "room.json is invalid", ToolTipIcon.Warning);
            foreach (var p in load.Problems) Log.Warn("config: " + p);
            return;
        }
        _config = load.Config;
        _actions.SetConfig(_config);
        _feeds.ConfigChanged();
        IconCache.Refresh(_config, _opt.Paths.IconsDir, _opt.Paths.AssetsDir, CustomIconsDir);
        Log.Info("config reloaded");
        await _lifecycle.RebuildAsync("config reloaded");
    }

    async Task ResetConfigAsync()
    {
        if (MessageBox.Show("Replace room.json with the built-in default room?\n\nYour current file is kept as room.json.before-reset-<date>.",
                "Nexus Desktop", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        _config = _store.ResetToDefaults();
        _actions.SetConfig(_config);
        _feeds.ConfigChanged();
        IconCache.Refresh(_config, _opt.Paths.IconsDir, _opt.Paths.AssetsDir, CustomIconsDir);
        Log.Info("config reset to defaults");
        await _lifecycle.RebuildAsync("config reset");
    }

    static void OpenFolder(string dir)
    {
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true })?.Dispose();
    }

    void Notify(string title, string text, ToolTipIcon icon)
    {
        if (_tray == null) return;
        _tray.BalloonTipTitle = title;
        _tray.BalloonTipText = text.Length > 250 ? text[..250] + "…" : text;
        _tray.BalloonTipIcon = icon;
        _tray.ShowBalloonTip(8000);
    }

    // ------------------------------------------------------------------ window messages

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_INPUT:
                if (_input != null && _input.TryRead(m.LParam, out var e)) _forwarder.OnMouse(e);
                break;
            case WM_HOTKEY:
                if ((int)m.WParam == HotkeyCommand) ToggleCommandMode();
                else if ((int)m.WParam == HotkeyKill) ExitApp("exit hotkey");
                else if ((int)m.WParam == HotkeySettings) ShowSettings();
                return;
            case WM_POWERBROADCAST:
                if ((int)m.WParam == PBT_APMSUSPEND) Log.Info("power: system suspending");
                else if ((int)m.WParam == PBT_APMRESUMEAUTOMATIC) { Log.Info("power: resumed"); _lifecycle?.RequestEvaluate(); }
                else if ((int)m.WParam == PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
                {
                    var s = Marshal.PtrToStructure<POWERBROADCAST_SETTING>(m.LParam);
                    if (s.PowerSetting == GUID_CONSOLE_DISPLAY_STATE && _lifecycle != null)
                    {
                        bool off = s.Data == 0;
                        if (off != _lifecycle.DisplaysOff) { Log.Info(off ? "displays off" : "displays on"); _lifecycle.DisplaysOff = off; _lifecycle.RequestEvaluate(); }
                    }
                }
                break;
            case WM_WTSSESSION_CHANGE:
                if (_lifecycle != null && (int)m.WParam is WTS_SESSION_LOCK or WTS_SESSION_UNLOCK)
                {
                    _lifecycle.SessionLocked = (int)m.WParam == WTS_SESSION_LOCK;
                    Log.Info(_lifecycle.SessionLocked ? "session locked" : "session unlocked");
                    _lifecycle.RequestEvaluate();
                }
                break;
            case WM_DISPLAYCHANGE:
                // D72: notices come in bursts; rebuild once they settle, and not again for a repeat of the same screens
                Log.Info($"display configuration changed: {DescribeScreens()}");
                _displaySettle.Stop(); _displaySettle.Start();
                break;
            default:
                if (_taskbarCreatedMsg != 0 && m.Msg == _taskbarCreatedMsg)
                {
                    Log.Info("TaskbarCreated (Explorer started)");
                    if (_tray != null) { _tray.Visible = false; _tray.Visible = true; } // re-add the tray icon to the new taskbar
                    _lifecycle?.RequestEvaluate();
                }
                break;
        }
        base.WndProc(ref m);
    }

    void OnDisplaysSettled()
    {
        _displaySettle.Stop();
        if (_lifecycle == null || _exiting) return;
        var screens = DescribeScreens();
        if (_displayGate.ShouldRebuild(screens, Log.Ms))
        {
            Log.Info("display change settled: rebuilding");
            _ = _lifecycle.RebuildAsync("display change");
        }
        else Log.Info(FormattableString.Invariant($"display change settled: screens as rebuilt {_displayGate.SecondsSinceRebuild(Log.Ms):0.0} s ago; not rebuilding again"));
    }

    /// <summary>Every screen's name, position, size, scale and primary flag: equal text means nothing the room depends on changed.</summary>
    static string DescribeScreens() => string.Join("; ", Screen.AllScreens.Select(s =>
    {
        var b = s.Bounds;
        uint dpi = GetDpiForMonitor(MonitorFromPoint(new POINT { X = b.X + b.Width / 2, Y = b.Y + b.Height / 2 }, 2), 0, out var dx, out _) == 0 ? dx : 0;
        return $"{s.DeviceName.TrimStart('\\', '.')} {b.X},{b.Y} {b.Width}x{b.Height} {dpi}dpi{(s.Primary ? " primary" : "")}";
    }));

    protected override void SetVisibleCore(bool value) => base.SetVisibleCore(false); // never show the host window

    public void ExitApp(string reason)
    {
        if (_exiting) return;
        _exiting = true;
        Log.Info($"exit ({reason})");
        try
        {
            _pipe?.Stop();
            _telemetryTimer.Stop();
            _displaySettle.Stop();
            _feeds?.Dispose();
            _sky?.Dispose();
            _lifecycle?.Dispose();
            _input?.Dispose();
            UnregisterHotKey(Handle, HotkeyCommand);
            UnregisterHotKey(Handle, HotkeyKill);
            UnregisterHotKey(Handle, HotkeySettings);
            WTSUnRegisterSessionNotification(Handle);
            if (_displayNotify != IntPtr.Zero) UnregisterPowerSettingNotification(_displayNotify);
            _renderer?.Dispose();
            DesktopAttachment.Repaint();
            Log.Info("after exit: " + DesktopAttachment.Describe());
        }
        catch (Exception ex) { Log.Error("error during exit", ex); }
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        Application.ExitThread();
    }

    // ------------------------------------------------------------------ dev control pipe

    async Task<string> HandleDevCommandAsync(string cmd)
    {
        var p = cmd.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (p.Length == 0) return "empty";
        Log.Debug($"dev command: {cmd}");
        MonitorView View(int argIndex) => _renderer.Views.FirstOrDefault(v => v.Index == (p.Length > argIndex ? int.Parse(p[argIndex]) : 0))
                                          ?? throw new InvalidOperationException("no such view (renderer unloaded?)");
        switch (p[0])
        {
            case "status":
                return JsonSerializer.Serialize(new
                {
                    loaded = _renderer.Loaded, layout = _renderer.Target?.Layout.ToString(),
                    decision = _lifecycle.LastDecision?.Reason, gaming = _lifecycle.LastGaming,
                    paused = _lifecycle.Paused, lockedOut = _lifecycle.LockedOut, commandMonitor = _lifecycle.CommandMonitor,
                    rawInput = _input.Registered, telemetryPolling = _telemetryTimer.Enabled, hotkey = _commandHotkeyText,
                    views = _renderer.Views.Select(v => new { v.Index, state = v.State.ToString(), v.Suspended, v.PageReady, hwnd = $"0x{v.Handle:X}", pid = v.BrowserProcessId }),
                });
            case "describe": return DesktopAttachment.Describe();
            case "gaming": _lifecycle.GamingOverride = Enum.Parse<GamingOverride>(p[1], true); await _lifecycle.EvaluateAsync(); return "ok";
            case "pause": TogglePause(); return $"paused={_lifecycle.Paused}";
            case "autostart": // autostart on|off|status : the start-with-Windows entry (D69)
                if (p.Length > 1 && p[1] == "on") return SetStartWithWindows(true);
                if (p.Length > 1 && p[1] == "off") return SetStartWithWindows(false);
                return $"{StartupEntry.Describe()}; enabled for this exe: {StartupEntry.IsEnabled(Environment.ProcessPath)}; offered: {_opt.PerUserData}";
            case "command": _lifecycle.SetCommandMonitor(p.Length > 1 && p[1] != "off" ? int.Parse(p[1]) : null); return "ok";
            case "reload-config": await ReloadConfigAsync(); return "ok";
            case "settings": ShowSettings(); if (p.Length > 1) _settings.SelectScreen(int.Parse(p[1])); return "ok";
            case "settings-shot": if (_settings == null) return "settings window not open"; _settings.SaveImage(p[1]); return "ok";
            case "settings-close": _settings?.Close(); return "ok";
            case "settings-row": _settings?.SelectRow(int.Parse(p[1])); return "ok";
            case "rebuild": await _lifecycle.RebuildAsync("dev command"); return "ok";
            case "stats": return await _bridge.RequestDiagnosticsAsync(View(1), "stats");
            case "where": return await _bridge.RequestDiagnosticsAsync(View(1), "where");
            case "dev": // dev <monitor> <json-ish command> e.g. dev 0 viewpoint monitoring
                View(1).Post(JsonSerializer.Serialize(new { type = "dev", cmd = p[2], arg = p.Length > 3 ? string.Join(' ', p.Skip(3)) : null }));
                return "ok";
            case "click": // click <monitor> <x> <y> : synthetic pointer through the bridge (no real mouse)
                {
                    var v = View(1);
                    int x = int.Parse(p[2]), y = int.Parse(p[3]);
                    foreach (var (k, b) in new[] { ("move", 0), ("down", 1), ("up", 0) })
                        v.Post(JsonSerializer.Serialize(new { type = "pointer", e = k, x, y, b, d = 0 }));
                    return "ok";
                }
            case "eval": return await View(1).Controller.CoreWebView2.ExecuteScriptAsync(string.Join(' ', p.Skip(2)));
            case "capture": // capture <monitor> <png path> : image of the room page only (no other windows)
                {
                    var path = Path.GetFullPath(string.Join(' ', p.Skip(2)));
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using (var fs = File.Create(path))
                        await View(1).Controller.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, fs);
                    return path;
                }
            case "netlog": // netlog <monitor> : log the browser's reason for every failed request from now on
                {
                    var core = View(1).Controller.CoreWebView2;
                    await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
                    core.GetDevToolsProtocolEventReceiver("Network.loadingFailed").DevToolsProtocolEventReceived += (_, e) => Log.Warn("net failed: " + e.ParameterObjectAsJson);
                    return "ok";
                }
            case "send-raw": // send-raw <monitor> <json> : test the host's validation of renderer messages
                _bridge.OnMessage(View(1), string.Join(' ', p.Skip(2)));
                return "ok";
            case "kill-renderer": // kill the page's renderer process to test crash recovery
                {
                    var v = View(1);
                    var infos = v.Controller.CoreWebView2.Environment.GetProcessInfos(); // includes all views' processes
                    var renderers = infos.Where(i => i.Kind == Microsoft.Web.WebView2.Core.CoreWebView2ProcessKind.Renderer).Select(i => i.ProcessId).ToList();
                    if (renderers.Count == 0) return "no renderer process found";
                    int pid = p.Length > 2 ? int.Parse(p[2]) : renderers[0];
                    Process.GetProcessById(pid).Kill();
                    return $"killed renderer pid {pid} (renderers: {string.Join(",", renderers)})";
                }
            case "sky-event": return _sky.Command(p);
            case "log": return string.Join("\n", Log.Tail(p.Length > 1 ? int.Parse(p[1]) : 20));
            case "exit": BeginInvoke(new Action(() => ExitApp("dev command"))); return "ok";
            default: return "unknown command";
        }
    }
}
