using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;

namespace Armchro.Perf;

/// <summary>
/// The ad-blocking engine on its own, for any version of Armchro.Core.dll (each loaded in its own load context):
/// build time, memory kept by the engine, request matching speed, element-hiding CSS, and the block decision for every
/// request of a fixed corpus, so two versions can be checked to block exactly the same requests.
/// </summary>
public static class FilterBench
{
    private static readonly (int Category, string Id)[] Lists = { (0, "easylist"), (1, "easyprivacy"), (2, "urlhaus"), (2, "phishing") };

    public static JsonObject Run(string coreDll, string fixture, List<(string Url, string PageHost, int Type)> corpus, string decisionsFile)
    {
        var context = new AssemblyLoadContext("core-" + Guid.NewGuid().ToString("N")[..6]);
        var asm = context.LoadFromAssemblyPath(Path.GetFullPath(coreDll));
        var builderType = asm.GetType("Armchro.Core.Privacy.FilterEngineBuilder", true)!;
        var engineType = asm.GetType("Armchro.Core.Privacy.FilterEngine", true)!;
        var categoryType = asm.GetType("Armchro.Core.Privacy.FilterCategory", true)!;
        var resourceType = asm.GetType("Armchro.Core.Privacy.ResourceType", true)!;
        var maskType = asm.GetType("Armchro.Core.Privacy.CategoryMask", true)!;
        var flagsType = asm.GetType("Armchro.Core.Privacy.PageExceptionFlags", true)!;

        // Built-in lists too, as in the app.
        var builtIns = asm.GetType("Armchro.Core.Privacy.BuiltInFilters", true)!;
        var texts = new List<(string Name, int Category, string Text)>
        {
            ("builtin-ads", 0, (string)builtIns.GetField("Ads")!.GetValue(null)!),
            ("builtin-trackers", 1, (string)builtIns.GetField("Trackers")!.GetValue(null)!),
        };
        texts.AddRange(Lists.Select(l => (l.Id, l.Category, File.ReadAllText(Path.Combine(fixture, l.Id + ".txt")))));

        // Warm-up build (JIT), then the measured build.
        BuildEngine(builderType, categoryType, texts);
        var before = GC.GetTotalMemory(true);
        var allocatedBefore = GC.GetTotalAllocatedBytes(true);
        var sw = Stopwatch.StartNew();
        var engine = BuildEngine(builderType, categoryType, texts);
        var buildMs = sw.Elapsed.TotalMilliseconds;
        var allocatedMB = (GC.GetTotalAllocatedBytes(true) - allocatedBefore) / 1048576.0;
        var retainedMB = (GC.GetTotalMemory(true) - before) / 1048576.0;
        var rules = (int)engineType.GetProperty("NetworkRuleCount")!.GetValue(engine)!;
        var cosmetic = (int)engineType.GetProperty("CosmeticRuleCount")!.GetValue(engine)!;

        // Match(string url, string? pageHost, ResourceType type, CategoryMask enabled).Blocked
        var urlParam = Expression.Parameter(typeof(string));
        var hostParam = Expression.Parameter(typeof(string));
        var typeParam = Expression.Parameter(typeof(int));
        var match = engineType.GetMethod("Match")!;
        var call = Expression.Call(Expression.Constant(engine), match, urlParam, hostParam,
            Expression.Convert(typeParam, resourceType), Expression.Constant(Enum.ToObject(maskType, 31)));
        var blocked = Expression.Property(call, "Blocked");
        var matcher = Expression.Lambda<Func<string, string, int, bool>>(blocked, urlParam, hostParam, typeParam).Compile();
        // Full result (blocked, category, rule text, list) for the comparison between versions.
        var describe = Expression.Lambda<Func<string, string, int, string>>(Expression.Call(call, typeof(object).GetMethod("ToString")!), urlParam, hostParam, typeParam).Compile();

        var decisions = new bool[corpus.Count];
        var lines = new string[corpus.Count];
        for (var i = 0; i < corpus.Count; i++)
        {
            decisions[i] = matcher(corpus[i].Url, corpus[i].PageHost, corpus[i].Type); // warm-up and decisions
            lines[i] = corpus[i].Type + " " + corpus[i].Url + " => " + (decisions[i] ? describe(corpus[i].Url, corpus[i].PageHost, corpus[i].Type) : "allowed");
        }

        File.WriteAllLines(decisionsFile, lines);
        var allocBeforeMatch = GC.GetTotalAllocatedBytes(true);
        sw.Restart();
        const int rounds = 5;
        for (var r = 0; r < rounds; r++)
        {
            for (var i = 0; i < corpus.Count; i++)
            {
                matcher(corpus[i].Url, corpus[i].PageHost, corpus[i].Type);
            }
        }

        var matchNs = sw.Elapsed.TotalMilliseconds * 1e6 / (rounds * corpus.Count);
        var bytesPerMatch = (GC.GetTotalAllocatedBytes(true) - allocBeforeMatch) / (double)(rounds * corpus.Count);

        // Element hiding CSS for 2,000 page hosts.
        var css = engineType.GetMethod("GetCosmeticCss")!;
        var hosts = corpus.Select(c => c.PageHost).Distinct().Take(2000).ToList();
        var none = Enum.ToObject(flagsType, 0);
        foreach (var h in hosts.Take(50))
        {
            css.Invoke(engine, new object?[] { h, false, none });
        }

        sw.Restart();
        long cssChars = 0;
        foreach (var h in hosts)
        {
            cssChars += ((string)css.Invoke(engine, new object?[] { h, false, none })!).Length;
        }

        var cssUs = sw.Elapsed.TotalMilliseconds * 1000 / hosts.Count;
        var diagnostics = Diagnose(engine, corpus);
        var cache = MeasureCache(asm, builderType, categoryType, engineType, resourceType, maskType, texts, corpus, lines, decisionsFile);
        GC.KeepAlive(engine);
        return new JsonObject
        {
            ["compiledCache"] = cache,
            ["indexes"] = diagnostics,
            ["coreDll"] = coreDll,
            ["networkRules"] = rules,
            ["cosmeticRules"] = cosmetic,
            ["buildMs"] = Math.Round(buildMs),
            ["buildAllocatedMB"] = Math.Round(allocatedMB, 1),
            ["engineRetainedMB"] = Math.Round(retainedMB, 1),
            ["corpusRequests"] = corpus.Count,
            ["blockedRequests"] = decisions.Count(d => d),
            ["matchNsPerRequest"] = Math.Round(matchNs),
            ["matchBytesAllocatedPerRequest"] = Math.Round(bytesPerMatch, 1),
            ["cosmeticCssMicrosecondsPerPage"] = Math.Round(cssUs, 1),
            ["cosmeticCssAverageChars"] = cssChars / Math.Max(1, hosts.Count),
        };
    }

