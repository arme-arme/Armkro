using System.Buffers;
using System.Text;
using System.Text.Json;
using Armkro.Core.Navigation;

namespace Armkro.Core.Privacy;

/// <summary>
/// Immutable, thread-safe compiled rule set. Lookups are indexed so a request is checked against a
/// handful of candidate rules instead of the whole list:
///  - plain "||host^" rules and hosts-file entries: one dictionary probe per host label;
///  - plain "||host/path" rules (most malware URL lists): stored compactly under their host;
///  - other rules: indexed by one distinctive token taken from the pattern.
/// Build a new engine with <see cref="FilterEngineBuilder"/> and swap it in when lists change.
/// </summary>
public sealed class FilterEngine
{
    /// <summary>A plain "||host^" rule or hosts-file entry. The rule text is rebuilt on demand to save memory.</summary>
    internal readonly record struct HostEntry(FilterCategory Category, int ListIndex, bool IncludesDocument);

    private readonly HostRuleSet _simpleHosts;
    private readonly PathRuleSet _pathRules;
    private readonly Dictionary<string, List<NetworkFilter>> _hostFilters;
    private readonly Dictionary<string, List<NetworkFilter>>.AlternateLookup<ReadOnlySpan<char>> _hostFiltersLookup;
    private readonly Dictionary<string, List<NetworkFilter>> _tokenFilters;
    private readonly Dictionary<string, List<NetworkFilter>>.AlternateLookup<ReadOnlySpan<char>> _tokenFiltersLookup;
    private readonly List<NetworkFilter> _untokenized;

    private readonly Dictionary<string, List<NetworkFilter>> _exceptionHostFilters;
    private readonly Dictionary<string, List<NetworkFilter>>.AlternateLookup<ReadOnlySpan<char>> _exceptionHostLookup;
    private readonly Dictionary<string, List<NetworkFilter>> _exceptionTokenFilters;
    private readonly Dictionary<string, List<NetworkFilter>>.AlternateLookup<ReadOnlySpan<char>> _exceptionTokenLookup;
    private readonly List<NetworkFilter> _exceptionUntokenized;
    private readonly List<NetworkFilter> _pageExceptions;

    private readonly List<string> _genericSelectors;
    private readonly Dictionary<string, List<string>> _specificSelectors;
    private readonly Dictionary<string, HashSet<string>> _selectorExclusions;
    private readonly IReadOnlyList<string> _listNames;
    private string? _genericCss;

    internal FilterEngine(
        HostRuleSet simpleHosts,
        PathRuleSet pathRules,
        Dictionary<string, List<NetworkFilter>> hostFilters,
        Dictionary<string, List<NetworkFilter>> tokenFilters,
        List<NetworkFilter> untokenized,
        Dictionary<string, List<NetworkFilter>> exceptionHostFilters,
        Dictionary<string, List<NetworkFilter>> exceptionTokenFilters,
        List<NetworkFilter> exceptionUntokenized,
        List<NetworkFilter> pageExceptions,
        List<string> genericSelectors,
        Dictionary<string, List<string>> specificSelectors,
        Dictionary<string, HashSet<string>> selectorExclusions,
        IReadOnlyList<string> listNames,
        int networkRuleCount,
        int cosmeticRuleCount,
        int unsupportedCount)
    {
        _simpleHosts = simpleHosts;
        _pathRules = pathRules;
        _hostFilters = hostFilters;
        _hostFiltersLookup = hostFilters.GetAlternateLookup<ReadOnlySpan<char>>();
        _tokenFilters = tokenFilters;
        _tokenFiltersLookup = tokenFilters.GetAlternateLookup<ReadOnlySpan<char>>();
        _untokenized = untokenized;
        _exceptionHostFilters = exceptionHostFilters;
        _exceptionHostLookup = exceptionHostFilters.GetAlternateLookup<ReadOnlySpan<char>>();
        _exceptionTokenFilters = exceptionTokenFilters;
        _exceptionTokenLookup = exceptionTokenFilters.GetAlternateLookup<ReadOnlySpan<char>>();
        _exceptionUntokenized = exceptionUntokenized;
        _pageExceptions = pageExceptions;
        _genericSelectors = genericSelectors;
        _specificSelectors = specificSelectors;
        _selectorExclusions = selectorExclusions;
        _listNames = listNames;
        NetworkRuleCount = networkRuleCount;
        CosmeticRuleCount = cosmeticRuleCount;
        UnsupportedRuleCount = unsupportedCount;
    }

    public static FilterEngine Empty { get; } = new FilterEngineBuilder().Build();

    public int NetworkRuleCount { get; }

    public int CosmeticRuleCount { get; }

    public int UnsupportedRuleCount { get; }

