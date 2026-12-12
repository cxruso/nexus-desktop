using System.Text.Json;
using NexusDesktop.Core.Config;
using Xunit;

namespace NexusDesktop.Core.Tests;

public class ScreenShortcutsTests
{
    static readonly ShortcutScreen Archive = new("archive", "SCREEN_ARCHIVE", "Archive", 0.89, 0.38);

    static RoomConfig Room()
    {
        var c = new RoomConfig();
        c.Actions.Add(new ActionDef { Id = "downloads", Type = ActionTypes.Open, Target = @"%USERPROFILE%\Downloads", Label = "Downloads" });
        c.Actions.Add(new ActionDef { Id = "web-x", Type = ActionTypes.Url, Target = "https://x.com/", Label = "X" });
        c.Actions.Add(new ActionDef { Id = "goto-archive", Type = ActionTypes.Viewpoint, Target = "archive", Label = "Archive" });
        c.Viewpoints.Add(new Viewpoint { Id = "archive", Label = "Archive" });
        var s = new Section { Id = "archive", Label = "Archive" };
        s.Objects.Add(App("archive-downloads", "Downloads", "downloads", "SCREEN_ARCHIVE", region: true));
        s.Objects.Add(App("archive-x", "X", "web-x", "SCREEN_ARCHIVE", region: true));
        s.Objects.Add(new RoomObject { Id = "archive-clock", Type = "clock", Props = { ["surface"] = JsonSerializer.SerializeToElement("SCREEN_ARCHIVE_SIDE") } });
        c.Sections.Add(s);
        return c;
    }

    static RoomObject App(string id, string label, string action, string surface, bool region = false, bool iconOnly = false)
    {
        var o = new RoomObject { Id = id, Type = "app", Label = label, Action = action };
        o.Props["surface"] = JsonSerializer.SerializeToElement(surface);
        if (region) o.Props["region"] = JsonSerializer.SerializeToElement(new[] { 0.0, 0, 0.5, 1 });
        if (iconOnly) o.Props["iconOnly"] = JsonSerializer.SerializeToElement(true);
        return o;
    }

    [Fact]
    public void Lists_screens_that_have_no_other_widgets()
    {
        var screens = ScreenShortcuts.Screens(Room(), new[]
        {
            ("archive", "SCREEN_ARCHIVE", 0.89, 0.38), ("archive", "SCREEN_ARCHIVE_SIDE", 0.3, 0.2),
            ("archive", "SCREEN_ARCHIVE_SPARE", 0.5, 0.4), ("nosuch", "SCREEN_NOSUCH", 1.0, 1.0),
        });
        Assert.Equal(new[] { "Archive", "Archive – spare screen" }, screens.Select(s => s.Label));
    }

    [Fact]
    public void Reads_shortcuts_in_order()
    {
        var list = ScreenShortcuts.Get(Room(), Archive);
        Assert.Equal(new[] { "Downloads", "X" }, list.Select(s => s.Label));
        Assert.Equal("web-x", list[1].ActionId);
    }

    [Fact]
    public void Rewrites_a_screen_reusing_actions_and_dropping_regions()
    {
        var c = Room();
        var list = ScreenShortcuts.Get(c, Archive);
        list.Reverse();
        list.Add(new Shortcut("My Notes", ActionTypes.Open, @"%USERPROFILE%\Notes"));
        list.Add(new Shortcut("Twitter", ActionTypes.Url, "https://x.com/"));   // same target as web-x: reused
        ScreenShortcuts.Set(c, Archive, list);

        var objs = c.Sections[0].Objects.Where(o => o.Type == "app").ToList();
        Assert.Equal(new[] { "X", "Downloads", "My Notes", "Twitter" }, objs.Select(o => o.Label));
        Assert.All(objs, o => Assert.False(o.Props.ContainsKey("region")));
        Assert.Equal(new[] { "web-x", "downloads", "open-my-notes", "web-x" }, objs.Select(o => o.Action));
        Assert.Equal(4, c.Actions.Count);                                        // one new action
        Assert.Equal(objs.Count, objs.Select(o => o.Id).Distinct().Count());     // object ids stay unique
        Assert.Contains(c.Sections[0].Objects, o => o.Id == "archive-clock");    // other objects untouched
        Assert.DoesNotContain(ConfigValidator.Validate(c), e => e.Contains("archive"));
    }

    [Fact]
    public void Removing_every_shortcut_leaves_the_actions()
    {
        var c = Room();
        ScreenShortcuts.Set(c, Archive, Array.Empty<Shortcut>());
        Assert.DoesNotContain(c.Sections[0].Objects, o => o.Type == "app");
        Assert.Equal(3, c.Actions.Count);
    }

    [Fact]
    public void Icon_only_display_carries_over_and_wide_empty_screens_get_it()
    {
        var c = Room();
        c.Sections[0].Objects[0].Props["iconOnly"] = JsonSerializer.SerializeToElement(true);
        ScreenShortcuts.Set(c, Archive, ScreenShortcuts.Get(c, Archive));
        Assert.All(c.Sections[0].Objects.Where(o => o.Type == "app"), o => Assert.True(o.Props.ContainsKey("iconOnly")));

        var desk = new ShortcutScreen("archive", "SCREEN_ARCHIVE_SPARE", "desk", 1.7, 0.205);
        ScreenShortcuts.Set(c, desk, new[] { new Shortcut("Steam", ActionTypes.App, "Steam") });
        Assert.True(c.Sections[0].Objects.Single(o => o.Label == "Steam").Props.ContainsKey("iconOnly"));
    }

    [Fact]
    public void Refuses_action_types_a_shortcut_cannot_use()
    {
        Assert.Throws<ArgumentException>(() =>
            ScreenShortcuts.Set(Room(), Archive, new[] { new Shortcut("Lights", ActionTypes.Lights, "cycle") }));
    }

    [Theory]
    [InlineData("SteelSeries GG", "steelseries-gg")]
    [InlineData("Katsomo – Ä", "katsomo-a")]
    [InlineData("!!!", "shortcut")]
    public void Slugs_are_safe_ids(string text, string slug) => Assert.Equal(slug, ScreenShortcuts.Slug(text));

    [Fact]
    public void Reads_screens_from_a_manifest()
    {
        var json = """{"screen":{"node":"SCREEN_COMMAND","usableWidth":1.7,"usableHeight":0.205},"screens":[{"node":"SCREEN_COMMAND_CLOCK","usableWidth":0.36,"usableHeight":0.205}]}""";
        var s = ScreenShortcuts.ReadManifest(json);
        Assert.Equal(new[] { "SCREEN_COMMAND", "SCREEN_COMMAND_CLOCK" }, s.Select(x => x.Node));
        Assert.Equal(1.7, s[0].Width);
    }
}
