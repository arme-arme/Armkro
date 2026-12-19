using Armchro.Core.Privacy;
using Armchro.Core.Settings;
using Armchro.E2E.Infrastructure;

namespace Armchro.E2E;

/// <summary>
/// The button in the address bar that turns ad and tracker blocking off for the current site and back on: one click,
/// remembered per site and per profile, and never a way around the protection from dangerous sites.
/// </summary>
[Collection("Armchro")]
public sealed class SiteBlockingToggleTests
{
    private static ArmchroInstance Create(TestServer server)
    {
        // Each load asks an ad host, a host on the malicious list and a harmless host (the last one shows that the page ran).
        server.Handle("/site.html", c =>
        {
            c.Response.ContentType = "text/html";
            var load = c.Request.Query["load"].ToString();
            return Microsoft.AspNetCore.Http.HttpResponseWritingExtensions.WriteAsync(c.Response, $$"""
                <!doctype html><title>site</title><input id="field">
                <script>
                  const go = (h, p) => fetch('http://' + h + ':{{server.Port}}' + p + '?page=' + location.hostname + '&load={{load}}', {mode:'no-cors'}).catch(() => {});
                  Promise.all([go('ads.localhost', '/ad'), go('malware.localhost', '/evil')]).then(() => go('ok.localhost', '/done'));
                </script>
                """);
        });
        return ArmchroInstance.Create(seed =>
        {
            seed.AddList("e2e-ads", server.Url("lists.localhost", "/ads.txt"), FilterCategory.Ads, "! e2e test list\n||ads.localhost^\n");
            seed.AddList("e2e-malware", server.Url("lists.localhost", "/malware.txt"), FilterCategory.Malicious, "! e2e test list\n||malware.localhost^\n");
        });
    }

    /// <summary>Waits until the page has asked for everything since the last clear; true if the ad request got through.</summary>
    private static async Task<bool> AdGotThroughAsync(TestServer server, string pageHost)
    {
        await ArmchroInstance.WaitAsync(() => Task.FromResult(server.RequestsTo("/done").Any(r => r.PathAndQuery.Contains("page=" + pageHost))), pageHost + " has made its requests");
        Assert.Empty(server.RequestsTo("/evil")); // in every state, on every page
        return server.RequestsTo("/ad").Any(r => r.PathAndQuery.Contains("page=" + pageHost));
    }

    private static async Task<bool> OpenAsync(ArmchroInstance app, TestServer server, int window, string pageHost)
    {
        server.Requests.Clear();
        await app.CallAsync("navigate", new { window, tab = 0, url = server.Url(pageHost, "/site.html?load=" + Guid.NewGuid().ToString("N")[..6]) });
        return await AdGotThroughAsync(server, pageHost);
    }

    private static async Task<bool> ClickAsync(ArmchroInstance app, TestServer server, int window, string pageHost)
    {
        server.Requests.Clear();
        await app.CallAsync("click-blocking-button", new { window });
        return await AdGotThroughAsync(server, pageHost); // the page reloads by itself
    }

    private static async Task<string?> ButtonAsync(ArmchroInstance app, int window) => (await app.StateAsync())[window]!["blockingButton"]?.GetValue<string>();

    private static List<string> SavedSites(ArmchroInstance app, string profile)
        => JsonStore.Load<BrowserSettings>(Path.Combine(app.ProfileDir(profile), "settings.json")).Normalize().Privacy.AllowlistedSites;

    private static async Task StartAsync(ArmchroInstance app)
    {
        await app.StartAndConnectAsync();
        await app.WaitForPageAsync(0, 0, "https://app.armchro.internal/newtab.html"); // not at the very start (see SmokeTests)
    }

