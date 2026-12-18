using Armchro.Core.Navigation;
using Armchro.Core.Privacy;

namespace Armchro.Tests;

/// <summary>
/// The compact rule stores (0.4.0) must give exactly the results of the straightforward implementations they replace:
/// checked against a reference on randomized rules and requests, including duplicate paths in different lists,
/// separators, end anchors, document rules and disabled categories.
/// </summary>
public class CompactRuleSetTests
{
    private static readonly string[] PathParts = { "/", "a", "b", "ab", "x", ".", "-", "?", "=", "%2f", "1", "12", "/a", "/ab" };

    /// <summary>The 0.3.0 implementation: rules in insertion order, the first that matches wins.</summary>
    private static int Reference(List<PathRuleSet.Rule> rules, string host, string lowerUrl, int hostEnd, CategoryMask enabled, ResourceType type)
    {
        foreach (var r in rules.Where(r => r.Host == host).OrderBy(r => r.Order))
        {
            if ((enabled & r.Category.ToMask()) == 0 || (type == ResourceType.Document && !r.IncludesDocument))
            {
                continue;
            }

            if (hostEnd + r.Path.Length > lowerUrl.Length || string.CompareOrdinal(lowerUrl, hostEnd, r.Path, 0, r.Path.Length) != 0)
            {
                continue;
            }

            var end = hostEnd + r.Path.Length;
            var ok = r.EndAnchor
                ? end == lowerUrl.Length || (r.TrailingSeparator && end == lowerUrl.Length - 1 && !(char.IsAsciiLetterOrDigit(lowerUrl[end]) || lowerUrl[end] is '_' or '-' or '.' or '%'))
                : !r.TrailingSeparator || end == lowerUrl.Length || !(char.IsAsciiLetterOrDigit(lowerUrl[end]) || lowerUrl[end] is '_' or '-' or '.' or '%');
            if (ok)
            {
                return r.Order;
            }
        }

        return -1;
    }

    private static string RandomPath(Random random, int maxParts)
    {
        var parts = random.Next(1, maxParts + 1);
        var path = "/";
        for (var i = 0; i < parts; i++)
        {
            path += PathParts[random.Next(PathParts.Length)];
        }

        return path;
    }

    [Fact]
    public void PathRules_FindExactlyTheFirstMatchingRule()
    {
        var random = new Random(12345);
        string[] hosts = { "github.com", "raw.githubusercontent.com", "a.b.example.org" };
        var rules = new List<PathRuleSet.Rule>();
        for (var i = 0; i < 4000; i++)
        {
            rules.Add(new PathRuleSet.Rule(hosts[random.Next(hosts.Length)], RandomPath(random, 4), (FilterCategory)random.Next(5), random.Next(6),
                random.Next(2) == 0, random.Next(3) == 0, random.Next(4) == 0, i));
        }

        // Duplicate paths with other categories, lists and flags.
        foreach (var r in rules.Take(300).ToList())
        {
            rules.Add(r with { Category = (FilterCategory)random.Next(5), ListIndex = random.Next(6), TrailingSeparator = !r.TrailingSeparator, Order = rules.Count });
        }

        var set = new PathRuleSet(rules);
        var checkedCount = 0;
        var matched = 0;
        for (var i = 0; i < 20000; i++)
        {
            var host = hosts[random.Next(hosts.Length)];
            var url = "https://" + host + RandomPath(random, 6);
            var hostEnd = 8 + host.Length;
            var enabled = (CategoryMask)random.Next(1, 32);
            var type = random.Next(4) == 0 ? ResourceType.Document : ResourceType.Script;
            var expected = Reference(rules, host, url, hostEnd, enabled, type);
            var found = set.Find(host.AsSpan(), url, hostEnd, enabled, type);
            Assert.True(expected == (found < 0 ? -1 : set.Order(found)),
                $"{url} enabled {enabled} {type}: expected rule {expected}, found {(found < 0 ? "none" : set.Order(found) + " " + set.Describe(found, host))}");
            if (found >= 0)
            {
                var rule = rules[expected];
                Assert.Equal(rule.Category, set.Category(found));
                Assert.Equal(rule.ListIndex, set.ListIndex(found));
                Assert.Equal(Describe(rule), set.Describe(found, host));
                matched++;
            }

            checkedCount++;
        }

        Assert.True(matched > 2000, $"only {matched} of {checkedCount} requests matched: the test does not exercise matching");
    }

