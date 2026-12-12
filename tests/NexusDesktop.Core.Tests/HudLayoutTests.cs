using NexusDesktop.Core.Bridge;
using NexusDesktop.Core.Config;

namespace NexusDesktop.Core.Tests;

public class HudLayoutTests
{
    static string TempFile() => Path.Combine(Path.GetTempPath(), $"hud-{Guid.NewGuid():N}.json");

    [Fact]
    public void A_moved_panel_is_remembered_across_restarts()
    {
        var f = TempFile();
        try
        {
            var s = new HudLayoutStore(f);
            Assert.Empty(s.Panels);
            Assert.Equal("{}", s.ToJson());
            Assert.True(s.Set("discord", new HudPanel(10, 30, 1.2, 2.4, true)));
            Assert.False(s.Set("discord", new HudPanel(10, 30, 1.2, 2.4, true)));   // unchanged
            var again = new HudLayoutStore(f);
            Assert.Equal(new HudPanel(10, 30, 1.2, 2.4, true), again.Panels["discord"]);
            Assert.Contains("\"collapsed\":true", again.ToJson());
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void Refuses_panels_outside_the_window_too_small_or_unknown()
    {
        var f = TempFile();
        try
        {
            var s = new HudLayoutStore(f);
            Assert.False(s.Set("discord", new HudPanel(-50, 0, 1.2, 2.4, false)));   // past the window's side
            Assert.False(s.Set("discord", new HudPanel(10, 12, 1.2, 2.4, false)));   // too narrow
            Assert.False(s.Set("discord", new HudPanel(10, 30, 0.5, 2.4, false)));   // below the sill
            Assert.False(s.Set("discord", new HudPanel(10, 30, 1.2, double.NaN, false)));
            Assert.False(s.Set("spotify", new HudPanel(10, 30, 1.2, 2.4, false)));
            Assert.False(File.Exists(f));
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void A_damaged_file_falls_back_to_the_default_places()
    {
        var f = TempFile();
        try
        {
            File.WriteAllText(f, "{ not json");
            Assert.Empty(new HudLayoutStore(f).Panels);
            File.WriteAllText(f, "{\"discord\":{\"from\":-90,\"to\":0,\"bottom\":1,\"top\":2,\"collapsed\":false},\"twitch\":{\"from\":-30,\"to\":-10,\"bottom\":1.2,\"top\":2.2,\"collapsed\":false}}");
            var s = new HudLayoutStore(f);
            Assert.False(s.Panels.ContainsKey("discord"));
            Assert.True(s.Panels.ContainsKey("twitch"));
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void The_bridge_checks_layout_messages()
    {
        Assert.True(BridgeProtocol.TryParse("{\"type\":\"hudLayout\",\"panel\":\"twitch\",\"from\":-38,\"to\":-22,\"bottom\":1.35,\"top\":2.55,\"collapsed\":false}", out var m, out _));
        var h = Assert.IsType<HudLayoutMessage>(m);
        Assert.Equal("twitch", h.Panel);
        Assert.Equal(-38, h.Layout.From);
        Assert.False(BridgeProtocol.TryParse("{\"type\":\"hudLayout\",\"panel\":\"twitch\",\"from\":-38,\"to\":-22,\"bottom\":1.35,\"top\":2.55}", out _, out _));
        Assert.False(BridgeProtocol.TryParse("{\"type\":\"hudLayout\",\"panel\":\"x\",\"from\":-38,\"to\":-22,\"bottom\":1.35,\"top\":2.55,\"collapsed\":false}", out _, out _));
        Assert.False(BridgeProtocol.TryParse("{\"type\":\"hudLayout\",\"panel\":\"twitch\",\"from\":\"-38\",\"to\":-22,\"bottom\":1.35,\"top\":2.55,\"collapsed\":false}", out _, out _));
        Assert.False(BridgeProtocol.TryParse("{\"type\":\"hudLayout\",\"panel\":\"twitch\",\"from\":-80,\"to\":-22,\"bottom\":1.35,\"top\":2.55,\"collapsed\":false}", out _, out _));
    }
}
