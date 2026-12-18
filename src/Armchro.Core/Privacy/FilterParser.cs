using System.Text.RegularExpressions;

namespace Armchro.Core.Privacy;

internal enum LineKind
{
    Ignored,
    Network,
    Host,
    Cosmetic,
    Unsupported,
}

internal sealed class CosmeticRule
{
    public bool IsException { get; init; }

    public string Selector { get; init; } = string.Empty;

    public string[]? Domains { get; init; }

    public string[]? NotDomains { get; init; }
}

internal readonly record struct ParsedLine(LineKind Kind, NetworkFilter? Network = null, string? Host = null, CosmeticRule? Cosmetic = null)
{
    public static readonly ParsedLine Ignored = new(LineKind.Ignored);
    public static readonly ParsedLine Unsupported = new(LineKind.Unsupported);
}

/// <summary>
/// Parses Adblock Plus / EasyList / uBlock Origin (common subset), hosts-file and plain-domain list lines.
/// Rules using features the engine cannot honour exactly (scriptlets, redirects, regex, CSP...) are reported
/// as unsupported and skipped, so they never block more than intended.
/// </summary>
internal static partial class FilterParser
{
    private static readonly string[] CosmeticSeparators = ["#@?#", "#@$#", "#@%#", "#@#", "#?#", "#$#", "#%#", "##"];

    private static readonly string[] UnsupportedPseudo =
    [
        ":has-text(", ":-abp-", ":xpath(", ":matches-css", ":upward(", ":remove(", ":style(", ":watch-attr(",
        ":min-text-length(", ":others(", ":if(", ":if-not(", ":matches-path(", ":matches-attr(", ":matches-prop(",
        ":remove-attr(", ":remove-class(", ":contains(", ":matches-media(",
    ];

    public static ParsedLine Parse(string rawLine, FilterCategory category, int listIndex)
    {
        var line = rawLine.Trim();
        if (line.Length == 0 || line[0] == '!' || line[0] == '[')
        {
            return ParsedLine.Ignored;
        }

        var sepIndex = FindCosmeticSeparator(line, out var separator);
        if (sepIndex >= 0)
        {
            return ParseCosmetic(line, sepIndex, separator);
        }

        if (line[0] == '#')
        {
            return ParsedLine.Ignored; // hosts-file comment
        }

        // Fast path for the most common rule shape, "||host^" without options: no regex, no rule object.
        if (line.Length > 3 && line[0] == '|' && line[1] == '|')
        {
            var body = line.AsSpan(2);
            if (body[^1] == '^')
            {
                body = body[..^1];
            }

            if (body.Contains('.') && IsHostChars(body))
            {
                return new ParsedLine(LineKind.Host, Host: LowerIfNeeded(body));
            }
        }

        // Regular expressions only run on lines that can possibly match them.
        if (char.IsAsciiDigit(line[0]) || line[0] == ':')
        {
            var hosts = HostsLineRegex().Match(line);
            if (hosts.Success)
            {
                var host = hosts.Groups[2].Value.ToLowerInvariant();
                return IsIgnorableHostsEntry(host) ? ParsedLine.Ignored : new ParsedLine(LineKind.Host, Host: host);
            }
        }

        if (char.IsAsciiLetterOrDigit(line[0]) && line.Contains('.') && line.AsSpan().IndexOfAny(NonDomainChars) < 0
            && BareDomainRegex().IsMatch(line))
        {
            return new ParsedLine(LineKind.Host, Host: line.ToLowerInvariant());
        }

        return ParseNetwork(line, category, listIndex);
    }

    private static readonly System.Buffers.SearchValues<char> NonDomainChars =
        System.Buffers.SearchValues.Create("|/^*$@=?&,~#:!;% \t[]()\"'<>\\+{}");

    /// <summary>A plain "||host/path" rule recognized by <see cref="TryParsePathRule"/> (host and path not yet lower-cased).</summary>
    internal readonly ref struct PathRuleParts(ReadOnlySpan<char> host, ReadOnlySpan<char> path, bool includesDocument, bool trailingSeparator, bool endAnchor)
    {
        public ReadOnlySpan<char> Host { get; } = host;

        public ReadOnlySpan<char> Path { get; } = path;

        public bool IncludesDocument { get; } = includesDocument;

        public bool TrailingSeparator { get; } = trailingSeparator;

        public bool EndAnchor { get; } = endAnchor;
    }

