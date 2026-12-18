using System.Net;

namespace Armchro.Core.Navigation;

/// <summary>
/// Host helpers used for first/third-party decisions and per-site settings.
/// The registrable-domain logic uses a compact list of common multi-label public suffixes
/// instead of the full Public Suffix List; it is accurate for the vast majority of sites.
/// </summary>
public static class DomainUtils
{
    private static readonly HashSet<string> MultiLabelSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        // Country second-level domains
        "co.uk", "org.uk", "ac.uk", "gov.uk", "ltd.uk", "plc.uk", "me.uk", "net.uk", "sch.uk", "nhs.uk",
        "com.au", "net.au", "org.au", "edu.au", "gov.au", "asn.au", "id.au",
        "co.nz", "org.nz", "net.nz", "govt.nz", "ac.nz",
        "co.jp", "ne.jp", "or.jp", "ac.jp", "go.jp", "ed.jp", "gr.jp", "lg.jp",
        "co.kr", "or.kr", "ne.kr", "go.kr", "ac.kr",
        "com.cn", "net.cn", "org.cn", "gov.cn", "edu.cn",
        "com.hk", "org.hk", "net.hk", "edu.hk", "gov.hk",
        "com.tw", "org.tw", "net.tw", "edu.tw", "gov.tw",
        "com.sg", "org.sg", "net.sg", "edu.sg", "gov.sg",
        "com.my", "org.my", "net.my", "edu.my", "gov.my",
        "co.in", "net.in", "org.in", "firm.in", "gen.in", "ind.in", "ac.in", "edu.in", "gov.in", "res.in",
        "co.id", "or.id", "ac.id", "go.id", "web.id",
        "co.th", "in.th", "ac.th", "go.th", "or.th",
        "com.ph", "net.ph", "org.ph", "gov.ph", "edu.ph",
        "com.vn", "net.vn", "org.vn", "edu.vn", "gov.vn",
        "com.pk", "net.pk", "org.pk", "edu.pk", "gov.pk",
        "com.br", "net.br", "org.br", "gov.br", "edu.br", "art.br", "blog.br",
        "com.ar", "net.ar", "org.ar", "gob.ar", "edu.ar",
        "com.mx", "net.mx", "org.mx", "gob.mx", "edu.mx",
        "com.co", "net.co", "org.co", "gov.co", "edu.co",
        "com.pe", "net.pe", "org.pe", "gob.pe", "edu.pe",
        "com.ve", "co.ve", "com.ec", "com.uy", "com.py", "com.bo", "cl.cl",
        "co.za", "org.za", "net.za", "gov.za", "ac.za", "edu.za",
        "com.ng", "org.ng", "gov.ng", "edu.ng", "com.eg", "org.eg", "gov.eg", "edu.eg",
        "co.ke", "or.ke", "ac.ke", "go.ke", "co.tz", "co.ug",
        "com.tr", "net.tr", "org.tr", "gov.tr", "edu.tr", "av.tr", "gen.tr", "bel.tr",
        "com.sa", "net.sa", "org.sa", "gov.sa", "edu.sa", "com.ae", "net.ae", "org.ae", "gov.ae",
        "co.il", "org.il", "net.il", "ac.il", "gov.il", "muni.il",
        "com.ua", "net.ua", "org.ua", "gov.ua", "edu.ua", "in.ua", "kiev.ua",
        "com.pl", "net.pl", "org.pl", "gov.pl", "edu.pl", "waw.pl",
        "com.ru", "net.ru", "org.ru", "msk.ru", "spb.ru",
        "co.at", "or.at", "gv.at", "ac.at",
        "com.es", "nom.es", "org.es", "gob.es", "edu.es",
        "com.pt", "org.pt", "gov.pt", "edu.pt",
        "com.gr", "net.gr", "org.gr", "gov.gr", "edu.gr",
        "co.hu", "org.hu",
        "com.ro", "org.ro", "co.ro",
        "co.it", "gov.it", "edu.it",
        "asso.fr", "com.fr", "gouv.fr", "nom.fr",
        "com.de",
        "com.bd", "net.bd", "org.bd", "gov.bd", "edu.bd",
        "com.lk", "org.lk", "edu.lk", "gov.lk",
        "com.np", "org.np", "edu.np", "gov.np",

