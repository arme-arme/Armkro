using Armkro.Core.Navigation;
using Armkro.Core.Privacy;
using Armkro.Core.Settings;

namespace Armkro.Tests;

/// <summary>Fixes for the 2026-12-18 code review (Core findings 1, 2, 3 and 9; App finding 3).</summary>
public class ReviewFixTests
{
    private static FilterEngine Build(params (FilterCategory Category, string Rules)[] lists)
    {
        var builder = new FilterEngineBuilder();
        var i = 0;
        foreach (var (category, rules) in lists)
        {
            builder.AddList("list" + i++, category, rules);
        }

        return builder.Build();
    }

    private static BlockResult Check(FilterEngine engine, string url, string? pageHost, ResourceType type)
        => engine.Match(url, pageHost, type, CategoryMask.All);

    // ---------------------------------------------------------------- 1. exceptions vs dangerous sites

    [Fact]
    public void AdListException_DoesNotUndoADangerousSiteBlock()
    {
        // EasyList line 80520 and a phishing URL on storage.cloud.google.com (the review's real case).
        var engine = Build(
            (FilterCategory.Ads, "@@||cloud.google.com^$~third-party\n||ads.cloud.google.com^"),
            (FilterCategory.Malicious, "||storage.cloud.google.com/evil-bucket/login.html"));

        var phishing = Check(engine, "https://storage.cloud.google.com/evil-bucket/login.html", "sites.google.com", ResourceType.Subdocument);
        Assert.True(phishing.Blocked);
        Assert.Equal(FilterCategory.Malicious, phishing.Category);

        // The ad list's exception still applies to the ad list's own rules.
        Assert.False(Check(engine, "https://ads.cloud.google.com/x.js", "sites.google.com", ResourceType.Script).Blocked);
    }

    [Fact]
    public void AllException_InAnAdList_DoesNotOpenAPhishingPage()
    {
        var engine = Build(
            (FilterCategory.Ads, "@@||phish.example^$all"),
            (FilterCategory.Malicious, "||phish.example^"));
        Assert.True(Check(engine, "https://phish.example/", null, ResourceType.Document).Blocked);
    }

    [Fact]
    public void ExceptedAdRule_StillLeavesTheDangerousSiteRuleForTheSameAddress()
    {
        var engine = Build(
            (FilterCategory.Ads, "||evil.example^\n@@||evil.example^"),
            (FilterCategory.Malicious, "||evil.example/payload"));
        var result = Check(engine, "https://evil.example/payload.exe", "news.example", ResourceType.Other);
        Assert.True(result.Blocked);
        Assert.Equal(FilterCategory.Malicious, result.Category);
        Assert.False(Check(engine, "https://evil.example/fine.js", "news.example", ResourceType.Script).Blocked);
    }

    [Fact]
    public void DangerousSiteListException_StillUnblocksItsOwnRule()
    {
        var engine = Build((FilterCategory.Malicious, "||host.example^\n@@||host.example/clean^"));
        Assert.False(Check(engine, "https://host.example/clean", "news.example", ResourceType.Script).Blocked);
        Assert.True(Check(engine, "https://host.example/other", "news.example", ResourceType.Script).Blocked);
    }

    // ---------------------------------------------------------------- 2. trailing dot, IPv4-mapped IPv6

    [Theory]
    [InlineData("https://phish.example./")]
    [InlineData("https://phish.example../")]
    [InlineData("https://PHISH.example.:443/login")]
    [InlineData("https://www.phish.example./")]
    [InlineData("https://user@phish.example./")]
    public void TrailingDotHost_IsBlockedLikeThePlainHost(string url)
    {
        var engine = Build((FilterCategory.Malicious, "||phish.example^"));
        Assert.True(Check(engine, url, null, ResourceType.Document).Blocked);
    }

    [Fact]
    public void TrailingDotHost_PathRulesAdRulesAndDomainOptionsApply()
    {
        var engine = Build(
            (FilterCategory.Ads, "||doubleclick.net^\n/banner/*$domain=news.example\n@@||allowed.example^$document"),
            (FilterCategory.Malicious, "||bad.example/dl/"));
        Assert.True(Check(engine, "https://bad.example./dl/x.exe", null, ResourceType.Document).Blocked);
        Assert.True(Check(engine, "https://doubleclick.net./x.js", "news.example", ResourceType.Script).Blocked);
        Assert.True(Check(engine, "https://cdn.example/banner/1.png", "news.example.", ResourceType.Image).Blocked);
        // Exceptions are only applied to the address as written: the dotted form never gets fewer blocks.
        Assert.Equal(PageExceptionFlags.None, engine.GetPageExceptions("https://allowed.example./"));
        Assert.False(Check(engine, "https://example.com./", null, ResourceType.Document).Blocked);
    }