    /// <summary>Writes the plain host and host+path rules into the compiled cache (<see cref="EngineCache"/>).</summary>
    internal void WriteCompactSets(BinaryWriter writer)
    {
        _simpleHosts.Write(writer);
        _pathRules.Write(writer);
    }

    /// <summary>Plain host rules, host+path rules and hosts with path rules (diagnostics and tests).</summary>
    internal (int Hosts, int PathRules, int PathHosts) CompactCounts => (_simpleHosts.Count, _pathRules.Count, _pathRules.HostCount);

    public string ListName(int index) => index >= 0 && index < _listNames.Count ? _listNames[index] : "Unknown list";

    /// <summary>Checks a request. <paramref name="pageHost"/> is the host of the top-level page making it.</summary>
    public BlockResult Match(string url, string? pageHost, ResourceType type, CategoryMask enabled)
    {
        // "phish.example./" is the same site as "phish.example/" (and "[::ffff:1.2.3.4]" the same address as
        // "1.2.3.4"): check the address as the lists write it. The address as written is still checked too, so a
        // list rule written for the dotted form ("||adservice.google.^" in EasyPrivacy) keeps blocking it.
        if (enabled == CategoryMask.None || !TryGetHostRange(url, out var hostStart, out var hostEnd))
        {
            return BlockResult.Allowed;
        }

        // Cheap test first: almost every address has neither form, and the page host is usually unchanged.
        var normalizedPageHost = DomainUtils.NormalizeHost(pageHost);
        if (url[hostEnd - 1] == '.' || url[hostStart] == '[' || !ReferenceEquals(normalizedPageHost, pageHost))
        {
            var normalizedUrl = NormalizeHost(url);
            if ((!ReferenceEquals(normalizedUrl, url) || !ReferenceEquals(normalizedPageHost, pageHost))
                && TryGetHostRange(normalizedUrl, out var ns, out var ne))
            {
                var result = MatchAsWritten(normalizedUrl, normalizedPageHost, type, enabled, ns, ne);
                if (result.Blocked)
                {
                    return result;
                }
            }
        }

        return MatchAsWritten(url, pageHost, type, enabled, hostStart, hostEnd);
    }

    private BlockResult MatchAsWritten(string url, string? pageHost, ResourceType type, CategoryMask enabled, int hostStart, int hostEnd)
    {
        var lower = url.ToLowerInvariant();
        var ctx = new MatchContext(url, lower, hostStart, hostEnd, pageHost?.ToLowerInvariant(), type);

        // 1. Plain host rules and host+path rules (fast path; also covers hosts-file entries)
        BlockResult? hostHit = null;
        var host = lower.AsSpan(hostStart, hostEnd - hostStart);
        var probe = host;
        while (hostHit is null)
        {
            if (_simpleHosts.TryGet(probe, out var entry)
                && (enabled & entry.Category.ToMask()) != 0
                && (type != ResourceType.Document || entry.IncludesDocument))
            {
                hostHit = new BlockResult(true, entry.Category, "||" + probe.ToString() + "^", entry.ListIndex);
                break;
            }

            var pathRule = _pathRules.Find(probe, lower, hostEnd, enabled, type);
            if (pathRule >= 0)
            {
                hostHit = new BlockResult(true, _pathRules.Category(pathRule), _pathRules.Describe(pathRule, probe), _pathRules.ListIndex(pathRule));
                break;
            }

            var dot = probe.IndexOf('.');
            if (dot < 0)
            {
                break;
            }

            probe = probe[(dot + 1)..];
        }

        NetworkFilter? hit = null;
        if (hostHit is null)
        {
            hit = FindBlocking(ctx, host, enabled);
        }

        if (hostHit is null && hit is null)
        {
            return BlockResult.Allowed;
        }

        if (hit is { Important: true })
        {
            return new BlockResult(true, hit.Category, hit.Raw, hit.ListIndex);
        }

        var result = hostHit ?? new BlockResult(true, hit!.Category, hit.Raw, hit.ListIndex);

        // A dangerous-site block can only be undone by an exception from a dangerous-site list itself: an ad or
        // tracker list exception (EasyList "@@||cloud.google.com^$~third-party") must never let a phishing or
        // malware URL through.
        if (HasException(ctx, host, result.Category == FilterCategory.Malicious ? FilterCategory.Malicious : null))
        {
            // The winning rule was an ad/tracker rule and is excepted; a dangerous-site rule for the same URL must
            // still apply, so look again at the dangerous-site lists only.
            const CategoryMask malicious = CategoryMask.Malicious;
            return result.Category != FilterCategory.Malicious && (enabled & malicious) != 0
                ? MatchAsWritten(url, pageHost, type, malicious, hostStart, hostEnd)
                : BlockResult.Allowed;
        }

        return result;
    }

