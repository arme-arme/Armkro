using Armchro.E2E.Infrastructure;
using Microsoft.AspNetCore.Http;

namespace Armchro.E2E;

/// <summary>Area 8: Armchro's own requests must not carry state that links profiles or identifies the PC.</summary>
[Collection("Armchro")]
public sealed class PrivacyTests
{
    [Fact]
    public async Task SearchSuggestionsShareNoCookiesOrConnectionsBetweenProfiles()
    {
        await using var server = new TestServer();
        server.Handle("/suggest", c =>
        {
            // A suggestion server trying to recognise the user across requests and profiles.
            c.Response.Headers.Append("Set-Cookie", "tracker=" + Guid.NewGuid().ToString("N") + "; Max-Age=86400; Path=/");
            c.Response.ContentType = "application/json";
            return c.Response.WriteAsync("[\"" + c.Request.Query["q"] + "\",[\"one\",\"two\"]]");
        });
        await using var app = ArmchroInstance.Create(seed =>
        {
            foreach (var settings in seed.ProfileSettings.Values)
            {
                settings.Search.RemoteSuggestions = true; // the user opted in, in both profiles
            }
        });
        app.Environment["ARMCHRO_E2E_SUGGEST_URL"] = server.Url("suggest.localhost", "/suggest?q=%s");
        var page = server.Url("a.localhost", "/page?t=suggest");
        await app.StartAndConnectAsync(page);
        await app.WaitForPageAsync(0, 0, page);
        await app.CallAsync("open-window", new { profile = ArmchroInstance.ProfileB, urls = new[] { page } });
        await app.WaitForPageAsync(1, 0, page);

        foreach (var (window, text) in new[] { (0, "first from a"), (0, "second from a"), (1, "first from b"), (1, "second from b") })
        {
            var count = server.RequestsTo("/suggest").Count();
            await app.CallAsync("suggest", new { window, text });
            await ArmchroInstance.WaitAsync(() => Task.FromResult(server.RequestsTo("/suggest").Count() > count), "the suggestion request is sent");
        }

        var requests = server.RequestsTo("/suggest").ToList();
        Assert.All(requests, r => Assert.Null(r.Cookie)); // the cookie set by the server is never sent back
        Assert.All(requests, r => Assert.DoesNotContain("/0.", r.UserAgent ?? string.Empty)); // no Armchro version in the user agent
        var fromA = requests.Where(r => r.PathAndQuery.Contains("from%20a")).Select(r => r.ConnectionId).ToHashSet();
        var fromB = requests.Where(r => r.PathAndQuery.Contains("from%20b")).Select(r => r.ConnectionId).ToHashSet();
        Assert.Empty(fromA.Intersect(fromB)); // never the same connection for two profiles
    }
}
