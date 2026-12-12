#nullable enable
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using NexusDesktop.Core.Config;
using NexusDesktop.Core.Feeds;
using NexusDesktop.Core.Logging;

namespace NexusDesktop.Host.Feeds;

/// <summary>
/// The window holograms' live data (D54), polled on the UI thread's timer while a room page is loaded.
///
/// Discord: a bot's posts in one channel, read over Discord's REST API with the bot's own token. The token is read from
/// the bot's config file when needed (the user's choice: no second copy) and is never logged, stored or sent to the
/// page. Only reads: users/@me (the bot's id), the channel (its name and server), its last 50 messages.
///
/// Twitch: the user's followed channels that are live (Get Followed Streams). Sign-in is Twitch's device flow for a
/// public app (no client secret): the user enters a code at twitch.tv/activate. The tokens are kept encrypted for the
/// Windows user (DPAPI) in twitch-auth.bin; a refresh token unused for 30 days expires and the user signs in again.
///
/// The page gets only what it draws; links stay here, and a click sends a row index (BridgeProtocol openFeedItem).
/// </summary>
sealed class FeedService : IDisposable
{
    const string Discord = "discord", Twitch = "twitch";
    const string TwitchScope = "user:read:follows";

    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    readonly Func<RoomConfig> _config;
    readonly Func<bool> _active;
    readonly string _authFile;
    readonly Dictionary<string, FeedState> _state = new();
    readonly Dictionary<string, DateTime> _due = new();
    readonly HashSet<string> _busy = new();
    readonly Dictionary<string, (DateTime At, string Data)> _thumbs = new();

    // Discord
    string? _token, _tokenFile; DateTime _tokenStamp;
    string? _botId, _guildId, _channelName, _channelFor;

    // Twitch
    TwitchAuth? _auth;
    DeviceFlow? _device;

    /// <summary>A panel's new state, as the page's JSON message.</summary>
    public Action<string>? Changed { get; set; }

