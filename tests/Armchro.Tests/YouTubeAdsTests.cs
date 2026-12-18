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
        Assert.Contains("[].includes(h)", script); // nothing paused
        Assert.Contains("const K=['adPlacements','adSlots','playerAds'];", script);
        Assert.DoesNotContain("__HOSTS__", script);
        Assert.DoesNotContain("__PAUSED__", script);
        Assert.DoesNotContain("postMessage", script); // gives the page no channel to the browser
    }

    [Fact]
    public void PausedHostsAreEmbeddedAndUnknownNamesAreDropped()
    {
        var script = YouTubeAds.BuildScript(["WWW.YouTube.com", "m.youtube.com", "evil'];alert(1);//"]);
        Assert.Contains("['www.youtube.com','m.youtube.com'].includes(h)", script);
        Assert.DoesNotContain("alert", script);
    }
}