        // Shared-hosting suffixes (each customer is a separate site)
        "github.io", "gitlab.io", "pages.dev", "workers.dev", "netlify.app", "vercel.app", "herokuapp.com",
        "azurewebsites.net", "cloudapp.net", "azurestaticapps.net", "web.app", "firebaseapp.com", "appspot.com",
        "blogspot.com", "wordpress.com", "tumblr.com", "glitch.me", "repl.co", "fly.dev", "onrender.com",
        "s3.amazonaws.com", "cloudfront.net", "amplifyapp.com", "translate.goog", "ngrok.io", "ngrok-free.app",
        "sharepoint.com", "myshopify.com", "wixsite.com", "weebly.com", "squarespace.com", "neocities.org",
        "surge.sh", "deno.dev", "codeberg.page", "bitbucket.io", "readthedocs.io",
    };

    /// <summary>Lower-cased host of an absolute URL, or null.</summary>
    public static string? GetHost(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        return string.IsNullOrEmpty(uri.Host) ? null : NormalizeHost(uri.IdnHost.ToLowerInvariant().Trim('[', ']'));
    }

    /// <summary>
    /// A host in the form filter lists and site settings use: the trailing dot of a fully qualified name removed
    /// ("example.com." is the same site as "example.com") and an IPv4-mapped IPv6 address written as IPv4.
    /// </summary>
    public static string? NormalizeHost(string? host)
    {
        if (string.IsNullOrEmpty(host))
        {
            return host;
        }

        if (host[^1] == '.')
        {
            var trimmed = host.TrimEnd('.');
            return trimmed.Length == 0 ? host : trimmed;
        }

        return host.Contains(':') && TryMapIPv4MappedIPv6(host, out var ipv4) ? ipv4 : host;
    }

    /// <summary>"[::ffff:10a:d345]" or "::ffff:1.10.211.69" -> "1.10.211.69".</summary>
    public static bool TryMapIPv4MappedIPv6(string host, out string ipv4)
    {
        ipv4 = string.Empty;
        var bare = host.Trim('[', ']');
        if (!bare.Contains("ffff", StringComparison.OrdinalIgnoreCase)
            || !IPAddress.TryParse(bare, out var address)
            || !address.IsIPv4MappedToIPv6)
        {
            return false;
        }

        ipv4 = address.MapToIPv4().ToString();
        return true;
    }

    /// <summary>"Origin" for permissions: scheme://host[:port].</summary>
    public static string? GetOrigin(string? url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
        {
            return null;
        }

        return uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
    }

    public static bool IsIpAddress(string host) => IPAddress.TryParse(host.Trim('[', ']'), out _);

    /// <summary>eTLD+1, e.g. "news.bbc.co.uk" -> "bbc.co.uk", "a.b.example.com" -> "example.com".</summary>
    public static string GetRegistrableDomain(string host)
    {
        if (string.IsNullOrEmpty(host))
        {
            return string.Empty;
        }

        host = host.TrimEnd('.').ToLowerInvariant();
        if (IsIpAddress(host) || !host.Contains('.', StringComparison.Ordinal))
        {
            return host;
        }

        var labels = host.Split('.');
        for (var i = 0; i < labels.Length - 1; i++)
        {
            var suffix = string.Join('.', labels, i + 1, labels.Length - i - 1);
            if (MultiLabelSuffixes.Contains(suffix))
            {
                return string.Join('.', labels, i, labels.Length - i);
            }
        }

        return labels.Length >= 2 ? labels[^2] + "." + labels[^1] : host;
    }

    public static bool IsThirdParty(string requestHost, string? pageHost) => IsThirdParty(requestHost.AsSpan(), pageHost);

    /// <summary>
    /// Same result as comparing <see cref="GetRegistrableDomain"/> of both hosts, without allocating for ASCII host
    /// names (every host the engine reports; checked for each ad-blocking rule with a third-party option).
    /// </summary>
    public static bool IsThirdParty(ReadOnlySpan<char> requestHost, string? pageHost)
    {
        if (string.IsNullOrEmpty(pageHost))
        {
            return true;
        }

        if (System.Text.Ascii.IsValid(requestHost) && System.Text.Ascii.IsValid(pageHost)
            && RegistrableDomainAscii(requestHost) is { } a && RegistrableDomainAscii(pageHost) is { } b)
        {
            return !requestHost.Slice(a.Start, a.Length).Equals(pageHost.AsSpan(b.Start, b.Length), StringComparison.OrdinalIgnoreCase);
        }

        return !string.Equals(GetRegistrableDomain(requestHost.ToString()), GetRegistrableDomain(pageHost), StringComparison.OrdinalIgnoreCase);
    }

    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> SuffixLookup = MultiLabelSuffixes.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>
    /// <see cref="GetRegistrableDomain"/> for an ASCII host, as a range of the (untrimmed) host; null when the host is
    /// an IP address or has no dot (then the whole trimmed host is the result: the caller falls back to the full method).
    /// </summary>
    private static (int Start, int Length)? RegistrableDomainAscii(ReadOnlySpan<char> host)
    {
        var trimmed = host.TrimEnd('.');
        if (trimmed.IsEmpty || !trimmed.Contains('.') || IPAddress.TryParse(trimmed.Trim("[]".AsSpan()), out _))
        {
            return null;
        }

        // Longest suffix first, as the original loop over labels does.
        var start = 0;
        while (true)
        {
            var dot = trimmed[start..].IndexOf('.');
            if (dot < 0)
            {
                break;
            }

            var suffixStart = start + dot + 1;
            if (SuffixLookup.Contains(trimmed[suffixStart..]))
            {
                return (start, trimmed.Length - start);
            }

            start = suffixStart;
        }

        var last = trimmed.LastIndexOf('.');
        var secondLast = trimmed[..last].LastIndexOf('.');
        return (secondLast + 1, trimmed.Length - secondLast - 1);
    }

    /// <summary>True when <paramref name="host"/> equals <paramref name="domain"/> or is a subdomain of it.</summary>
    public static bool HostMatchesDomain(string host, string domain)
    {
        if (host.Length == domain.Length)
        {
            return host.Equals(domain, StringComparison.OrdinalIgnoreCase);
        }

        return host.Length > domain.Length
               && host.EndsWith(domain, StringComparison.OrdinalIgnoreCase)
               && host[host.Length - domain.Length - 1] == '.';
    }

    /// <summary>"a.b.example.com" -> a.b.example.com, b.example.com, example.com, com.</summary>
    public static IEnumerable<string> HostAndParents(string host)
    {
        var current = host;
        while (!string.IsNullOrEmpty(current))
        {
            yield return current;
            var dot = current.IndexOf('.');
            if (dot < 0)
            {
                yield break;
            }

            current = current[(dot + 1)..];
        }
    }

    /// <summary>Normalises user input like "https://www.example.com/path" into "example.com"-style site keys.</summary>
    public static string? NormalizeSiteInput(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var text = input.Trim().ToLowerInvariant();
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        var host = GetHost(text);
        if (host is null)
        {
            return null;
        }

        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    /// <summary>True if the page host is covered by a site list entry (entries match the host and its subdomains).</summary>
    public static bool SiteListContains(IEnumerable<string> sites, string? host)
    {
        host = NormalizeHost(host);
        if (string.IsNullOrEmpty(host))
        {
            return false;
        }

        foreach (var site in sites)
        {
            if (!string.IsNullOrEmpty(site) && HostMatchesDomain(host, site))
            {
                return true;
            }
        }

        return false;
    }
}
