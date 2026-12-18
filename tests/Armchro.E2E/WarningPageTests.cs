using Armchro.Core.Privacy;
using Armchro.E2E.Infrastructure;
using Xunit.Abstractions;

namespace Armchro.E2E;

/// <summary>
/// The dangerous-site warning page and Armchro's other internal pages can only be driven by Armchro itself: a web
/// page can neither press "Continue to the site" for the user (code review of 2026-12-18, App finding 1) nor show
/// its own text on an internal page. The real button still works.
/// </summary>
[Collection("Armchro")]
public sealed class WarningPageTests(ITestOutputHelper output)
{
    private const string Internal = "https://app.armchro.internal/";

    private static ArmchroInstance Create(TestServer server) => ArmchroInstance.Create(seed =>
        seed.AddList("e2e-phishing", server.Url("lists.localhost", "/phishing.txt"), FilterCategory.Malicious, "! e2e\n||phish.localhost^\n"));

    private static async Task<string> UrlAsync(ArmchroInstance app, int tab) => (await app.TabAsync(0, tab))["url"]!.GetValue<string>();

    [Fact]
    public async Task OpenerCannotContinueToTheBlockedSiteInItsPopup()
    {
        await using var server = new TestServer();
        var phishing = server.Url("phish.localhost", "/login");
        server.Html("/login", "<!doctype html><title>phishing</title>");
        server.Html("/opener.html", "<!doctype html><title>opener</title>");
        await using var app = Create(server);
        await app.StartAndConnectAsync();
        await app.WaitForPageAsync(0, 0, Internal + "newtab.html"); // not at the very start (see SmokeTests)
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = server.Url("a.localhost", "/opener.html") });
        await app.WaitForPageAsync(0, 0, server.Url("a.localhost", "/opener.html"));

        // The attack from the review: open the listed site in a pop-up (Armchro shows its warning there), then point
        // the pop-up at the "Continue" action address.
        var action = Internal + "action?type=proceed&url=" + Uri.EscapeDataString(phishing);
        server.Html("/blank", "<!doctype html><title>blank</title>");
        await app.EvalAsync(0, 0, $$"""
            window.w = window.open({{System.Text.Json.JsonSerializer.Serialize(server.Url("b.localhost", "/blank"))}});
            setTimeout(() => { window.w.location = {{System.Text.Json.JsonSerializer.Serialize(phishing)}}; }, 2500);
            setTimeout(() => { window.w.location = {{System.Text.Json.JsonSerializer.Serialize(action)}}; }, 5000);
            setTimeout(() => { window.w.location = {{System.Text.Json.JsonSerializer.Serialize(action + "&t=guess")}}; }, 6000);
            'ok'
            """, userGesture: true);
        await ArmchroInstance.WaitAsync(async () => (await app.StateAsync())[0]!["tabs"]!.AsArray().Count == 2, "the pop-up opens");
        try
        {
            await ArmchroInstance.WaitAsync(async () => (await UrlAsync(app, 1)).StartsWith(Internal + "warning.html"), "the warning page in the pop-up");
        }
        catch (TimeoutException)
        {
            output.WriteLine((await app.StateAsync()).ToJsonString());
            throw;
        }

        await Task.Delay(6000);

        var url = await UrlAsync(app, 1);
        output.WriteLine("pop-up: " + url);
        Assert.StartsWith(Internal + "warning.html", url);
        Assert.Empty(server.RequestsTo("/login"));
    }

    [Fact]
    public async Task PageCannotShowItsOwnTextOnTheWarningPage()
    {
        await using var server = new TestServer();
        server.Html("/scam.html", "<!doctype html><title>scam</title>");
        await using var app = Create(server);
        await app.StartAndConnectAsync();
        await app.WaitForPageAsync(0, 0, Internal + "newtab.html"); // not at the very start (see SmokeTests)
        var page = server.Url("a.localhost", "/scam.html");
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = page });
        await app.WaitForPageAsync(0, 0, page);

        await app.EvalAsync(0, 0, $"location.href = '{Internal}warning.html?url=x&reason=Call%20support%20now'; 'ok'");
        await Task.Delay(3000);
        await app.EvalAsync(0, 0, $"location.href = 'http://app.armchro.internal/warning.html?reason=x'; 'ok'");
        await Task.Delay(3000);

        Assert.StartsWith(page, await UrlAsync(app, 0));
    }

    [Fact]
    public async Task TheRealContinueButtonStillWorks()
    {
        await using var server = new TestServer();
        var phishing = server.Url("phish.localhost", "/login");
        server.Html("/login", "<!doctype html><title>phishing</title>");
        await using var app = Create(server);
        await app.StartAndConnectAsync();
        await app.WaitForPageAsync(0, 0, Internal + "newtab.html"); // not at the very start (see SmokeTests)
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = phishing });
        await ArmchroInstance.WaitAsync(async () => (await UrlAsync(app, 0)).StartsWith(Internal + "warning.html"), "the warning page");
        Assert.Empty(server.RequestsTo("/login"));

        await app.EvalAsync(0, 0, "document.getElementById('proceed').click(); 'ok'", userGesture: true);
        await app.WaitForPageAsync(0, 0, phishing);
        Assert.NotEmpty(server.RequestsTo("/login"));
    }
}
