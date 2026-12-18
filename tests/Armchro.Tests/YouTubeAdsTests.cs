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
