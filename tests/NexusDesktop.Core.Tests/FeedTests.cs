using NexusDesktop.Core.Bridge;
using NexusDesktop.Core.Config;
using NexusDesktop.Core.Feeds;

namespace NexusDesktop.Core.Tests;

public class FeedTests
{
    static readonly TimeZoneInfo Helsinki = TimeZoneInfo.CreateCustomTimeZone("t", TimeSpan.FromHours(2), "t", "t");
    static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);   // 14.00 local

    const string Messages = """
    [
      {"id":"1300000000000000003","timestamp":"2026-12-11T11:30:00+00:00","content":"",
       "author":{"id":"1111111111111111111","username":"FeedBot","bot":true},
       "embeds":[{"title":"Brew log · event due","description":"**Ginger · F2 7**\nFri 11.12. 13.00"}]},
      {"id":"1300000000000000002","timestamp":"2026-12-11T10:00:00+00:00","content":"hello there",
       "author":{"id":"2222222222222222222","username":"someone"},"embeds":[]},
      {"id":"1300000000000000001","timestamp":"2026-12-09T08:00:00+00:00","content":"PortWatch notifier started\nwatching 4 repos",
       "author":{"id":"1111111111111111111","username":"FeedBot","bot":true},"embeds":[]},
      {"id":"1300000000000000000","timestamp":"2026-12-08T08:00:00+00:00","content":"",
       "author":{"id":"1111111111111111111","username":"FeedBot","bot":true},
       "embeds":[{"title":"Current Deadlock versions","fields":[{"name":"Regular","value":"`5871`"}]}]}
    ]
    """;

    [Fact]
    public void Discord_rows_are_the_bots_posts_with_title_text_time_and_link()
    {
        var rows = DiscordFeed.Parse(Messages, "1111111111111111111", "100000000000000001", "100000000000000002", Now, Helsinki, 10);
        Assert.Equal(3, rows.Count);
        Assert.Equal(new FeedItem("Brew log · event due", "Ginger · F2 7", "13.30", "",
            "https://discord.com/channels/100000000000000001/100000000000000002/1300000000000000003"), rows[0]);
        Assert.Equal(("PortWatch notifier started", "watching 4 repos", "9.12."), (rows[1].Title, rows[1].Text, rows[1].Time));
        Assert.Equal(("Current Deadlock versions", "Regular: 5871"), (rows[2].Title, rows[2].Text));
        Assert.Single(DiscordFeed.Parse(Messages, "1111111111111111111", "1", "2", Now, Helsinki, 1));
    }

    [Fact]
    public void Discord_markdown_becomes_plain_text()
    {
        Assert.Equal("see the site now", DiscordFeed.Plain("see [the site](https://x.example) **now**"));
        Assert.Equal("hi", DiscordFeed.Plain("<@123456789012345678> hi"));
        Assert.False(DiscordFeed.IsSnowflake("12ab"));
        Assert.True(DiscordFeed.IsSnowflake("100000000000000002"));
    }

    const string Streams = """
    {"data":[
      {"user_login":"cozy_builds","user_name":"Cozy_Builds","game_name":"Minecraft","viewer_count":812,
       "started_at":"2026-12-11T06:50:00Z","thumbnail_url":"https://static-cdn.jtvnw.net/previews-ttv/live_user_cozy_builds-{width}x{height}.jpg"},
      {"user_login":"bad login!","user_name":"x","viewer_count":1},
      {"user_login":"big_one","user_name":"Big_One","game_name":"","viewer_count":12400,"started_at":"2026-12-11T11:59:00Z",
       "thumbnail_url":"https://evil.example/x.jpg"}
    ]}
    """;

    [Fact]
    public void Twitch_rows_have_channel_game_uptime_viewers_link_and_a_safe_preview()
    {
        var rows = TwitchFeed.Parse(Streams, Now);
        Assert.Equal(2, rows.Count);
        Assert.Equal(new FeedItem("Cozy_Builds", "Minecraft · 5:10", "", "812", "https://www.twitch.tv/cozy_builds",
            "https://static-cdn.jtvnw.net/previews-ttv/live_user_cozy_builds-192x108.jpg"), rows[0]);
        Assert.Equal(("0:01", "12.4k", null), (rows[1].Text, rows[1].Meta, rows[1].ThumbUrl));
        Assert.Equal("3.1k", TwitchFeed.Viewers(3100));
        Assert.Equal("123k", TwitchFeed.Viewers(123_456));
        Assert.Equal("1.2M", TwitchFeed.Viewers(1_234_567));
    }

    [Fact]
    public void Feed_settings_are_checked()
    {
        var c = DefaultRoom.Create();
        Assert.Empty(ConfigValidator.Validate(c));
        c.Feeds.Discord.ChannelId = "general";
        c.Feeds.Twitch.ClientId = "NOT valid";
        c.Feeds.Twitch.PollSeconds = 5;
        var e = ConfigValidator.Validate(c);
        Assert.Contains(e, x => x.Contains("channelId"));
        Assert.Contains(e, x => x.Contains("clientId"));
        Assert.Contains(e, x => x.Contains("twitch.pollSeconds"));
    }

    [Fact]
    public void Row_clicks_are_checked()
    {
        Assert.True(BridgeProtocol.TryParse("{\"type\":\"openFeedItem\",\"panel\":\"twitch\",\"index\":2}", out var m, out _));
        Assert.Equal(new OpenFeedItemMessage("twitch", 2), m);
        Assert.True(BridgeProtocol.TryParse("{\"type\":\"openFeedItem\",\"panel\":\"discord\",\"index\":-1}", out _, out _));
        Assert.False(BridgeProtocol.TryParse("{\"type\":\"openFeedItem\",\"panel\":\"discord\",\"index\":-2}", out _, out _));
        Assert.False(BridgeProtocol.TryParse("{\"type\":\"openFeedItem\",\"panel\":\"discord\",\"index\":\"1\"}", out _, out _));
        Assert.False(BridgeProtocol.TryParse("{\"type\":\"openFeedItem\",\"panel\":\"steam\",\"index\":1}", out _, out _));
    }
}
