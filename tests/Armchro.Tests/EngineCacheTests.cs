using Armchro.Core;
using Armchro.Core.Privacy;
using Armchro.Core.Settings;

namespace Armchro.Tests;

/// <summary>
/// The compiled filter cache (0.4.0) must load an engine that behaves exactly like a freshly built one, and must never
/// be used when it is damaged or belongs to other lists.
/// </summary>
[Collection("AppPaths")]
public sealed class EngineCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "armchro-cache-" + Guid.NewGuid().ToString("N"));

    public EngineCacheTests() => AppPaths.SetRoot(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    private const string Ads = """
        [Adblock Plus 2.0]
        ! comment
        ||doubleclick.net^
        ||ads.example^$third-party
        ||ads.example^$document
        /banner/*$image,domain=news.example|~sports.news.example
        @@||ads.example/allowed^
        @@||trusted.example^$document
        @@||nohide.example^$elemhide
        -ad-box.
        ||cdn.example/ads/*.js$script
        ##.ad-banner
        news.example##.sponsored
        ~sports.news.example,news.example##.promo
        sports.news.example#@#.ad-banner
        ||bücher.example^
        """;

    private const string Malware = """
        ||evil.example^$all
        ||github.com/evil/payload^$all
        ||github.com/evil/payload.exe|$all
        ||raw.githubusercontent.com/bad/repo/main/x.ps1^$all
        0.0.0.0 phish.example
        198.51.100.7
        ||1.2.3.4:8080/bin^$all
        """;

    private static readonly (string Url, string? Page, ResourceType Type)[] Requests =
    {
        ("https://doubleclick.net/x.js", "news.example", ResourceType.Script),
        ("https://stats.doubleclick.net/x", "news.example", ResourceType.XmlHttpRequest),
        ("https://ads.example/a.js", "news.example", ResourceType.Script),
        ("https://ads.example/a.js", "ads.example", ResourceType.Script),
        ("https://ads.example/allowed/a.js", "news.example", ResourceType.Script),
        ("https://ads.example/", null, ResourceType.Document),
        ("https://img.example/banner/1.png", "news.example", ResourceType.Image),
        ("https://img.example/banner/1.png", "sports.news.example", ResourceType.Image),
        ("https://x.example/my-ad-box.js", "news.example", ResourceType.Script),
        ("https://cdn.example/ads/a.js", "news.example", ResourceType.Script),
        ("https://cdn.example/ads/a.css", "news.example", ResourceType.Stylesheet),
        ("https://evil.example/", null, ResourceType.Document),
        ("https://github.com/evil/payload", "github.com", ResourceType.Script),
        ("https://github.com/evil/payload.exe", null, ResourceType.Document),
        ("https://github.com/evil/payload.exex", null, ResourceType.Document),
        ("https://github.com/good/repo", "github.com", ResourceType.Script),
        ("https://raw.githubusercontent.com/bad/repo/main/x.ps1", null, ResourceType.Document),
        ("https://phish.example/login", null, ResourceType.Document),
        ("http://198.51.100.7/a", "x.example", ResourceType.Script),
        ("http://1.2.3.4:8080/bin/sh", null, ResourceType.Document),
        ("https://bücher.example/a", "x.example", ResourceType.Script),
        ("https://xn--bcher-kva.example/a", "x.example", ResourceType.Script),
    };

    private static FilterEngine BuildFresh(FilterEngineBuilder builder)
    {
        builder.AddList("ads", FilterCategory.Ads, Ads);
        builder.AddList("malware", FilterCategory.Malicious, Malware);
        return builder.Build();
    }

    private static void AssertSameBehaviour(FilterEngine expected, FilterEngine actual)
    {
        Assert.Equal(expected.NetworkRuleCount, actual.NetworkRuleCount);
        Assert.Equal(expected.CosmeticRuleCount, actual.CosmeticRuleCount);
        Assert.Equal(expected.UnsupportedRuleCount, actual.UnsupportedRuleCount);
        Assert.Equal(expected.CompactCounts, actual.CompactCounts);
        foreach (var (url, page, type) in Requests)
        {
            foreach (var mask in new[] { CategoryMask.All, CategoryMask.Malicious, CategoryMask.Ads | CategoryMask.Trackers })
            {
                Assert.Equal(expected.Match(url, page, type, mask), actual.Match(url, page, type, mask));
            }

            Assert.Equal(expected.GetPageExceptions(url), actual.GetPageExceptions(url));
        }

        foreach (var host in new[] { "news.example", "sports.news.example", "other.example", "nohide.example" })
        {
            Assert.Equal(expected.GetCosmeticCss(host, includeGeneric: true, PageExceptionFlags.None), actual.GetCosmeticCss(host, includeGeneric: true, PageExceptionFlags.None));
        }

        Assert.Equal(expected.ListName(0), actual.ListName(0));
        Assert.Equal(expected.ListName(1), actual.ListName(1));
    }

    [Fact]
    public void CachedEngine_BehavesExactlyLikeAFreshlyBuiltOne()
    {
        var builder = new FilterEngineBuilder();
        builder.RecordResidualLines();
        var fresh = BuildFresh(builder);
        Assert.True(fresh.Match("https://github.com/evil/payload.exe", null, ResourceType.Document, CategoryMask.All).Blocked);

        var path = Path.Combine(_root, "engine.cache");
        EngineCache.Save(path, "key-1", fresh, builder.GetCacheData()!);
        var loaded = EngineCache.TryLoad(path, "key-1", out var stats);
        Assert.NotNull(loaded);
        Assert.Equal(2, stats.Count);
        AssertSameBehaviour(BuildFresh(new FilterEngineBuilder()), loaded!);
    }

    [Fact]
    public void Cache_IsIgnoredWhenItBelongsToOtherListsOrIsDamaged()
    {
        var builder = new FilterEngineBuilder();
        builder.RecordResidualLines();
        var fresh = BuildFresh(builder);
        var path = Path.Combine(_root, "engine.cache");
        EngineCache.Save(path, "key-1", fresh, builder.GetCacheData()!);
        var good = File.ReadAllBytes(path);

        Assert.Null(EngineCache.TryLoad(path, "key-2", out _)); // other lists, settings or Armchro build

        for (var i = 40; i < good.Length; i += Math.Max(1, good.Length / 25))
        {
            var damaged = (byte[])good.Clone();
            damaged[i] ^= 0x5A;
            File.WriteAllBytes(path, damaged);
            Assert.Null(EngineCache.TryLoad(path, "key-1", out _));
        }

        File.WriteAllBytes(path, good[..(good.Length / 2)]);
        Assert.Null(EngineCache.TryLoad(path, "key-1", out _));
        File.WriteAllBytes(path, Array.Empty<byte>());
        Assert.Null(EngineCache.TryLoad(path, "key-1", out _));
        File.Delete(path);
        Assert.Null(EngineCache.TryLoad(path, "key-1", out _));
    }

    [Fact]
    public void DamagedLengths_AreRejectedWithoutAllocatingMoreThanTheFileHolds()
    {
        // 0.4.1 reads the cache as a stream and verifies its hash at the end, so a damaged length must not make it
        // allocate before the damage is found.
        var builder = new FilterEngineBuilder();
        builder.RecordResidualLines();
        var fresh = BuildFresh(builder);
        var path = Path.Combine(_root, "engine.cache");
        EngineCache.Save(path, "key-1", fresh, builder.GetCacheData()!);
        var good = File.ReadAllBytes(path);

        // Offsets of the list count and of the first array length (the host rule characters).
        int listCountAt, firstArrayAt;
        using (var reader = new BinaryReader(new MemoryStream(good)))
        {
            reader.ReadString();
            reader.ReadInt32();
            reader.ReadString();
            listCountAt = (int)reader.BaseStream.Position;
            var lists = reader.ReadInt32();
            for (var i = 0; i < lists; i++)
            {
                reader.ReadString();
                reader.ReadBytes(13);
            }

            reader.ReadBytes(12);
            firstArrayAt = (int)reader.BaseStream.Position;
        }

        foreach (var at in new[] { listCountAt, firstArrayAt })
        {
            var damaged = (byte[])good.Clone();
            BitConverter.TryWriteBytes(damaged.AsSpan(at), int.MaxValue - 7);
            File.WriteAllBytes(path, damaged);
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Null(EngineCache.TryLoad(path, "key-1", out _));
            Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 4 * 1048576, "a damaged length was trusted");
        }

        File.WriteAllBytes(path, good);
        Assert.NotNull(EngineCache.TryLoad(path, "key-1", out _));
    }

    [Fact]
    public void CacheKey_ChangesWithListContentNameCategoryAndOrder()
    {
        var a = Path.Combine(_root, "a.txt");
        var b = Path.Combine(_root, "b.txt");
        File.WriteAllText(a, Ads);
        File.WriteAllText(b, Malware);
        string Key(params EngineCache.ListSource[] lists) => EngineCache.ComputeKey(lists)!;
        var baseline = Key(new("ads", FilterCategory.Ads, null, a), new("malware", FilterCategory.Malicious, null, b));
        Assert.Equal(baseline, Key(new("ads", FilterCategory.Ads, null, a), new("malware", FilterCategory.Malicious, null, b)));
        Assert.NotEqual(baseline, Key(new("malware", FilterCategory.Malicious, null, b), new("ads", FilterCategory.Ads, null, a)));
        Assert.NotEqual(baseline, Key(new("ads", FilterCategory.Trackers, null, a), new("malware", FilterCategory.Malicious, null, b)));
        Assert.NotEqual(baseline, Key(new("ads2", FilterCategory.Ads, null, a), new("malware", FilterCategory.Malicious, null, b)));
        Assert.NotEqual(baseline, Key(new EngineCache.ListSource("ads", FilterCategory.Ads, null, a)));
        File.AppendAllText(b, "||new.example^\n");
        Assert.NotEqual(baseline, Key(new("ads", FilterCategory.Ads, null, a), new("malware", FilterCategory.Malicious, null, b)));
        Assert.Null(EngineCache.ComputeKey(new[] { new EngineCache.ListSource("gone", FilterCategory.Ads, null, Path.Combine(_root, "missing.txt")) }));
    }

    [Fact]
    public async Task ListManager_WritesTheCacheUsesItAndRebuildsWhenAListChanges()
    {
        var settings = new AppSettings().Normalize();
        foreach (var l in settings.FilterLists)
        {
            l.Enabled = l.IsBuiltIn;
        }

        var list = new FilterListSubscription { Id = "mal", Name = "malware", Url = "https://lists.example/m.txt", Category = FilterCategory.Malicious, Enabled = true, LastUpdated = DateTimeOffset.Now };
        settings.FilterLists.Add(list);
        var manager = new FilterListManager(settings, () => { });
        File.WriteAllText(manager.CacheFile(list), Malware);

        await manager.RebuildAsync();
        await manager.CacheWritten; // written after the new engine is in use
        Assert.True(File.Exists(FilterListManager.CompiledCacheFile));
        var built = manager.Engine;
        var written = File.GetLastWriteTimeUtc(FilterListManager.CompiledCacheFile);

        var second = new FilterListManager(settings, () => { });
        await second.RebuildAsync();
        Assert.Equal(written, File.GetLastWriteTimeUtc(FilterListManager.CompiledCacheFile)); // loaded, not rewritten
        foreach (var (url, page, type) in Requests)
        {
            Assert.Equal(built.Match(url, page, type, CategoryMask.All), second.Engine.Match(url, page, type, CategoryMask.All));
        }

        Assert.True(list.RuleCount > 0);
        File.AppendAllText(manager.CacheFile(list), "\n||later.example^$all\n");
        var third = new FilterListManager(settings, () => { });
        await third.RebuildAsync();
        Assert.True(third.Engine.Match("https://later.example/", null, ResourceType.Document, CategoryMask.All).Blocked); // rebuilt from the changed list
        await third.CacheWritten;
        Assert.NotEqual(written, File.GetLastWriteTimeUtc(FilterListManager.CompiledCacheFile)); // and its cache replaced
    }
}
