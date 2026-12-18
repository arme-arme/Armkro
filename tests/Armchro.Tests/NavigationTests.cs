using Armchro.Core.Navigation;
using Armchro.Core.Settings;

namespace Armchro.Tests;

public class NavigationTests
{
    [Theory]
    [InlineData("https://user:pass@example.com/a?b=c#d", "https://example.com/a?b=c#d")]
    [InlineData("http://user@example.com:8080/", "http://example.com:8080/")]
    [InlineData("http://user:p%40ss@host/", "http://host/")]
    [InlineData("http://a:b@c@host/x", "http://host/x")]
    [InlineData("https://user:pass@[::1]:5000/", "https://[::1]:5000/")]
    [InlineData("ftp://u:p@files.example", "ftp://files.example")]
    [InlineData("wss://u:p@socket.example/chat", "wss://socket.example/chat")]
    [InlineData("https://example.com/path/with@sign?mail=a@b.c", "https://example.com/path/with@sign?mail=a@b.c")]
    [InlineData("https://example.com?next=http://u:p@x", "https://example.com?next=http://u:p@x")]
    [InlineData("mailto:someone@example.com", "mailto:someone@example.com")]
    [InlineData("data:text/plain,user:pass@host", "data:text/plain,user:pass@host")]
    [InlineData("Plain title with an @ sign", "Plain title with an @ sign")]
    [InlineData("", "")]
    public void UrlPrivacy_StripsOnlyTheSignInPart(string input, string expected)
    {
        Assert.Equal(expected, UrlPrivacy.StripCredentials(input));
        Assert.Equal(input != expected, UrlPrivacy.HasCredentials(input));
    }

    [Theory]
    [InlineData("example.com", OmniboxKind.Url, "https://example.com/")]
    [InlineData("www.google.com/search?q=x", OmniboxKind.Url, "https://www.google.com/search?q=x")]
    [InlineData("https://github.com", OmniboxKind.Url, "https://github.com/")]
    [InlineData("localhost:3000", OmniboxKind.Url, "http://localhost:3000/")]
    [InlineData("127.0.0.1:8080/api", OmniboxKind.Url, "http://127.0.0.1:8080/api")]
    [InlineData("[::1]:5000", OmniboxKind.Url, "http://[::1]:5000/")]
    [InlineData("news.bbc.co.uk", OmniboxKind.Url, "https://news.bbc.co.uk/")]
    [InlineData("my-app.dev", OmniboxKind.Url, "https://my-app.dev/")]
    [InlineData("about:blank", OmniboxKind.Url, "about:blank")]
    [InlineData("weather tomorrow", OmniboxKind.Search, "weather tomorrow")]
    [InlineData("node.js", OmniboxKind.Search, "node.js")]
    [InlineData("hello", OmniboxKind.Search, "hello")]
    [InlineData("?example.com", OmniboxKind.Search, "example.com")]
    [InlineData("1.5", OmniboxKind.Search, "1.5")]
    [InlineData("javascript:alert(1)", OmniboxKind.Search, "javascript:alert(1)")]
    [InlineData("armchro://settings", OmniboxKind.Internal, "armchro://settings")]
    [InlineData("https://example.com/my file.pdf", OmniboxKind.Url, "https://example.com/my%20file.pdf")]
    [InlineData("http: what is http", OmniboxKind.Search, "http: what is http")]
    public void Interpret_ClassifiesInput(string input, OmniboxKind kind, string value)
    {
        var result = Omnibox.Interpret(input);
        Assert.Equal(kind, result.Kind);
        Assert.Equal(value, result.Value);
    }

    [Fact]
    public void Interpret_DataUrlWithSpaces()
    {
        var result = Omnibox.Interpret("data:text/html,<p style='color:red'>hi there</p>");
        Assert.Equal(OmniboxKind.Url, result.Kind);
        Assert.StartsWith("data:text/html,", result.Value);
    }

    [Fact]
    public void Interpret_FilePath()
    {
        var result = Omnibox.Interpret(@"C:\Users\Public\page.html");
        Assert.Equal(OmniboxKind.Url, result.Kind);
        Assert.StartsWith("file:///C:/Users/Public/page.html", result.Value);
    }

    [Fact]
    public void ToNavigableUrl_UsesGoogleByDefault()
    {
        var engine = SearchEngines.Resolve(new SearchSettings());
        Assert.Equal("google", engine.Id);
        Assert.Equal("https://www.google.com/search?q=c%23%20tutorial", Omnibox.ToNavigableUrl("c# tutorial", engine));
    }

    [Fact]
    public void CustomEngine_IsValidated()
    {
        var settings = new SearchSettings
        {
            EngineId = "x",
            CustomEngines = { new CustomSearchEngine { Id = "x", Name = "X", QueryUrl = "https://search.example/?q=%s" } },
        };
        Assert.Equal("https://search.example/?q=a%20b", SearchEngines.Resolve(settings).BuildSearchUrl("a b"));
        Assert.False(SearchEngines.IsValidTemplate("javascript:%s"));
        Assert.False(SearchEngines.IsValidTemplate("https://no-placeholder.example/"));
    }

    [Theory]
    [InlineData("www.example.com", "example.com")]
    [InlineData("a.b.example.com", "example.com")]
    [InlineData("news.bbc.co.uk", "bbc.co.uk")]
    [InlineData("user.github.io", "user.github.io")]
    [InlineData("192.168.1.1", "192.168.1.1")]
    [InlineData("localhost", "localhost")]
    public void RegistrableDomain(string host, string expected)
        => Assert.Equal(expected, DomainUtils.GetRegistrableDomain(host));

    [Fact]
    public void ThirdParty_UsesRegistrableDomain()
    {
        Assert.False(DomainUtils.IsThirdParty("static.example.com", "www.example.com"));
        Assert.True(DomainUtils.IsThirdParty("alice.github.io", "bob.github.io"));
        Assert.True(DomainUtils.IsThirdParty("cdn.other.net", "example.com"));
    }

    [Theory]
    [InlineData("https://www.Example.com/path", "example.com")]
    [InlineData("sub.example.org", "sub.example.org")]
    [InlineData("  ", null)]
    public void NormalizeSiteInput(string input, string? expected)
        => Assert.Equal(expected, DomainUtils.NormalizeSiteInput(input));

    [Fact]
    public void SiteList_MatchesSubdomains()
    {
        var list = new[] { "example.com" };
        Assert.True(DomainUtils.SiteListContains(list, "www.example.com"));
        Assert.True(DomainUtils.SiteListContains(list, "example.com"));
        Assert.False(DomainUtils.SiteListContains(list, "notexample.com"));
    }
}
