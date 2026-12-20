using System.Text.Json.Nodes;
using Armchro.Core.Sessions;
using Armchro.Core.Settings;
using Armchro.E2E.Infrastructure;

namespace Armchro.E2E;

/// <summary>Tab groups and the vertical tab list, read from what the tab strip really shows.</summary>
[Collection("Armchro")]
public sealed class TabGroupTests
{
    private const string A = ArmchroInstance.ProfileA;

    private static WindowSession Session(TestServer server, params string[] names) => new()
    {
        Tabs = names.Select(n => new TabSession { Url = server.Url("a.localhost", "/page?t=" + n), Title = n }).ToList(),
    };

    private static Task GroupAsync(ArmchroInstance app, string op, int tab = 0, string? group = null, string? name = null, int target = 0, int delta = 0)
        => app.CallAsync("group", new { window = 0, op, tab, group, name, target, delta });

    /// <summary>The strip in short: tabs by the name in their address, "[School]" for a group label, "*" for the active tab.</summary>
    private static async Task<string> StripAsync(ArmchroInstance app)
    {
        var strip = (await app.CallAsync("strip", new { window = 0 }))!;
        var tabs = await TabsAsync(app);
        var visible = strip["items"]!.AsArray();
        var labels = visible.Where(i => i!["kind"]!.GetValue<string>() == "group").Select(i => i!["text"]!.GetValue<string>().Split('|')[0]).ToList();

        // Tabs are matched by order: the strip shows all tabs except those of folded groups, in the order of the tab list.
        var folded = labels.Where(l => l.EndsWith(')')).Select(l => l[..l.LastIndexOf(" (", StringComparison.Ordinal)]).ToHashSet();
        var shown = new Queue<JsonNode>(tabs.Where(t => t["group"] is null || !folded.Contains(t["group"]!.GetValue<string>())));
        return string.Join(" ", visible.Select(i =>
        {
            if (i!["kind"]!.GetValue<string>() == "group")
            {
                return "[" + i["text"]!.GetValue<string>().Split('|')[0] + "]";
            }

            var tab = shown.Dequeue();
            Assert.Equal(tab["group"] is not null, i["line"] is not null); // tabs of a group carry its coloured line
            return Name(tab) + (tab["active"]!.GetValue<bool>() ? "*" : string.Empty);
        }));
    }

    /// <summary>Pictures for looking at by hand: set ARMCHRO_E2E_SHOTS to a folder.</summary>
    private static async Task ShotAsync(ArmchroInstance app, string name)
    {
        if (System.Environment.GetEnvironmentVariable("ARMCHRO_E2E_SHOTS") is { Length: > 0 } folder)
        {
            await Task.Delay(800);
            app.Screenshot(Path.Combine(folder, name + ".png"));
        }
    }

    private static string Name(JsonNode tab)
    {
        var url = tab["url"]!.GetValue<string>();
        url = url.Length > 0 ? url : tab["pendingUrl"]?.GetValue<string>() ?? string.Empty;
        return url.Contains("?t=", StringComparison.Ordinal) ? url[(url.IndexOf("?t=", StringComparison.Ordinal) + 3)..] : "new";
    }

    private static async Task<List<JsonNode>> TabsAsync(ArmchroInstance app) => (await app.StateAsync())[0]!["tabs"]!.AsArray().Select(t => t!).ToList();

    [Fact]
    public async Task Groups_AreMade_Folded_Moved_AndComeBackAfterARestart()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create(seed => seed.Sessions[A] = new SessionState { Windows = [Session(server, "a", "b", "c", "d", "e")] });
        await app.StartAndConnectAsync();
        Assert.Equal("a* b c d e", await StripAsync(app));

        // b and d form "School" (d joins b), e gets its own group.
        await GroupAsync(app, "new", tab: 1, name: "School");
        await GroupAsync(app, "add", tab: 3, group: "School");
        await GroupAsync(app, "new", tab: 4, name: "Gaming");
        Assert.Equal("a* [School] b d c [Gaming] e", await StripAsync(app));
        await ShotAsync(app, "groups-top");

