using NexusDesktop.Core.Actions;
using NexusDesktop.Core.Bridge;
using NexusDesktop.Core.Config;

namespace NexusDesktop.Core.Tests;

public class BridgeProtocolTests
{
    static RendererMessage? Parse(string json) => BridgeProtocol.TryParse(json, out var m, out _) ? m : null;

    [Fact]
    public void Parses_valid_messages()
    {
        Assert.IsType<ReadyMessage>(Parse("{\"type\":\"ready\",\"info\":\"x\"}"));
        var a = Assert.IsType<InvokeActionMessage>(Parse("{\"type\":\"invokeAction\",\"requestId\":3,\"action\":\"this-pc\"}"));
        Assert.Equal(("this-pc", 3), (a.ActionId, a.RequestId));
        var s = Assert.IsType<SubscribeMessage>(Parse("{\"type\":\"subscribe\",\"channels\":[\"cpu.total\",\"disk.c.used\"]}"));
        Assert.Equal(2, s.Channels.Count);
        Assert.IsType<ExitCommandModeMessage>(Parse("{\"type\":\"exitCommandMode\"}"));
        Assert.IsType<OpenSettingsMessage>(Parse("{\"type\":\"openSettings\"}"));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"files\"")]
    [InlineData("{\"type\":\"launch\",\"path\":\"C:\\\\Windows\\\\System32\\\\cmd.exe\"}")]   // old PoC style: no longer exists
    [InlineData("{\"type\":\"invokeAction\",\"requestId\":1,\"action\":\"C:\\\\evil.exe\"}")]   // a path is not an action id
    [InlineData("{\"type\":\"invokeAction\",\"requestId\":-1,\"action\":\"ok\"}")]
    [InlineData("{\"type\":\"invokeAction\",\"requestId\":\"1\",\"action\":\"ok\"}")]
    [InlineData("{\"type\":\"subscribe\",\"channels\":[\"../../etc\"]}")]
    [InlineData("{\"type\":\"subscribe\",\"channels\":\"cpu.total\"}")]
    [InlineData("{\"type\":\"diag\",\"kind\":\"shell\"}")]
    [InlineData("not json")]
    public void Rejects_invalid_or_unknown_messages(string json) => Assert.Null(Parse(json));

    [Fact]
    public void Rejects_oversized_messages() =>
        Assert.Null(Parse("{\"type\":\"log\",\"msg\":\"" + new string('a', BridgeProtocol.MaxMessageBytes) + "\"}"));

    [Fact]
    public void Truncates_long_log_text_and_normalises_level()
    {
        var l = Assert.IsType<LogMessage>(Parse("{\"type\":\"log\",\"level\":\"fatal!!\",\"msg\":\"" + new string('a', 5000) + "\"}"));
        Assert.Equal("info", l.Level);
        Assert.Equal(2000, l.Text.Length);
    }

    [Fact]
    public void Rejects_too_many_channels()
    {
        var chans = string.Join(",", Enumerable.Range(0, 40).Select(i => $"\"c{i}\""));
        Assert.Null(Parse($"{{\"type\":\"subscribe\",\"channels\":[{chans}]}}"));
    }
}

public class ActionDispatcherTests
{
    sealed class FakeExecutor : IActionExecutor
    {
        public readonly List<string> Ran = new();
        public bool Throw;
        public ActionResult Execute(ActionDef a) { if (Throw) throw new IOException("boom"); Ran.Add(a.Id); return new(true, "ok"); }
    }

    static (ActionDispatcher, FakeExecutor, Func<DateTime>) Make(DateTime? start = null)
    {
        var now = start ?? new DateTime(2026, 1, 1);
        var ex = new FakeExecutor();
        var d = new ActionDispatcher(ex, () => now);
        d.SetConfig(DefaultRoom.Create());
        return (d, ex, () => now);
    }

