using Armchro.Core.Privacy;

namespace Armchro.Tests;

public class FilterEngineTests
{
    private static FilterEngine Build(string rules, FilterCategory category = FilterCategory.Ads)
    {
        var builder = new FilterEngineBuilder();
        builder.AddList("test", category, rules);
        return builder.Build();
    }

    private static bool Blocks(FilterEngine engine, string url, string? pageHost = "example.org", ResourceType type = ResourceType.Script)
        => engine.Match(url, pageHost, type, CategoryMask.All).Blocked;

    [Theory]
    [InlineData("https://doubleclick.net/ad.js", true)]
    [InlineData("https://stats.g.doubleclick.net/x", true)]
    [InlineData("http://ad.doubleclick.net:8080/x", true)]
    [InlineData("https://notdoubleclick.net/x", false)]
    [InlineData("https://doubleclick.net.example.org/x", false)]
    public void HostAnchorRule_MatchesDomainAndSubdomainsOnly(string url, bool expected)
    {
        var engine = Build("||doubleclick.net^");
        Assert.Equal(expected, Blocks(engine, url));
    }

    [Fact]
    public void HostsFileAndBareDomainEntries_AreSupported()
    {
        var engine = Build("""
            # hosts comment
            0.0.0.0 tracker.example
            127.0.0.1 ads.example.com # inline
            0.0.0.0 localhost
            badsite.net
            """);
        Assert.True(Blocks(engine, "https://tracker.example/pixel.gif"));
        Assert.True(Blocks(engine, "https://ads.example.com/x"));
        Assert.True(Blocks(engine, "https://cdn.badsite.net/x"));
        Assert.False(Blocks(engine, "http://localhost/x"));
    }

    [Theory]
    [InlineData("https://example.com/ads/banner.png", true)]
    [InlineData("https://example.com/uploads/banner.png", false)]
    [InlineData("https://cdn.site.org/a/ads/b", true)]
    public void PlainPattern_IsSubstringMatch(string url, bool expected)
    {
        var engine = Build("/ads/*");
        Assert.Equal(expected, Blocks(engine, url));
    }

    [Theory]
    [InlineData("https://example.com/banner/img/ad.gif", true)]
    [InlineData("https://example.com/banner/ad.gif", true)]
    [InlineData("https://example.com/img/ad.gif", false)]
    public void Wildcards_Work(string url, bool expected)
    {
        var engine = Build("/banner/*/ad.gif|\n/banner/ad.gif|");
        Assert.Equal(expected, Blocks(engine, url));
    }

    [Theory]
    [InlineData("https://example.com/track?id=1", true)]
    [InlineData("https://example.com/track", true)]
    [InlineData("https://example.com/tracker.js", false)]
    public void Separator_MatchesNonWordOrEnd(string url, bool expected)
    {
        var engine = Build("/track^");
        Assert.Equal(expected, Blocks(engine, url));
    }

    [Fact]
    public void StartAndEndAnchors_Work()
    {
        var engine = Build("|https://cdn.example.com/x.js|");
        Assert.True(Blocks(engine, "https://cdn.example.com/x.js"));
        Assert.False(Blocks(engine, "https://cdn.example.com/x.js?v=1"));
        Assert.False(Blocks(engine, "https://other.com/?u=https://cdn.example.com/x.js"));
    }

    [Fact]
    public void ExceptionRule_Unblocks()
    {
        var engine = Build("""
            ||ads.example.com^
            @@||ads.example.com/allowed/
            """);
        Assert.True(Blocks(engine, "https://ads.example.com/banner.js"));
        Assert.False(Blocks(engine, "https://ads.example.com/allowed/lib.js"));
    }

    [Fact]
    public void ImportantRule_OverridesException()
    {
        var engine = Build("""
            ||evil.example^$important
            @@||evil.example^
            """);
        Assert.True(Blocks(engine, "https://evil.example/x"));
    }

    [Fact]
    public void ThirdPartyOption_RespectsPageContext()
    {
        var engine = Build("||cdn.tracker.com^$third-party");
        Assert.True(Blocks(engine, "https://cdn.tracker.com/t.js", pageHost: "news.example.org"));
        Assert.False(Blocks(engine, "https://cdn.tracker.com/t.js", pageHost: "www.tracker.com"));
    }

    [Fact]
    public void FirstPartyOption_RespectsPageContext()
    {
        var engine = Build("/collect$~third-party");
        Assert.True(Blocks(engine, "https://www.shop.com/collect?x", pageHost: "shop.com"));
        Assert.False(Blocks(engine, "https://analytics.other.com/collect?x", pageHost: "shop.com"));
    }