    private static string Describe(PathRuleSet.Rule r) => "||" + r.Host + r.Path + (r.TrailingSeparator ? "^" : string.Empty) + (r.EndAnchor ? "|" : string.Empty);

    [Fact]
    public void PathRules_ThroughTheEngine_KeepListOrderAndRuleText()
    {
        var builder = new FilterEngineBuilder();
        builder.AddList("ads", FilterCategory.Ads, "||github.com/evil/\n||github.com/evil/x^");
        builder.AddList("malware", FilterCategory.Malicious, "||github.com/evil/\n||github.com/evil/payload.exe|");
        var engine = builder.Build();

        var ads = engine.Match("https://github.com/evil/payload.exe", "github.com", ResourceType.Script, CategoryMask.All);
        Assert.True(ads.Blocked);
        Assert.Equal(FilterCategory.Ads, ads.Category); // the first list wins, as in 0.3.0
        Assert.Equal("||github.com/evil/", ads.Rule);

        var malware = engine.Match("https://github.com/evil/payload.exe", "github.com", ResourceType.Script, CategoryMask.Malicious);
        Assert.Equal(FilterCategory.Malicious, malware.Category);
        Assert.Equal("ads", engine.ListName(ads.ListIndex));
        Assert.Equal("malware", engine.ListName(malware.ListIndex));
        Assert.False(engine.Match("https://github.com/good/repo", "github.com", ResourceType.Script, CategoryMask.All).Blocked);
        Assert.False(engine.Match("https://github.com/evilx", "github.com", ResourceType.Script, CategoryMask.All).Blocked);
        Assert.True(engine.Match("https://sub.github.com/evil/a", "x.org", ResourceType.Script, CategoryMask.All).Blocked); // parent host
    }

    [Fact]
    public void HostRules_LookupEqualsDictionary_IncludingNonAsciiHosts()
    {
        var random = new Random(7);
        var hosts = new Dictionary<string, FilterEngine.HostEntry>(StringComparer.Ordinal);
        for (var i = 0; i < 5000; i++)
        {
            var host = $"h{random.Next(100000)}.example{random.Next(50)}.com";
            hosts[host] = new FilterEngine.HostEntry((FilterCategory)random.Next(5), random.Next(10), random.Next(2) == 0);
        }

        hosts["bücher.example"] = new FilterEngine.HostEntry(FilterCategory.Trackers, 3, false);
        var set = new HostRuleSet(hosts);
        Assert.Equal(hosts.Count, set.Count);
        foreach (var (host, entry) in hosts)
        {
            Assert.True(set.TryGet(host.AsSpan(), out var found), host);
            Assert.Equal(entry, found);
            Assert.False(set.TryGet((host + "x").AsSpan(), out _));
            Assert.False(set.TryGet(host.AsSpan(1), out _) && !hosts.ContainsKey(host[1..]));
        }

        Assert.False(set.TryGet("example.com".AsSpan(), out _));
        Assert.False(set.TryGet("bucher.example".AsSpan(), out _));
    }

    [Theory]
    [InlineData("static.example.com", "www.example.com")]
    [InlineData("alice.github.io", "bob.github.io")]
    [InlineData("cdn.other.net", "example.com")]
    [InlineData("news.bbc.co.uk", "bbc.co.uk")]
    [InlineData("a.b.c.co.uk", "x.c.co.uk")]
    [InlineData("example.com.", "EXAMPLE.com")]
    [InlineData(".example.com", "example.com")]
    [InlineData("a..b.com", "b.com")]
    [InlineData("192.168.1.1", "192.168.1.1")]
    [InlineData("192.168.1.1", "1.168.1.1")]
    [InlineData("[::1]", "[::1]")]
    [InlineData("localhost", "localhost")]
    [InlineData("localhost", "example.com")]
    [InlineData("127.1", "127.1")]
    [InlineData("x.s3.amazonaws.com", "y.s3.amazonaws.com")]
    [InlineData("bücher.de", "www.bücher.de")]
    [InlineData("a.example.com", "")]
    public void ThirdParty_SpanVersionEqualsRegistrableDomainComparison(string request, string page)
    {
        var expected = string.IsNullOrEmpty(page)
                       || !string.Equals(DomainUtils.GetRegistrableDomain(request), DomainUtils.GetRegistrableDomain(page), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(expected, DomainUtils.IsThirdParty(request.AsSpan(), page));
        Assert.Equal(expected, DomainUtils.IsThirdParty(request, page));
    }
}
