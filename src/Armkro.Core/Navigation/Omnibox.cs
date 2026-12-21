using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Armkro.Core.Settings;

namespace Armkro.Core.Navigation;

public enum OmniboxKind
{
    None,
    Url,
    Search,
    Internal,
}

public readonly record struct OmniboxResult(OmniboxKind Kind, string Value)
{
    public static readonly OmniboxResult None = new(OmniboxKind.None, string.Empty);
}

/// <summary>
/// Decides whether address-bar input is a URL to open or text to search for.
/// </summary>
public static partial class Omnibox
{
    private static readonly HashSet<string> NavigableSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "http", "https", "file", "ftp", "about", "data", "view-source", "mailto", "blob", "edge", "chrome",
    };

    // Common generic TLDs. Every two-letter alphabetic TLD (country codes) and IDN TLDs (xn--) are accepted too.
    private static readonly HashSet<string> GenericTlds = new(StringComparer.OrdinalIgnoreCase)
    {
        "com", "net", "org", "edu", "gov", "mil", "int", "info", "biz", "name", "pro", "aero", "coop", "museum",
        "app", "dev", "page", "io", "ai", "xyz", "online", "site", "website", "tech", "store", "shop", "blog",
        "cloud", "news", "live", "life", "world", "today", "space", "fun", "art", "design", "media", "studio",
        "agency", "digital", "network", "email", "link", "click", "help", "wiki", "top", "icu", "vip", "club",
        "group", "company", "solutions", "services", "systems", "software", "games", "game", "video", "tv", "music",
        "photo", "photos", "pics", "travel", "money", "finance", "bank", "insurance", "health", "care", "law",
        "academy", "school", "university", "college", "education", "science", "codes", "zone", "one", "global",
        "social", "chat", "community", "events", "city", "land", "plus", "run", "ltd", "inc", "llc", "gmbh",
        "google", "microsoft", "apple", "amazon", "youtube", "gle", "goog", "mozilla", "porn", "sex", "adult",
        "mobi", "asia", "tel", "jobs", "cat", "post", "travel", "xxx", "eus", "scot", "wales", "london", "berlin",
        "paris", "nyc", "tokyo", "moscow", "africa", "arpa", "onion", "test", "example", "invalid", "local",
        "internal", "localhost", "lan", "home", "corp", "build", "army", "navy", "gay", "lol", "wtf", "rocks",
        "ninja", "guru", "expert", "tips", "how", "new", "free", "best", "page", "box", "foo", "zip", "mov", "meme",
    };

    public static OmniboxResult Interpret(string? input)
    {
        var text = (input ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return OmniboxResult.None;
        }

        if (text[0] == '?')
        {
            var query = text[1..].Trim();
            return query.Length == 0 ? OmniboxResult.None : new OmniboxResult(OmniboxKind.Search, query);
        }

        // Windows paths: C:\folder\file.html or \\server\share
        if (WindowsPathRegex().IsMatch(text) || text.StartsWith(@"\\", StringComparison.Ordinal))
        {
            if (Uri.TryCreate(text, UriKind.Absolute, out var fileUri) && fileUri.IsFile)
            {
                return new OmniboxResult(OmniboxKind.Url, fileUri.AbsoluteUri);
            }
        }

        var schemeMatch = SchemeRegex().Match(text);
        if (schemeMatch.Success)
        {
            var scheme = schemeMatch.Groups[1].Value.ToLowerInvariant();
            if (scheme is "armkro" or "armchro")
            {
                return new OmniboxResult(OmniboxKind.Internal, LegacyNames.UpgradeUrl(text.ToLowerInvariant()));
            }

            if (scheme == "javascript")
            {
                // Never execute script typed or pasted into the address bar.
                return new OmniboxResult(OmniboxKind.Search, text);
            }

            // Spaces are allowed in explicit URLs ("https://a.com/my file", data: URLs); otherwise
            // text like "http: what is it" is a search.
            var explicitUrl = !text.Contains(' ', StringComparison.Ordinal)
                              || scheme is "data" or "view-source" or "mailto"
                              || text.Contains("://", StringComparison.Ordinal);
            if (NavigableSchemes.Contains(scheme) && explicitUrl)
            {
                if (scheme is "http" or "https" && !text.Contains("//", StringComparison.Ordinal))
                {
                    // "http:example.com" -> treat as "http://example.com"
                    text = scheme + "://" + text[(scheme.Length + 1)..];
                }

                return Uri.TryCreate(text, UriKind.Absolute, out var uri)
                    ? new OmniboxResult(OmniboxKind.Url, uri.AbsoluteUri)
                    : new OmniboxResult(OmniboxKind.Url, text);
            }
        }

        if (text.Any(char.IsWhiteSpace))
        {
            return new OmniboxResult(OmniboxKind.Search, text);
        }

        if (TryNormalizeHost(text, out var url))
        {
            return new OmniboxResult(OmniboxKind.Url, url);
        }

        return new OmniboxResult(OmniboxKind.Search, text);
    }

    /// <summary>Converts the input to a navigable URL, using the search engine when it is not a URL.</summary>
    public static string? ToNavigableUrl(string? input, SearchEngine engine)
    {
        var result = Interpret(input);
        return result.Kind switch
        {
            OmniboxKind.Url => result.Value,
            OmniboxKind.Search => engine.BuildSearchUrl(result.Value),
            _ => null,
        };
    }

    // ISO 3166 country-code TLDs (plus eu, uk, su, ac).
    private static readonly HashSet<string> CountryTlds = new(
        ("ac ad ae af ag ai al am ao aq ar as at au aw ax az ba bb bd be bf bg bh bi bj bm bn bo br bs bt bw by bz " +
         "ca cc cd cf cg ch ci ck cl cm cn co cr cu cv cw cx cy cz de dj dk dm do dz ec ee eg er es et eu fi fj fk fm " +
         "fo fr ga gd ge gf gg gh gi gl gm gn gp gq gr gs gt gu gw gy hk hm hn hr ht hu id ie il im in io iq ir is it " +
         "je jm jo jp ke kg kh ki km kn kp kr kw ky kz la lb lc li lk lr ls lt lu lv ly ma mc md me mg mh mk ml mm mn " +
         "mo mp mq mr ms mt mu mv mw mx my mz na nc ne nf ng ni nl no np nr nu nz om pa pe pf pg ph pk pl pm pn pr ps " +
         "pt pw py qa re ro rs ru rw sa sb sc sd se sg sh si sk sl sm sn so sr ss st su sv sx sy sz tc td tf tg th tj " +
         "tk tl tm tn to tr tt tv tw tz ua ug uk us uy uz va vc ve vg vi vn vu wf ws ye yt za zm zw")
        .Split(' ', StringSplitOptions.RemoveEmptyEntries),
        StringComparer.OrdinalIgnoreCase);

    public static bool IsKnownTld(string tld)
        => CountryTlds.Contains(tld) || GenericTlds.Contains(tld) || tld.StartsWith("xn--", StringComparison.OrdinalIgnoreCase);

    private static bool TryNormalizeHost(string text, out string url)
    {
        url = string.Empty;
        var end = text.IndexOfAny(['/', '?', '#']);
        var hostPort = end < 0 ? text : text[..end];
        if (hostPort.Length == 0)
        {
            return false;
        }

        var at = hostPort.LastIndexOf('@');
        if (at >= 0)
        {
            // "user:pass@host" is an address with a sign-in: never send it (password included) to the search engine.
            // A plain "name@example.com" stays a search, as in other browsers (it is usually an email address).
            var userInfo = hostPort[..at];
            if (!userInfo.Contains(':', StringComparison.Ordinal) || !TryNormalizeHost(text[(at + 1)..], out var inner))
            {
                return false;
            }

            var schemeEnd = inner.IndexOf("://", StringComparison.Ordinal) + 3;
            return TryBuild(inner[..schemeEnd] + userInfo + "@" + inner[schemeEnd..], out url);
        }

        string host;
        string? port = null;

        if (hostPort[0] == '[')
        {
            var close = hostPort.IndexOf(']');
            if (close < 0)
            {
                return false;
            }

            host = hostPort[..(close + 1)];
            var after = hostPort[(close + 1)..];
            if (after.Length > 0)
            {
                if (after[0] != ':' || !IsPort(after[1..]))
                {
                    return false;
                }
            }

            if (!IPAddress.TryParse(host.Trim('[', ']'), out var v6) || v6.AddressFamily != AddressFamily.InterNetworkV6)
            {
                return false;
            }

            return TryBuild("http://" + text, out url);
        }

        var colon = hostPort.LastIndexOf(':');
        host = hostPort;
        if (colon >= 0)
        {
            port = hostPort[(colon + 1)..];
            host = hostPort[..colon];
            if (!IsPort(port))
            {
                return false;
            }
        }

        if (host.Length == 0)
        {
            return false;
        }

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
        {
            return TryBuild("http://" + text, out url);
        }

        if (host.Count(c => c == '.') == 3 && IPAddress.TryParse(host, out var v4) && v4.AddressFamily == AddressFamily.InterNetwork)
        {
            return TryBuild("http://" + text, out url);
        }

        var labels = host.Split('.');
        if (labels.Length < 2)
        {
            return false;
        }

        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-')
            {
                return false;
            }

            foreach (var c in label)
            {
                if (!(char.IsLetterOrDigit(c) || c == '-' || c == '_'))
                {
                    return false;
                }
            }
        }

        var tld = labels[^1];
        if (!IsKnownTld(tld) && port is null)
        {
            return false;
        }

        if (tld.All(char.IsAsciiDigit))
        {
            return false;
        }

        return TryBuild("https://" + text, out url);
    }

    private static bool IsPort(string value)
        => value.Length is > 0 and <= 5 && value.All(char.IsAsciiDigit) && int.Parse(value) is > 0 and <= 65535;

    private static bool TryBuild(string candidate, out string url)
    {
        if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            url = uri.AbsoluteUri;
            return true;
        }

        url = string.Empty;
        return false;
    }

    [GeneratedRegex(@"^[a-zA-Z]:[\\/]")]
    private static partial Regex WindowsPathRegex();

    [GeneratedRegex(@"^([a-zA-Z][a-zA-Z0-9+.\-]*):")]
    private static partial Regex SchemeRegex();
}
