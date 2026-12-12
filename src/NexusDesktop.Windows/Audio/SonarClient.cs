#nullable enable
using System.Net.Http;
using System.Text.Json;
using NexusDesktop.Core.Audio;

namespace NexusDesktop.Windows.Audio;

/// <summary>Sonar's playback routing: its real playback devices, and the device each playback channel goes to.</summary>
public sealed record SonarRouting(IReadOnlyList<OutputDevice> Devices, IReadOnlyDictionary<string, string> ChannelDevice)
{
    public OutputDevice? Current => AudioOutputRules.Current(Devices, ChannelDevice);
}

/// <summary>
/// D74: SteelSeries Sonar's local control service, the one its own app uses (undocumented; worked out by its users and
/// checked on this PC). SteelSeries GG writes its address to %ProgramData%\SteelSeries\GG\coreProps.json; GG's /subApps
/// gives Sonar's address, which changes when Sonar restarts. Only Classic mode is supported (Streamer mode has its
/// own routing). Local only: every request goes to 127.0.0.1. GG's HTTPS uses a self-signed certificate, accepted for
/// loopback addresses only. Thread-safe; callers are background tasks, never the UI thread.
/// </summary>
public static class SonarClient
{
    static readonly HttpClient Http = new(new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = (request, _, _, _) => request.RequestUri?.IsLoopback == true,
        UseProxy = false,
    })
    { Timeout = TimeSpan.FromSeconds(2) };

    static string? _base;   // Sonar's address, re-read after any failure

    static string CorePropsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SteelSeries", "GG", "coreProps.json");

    static async Task<string> BaseAsync()
    {
        if (_base != null) return _base;
        if (!File.Exists(CorePropsPath)) throw new SonarUnavailableException("SteelSeries GG is not installed");
        using var props = JsonDocument.Parse(await File.ReadAllTextAsync(CorePropsPath));
        if (!props.RootElement.TryGetProperty("ggEncryptedAddress", out var gg) || gg.GetString() is not { Length: > 0 } ggAddress)
            throw new SonarUnavailableException("SteelSeries GG's address is missing");
        var gUri = new Uri($"https://{ggAddress}/subApps");
        if (!gUri.IsLoopback) throw new SonarUnavailableException("SteelSeries GG's address is not on this PC");
        using var sub = JsonDocument.Parse(await GetAsync(gUri));
        var sonar = sub.RootElement.GetProperty("subApps").GetProperty("sonar");
        if (!sonar.GetProperty("isRunning").GetBoolean()) throw new SonarUnavailableException("Sonar is not running");
        var address = sonar.GetProperty("metadata").GetProperty("webServerAddress").GetString();
        if (address == null || !Uri.TryCreate(address, UriKind.Absolute, out var s) || !s.IsLoopback) throw new SonarUnavailableException("Sonar's address is not on this PC");
        return _base = address.TrimEnd('/');
    }

    static async Task<string> GetAsync(Uri uri)
    {
        using var r = await Http.GetAsync(uri);
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadAsStringAsync();
    }

    /// <summary>Runs a request against Sonar; on any failure Sonar's address is looked up again next time.</summary>
    static async Task<T> WithSonar<T>(Func<string, Task<T>> call)
    {
        try { return await call(await BaseAsync()); }
        catch { _base = null; throw; }
    }

    /// <summary>The routing now. Throws SonarUnavailableException (GG/Sonar not running, not Classic mode) or an HTTP error.</summary>
    public static Task<SonarRouting> ReadAsync() => WithSonar(async b =>
    {
        var mode = (await GetAsync(new Uri($"{b}/mode"))).Trim().Trim('"');
        if (mode != "classic") throw new SonarUnavailableException($"Sonar is in {mode} mode; only Classic mode is supported");
        using var devices = JsonDocument.Parse(await GetAsync(new Uri($"{b}/audioDevices")));
        var list = new List<OutputDevice>();
        foreach (var d in devices.RootElement.EnumerateArray())
        {
            // Sonar's own virtual devices carry a role (game, chat, ...); the real ones have none
            if (d.GetProperty("dataFlow").GetString() != "render") continue;
            var role = d.TryGetProperty("role", out var r) ? r.GetString() : "none";
            if (role != "none") continue;
            list.Add(new OutputDevice(d.GetProperty("id").GetString()!, d.GetProperty("friendlyName").GetString() ?? ""));
        }
        using var redirections = JsonDocument.Parse(await GetAsync(new Uri($"{b}/classicRedirections")));
        var channels = new Dictionary<string, string>();
        foreach (var c in redirections.RootElement.EnumerateArray())
            if (c.GetProperty("id").GetString() is { } id && c.GetProperty("deviceId").GetString() is { } dev) channels[id] = dev;
        return new SonarRouting(list, channels);
    });

    /// <summary>
    /// Sonar's master volume (0..1) and mute in Classic mode. The master scales every channel's own level (checked: game
    /// 0.5 with master 0.8 plays at 0.4, and master 1 brings it back to 0.5), so the user's Sonar mix is kept.
    /// </summary>
    public static Task<(double volume, bool muted)> ReadMasterAsync() => WithSonar(async b =>
    {
        using var doc = JsonDocument.Parse(await GetAsync(new Uri($"{b}/volumeSettings/classic")));
        var m = doc.RootElement.GetProperty("masters").GetProperty("classic");
        return (m.GetProperty("volume").GetDouble(), m.TryGetProperty("muted", out var mu) && mu.GetBoolean());
    });

    /// <summary>Sets Sonar's master volume (0..1).</summary>
    public static Task<bool> SetMasterAsync(double volume) => WithSonar(async b =>
    {
        var v = Math.Clamp(volume, 0, 1).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        using var r = await Http.PutAsync($"{b}/volumeSettings/classic/master/Volume/{v}", null);
        return r.IsSuccessStatusCode;
    });

    /// <summary>Sends every playback channel to the device; returns how many Sonar accepted.</summary>
    public static Task<int> SetOutputAsync(string deviceId) => WithSonar(async b =>
    {
        int ok = 0;
        foreach (var c in AudioOutputRules.Channels)
        {
            // the id's braces and dots go into the path as they are (checked: Sonar answers 200 to this form)
            using var r = await Http.PutAsync($"{b}/classicRedirections/{c}/deviceId/{deviceId}", null);
            if (r.IsSuccessStatusCode) ok++;
        }
        return ok;
    });
}

public sealed class SonarUnavailableException(string message) : Exception(message);