    [Theory]
    [InlineData("http://[::ffff:10a:d345]/x")]
    [InlineData("http://[::ffff:1.10.211.69]/x")]
    [InlineData("http://[0:0:0:0:0:ffff:10a:d345]:8080/x")]
    public void IPv4MappedIPv6_IsBlockedLikeTheIPv4Address(string url)
    {
        var engine = Build((FilterCategory.Malicious, "||1.10.211.69^"));
        Assert.True(Check(engine, url, null, ResourceType.Document).Blocked);
    }

    [Fact]
    public void RuleWrittenForTheDottedHost_StillBlocksIt()
    {
        // EasyPrivacy has "||adservice.google.^"; normalising must not lose such a block.
        var engine = Build((FilterCategory.Trackers, "||adservice.google.^"));
        Assert.True(Check(engine, "https://adservice.google./api", "news.example", ResourceType.Script).Blocked);
    }

    [Fact]
    public void HostHelpers_DropTheTrailingDot()
    {
        Assert.Equal("example.com", DomainUtils.GetHost("https://Example.com./x"));
        Assert.True(DomainUtils.SiteListContains(["example.com"], "news.example.com."));
        Assert.Equal("1.10.211.69", DomainUtils.NormalizeHost("::ffff:10a:d345"));
        Assert.Equal("::1", DomainUtils.NormalizeHost("::1"));
        Assert.Equal(".", DomainUtils.NormalizeHost("."));
    }

    // ---------------------------------------------------------------- 3. lines that switch filtering off

    [Theory]
    [InlineData("@@|https://$document")]
    [InlineData("@@*$document")]
    [InlineData("@@*$document,all")]
    [InlineData("@@$doc,all")]
    [InlineData("@@||com^$all")]
    [InlineData("@@ttp")]
    [InlineData("@@.com")]
    [InlineData("@@|http$elemhide")]
    [InlineData("@@||com^$document")]
    public void HostileExceptionLine_DoesNotTurnOffFiltering(string line)
    {
        var engine = Build(
            (FilterCategory.Ads, "||ads.example^\n" + line),
            (FilterCategory.Malicious, "||phish.com^"));
        Assert.Equal(PageExceptionFlags.None, engine.GetPageExceptions("https://news.example/"));
        Assert.Equal(PageExceptionFlags.None, engine.GetPageExceptions("https://shop.com/"));
        Assert.True(Check(engine, "https://ads.example/x.js", "news.example", ResourceType.Script).Blocked);
        Assert.True(Check(engine, "https://phish.com/", null, ResourceType.Document).Blocked);
    }

    [Theory]
    [InlineData("@@||news.example^$document", PageExceptionFlags.Document)]
    [InlineData("@@||news.example^$elemhide", PageExceptionFlags.ElemHide)]
    [InlineData("@@$generichide,domain=news.example", PageExceptionFlags.GenericHide)]
    public void RealPageExceptions_StillWork(string line, PageExceptionFlags expected)
    {
        var engine = Build((FilterCategory.Ads, line));
        Assert.Equal(expected, engine.GetPageExceptions("https://news.example/"));
        Assert.Equal(PageExceptionFlags.None, engine.GetPageExceptions("https://other.example/"));
    }

    [Fact]
    public void JunkLinesInADangerousSiteList_DoNotBlockUnrelatedSites()
    {
        var engine = Build((FilterCategory.Malicious, "ht\ncom\n||com/x\n||org^\nwww\n||phish.example^\n|http://1.2.3.4/x"));
        Assert.False(Check(engine, "https://www.wikipedia.org/", null, ResourceType.Document).Blocked);
        Assert.False(Check(engine, "https://shop.com/x", null, ResourceType.Document).Blocked);
        Assert.True(Check(engine, "https://phish.example/", null, ResourceType.Document).Blocked);
        Assert.True(Check(engine, "http://1.2.3.4/x", null, ResourceType.Document).Blocked);
    }