    [Fact]
    public void TypeOptions_RestrictResourceTypes()
    {
        var engine = Build("||widgets.example.com^$script,image\n/popunder.$~image");
        Assert.True(Blocks(engine, "https://widgets.example.com/w.js", type: ResourceType.Script));
        Assert.True(Blocks(engine, "https://widgets.example.com/w.png", type: ResourceType.Image));
        Assert.False(Blocks(engine, "https://widgets.example.com/w.css", type: ResourceType.Stylesheet));
        Assert.True(Blocks(engine, "https://x.com/popunder.js", type: ResourceType.Script));
        Assert.False(Blocks(engine, "https://x.com/popunder.png", type: ResourceType.Image));
    }

    [Fact]
    public void DomainOption_LimitsToPages()
    {
        var engine = Build("/sponsored/*$domain=news.com|~sports.news.com");
        Assert.True(Blocks(engine, "https://img.cdn.com/sponsored/1.jpg", pageHost: "www.news.com"));
        Assert.False(Blocks(engine, "https://img.cdn.com/sponsored/1.jpg", pageHost: "sports.news.com"));
        Assert.False(Blocks(engine, "https://img.cdn.com/sponsored/1.jpg", pageHost: "blog.org"));
    }

    [Fact]
    public void TopLevelDocuments_AreNotBlockedByAdRules()
    {
        var engine = Build("||ads.example.com^");
        Assert.False(engine.Match("https://ads.example.com/", null, ResourceType.Document, CategoryMask.All).Blocked);
    }

    [Fact]
    public void MaliciousLists_BlockDocuments()
    {
        var engine = Build("||phish.example^\n0.0.0.0 malware.example", FilterCategory.Malicious);
        Assert.True(engine.Match("https://phish.example/login", null, ResourceType.Document, CategoryMask.All).Blocked);
        Assert.True(engine.Match("https://malware.example/", null, ResourceType.Document, CategoryMask.All).Blocked);
    }

    [Theory]
    [InlineData("https://evil.example/bins/payload.exe", true)]
    [InlineData("https://cdn.evil.example/bins/payload.exe?x=1", true)]
    [InlineData("http://evil.example/bins/payload.exe2", true)]
    [InlineData("https://evil.example/bins/other.exe", false)]
    [InlineData("https://evil.example:8080/bins/payload.exe", false)]
    [InlineData("https://notevil.example/bins/payload.exe", false)]
    [InlineData("https://evil.example.org/bins/payload.exe", false)]
    public void HostPathRules_MatchLikeAdblockPatterns(string url, bool expected)
    {
        var engine = Build("||evil.example/bins/payload.exe", FilterCategory.Malicious);
        Assert.Equal(expected, engine.Match(url, null, ResourceType.Document, CategoryMask.All).Blocked);
    }

    [Theory]
    [InlineData("https://x.test/dl/a", true)]
    [InlineData("https://x.test/dl/a?q", true)]
    [InlineData("https://x.test/dl/ab", false)]
    [InlineData("https://x.test/end", true)]
    [InlineData("https://x.test/end/", false)]
    public void HostPathRules_SeparatorAndEndAnchor(string url, bool expected)
    {
        var engine = Build("||x.test/dl/a^\n||x.test/end|");
        var result = engine.Match(url, "page.test", ResourceType.Script, CategoryMask.All);
        Assert.Equal(expected, result.Blocked);
        if (expected)
        {
            Assert.StartsWith("||x.test/", result.Rule);
        }
    }

    [Fact]
    public void HostPathRules_HonourExceptions()
    {
        var engine = Build("||ads.test/banner/\n@@||ads.test/banner/ok.png");
        Assert.True(Blocks(engine, "https://ads.test/banner/1.png"));
        Assert.False(Blocks(engine, "https://ads.test/banner/ok.png"));
    }

    [Fact]
    public void DisabledCategories_AreIgnored()
    {
        var engine = Build("||tracker.example^", FilterCategory.Trackers);
        Assert.False(engine.Match("https://tracker.example/p", "a.com", ResourceType.Image, CategoryMask.Ads).Blocked);
        Assert.True(engine.Match("https://tracker.example/p", "a.com", ResourceType.Image, CategoryMask.Trackers).Blocked);
    }

    [Theory]
    [InlineData("/ads/$redirect=noop.js")]
    [InlineData("/^https?:\\/\\/ads/")]
    [InlineData("example.com##+js(nobab)")]
    [InlineData("example.com#?#div:has-text(Sponsored)")]
    [InlineData("||ads.com^$popup")]
    [InlineData("*$csp=script-src 'none'")]
    public void UnsupportedRules_AreSkipped(string rule)
    {
        var builder = new FilterEngineBuilder();
        var stats = builder.AddList("t", FilterCategory.Ads, rule);
        Assert.Equal(1, stats.Unsupported);
        Assert.False(Blocks(builder.Build(), "https://ads.com/ads/x.js"));
    }

    [Fact]
    public void NonHttpUrls_AreNeverBlocked()
    {
        var engine = Build("/ads/*");
        Assert.False(Blocks(engine, "data:text/html,/ads/"));
        Assert.False(Blocks(engine, "blob:https://x.com/ads/1"));
    }