    /// <summary>
    /// True when <see cref="Parse"/> would return a host entry for this line through its "||host^" or bare-domain
    /// branch; <paramref name="host"/> is then the host as written (ASCII; the caller lower-cases it, as Parse does).
    /// <paramref name="line"/> must be trimmed, not empty, not a comment, and contain no '#' (Parse checks for
    /// element-hiding rules and hosts-file comments first; such lines are left to it). Lines Parse would read as a
    /// hosts-file entry ("0.0.0.0 host") return false, so Parse handles them as before.
    /// </summary>
    internal static bool TryParseHostRule(ReadOnlySpan<char> line, out ReadOnlySpan<char> host)
    {
        // Parse: the "||host^" fast path.
        if (line.Length > 3 && line[0] == '|' && line[1] == '|')
        {
            var body = line[2..];
            if (body[^1] == '^')
            {
                body = body[..^1];
            }

            if (body.Contains('.') && IsHostChars(body))
            {
                host = body;
                return true;
            }

            host = default;
            return false; // Parse continues with ParseNetwork for this line
        }

        // Parse: hosts-file lines come before bare domains.
        if ((char.IsAsciiDigit(line[0]) || line[0] == ':') && HostsLineRegex().IsMatch(line))
        {
            host = default;
            return false;
        }

        // Parse: a bare domain.
        if (char.IsAsciiLetterOrDigit(line[0]) && line.Contains('.') && line.IndexOfAny(NonDomainChars) < 0 && BareDomainRegex().IsMatch(line))
        {
            host = line;
            return true;
        }

        host = default;
        return false;
    }

    /// <summary>
    /// True when the line is a plain host+path rule that <see cref="ParseNetwork"/> and
    /// <c>FilterEngineBuilder.TryAddPathRule</c> would store in the compact path store, read without creating any
    /// string: "||host/path", optionally followed by "^", then "|", then the single option "$all". Only a strict subset
    /// is accepted; for every other line (other options, wildcards, exceptions, any character outside printable ASCII,
    /// a '|' or '^' inside the path, a scheme-only pattern) it returns false and the line takes the general parser,
    /// which decides exactly as before. Call it only for lines for which <see cref="TryParseHostRule"/> returned false.
    /// </summary>
    internal static bool TryParsePathRule(ReadOnlySpan<char> line, FilterCategory category, out PathRuleParts rule)
    {
        rule = default;
        if (line.Length < 4 || line[0] != '|' || line[1] != '|')
        {
            return false;
        }

        // Options: none, or exactly "$all" (ParseNetwork: the last '$' starts the options; "all" adds every type).
        var pattern = line;
        var all = false;
        var dollar = line.IndexOf('$');
        if (dollar >= 0)
        {
            if (!line[(dollar + 1)..].SequenceEqual("all"))
            {
                return false;
            }

            pattern = line[..dollar];
            all = true;
        }

        var body = pattern[2..]; // after "||" (host anchor)
        foreach (var c in body)
        {
            // Printable ASCII only (no spaces, no characters lower-casing could change), no wildcard, no '$' or '#'.
            if (c is <= ' ' or > '~' or '*' or '$' or '#')
            {
                return false;
            }
        }

        var endAnchor = body.EndsWith('|');
        var segment = endAnchor ? body[..^1] : body;
        if (segment.Contains('|') || IsSchemeOrSeparators(segment))
        {
            return false; // ParseNetwork rejects patterns that are only a scheme and separators
        }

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

        if (path.Contains('^') || !IsCompactHost(host) || (category == FilterCategory.Malicious && !host.Contains('.')))
        {
            return false; // a dangerous-site rule on a bare label ("||com/x") is left to ParseNetwork, which refuses it
        }

        // Types: "$all" is every type; without options, every subresource, and documents too for malicious-site lists.
        var includesDocument = all || category == FilterCategory.Malicious;
        rule = new PathRuleParts(host, path, includesDocument, trailingSeparator, endAnchor);
        return true;
    }

    /// <summary>The host characters the compact path store accepts (FilterEngineBuilder.TryAddPathRule).</summary>
    internal static bool IsCompactHost(ReadOnlySpan<char> host)
    {
        foreach (var c in host)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsHostChars(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty)
        {
            return false;
        }

        foreach (var c in text)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static string LowerIfNeeded(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (char.IsAsciiLetterUpper(c))
            {
                return text.ToString().ToLowerInvariant();
            }
        }

        return text.ToString();
    }

