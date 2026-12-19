using Armchro.Core.Navigation;

namespace Armchro.Core.Privacy;

/// <summary>
/// Sites where ad and tracker blocking is turned off. An entry is a registrable domain and covers its subdomains, so
/// turning blocking off on "m.example.com" also covers "www.example.com", but sites on shared hosting
/// ("name.github.io") stay separate. Malicious-site protection never looks at these lists.
/// </summary>
public static class SitePauses
{
    /// <summary>The site a page belongs to, as it is shown to the user and stored.</summary>
    public static string SiteFor(string host) => DomainUtils.GetRegistrableDomain(DomainUtils.NormalizeHost(host) ?? host);

    /// <summary>True if a list entry covers the page's host.</summary>
    internal static bool Covers(string site, string host)
        => !string.IsNullOrEmpty(site) && DomainUtils.HostMatchesDomain(DomainUtils.NormalizeHost(host) ?? host, site);

    /// <summary>Turns blocking off (<paramref name="paused"/>) or back on for the site of <paramref name="host"/>.</summary>
    public static void Set(List<string> sites, string host, bool paused)
    {
        sites.RemoveAll(s => Covers(s, host));
        if (paused)
        {
            sites.Add(SiteFor(host));
        }
    }
}

/// <summary>
/// What was changed in private windows, on top of the profile's saved list. Kept in memory only: which sites were
/// visited in a private window must not end up in the settings file. Cleared with the last private window.
/// </summary>
public sealed class PrivateSitePauses
{
    private readonly List<string> _paused = [];
    private readonly List<string> _resumed = [];

    /// <summary>The sites where blocking is off in private windows.</summary>
    public IEnumerable<string> Apply(IEnumerable<string> saved)
        => _paused.Count == 0 && _resumed.Count == 0
            ? saved
            : saved.Where(s => !_resumed.Contains(s, StringComparer.OrdinalIgnoreCase)).Concat(_paused);

    public void Set(IEnumerable<string> saved, string host, bool paused)
    {
        _paused.RemoveAll(s => SitePauses.Covers(s, host));
        _resumed.RemoveAll(s => SitePauses.Covers(s, host));
        var covering = saved.Where(s => SitePauses.Covers(s, host)).ToList();
        if (!paused)
        {
            _resumed.AddRange(covering);
        }
        else if (covering.Count == 0)
        {
            _paused.Add(SitePauses.SiteFor(host));
        }
    }

    public void Clear()
    {
        _paused.Clear();
        _resumed.Clear();
    }
}
