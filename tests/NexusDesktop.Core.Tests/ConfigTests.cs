using System.Text.Json;
using NexusDesktop.Core.Config;
using NexusDesktop.Core.Input;

namespace NexusDesktop.Core.Tests;

public class HotkeyTests
{
    [Theory]
    [InlineData("Ctrl+Alt+Shift+Space", Hotkey.ModControl | Hotkey.ModAlt | Hotkey.ModShift, 0x20u)]
    [InlineData("ctrl + alt + q", Hotkey.ModControl | Hotkey.ModAlt, (uint)'Q')]
    [InlineData("Win+F12", Hotkey.ModWin, 0x7Bu)]
    public void Parses_valid_hotkeys(string text, uint mods, uint vk)
    {
        Assert.True(Hotkey.TryParse(text, out var h));
        Assert.Equal(mods, h.Modifiers);
        Assert.Equal(vk, h.VirtualKey);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Space")]            // no modifier: would swallow the key system-wide
    [InlineData("Ctrl+A+B")]         // two keys
    [InlineData("Ctrl+Banana")]
    [InlineData("Ctrl+Alt")]         // no key
    public void Rejects_invalid_hotkeys(string text) => Assert.False(Hotkey.TryParse(text, out _));
}

public class ConfigValidatorTests
{
    [Fact]
    public void Default_room_is_valid() => Assert.Empty(ConfigValidator.Validate(DefaultRoom.Create()));

    [Fact]
    public void Default_room_keeps_the_user_seated_in_the_centre()
    {
        var c = DefaultRoom.Create();
        Assert.All(c.Viewpoints, v => Assert.Equal(c.Viewpoints[0].Position, v.Position));
        Assert.Equal(0, c.Viewpoints[0].Position[0]);
        Assert.Equal(0, c.Viewpoints[0].Position[2]);
        // the sections stand on a ring around the seat; only the main desk stands closer, like a desk you sit at
        double Dist(Section s) => Math.Round(Math.Sqrt(s.Origin[0] * s.Origin[0] + s.Origin[2] * s.Origin[2]), 2);
        Assert.Single(c.Sections.Where(s => s.Id != "command").Select(Dist).Distinct());
        var command = c.Sections.Single(s => s.Id == "command");
        Assert.InRange(Dist(command), 1.0, Dist(c.Sections.First(s => s.Id != "command")) - 0.5);
        // every viewpoint still looks at its section's direction; for the command desk, at the model's middle (its
        // own X = -0.14: the origin is shifted right by that so the monitor and keypad are straight ahead, D57)
        foreach (var s in c.Sections)
        {
            var v = c.Viewpoints.Single(x => x.Id == s.Viewpoint);
            double x = s.Origin[0] - (s.Id == "command" ? 0.14 : 0);
            Assert.Equal(Math.Atan2(x, -s.Origin[2]), Math.Atan2(v.Target[0], -v.Target[2]), 3);
        }
    }

    [Fact]
    public void Default_room_keeps_the_command_clock_in_front_of_the_window()
    {
        var c = DefaultRoom.Create();
        var command = c.Sections.Single(s => s.Id == "command");
        var clock = command.Objects.Single(o => o.Id == "command-clock");
        Assert.Equal(-3.9, command.Origin[2] + clock.Position[2], 3);   // world z, unchanged by the desk's distance
    }

    [Fact]
    public void Default_room_survives_a_json_round_trip()
    {
        var json = JsonSerializer.Serialize(DefaultRoom.Create(), ConfigStore.Json);
        var back = JsonSerializer.Deserialize<RoomConfig>(json, ConfigStore.Json);
        Assert.Empty(ConfigValidator.Validate(back));
        Assert.Equal(DefaultRoom.Create().Sections.Sum(s => s.Objects.Count), back!.Sections.Sum(s => s.Objects.Count));
    }

    [Fact]
    public void Reports_duplicate_ids_and_dangling_references()
    {
        var c = DefaultRoom.Create();
        c.Actions.Add(new ActionDef { Id = c.Actions[0].Id, Type = "launch", Target = "x.exe" });
        c.Sections[0].Objects[0].Action = "does-not-exist";
        c.Sections[1].Objects.Add(new RoomObject { Id = c.Sections[0].Objects[1].Id, Type = "console" });
        c.Monitors.Add(new MonitorSettings { Index = 5, Viewpoint = "nowhere" });
        var e = ConfigValidator.Validate(c);
        Assert.Contains(e, x => x.Contains("used more than once") && x.Contains("action"));
        Assert.Contains(e, x => x.Contains("unknown action 'does-not-exist'"));
        Assert.Contains(e, x => x.Contains("unique in the whole room"));
        Assert.Contains(e, x => x.Contains("unknown viewpoint 'nowhere'"));
    }