    /// <summary>Validates "opt1,~opt2,opt3=value" without a regular expression.</summary>
    private static bool IsOptionList(string candidate)
    {
        if (candidate.Length == 0)
        {
            return false;
        }

        var i = 0;
        while (i < candidate.Length)
        {
            if (candidate[i] == '~')
            {
                i++;
            }

            var nameStart = i;
            while (i < candidate.Length && (char.IsAsciiLetterOrDigit(candidate[i]) || candidate[i] is '-' or '_'))
            {
                i++;
            }

            if (i == nameStart)
            {
                return false;
            }

            if (i < candidate.Length && candidate[i] == '=')
            {
                while (i < candidate.Length && candidate[i] != ',')
                {
                    i++;
                }
            }

            if (i == candidate.Length)
            {
                return true;
            }

            if (candidate[i] != ',')
            {
                return false;
            }

            i++;
            if (i == candidate.Length)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsIgnorableHostsEntry(string host)
        => host is "localhost" or "localhost.localdomain" or "local" or "broadcasthost" or "0.0.0.0" or "ip6-localhost"
            or "ip6-loopback" or "ip6-localnet" or "ip6-mcastprefix" or "ip6-allnodes" or "ip6-allrouters";

    private static int FindCosmeticSeparator(string line, out string separator)
    {
        separator = string.Empty;
        var hash = line.IndexOf('#');
        while (hash >= 0)
        {
            foreach (var sep in CosmeticSeparators)
            {
                if (string.CompareOrdinal(line, hash, sep, 0, sep.Length) == 0)
                {
                    var prefix = line.AsSpan(0, hash);
                    foreach (var c in prefix)
                    {
                        if (!(char.IsLetterOrDigit(c) || c is '.' or '-' or '~' or ',' or '*' or '_' or ':' or '[' or ']'))
                        {
                            return -1; // '#' belongs to a network rule
                        }
                    }

                    separator = sep;
                    return hash;
                }
            }

            hash = line.IndexOf('#', hash + 1);
        }

        return -1;
    }

    private static ParsedLine ParseCosmetic(string line, int sepIndex, string separator)
    {
        if (separator != "##" && separator != "#@#")
        {
            return ParsedLine.Unsupported; // extended CSS, scriptlets, snippets
        }

        var selector = line[(sepIndex + separator.Length)..].Trim();
        if (selector.Length == 0 || selector.StartsWith("+js(", StringComparison.Ordinal) || selector[0] == '^')
        {
            return ParsedLine.Unsupported;
        }

        if (selector.Contains('{', StringComparison.Ordinal) || selector.Contains('}', StringComparison.Ordinal)
            || selector.Contains("</", StringComparison.Ordinal) || selector.Contains('\\', StringComparison.Ordinal))
        {
            return ParsedLine.Unsupported;
        }

        foreach (var pseudo in UnsupportedPseudo)
        {
            if (selector.Contains(pseudo, StringComparison.OrdinalIgnoreCase))
            {
                return ParsedLine.Unsupported;
            }
        }

        string[]? include = null;
        string[]? exclude = null;
        var domainPart = line[..sepIndex].Trim();
        if (domainPart.Length > 0)
        {
            var inc = new List<string>();
            var exc = new List<string>();
            var skipped = false;
            foreach (var entry in domainPart.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var negated = entry[0] == '~';
                var domain = (negated ? entry[1..] : entry).ToLowerInvariant();
                if (domain.Length == 0 || domain.Contains('*', StringComparison.Ordinal) || domain.Contains('[', StringComparison.Ordinal))
                {
                    skipped = true; // entity rules like "google.*" are not supported
                    continue;
                }

                (negated ? exc : inc).Add(domain);
            }

            if (inc.Count == 0 && exc.Count == 0)
            {
                return ParsedLine.Unsupported;
            }

            if (inc.Count == 0 && skipped)
            {
                // Never turn a site-specific rule into a generic one.
                return ParsedLine.Unsupported;
            }

            include = inc.Count > 0 ? inc.ToArray() : null;
            exclude = exc.Count > 0 ? exc.ToArray() : null;
        }

        return new ParsedLine(LineKind.Cosmetic, Cosmetic: new CosmeticRule
        {
            IsException = separator == "#@#",
            Selector = selector,
            Domains = include,
            NotDomains = exclude,
        });
    }

    private static ParsedLine ParseNetwork(string line, FilterCategory category, int listIndex)
    {
        var raw = line;
        var isException = false;
        if (line.StartsWith("@@", StringComparison.Ordinal))
        {
            isException = true;
            line = line[2..];
        }

        var pattern = line;
        string? optionsText = null;
        var dollar = line.LastIndexOf('$');
        if (dollar >= 0)
        {
            var candidate = line[(dollar + 1)..];
            if (IsOptionList(candidate))
            {
                pattern = line[..dollar];
                optionsText = candidate;
            }
        }

        if (pattern.Length >= 2 && pattern[0] == '/' && pattern[^1] == '/')
        {
            return ParsedLine.Unsupported; // regular-expression rules
        }

        if (pattern.AsSpan().IndexOfAny(' ', '\t') >= 0)
        {
            return ParsedLine.Unsupported; // addresses never contain raw spaces: this is text, not a rule
        }

        var filter = new NetworkFilter
        {
            Raw = raw,
            IsException = isException,
            Category = category,
            ListIndex = listIndex,
        };

        ResourceType included = ResourceType.None;
        ResourceType excluded = ResourceType.None;
        var hasConstraint = false;

        if (optionsText != null)
        {
            foreach (var rawOption in optionsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var negated = rawOption[0] == '~';
                var option = negated ? rawOption[1..] : rawOption;
                string? value = null;
                var eq = option.IndexOf('=');
                if (eq >= 0)
                {
                    value = option[(eq + 1)..];
                    option = option[..eq];
                }

                option = option.ToLowerInvariant();
                var type = OptionToType(option);
                if (type != ResourceType.None)
                {
                    if (negated)
                    {
                        excluded |= type;
                    }
                    else
                    {
                        included |= type;
                    }

                    hasConstraint = true;
                    continue;
                }

                switch (option)
                {
                    case "third-party":
                    case "3p":
                        filter.ThirdParty = !negated;
                        hasConstraint = true;
                        break;
                    case "first-party":
                    case "1p":
                        filter.ThirdParty = negated;
                        hasConstraint = true;
                        break;
                    case "domain":
                    case "from":
                        if (!ParseDomainOption(value, filter))
                        {
                            return ParsedLine.Unsupported;
                        }

                        hasConstraint = true;
                        break;
                    case "match-case":
                        filter.MatchCase = true;
                        break;
                    case "important":
                        filter.Important = true;
                        break;
                    case "document":
                    case "doc":
                        if (isException)
                        {
                            filter.PageFlags |= PageExceptionFlags.Document;
                        }
                        else
                        {
                            included |= ResourceType.Document;
                        }

                        hasConstraint = true;
                        break;
                    case "all":
                        included |= ResourceType.All;
                        break;
                    case "elemhide":
                    case "ehide":
                        if (!isException)
                        {
                            return ParsedLine.Unsupported;
                        }

                        filter.PageFlags |= PageExceptionFlags.ElemHide;
                        break;
                    case "generichide":
                    case "ghide":
                        if (!isException)
                        {
                            return ParsedLine.Unsupported;
                        }

                        filter.PageFlags |= PageExceptionFlags.GenericHide;
                        break;
                    case "collapse":
                        break; // cosmetic hint only
                    default:
                        // popup, redirect, csp, removeparam, badfilter, genericblock, header, etc.
                        return ParsedLine.Unsupported;
                }
            }
        }

        if (filter.PageFlags != PageExceptionFlags.None && included == ResourceType.None)
        {
            // Pure page-level exception ($document, $elemhide, $generichide): it does not unblock individual requests.
            filter.Types = ResourceType.None;
        }
        else
        {
            if (included == ResourceType.None)
            {
                included = ResourceType.AllSubresources;
                if (category == FilterCategory.Malicious && !isException)
                {
                    // Malicious-site lists are meant to stop navigation to the site as well.
                    included |= ResourceType.Document;
                }
            }

            filter.Types = included & ~excluded;
        }

        if (filter.Types == ResourceType.None && filter.PageFlags == PageExceptionFlags.None)
        {
            return ParsedLine.Unsupported;
        }

        if (pattern.StartsWith("||", StringComparison.Ordinal))
        {
            filter.HostAnchor = true;
            pattern = pattern[2..];
        }
        else if (pattern.StartsWith('|'))
        {
            filter.StartAnchor = true;
            pattern = pattern[1..];
        }

        if (pattern.EndsWith('|'))
        {
            filter.EndAnchor = true;
            pattern = pattern[..^1];
        }

        while (pattern.Contains("**", StringComparison.Ordinal))
        {
            pattern = pattern.Replace("**", "*", StringComparison.Ordinal);
        }

        if (pattern.StartsWith('*'))
        {
            filter.HostAnchor = false;
            filter.StartAnchor = false;
        }

        if (pattern.EndsWith('*'))
        {
            filter.EndAnchor = false;
        }

        if (!filter.MatchCase)
        {
            pattern = pattern.ToLowerInvariant();
        }

        filter.Segments = pattern.Split('*', StringSplitOptions.RemoveEmptyEntries);

        if (filter.Segments.Length == 0 && !hasConstraint && filter.PageFlags == PageExceptionFlags.None)
        {
            return ParsedLine.Unsupported; // would match every request
        }

        if (filter.Segments.Length > 0 && filter.Segments.All(s => s.Length <= 1) && !hasConstraint)
        {
            return ParsedLine.Unsupported; // e.g. "^" or "/" alone: far too broad
        }

        // A pattern with nothing but a scheme and separators ("|http", "$script", "*$third-party", "@@|https://")
        // would apply to every request on every site. Such a line in a damaged or hostile list must not switch
        // off (or block) the web; it is only meaningful when limited to particular sites with $domain=.
        // (Blocking only tracking pings everywhere, as EasyPrivacy's "*$ping,third-party" does, cannot break a page.)
        var onlyPings = !isException && (filter.Types & ~ResourceType.Ping) == ResourceType.None;
        if (filter.Segments.All(IsSchemeOrSeparators) && filter.IncludeDomains is not { Length: > 0 } && filter.PageFlags == PageExceptionFlags.None && !onlyPings)
        {
            return ParsedLine.Unsupported;
        }

        if (filter.HostAnchor && !filter.EndAnchor && filter.Segments.Length == 1)
        {
            var seg = filter.Segments[0];
            var host = seg.EndsWith('^') ? seg[..^1] : seg;
            if (host.Length > 0 && IsHostChars(host))
            {
                filter.Hostname = host.ToLowerInvariant();
            }
        }

        if (IsTooBroad(filter, isException, category))
        {
            TooBroadObserver?.Invoke(raw);
            return ParsedLine.Unsupported;
        }

        return new ParsedLine(LineKind.Network, Network: filter);
    }

    /// <summary>Tests only: sees every line <see cref="IsTooBroad"/> refuses (to check no real list rule is lost).</summary>
    [ThreadStatic]
    internal static Action<string>? TooBroadObserver;

    /// <summary>
    /// Lines that a damaged or hostile list could use to switch filtering off everywhere, or (in a dangerous-site
    /// list) to block unrelated sites that cannot be unblocked. Real list rules always name a site.
    /// </summary>
    private static bool IsTooBroad(NetworkFilter filter, bool isException, FilterCategory category)
    {
        var limitedToSites = filter.IncludeDomains is { Length: > 0 };
        var anchoredHost = filter.HostAnchor ? AnchoredHost(filter.Segments) : null;

        if (isException && !limitedToSites)
        {
            // "@@|https://$document", "@@*$document,all": a page-wide exception needs a real site ("||site.tld^").
            // (EasyList's "@@://192.168.$generichide" and "@@||www.google.*/search?$generichide" only switch off the
            // opt-in generic hiding on matching pages, so they need a real piece of address, not a site.)
            var genericHideOnly = filter.PageFlags == PageExceptionFlags.GenericHide && LiteralLength(filter.Segments) >= 4;
            if (filter.PageFlags != PageExceptionFlags.None && (anchoredHost is null || !anchoredHost.Contains('.')) && !genericHideOnly)
            {
                return true;
            }

            // "@@||com^$all" would allow every .com site.
            if (filter.Hostname is { } h && !h.Contains('.'))
            {
                return true;
            }

            // "@@ttp", "@@.com": a few letters anywhere in the address match nearly every request.
            if (!filter.HostAnchor && !filter.StartAnchor && LiteralLength(filter.Segments) < 4)
            {
                return true;
            }
        }

        if (category == FilterCategory.Malicious && !isException)
        {
            // Dangerous-site lists list sites and addresses; a truncated line such as "ht" or "com" must not
            // become a rule that blocks (unpausable) every address containing it.
            if (filter.HostAnchor)
            {
                return anchoredHost is null || !(anchoredHost.Contains('.') || anchoredHost.Contains(':'));
            }

            if (filter.StartAnchor && filter.Segments.Length > 0)
            {
                var first = filter.Segments[0];
                var scheme = first.IndexOf("://", StringComparison.Ordinal);
                var host = scheme > 0 ? AnchoredHost([first[(scheme + 3)..]]) : null;
                return host is null || !(host.Contains('.') || host.Contains(':'));
            }

            // URLhaus and the phishing list also list bare IP addresses ("1.10.211.69"), matched anywhere in the
            // address as before; a word without a dot ("ht", "com", "www") is not a site.
            return !(filter.Segments.Length == 1 && filter.Segments[0].Contains('.') && LiteralLength(filter.Segments) >= 4
                     && IsHostChars(filter.Segments[0].Trim('[', ']').Replace(":", string.Empty, StringComparison.Ordinal)));
        }

        return false;
    }

    /// <summary>The host named at the start of a "||" rule, when the first segment names a whole host.</summary>
    private static string? AnchoredHost(string[] segments)
    {
        if (segments.Length == 0)
        {
            return null;
        }

        var seg = segments[0];
        var end = seg.IndexOfAny(['^', '/', '?', '|']);
        if (end < 0)
        {
            // "||ads*" continues with a wildcard: the host is not complete.
            return segments.Length == 1 ? seg : null;
        }

        return end == 0 ? null : seg[..end];
    }

    private static int LiteralLength(string[] segments)
    {
        var n = 0;
        foreach (var s in segments)
        {
            foreach (var c in s)
            {
                if (char.IsAsciiLetterOrDigit(c))
                {
                    n++;
                }
            }
        }

        return n;
    }

    private static bool IsSchemeOrSeparators(string segment)
    {
        var core = segment.Trim(':', '/', '^', '.', '|');
        return core.Length == 0 || core is "http" or "https" or "ws" or "wss" or "http:" or "https:" or "ws:" or "wss:";
    }

    /// <summary>
    /// <see cref="IsSchemeOrSeparators(string)"/> for a segment that ParseNetwork would have lower-cased first (no
    /// $match-case): the same test, ignoring ASCII case.
    /// </summary>
    private static bool IsSchemeOrSeparators(ReadOnlySpan<char> segment)
    {
        var core = segment.Trim(":/^.|");
        foreach (var scheme in (ReadOnlySpan<string>)["http", "https", "ws", "wss", "http:", "https:", "ws:", "wss:"])
        {
            if (core.Equals(scheme, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return core.IsEmpty;
    }

    private static bool ParseDomainOption(string? value, NetworkFilter filter)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        var inc = new List<string>();
        var exc = new List<string>();
        var skipped = false;
        foreach (var entry in value.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var negated = entry[0] == '~';
            var domain = (negated ? entry[1..] : entry).ToLowerInvariant();
            if (domain.Length == 0 || domain.Contains('*', StringComparison.Ordinal) || domain.Contains('/', StringComparison.Ordinal))
            {
                skipped = true;
                continue;
            }

            (negated ? exc : inc).Add(domain);
        }

        if (inc.Count == 0 && exc.Count == 0)
        {
            return false;
        }

        if (inc.Count == 0 && skipped)
        {
            return false;
        }

        filter.IncludeDomains = inc.Count > 0 ? inc.ToArray() : null;
        filter.ExcludeDomains = exc.Count > 0 ? exc.ToArray() : null;
        return true;
    }

    private static ResourceType OptionToType(string option) => option switch
    {
        "script" => ResourceType.Script,
        "image" => ResourceType.Image,
        "stylesheet" or "css" => ResourceType.Stylesheet,
        "subdocument" or "frame" => ResourceType.Subdocument,
        "xmlhttprequest" or "xhr" => ResourceType.XmlHttpRequest,
        "media" => ResourceType.Media,
        "font" => ResourceType.Font,
        "websocket" => ResourceType.WebSocket,
        "ping" or "beacon" => ResourceType.Ping,
        "object" or "object-subrequest" => ResourceType.Object,
        "other" => ResourceType.Other,
        _ => ResourceType.None,
    };

    [GeneratedRegex(@"^(0\.0\.0\.0|127\.0\.0\.1|::1?|::)\s+([^\s#]+)")]
    private static partial Regex HostsLineRegex();

    [GeneratedRegex(@"^[a-zA-Z0-9]([a-zA-Z0-9\-_]*[a-zA-Z0-9])?(\.[a-zA-Z0-9]([a-zA-Z0-9\-_]*[a-zA-Z0-9])?)*\.[a-zA-Z]{2,}$")]
    private static partial Regex BareDomainRegex();

}
