using Armchro.Core.Privacy;
using Microsoft.AspNetCore.Http;
using Armchro.E2E.Infrastructure;
using Xunit.Abstractions;

namespace Armchro.E2E;

/// <summary>
/// Area 5/6: blocking must cover every place a page can send a request from: the page itself, same-site and
/// cross-site (out-of-process) iframes, dedicated and shared workers, and service workers.
/// </summary>
[Collection("Armchro")]
public sealed class AdBlockingTests(ITestOutputHelper output)
{
    private static void Routes(TestServer server)
    {
        var ad = server.Url("ads.localhost", "/ad.js");
        var ok = server.Url("ok.localhost", "/blank");
        server.Html("/host.html", $$"""
            <!doctype html><title>host</title>
            <img src="{{server.Url("ads.localhost", "/track.gif?from=main-image")}}">
            <iframe src="/inner.html?from=same-site-iframe"></iframe>
            <iframe src="{{server.Url("b.localhost", "/inner.html?from=cross-site-iframe")}}"></iframe>
            <script>
              new Worker('/worker.js');
              try { new SharedWorker('/shared.js'); } catch (e) {}
            </script>
            """);
        server.Handle("/inner.html", c =>
        {
            c.Response.ContentType = "text/html";
            var from = c.Request.Query["from"].ToString();
            return c.Response.WriteAsync($"<!doctype html><script src=\"{ad}?from={from}\"></script><script>fetch('{ok}?from={from}', {{mode:'no-cors'}})</script>");
        });
        server.Handle("/worker.js", c =>
        {
            c.Response.ContentType = "text/javascript";
            return c.Response.WriteAsync($"fetch('{ad}?from=dedicated-worker', {{mode:'no-cors'}}); fetch('{ok}?from=dedicated-worker', {{mode:'no-cors'}});");
        });
        server.Handle("/shared.js", c =>
        {
            c.Response.ContentType = "text/javascript";
            return c.Response.WriteAsync($"fetch('{ad}?from=shared-worker', {{mode:'no-cors'}}); fetch('{ok}?from=shared-worker', {{mode:'no-cors'}});");
        });
    }

    /// <summary>
    /// Restored tabs must not send a single request before the full filter lists are active, however long
    /// building them takes (simulated slow PC: 8 s).
    /// </summary>
    [Fact]
    public async Task RestoredTabsWaitForTheFullFilterLists()
    {
        await using var server = new TestServer();
        Routes(server);
        var host = server.Url("a.localhost", "/host.html");
        await using var app = ArmchroInstance.Create(seed =>
        {
            seed.AddList("e2e-ads", server.Url("lists.localhost", "/e2e.txt"), FilterCategory.Ads, "! e2e test list\n||ads.localhost^\n");
            seed.Sessions[ArmchroInstance.ProfileA] = new Armchro.Core.Sessions.SessionState
            {
                Windows =
                [
                    new Armchro.Core.Sessions.WindowSession
                    {
                        Tabs = [new() { Url = host, Title = "host" }, new() { Url = host + "?second", Title = "second" }],
                        ActiveIndex = 0,
                    },
                ],
            };
        });
        app.Environment["ARMCHRO_E2E_FILTER_BUILD_DELAY_MS"] = "8000";
        app.Start();
        await app.ConnectAsync();
        await app.WaitForPageAsync(0, 0, host, TimeSpan.FromSeconds(40));
        await ArmchroInstance.WaitAsync(() => Task.FromResult(server.Requests.Any(r => r.Host == "ok.localhost")), "the page's own requests run", TimeSpan.FromSeconds(20));
        await Task.Delay(1000);

        var leaked = server.Requests.Where(r => r.Host == "ads.localhost").Select(r => r.PathAndQuery).ToList();
        Assert.True(leaked.Count == 0, "Requests sent before the lists were active: " + string.Join(", ", leaked));
    }

