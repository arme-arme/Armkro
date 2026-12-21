using System.Diagnostics;
using Armkro.Core.Privacy;

namespace Armkro.Tests;

/// <summary>
/// A page decides how long its request addresses are (Chromium allows 2 MB). Before 0.6.1 one repetitive address could
/// make a single filter check take seconds to minutes; on Windows that froze every window.
/// </summary>
public class HostileUrlTests
{
    private static FilterEngine Build(string rules)
    {
        var builder = new FilterEngineBuilder();
        builder.AddList("test", FilterCategory.Trackers, rules);
        return builder.Build();
    }

    private static (bool Blocked, double Ms) Time(FilterEngine engine, string url)
    {
        var watch = Stopwatch.StartNew();
        var blocked = engine.Match(url, "example.com", ResourceType.Image, CategoryMask.All).Blocked;
        return (blocked, watch.Elapsed.TotalMilliseconds);
    }

    [Fact]
    public void EndAnchoredWildcardRule_IsLinearInTheUrl()
    {
        // EasyPrivacy's "://plausible.*/api/event|" took 194 s on a 20 KB address of "u=https://plausible.io/a&" x 800.
        var engine = Build("://plausible.*/api/event|");
        var hostile = "https://x.example.net/?" + string.Concat(Enumerable.Repeat("u=https://plausible.io/a&", 800));
        var (blocked, ms) = Time(engine, hostile);
        Assert.False(blocked);
        Assert.True(ms < 1000, $"took {ms:F0} ms");
        Assert.True(engine.Match(hostile + "/x/plausible.io/api/event", "example.com", ResourceType.Image, CategoryMask.All).Blocked);
    }

    [Fact]
    public void RepeatedToken_ChecksItsRulesOnce()
    {
        var rules = string.Join('\n', Enumerable.Range(0, 300).Select(i => $"/analytics/collect{i}^"));
        var engine = Build(rules);
        var hostile = "https://x.example.net/" + string.Concat(Enumerable.Repeat("analytics/", 4000));
        var (blocked, ms) = Time(engine, hostile);
        Assert.False(blocked);
        Assert.True(ms < 1000, $"took {ms:F0} ms");
        Assert.True(engine.Match(hostile + "analytics/collect7?x", "example.com", ResourceType.Image, CategoryMask.All).Blocked);
    }

    [Theory]
    [InlineData("/track^|", "https://a.example/track", true)]
    [InlineData("/track^|", "https://a.example/track/", true)]
    [InlineData("/track^|", "https://a.example/track/x", false)]
    [InlineData("/a*/b^^|", "https://a.example/a/b", true)]
    [InlineData("/a*/b^^|", "https://a.example/a/b?", true)]
    [InlineData("/a*/b^^|", "https://a.example/a/b??", true)]
    [InlineData("/a*/b^^|", "https://a.example/a/b??x", false)]
    [InlineData("/x/*.gif|", "https://a.example/x/1.gif?a", false)]
    [InlineData("/x/*.gif|", "https://a.example/x/1.gif?a.gif", true)]
    [InlineData("|https://a.example/*/end|", "https://a.example/q/end", true)]
    [InlineData("||a.example/*/end|", "https://sub.a.example/q/end", true)]
    [InlineData("||a.example/*/end|", "https://sub.a.example/q/end/", false)]
    public void EndAnchor_KeepsItsMeaning(string rule, string url, bool expected)
        => Assert.Equal(expected, Build(rule).Match(url, "example.com", ResourceType.Image, CategoryMask.All).Blocked);
}