    /// <summary>
    /// 0.4.0 compiled cache (EngineCache, internal: used by reflection): build with residual lines recorded, save, then
    /// load and compare the loaded engine's result for every request with the freshly built one.
    /// </summary>
    private static JsonObject? MeasureCache(Assembly asm, Type builderType, Type categoryType, Type engineType, Type resourceType, Type maskType,
        List<(string Name, int Category, string Text)> texts, List<(string Url, string PageHost, int Type)> corpus, string[] freshLines, string decisionsFile)
    {
        var cacheType = asm.GetType("Armchro.Core.Privacy.EngineCache");
        if (cacheType is null)
        {
            return null;
        }

        var flags = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
        var builder = Activator.CreateInstance(builderType)!;
        builderType.GetMethod("RecordResidualLines", flags)!.Invoke(builder, null);
        var add = builderType.GetMethod("AddList", new[] { typeof(string), categoryType, typeof(string) })!;
        foreach (var (name, category, text) in texts)
        {
            add.Invoke(builder, new[] { name, Enum.ToObject(categoryType, category), text });
        }

        var built = builderType.GetMethod("Build", Type.EmptyTypes)!.Invoke(builder, null)!;
        var data = builderType.GetMethod("GetCacheData", flags)!.Invoke(builder, null)!;
        var path = Path.Combine(Path.GetTempPath(), "armchro-bench-engine.cache");
        var saveWatch = Stopwatch.StartNew();
        cacheType.GetMethod("Save", flags)!.Invoke(null, new[] { path, "bench", built, data });
        var saveMs = saveWatch.Elapsed.TotalMilliseconds;
        var tryLoad = cacheType.GetMethod("TryLoad", flags)!;
        tryLoad.Invoke(null, new object?[] { path, "bench", null }); // warm-up (JIT)

        built = null;
        data = null;
        builder = null;
        var before = GC.GetTotalMemory(true);
        var allocatedBefore = GC.GetTotalAllocatedBytes(true);
        var sw = Stopwatch.StartNew();
        var loaded = tryLoad.Invoke(null, new object?[] { path, "bench", null }) ?? throw new InvalidOperationException("The cache did not load.");
        var loadMs = sw.Elapsed.TotalMilliseconds;
        var allocatedMB = (GC.GetTotalAllocatedBytes(true) - allocatedBefore) / 1048576.0;
        var retainedMB = (GC.GetTotalMemory(true) - before) / 1048576.0;

        var urlParam = Expression.Parameter(typeof(string));
        var hostParam = Expression.Parameter(typeof(string));
        var typeParam = Expression.Parameter(typeof(int));
        var call = Expression.Call(Expression.Constant(loaded), engineType.GetMethod("Match")!, urlParam, hostParam,
            Expression.Convert(typeParam, resourceType), Expression.Constant(Enum.ToObject(maskType, 31)));
        var matcher = Expression.Lambda<Func<string, string, int, bool>>(Expression.Property(call, "Blocked"), urlParam, hostParam, typeParam).Compile();
        var describe = Expression.Lambda<Func<string, string, int, string>>(Expression.Call(call, typeof(object).GetMethod("ToString")!), urlParam, hostParam, typeParam).Compile();
        var differences = 0;
        var lines = new string[corpus.Count];
        for (var i = 0; i < corpus.Count; i++)
        {
            var c = corpus[i];
            lines[i] = c.Type + " " + c.Url + " => " + (matcher(c.Url, c.PageHost, c.Type) ? describe(c.Url, c.PageHost, c.Type) : "allowed");
            if (lines[i] != freshLines[i])
            {
                differences++;
            }
        }

        File.WriteAllLines(Path.ChangeExtension(decisionsFile, ".cache.txt"), lines);
        GC.KeepAlive(loaded);
        return new JsonObject
        {
            ["fileKB"] = new FileInfo(path).Length / 1024,
            ["saveMs"] = Math.Round(saveMs),
            ["loadMs"] = Math.Round(loadMs),
            ["loadAllocatedMB"] = Math.Round(allocatedMB, 1),
            ["engineRetainedMB"] = Math.Round(retainedMB, 1),
            ["differentResultsFromFreshEngine"] = differences,
        };
    }

