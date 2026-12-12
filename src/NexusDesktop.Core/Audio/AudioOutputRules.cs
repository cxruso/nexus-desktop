using System.Text.RegularExpressions;

namespace NexusDesktop.Core.Audio;

/// <summary>A playback device as SteelSeries Sonar lists it (its own virtual devices already left out).</summary>
public sealed record OutputDevice(string Id, string Name);

/// <summary>
/// D74: which of the user's real playback devices Sonar's playback channels (game, chat, media, aux) go to, and where a
/// swap sends them. A device whose name says headphones or headset (or names the user's Arctis) is the headset; any
/// other is a speaker. The current output is the device most channels use (the game channel breaks a tie).
/// </summary>
public static class AudioOutputRules
{
    /// <summary>Sonar's playback channels in Classic mode; the microphone ("mic") is never moved.</summary>
    public static readonly string[] Channels = { "game", "chat", "media", "aux" };

    static readonly Regex HeadsetName = new(@"headphone|headset|arctis|earphone|earbud", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsHeadset(OutputDevice d) => HeadsetName.IsMatch(d.Name);

    /// <summary>The device most of the playback channels go to, or null if none of them goes to a listed device.</summary>
    public static OutputDevice? Current(IReadOnlyList<OutputDevice> devices, IReadOnlyDictionary<string, string> channelDevice)
    {
        var votes = Channels
            .Select(c => channelDevice.TryGetValue(c, out var id) ? devices.FirstOrDefault(d => d.Id == id) : null)
            .Where(d => d != null)
            .GroupBy(d => d!.Id)
            .Select(g => (device: g.First()!, count: g.Count()))
            .ToList();
        if (votes.Count == 0) return null;
        int top = votes.Max(v => v.count);
        var leaders = votes.Where(v => v.count == top).Select(v => v.device).ToList();
        if (leaders.Count > 1 && channelDevice.TryGetValue("game", out var gameId) && leaders.FirstOrDefault(d => d.Id == gameId) is { } game) return game;
        return leaders[0];
    }

    /// <summary>
    /// Where an audio action sends the channels: "headset" or "speakers" pick the first device of that kind;
    /// "toggle-output" picks the other kind than the current output (from speakers, the headset; from the headset or
    /// an unknown output, the speakers). Null when no such device is listed.
    /// </summary>
    public static OutputDevice? Target(string target, IReadOnlyList<OutputDevice> devices, OutputDevice? current)
    {
        OutputDevice? Headset() => devices.FirstOrDefault(IsHeadset);
        OutputDevice? Speakers() => devices.FirstOrDefault(d => !IsHeadset(d));
        return target switch
        {
            "headset" => Headset(),
            "speakers" => Speakers(),
            "toggle-output" => current != null && !IsHeadset(current) ? Headset() : Speakers(),
            _ => null,
        };
    }
}
