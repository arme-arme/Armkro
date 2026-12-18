using System.Text;
using Armchro.Core.Privacy;

namespace Armchro.Tests;

/// <summary>
/// 0.4.1 parses lists without a string per line or per rule (fast paths for plain host and host+path rules, builders
/// that write the compact stores directly, files read in blocks). These tests require exactly the same engine as the
/// 0.4.0 way: the compiled cache file (every compact entry, every other rule line, every counter, in order) must be
/// byte for byte the same.
/// </summary>
public sealed class ParserFastPathTests : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "armchro-fastpath-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Lines at and around every boundary of the fast paths, and lines they must leave to the general parser.</summary>
    private static readonly string[] EdgeLines =
    {
        "||example.com/path", "||Example.COM/Path/To/File.EXE", "||example.com/path^", "||example.com/path|", "||example.com/path^|",
        "||example.com/path|^", "||example.com/pa^th^", "||example.com/path^^", "||example.com/pa|th", "||example.com/path$all",
        "||example.com/path^$all", "||example.com/path^|$all", "||example.com/path$ALL", "||example.com/path$all,image",
        "||example.com/path$image", "||example.com/path$", "||example.com/pa$th$all", "||example.com/path$$all", "||example.com/path$all ",
        "||example.com/pa th", "||example.com/pa\tth", "||example.com/p*th", "||example.com/path*", "||example.com/**/x", "||*/x",
        "||example.com/pa#th", "||example.com/path?q=1&b=2,c~d%20", "||exam ple.com/x", "||ex_am-ple.com/x", "||ex+ample.com/x",
        "||bücher.example/x", "||example.com/bücher", "||example.com/Kelvin", "||exKample.com/x", "||http/", "||https/^",
        "||http:/", "||.http/", "||ws/^|", "||HTTP/", "||wss:/", "||a/", "||/x", "||a", "||ab", "||example.com", "||example.com^",
        "||EXAMPLE.com^", "||ex_ample.com^", "||example.com^$all", "||example.com^$third-party", "||example.com^|", "||example^",
        "||1.2.3.4/bin^$all", "||1.2.3.4:8080/bin^$all", "@@||example.com/path", "@@||example.com^", "|https://example.com/x",
        "example.com/path", "example.com", "Example.COM", "sub.example.co.uk", "ex_ample.com", "-example.com", "example.c",
        "0.0.0.0 tracker.example", "127.0.0.1 Tracker.Example # comment", ":: ip6.example", "0.0.0.0 localhost", "198.51.100.7",
        "1.2.3.4", "localhost", "  ||example.com/padded^  ", "\t||example.com/tab^", "||example.com/trailing ", "! comment",
        "[Adblock Plus 2.0]", "##.ad", "example.com##.ad", "||example.com/path#frag", "# hosts comment", "||dup.example/x^$all",
        "||dup.example/x^", "||dup.example/x", "||dup.example^", "dup.example", "0.0.0.0 dup.example", "||dup.example^$all", "",
    };

    private byte[] CacheBytes(bool fastPaths, params (string Name, FilterCategory Category, string Text)[] lists)
    {
        var builder = new FilterEngineBuilder { UseFastPaths = fastPaths };
        builder.RecordResidualLines();
        foreach (var (name, category, text) in lists)
        {
            builder.AddList(name, category, text);
        }

        var engine = builder.Build();
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".cache");
        EngineCache.Save(path, "key", engine, builder.GetCacheData()!);
        return File.ReadAllBytes(path);
    }

    [Fact]
    public void EdgeCaseLines_GiveExactlyTheSameEngineAsTheGeneralParser()
    {
        var text = string.Join("\n", EdgeLines);
        foreach (var category in new[] { FilterCategory.Ads, FilterCategory.Trackers, FilterCategory.Malicious })
        {
            Assert.Equal(CacheBytes(false, ("list", category, text)), CacheBytes(true, ("list", category, text)));
        }

        // Across lists: the first list wins, and a malicious-site list may add document blocking (both orders).
        var pair = new[] { ("ads", FilterCategory.Ads, text), ("malware", FilterCategory.Malicious, text) };
        Assert.Equal(CacheBytes(false, pair), CacheBytes(true, pair));
        Array.Reverse(pair);
        Assert.Equal(CacheBytes(false, pair), CacheBytes(true, pair));
    }

    [Fact]
    public void RandomRules_GiveExactlyTheSameEngineAsTheGeneralParser()
    {
        var random = new Random(4101);
        string[] hosts = { "github.com", "raw.githubusercontent.com", "Example.Org", "a.b", "x_y.example", "1.2.3.4", "http", "ws", "bücher.de", "sub.EXAMPLE.co.uk" };
        string[] suffixes = { "", "^", "|", "^|", "$all", "^$all", "|$all", "$ALL", "$all,image", "$script", "$", "$$all", "*", "^*", "#x", " ", "K" };
        const string pathChars = "abcxyzABCXYZ0189/._-~%?=&,|^*$é";
        var lines = new List<string>();
        for (var i = 0; i < 20000; i++)
        {
            var path = new StringBuilder("/");
            for (var n = random.Next(0, 12); n > 0; n--)
            {
                path.Append(pathChars[random.Next(pathChars.Length)]);
            }

            var host = hosts[random.Next(hosts.Length)];
            lines.Add(random.Next(10) switch
            {
                0 => host,
                1 => "||" + host + "^" + suffixes[random.Next(suffixes.Length)],
                2 => "0.0.0.0 " + host,
                _ => (random.Next(20) == 0 ? "@@" : string.Empty) + "||" + host + path + suffixes[random.Next(suffixes.Length)],
            });
        }

        var text = string.Join(random.Next(2) == 0 ? "\n" : "\r\n", lines);
        var lists = new[] { ("ads", FilterCategory.Ads, text), ("malware", FilterCategory.Malicious, string.Join("\n", lines.AsEnumerable().Reverse())) };
        Assert.Equal(CacheBytes(false, lists), CacheBytes(true, lists));
    }

    [Fact]
    public void HostBuilder_MatchesTheDictionaryItReplaces()
    {
        var random = new Random(41);
        var dictionary = new Dictionary<string, FilterEngine.HostEntry>(StringComparer.Ordinal);
        var builder = new HostRuleSet.Builder();
        for (var i = 0; i < 50000; i++)
        {
            // Enough repeats to replace entries in place, and a few non-ASCII hosts.
            var host = random.Next(50) == 0 ? "bücher" + random.Next(100) + ".de" : "h" + random.Next(20000) + ".example";
            var entry = new FilterEngine.HostEntry((FilterCategory)random.Next(5), random.Next(6), random.Next(2) == 0);
            Assert.Equal(dictionary.TryGetValue(host, out var expected), builder.TryGet(host, out var actual));
            Assert.Equal(expected, actual);
            dictionary[host] = entry;
            builder.Set(host, entry);
        }

        Assert.Equal(Serialize(new HostRuleSet(dictionary).Write), Serialize(builder.ToSet().Write));
    }

    [Fact]
    public void PathBuilder_MatchesTheRuleListItReplaces()
    {
        var random = new Random(42);
        string[] hosts = { "github.com", "raw.githubusercontent.com", "a.example", "b.example", "c" };
        var rules = new List<PathRuleSet.Rule>();
        var builder = new PathRuleSet.Builder();
        for (var i = 0; i < 30000; i++)
        {
            var host = hosts[random.Next(hosts.Length)];
            var path = "/" + new string(Enumerable.Range(0, random.Next(0, 8)).Select(_ => "ab/.x"[random.Next(5)]).ToArray());
            var category = (FilterCategory)random.Next(5);
            var (list, document, trailing, end) = (random.Next(6), random.Next(2) == 0, random.Next(2) == 0, random.Next(2) == 0);
            rules.Add(new PathRuleSet.Rule(host, path, category, list, document, trailing, end, rules.Count));
            builder.Add(host, path, category, list, document, trailing, end);
        }

        Assert.Equal(Serialize(new PathRuleSet(rules).Write), Serialize(builder.ToSet().Write));
    }

    [Fact]
    public void ListFiles_AreSplitIntoLinesExactlyLikeFileReadLines()
    {
        var random = new Random(43);
        var cases = new List<(string Text, Encoding Encoding)>();
        foreach (var ending in new[] { "\n", "\r\n", "\r", "mixed" })
        {
            var text = new StringBuilder();
            for (var i = 0; i < 6000; i++)
            {
                // Rules that are kept as lines in the cache, so every line boundary shows in the comparison.
                text.Append("/ads/").Append('x', random.Next(0, 40)).Append(i).Append("$image");
                text.Append(ending == "mixed" ? new[] { "\n", "\r\n", "\r", "\r\n\r\n", "\n\r" }[random.Next(5)] : ending);
            }

            cases.Add((text.ToString(), new UTF8Encoding(false)));
            cases.Add((text.ToString(), new UTF8Encoding(true)));
            cases.Add((text.ToString().TrimEnd('\r', '\n'), new UTF8Encoding(false))); // no final line break
            cases.Add((text + "\r", new UTF8Encoding(false)));
        }

        // A line longer than several read blocks, line breaks at block edges, UTF-16 with a byte order mark, empty files.
        var longLine = "/" + new string('y', 70000) + "$script";
        cases.Add(("||a.example/x$image\r\n" + longLine + "\r\n||b.example^\r", new UTF8Encoding(false)));
        cases.Add((string.Concat(Enumerable.Range(0, 3000).Select(i => new string('z', 16383 - (i % 3)) + "/k" + i + "$image\r\n")), new UTF8Encoding(false)));
        cases.Add(("||c.example/x$image\n/ünïcödé/$image\r\n", new UnicodeEncoding(false, true)));
        cases.Add((string.Empty, new UTF8Encoding(false)));
        cases.Add(("\r\n", new UTF8Encoding(true)));

        foreach (var (text, encoding) in cases)
        {
            var path = Path.Combine(_dir, "list.txt");
            File.WriteAllText(path, text, encoding);
            var expected = new FilterEngineBuilder();
            expected.RecordResidualLines();
            expected.AddLines("list", FilterCategory.Ads, File.ReadLines(path));
            var actual = new FilterEngineBuilder();
            actual.RecordResidualLines();
            actual.AddFile("list", FilterCategory.Ads, path);
            Assert.Equal(Save(expected), Save(actual));
        }
    }

    private byte[] Save(FilterEngineBuilder builder)
    {
        var engine = builder.Build();
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".cache");
        EngineCache.Save(path, "key", engine, builder.GetCacheData()!);
        return File.ReadAllBytes(path);
    }

    private static byte[] Serialize(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            write(writer);
        }

        return stream.ToArray();
    }
}
