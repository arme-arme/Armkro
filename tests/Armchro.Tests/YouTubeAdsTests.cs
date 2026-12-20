using Armchro.Core.Privacy;
using Xunit;

namespace Armchro.Tests;

public class YouTubeAdsTests
{
    [Theory]
    [InlineData("www.youtube.com", true)]
    [InlineData("m.youtube.com", true)]
    [InlineData("music.youtube.com", true)]
    [InlineData("www.youtube-nocookie.com", true)]
    [InlineData("WWW.YOUTUBE.COM", true)]
    [InlineData("youtube.com.evil.example", false)]
    [InlineData("notyoutube.com", false)]
    [InlineData("googlevideo.com", false)]
    [InlineData(null, false)]
    public void OnlyYouTubeHostsAreRecognized(string? host, bool expected)
        => Assert.Equal(expected, YouTubeAds.IsYouTubeHost(host));

    [Fact]
    public void ScriptIsLimitedToYouTubeAndRemovesOnlyTheAdFields()
    {
        var script = YouTubeAds.BuildScript([]);
        Assert.Contains("['youtube.com','www.youtube.com','m.youtube.com','music.youtube.com','youtube-nocookie.com','www.youtube-nocookie.com'].includes(h)", script);
        Assert.Contains("[].some(", script); // nothing paused
        Assert.Contains("const K=['adPlacements','adSlots','playerAds'];", script);
        Assert.DoesNotContain("__HOSTS__", script);
        Assert.DoesNotContain("__PAUSED__", script);
        Assert.DoesNotContain("postMessage", script); // gives the page no channel to the browser
    }

    [Fact]
    public void PauseIsDecidedByThePageInTheTabNotByTheFrame()
    {
        var script = YouTubeAds.BuildScript([]);
        Assert.Contains("location.ancestorOrigins", script);
        Assert.Contains("a[a.length-1]", script); // the top frame's origin
    }

    [Fact]
    public void SkipFallbackNeverSeeks()
    {
        // An ad stitched into the video's own stream would make a seek to the end skip the real video.
        var script = YouTubeAds.BuildScript([]);
        Assert.DoesNotContain("currentTime", script);
        Assert.DoesNotContain("fastSeek", script);
        Assert.Contains("playbackRate=16", script);
    }

    [Fact]
    public void FakeBufferingRecoveryIsLimitedToTheWatchPageAndStartsOnlyAfterAStall()
    {
        var script = YouTubeAds.BuildScript([]);
        Assert.Contains("const W=h==='www.youtube.com'&&window.top===window;", script); // not in embeds, not on other hosts
        Assert.Contains("if(!location.pathname.startsWith('/watch'))return;", script);
        // Player requests are changed only once a stall picked a variant, and only the player request itself.
        Assert.Contains("if(o&&typeof o==='object'&&o.attestationRequest&&o.context&&o.context.client&&o.playbackContext){", script);
        Assert.Contains("if(mi>=0&&mi<M.length){", script);
        // The message is hidden by its exact text (YouTube's player writes it in English in every language).
        Assert.Contains("startsWith('Experiencing interruptions?')", script);
        Assert.Contains("let mi=-1,", script);
        // A stall counts only when YouTube announces it and the player has no video data at all.
        Assert.Contains("buffer_health_seconds==='0.00 s'&&s.resolution==='0x0'", script);
        // At most one reload per variant for each video; after the last variant the player is left alone.
        Assert.Contains("if(next<0||reloads>M.length)return;", script);
        Assert.Contains("if(mi>=M.length)return;", script);
    }

    [Fact]
    public void PausedSitesAreEmbeddedAndAnythingThatIsNotAHostNameIsDropped()
    {
        var script = YouTubeAds.BuildScript(["Example.COM", "www.youtube.com", "example.com", "evil'];alert(1);//", "a b.com", "</script>", ""]);
        Assert.Contains("['example.com','www.youtube.com'].some(", script);
        Assert.DoesNotContain("alert", script);
        Assert.DoesNotContain("</script>", script);
    }

    [Fact]
    public void AndroidOriginRulesCoverExactlyTheYouTubeHostsOverHttps()
        => Assert.Equal(YouTubeAds.Hosts.Select(h => "https://" + h), YouTubeAds.OriginRules);
}
