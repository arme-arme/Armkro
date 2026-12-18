using System.Text.Json.Nodes;
using Armchro.E2E.Infrastructure;
using Xunit.Abstractions;

namespace Armchro.E2E;

/// <summary>
/// 0.3.0 release readiness, area 4: every control of the browser window (toolbar, tab strip, pop-ups, download
/// rows and their buttons, warning bars) has a name a screen reader can say, can be reached with the keyboard,
/// and shows where the keyboard focus is. Names are read through WPF's UI Automation peers, i.e. exactly what
/// Narrator or NVDA receive.
/// </summary>
[Collection("Armchro")]
public sealed class AccessibilityTests(ITestOutputHelper output)
{
    private static readonly string[] CaptionButtons = ["MinimizeButton", "MaximizeButton", "CloseButton"];

    private static string? Problem(JsonNode entry)
    {
        var name = entry["name"]?.GetValue<string>();
        var type = entry["type"]!.GetValue<string>();
        var xname = entry["xname"]?.GetValue<string>() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            return "no name";
        }

        if (name.Any(c => c is >= (char)0xE000 and <= (char)0xF8FF))
        {
            return "name is an icon glyph";
        }

        if (name.StartsWith("Armchro.", StringComparison.Ordinal) || name.StartsWith("System.", StringComparison.Ordinal))
        {
            return "name is a type name";
        }

        if (type == "Item")
        {
            return null; // list items (tabs): only the name matters; tabs are switched with Ctrl+Tab / Ctrl+1..8
        }

        var isCaption = type == "Button" && CaptionButtons.Contains(xname) && entry["where"]!.GetValue<string>() == "window" && !entry["tabStop"]!.GetValue<bool>();
        if (!isCaption && type != "MenuItem" && !entry["tabStop"]!.GetValue<bool>())
        {
            return "not reachable with the keyboard";
        }

        if (!isCaption && type != "MenuItem" && !entry["focusRing"]!.GetValue<bool>())
        {
            return "no visible keyboard focus";
        }

        return null;
    }

    [Fact]
    public async Task EveryControl_HasAName_IsReachableByKeyboard_AndShowsFocus()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create();
        var page = server.Url("a.localhost", "/page?t=a11y");
        await app.StartAndConnectAsync(page);
        await app.WaitForPageAsync(0, 0, page);
        await app.CallAsync("new-tab", new { window = 0, url = page + "&second", activate = false });

        // Download rows: one finished file and one program held by SmartScreen (warning text, Review and Cancel).
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = server.Url("a.localhost", $"/download?body={Guid.NewGuid():N}&cd=" + Uri.EscapeDataString("attachment; filename=\"notes.txt\"")) });
        await ArmchroInstance.WaitAsync(async () => (await app.CallAsync("downloads"))!.AsArray().Any(d => d!["state"]!.GetValue<string>() == "Completed"), "the text file is downloaded");
        var program = $"unknown-{Guid.NewGuid():N}"[..20] + ".exe";
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = server.Url("a.localhost", $"/download?body={Guid.NewGuid():N}&cd=" + Uri.EscapeDataString($"attachment; filename=\"{program}\"")) });
        await ArmchroInstance.WaitAsync(async () => (await app.CallAsync("downloads"))!.AsArray().Any(d => d!["held"]!.GetValue<bool>()), "SmartScreen holds the program", TimeSpan.FromSeconds(30));
        if ((await app.CallAsync("engine-download-dialog-open", new { window = 0, tab = 0 }))!.GetValue<bool>())
        {
            await app.CallAsync("close-engine-download-dialog", new { window = 0, tab = 0 });
        }

        await app.CallAsync("show-infobar", new { window = 0, text = "This site tried to download a dangerous file.", action = "Details" });

        var audit = (await app.CallAsync("a11y-audit", new { window = 0, invoke = new[] { "DownloadsButton", "ShieldButton", "SiteInfoButton", "ProfileButton" } }))!.AsArray();
        var problems = new List<string>();
        foreach (var entry in audit)
        {
            var line = $"{entry!["where"]} {entry["type"]} {entry["xname"]} \"{entry["name"]}\" tab={entry["tabStop"]} ring={entry["focusRing"]}";
            output.WriteLine(line);
            if (Problem(entry) is { } problem)
            {
                problems.Add(problem + ": " + line);
            }
        }

        Assert.True(audit.Count > 40, "the audit saw too few controls: " + audit.Count);
        Assert.Contains(audit, e => e!["where"]!.GetValue<string>() == "DownloadsButton" && e["type"]!.GetValue<string>() == "ListBoxItem"
                                    && e["name"]!.GetValue<string>().Contains(program) && e["name"]!.GetValue<string>().Contains("Warning"));
        Assert.Contains(audit, e => e!["name"]?.GetValue<string>() == "Review download");
        Assert.Contains(audit, e => e!["name"]?.GetValue<string>() == "Dismiss");
        Assert.Contains(audit, e => e!["name"]?.GetValue<string>().StartsWith("Close tab: ") == true);
        Assert.Contains(audit, e => e!["where"]!.GetValue<string>() == "list:TabStrip" && e["name"]!.GetValue<string>().Contains("(current tab)"));
        Assert.Equal(2, audit.Count(e => e!["where"]!.GetValue<string>() == "list:TabStrip"));
        Assert.True(problems.Count == 0, "Accessibility problems:\n" + string.Join("\n", problems));
    }

    [Fact]
    public async Task TheToolbar_CanBeUsedWithTabAndShiftTab()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create();
        var page = server.Url("a.localhost", "/page?t=keyboard");
        await app.StartAndConnectAsync(page);
        await app.WaitForPageAsync(0, 0, page);

        // Tab goes from the address bar through the buttons after it into the page; Shift+Tab through the ones before it.
        var reached = new List<string>();
        foreach (var backwards in new[] { false, true })
        {
            var visited = (await app.CallAsync("tab-order", new { window = 0, backwards, steps = 40 }))!.AsArray();
            output.WriteLine((backwards ? "Shift+Tab: " : "Tab: ") + string.Join(" → ",
                visited.Select(v => v is null ? "(focus inside the page)" : $"{v["type"]} \"{v["name"]}\"")));
            Assert.All(visited.Where(v => v != null && v["type"]!.GetValue<string>() != "WebView2"), v =>
            {
                Assert.False(string.IsNullOrWhiteSpace(v!["name"]?.GetValue<string>()), "focused control without a name: " + v.ToJsonString());
                Assert.True(v["focusRing"]!.GetValue<bool>(), "focused control without a visible focus ring: " + v.ToJsonString());
            });
            reached.AddRange(visited.Select(v => v?["name"]?.GetValue<string>() ?? string.Empty));
        }

        foreach (var expected in new[] { "Reload (F5)", "Home (Alt+Home)", "Privacy protection for this site", "Downloads (Ctrl+J)", "Menu (Alt+F)", "New tab (Ctrl+T)" })
        {
            Assert.Contains(expected, reached);
        }
    }
}