        // Folding hides the tabs, keeps them, and Ctrl+Tab skips them.
        await GroupAsync(app, "click", group: "School");
        Assert.Equal("a* [School (2)] c [Gaming] e", await StripAsync(app));
        await ShotAsync(app, "groups-folded");
        Assert.Equal(5, (await TabsAsync(app)).Count);
        await GroupAsync(app, "cycle", delta: 1);
        Assert.Equal("a [School (2)] c* [Gaming] e", await StripAsync(app));

        // Folding the group of the page on screen shows another tab first.
        await app.CallAsync("activate-tab", new { window = 0, tab = 4 });
        await GroupAsync(app, "click", group: "Gaming");
        Assert.Equal("a [School (2)] c* [Gaming (1)]", await StripAsync(app));

        // Opening a hidden tab unfolds its group.
        await app.CallAsync("activate-tab", new { window = 0, tab = 1 });
        Assert.Equal("a [School] b* d c [Gaming (1)]", await StripAsync(app));

        // Drag and drop: onto a tab of a group joins it, onto a tab outside leaves it; a group moves as a whole.
        await GroupAsync(app, "drop-tab", tab: 0, target: 2);
        Assert.Equal("[School] b* d a c [Gaming (1)]", await StripAsync(app));
        await GroupAsync(app, "drop-tab", tab: 2, target: 3);
        Assert.Equal("[School] b* d c a [Gaming (1)]", await StripAsync(app));
        await GroupAsync(app, "drop-group", group: "Gaming", target: 1);
        Assert.Equal("[Gaming (1)] [School] b* d c a", await StripAsync(app));

        // Ctrl+Shift+Page Down walks through the group and out of it.
        await GroupAsync(app, "move", delta: 1);
        Assert.Equal("[Gaming (1)] [School] d b* c a", await StripAsync(app));
        await GroupAsync(app, "move", delta: 1);
        Assert.Equal("[Gaming (1)] [School] d b* c a", await StripAsync(app));
        Assert.Null((await TabsAsync(app)).Single(t => Name(t) == "b")["group"]);
        await GroupAsync(app, "move", delta: -1);
        Assert.Equal("School", (await TabsAsync(app)).Single(t => Name(t) == "b")["group"]!.GetValue<string>());