    private NetworkFilter? FindBlocking(MatchContext ctx, ReadOnlySpan<char> host, CategoryMask enabled)
    {
        NetworkFilter? found = null;

        var probe = host;
        while (true)
        {
            if (_hostFiltersLookup.TryGetValue(probe, out var list))
            {
                foreach (var f in list)
                {
                    if ((enabled & f.Category.ToMask()) != 0 && f.OptionsMatch(ctx))
                    {
                        if (f.Important)
                        {
                            return f;
                        }

                        found ??= f;
                    }
                }
            }

            var dot = probe.IndexOf('.');
            if (dot < 0)
            {
                break;
            }

            probe = probe[(dot + 1)..];
        }

        if (found != null)
        {
            return found;
        }

        var lower = ctx.LowerUrl;
        var visited = VisitedBuckets();
        var i = 0;
        while (i < lower.Length)
        {
            if (!IsTokenChar(lower[i]))
            {
                i++;
                continue;
            }

            var start = i;
            while (i < lower.Length && IsTokenChar(lower[i]))
            {
                i++;
            }

            if (i - start >= 2 && _tokenFiltersLookup.TryGetValue(lower.AsSpan(start, i - start), out var bucket) && FirstVisit(visited, bucket))
            {
                foreach (var f in bucket)
                {
                    if ((enabled & f.Category.ToMask()) != 0 && f.OptionsMatch(ctx) && f.PatternMatches(ctx))
                    {
                        if (f.Important)
                        {
                            return f;
                        }

                        found ??= f;
                    }
                }
            }
        }

        foreach (var f in _untokenized)
        {
            if ((enabled & f.Category.ToMask()) != 0 && f.OptionsMatch(ctx) && f.PatternMatches(ctx))
            {
                if (f.Important)
                {
                    return f;
                }

                found ??= f;
            }
        }

        return found;
    }

    [ThreadStatic]
    private static HashSet<List<NetworkFilter>>? t_visitedBuckets;

    /// <summary>
    /// The token buckets already checked for the current request. A token that occurs many times in one URL
    /// ("analytics/" x 4,000) is checked once: before, each occurrence ran the whole bucket again, and one hostile
    /// address froze the browser for seconds. Per thread (the UI thread on Windows, WebView's network threads on Android).
    /// </summary>
    private static HashSet<List<NetworkFilter>> VisitedBuckets()
    {
        var set = t_visitedBuckets ??= new HashSet<List<NetworkFilter>>(ReferenceEqualityComparer.Instance);
        set.Clear();
        return set;
    }

    private static bool FirstVisit(HashSet<List<NetworkFilter>> visited, List<NetworkFilter> bucket) => visited.Add(bucket);

    private static bool CategoryAllowed(NetworkFilter f, FilterCategory? onlyCategory)
        => onlyCategory is not { } only || f.Category == only;