    [Fact]
    public void PageLevelException_DisablesCosmeticAndBlocking()
    {
        var engine = Build("""
            ||ads.example.com^
            @@||trusted.org^$document
            @@||news.org^$elemhide
            """);
        Assert.Equal(PageExceptionFlags.Document, engine.GetPageExceptions("https://www.trusted.org/page"));
        Assert.Equal(PageExceptionFlags.ElemHide, engine.GetPageExceptions("https://news.org/"));
        Assert.Equal(PageExceptionFlags.None, engine.GetPageExceptions("https://other.org/"));
    }

    [Fact]
    public void CosmeticFilters_GenericSpecificAndExceptions()
    {
        var engine = Build("""
            ##.ad-banner
            ##.sponsored-box
            example.com##.promo
            example.com#@#.sponsored-box
            ~nohide.com##.global-ad
            google.*##.entity-only
            """);

        var css = engine.GetCosmeticCss("www.example.com", includeGeneric: true, PageExceptionFlags.None);
        Assert.Contains(".promo{display:none!important}", css);
        Assert.Contains(".ad-banner{", css);
        Assert.DoesNotContain(".sponsored-box{", css);
        Assert.DoesNotContain("entity-only", css);

        var other = engine.GetCosmeticCss("other.org", includeGeneric: true, PageExceptionFlags.None);
        Assert.Contains(".sponsored-box{", other);
        Assert.DoesNotContain(".promo{", other);

        Assert.DoesNotContain(".global-ad{", engine.GetCosmeticCss("nohide.com", true, PageExceptionFlags.None));
        Assert.Equal(string.Empty, engine.GetCosmeticCss("example.com", true, PageExceptionFlags.ElemHide));

        var specificOnly = engine.GetCosmeticCss("example.com", includeGeneric: false, PageExceptionFlags.None);
        Assert.Contains(".promo{", specificOnly);
        Assert.DoesNotContain(".ad-banner{", specificOnly);
    }

    [Fact]
    public void CosmeticSelectors_CannotInjectCss()
    {
        var engine = Build("##div}body{display:none");
        Assert.Equal(string.Empty, engine.GetCosmeticCss("a.com", true, PageExceptionFlags.None));
    }

    [Fact]
    public void BuiltInLists_ParseWithoutUnsupportedRules()
    {
        var builder = new FilterEngineBuilder();
        var ads = builder.AddList("ads", FilterCategory.Ads, BuiltInFilters.Ads);
        var trackers = builder.AddList("trackers", FilterCategory.Trackers, BuiltInFilters.Trackers);
        Assert.Equal(0, ads.Unsupported);
        Assert.Equal(0, trackers.Unsupported);
        var engine = builder.Build();
        Assert.True(Blocks(engine, "https://www.google-analytics.com/analytics.js", "shop.com"));
        Assert.True(Blocks(engine, "https://connect.facebook.net/en_US/fbevents.js", "shop.com"));
        Assert.True(Blocks(engine, "https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js", "blog.com"));
        Assert.False(Blocks(engine, "https://www.google.com/search?q=test", "google.com"));
        Assert.False(Blocks(engine, "https://cdn.segment.com/analytics.js", "segment.com"));
        Assert.True(Blocks(engine, "https://cdn.segment.com/analytics.js", "shop.com"));
    }

    [Fact]
    public void TokenPicker_AvoidsPartialTokens()
    {
        var parsed = new FilterEngineBuilder();
        parsed.AddList("t", FilterCategory.Ads, "ads-*-banner");
        var engine = parsed.Build();
        Assert.True(Blocks(engine, "https://x.com/myads-top-banner.png"));
        Assert.True(Blocks(engine, "https://x.com/ads-left-bannerlarge.png"));
    }

    [Fact]
    public void MatchingIsFastEnough()
    {
        var builder = new FilterEngineBuilder();
        var rules = new System.Text.StringBuilder();
        for (var i = 0; i < 50_000; i++)
        {
            rules.Append("||host").Append(i).AppendLine(".example^");
            rules.Append("/path").Append(i).AppendLine("/banner.");
        }

        builder.AddList("big", FilterCategory.Ads, rules.ToString());
        var engine = builder.Build();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var blocked = 0;
        for (var i = 0; i < 20_000; i++)
        {
            if (Blocks(engine, $"https://cdn{i}.site.com/assets/app.{i}.js?v=1&ref=home", "site.com"))
            {
                blocked++;
            }
        }

        sw.Stop();
        Assert.Equal(0, blocked);
        Assert.True(Blocks(engine, "https://a.host49999.example/x"));
        Assert.True(Blocks(engine, "https://a.com/path123/banner.png"));
        Assert.True(sw.ElapsedMilliseconds < 2000, $"20k lookups took {sw.ElapsedMilliseconds} ms");
    }
}