        // Restart: names, colours, folding and membership are back.
        var before = await StripAsync(app);
        var line = (await app.CallAsync("strip", new { window = 0 }))!["items"]!.AsArray().First(i => i!["line"] is not null)!["line"]!.GetValue<string>();
        await app.ShutdownAsync();
        await app.StartAndConnectAsync();
        Assert.Equal(before, await StripAsync(app));
        Assert.Equal(line, (await app.CallAsync("strip", new { window = 0 }))!["items"]!.AsArray().First(i => i!["line"] is not null)!["line"]!.GetValue<string>());
    }

    [Fact]
    public async Task NewAndReopenedTabs_JoinTheRightGroup_AndEmptyGroupsDisappear()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create(seed => seed.Sessions[A] = new SessionState { Windows = [Session(server, "a", "b", "c")] });
        await app.StartAndConnectAsync();
        await GroupAsync(app, "new", tab: 0, name: "One");
        await app.WaitForPageAsync(0, 0, server.Url("a.localhost", "/page?t=a"));

        // A link opened in a new tab stays in the group of the page it was on; Ctrl+T does not join one.
        await app.EvalAsync(0, 0, $"void window.open('{server.Url("a.localhost", "/page?t=link")}')", userGesture: true);
        await app.WaitForPageAsync(0, 1, server.Url("a.localhost", "/page?t=link"));
        Assert.Equal("[One] a link* b c", await StripAsync(app));
        await GroupAsync(app, "new-tab", group: "One");
        Assert.Equal("[One] a link new* b c", await StripAsync(app));
        await app.CallAsync("new-tab", new { window = 0, url = server.Url("a.localhost", "/page?t=last") });
        await app.WaitForPageAsync(0, 5, server.Url("a.localhost", "/page?t=last"));
        Assert.Equal("[One] a link new b c last*", await StripAsync(app));

        // Closing and reopening a tab puts it back into its group.
        await app.CallAsync("close-tab", new { window = 0, tab = 1 });
        Assert.Equal("[One] a new b c last*", await StripAsync(app));
        await GroupAsync(app, "reopen");
        await app.WaitForPageAsync(0, 2, server.Url("a.localhost", "/page?t=link"));
        Assert.Equal("[One] a new link* b c last", await StripAsync(app));

        // Taking tabs out one by one ends the group; ungrouping ends it at once.
        await GroupAsync(app, "remove", tab: 0);
        Assert.Equal("[One] new link* a b c last", await StripAsync(app));
        await GroupAsync(app, "ungroup", group: "One");
        Assert.Equal("new link* a b c last", await StripAsync(app));

        // Folding the only group when every tab is in it opens a new tab instead of an empty window.
        await GroupAsync(app, "new", tab: 0, name: "All");
        for (var i = 1; i < 6; i++)
        {
            await GroupAsync(app, "add", tab: i, group: "All");
        }

        await GroupAsync(app, "click", group: "All");
        Assert.Equal("[All (6)] new*", await StripAsync(app));
        var log = app.ReadLog();
        Assert.DoesNotContain("[ERROR]", log);
    }

    [Fact]
    public async Task VerticalTabs_ShowTitlesOrIcons_AndGroups()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create(seed => seed.Sessions[A] = new SessionState { Windows = [Session(server, "a", "b", "c")] });
        await app.StartAndConnectAsync();
        await GroupAsync(app, "new", tab: 1, name: "School");
        await app.CallAsync("vertical-tabs", new { window = 0 });
        var strip = (await app.CallAsync("strip", new { window = 0 }))!;
        Assert.Equal("VerticalTabStrip", strip["strip"]!.GetValue<string>());
        Assert.Equal(240, strip["panelWidth"]!.GetValue<double>());
        await ShotAsync(app, "vertical");
        Assert.Equal("a* [School] b c", await StripAsync(app));
        Assert.All(strip["items"]!.AsArray(), i => Assert.NotEqual(string.Empty, i!["text"]!.GetValue<string>()));

        // Every control of the vertical list has a name and is reachable, also with a group in it.
        var audit = (await app.CallAsync("a11y-audit", new { window = 0, invoke = Array.Empty<string>() }))!.AsArray();
        Assert.Contains(audit, e => e!["name"]?.GetValue<string>().StartsWith("Tab group School, 1 tab", StringComparison.Ordinal) == true && e["type"]!.GetValue<string>() == "Button"
                                    && e["tabStop"]!.GetValue<bool>() && e["focusRing"]!.GetValue<bool>());
        Assert.Contains(audit, e => e!["xname"]?.GetValue<string>() == "VerticalTabsToggle" && e["name"]!.GetValue<string>() == "Shrink the tab list to icons");

        // Icons only: narrow, no titles, the group by its first letter.
        await app.CallAsync("vertical-tabs", new { window = 0, compact = true });
        strip = (await app.CallAsync("strip", new { window = 0 }))!;
        Assert.Equal(48, strip["panelWidth"]!.GetValue<double>());
        Assert.Equal(",S,,", string.Join(",", strip["items"]!.AsArray().Select(i => i!["text"]!.GetValue<string>())));

        await ShotAsync(app, "vertical-icons");
        await app.CallAsync("open-settings", new { window = 0, section = "about" });
        await ShotAsync(app, "behind-settings");

        // It survives a restart, and going back to tabs on top works.
        await app.ShutdownAsync();
        await app.StartAndConnectAsync();
        strip = (await app.CallAsync("strip", new { window = 0 }))!;
        Assert.Equal("VerticalTabStrip", strip["strip"]!.GetValue<string>());
        Assert.Equal(48, strip["panelWidth"]!.GetValue<double>());
        await app.CallAsync("vertical-tabs", new { window = 0 });
        Assert.Equal("a* [School] b c", await StripAsync(app));
        Assert.DoesNotContain("[ERROR]", app.ReadLog());
    }
}