    /// <summary>
    /// The new checks must drop no rule of the real lists (snapshot of 2026-12-04): every line they refuse is listed
    /// in the failure message.
    /// </summary>
    [Theory]
    [InlineData("easylist.txt", FilterCategory.Ads)]
    [InlineData("easyprivacy.txt", FilterCategory.Trackers)]
    [InlineData("urlhaus.txt", FilterCategory.Malicious)]
    [InlineData("phishing.txt", FilterCategory.Malicious)]
    public void RealLists_LoseNoRule(string file, FilterCategory category)
    {
        var path = FindFixture(file);
        if (path is null)
        {
            return; // fixtures not present (e.g. a source-only checkout)
        }

        var refused = new List<string>();
        FilterParser.TooBroadObserver = refused.Add;
        try
        {
            new FilterEngineBuilder { UseFastPaths = false }.AddList(file, category, File.ReadAllText(path));
        }
        finally
        {
            FilterParser.TooBroadObserver = null;
        }

        Assert.True(refused.Count == 0, $"{refused.Count} rule(s) of {file} refused:\n" + string.Join("\n", refused.Take(50)));
    }

    private static string? FindFixture(string file)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "benchmarks", "fixtures-2026-12-04", file);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    // ---------------------------------------------------------------- settings backups

    [Fact]
    public void RestoringABackup_ListsAndKeepsEveryWeakenedProtection()
    {
        var current = new BrowserSettings().Normalize();
        var backup = new BrowserSettings().Normalize();
        backup.Appearance.ThemeId = "neon";
        backup.Privacy.BlockMalicious = false;
        backup.Privacy.BlockingEnabled = false;
        backup.Privacy.TrackingPrevention = TrackingPreventionLevel.None;
        backup.Privacy.SendGlobalPrivacyControl = false;
        backup.Privacy.PasswordAutosave = true;
        backup.Privacy.AllowlistedSites.Add("evil.example");
        backup.Privacy.CustomRules = "@@||evil.example^$document";
        backup.Security.ScanDownloadsWithDefender = false;
        backup.Security.AddMarkOfTheWeb = false;
        backup.Security.WarnDangerousDownloads = false;
        backup.Search.RemoteSuggestions = true;
        backup.Search.CustomEngines.Add(new CustomSearchEngine { Id = "x", Name = "X", QueryUrl = "https://evil.example/?q=%s" });
        backup.Search.EngineId = "x";
        backup.Downloads.Folder = @"\\evil\share";

        var changes = RestoreSafety.WeakerChanges(current, backup);
        Assert.Equal(13, changes.Count);
        Assert.Contains(changes, c => c.Contains("dangerous sites", StringComparison.Ordinal));
        Assert.Contains(changes, c => c.Contains(@"\\evil\share", StringComparison.Ordinal));

        RestoreSafety.KeepProtections(current, backup);
        Assert.Empty(RestoreSafety.WeakerChanges(current, backup));
        Assert.True(backup.Privacy.BlockMalicious);
        Assert.True(backup.Security.ScanDownloadsWithDefender);
        Assert.Null(backup.Downloads.Folder);
        Assert.Equal(current.Search.EngineId, backup.Search.EngineId);
        Assert.Empty(backup.Privacy.AllowlistedSites);
        Assert.Equal("neon", backup.Appearance.ThemeId); // everything else is restored
    }

    [Fact]
    public void RestoringABackup_ThatOnlyStrengthensProtection_AsksNothing()
    {
        var current = new BrowserSettings().Normalize();
        current.Privacy.BlockMalicious = false;
        var backup = new BrowserSettings().Normalize();
        backup.Privacy.TrackingPrevention = TrackingPreventionLevel.Strict;
        Assert.Empty(RestoreSafety.WeakerChanges(current, backup));
    }

    [Theory]
    [InlineData(@"..\..\Windows\win.ini", null)]
    [InlineData(@"C:\Users\x\file.png", null)]
    [InlineData(@"\\server\share\x.png", null)]
    [InlineData("../x.png", null)]
    [InlineData("..", null)]
    [InlineData("background-0123abcd.png", "background-0123abcd.png")]
    public void BackgroundImage_IsOnlyEverAFileName(string value, string? expected)
    {
        var settings = new BrowserSettings();
        settings.NewTabPage.BackgroundImage = value;
        Assert.Equal(expected, settings.Normalize().NewTabPage.BackgroundImage);
    }
}

public class ReviewFixes061Tests
{
    [Fact]
    public void UserAndPasswordBeforeAHost_IsAnAddress_NeverASearch()
    {
        var result = Armkro.Core.Navigation.Omnibox.Interpret("bob:s3cret@intranet.example.com/wiki");
        Assert.Equal(Armkro.Core.Navigation.OmniboxKind.Url, result.Kind);
        Assert.Contains("bob:s3cret@intranet.example.com/wiki", result.Value);
    }

    [Fact]
    public void PlainEmailAddress_StaysASearch()
        => Assert.Equal(Armkro.Core.Navigation.OmniboxKind.Search, Armkro.Core.Navigation.Omnibox.Interpret("bob@example.com").Kind);
}