    /// <summary>Sizes of the engine's indexes (private fields, read by reflection) and how many rules a request is checked against.</summary>
    private static JsonObject Diagnose(object engine, List<(string Url, string PageHost, int Type)> corpus)
    {
        var result = new JsonObject();
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        int CountOf(string field) => engine.GetType().GetField(field, flags)?.GetValue(engine) is System.Collections.ICollection c ? c.Count : -1;
        foreach (var field in new[] { "_simpleHosts", "_pathRules", "_hostFilters", "_tokenFilters", "_untokenized", "_exceptionHostFilters", "_exceptionTokenFilters", "_exceptionUntokenized", "_pageExceptions", "_genericSelectors", "_specificSelectors" })
        {
            var count = CountOf(field);
            if (count < 0 && engine.GetType().GetField(field, flags)?.GetValue(engine) is { } store)
            {
                count = store.GetType().GetProperty("Count")?.GetValue(store) is int c ? c : -1; // 0.4.0 compact stores
            }

            result[field.TrimStart('_')] = count;
        }

        if (engine.GetType().GetField("_tokenFilters", flags)?.GetValue(engine) is System.Collections.IDictionary tokens)
        {
            var sizes = new Dictionary<string, int>();
            foreach (System.Collections.DictionaryEntry e in tokens)
            {
                sizes[(string)e.Key] = ((System.Collections.ICollection)e.Value!).Count;
            }

            result["largestTokenBuckets"] = new JsonObject(sizes.OrderByDescending(s => s.Value).Take(12).Select(s => KeyValuePair.Create(s.Key, (JsonNode?)s.Value)));

            // Average number of token-bucket rules a request is checked against (plus every untokenized rule).
            long candidates = 0;
            foreach (var (url, _, _) in corpus)
            {
                var lower = url.ToLowerInvariant();
                var i = 0;
                while (i < lower.Length)
                {
                    if (!(char.IsAsciiLetterOrDigit(lower[i]) || lower[i] == '%'))
                    {
                        i++;
                        continue;
                    }

                    var start = i;
                    while (i < lower.Length && (char.IsAsciiLetterOrDigit(lower[i]) || lower[i] == '%'))
                    {
                        i++;
                    }

                    if (i - start >= 2 && sizes.TryGetValue(lower[start..i], out var n))
                    {
                        candidates += n;
                    }
                }
            }

            result["averageTokenCandidatesPerRequest"] = Math.Round(candidates / (double)corpus.Count, 1);
        }

        return result;
    }

    private static object BuildEngine(Type builderType, Type categoryType, List<(string Name, int Category, string Text)> texts)
    {
        var builder = Activator.CreateInstance(builderType)!;
        var add = builderType.GetMethod("AddList", new[] { typeof(string), categoryType, typeof(string) })!;
        foreach (var (name, category, text) in texts)
        {
            add.Invoke(builder, new[] { name, Enum.ToObject(categoryType, category), text });
        }