    [Fact]
    public void Runs_configured_actions_only()
    {
        var (d, ex, _) = Make();
        Assert.True(d.Invoke("terminal", "test").Ok);
        Assert.False(d.Invoke("format-c", "test").Ok);
        Assert.Equal(new[] { "terminal" }, ex.Ran);
    }

    [Fact]
    public void Viewpoint_actions_never_reach_windows()
    {
        var (d, ex, _) = Make();
        Assert.True(d.Invoke("goto-monitoring", "test").Ok);
        Assert.Empty(ex.Ran);
    }

    [Fact]
    public void Rate_limits_bursts()
    {
        var now = new DateTime(2026, 1, 1);
        var ex = new FakeExecutor();
        var d = new ActionDispatcher(ex, () => now) { MaxPerSecond = 5 };
        d.SetConfig(DefaultRoom.Create());
        var results = Enumerable.Range(0, 8).Select(_ => d.Invoke("terminal", "test").Ok).ToList();
        Assert.Equal(5, results.Count(r => r));
        now = now.AddSeconds(1.1);
        Assert.True(d.Invoke("terminal", "test").Ok);
    }

    [Fact]
    public void Executor_failure_becomes_a_result_not_an_exception()
    {
        var (d, ex, _) = Make();
        ex.Throw = true;
        var r = d.Invoke("terminal", "test");
        Assert.False(r.Ok);
        Assert.Contains("boom", r.Message);
    }

    [Fact]
    public void Config_reload_removes_old_actions()
    {
        var (d, _, _) = Make();
        var c = DefaultRoom.Create();
        c.Actions.RemoveAll(a => a.Id == "terminal");
        foreach (var s in c.Sections) foreach (var o in s.Objects.Where(o => o.Action == "terminal")) o.Action = null;
        d.SetConfig(c);
        Assert.False(d.Invoke("terminal", "test").Ok);
    }
}

public class LightModeTests
{
    [Fact]
    public void Light_mode_message_accepts_the_three_modes_only()
    {
        Assert.True(BridgeProtocol.TryParse("{\"type\":\"lightMode\",\"mode\":\"moody\"}", out var m, out _));
        Assert.Equal("moody", Assert.IsType<LightModeMessage>(m).Mode);
        Assert.False(BridgeProtocol.TryParse("{\"type\":\"lightMode\",\"mode\":\"cycle\"}", out _, out _));
        Assert.False(BridgeProtocol.TryParse("{\"type\":\"lightMode\"}", out _, out _));
    }

    [Fact]
    public void Media_volume_message_accepts_whole_percentages_only()
    {
        Assert.True(BridgeProtocol.TryParse("{\"type\":\"mediaVolume\",\"value\":37}", out var m, out _));
        Assert.Equal(37, Assert.IsType<MediaVolumeMessage>(m).Percent);
        Assert.True(BridgeProtocol.TryParse("{\"type\":\"mediaVolume\",\"value\":0}", out _, out _));
        Assert.True(BridgeProtocol.TryParse("{\"type\":\"mediaVolume\",\"value\":100}", out _, out _));
        foreach (var bad in new[] { "101", "-1", "37.5", "\"50\"", "null" })
            Assert.False(BridgeProtocol.TryParse($"{{\"type\":\"mediaVolume\",\"value\":{bad}}}", out _, out _), bad);
        Assert.False(BridgeProtocol.TryParse("{\"type\":\"mediaVolume\"}", out _, out _));
    }

    [Fact]
    public void Light_mode_is_remembered_across_instances_and_bad_files_mean_on()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sd-lightmode-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "light-mode.txt");
        try
        {
            var s = new LightModeStore(path);
            Assert.Equal("on", s.Mode);
            Assert.True(s.Set("off"));
            Assert.False(s.Set("off"));
            Assert.False(s.Set("disco"));
            Assert.Equal("off", new LightModeStore(path).Mode);
            File.WriteAllText(path, "<garbage>");
            Assert.Equal("on", new LightModeStore(path).Mode);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}