    [Theory]
    [InlineData("url", "file:///C:/Windows/System32/cmd.exe")]
    [InlineData("url", "javascript:alert(1)")]
    [InlineData("viewpoint", "missing")]
    [InlineData("shell", "cmd.exe")]
    [InlineData("launch", "")]
    public void Rejects_bad_actions(string type, string target)
    {
        var c = DefaultRoom.Create();
        c.Actions.Add(new ActionDef { Id = "bad", Type = type, Target = target });
        Assert.Contains(ConfigValidator.Validate(c), x => x.Contains("action 'bad'"));
    }

    [Fact]
    public void Rejects_bad_numbers_and_vectors()
    {
        var c = DefaultRoom.Create();
        c.Viewpoints[0].Position = new double[] { 0, double.NaN, 0 };
        c.Sections[0].Origin = new double[] { 1, 2 };
        c.Sections[0].Objects[0].Scale = 0;
        c.Performance.MaxFps = 1000;
        c.Performance.AmbientFps = 1;
        c.Input.KillHotkey = c.Input.CommandHotkey;
        var e = ConfigValidator.Validate(c);
        Assert.Contains(e, x => x.Contains(".position"));
        Assert.Contains(e, x => x.Contains(".origin must have exactly 3"));
        Assert.Contains(e, x => x.Contains("scale"));
        Assert.Contains(e, x => x.Contains("maxFps"));
        Assert.Contains(e, x => x.Contains("ambientFps"));
        Assert.Contains(e, x => x.Contains("must differ"));
    }

    [Fact]
    public void Rejects_unsupported_version() =>
        Assert.Contains(ConfigValidator.Validate(new RoomConfig { Version = 99, Viewpoints = { new Viewpoint { Id = "a" } } }), x => x.Contains("version 99"));
}

public sealed class ConfigStoreTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "nexus-tests-" + Guid.NewGuid().ToString("N"));
    string File_ => Path.Combine(_dir, "room.json");

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Missing_file_writes_defaults()
    {
        var r = new ConfigStore(File_).Load();
        Assert.Equal(ConfigSource.Defaults, r.Source);
        Assert.True(File.Exists(File_));
        Assert.Equal(ConfigSource.File, new ConfigStore(File_).Load().Source);
    }

    [Fact]
    public void Accepts_comments_and_trailing_commas()
    {
        var store = new ConfigStore(File_);
        store.Save(DefaultRoom.Create());
        var text = File.ReadAllText(File_);
        File.WriteAllText(File_, "// my room\n" + text.Replace("\"version\": 1,", "\"version\": 1, /* v1 */"));
        Assert.Equal(ConfigSource.File, store.Load().Source);
    }

    [Fact]
    public void Broken_file_falls_back_to_backup_and_is_left_untouched()
    {
        var store = new ConfigStore(File_);
        store.Save(DefaultRoom.Create());
        var c = DefaultRoom.Create(); c.Performance.MaxFps = 30;
        store.Save(c);                                   // previous good file becomes .bak
        Assert.True(File.Exists(store.BackupPath));
        File.WriteAllText(File_, "{ not json");
        var r = store.Load();
        Assert.Equal(ConfigSource.Backup, r.Source);
        Assert.Contains(r.Problems, p => p.Contains("not valid JSON"));
        Assert.Equal("{ not json", File.ReadAllText(File_));
    }

    [Fact]
    public void Invalid_file_without_backup_uses_defaults()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(File_, "{\"version\": 1, \"viewpoints\": []}");
        var r = new ConfigStore(File_).Load();
        Assert.Equal(ConfigSource.Defaults, r.Source);
        Assert.Contains(r.Problems, p => p.Contains("at least one viewpoint"));
    }

    [Fact]
    public void Refuses_to_save_invalid_config()
    {
        var c = DefaultRoom.Create(); c.Viewpoints.Clear();
        Assert.Throws<InvalidOperationException>(() => new ConfigStore(File_).Save(c));
    }

    [Fact]
    public void Reset_keeps_a_copy_of_the_old_file()
    {
        var store = new ConfigStore(File_);
        var c = DefaultRoom.Create(); c.Performance.MaxFps = 30;
        store.Save(c);
        store.ResetToDefaults();
        Assert.Single(Directory.GetFiles(_dir, "room.json.before-reset-*"));
        Assert.Equal(280, store.Load().Config.Performance.MaxFps);
    }
}