    private bool HasException(MatchContext ctx, ReadOnlySpan<char> host, FilterCategory? onlyCategory = null)
    {
        var probe = host;
        while (true)
        {
            if (_exceptionHostLookup.TryGetValue(probe, out var list))
            {
                foreach (var f in list)
                {
                    if (CategoryAllowed(f, onlyCategory) && f.OptionsMatch(ctx))
                    {
                        return true;
                    }
                }
            }

            var dot = probe.IndexOf('.');
            if (dot < 0)
            {
                break;
            }

            probe = probe[(dot + 1)..];
        }

        var lower = ctx.LowerUrl;
        var visited = VisitedBuckets();
        var i = 0;
        while (i < lower.Length)
        {
            if (!IsTokenChar(lower[i]))
            {
                i++;
                continue;
            }

            var start = i;
            while (i < lower.Length && IsTokenChar(lower[i]))
            {
                i++;
            }

            if (i - start >= 2 && _exceptionTokenLookup.TryGetValue(lower.AsSpan(start, i - start), out var bucket) && FirstVisit(visited, bucket))
            {
                foreach (var f in bucket)
                {
                    if (CategoryAllowed(f, onlyCategory) && f.OptionsMatch(ctx) && f.PatternMatches(ctx))
                    {
                        return true;
                    }
                }
            }
        }

        foreach (var f in _exceptionUntokenized)
        {
            if (CategoryAllowed(f, onlyCategory) && f.OptionsMatch(ctx) && f.PatternMatches(ctx))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when an exception (@@) rule of this engine allows the request.</summary>
    public bool IsExcepted(string url, string? pageHost, ResourceType type)
    {
        if (!TryGetHostRange(url, out var hostStart, out var hostEnd))
        {
            return false;
        }

        var lower = url.ToLowerInvariant();
        var ctx = new MatchContext(url, lower, hostStart, hostEnd, pageHost?.ToLowerInvariant(), type);
        return HasException(ctx, lower.AsSpan(hostStart, hostEnd - hostStart));
    }

    /// <summary>Page-wide exceptions that apply to the given top-level page URL.</summary>
    public PageExceptionFlags GetPageExceptions(string pageUrl)
    {
        if (_pageExceptions.Count == 0 || !TryGetHostRange(pageUrl, out var hs, out var he))
        {
            return PageExceptionFlags.None;
        }

        var lower = pageUrl.ToLowerInvariant();
        var pageHost = lower.Substring(hs, he - hs);
        var ctx = new MatchContext(pageUrl, lower, hs, he, pageHost, ResourceType.Document);
        var flags = PageExceptionFlags.None;
        foreach (var f in _pageExceptions)
        {
            if (f.DomainsMatch(pageHost) && f.PatternMatches(ctx))
            {
                flags |= f.PageFlags;
            }
        }

        return flags;
    }

    /// <summary>CSS that hides ad elements on the page (empty when nothing applies).</summary>
    public string GetCosmeticCss(string? pageHost, bool includeGeneric, PageExceptionFlags pageFlags)
    {
        if (string.IsNullOrEmpty(pageHost) || (pageFlags & PageExceptionFlags.ElemHide) != 0)
        {
            return string.Empty;
        }

        pageHost = DomainUtils.NormalizeHost(pageHost)!.ToLowerInvariant();
        HashSet<string>? excluded = null;
        var selectors = new List<string>();
        foreach (var candidate in DomainUtils.HostAndParents(pageHost))
        {
            if (_selectorExclusions.TryGetValue(candidate, out var ex))
            {
                excluded ??= new HashSet<string>(StringComparer.Ordinal);
                excluded.UnionWith(ex);
            }

            if (_specificSelectors.TryGetValue(candidate, out var list))
            {
                selectors.AddRange(list);
            }
        }

        var sb = new StringBuilder();
        foreach (var selector in selectors.Distinct(StringComparer.Ordinal))
        {
            if (excluded is null || !excluded.Contains(selector))
            {
                AppendRule(sb, selector);
            }
        }

        if (includeGeneric && (pageFlags & PageExceptionFlags.GenericHide) == 0 && _genericSelectors.Count > 0)
        {
            if (excluded is null)
            {
                sb.Append(_genericCss ??= BuildGenericCss());
            }
            else
            {
                foreach (var selector in _genericSelectors)
                {
                    if (!excluded.Contains(selector))
                    {
                        AppendRule(sb, selector);
                    }
                }
            }
        }

        return sb.ToString();
    }

    /// <summary>JavaScript that injects <paramref name="css"/> once per document.</summary>
    public static string BuildCssInjectionScript(string css)
    {
        var literal = JsonSerializer.Serialize(css);
        return "(()=>{try{const id='__armkro_cosmetic';if(document.getElementById(id))return;" +
               "const s=document.createElement('style');s.id=id;s.textContent=" + literal + ";" +
               "(document.head||document.documentElement).appendChild(s);}catch(e){}})();";
    }

    private string BuildGenericCss()
    {
        var sb = new StringBuilder(_genericSelectors.Count * 24);
        foreach (var selector in _genericSelectors)
        {
            AppendRule(sb, selector);
        }

        return sb.ToString();
    }

    // One rule per selector so a single selector the engine does not understand cannot void the others.
    private static void AppendRule(StringBuilder sb, string selector)
        => sb.Append(selector).Append("{display:none!important}\n");

    internal static bool IsTokenChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '%';

    /// <summary>
    /// Rewrites the host of an http(s)/ws(s) URL to the form the lists use: without the trailing dot(s) of a fully
    /// qualified name ("phish.example./" is the same site as "phish.example/") and with an IPv4-mapped IPv6 address
    /// ("[::ffff:10a:d345]") as dotted IPv4. Returns the URL unchanged (no allocation) in the usual case.
    /// </summary>
    internal static string NormalizeHost(string url)
    {
        if (!TryGetHostRange(url, out var start, out var end))
        {
            return url;
        }

        var host = url.AsSpan(start, end - start);
        if (host[^1] == '.')
        {
            var trimmed = host.TrimEnd('.');
            return trimmed.Length == 0 ? url : string.Concat(url.AsSpan(0, start), trimmed, url.AsSpan(end));
        }

        if (host[0] == '[' && DomainUtils.TryMapIPv4MappedIPv6(host.ToString(), out var ipv4))
        {
            return string.Concat(url.AsSpan(0, start), ipv4, url.AsSpan(end));
        }

        return url;
    }

    /// <summary>Finds the host part of an http(s)/ws(s) URL without allocating.</summary>
    internal static bool TryGetHostRange(string url, out int start, out int end)
    {
        start = end = 0;
        var schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd <= 0 || schemeEnd > 5)
        {
            return false;
        }

        var scheme = url.AsSpan(0, schemeEnd);
        if (!(scheme.Equals("https", StringComparison.OrdinalIgnoreCase) || scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
              || scheme.Equals("wss", StringComparison.OrdinalIgnoreCase) || scheme.Equals("ws", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        start = schemeEnd + 3;
        var pathStart = url.IndexOfAny(['/', '?', '#'], start);
        if (pathStart < 0)
        {
            pathStart = url.Length;
        }

        if (pathStart > start)
        {
            var at = url.LastIndexOf('@', pathStart - 1, pathStart - start);
            if (at >= start)
            {
                start = at + 1;
            }
        }

        end = pathStart;
        if (start < end && url[start] == '[')
        {
            var close = url.IndexOf(']', start, end - start);
            if (close > 0)
            {
                end = close + 1;
            }
        }
        else if (start < end)
        {
            var colon = url.IndexOf(':', start, end - start);
            if (colon >= 0)
            {
                end = colon;
            }
        }

        return end > start;
    }
}

/// <summary>Collects rules from one or more lists and compiles them into a <see cref="FilterEngine"/>.</summary>
public sealed class FilterEngineBuilder
{
    private static readonly HashSet<string> WeakTokens = new(StringComparer.Ordinal)
    {
        "http", "https", "www", "com", "net", "org", "js", "html", "php", "cdn", "static", "assets", "img", "images",
    };

    private readonly HostRuleSet.Builder _simpleHosts = new();
    private readonly PathRuleSet.Builder _pathRules = new();
    private readonly Dictionary<string, List<NetworkFilter>> _hostFilters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<NetworkFilter>> _tokenFilters = new(StringComparer.Ordinal);
    private readonly List<NetworkFilter> _untokenized = new();
    private readonly Dictionary<string, List<NetworkFilter>> _exceptionHostFilters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<NetworkFilter>> _exceptionTokenFilters = new(StringComparer.Ordinal);
    private readonly List<NetworkFilter> _exceptionUntokenized = new();
    private readonly List<NetworkFilter> _pageExceptions = new();
    private readonly HashSet<string> _genericSelectors = new(StringComparer.Ordinal);
    private readonly HashSet<string> _genericExceptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _specificSelectors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _selectorExclusions = new(StringComparer.Ordinal);
    private readonly List<string> _listNames = new();
    private readonly List<FilterCategory> _listCategories = new();
    private readonly List<ListStats> _listStats = new();
    private List<(int ListIndex, string Line)>? _residual;
    private int _networkCount;
    private int _cosmeticCount;
    private int _unsupportedCount;

    public sealed record ListStats(int NetworkRules, int CosmeticRules, int Unsupported);

    /// <summary>What the compiled cache stores besides the compact rule sets.</summary>
    internal sealed record CacheData(IReadOnlyList<string> ListNames, IReadOnlyList<FilterCategory> ListCategories, IReadOnlyList<ListStats> ListStats,
        IReadOnlyList<(int ListIndex, string Line)> Residual, int NetworkCount, int CosmeticCount, int UnsupportedCount);

    /// <summary>Keeps the lines that are not plain host or host+path rules, so the engine can be written to the compiled cache.</summary>
    internal void RecordResidualLines() => _residual ??= new();

    /// <summary>
    /// False sends every line through <see cref="FilterParser.Parse"/> (the behaviour before 0.4.1). Tests compare
    /// both ways line for line.
    /// </summary>
    internal bool UseFastPaths { get; init; } = true;

    internal CacheData? GetCacheData()
        => _residual is null ? null : new CacheData(_listNames.ToList(), _listCategories.ToList(), _listStats.ToList(), _residual, _networkCount, _cosmeticCount, _unsupportedCount);

    /// <summary>
    /// Rebuilds an engine from the compiled cache: the ready-made host and host+path rules, and the other rules parsed
    /// again from their original lines, in their original order, under their original list.
    /// </summary>
    internal static FilterEngine FromCache(IReadOnlyList<string> listNames, IReadOnlyList<FilterCategory> categories, IReadOnlyList<(int ListIndex, string Line)> residual,
        HostRuleSet hosts, PathRuleSet paths, int networkCount, int cosmeticCount, int unsupportedCount)
    {
        var builder = new FilterEngineBuilder();
        builder._listNames.AddRange(listNames);
        foreach (var (listIndex, line) in residual)
        {
            if (listIndex < 0 || listIndex >= listNames.Count)
            {
                throw new InvalidDataException("Damaged cached rule.");
            }

            var parsed = FilterParser.Parse(line, categories[listIndex], listIndex);
            var compact = parsed.Kind switch
            {
                LineKind.Network => builder.AddNetwork(parsed.Network!),
                LineKind.Cosmetic => builder.AddCosmeticReturningFalse(parsed.Cosmetic!),
                _ => true,
            };
            if (compact)
            {
                // A stored line that is now a plain host rule: the cache does not belong to this parser.
                throw new InvalidDataException("Cached rule does not match the parser.");
            }
        }

        builder._networkCount = networkCount;
        builder._cosmeticCount = cosmeticCount;
        builder._unsupportedCount = unsupportedCount;
        return builder.Build(hosts, paths);
    }

    private bool AddCosmeticReturningFalse(CosmeticRule rule)
    {
        AddCosmetic(rule);
        return false;
    }

    /// <summary>Adds a list; returns rule statistics for it. Lines are split like <see cref="StringReader.ReadLine"/>.</summary>
    public ListStats AddList(string name, FilterCategory category, string text)
    {
        var list = BeginList(name, category);
        var rest = text.AsSpan();
        while (!rest.IsEmpty)
        {
            var end = rest.IndexOfAny('\r', '\n');
            if (end < 0)
            {
                AddLine(ref list, rest, null);
                break;
            }

            AddLine(ref list, rest[..end], null);
            rest = rest[end] == '\r' && end + 1 < rest.Length && rest[end + 1] == '\n' ? rest[(end + 2)..] : rest[(end + 1)..];
        }

        return EndList(list);
    }

    /// <summary>Adds a list given line by line.</summary>
    public ListStats AddLines(string name, FilterCategory category, IEnumerable<string> lines)
    {
        var list = BeginList(name, category);
        foreach (var line in lines)
        {
            AddLine(ref list, line, line);
        }

        return EndList(list);
    }

    /// <summary>
    /// Adds a list file, read in blocks into one reused buffer and split into lines exactly like
    /// <c>File.ReadLines</c> (UTF-8 unless the file has a byte order mark; "\r\n", "\r" or "\n"). Only lines that the
    /// general parser has to see become strings: measured in 0.4.0, a string per line plus the copies made while
    /// parsing it were most of the ~380 MB the start without a compiled cache allocated.
    /// </summary>
    internal ListStats AddFile(string name, FilterCategory category, string path)
    {
        var list = BeginList(name, category);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, FileOptions.SequentialScan);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 16 * 1024);
        var buffer = ArrayPool<char>.Shared.Rent(16 * 1024);
        try
        {
            var count = 0; // characters of an unfinished line at the start of the buffer
            var skipLineFeed = false; // the last line ended with '\r' at the end of the data read so far
            while (true)
            {
                if (count == buffer.Length)
                {
                    // A line longer than the buffer.
                    var larger = ArrayPool<char>.Shared.Rent(buffer.Length * 2);
                    buffer.AsSpan(0, count).CopyTo(larger);
                    ArrayPool<char>.Shared.Return(buffer);
                    buffer = larger;
                }

                var read = reader.Read(buffer, count, buffer.Length - count);
                if (read == 0)
                {
                    if (count > 0)
                    {
                        AddLine(ref list, buffer.AsSpan(0, count), null);
                    }

                    break;
                }

                var start = 0;
                if (skipLineFeed)
                {
                    skipLineFeed = false;
                    if (count == 0 && buffer[0] == '\n')
                    {
                        start = 1;
                    }
                }

                var end = count + read;
                var scan = Math.Max(start, count);
                while (true)
                {
                    var found = buffer.AsSpan(scan, end - scan).IndexOfAny('\r', '\n');
                    if (found < 0)
                    {
                        break;
                    }

                    var lineEnd = scan + found;
                    AddLine(ref list, buffer.AsSpan(start, lineEnd - start), null);
                    if (buffer[lineEnd] == '\r')
                    {
                        if (lineEnd + 1 < end)
                        {
                            start = buffer[lineEnd + 1] == '\n' ? lineEnd + 2 : lineEnd + 1;
                        }
                        else
                        {
                            start = lineEnd + 1;
                            skipLineFeed = true;
                        }
                    }
                    else
                    {
                        start = lineEnd + 1;
                    }

                    scan = start;
                }

                count = end - start;
                buffer.AsSpan(start, count).CopyTo(buffer);
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }

        return EndList(list);
    }

    private struct ListState
    {
        public int ListIndex;
        public FilterCategory Category;
        public int Network;
        public int Cosmetic;
        public int Unsupported;
    }

    private ListState BeginList(string name, FilterCategory category)
    {
        if (_built)
        {
            throw new InvalidOperationException("Lists cannot be added after the engine was built.");
        }

        _listNames.Add(name);
        _listCategories.Add(category);
        return new ListState { ListIndex = _listNames.Count - 1, Category = category };
    }

    private ListStats EndList(ListState list)
    {
        _networkCount += list.Network;
        _cosmeticCount += list.Cosmetic;
        _unsupportedCount += list.Unsupported;
        var stats = new ListStats(list.Network, list.Cosmetic, list.Unsupported);
        _listStats.Add(stats);
        return stats;
    }

    /// <param name="raw">The line as read (FilterParser.Parse trims it).</param>
    /// <param name="rawString">The same line as a string, when the caller already has one.</param>
    private void AddLine(ref ListState list, ReadOnlySpan<char> raw, string? rawString)
    {
        // The two shapes that make up most of the four default lists, recognized exactly as FilterParser.Parse would
        // treat them and stored without creating a string or a rule object (see FilterParser.TryParseHostRule and
        // TryParsePathRule). Everything else takes the general parser, as before.
        var line = raw.Trim();
        if (line.IsEmpty || line[0] == '!' || line[0] == '[')
        {
            return; // comment or empty: ignored, as by Parse
        }

        if (UseFastPaths && line.IndexOf('#') < 0)
        {
            if (FilterParser.TryParseHostRule(line, out var host))
            {
                Span<char> lower = host.Length <= 256 ? stackalloc char[host.Length] : new char[host.Length];
                host.ToLowerInvariant(lower); // ASCII host: the same as the string lower-casing in Parse
                AddHost(lower, list.Category, list.ListIndex);
                list.Network++;
                return;
            }

            if (FilterParser.TryParsePathRule(line, list.Category, out var rule))
            {
                _pathRules.Add(rule.Host, rule.Path, list.Category, list.ListIndex, rule.IncludesDocument, rule.TrailingSeparator, rule.EndAnchor);
                list.Network++;
                return;
            }
        }

        rawString ??= raw.ToString();
        var parsed = FilterParser.Parse(rawString, list.Category, list.ListIndex);
        switch (parsed.Kind)
        {
            case LineKind.Host:
                AddHost(parsed.Host!, list.Category, list.ListIndex);
                list.Network++;
                break;
            case LineKind.Network:
                if (!AddNetwork(parsed.Network!))
                {
                    _residual?.Add((list.ListIndex, rawString));
                }

                list.Network++;
                break;
            case LineKind.Cosmetic:
                AddCosmetic(parsed.Cosmetic!);
                _residual?.Add((list.ListIndex, rawString));
                list.Cosmetic++;
                break;
            case LineKind.Unsupported:
                list.Unsupported++;
                break;
        }
    }

    /// <summary>
    /// Creates the engine. The builder hands its collections over without copying (halving peak memory for
    /// large lists), so it cannot be used again afterwards.
    /// </summary>
    public FilterEngine Build() => Build(null, null);

    private FilterEngine Build(HostRuleSet? cachedHosts, PathRuleSet? cachedPaths)
    {
        if (_built)
        {
            throw new InvalidOperationException("A FilterEngineBuilder can only build one engine.");
        }

        _built = true;
        var generic = _genericSelectors.Where(s => !_genericExceptions.Contains(s)).ToList();
        foreach (var list in _tokenFilters.Values)
        {
            list.TrimExcess();
        }

        var simpleHosts = cachedHosts ?? _simpleHosts.ToSet();
        var pathRules = cachedPaths ?? _pathRules.ToSet();
        return new FilterEngine(
            simpleHosts,
            pathRules,
            _hostFilters,
            _tokenFilters,
            _untokenized,
            _exceptionHostFilters,
            _exceptionTokenFilters,
            _exceptionUntokenized,
            _pageExceptions,
            generic,
            _specificSelectors,
            _selectorExclusions,
            _listNames,
            _networkCount,
            _cosmeticCount,
            _unsupportedCount);
    }

    private bool _built;

    private void AddHost(ReadOnlySpan<char> host, FilterCategory category, int listIndex)
    {
        // First list wins; a later list may not downgrade a document-blocking (malicious) entry.
        if (_simpleHosts.TryGet(host, out var existing) && (existing.IncludesDocument || category != FilterCategory.Malicious))
        {
            return;
        }

        _simpleHosts.Set(host, new FilterEngine.HostEntry(category, listIndex, category == FilterCategory.Malicious));
    }

    /// <summary>Stores "||host/path" rules without options compactly under their host.</summary>
    private bool TryAddPathRule(NetworkFilter filter)
    {
        if (filter.IsException || filter.Hostname != null || !filter.HostAnchor || filter.StartAnchor || filter.Segments.Length != 1
            || filter.ThirdParty is not null || filter.IncludeDomains is not null || filter.ExcludeDomains is not null
            || filter.Important || filter.MatchCase || filter.PageFlags != PageExceptionFlags.None
            || (filter.Types != ResourceType.AllSubresources && filter.Types != ResourceType.All))
        {
            return false;
        }

        var segment = filter.Segments[0].AsSpan();
        var slash = segment.IndexOf('/');
        if (slash <= 0)
        {
            return false;
        }

        var host = segment[..slash];
        var path = segment[slash..];
        var trailingSeparator = path.EndsWith('^');
        if (trailingSeparator)
        {
            path = path[..^1];
        }

        // Paths with non-ASCII characters (rare) stay ordinary rules; the compact store keeps one byte per character.
        if (path.Contains('^') || !Ascii.IsValid(path) || !FilterParser.IsCompactHost(host))
        {
            return false;
        }

        _pathRules.Add(host, path, filter.Category, filter.ListIndex, filter.Types.HasFlag(ResourceType.Document), trailingSeparator, filter.EndAnchor);
        return true;
    }

    /// <summary>Adds a network rule; true when it became a plain host or host+path rule (the compact sets).</summary>
    private bool AddNetwork(NetworkFilter filter)
    {
        if (filter.IsException && filter.PageFlags != PageExceptionFlags.None)
        {
            _pageExceptions.Add(filter);
            if (filter.Types == ResourceType.None)
            {
                return false;
            }
        }

        if (!filter.IsException && filter.Hostname != null && filter.ThirdParty is null && filter.IncludeDomains is null
            && filter.ExcludeDomains is null && !filter.Important
            && (filter.Types == ResourceType.AllSubresources || filter.Types == ResourceType.All))
        {
            var includesDocument = filter.Types.HasFlag(ResourceType.Document);
            if (!_simpleHosts.TryGet(filter.Hostname, out var existing) || (!existing.IncludesDocument && includesDocument))
            {
                _simpleHosts.Set(filter.Hostname, new FilterEngine.HostEntry(filter.Category, filter.ListIndex, includesDocument));
            }

            return true;
        }

        if (TryAddPathRule(filter))
        {
            return true;
        }

        if (filter.Hostname != null)
        {
            var target = filter.IsException ? _exceptionHostFilters : _hostFilters;
            if (!target.TryGetValue(filter.Hostname, out var list))
            {
                target[filter.Hostname] = list = new List<NetworkFilter>(1);
            }

            list.Add(filter);
            return false;
        }

        var token = PickToken(filter);
        if (token is null)
        {
            (filter.IsException ? _exceptionUntokenized : _untokenized).Add(filter);
            return false;
        }

        var buckets = filter.IsException ? _exceptionTokenFilters : _tokenFilters;
        if (!buckets.TryGetValue(token, out var bucket))
        {
            buckets[token] = bucket = new List<NetworkFilter>(1);
        }

        bucket.Add(filter);
        return false;
    }

    private void AddCosmetic(CosmeticRule rule)
    {
        if (rule.IsException)
        {
            if (rule.Domains is null)
            {
                _genericExceptions.Add(rule.Selector);
            }
            else
            {
                foreach (var domain in rule.Domains)
                {
                    AddExclusion(domain, rule.Selector);
                }
            }

            return;
        }

        if (rule.Domains is null)
        {
            _genericSelectors.Add(rule.Selector);
            if (rule.NotDomains != null)
            {
                foreach (var domain in rule.NotDomains)
                {
                    AddExclusion(domain, rule.Selector);
                }
            }

            return;
        }

        foreach (var domain in rule.Domains)
        {
            if (!_specificSelectors.TryGetValue(domain, out var list))
            {
                _specificSelectors[domain] = list = new List<string>(1);
            }

            list.Add(rule.Selector);
        }

        if (rule.NotDomains != null)
        {
            foreach (var domain in rule.NotDomains)
            {
                AddExclusion(domain, rule.Selector);
            }
        }
    }

    private void AddExclusion(string domain, string selector)
    {
        if (!_selectorExclusions.TryGetValue(domain, out var set))
        {
            _selectorExclusions[domain] = set = new HashSet<string>(StringComparer.Ordinal);
        }

        set.Add(selector);
    }

    /// <summary>
    /// Picks the longest token of the pattern that is guaranteed to appear as a whole token in any matching URL.
    /// </summary>
    internal static string? PickToken(NetworkFilter filter)
    {
        string? best = null;
        string? weak = null;
        var segs = filter.Segments;
        for (var s = 0; s < segs.Length; s++)
        {
            var seg = filter.MatchCase ? segs[s].ToLowerInvariant() : segs[s];
            var i = 0;
            while (i < seg.Length)
            {
                if (!FilterEngine.IsTokenChar(seg[i]))
                {
                    i++;
                    continue;
                }

                var start = i;
                while (i < seg.Length && FilterEngine.IsTokenChar(seg[i]))
                {
                    i++;
                }

                var leftOk = start > 0 || (s == 0 && (filter.HostAnchor || filter.StartAnchor));
                var rightOk = i < seg.Length || (s == segs.Length - 1 && filter.EndAnchor);
                if (!leftOk || !rightOk || i - start < 2)
                {
                    continue;
                }

                var token = seg[start..i];
                if (WeakTokens.Contains(token))
                {
                    if (weak is null || token.Length > weak.Length)
                    {
                        weak = token;
                    }
                }
                else if (best is null || token.Length > best.Length)
                {
                    best = token;
                }
            }
        }

        return best ?? weak;
    }
}
