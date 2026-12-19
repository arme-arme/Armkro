using Armchro.Core.Navigation;
using Armchro.Core.Privacy;

namespace Armchro.Tests;

/// <summary>The per-site blocking switch: which sites one click covers, and what a private window may change.</summary>
public class SitePausesTests
{
    [Theory]
    [InlineData("www.example.com", "example.com")]
    [InlineData("news.bbc.co.uk", "bbc.co.uk")]
    [InlineData("example.com.", "example.com")]
    [InlineData("name.github.io", "name.github.io")] // shared hosting: not all of github.io
    [InlineData("192.168.1.10", "192.168.1.10")]
    public void SiteFor_IsTheRegistrableDomain(string host, string site) => Assert.Equal(site, SitePauses.SiteFor(host));

    [Fact]
    public void Set_CoversTheWholeSiteAndNothingElse()
    {
        var sites = new List<string> { "other.example" };
        SitePauses.Set(sites, "m.example.com", paused: true);

        Assert.Equal(["other.example", "example.com"], sites);
        Assert.True(DomainUtils.SiteListContains(sites, "www.example.com"));
        Assert.False(DomainUtils.SiteListContains(sites, "notexample.com"));
    }

    [Fact]
    public void Set_TwiceStoresOneEntry()
    {
        var sites = new List<string>();
        SitePauses.Set(sites, "www.example.com", paused: true);
        SitePauses.Set(sites, "m.example.com", paused: true);
        Assert.Equal(["example.com"], sites);
    }

    [Fact]
    public void Set_BackOnRemovesEveryEntryThatCoversThePage()
    {
        // "mail.example.com" was typed in Settings; both entries keep blocking off on mail.example.com.
        var sites = new List<string> { "mail.example.com", "example.com", "other.example" };
        SitePauses.Set(sites, "mail.example.com", paused: false);
        Assert.Equal(["other.example"], sites);
    }

    [Fact]
    public void PrivateChangesNeverTouchTheSavedList()
    {
        var saved = new List<string> { "saved.example" };
        var priv = new PrivateSitePauses();
        Assert.Same(saved, priv.Apply(saved)); // nothing changed: no work per request

        priv.Set(saved, "www.secret.example", paused: true);
        priv.Set(saved, "saved.example", paused: false);

        Assert.Equal(["secret.example"], priv.Apply(saved));
        Assert.Equal(["saved.example"], saved);

        priv.Set(saved, "www.secret.example", paused: false);
        priv.Set(saved, "saved.example", paused: true);
        Assert.Equal(["saved.example"], priv.Apply(saved));

        priv.Set(saved, "www.secret.example", paused: true);
        priv.Clear();
        Assert.Equal(["saved.example"], priv.Apply(saved));
    }
}
