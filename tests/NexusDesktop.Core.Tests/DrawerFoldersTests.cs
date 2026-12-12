using System.Text.Json;
using NexusDesktop.Core.Config;

namespace NexusDesktop.Core.Tests;

public class DrawerFoldersTests
{
    [Fact]
    public void The_default_room_has_four_empty_drawers_top_first()
    {
        var c = DefaultRoom.Create();
        var d = DrawerFolders.Get(c);
        Assert.Equal(new[] { "archive-drawer-1", "archive-drawer-2", "archive-drawer-3", "archive-drawer-4" }, d.Select(x => x.ObjectId));
        Assert.All(d, x => Assert.Empty(x.Links));
        Assert.Empty(ConfigValidator.Validate(c));
    }

    [Fact]
    public void A_folder_keeps_its_name_and_links_in_order()
    {
        var c = DefaultRoom.Create();
        DrawerFolders.Set(c, "archive-drawer-1", "School", new[]
        {
            new Shortcut("itslearning", ActionTypes.Url, "https://itslearning.com/"),
            new Shortcut("Wilma", ActionTypes.Url, "https://wilma.example/"),
        });
        var school = DrawerFolders.Get(c)[0];
        Assert.Equal("School", school.Name);
        Assert.Equal(new[] { "itslearning", "Wilma" }, school.Links.Select(l => l.Label));
        Assert.Empty(ConfigValidator.Validate(c));
        // and it survives being saved and read back
        var back = JsonSerializer.Deserialize<RoomConfig>(JsonSerializer.Serialize(c, ConfigStore.Json), ConfigStore.Json)!;
        Assert.Equal(new[] { "itslearning", "Wilma" }, DrawerFolders.Get(back)[0].Links.Select(l => l.Label));
    }

    [Fact]
    public void A_link_to_an_address_used_elsewhere_gets_its_own_name_without_renaming_the_other()
    {
        var c = DefaultRoom.Create();
        var yt = c.Actions.First(a => a.Type == ActionTypes.Url);
        DrawerFolders.Set(c, "archive-drawer-2", "Fun", new[] { new Shortcut("Videos", ActionTypes.Url, yt.Target) });
        var link = DrawerFolders.Get(c)[1].Links.Single();
        Assert.Equal("Videos", link.Label);
        Assert.NotEqual(yt.Id, link.ActionId);
        Assert.NotEqual("Videos", yt.Label);
        Assert.Empty(ConfigValidator.Validate(c));
    }

    [Fact]
    public void Validation_catches_broken_drawers()
    {
        var c = DefaultRoom.Create();
        var d = c.Sections.SelectMany(s => s.Objects).First(o => o.Type == DrawerFolders.Type);
        d.Props["links"] = JsonSerializer.SerializeToElement(new[] { "no-such-action" });
        d.Props.Remove("node");
        var errors = ConfigValidator.Validate(c);
        Assert.Contains(errors, e => e.Contains("no-such-action"));
        Assert.Contains(errors, e => e.Contains("props.node"));
    }

    [Fact]
    public void Refuses_room_actions_as_links()
    {
        var c = DefaultRoom.Create();
        Assert.Throws<ArgumentException>(() =>
            DrawerFolders.Set(c, "archive-drawer-1", "x", new[] { new Shortcut("Lights", ActionTypes.Lights, "cycle") }));
    }
}
