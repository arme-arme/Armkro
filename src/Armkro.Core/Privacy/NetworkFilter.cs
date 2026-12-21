using Armkro.Core.Navigation;

namespace Armkro.Core.Privacy;

/// <summary>A compiled network rule (Adblock Plus syntax).</summary>
public sealed class NetworkFilter
{
    public string Raw { get; internal set; } = string.Empty;

    public bool IsException { get; internal set; }

    public bool Important { get; internal set; }

    public bool MatchCase { get; internal set; }

    public ResourceType Types { get; internal set; } = ResourceType.AllSubresources;

    public bool? ThirdParty { get; internal set; }

    public string[]? IncludeDomains { get; internal set; }

    public string[]? ExcludeDomains { get; internal set; }

    public FilterCategory Category { get; internal set; }

    public int ListIndex { get; internal set; }

    public PageExceptionFlags PageFlags { get; internal set; }

    /// <summary>Set when the rule is exactly "||host^" (possibly with options): it is indexed by host.</summary>
    public string? Hostname { get; internal set; }

    internal bool HostAnchor;
    internal bool StartAnchor;
    internal bool EndAnchor;
    internal string[] Segments = Array.Empty<string>();

    internal bool HasNoOptions =>
        Types == ResourceType.AllSubresources && ThirdParty is null && IncludeDomains is null && ExcludeDomains is null && !Important && !MatchCase;

    internal bool OptionsMatch(MatchContext ctx)
    {
        if ((Types & ctx.Type) == 0)
        {
            return false;
        }

        if (ThirdParty is bool wantThirdParty && ctx.IsThirdParty != wantThirdParty)
        {
            return false;
        }

        return DomainsMatch(ctx.PageHost);
    }

    internal bool DomainsMatch(string? pageHost)
    {
        if (IncludeDomains != null)
        {
            if (string.IsNullOrEmpty(pageHost))
            {
                return false;
            }

            var any = false;
            foreach (var domain in IncludeDomains)
            {
                if (DomainUtils.HostMatchesDomain(pageHost, domain))
                {
                    any = true;
                    break;
                }
            }

            if (!any)
            {
                return false;
            }
        }

        if (ExcludeDomains != null && !string.IsNullOrEmpty(pageHost))
        {
            foreach (var domain in ExcludeDomains)
            {
                if (DomainUtils.HostMatchesDomain(pageHost, domain))
                {
                    return false;
                }
            }
        }

        return true;
    }

    internal bool PatternMatches(MatchContext ctx)
    {
        var url = MatchCase ? ctx.Url : ctx.LowerUrl;
        return PatternMatcher.Match(this, url, ctx.HostStart, ctx.HostEnd);
    }

    public override string ToString() => Raw;
}

/// <summary>Per-request data shared by all rule checks.</summary>
internal sealed class MatchContext
{
    private bool? _thirdParty;

    public MatchContext(string url, string lowerUrl, int hostStart, int hostEnd, string? pageHost, ResourceType type)
    {
        Url = url;
        LowerUrl = lowerUrl;
        HostStart = hostStart;
        HostEnd = hostEnd;
        PageHost = pageHost;
        Type = type;
    }

    public string Url { get; }

    public string LowerUrl { get; }

    public int HostStart { get; }

    public int HostEnd { get; }

    public string? PageHost { get; }

    public ResourceType Type { get; }

    public string Host => LowerUrl.Substring(HostStart, HostEnd - HostStart);

    public bool IsThirdParty => _thirdParty ??= DomainUtils.IsThirdParty(LowerUrl.AsSpan(HostStart, HostEnd - HostStart), PageHost);
}

/// <summary>
/// Wildcard matcher implementing Adblock Plus pattern semantics:
/// '*' any sequence, '^' a separator character or end of URL, '|' start/end anchors, '||' host anchor.
/// </summary>
internal static class PatternMatcher
{
    public static bool IsSeparator(char c)
        => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or '%');

    public static bool Match(NetworkFilter f, string url, int hostStart, int hostEnd)
    {
        var segs = f.Segments;
        if (segs.Length == 0)
        {
            return true;
        }

        if (f.HostAnchor)
        {
            for (var start = hostStart; start < hostEnd; start++)
            {
                if (start != hostStart && url[start - 1] != '.')
                {
                    continue;
                }

                var end = MatchAt(url, start, segs[0]);
                if (end >= 0 && MatchRest(url, end, segs, 1, f.EndAnchor))
                {
                    return true;
                }
            }

            return false;
        }

        if (f.StartAnchor)
        {
            var end = MatchAt(url, 0, segs[0]);
            return end >= 0 && MatchRest(url, end, segs, 1, f.EndAnchor);
        }

        // The leftmost placement of each segment is optimal for '*' globs; with an end anchor only the last segment is
        // tied to the end, and MatchRest checks that one where it has to be. So one pass, linear in the URL: a long
        // hostile address can no longer make one check take seconds.
        if (Find(url, 0, segs[0], out var segEnd) < 0)
        {
            return false;
        }

        return segs.Length == 1 && f.EndAnchor ? EndsWith(url, 0, segs[0]) : MatchRest(url, segEnd, segs, 1, f.EndAnchor);
    }

    private static bool MatchRest(string url, int pos, string[] segs, int index, bool endAnchor)
    {
        for (var k = index; k < segs.Length; k++)
        {
            if (k == segs.Length - 1 && endAnchor)
            {
                return EndsWith(url, pos, segs[k]);
            }

            if (Find(url, pos, segs[k], out var end) < 0)
            {
                return false;
            }

            pos = end;
        }

        return !endAnchor || pos == url.Length;
    }

    /// <summary>
    /// True when <paramref name="seg"/> matches at or after <paramref name="pos"/> and ends exactly at the end of the URL.
    /// A segment always consumes its own length, except that trailing '^' may match the end of the URL with zero width,
    /// so only those few start positions are possible (instead of trying every position of the URL).
    /// </summary>
    private static bool EndsWith(string url, int pos, string seg)
    {
        var trailing = 0;
        while (trailing < seg.Length && seg[seg.Length - 1 - trailing] == '^')
        {
            trailing++;
        }

        for (var zeroWidth = 0; zeroWidth <= trailing; zeroWidth++)
        {
            var start = url.Length - (seg.Length - zeroWidth);
            if (start >= pos && MatchAt(url, start, seg) == url.Length)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Matches a segment exactly at <paramref name="pos"/>; returns the end index or -1.</summary>
    private static int MatchAt(string s, int pos, string seg)
    {
        var i = pos;
        for (var k = 0; k < seg.Length; k++)
        {
            var p = seg[k];
            if (p == '^')
            {
                if (i == s.Length)
                {
                    for (var r = k + 1; r < seg.Length; r++)
                    {
                        if (seg[r] != '^')
                        {
                            return -1;
                        }
                    }

                    return i;
                }

                if (!IsSeparator(s[i]))
                {
                    return -1;
                }

                i++;
            }
            else
            {
                if (i >= s.Length || s[i] != p)
                {
                    return -1;
                }

                i++;
            }
        }

        return i;
    }

    private static int Find(string s, int from, string seg, out int end)
    {
        if (seg.IndexOf('^') < 0)
        {
            var idx = s.IndexOf(seg, from, StringComparison.Ordinal);
            end = idx < 0 ? -1 : idx + seg.Length;
            return idx;
        }

        for (var i = from; i <= s.Length; i++)
        {
            var e = MatchAt(s, i, seg);
            if (e >= 0)
            {
                end = e;
                return i;
            }
        }

        end = -1;
        return -1;
    }
}