    public FeedService(Func<RoomConfig> config, string dataDir, Func<bool> active)
    {
        _config = config;
        _active = active;
        _authFile = Path.Combine(dataDir, "twitch-auth.bin");
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DiscordBot (https://localhost, 1.0) NexusDesktop/1.0");
        _auth = TwitchAuth.Load(_authFile);
        _state[Discord] = new FeedState(Discord, "loading", "DISCORD", "Loading…", Array.Empty<FeedItem>());
        _state[Twitch] = new FeedState(Twitch, "loading", "TWITCH  ·  LIVE NOW", "Loading…", Array.Empty<FeedItem>());
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    /// <summary>room.json changed: look everything up again on the next tick.</summary>
    public void ConfigChanged()
    {
        _token = null; _botId = null; _channelFor = null;
        _due.Clear();
    }

    public IEnumerable<string> CurrentJson() => _state.Values.Select(ToJson);

    // ------------------------------------------------------------------ scheduling

    void Tick()
    {
        if (!_active()) return;
        var now = DateTime.UtcNow;
        var f = _config().Feeds;
        Run(Discord, now, TimeSpan.FromSeconds(f.Discord.PollSeconds), PollDiscordAsync);
        if (_device != null) Run("twitch-device", now, TimeSpan.FromSeconds(_device.Interval), PollDeviceAsync);
        else Run(Twitch, now, TimeSpan.FromSeconds(f.Twitch.PollSeconds), PollTwitchAsync);
    }

    void Run(string key, DateTime now, TimeSpan every, Func<Task> poll)
    {
        if (_busy.Contains(key) || (_due.TryGetValue(key, out var due) && now < due)) return;
        _busy.Add(key);
        _due[key] = now + every;
        _ = RunAsync(key, poll);
    }

    async Task RunAsync(string key, Func<Task> poll)
    {
        try { await poll(); }
        catch (Exception ex) { Log.Warn($"feed {key}: {ex.GetType().Name}: {ex.Message}"); }
        finally { _busy.Remove(key); }
    }

    void Set(string panel, string status, string title, string? note, IReadOnlyList<FeedItem>? items = null)
    {
        var s = new FeedState(panel, status, title, note, items ?? (_state.TryGetValue(panel, out var old) ? old.Items : Array.Empty<FeedItem>()));
        var before = _state.TryGetValue(panel, out var prev) ? ToJson(prev) : null;
        _state[panel] = s;
        var json = ToJson(s);
        if (json != before) Changed?.Invoke(json);
    }

    string ToJson(FeedState s) => JsonSerializer.Serialize(new
    {
        type = "feed",
        panel = s.Panel,
        status = s.Status,
        title = s.Title,
        note = s.Note,
        items = s.Items.Select(i => new
        {
            title = i.Title, text = i.Text, time = i.Time, meta = i.Meta,
            thumb = i.ThumbUrl != null && _thumbs.TryGetValue(i.ThumbUrl, out var t) ? t.Data : null,
            link = i.Link != null,
        }),
    });

    // ------------------------------------------------------------------ clicks

    /// <summary>A row: open its link. -1: the panel's notice (Twitch: sign in; Discord: try again now).</summary>
    public void Open(string panel, int index)
    {
        if (index >= 0)
        {
            var items = _state.TryGetValue(panel, out var s) ? s.Items : Array.Empty<FeedItem>();
            if (index < items.Count && items[index].Link is { } link) OpenUrl(link, "discord.com", "www.twitch.tv");
            return;
        }
        if (panel == Twitch)
        {
            if (_device != null) OpenUrl(_device.Uri, "www.twitch.tv", "id.twitch.tv");
            else if (_auth == null && !_busy.Contains("twitch-start")) { _busy.Add("twitch-start"); _ = RunAsync("twitch-start", StartDeviceFlowAsync); }
            else _due.Remove(Twitch);
        }
        else _due.Remove(Discord);
    }

    static void OpenUrl(string url, params string[] hosts)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" || Array.IndexOf(hosts, u.Host) < 0)
        { Log.Warn($"feed: refused to open a link outside {string.Join(", ", hosts)}"); return; }
        try { using var p = Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn($"feed: could not open the link: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ Discord

    async Task PollDiscordAsync()
    {
        var d = _config().Feeds.Discord;
        if (!d.Enabled || d.ChannelId == "" || d.BotConfigFile == "")
        { Set(Discord, "setup", "DISCORD", "Not set up (feeds.discord in room.json)."); return; }
        var token = ReadToken(d);
        if (token == null)
        { Set(Discord, "error", "DISCORD", "Can't read the bot's token from its config file."); return; }

        if (_botId == null)
        {
            var (code, body) = await DiscordGet("users/@me", token);
            if (!DiscordOk(code, "the bot's token was refused")) return;
            using var me = JsonDocument.Parse(body);
            _botId = me.RootElement.GetProperty("id").GetString();
        }
        if (_channelFor != d.ChannelId)
        {
            var (code, body) = await DiscordGet($"channels/{d.ChannelId}", token);
            if (!DiscordOk(code, "the bot can't see that channel")) return;
            using var ch = JsonDocument.Parse(body);
            _guildId = ch.RootElement.TryGetProperty("guild_id", out var g) ? g.GetString() : "";
            _channelName = ch.RootElement.TryGetProperty("name", out var n) ? n.GetString() : null;
            _channelFor = d.ChannelId;
        }
        var (mc, msgs) = await DiscordGet($"channels/{d.ChannelId}/messages?limit=50", token);
        if (!DiscordOk(mc, "the bot can't read that channel")) return;
        var items = DiscordFeed.Parse(msgs, _botId!, _guildId ?? "", d.ChannelId, DateTimeOffset.Now, TimeZoneInfo.Local, 25);
        Set(Discord, "ok", _channelName != null ? $"DISCORD  ·  #{_channelName}" : "DISCORD", items.Count == 0 ? "No posts from the bot yet." : null, items);
    }

    bool DiscordOk(HttpStatusCode code, string refused)
    {
        if (code == HttpStatusCode.OK) return true;
        if (code == HttpStatusCode.Unauthorized) { _token = null; _botId = null; }
        var note = code switch
        {
            HttpStatusCode.Unauthorized => $"Discord: {refused}.",
            HttpStatusCode.Forbidden or HttpStatusCode.NotFound => $"Discord: {refused}.",
            HttpStatusCode.TooManyRequests => "Discord: too many requests; waiting a moment.",
            0 => "Discord: offline; trying again shortly.",
            _ => $"Discord: error {(int)code}; trying again shortly.",
        };
        if (code == HttpStatusCode.TooManyRequests) _due[Discord] = DateTime.UtcNow.AddSeconds(60);
        Set(Discord, "error", _state[Discord].Title, note);
        return false;
    }

    async Task<(HttpStatusCode, string)> DiscordGet(string path, string token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://discord.com/api/v10/" + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bot", token);
        return await Send(req);
    }

    async Task<(HttpStatusCode, string)> Send(HttpRequestMessage req)
    {
        try
        {
            using var res = await _http.SendAsync(req);
            var body = await res.Content.ReadAsStringAsync();
            return (res.StatusCode, body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return (0, ""); }
    }

    /// <summary>The bot's token from its own config file (re-read when the file changes); null if missing or odd.</summary>
    string? ReadToken(DiscordFeedSettings d)
    {
        var file = Environment.ExpandEnvironmentVariables(d.BotConfigFile);
        try
        {
            var stamp = File.GetLastWriteTimeUtc(file);
            if (_token != null && _tokenFile == file && stamp == _tokenStamp) return _token;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var t = doc.RootElement.TryGetProperty(d.TokenField, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (t == null || t.Length is < 20 or > 200 || t.Any(ch => !(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-'))) return null;
            (_token, _tokenFile, _tokenStamp) = (t, file, stamp);
            return t;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warn($"discord feed: the bot's config file could not be read ({ex.GetType().Name})");
            return null;
        }
    }

    // ------------------------------------------------------------------ Twitch

    async Task PollTwitchAsync()
    {
        var t = _config().Feeds.Twitch;
        if (!t.Enabled || t.ClientId == "") { Set(Twitch, "setup", "TWITCH", "Not set up (feeds.twitch in room.json)."); return; }
        if (_auth == null) { Set(Twitch, "connect", "TWITCH", "Click here to connect your Twitch account."); return; }

        var (code, body) = await Helix($"streams/followed?user_id={_auth.UserId}&first=100", t.ClientId);
        if (code == HttpStatusCode.Unauthorized && await RefreshAsync(t.ClientId))
            (code, body) = await Helix($"streams/followed?user_id={_auth!.UserId}&first=100", t.ClientId);
        if (_auth == null) return;   // the refresh failed: back to "connect"
        if (code != HttpStatusCode.OK)
        {
            Set(Twitch, "error", _state[Twitch].Title, code == 0 ? "Twitch: offline; trying again shortly." : $"Twitch: error {(int)code}; trying again shortly.");
            return;
        }
        var items = TwitchFeed.Parse(body, DateTimeOffset.UtcNow);
        Set(Twitch, "ok", "TWITCH  ·  LIVE NOW", items.Count == 0 ? "No one you follow is live right now." : null, items);
        // previews: fetched here (the page may only show images it is given), refreshed every 5 minutes
        bool any = false;
        foreach (var url in items.Select(i => i.ThumbUrl).OfType<string>().Distinct())
        {
            if (_thumbs.TryGetValue(url, out var have) && DateTime.UtcNow - have.At < TimeSpan.FromMinutes(5)) continue;
            var data = await FetchImage(url);
            if (data != null) { _thumbs[url] = (DateTime.UtcNow, data); any = true; }
        }
        foreach (var stale in _thumbs.Keys.Where(k => items.All(i => i.ThumbUrl != k)).ToList()) _thumbs.Remove(stale);
        if (any) Changed?.Invoke(ToJson(_state[Twitch]));
    }

    async Task<(HttpStatusCode, string)> Helix(string path, string clientId)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.twitch.tv/helix/" + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _auth!.Access);
        req.Headers.Add("Client-Id", clientId);
        return await Send(req);
    }

    async Task<string?> FetchImage(string url)
    {
        if (!TwitchFeed.IsTwitchImage(url)) return null;
        try
        {
            using var res = await _http.GetAsync(url);
            var type = res.Content.Headers.ContentType?.MediaType;
            if (!res.IsSuccessStatusCode || type is not ("image/jpeg" or "image/png")) return null;
            var bytes = await res.Content.ReadAsByteArrayAsync();
            return bytes.Length > 300_000 ? null : $"data:{type};base64,{Convert.ToBase64String(bytes)}";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return null; }
    }

    async Task<bool> RefreshAsync(string clientId)
    {
        var (code, body) = await Form("https://id.twitch.tv/oauth2/token", new()
        {
            ["client_id"] = clientId, ["grant_type"] = "refresh_token", ["refresh_token"] = _auth!.Refresh,
        });
        if (code == HttpStatusCode.OK && TryTokens(body, out var access, out var refresh))
        {
            _auth = _auth with { Access = access, Refresh = refresh };
            _auth.Save(_authFile);
            return true;
        }
        if (code == 0) return false;   // offline: keep the sign-in
        Log.Info("twitch feed: the sign-in expired; the user needs to connect again");
        _auth = null;
        TwitchAuth.Delete(_authFile);
        Set(Twitch, "connect", "TWITCH", "Twitch sign-in expired. Click here to connect again.", Array.Empty<FeedItem>());
        return false;
    }

    async Task StartDeviceFlowAsync()
    {
        try
        {
            var t = _config().Feeds.Twitch;
            if (t.ClientId == "") return;
            var (code, body) = await Form("https://id.twitch.tv/oauth2/device", new() { ["client_id"] = t.ClientId, ["scopes"] = TwitchScope });
            if (code != HttpStatusCode.OK) { Set(Twitch, "connect", "TWITCH", "Twitch didn't answer. Click here to try again."); return; }
            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement;
            _device = new DeviceFlow(r.GetProperty("device_code").GetString()!, r.GetProperty("user_code").GetString()!,
                r.GetProperty("verification_uri").GetString()!, Math.Max(5, r.GetProperty("interval").GetInt32()),
                DateTime.UtcNow.AddSeconds(r.GetProperty("expires_in").GetInt32()));
            _due.Remove("twitch-device");
            Set(Twitch, "connect", "TWITCH", $"Enter code {_device.UserCode} at twitch.tv/activate. Click here to open the page again.");
            OpenUrl(_device.Uri, "www.twitch.tv", "id.twitch.tv");
        }
        finally { _busy.Remove("twitch-start"); }
    }

    async Task PollDeviceAsync()
    {
        var dev = _device;
        var t = _config().Feeds.Twitch;
        if (dev == null) return;
        if (DateTime.UtcNow > dev.Expires)
        {
            _device = null;
            Set(Twitch, "connect", "TWITCH", "The code expired. Click here to connect again.");
            return;
        }
        var (code, body) = await Form("https://id.twitch.tv/oauth2/token", new()
        {
            ["client_id"] = t.ClientId, ["scopes"] = TwitchScope, ["device_code"] = dev.DeviceCode,
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
        });
        if (code != HttpStatusCode.OK)
        {
            if (body.Contains("authorization_pending") || code == 0) return;
            _device = null;
            Set(Twitch, "connect", "TWITCH", "Twitch sign-in was not completed. Click here to try again.");
            return;
        }
        if (!TryTokens(body, out var access, out var refresh)) return;
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://id.twitch.tv/oauth2/validate");
        req.Headers.Authorization = new AuthenticationHeaderValue("OAuth", access);
        var (vc, vb) = await Send(req);
        if (vc != HttpStatusCode.OK) return;
        using var v = JsonDocument.Parse(vb);
        var userId = v.RootElement.GetProperty("user_id").GetString()!;
        _auth = new TwitchAuth(access, refresh, userId);
        _auth.Save(_authFile);
        _device = null;
        Log.Info("twitch feed: connected");
        Set(Twitch, "loading", "TWITCH  ·  LIVE NOW", "Connected. Loading…");
        _due.Remove(Twitch);
    }

    static bool TryTokens(string body, out string access, out string refresh)
    {
        access = refresh = "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            access = doc.RootElement.GetProperty("access_token").GetString() ?? "";
            refresh = doc.RootElement.GetProperty("refresh_token").GetString() ?? "";
            return access != "" && refresh != "";
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return false; }
    }

    async Task<(HttpStatusCode, string)> Form(string url, Dictionary<string, string> fields)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields) };
        return await Send(req);
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Dispose();
        _http.Dispose();
    }

    sealed record DeviceFlow(string DeviceCode, string UserCode, string Uri, int Interval, DateTime Expires);
}

/// <summary>The Twitch sign-in, kept encrypted for the current Windows user (DPAPI).</summary>
sealed record TwitchAuth(string Access, string Refresh, string UserId)
{
    public static TwitchAuth? Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var json = Encoding.UTF8.GetString(Dpapi.Unprotect(File.ReadAllBytes(file)));
            return JsonSerializer.Deserialize<TwitchAuth>(json);
        }
        catch (Exception ex) { Log.Warn($"twitch feed: saved sign-in not readable ({ex.GetType().Name}); connect again"); return null; }
    }

    public void Save(string file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var tmp = file + ".tmp";
            File.WriteAllBytes(tmp, Dpapi.Protect(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this))));
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"twitch feed: sign-in not saved: {ex.Message}"); }
    }

    public static void Delete(string file) { try { File.Delete(file); } catch (IOException) { } }
}

/// <summary>Windows' per-user data protection (CryptProtectData), without a package dependency.</summary>
static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)]
    struct Blob { public int Size; public IntPtr Data; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptProtectData(ref Blob dataIn, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CryptUnprotectData(ref Blob dataIn, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob dataOut);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr mem);

    const int UiForbidden = 0x1;

    public static byte[] Protect(byte[] data) => Run(data, true);
    public static byte[] Unprotect(byte[] data) => Run(data, false);

    static byte[] Run(byte[] data, bool protect)
    {
        var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var input = new Blob { Size = data.Length, Data = handle.AddrOfPinnedObject() };
            var ok = protect
                ? CryptProtectData(ref input, "NexusDesktop", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out var output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output);
            if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, output.Size);
                return result;
            }
            finally { LocalFree(output.Data); }
        }
        finally { handle.Free(); }
    }
}
