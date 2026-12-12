using NexusDesktop.Core.Audio;
using NexusDesktop.Core.Bridge;
using NexusDesktop.Core.Config;
using Xunit;

namespace NexusDesktop.Core.Tests;

public class AudioOutputTests
{
    // the devices Sonar listed on the user's PC (its virtual devices already left out)
    static readonly OutputDevice Speakers = new("{0.0.0.00000000}.{2415b674}", "Speakers (Realtek(R) Audio)");
    static readonly OutputDevice Arctis = new("{0.0.0.00000000}.{7281bbb5}", "Headphones (Arctis 7+)");
    static readonly OutputDevice[] Both = { Speakers, Arctis };

    static Dictionary<string, string> All(OutputDevice d) => AudioOutputRules.Channels.ToDictionary(c => c, _ => d.Id);

    [Fact]
    public void Headsets_are_told_apart_from_speakers_by_name()
    {
        Assert.True(AudioOutputRules.IsHeadset(Arctis));
        Assert.True(AudioOutputRules.IsHeadset(new("x", "Headset Earphone (USB)")));
        Assert.False(AudioOutputRules.IsHeadset(Speakers));
        Assert.False(AudioOutputRules.IsHeadset(new("x", "LG ULTRAGEAR (NVIDIA High Definition Audio)")));
    }

    [Fact]
    public void The_current_output_is_where_most_channels_go()
    {
        Assert.Equal(Arctis, AudioOutputRules.Current(Both, All(Arctis)));
        var mixed = All(Speakers); mixed["chat"] = Arctis.Id;
        Assert.Equal(Speakers, AudioOutputRules.Current(Both, mixed));
        var tie = new Dictionary<string, string> { ["game"] = Arctis.Id, ["chat"] = Arctis.Id, ["media"] = Speakers.Id, ["aux"] = Speakers.Id };
        Assert.Equal(Arctis, AudioOutputRules.Current(Both, tie));   // the game channel breaks a tie
        Assert.Null(AudioOutputRules.Current(Both, new Dictionary<string, string> { ["game"] = "{unknown}" }));
    }

    [Fact]
    public void The_microphone_is_not_a_playback_channel()
    {
        Assert.DoesNotContain("mic", AudioOutputRules.Channels);
        var withMic = All(Arctis); withMic["mic"] = Speakers.Id;
        Assert.Equal(Arctis, AudioOutputRules.Current(Both, withMic));
    }

    [Fact]
    public void A_swap_goes_to_the_other_kind_of_device()
    {
        Assert.Equal(Speakers, AudioOutputRules.Target("toggle-output", Both, Arctis));
        Assert.Equal(Arctis, AudioOutputRules.Target("toggle-output", Both, Speakers));
        Assert.Equal(Speakers, AudioOutputRules.Target("toggle-output", Both, null));      // unknown: the speakers
        Assert.Equal(Arctis, AudioOutputRules.Target("headset", Both, Arctis));
        Assert.Equal(Speakers, AudioOutputRules.Target("speakers", Both, Speakers));
        Assert.Null(AudioOutputRules.Target("toggle-output", new[] { Arctis }, Arctis));  // nothing to swap to
        Assert.Null(AudioOutputRules.Target("louder", Both, Arctis));
    }

    [Fact]
    public void The_dial_volume_message_is_checked()
    {
        Assert.True(BridgeProtocol.TryParse("""{"type":"audioVolume","value":42}""", out var m, out _));
        Assert.Equal(42, Assert.IsType<AudioVolumeMessage>(m).Percent);
        Assert.False(BridgeProtocol.TryParse("""{"type":"audioVolume","value":101}""", out _, out _));
        Assert.False(BridgeProtocol.TryParse("""{"type":"audioVolume","value":"50"}""", out _, out _));
    }

    [Fact]
    public void The_timeline_seek_message_is_checked()
    {
        Assert.True(BridgeProtocol.TryParse("""{"type":"mediaSeek","value":83.4}""", out var m, out _));
        Assert.Equal(83.4, Assert.IsType<MediaSeekMessage>(m).Seconds);
        Assert.True(BridgeProtocol.TryParse("""{"type":"mediaSeek","value":0}""", out _, out _));
        Assert.False(BridgeProtocol.TryParse("""{"type":"mediaSeek","value":-1}""", out _, out _));
        Assert.False(BridgeProtocol.TryParse("""{"type":"mediaSeek","value":1e9}""", out _, out _));
        Assert.False(BridgeProtocol.TryParse("""{"type":"mediaSeek","value":"60"}""", out _, out _));
        Assert.False(BridgeProtocol.TryParse("""{"type":"mediaSeek"}""", out _, out _));
    }

    [Fact]
    public void The_power_key_only_opens_the_shut_down_dialog()
    {
        var c = DefaultRoom.Create();
        var power = c.Actions.Single(a => a.Id == "system-shutdown-dialog");
        Assert.Equal((ActionTypes.System, "shutdown-dialog"), (power.Type, power.Target));
        Assert.Contains(c.Sections.SelectMany(s => s.Objects), o => o.Id == "key-power" && o.Action == power.Id);
        power.Target = "shutdown";   // a direct shut down is not a target the room knows
        Assert.Contains(ConfigValidator.Validate(c), e => e.Contains("system target"));
    }

    [Fact]
    public void The_default_room_has_the_dial_and_a_valid_audio_action()
    {
        var c = DefaultRoom.Create();
        Assert.Empty(ConfigValidator.Validate(c));
        Assert.Contains(c.Actions, a => a.Id == "audio-toggle-output" && a.Type == ActionTypes.Audio && a.Target == "toggle-output");
        Assert.Contains(c.Sections.SelectMany(s => s.Objects), o => o.Id == "command-audio-dial" && o.Type == "audiodial");
        var bad = DefaultRoom.Create();
        bad.Actions.First(a => a.Id == "audio-toggle-output").Target = "louder";
        Assert.Contains(ConfigValidator.Validate(bad), e => e.Contains("audio target"));
    }
}
