using System.Text.Json;

namespace NexusDesktop.Core.Config;

/// <summary>
/// The part of the config the renderer is allowed to see. Launch/open/url targets and arguments are NOT included:
/// the renderer only knows action ids, types and labels, and asks the host to run an id.
/// </summary>
public static class RendererView
{
    /// <summary>Viewpoint and Lights are the only targets the page sees: it acts on them itself, and neither is sensitive.</summary>
public sealed record ActionView(string Id, string Type, string Label, string? Viewpoint, string? Lights);
    public sealed record PerformanceView(bool AmbientAnimation, int MaxFps, int AmbientFps);
    public sealed record RoomView(int Monitor, string StartViewpoint, PerformanceView Performance,
        IReadOnlyList<Viewpoint> Viewpoints, IReadOnlyList<Section> Sections, IReadOnlyList<ActionView> Actions);

    /// <param name="primary">Whether this monitor is Windows' primary display (decides ambient animation).</param>
    public static RoomView Build(RoomConfig c, int monitorIndex, bool primary = true)
    {
        var start = c.Monitors.FirstOrDefault(m => m.Index == monitorIndex)?.Viewpoint;
        if (string.IsNullOrEmpty(start) || c.Viewpoints.All(v => v.Id != start)) start = c.Viewpoints[0].Id;
        return new RoomView(
            monitorIndex, start,
            new PerformanceView(
                c.Performance.AmbientAnimation && (primary || c.Performance.AmbientMonitors == AmbientMonitorModes.All),
                c.Performance.MaxFps, c.Performance.AmbientFps),
            c.Viewpoints, c.Sections,
            c.Actions.Select(a => new ActionView(a.Id, a.Type, a.Label,
            a.Type == ActionTypes.Viewpoint ? a.Target : null, a.Type == ActionTypes.Lights ? a.Target : null)).ToList());
    }

    public static string ToJson(RoomView v) => JsonSerializer.Serialize(v, ConfigStore.Json);
}
