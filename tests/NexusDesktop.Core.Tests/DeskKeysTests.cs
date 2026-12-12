using NexusDesktop.Core.Config;

namespace NexusDesktop.Core.Tests;

public class DeskKeysTests
{
    [Fact]
    public void Reads_the_default_rooms_keys_left_to_right()
    {
        var keys = DeskKeys.Get(DefaultRoom.Create());
        Assert.Equal(Enumerable.Range(0, keys.Count), keys.Select(k => k.Index));
        Assert.NotEmpty(keys);
        Assert.All(keys, k => Assert.False(string.IsNullOrEmpty(k.Label)));
    }

    [Fact]
    public void Swaps_changes_and_clears_keys()
    {
        var c = DefaultRoom.Create();
        var keys = DeskKeys.Get(c);
        int n = keys.Count, actions = c.Actions.Count;
        var list = keys.ToList();
        // swap the first two keys
        (list[0], list[1]) = (list[1] with { Index = 0 }, list[0] with { Index = 1 });
        // the third becomes Steam, with a new symbol; the last does nothing
        list[2] = list[2] with { Label = "Steam", Symbol = "icon-games.png", Action = new Shortcut("Steam", ActionTypes.App, "Steam") };
        list[n - 1] = list[n - 1] with { Label = "Empty", Symbol = null, Action = null };
        DeskKeys.Set(c, list);

        var after = DeskKeys.Get(c);
        Assert.Equal(n, after.Count);
        Assert.Equal(keys[1].Action!.ActionId, after[0].Action!.ActionId);
        Assert.Equal(keys[0].Symbol, after[1].Symbol);
        Assert.Equal(("Steam", "icon-games.png", "Steam"), (after[2].Label, after[2].Symbol, after[2].Action!.Target));
        Assert.Null(after[n - 1].Action);
        Assert.Null(after[n - 1].Symbol);
        Assert.Empty(ConfigValidator.Validate(c));
        // Steam's action already exists in the default room, so nothing new is added
        Assert.Equal(actions, c.Actions.Count);
    }

    [Fact]
    public void A_key_can_move_the_view_or_switch_the_lights()
    {
        var c = DefaultRoom.Create();
        var list = DeskKeys.Get(c);
        list[0] = list[0] with { Label = "Archive", Action = new Shortcut("Archive", ActionTypes.Viewpoint, "archive") };
        list[1] = list[1] with { Label = "Lights", Symbol = "icon-lights.png", Action = new Shortcut("Lights", ActionTypes.Lights, "cycle") };
        DeskKeys.Set(c, list);
        var after = DeskKeys.Get(c);
        Assert.Equal(ActionTypes.Viewpoint, after[0].Action!.Type);
        Assert.Equal(ActionTypes.Lights, after[1].Action!.Type);
        Assert.Empty(ConfigValidator.Validate(c));
    }

    [Theory]
    [InlineData("../secret.png")]
    [InlineData("C:\\x.png")]
    [InlineData("icon-x.svg")]
    [InlineData("sub/icon.png")]
    public void Refuses_symbols_outside_the_assets_folder(string symbol)
    {
        var c = DefaultRoom.Create();
        var list = DeskKeys.Get(c);
        list[0] = list[0] with { Symbol = symbol };
        Assert.Throws<ArgumentException>(() => DeskKeys.Set(c, list));
    }
}
