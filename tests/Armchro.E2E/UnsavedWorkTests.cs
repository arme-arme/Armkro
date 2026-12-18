using Armchro.E2E.Infrastructure;
using Xunit.Abstractions;

namespace Armchro.E2E;

/// <summary>
/// Area 3/9: text a user typed must never be discarded silently, whether a tab is closed, its window is
/// closed, it is unloaded from the menu, or Armchro unloads it automatically (timer or memory pressure).
/// Typing is simulated as trusted user input through the engine's DevTools input commands.
/// </summary>
[Collection("Armchro")]
public sealed class UnsavedWorkTests(ITestOutputHelper output)
{
    private static void Pages(TestServer server)
    {
        server.Html("/form.html", "<!doctype html><title>form</title><textarea id=t style='width:400px;height:200px'></textarea><input id=name value=''>");
        server.Html("/editor.html", "<!doctype html><title>editor</title><div id=e contenteditable=true style='width:400px;height:200px;border:1px solid'></div>");
        server.Html("/clean.html", "<!doctype html><title>clean</title><input id=search value='preset'><p>nothing typed here</p>");
        server.Html("/inner-form.html", "<!doctype html><textarea id=t style='position:absolute;left:0;top:0;width:300px;height:150px'></textarea>");
        server.Html("/frame-host.html", "<!doctype html><title>frame</title><style>body{margin:0}</style>"
            + $"<iframe id=f style='position:absolute;left:0;top:0;width:320px;height:170px;border:0' src='http://b.localhost:{server.Port}/inner-form.html'></iframe>");
    }

    private static async Task TypeAsync(ArmchroInstance app, int tab, string focusScript, string text)
    {
        await app.EvalAsync(0, tab, focusScript + "; 'ok'", userGesture: true);
        await app.CallAsync("cdp", new { window = 0, tab, method = "Input.insertText", @params = new { text } });
    }

    private static async Task ClickAsync(ArmchroInstance app, int tab, int x, int y)
    {
        foreach (var type in new[] { "mousePressed", "mouseReleased" })
        {
            await app.CallAsync("cdp", new { window = 0, tab, method = "Input.dispatchMouseEvent", @params = new { type, x, y, button = "left", clickCount = 1 } });
        }
    }

    private async Task<ArmchroInstance> StartWithTabsAsync(TestServer server, params string[] paths)
    {
        var app = ArmchroInstance.Create(seed =>
        {
            foreach (var s in seed.ProfileSettings.Values)
            {
                s.Performance.SleepAfterMinutes = 15;
                s.Performance.UnloadAfterMinutes = 120;
            }
        });
        var urls = paths.Select(p => server.Url("a.localhost", p)).ToArray();
        await app.StartAndConnectAsync(urls[0]);
        await app.WaitForPageAsync(0, 0, urls[0]);
        for (var i = 1; i < urls.Length; i++)
        {
            await app.CallAsync("new-tab", new { window = 0, url = urls[i], activate = true });
            await app.WaitForPageAsync(0, i, urls[i]);
        }

        return app;
    }

    [Fact]
    public async Task ClosingATabWithTypedTextAsksFirst()
    {
        await using var server = new TestServer();
        Pages(server);
        await using var app = await StartWithTabsAsync(server, "/clean.html", "/form.html");
        await TypeAsync(app, 1, "document.getElementById('t').focus()", "My half-written letter");
        Assert.Equal("My half-written letter", (await app.EvalAsync(0, 1, "document.getElementById('t').value"))!.GetValue<string>());

        await app.CallAsync("set-overrides", new { dialogAnswer = false }); // the user chooses "Stay"
        await app.CallAsync("close-tab", new { window = 0, tab = 1 });
        var state = await app.StateAsync();
        Assert.Equal(2, state[0]!["tabs"]!.AsArray().Count);
        Assert.Contains(await app.EventsAsync(), e => e!["kind"]!.GetValue<string>() == "dialog" && e["text"]!.GetValue<string>().Contains("form"));
        Assert.Equal("My half-written letter", (await app.EvalAsync(0, 1, "document.getElementById('t').value"))!.GetValue<string>());

        // A tab without typed text closes without a question.
        await app.EventsAsync(clear: true);
        await app.CallAsync("close-tab", new { window = 0, tab = 0 });
        Assert.Single((await app.StateAsync())[0]!["tabs"]!.AsArray());
        Assert.DoesNotContain(await app.EventsAsync(), e => e!["kind"]!.GetValue<string>() == "dialog");
    }