public class RendererViewTests
{
    [Fact]
    public void Renderer_never_sees_launch_targets()
    {
        var c = DefaultRoom.Create();
        var json = RendererView.ToJson(RendererView.Build(c, 0));
        // (an app action's target is its public Start-menu name, which is also its label: nothing to hide)
        // (viewpoint and lights targets are for the page itself; media, audio and system targets are fixed words like "next")
        foreach (var a in c.Actions.Where(a => a.Type is not (ActionTypes.Viewpoint or ActionTypes.Lights or ActionTypes.Media or ActionTypes.Audio or ActionTypes.System) && !(a.Type == ActionTypes.App && a.Target == a.Label)))
            Assert.DoesNotContain(JsonSerializer.Serialize(a.Target).Trim('"'), json);
        using var doc = JsonDocument.Parse(json);
        var goTo = doc.RootElement.GetProperty("actions").EnumerateArray().Single(a => a.GetProperty("id").GetString() == "goto-monitoring");
        Assert.Equal("monitoring", goTo.GetProperty("viewpoint").GetString());
        var lights = doc.RootElement.GetProperty("actions").EnumerateArray().Single(a => a.GetProperty("id").GetString() == "lights-cycle");
        Assert.Equal("cycle", lights.GetProperty("lights").GetString());
        Assert.All(doc.RootElement.GetProperty("actions").EnumerateArray(), a => Assert.False(a.TryGetProperty("target", out _)));
    }

    [Fact]
    public void Each_monitor_gets_its_configured_start_view()
    {
        var c = DefaultRoom.Create();
        Assert.Equal("command", RendererView.Build(c, 0).StartViewpoint);
        Assert.Equal("monitoring", RendererView.Build(c, 1).StartViewpoint);
        Assert.Equal(c.Viewpoints[0].Id, RendererView.Build(c, 7).StartViewpoint);
    }

    [Fact]
    public void Desktop_mode_is_the_start_mode_by_default_and_command_mode_survives_a_round_trip()
    {
        var c = DefaultRoom.Create();
        Assert.False(c.Input.StartInCommandMode);   // D83
        c.Input.StartInCommandMode = true;
        var json = System.Text.Json.JsonSerializer.Serialize(c, ConfigStore.Json);
        Assert.Contains("\"startInCommandMode\": true", json);
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<RoomConfig>(json, ConfigStore.Json)!.Input.StartInCommandMode);
        // a room.json without the key gets the default (off)
        var old = json.Replace("\"startInCommandMode\": true", "\"unused\": 0");
        Assert.False(System.Text.Json.JsonSerializer.Deserialize<RoomConfig>(old, ConfigStore.Json)!.Input.StartInCommandMode);
    }

    [Fact]
    public void Ambient_animation_runs_on_the_primary_monitor_only_unless_set_to_all()
    {
        var c = DefaultRoom.Create();
        Assert.True(RendererView.Build(c, 0, primary: true).Performance.AmbientAnimation);
        Assert.False(RendererView.Build(c, 1, primary: false).Performance.AmbientAnimation);
        c.Performance.AmbientMonitors = AmbientMonitorModes.All;
        Assert.True(RendererView.Build(c, 1, primary: false).Performance.AmbientAnimation);
        c.Performance.AmbientAnimation = false;
        Assert.False(RendererView.Build(c, 0, primary: true).Performance.AmbientAnimation);
        c.Performance.AmbientAnimation = true; c.Performance.AmbientMonitors = "second";
        Assert.Contains(ConfigValidator.Validate(c), x => x.Contains("ambientMonitors"));
    }
}

public class DefaultLayoutTests
{
    [Fact]
    public void Command_desk_has_the_users_apps_in_order_on_its_screen()
    {
        var c = DefaultRoom.Create();
        var tiles = c.Sections.Single(s => s.Id == "command").Objects.Where(o => o.Type == "app").ToList();
        Assert.Equal(new[] { "Vivaldi", "Discord", "Spotify", "Claude", "Steam", "SteelSeries GG" }, tiles.Select(t => c.Actions.Single(a => a.Id == t.Action).Target));
        Assert.All(tiles, t => Assert.Equal("SCREEN_COMMAND", t.Props["surface"].GetString()));
        Assert.All(c.Actions.Where(a => a.Type == ActionTypes.App), a => Assert.Empty(ConfigValidator.Validate(c)));
    }