        return builderType.GetMethod("Build")!.Invoke(builder, null)!;
    }

    /// <summary>
    /// A deterministic request corpus: first-party resources of popular sites, common CDNs, and ad, tracker and
    /// malware hosts taken from the lists themselves (about 30% of requests should be blocked).
    /// </summary>
    public static List<(string Url, string PageHost, int Type)> Corpus(string fixture, int size = 60000)
    {
        var random = new Random(20261204);
        string[] sites =
        {
            "www.wikipedia.org", "github.com", "www.bbc.com", "www.theverge.com", "www.youtube.com", "www.nytimes.com", "www.reddit.com",
            "www.amazon.com", "edition.cnn.com", "stackoverflow.com", "www.theguardian.com", "news.ycombinator.com", "www.imdb.com",
            "www.spiegel.de", "www.lemonde.fr", "www.ebay.com", "www.twitch.tv", "www.microsoft.com", "www.apple.com", "medium.com",
        };
        string[] cdns = { "cdn.jsdelivr.net", "fonts.gstatic.com", "ajax.googleapis.com", "cdnjs.cloudflare.com", "i.ytimg.com", "upload.wikimedia.org", "static.xx.fbcdn.net", "unpkg.com" };
        string[] paths = { "/static/js/app.{0}.js", "/images/photo{0}.jpg", "/api/v1/items?id={0}", "/css/site.{0}.css", "/fonts/inter-{0}.woff2", "/video/seg{0}.m4s", "/", "/article/{0}-some-title", "/ads/banner{0}.gif", "/track?event=view&id={0}" };
        int[] types = { 8, 16, 128, 4, 32, 64, 2, 2, 16, 512 };

        var adHosts = HostsFrom(Path.Combine(fixture, "easylist.txt"), 3000).Concat(HostsFrom(Path.Combine(fixture, "easyprivacy.txt"), 3000)).ToArray();
        var badHosts = HostsFrom(Path.Combine(fixture, "urlhaus.txt"), 2000).Concat(HostsFrom(Path.Combine(fixture, "phishing.txt"), 2000)).ToArray();
        var corpus = new List<(string, string, int)>(size);
        for (var i = 0; i < size; i++)
        {
            var page = sites[random.Next(sites.Length)];
            var p = random.Next(paths.Length);
            var path = string.Format(paths[p], random.Next(100000));
            var roll = random.Next(100);
            var host = roll < 45 ? page : roll < 65 ? cdns[random.Next(cdns.Length)] : roll < 95 ? adHosts[random.Next(adHosts.Length)] : badHosts[random.Next(badHosts.Length)];
            corpus.Add(($"https://{host}{path}", page, types[p]));
        }

        // Requests at (and next to) real host+path malware rules: exact, longer, with a query, one character short,
        // upper case, as a document and as a subresource (random requests rarely reach these rules).
        foreach (var rule in PathRulesFrom(Path.Combine(fixture, "urlhaus.txt"), 1500).Concat(PathRulesFrom(Path.Combine(fixture, "phishing.txt"), 500)))
        {
            var page = sites[random.Next(sites.Length)];
            foreach (var variant in new[] { rule, rule + "x", rule + "/", rule + "?id=1", rule[..^1], rule.ToUpperInvariant() })
            {
                corpus.Add(("https://" + variant, page, random.Next(2) == 0 ? 1 : 8));
            }
        }

        return corpus;
    }

    private static IEnumerable<string> PathRulesFrom(string file, int max)
    {
        var count = 0;
        foreach (var line in File.ReadLines(file))
        {
            if (line.StartsWith("||", StringComparison.Ordinal) && line.IndexOf('/') > 2 && !line.Contains('*'))
            {
                var dollar = line.IndexOf('$');
                var text = (dollar < 0 ? line[2..] : line[2..dollar]).TrimEnd('^', '|');
                if (text.Length > 4)
                {
                    yield return text;
                    if (++count >= max)
                    {
                        yield break;
                    }
                }
            }
        }
    }

    private static IEnumerable<string> HostsFrom(string file, int max)
    {
        var count = 0;
        foreach (var line in File.ReadLines(file))
        {
            if (line.StartsWith("||", StringComparison.Ordinal))
            {
                var end = line.IndexOfAny(new[] { '^', '/', '$', '*' }, 2);
                var host = end < 0 ? line[2..] : line[2..end];
                if (host.Contains('.') && !host.Contains(':'))
                {
                    yield return host;
                    if (++count >= max)
                    {
                        yield break;
                    }
                }
            }
        }
    }
}