    [Fact]
    public async Task UnloadingFromTheMenuAsksFirst_AutomaticUnloadingNeverTouchesTypedText()
    {
        await using var server = new TestServer();
        Pages(server);
        await using var app = await StartWithTabsAsync(server, "/form.html", "/editor.html", "/frame-host.html", "/clean.html", "/clean.html?active");
        await TypeAsync(app, 0, "document.getElementById('t').focus()", "draft in a textarea");
        await TypeAsync(app, 1, "document.getElementById('e').focus()", "draft in a rich-text editor");
        await app.CallAsync("activate-tab", new { window = 0, tab = 2 });
        await ClickAsync(app, 2, 40, 40); // into the cross-site iframe's textarea
        await app.CallAsync("cdp", new { window = 0, tab = 2, method = "Input.insertText", @params = new { text = "draft in a cross-site frame" } });
        await app.CallAsync("activate-tab", new { window = 0, tab = 4 });

        // Menu "Unload": the user is asked; choosing "Cancel" keeps the page and its text.
        await app.CallAsync("set-overrides", new { dialogAnswer = false });
        Assert.False((await app.CallAsync("unload-tab", new { window = 0, tab = 0 }))!.GetValue<bool>());
        Assert.True((await app.TabAsync(0, 0))["hasWebView"]!.GetValue<bool>());

        // 20 minutes later the background tabs go to sleep (the typed-text check is taken just before)...
        await app.CallAsync("set-overrides", new { clockOffsetMinutes = 20 });
        await app.CallAsync("run-policy", new { window = 0 });
        var slept = (await app.StateAsync())[0]!["tabs"]!.AsArray();
        Assert.Equal("Sleeping", slept[0]!["lifecycle"]!.GetValue<string>());
        Assert.Equal("Present", (await app.CallAsync("unsaved-work", new { window = 0, tab = 0 }))!.GetValue<string>());

        // ...and two hours later the unload timer runs: only the tab without typed text is unloaded.
        await app.CallAsync("set-overrides", new { clockOffsetMinutes = 180 });
        await app.CallAsync("run-policy", new { window = 0 });
        await app.CallAsync("run-policy", new { window = 0 });
        var tabs = (await app.StateAsync())[0]!["tabs"]!.AsArray();
        foreach (var t in tabs)
        {
            output.WriteLine($"{t!["title"]}: {t["lifecycle"]} webview={t["hasWebView"]}");
        }

        Assert.True(tabs[0]!["hasWebView"]!.GetValue<bool>(), "textarea draft was unloaded");
        Assert.True(tabs[1]!["hasWebView"]!.GetValue<bool>(), "rich-text draft was unloaded");
        Assert.True(tabs[2]!["hasWebView"]!.GetValue<bool>(), "cross-site frame draft was unloaded");
        Assert.False(tabs[3]!["hasWebView"]!.GetValue<bool>(), "the tab without typed text should have been unloaded");

        // Windows runs out of memory: still nothing typed is thrown away.
        await app.CallAsync("set-overrides", new { memoryLoad = 97 });
        for (var i = 0; i < 4; i++)
        {
            await app.CallAsync("run-policy", new { window = 0 });
        }

        tabs = (await app.StateAsync())[0]!["tabs"]!.AsArray();
        Assert.True(tabs[0]!["hasWebView"]!.GetValue<bool>() && tabs[1]!["hasWebView"]!.GetValue<bool>() && tabs[2]!["hasWebView"]!.GetValue<bool>());
        Assert.Equal("draft in a textarea", (await app.EvalAsync(0, 0, "document.getElementById('t').value"))!.GetValue<string>());
        await app.CallAsync("set-overrides", new { memoryLoad = (int?)null, clockOffsetMinutes = 0 });
    }

    [Fact]
    public async Task ClosingTheWindowWithTypedTextAsksFirst()
    {
        await using var server = new TestServer();
        Pages(server);
        await using var app = await StartWithTabsAsync(server, "/form.html", "/clean.html");
        await TypeAsync(app, 0, "document.getElementById('name').focus()", "Jane");
        await app.CallAsync("set-overrides", new { dialogAnswer = false });
        await app.CallAsync("close-window", new { window = 0 });
        await Task.Delay(2000);
        Assert.Single((await app.StateAsync()).AsArray());
        Assert.False(app.Process!.HasExited);
        Assert.Contains(await app.EventsAsync(), e => e!["kind"]!.GetValue<string>() == "dialog");
    }
}