    [Fact]
    public void Entertainment_has_the_two_apps_then_the_four_websites()
    {
        var c = DefaultRoom.Create();
        var tiles = c.Sections.Single(s => s.Id == "entertainment").Objects.Where(o => o.Type == "app").Select(o => c.Actions.Single(a => a.Id == o.Action)).ToList();
        Assert.Equal(new[] { "Steam", "Spotify", "YouTube", "Twitch", "Katsomo", "X" }, tiles.Select(a => a.Label));
        Assert.All(tiles.Skip(2), a => Assert.Equal(ActionTypes.Url, a.Type));
        Assert.Empty(ConfigValidator.Validate(c));
    }

    [Fact]
    public void Development_has_claude_vscode_terminal_and_virtualbox()
    {
        var c = DefaultRoom.Create();
        var tiles = c.Sections.Single(s => s.Id == "development").Objects.Where(o => o.Type == "app").Select(o => c.Actions.Single(a => a.Id == o.Action).Label);
        Assert.Equal(new[] { "Claude", "VS Code", "Terminal", "VirtualBox" }, tiles);
    }
    [Fact]
    public void Desk_keys_tools_left_section_jumps_right_then_the_light_switch()
    {
        var keys = DefaultRoom.Create().Sections.Single(s => s.Id == "command").Objects.Where(o => o.Type == "key")
            .OrderBy(k => k.Props["key"].GetInt32()).ToList();
        Assert.Equal(Enumerable.Range(0, 9), keys.Select(k => k.Props["key"].GetInt32()));
        // (the power key took Calculator's place, D78)
        Assert.Equal(new[] { "app-settings", "app-explorer", "app-notepad", "system-shutdown-dialog",
            "goto-development", "goto-monitoring", "goto-entertainment", "goto-archive", "lights-cycle" }, keys.Select(k => k.Action));
        Assert.All(keys, k => Assert.Matches(@"^icon-[a-z]+\.png$", k.Props["symbol"].GetString()));
    }

    [Fact]
    public void Light_switch_action_is_valid_and_bad_light_targets_are_rejected()
    {
        var c = DefaultRoom.Create();
        Assert.Contains(c.Actions, a => a.Id == "lights-cycle" && a.Type == ActionTypes.Lights && a.Target == "cycle");
        Assert.Empty(ConfigValidator.Validate(c));
        c.Actions.Single(a => a.Id == "lights-cycle").Target = "disco";
        Assert.Contains(ConfigValidator.Validate(c), e => e.Contains("lights target"));
    }

    [Fact]
    public void Now_playing_has_play_pause_and_next_buttons_and_bad_media_targets_are_rejected()
    {
        var c = DefaultRoom.Create();
        var media = c.Sections.Single(s => s.Id == "command").Objects.Single(o => o.Id == "command-media");
        Assert.Equal("media-play-pause", media.Props["playPause"].GetString());
        Assert.Equal("media-next", media.Props["next"].GetString());
        Assert.True(media.Props["volume"].GetBoolean());
        Assert.Contains("media.volume", media.Channels);
        Assert.Contains(c.Actions, a => a.Id == "media-play-pause" && a.Type == ActionTypes.Media && a.Target == "play-pause");
        Assert.Contains(c.Actions, a => a.Id == "media-next" && a.Type == ActionTypes.Media && a.Target == "next");
        Assert.Empty(ConfigValidator.Validate(c));
        c.Actions.Single(a => a.Id == "media-next").Target = "previous";
        Assert.Contains(ConfigValidator.Validate(c), e => e.Contains("media target"));
    }

    [Fact]
    public void Screen_regions_are_inside_the_screen_and_do_not_overlap()
    {
        foreach (var s in DefaultRoom.Create().Sections)
            foreach (var group in s.Objects.Where(o => o.Props.ContainsKey("region")).GroupBy(o => o.Props["surface"].GetString()))
            {
                var rects = group.Select(o => o.Props["region"].EnumerateArray().Select(e => e.GetDouble()).ToArray()).ToList();
                Assert.All(rects, r => Assert.True(r[0] >= 0 && r[1] >= 0 && r[2] <= 1 && r[3] <= 1 && r[2] > r[0] && r[3] > r[1]));
                for (int i = 0; i < rects.Count; i++)
                    for (int j = i + 1; j < rects.Count; j++)
                        Assert.False(rects[i][0] < rects[j][2] - 1e-9 && rects[j][0] < rects[i][2] - 1e-9 && rects[i][1] < rects[j][3] - 1e-9 && rects[j][1] < rects[i][3] - 1e-9,
                            $"{group.Key}: regions {i} and {j} overlap");
            }
    }
}