    /// <summary>First run: no list has been downloaded yet. The download starts at once and the user is told.</summary>
    [Fact]
    public async Task FirstRunDownloadsTheListsImmediatelyAndSaysProtectionIsLimited()
    {
        await using var server = new TestServer();
        Routes(server);
        server.Handle("/e2e.txt", c =>
        {
            c.Response.ContentType = "text/plain";
            return c.Response.WriteAsync("! e2e test list\n" + string.Join("\n", Enumerable.Range(0, 50).Select(i => $"||ads{i}.localhost^")) + "\n||ads.localhost^\n");
        });
        await using var app = ArmchroInstance.Create(seed =>
            seed.AddList("e2e-ads", server.Url("lists.localhost", "/e2e.txt"), FilterCategory.Ads, cachedText: null)); // never downloaded
        var page = server.Url("a.localhost", "/page?t=first-run");
        var started = DateTime.Now;
        await app.StartAndConnectAsync(page);
        await ArmchroInstance.WaitAsync(() => Task.FromResult(server.RequestsTo("/e2e.txt").Any()), "the list download starts", TimeSpan.FromSeconds(10));
        Assert.True(server.RequestsTo("/e2e.txt").First().Time - started < TimeSpan.FromSeconds(10), "the first download should not wait for the 20 s timer");
        Assert.Contains(await app.EventsAsync(), e => e!["kind"]!.GetValue<string>() == "infobar" && e["text"]!.GetValue<string>().Contains("for the first time"));

        await ArmchroInstance.WaitAsync(async () => (await app.CallAsync("filters", new { window = 0 }))!["networkRules"]!.GetValue<int>() > 100, "the downloaded list is active");

        // The notice says protection is limited only while that is true: once the lists are active it is replaced by
        // a confirmation, which closes by itself (found in the clean-Windows test: the notice used to stay).
        await ArmchroInstance.WaitAsync(async () => !(await InfoBarsAsync(app)).Any(t => t.Contains("for the first time")), "the first-run notice closes", TimeSpan.FromSeconds(10));
        Assert.Contains(await InfoBarsAsync(app), t => t.Contains("downloaded and active"));
        await ArmchroInstance.WaitAsync(async () => (await InfoBarsAsync(app)).Count == 0, "the confirmation closes by itself", TimeSpan.FromSeconds(15));

        var host = server.Url("a.localhost", "/host.html");
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = host });
        await app.WaitForPageAsync(0, 0, host);
        await ArmchroInstance.WaitAsync(() => Task.FromResult(server.Requests.Any(r => r.Host == "ok.localhost")), "the page's requests run");
        await Task.Delay(1000);
        Assert.DoesNotContain(server.Requests, r => r.Host == "ads.localhost");
    }

    private static async Task<List<string>> InfoBarsAsync(ArmchroInstance app)
        => (await app.StateAsync())[0]!["infoBars"]!.AsArray().Select(t => t!.GetValue<string>()).ToList();

    /// <summary>
    /// First run without a working download: the notice must not keep saying "downloading". It is replaced by a
    /// warning naming what does not protect the user, which closes once a later attempt makes every list active.
    /// </summary>
    [Fact]
    public async Task FirstRunDownloadFailureIsReportedAndClearedByALaterDownload()
    {
        await using var server = new TestServer();
        Routes(server);
        var listText = "! e2e test list\n" + string.Join("\n", Enumerable.Range(0, 50).Select(i => $"||ads{i}.localhost^")) + "\n||ads.localhost^\n";
        server.Handle("/good.txt", c =>
        {
            c.Response.ContentType = "text/plain";
            return c.Response.WriteAsync(listText);
        });
        // "/late.txt" has no route yet: 404, as from a list server that is unreachable or down.
        await using var app = ArmchroInstance.Create(seed =>
        {
            seed.AddList("e2e-good", server.Url("lists.localhost", "/good.txt"), FilterCategory.Ads, cachedText: null);
            seed.AddList("e2e-late", server.Url("lists.localhost", "/late.txt"), FilterCategory.Malicious, cachedText: null);
        });
        await app.StartAndConnectAsync(server.Url("a.localhost", "/page?t=first-run-failure"));

        await ArmchroInstance.WaitAsync(async () => (await InfoBarsAsync(app)).Any(t => t.Contains("Not every list could be downloaded")), "the warning about the missing list", TimeSpan.FromSeconds(20));
        var bars = await InfoBarsAsync(app);
        Assert.DoesNotContain(bars, t => t.Contains("for the first time"));
        var warning = Assert.Single(bars, t => t.Contains("Not every list"));
        Assert.Contains("e2e-late", warning);
        Assert.DoesNotContain("e2e-good", warning);
        output.WriteLine(warning);

        // A later download (here from the Settings button; normally the hourly timer) closes the warning.
        server.Handle("/late.txt", c =>
        {
            c.Response.ContentType = "text/plain";
            return c.Response.WriteAsync(listText.Replace("ads", "malware"));
        });
        Assert.Equal(2, (await app.CallAsync("update-filters", new { window = 0, force = true }))!.GetValue<int>());
        await ArmchroInstance.WaitAsync(async () => !(await InfoBarsAsync(app)).Any(t => t.Contains("Not every list")), "the warning closes once every list is active", TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task FailedListUpdateKeepsBlockingWithTheLastGoodList()
    {
        await using var server = new TestServer();
        Routes(server);
        server.Html("/e2e.txt", "<!DOCTYPE html><html><body>Please sign in to the Wi-Fi network</body></html>"); // captive portal
        await using var app = ArmchroInstance.Create(seed =>
            seed.AddList("e2e-ads", server.Url("lists.localhost", "/e2e.txt"), FilterCategory.Ads, "! e2e test list\n||ads.localhost^\n"));
        var host = server.Url("a.localhost", "/host.html");
        await app.StartAndConnectAsync(host);
        await app.WaitForPageAsync(0, 0, host);

        Assert.Equal(0, (await app.CallAsync("update-filters", new { window = 0, force = true }))!.GetValue<int>());
        var list = (await app.CallAsync("filters", new { window = 0 }))!["lists"]!.AsArray().First(l => l!["id"]!.GetValue<string>() == "e2e-ads")!;
        Assert.Contains("web page", list["lastError"]!.GetValue<string>());
        Assert.Contains("||ads.localhost^", File.ReadAllText(Path.Combine(app.DataDir, "FilterLists", "e2e-ads.txt")));

        server.Requests.Clear();
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = host + "?after-update" });
        await app.WaitForPageAsync(0, 0, host + "?after-update");
        await ArmchroInstance.WaitAsync(() => Task.FromResult(server.Requests.Any(r => r.Host == "ok.localhost")), "the page's requests run");
        await Task.Delay(1000);
        Assert.DoesNotContain(server.Requests, r => r.Host == "ads.localhost");
    }

    [Fact]
    public async Task RequestsFromFramesWorkersAndServiceWorkersAreFiltered()
    {
        await using var server = new TestServer();
        Routes(server);
        await using var app = ArmchroInstance.Create(seed =>
            seed.AddList("e2e-ads", server.Url("lists.localhost", "/e2e.txt"), FilterCategory.Ads, "! e2e test list\n||ads.localhost^\n"));
        var host = server.Url("a.localhost", "/host.html");
        await app.StartAndConnectAsync(host);
        await app.WaitForPageAsync(0, 0, host);

        // Service worker: it fetches on the page's behalf (request source "service worker").
        await app.EvalAsync(0, 0, "navigator.serviceWorker.register('/sw.js').then(() => navigator.serviceWorker.ready).then(() => 'ok')");
        await ArmchroInstance.WaitAsync(async () => (await app.EvalAsync(0, 0, "!!navigator.serviceWorker.controller"))!.GetValue<bool>(), "the service worker controls the page");
        var adUrl = Uri.EscapeDataString(server.Url("ads.localhost", "/ad.js?from=service-worker"));
        var okUrl = Uri.EscapeDataString(server.Url("ok.localhost", "/blank?from=service-worker"));
        await app.EvalAsync(0, 0, $"Promise.allSettled([fetch('/sw-proxy?u={adUrl}'), fetch('/sw-proxy?u={okUrl}')]).then(() => 'done')");

        // Every source made its harmless request (so the test can see it), and none reached the ad host.
        var sources = new[] { "same-site-iframe", "cross-site-iframe", "dedicated-worker", "shared-worker", "service-worker" };
        await ArmchroInstance.WaitAsync(() => Task.FromResult(sources.All(s => server.Requests.Any(r => r.Host == "ok.localhost" && r.PathAndQuery.Contains("from=" + s)))),
            "every request source ran", TimeSpan.FromSeconds(20));
        await Task.Delay(1000);

        var leaked = server.Requests.Where(r => r.Host == "ads.localhost").Select(r => r.PathAndQuery).ToList();
        foreach (var r in leaked)
        {
            output.WriteLine("reached the ad server: " + r);
        }

        Assert.True(leaked.Count == 0, "Requests that bypassed the blocker: " + string.Join(", ", leaked));
    }
}
