using Armkro.Core.Privacy;

namespace Armkro.Tests;

/// <summary>Android's request-type guess (the app has no resource types from its WebView).</summary>
public class RequestTypeGuessTests
{
    private static FilterEngine Build(string rules)
    {
        var builder = new FilterEngineBuilder();
        builder.AddList("easyprivacy", FilterCategory.Trackers, rules);
        return builder.Build();
    }

    private const string VideoPlayback = "https://rr1---sn-cpux-8ov6.googlevideo.com/videoplayback?expire=1&ei=x&itag=18";

    [Fact]
    public void ExtensionlessRequest_IsNeverGuessedAsPing()
    {
        var type = RequestTypeGuess.Guess(VideoPlayback, "*/*", hasPingHeader: false);
        Assert.Equal(ResourceType.Script | ResourceType.XmlHttpRequest | ResourceType.Other, type);
        Assert.Equal(ResourceType.None, type & ResourceType.Ping);
    }

    [Fact]
    public void EasyPrivacyThirdPartyPingRule_NoLongerBlocksYouTubeVideoOrApiCalls()
    {
        var engine = Build("*$ping,third-party");
        foreach (var url in new[] { VideoPlayback, "https://api.example.net/v1/items", "https://www.gstatic.com/youtube/img/lottie/x/y_v5" })
        {
            var type = RequestTypeGuess.Guess(url, "*/*", hasPingHeader: false);
            Assert.False(engine.Match(url, "m.youtube.com", type, CategoryMask.All).Blocked, url);
        }
    }

    [Fact]
    public void HyperlinkAuditingPing_IsStillBlockedByThePingRule()
    {
        var engine = Build("*$ping,third-party");
        var type = RequestTypeGuess.Guess("https://tracker.example.net/click", "*/*", hasPingHeader: true);
        Assert.Equal(ResourceType.Ping, type);
        Assert.True(engine.Match("https://tracker.example.net/click", "news.example.org", type, CategoryMask.All).Blocked);
    }

    [Fact]
    public void AddressRules_StillBlockBeaconsAndTrackingCalls()
    {
        var engine = Build("""
            ||youtube.com/api/stats/qoe?
            ||g.doubleclick.net^
            /analytics4.php$ping
            """);
        Assert.True(engine.Match("https://m.youtube.com/api/stats/qoe?event=streamingstats", "m.youtube.com",
            RequestTypeGuess.Guess("https://m.youtube.com/api/stats/qoe?event=streamingstats", "*/*", false), CategoryMask.All).Blocked);
        Assert.True(engine.Match("https://googleads.g.doubleclick.net/pagead/id", "m.youtube.com",
            RequestTypeGuess.Guess("https://googleads.g.doubleclick.net/pagead/id", "*/*", false), CategoryMask.All).Blocked);
    }

    [Theory]
    [InlineData("https://cdn.example.net/app.js", null, ResourceType.Script)]
    [InlineData("https://cdn.example.net/site.css", null, ResourceType.Stylesheet)]
    [InlineData("https://cdn.example.net/x", "image/avif,image/webp,*/*", ResourceType.Image)]
    [InlineData("https://cdn.example.net/x", "application/json", ResourceType.XmlHttpRequest)]
    [InlineData("https://cdn.example.net/seg.m4s?range=1", null, ResourceType.Media)]
    [InlineData("wss://live.example.net/socket", null, ResourceType.WebSocket)]
    [InlineData("https://cdn.example.net/frame.html#x", null, ResourceType.Subdocument)]
    public void KnownKinds_AreGuessedFromAcceptOrExtension(string url, string? accept, ResourceType expected)
        => Assert.Equal(expected, RequestTypeGuess.Guess(url, accept, hasPingHeader: false));
}
