using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NexusDesktop.Core.Feeds;

/// <summary>
/// One row of a window hologram (D54). The renderer gets Title/Text/Time/Meta/Thumb; Link stays in the host (a click
/// sends only the row's index, and the host opens its own link), so the page can never make the host open anything.
/// </summary>
public sealed record FeedItem(string Title, string Text, string Time, string Meta, string? Link, string? ThumbUrl = null);

/// <summary>
/// What one hologram shows. Status: "ok" (Items), "setup" (not configured), "connect" (needs the user's sign-in;
/// Note says how), "loading", or "error" (Note says what; the last items stay).
/// </summary>
public sealed record FeedState(string Panel, string Status, string Title, string? Note, IReadOnlyList<FeedItem> Items);

/// <summary>Turns Discord's channel-messages reply into rows: only the given bot's posts, newest first.</summary>
public static partial class DiscordFeed
{
    public static List<FeedItem> Parse(string messagesJson, string botUserId, string guildId, string channelId,
        DateTimeOffset now, TimeZoneInfo zone, int max)
    {
        var items = new List<FeedItem>();
        using var doc = JsonDocument.Parse(messagesJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return items;
        foreach (var m in doc.RootElement.EnumerateArray())
        {
            if (items.Count >= max) break;
            if (Str(m, "author", "id") != botUserId) continue;
            var content = Str(m, "content") ?? "";
            string title = "", text = "";
            if (m.TryGetProperty("embeds", out var embeds) && embeds.ValueKind == JsonValueKind.Array && embeds.GetArrayLength() > 0)
            {
                var e = embeds[0];
                title = Plain(Str(e, "title") ?? "");
                text = FirstLine(Plain(Str(e, "description") ?? ""));
                if (text == "" && e.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array && fields.GetArrayLength() > 0)
                    text = FirstLine(Plain($"{Str(fields[0], "name")}: {Str(fields[0], "value")}"));
            }
            var plain = Plain(content);
            if (title == "") { title = FirstLine(plain); text = text == "" ? SecondLine(plain) : text; }
            else if (text == "") text = FirstLine(plain);
            if (title == "" && text == "") continue;
            var id = Str(m, "id");
            var when = DateTimeOffset.TryParse(Str(m, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : now;
            items.Add(new FeedItem(Clip(title, 120), Clip(text, 200), When(when, now, zone), "",
                id != null && IsSnowflake(id) && IsSnowflake(guildId) && IsSnowflake(channelId) ? $"https://discord.com/channels/{guildId}/{channelId}/{id}" : null));
        }
        return items;
    }

    /// <summary>Local time as the user writes it: 14.05 today, 9.12. on other days.</summary>
    public static string When(DateTimeOffset t, DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(t, zone);
        var today = TimeZoneInfo.ConvertTime(now, zone);
        return local.Date == today.Date ? local.ToString("HH.mm", CultureInfo.InvariantCulture)
            : local.ToString("d.M.", CultureInfo.InvariantCulture);
    }

    public static bool IsSnowflake(string? s) => s != null && SnowflakePattern().IsMatch(s);

    /// <summary>Discord markdown to plain text: links keep their words, formatting marks go, timestamps become times.</summary>
    public static string Plain(string s)
    {
        s = LinkPattern().Replace(s, "$1");
        s = StampPattern().Replace(s, m => long.TryParse(m.Groups[1].Value, out var sec)
            ? DateTimeOffset.FromUnixTimeSeconds(sec).ToLocalTime().ToString("d.M. HH.mm", CultureInfo.InvariantCulture) : "");
        s = MentionPattern().Replace(s, "");
        s = s.Replace("**", "").Replace("__", "").Replace("~~", "").Replace("`", "").Replace("||", "");
        return s.Trim();
    }

    static string FirstLine(string s) => s.Split('\n').Select(l => l.Trim().TrimStart('#', '>', '-', '*', ' ')).FirstOrDefault(l => l != "") ?? "";
    static string SecondLine(string s) => s.Split('\n').Select(l => l.Trim().TrimStart('#', '>', '-', '*', ' ')).Where(l => l != "").Skip(1).FirstOrDefault() ?? "";
    internal static string Clip(string s, int n) => s.Length > n ? s[..n] : s;

    internal static string? Str(JsonElement e, params string[] path)
    {
        foreach (var p in path)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return null;
        }
        return e.ValueKind == JsonValueKind.String ? e.GetString() : null;
    }

    [GeneratedRegex(@"^\d{15,22}$")] private static partial Regex SnowflakePattern();
    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")] private static partial Regex LinkPattern();
    [GeneratedRegex(@"<t:(\d{1,12})(?::[a-zA-Z])?>")] private static partial Regex StampPattern();
    [GeneratedRegex(@"<(?:@[!&]?|#)\d+>")] private static partial Regex MentionPattern();
}

/// <summary>Turns Twitch's Get Followed Streams reply into rows: channel, game and time live, viewers.</summary>
public static partial class TwitchFeed
{
    public static List<FeedItem> Parse(string streamsJson, DateTimeOffset now)
    {
        var items = new List<FeedItem>();
        using var doc = JsonDocument.Parse(streamsJson);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return items;
        foreach (var s in data.EnumerateArray())
        {
            var login = DiscordFeed.Str(s, "user_login");
            if (login == null || !LoginPattern().IsMatch(login)) continue;
            var name = DiscordFeed.Str(s, "user_name") ?? login;
            var game = DiscordFeed.Str(s, "game_name") ?? "";
            var up = DateTimeOffset.TryParse(DiscordFeed.Str(s, "started_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var started)
                ? Uptime(now - started) : "";
            var viewers = s.TryGetProperty("viewer_count", out var v) && v.TryGetInt64(out var n) ? Viewers(n) : "";
            var thumb = DiscordFeed.Str(s, "thumbnail_url")?.Replace("{width}", "192").Replace("{height}", "108");
            items.Add(new FeedItem(DiscordFeed.Clip(name, 60), DiscordFeed.Clip(game == "" ? up : up == "" ? game : $"{game} · {up}", 120),
                "", viewers, $"https://www.twitch.tv/{login}", thumb != null && IsTwitchImage(thumb) ? thumb : null));
        }
        return items;
    }

    /// <summary>h:mm live.</summary>
    public static string Uptime(TimeSpan t) => t < TimeSpan.Zero ? "0:00" : $"{(int)t.TotalHours}:{t.Minutes:00}";

    /// <summary>812, 3.1k, 12.4k, 123k, 1.2M.</summary>
    public static string Viewers(long n) => n switch
    {
        < 1000 => n.ToString(CultureInfo.InvariantCulture),
        < 100_000 => (n / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "k",
        < 1_000_000 => (n / 1000).ToString(CultureInfo.InvariantCulture) + "k",
        _ => (n / 1_000_000.0).ToString("0.0", CultureInfo.InvariantCulture) + "M",
    };

    /// <summary>Stream previews come only from Twitch's image CDN.</summary>
    public static bool IsTwitchImage(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" && u.Host == "static-cdn.jtvnw.net";

    [GeneratedRegex("^[A-Za-z0-9_]{1,25}$")] private static partial Regex LoginPattern();
}