    [Fact]
    public async Task OneClickTurnsBlockingOffForTheSite_RememberedPerProfile_DangerousSitesStayBlocked()
    {
        await using var server = new TestServer();
        await using var app = Create(server);
        await StartAsync(app);
        Assert.Null(await ButtonAsync(app, 0)); // nothing to switch on the new tab page

        Assert.False(await OpenAsync(app, server, 0, "a.localhost"));
        Assert.Contains("is on. Click to turn it off on a.localhost", await ButtonAsync(app, 0));

        // Off: the page reloads by itself and its ad request gets through; the malicious host never does.
        Assert.True(await ClickAsync(app, server, 0, "a.localhost"));
        Assert.Contains("is off on a.localhost", await ButtonAsync(app, 0));
        Assert.Equal(["a.localhost"], SavedSites(app, ArmchroInstance.ProfileA));

        // A page on the malicious list still gets the warning when opened from the switched-off site.
        server.Requests.Clear();
        await app.EvalAsync(0, 0, $"location.href = '{server.Url("malware.localhost", "/evil")}'; 'ok'");
        await app.WaitForPageAsync(0, 0, "https://app.armchro.internal/warning.html");
        Assert.Empty(server.RequestsTo("/evil"));
        Assert.Null(await ButtonAsync(app, 0)); // and cannot be switched off there

        // Only this site, and only this profile.
        Assert.False(await OpenAsync(app, server, 0, "b.localhost"));
        await app.CallAsync("open-window", new { profile = ArmchroInstance.ProfileB });
        await app.WaitForPageAsync(1, 0, "https://app.armchro.internal/newtab.html");
        Assert.False(await OpenAsync(app, server, 1, "a.localhost"));
        Assert.Empty(SavedSites(app, ArmchroInstance.ProfileB));

        // Still off after a restart.
        await app.ShutdownAsync();
        await StartWithRestoredTabAsync(app, server);
        Assert.True(await OpenAsync(app, server, 0, "a.localhost"));
        Assert.Contains("is off on a.localhost", await ButtonAsync(app, 0));

        // Back on.
        Assert.False(await ClickAsync(app, server, 0, "a.localhost"));
        Assert.Contains("is on.", await ButtonAsync(app, 0));
        Assert.Empty(SavedSites(app, ArmchroInstance.ProfileA));
    }

    private static async Task StartWithRestoredTabAsync(ArmchroInstance app, TestServer server)
    {
        await app.StartAndConnectAsync("--profile=" + ArmchroInstance.ProfileA); // the last used one is B
        await app.WaitForPageAsync(0, 0, server.Url("b.localhost", "/site.html")); // the tab open at the end, restored
    }

    [Fact]
    public async Task PrivateWindow_SwitchIsNotSavedAndDoesNotChangeNormalWindows()
    {
        await using var server = new TestServer();
        await using var app = Create(server);
        await StartAsync(app);
        async Task OpenPrivateAsync()
        {
            await app.CallAsync("open-window", new { profile = ArmchroInstance.ProfileA, @private = true });
            await app.WaitForPageAsync(1, 0, "https://app.armchro.internal/newtab.html");
        }

        await OpenPrivateAsync();
        Assert.False(await OpenAsync(app, server, 1, "a.localhost"));
        Assert.True(await ClickAsync(app, server, 1, "a.localhost"));
        Assert.Empty(SavedSites(app, ArmchroInstance.ProfileA));
        Assert.False(await OpenAsync(app, server, 0, "a.localhost"));

        // Turning blocking off in the normal window writes the settings file: still without the private window's site.
        Assert.False(await OpenAsync(app, server, 1, "secret.localhost"));
        Assert.True(await ClickAsync(app, server, 1, "secret.localhost"));
        Assert.True(await ClickAsync(app, server, 0, "a.localhost"));
        Assert.Equal(["a.localhost"], SavedSites(app, ArmchroInstance.ProfileA));
        Assert.DoesNotContain("secret.localhost", File.ReadAllText(Path.Combine(app.ProfileDir(ArmchroInstance.ProfileA), "settings.json")));

        // Forgotten with the last private window.
        await app.CallAsync("close-window", new { window = 1, force = true });
        await ArmchroInstance.WaitAsync(async () => (await app.StateAsync()).AsArray().Count == 1, "the private window closes");
        await OpenPrivateAsync();
        Assert.False(await OpenAsync(app, server, 1, "secret.localhost"));
    }

    [Fact]
    public async Task TypedTextIsNotLostToTheReload()
    {
        await using var server = new TestServer();
        await using var app = Create(server);
        await StartAsync(app);
        Assert.False(await OpenAsync(app, server, 0, "a.localhost"));
        await app.EvalAsync(0, 0, "document.getElementById('field').focus(); 'ok'");
        await app.CallAsync("cdp", new { window = 0, tab = 0, method = "Input.insertText", @params = new { text = "my draft" } });
        await ArmchroInstance.WaitAsync(async () => (await app.CallAsync("unsaved-work", new { window = 0, tab = 0 }))!.GetValue<string>() == "Present", "the typed text is noticed");

        server.Requests.Clear();
        await app.CallAsync("click-blocking-button", new { window = 0 });
        await ArmchroInstance.WaitAsync(async () => (await app.StateAsync())[0]!["infoBars"]!.AsArray().Any(t => t!.GetValue<string>().Contains("now off for a.localhost")), "the message with the Reload button");
        await Task.Delay(1500);

        Assert.Equal("my draft", (await app.EvalAsync(0, 0, "document.getElementById('field').value"))!.GetValue<string>());
        Assert.Empty(server.RequestsTo("/site.html"));
        Assert.Contains("is off on a.localhost", await ButtonAsync(app, 0));
    }
}
