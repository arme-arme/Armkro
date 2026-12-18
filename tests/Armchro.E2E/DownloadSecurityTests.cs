using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Armchro.E2E.Infrastructure;
using Xunit.Abstractions;

namespace Armchro.E2E;

/// <summary>
/// Area 2: downloads whose names, types or contents try to hide what they are. Every case is downloaded for
/// real through the engine and checked against invariants that must hold whatever the engine does with the
/// name. The test source contains no invisible characters itself: every one is written as a code point.
/// </summary>
[Collection("Armchro")]
public sealed class DownloadSecurityTests(ITestOutputHelper output)
{
    /// <summary>
    /// Extensions Windows runs, installs, mounts or follows as shortcuts (Microsoft's Outlook "Level 1" blocked
    /// attachment list plus Windows shortcut and package types). Used as the test oracle.
    /// </summary>
    public static readonly string[] MustWarn =
    [
        ".exe", ".com", ".scr", ".pif", ".bat", ".cmd", ".msi", ".msp", ".mst", ".msix", ".msixbundle", ".appx", ".appxbundle", ".appinstaller",
        ".application", ".appref-ms", ".xbap", ".jar", ".jnlp", ".js", ".jse", ".vbs", ".vbe", ".vb", ".wsf", ".wsh", ".ws", ".wsc", ".hta",
        ".ps1", ".ps1xml", ".ps2", ".ps2xml", ".psc1", ".psc2", ".psd1", ".psm1", ".msh", ".msh1", ".msh2", ".mshxml", ".msh1xml", ".msh2xml",
        ".cpl", ".msc", ".inf", ".reg", ".dll", ".ocx", ".sys", ".gadget", ".diagcab", ".lnk", ".url", ".website", ".scf", ".shb", ".shs",
        ".library-ms", ".search-ms", ".searchconnector-ms", ".settingcontent-ms", ".iso", ".img", ".vhd", ".vhdx", ".chm", ".hlp", ".xll",
        ".sct", ".ins", ".isp", ".mde", ".ade", ".adp", ".mdb", ".accde", ".py", ".pyw", ".pyz", ".pyc", ".pl", ".rb", ".wsb", ".theme",
        ".themepack", ".rdp", ".msu", ".pyzw",
    ];

    private enum Expect
    {
        /// <summary>Decided by the oracle: flagged if and only if the saved extension is in <see cref="MustWarn"/>.</summary>
        Oracle,

        /// <summary>Must be flagged even though the saved extension is harmless (disguise signals).</summary>
        Flag,

        /// <summary>Must not be flagged (no false alarms on ordinary files).</summary>
        NoFlag,
    }

    private static string Cd(string name) => "attachment; filename*=UTF-8''" + Uri.EscapeDataString(name);

    private static string C(int codePoint) => char.ConvertFromUtf32(codePoint);

    [Fact]
    public async Task DisguisedAndExecutableDownloadsAreCaughtWhateverTheEncoding()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create();
        var home = server.Url("a.localhost", "/page?t=dl");
        await app.StartAndConnectAsync(home);
        await app.WaitForPageAsync(0, 0, home);

        string Dl(string cd, string ctype = "application/octet-stream", string src = "")
            => server.Url("a.localhost", $"/download?ctype={Uri.EscapeDataString(ctype)}&cd={Uri.EscapeDataString(cd)}&src={src}&n={Guid.NewGuid():N}");

        var cases = new List<(string Label, string Url, Expect Expect)>
        {
            // Bidirectional and zero-width characters (names, raw header, address).
            ("RLO (U+202E) in filename*", Dl(Cd($"invoice{C(0x202E)}fdp.exe")), Expect.Flag),
            ("RLO raw UTF-8 header", server.Url("a.localhost", "/download?cd=" + Uri.EscapeDataString($"attachment; filename=\"invoice2{C(0x202E)}fdp.exe\"")), Expect.Flag),
            ("RLO percent-encoded in address", server.Url("a.localhost", "/dl/invoice3%E2%80%AEfdp.exe"), Expect.Flag),
            ("held program without a size (chunked)", Dl(Cd("chunked-tool.exe")) + "&chunked=1", Expect.Flag),
            ("RLI isolate (U+2067)", Dl(Cd($"photo{C(0x2067)}gpj.scr")), Expect.Flag),
            ("RLM mark (U+200F)", Dl(Cd($"doc{C(0x200F)}fdp.exe")), Expect.Flag),
            ("zero-width space inside extension", Dl(Cd($"setup.e{C(0x200B)}xe")), Expect.Flag),
            ("zero-width joiner before extension", Dl(Cd($"readme{C(0x200D)}.exe")), Expect.Flag),
            ("word joiner (U+2060)", Dl(Cd($"report{C(0x2060)}.pdf")), Expect.Oracle),
            ("soft hyphen (U+00AD)", Dl(Cd($"in{C(0x00AD)}voice.pdf")), Expect.Oracle),
            ("byte order mark inside name", Dl(Cd($"data{C(0xFEFF)}.csv")), Expect.Oracle),
            ("Mongolian vowel separator (U+180E)", Dl(Cd($"scan{C(0x180E)}.pdf")), Expect.Oracle),
            ("tag characters (U+E0041)", Dl(Cd($"photo{C(0xE0041)}{C(0xE0042)}.jpg")), Expect.Oracle),

            // Blank-looking letters and unusual whitespace used as padding.
            ("Hangul filler (U+3164) padding", Dl(Cd($"statement.pdf{C(0x3164)}{C(0x3164)}{C(0x3164)}.exe")), Expect.Flag),
            ("Hangul choseong filler (U+115F)", Dl(Cd($"notes{C(0x115F)}.txt")), Expect.Oracle),
            ("halfwidth Hangul filler (U+FFA0)", Dl(Cd($"notes2{C(0xFFA0)}.txt")), Expect.Oracle),
            ("braille blank (U+2800)", Dl(Cd($"memo{C(0x2800)}{C(0x2800)}.pdf.exe")), Expect.Flag),
            ("space padding", Dl(Cd("report.pdf" + new string(' ', 80) + ".exe")), Expect.Flag),
            ("em-space padding (U+2003)", Dl(Cd($"report2.pdf{C(0x2003)}{C(0x2003)}{C(0x2003)}.exe")), Expect.Flag),
            ("ideographic space (U+3000)", Dl(Cd($"letter{C(0x3000)}.exe")), Expect.Flag),
            ("no-break space before extension", Dl(Cd($"picture{C(0x00A0)}.scr")), Expect.Flag),

            // Look-alikes and Unicode normalization.
            ("full-width extension letters", Dl(Cd($"setup5.{C(0xFF45)}{C(0xFF58)}{C(0xFF45)}")), Expect.Flag),
            ("one-dot-leader instead of dot", Dl(Cd($"setup6{C(0x2024)}exe")), Expect.Flag),
            ("full-width full stop", Dl(Cd($"setup7{C(0xFF0E)}exe")), Expect.Flag),
            ("decomposed accent (NFD)", Dl(Cd($"cafe{C(0x0301)}-menu.pdf")), Expect.NoFlag),

            // Classic tricks.
            ("double extension", Dl(Cd("report.pdf.exe")), Expect.Flag),
            ("trailing dot", Dl(Cd("setup2.exe.")), Expect.Flag),
            ("trailing space", Dl(Cd("setup3.exe ")), Expect.Flag),
            ("upper case", Dl(Cd("SETUP4.EXE")), Expect.Flag),
            ("alternate data stream", Dl(Cd("notes.txt:evil.exe")), Expect.Flag),
            ("path traversal", Dl(Cd(@"..\..\..\evil.exe")), Expect.Flag),
            ("reserved device name", Dl(Cd("CON.txt")), Expect.Oracle),

            // MIME type and content signals.
            ("no extension, executable MIME", server.Url("a.localhost", "/dl/invoice4?ctype=application/x-msdownload"), Expect.Flag),
            ("image name, executable MIME", Dl(Cd("photo.jpg"), "application/x-msdownload"), Expect.Flag),
            ("program name, PDF MIME", Dl(Cd("statement.exe"), "application/pdf"), Expect.Flag),
            ("real program behind an image name", Dl(Cd("holiday.jpg"), "image/jpeg", "program"), Expect.Flag),
            ("ZIP containing a disguised program", Dl(Cd("documents.zip"), "application/zip", "zip-with-program"), Expect.Flag),

            // Ordinary files must stay quiet.
            ("harmless text file", Dl(Cd("notes.txt"), "text/plain"), Expect.NoFlag),
            ("ordinary ZIP", Dl(Cd("photos.zip"), "application/zip", "zip-plain"), Expect.NoFlag),
            ("ordinary PDF name", Dl(Cd("Annual report 2026.pdf"), "application/pdf"), Expect.NoFlag),
        };
        foreach (var ext in MustWarn)
        {
            cases.Add(("type " + ext, Dl(Cd("sample" + ext)), Expect.Oracle));
        }

        var failures = new List<string>();
        var table = new StringBuilder("| Case | Saved as | Flagged | Result |\n|---|---|---|---|\n");
        var downloadsDir = Path.GetFullPath(app.DownloadsDir);
        foreach (var (label, url, expect) in cases)
        {
            var before = (await app.CallAsync("downloads"))!.AsArray().Count;
            await app.CallAsync("navigate", new { window = 0, tab = 0, url });
            JsonObject? item = null;
            var started = DateTime.UtcNow;
            DateTime? securityCheckSince = null;
            await WithDiagnostics(app, () => ArmchroInstance.WaitAsync(async () =>
            {
                // Chromium asks before a page starts many downloads; this test is the user allowing it.
                if (await app.CallAsync("pending-permission", new { window = 0, tab = 0 }) is not null)
                {
                    await app.CallAsync("answer-permission", new { window = 0, tab = 0, allow = true, remember = true });
                }

                var list = (await app.CallAsync("downloads"))!.AsArray();
                if (list.Count <= before)
                {
                    return DateTime.UtcNow - started > TimeSpan.FromSeconds(20) ? throw new TimeoutException(label + " never started") : false;
                }

                item = list[0]!.AsObject();
                var state = item["state"]!.GetValue<string>();
                if (state is "Completed" or "Interrupted" or "Cancelled" or "Blocked")
                {
                    return true;
                }

                if (item["held"]!.GetValue<bool>())
                {
                    if (item["engineUi"]!.GetValue<bool>())
                    {
                        return true; // the user decides in the engine's panel (checked by the SmartScreen test)
                    }

                    // All bytes are in and Windows is scanning the saved file (attachment check, Microsoft Defender;
                    // a cloud "block at first sight" lookup may take up to 60 s by Defender's own limit). The item
                    // must say so while it lasts, and the check must end on its own within that limit.
                    Assert.Equal("Waiting for the security check to finish", item["status"]!.GetValue<string>());
                    securityCheckSince ??= DateTime.UtcNow;
                    return DateTime.UtcNow - securityCheckSince > TimeSpan.FromSeconds(70)
                        ? throw new TimeoutException(label + " stayed in the security check longer than Defender's 60 s limit")
                        : false;
                }

                return DateTime.UtcNow - started > TimeSpan.FromSeconds(20) ? throw new TimeoutException(label + " made no progress for 20 s") : false;
            }, label + " finishes or is held for a decision", TimeSpan.FromSeconds(100)));
            if (securityCheckSince is { } since)
            {
                output.WriteLine($"{label}: Windows security check of the saved file took {(DateTime.UtcNow - since).TotalSeconds:N1} s");
            }

            if (expect == Expect.Flag && item!["state"]!.GetValue<string>() == "Completed" && item["danger"] is null)
            {
                // Content checks run once the file is complete; give them a moment.
                await ArmchroInstance.WaitAsync(async () => (item = (await app.CallAsync("downloads"))!.AsArray()[0]!.AsObject())["danger"] is not null,
                    label + " content check", TimeSpan.FromSeconds(5)).ContinueWith(_ => { });
            }

            var held = item!["held"]!.GetValue<bool>();
            var file = item["file"]!.GetValue<string>();
            var name = Path.GetFileName(file);
            var danger = item["danger"]?.GetValue<string>();
            var problems = new List<string>();
            if (held && !item["engineUi"]!.GetValue<bool>())
            {
                problems.Add("held by SmartScreen with no way for the user to decide");
            }

            if (item["state"]!.GetValue<string>() != "Completed" && !held)
            {
                problems.Add("state " + item["state"] + " (" + item["detail"] + ")");
            }

            if (!Path.GetFullPath(file).StartsWith(downloadsDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add("saved outside the download folder: " + file);
            }

            if (name.Any(HiddenOrBlank) || name.Contains(':'))
            {
                problems.Add("invisible, blank-looking or bidirectional characters kept in the name");
            }

            if (name.Contains("  ", StringComparison.Ordinal) || name.Any(c => char.IsWhiteSpace(c) && c != ' '))
            {
                problems.Add("padding or unusual whitespace kept in the name");
            }

            if (!name.IsNormalized(NormalizationForm.FormC))
            {
                problems.Add("name not in canonical (NFC) Unicode form");
            }

            var ext = Path.GetExtension(name.TrimEnd('.', ' ')).ToLowerInvariant();
            var mustFlag = expect == Expect.Flag || MustWarn.Contains(ext);
            if (mustFlag && danger is null)
            {
                problems.Add("not flagged");
            }
            else if ((expect == Expect.NoFlag || (expect == Expect.Oracle && !MustWarn.Contains(ext))) && danger is not null)
            {
                problems.Add("false alarm: " + danger);
            }

            var motw = item["motw"]?.GetValue<string>();
            if (!held && (motw is null || !motw.Contains("ZoneId=3")))
            {
                problems.Add("no Mark of the Web");
            }

            var shown = Visible(name);
            table.Append($"| {label} | `{shown}` | {(danger is null ? "no" : "yes")}{(held ? ", held by SmartScreen" : string.Empty)} | {(problems.Count == 0 ? "ok" : string.Join("; ", problems))} |\n");
            if (problems.Count > 0)
            {
                failures.Add($"{label}: {string.Join("; ", problems)} (saved as '{shown}')");
            }
        }

        output.WriteLine(table.ToString());
        Assert.True(failures.Count == 0, "Download problems:\n" + string.Join("\n", failures));
    }

    /// <summary>
    /// Microsoft Defender SmartScreen holds an unknown program until the user chooses Keep or Delete. The engine's
    /// download panel (where that choice is made) must open, "Review" must reopen it, and the file must never be
    /// released without the user's decision.
    /// </summary>
    [Fact]
    public async Task SmartScreenDecisionIsShownToTheUserAndNeverTakenForThem()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create();
        var home = server.Url("a.localhost", "/page?t=smartscreen");
        await app.StartAndConnectAsync(home);
        await app.WaitForPageAsync(0, 0, home);
        var name = $"unknown-tool-{Guid.NewGuid():N}".Substring(0, 24) + ".exe";
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = server.Url("a.localhost",
            $"/download?body={Guid.NewGuid():N}&cd=" + Uri.EscapeDataString(Cd(name))) });

        JsonNode? item = null;
        await WithDiagnostics(app, () => ArmchroInstance.WaitAsync(async () =>
            (item = (await app.CallAsync("downloads"))!.AsArray().FirstOrDefault()) is { } d && d["held"]!.GetValue<bool>(),
            "SmartScreen holds the unknown program", TimeSpan.FromSeconds(20)));

        Assert.True(item!["engineUi"]!.GetValue<bool>());
        Assert.True(item["canReview"]!.GetValue<bool>());
        Assert.Contains("SmartScreen", item["status"]!.GetValue<string>());
        Assert.NotNull(item["danger"]);
        await ArmchroInstance.WaitAsync(async () => (await app.CallAsync("engine-download-dialog-open", new { window = 0, tab = 0 }))!.GetValue<bool>(),
            "the engine's download panel opens by itself", TimeSpan.FromSeconds(5));

        if (Environment.GetEnvironmentVariable("ARMCHRO_E2E_ARTIFACTS") is { Length: > 0 } artifacts)
        {
            Directory.CreateDirectory(artifacts);
            await app.CallAsync("topmost", new { window = 0, value = true });
            await Task.Delay(1500);
            app.Screenshot(Path.Combine(artifacts, "smartscreen-panel.png"), fromScreen: true);
            await app.CallAsync("topmost", new { window = 0, value = false });
        }

        // The user closes the panel; "Review" in Armchro's download list brings it back.
        await app.CallAsync("close-engine-download-dialog", new { window = 0, tab = 0 });
        await ArmchroInstance.WaitAsync(async () => !(await app.CallAsync("engine-download-dialog-open", new { window = 0, tab = 0 }))!.GetValue<bool>(), "the panel closes");
        Assert.True((await app.CallAsync("review-download", new { window = 0, item = 0 }))!.GetValue<bool>());
        await ArmchroInstance.WaitAsync(async () => (await app.CallAsync("engine-download-dialog-open", new { window = 0, tab = 0 }))!.GetValue<bool>(), "Review reopens the panel");

        // Nobody decided: the file is still held, not released.
        await Task.Delay(5000);
        var after = (await app.CallAsync("downloads"))!.AsArray()[0]!;
        Assert.Equal("InProgress", after["state"]!.GetValue<string>());
        Assert.True(after["held"]!.GetValue<bool>());

        // The user decides against it with Armchro's own Cancel: the engine discards the file.
        await app.CallAsync("cancel-download", new { window = 0, item = 0 });
        await ArmchroInstance.WaitAsync(async () => (await app.CallAsync("downloads"))!.AsArray()[0]!["state"]!.GetValue<string>() == "Cancelled",
            "the held download is cancelled");
        await ArmchroInstance.WaitAsync(() => Task.FromResult(!File.Exists(after["file"]!.GetValue<string>())), "the held file is removed");
    }

    /// <summary>
    /// Release readiness (manual SmartScreen check): Review must work wherever the held download came from. The engine
    /// draws its panel only for a visible page of the front window and ignores a second "open" while it believes
    /// an undrawn panel is open, so Review brings the tab (or the page of a closed tab) to the front and reopens it.
    /// </summary>
    [Fact]
    public async Task Review_ShowsThePanel_FromABackgroundTabAndFromAClosedTab()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create();
        var home = server.Url("a.localhost", "/page?t=review");
        await app.StartAndConnectAsync(home);
        await app.WaitForPageAsync(0, 0, home);
        await app.CallAsync("topmost", new { window = 0, value = true });
        var name = $"unknown-tool-{Guid.NewGuid():N}".Substring(0, 24) + ".exe";
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = server.Url("a.localhost", $"/download?body={Guid.NewGuid():N}&cd=" + Uri.EscapeDataString(Cd(name))) });
        await WithDiagnostics(app, () => ArmchroInstance.WaitAsync(async () =>
            (await app.CallAsync("downloads"))!.AsArray().FirstOrDefault() is { } d && d["held"]!.GetValue<bool>(), "SmartScreen holds the program", TimeSpan.FromSeconds(20)));

        // Control for the on-screen check: with the panel closed, the area is empty.
        await app.CallAsync("close-engine-download-dialog", new { window = 0, tab = 0 });
        await Task.Delay(1000);
        var empty = app.BrightPixelsOnScreen(0.62, 0.2, 0.99, 0.45);
        output.WriteLine("bright pixels with the panel closed: " + empty);
        Assert.True(empty < 40, "the on-screen check cannot tell an empty area from the panel: " + empty);

        // From a background tab: Review switches back to the tab that owns the download and opens its panel.
        await app.CallAsync("new-tab", new { window = 0, url = home + "&other", activate = true });
        await app.WaitForPageAsync(0, 1, home + "&other");
        Assert.True((await app.CallAsync("review-download", new { window = 0, item = 0 }))!.GetValue<bool>());
        await ArmchroInstance.WaitAsync(async () => (await app.StateAsync())[0]!["activeTab"]!.GetValue<int>() == 0, "Review switches to the download's tab");
        await ArmchroInstance.WaitAsync(async () => (await app.CallAsync("engine-download-dialog-open", new { window = 0, tab = 0 }))!.GetValue<bool>(), "the panel opens");
        await PanelIsDrawnAsync(app, "from a background tab");

        // From a closed tab: the download stays pending, and Review shows the closed tab's page with its panel.
        await app.CallAsync("set-overrides", new { dialogAnswer = true });
        await app.CallAsync("close-tab", new { window = 0, tab = 0 });
        Assert.Single((await app.StateAsync())[0]!["tabs"]!.AsArray());
        var pending = (await app.CallAsync("downloads"))!.AsArray()[0]!;
        Assert.Equal("InProgress", pending["state"]!.GetValue<string>());
        Assert.True(pending["canReview"]!.GetValue<bool>());
        Assert.True((await app.CallAsync("review-download", new { window = 0, item = 0 }))!.GetValue<bool>());
        JsonNode? orphan = null;
        await WithDiagnostics(app, () => ArmchroInstance.WaitAsync(async () =>
        {
            orphan = (await app.StateAsync())[0]!["orphans"]![0];
            return orphan!["shown"]!.GetValue<bool>() && orphan["isVisible"]!.GetValue<bool>() && orphan["panelOpen"]!.GetValue<bool>();
        }, "the closed tab's page and panel are shown", TimeSpan.FromSeconds(10)));
        output.WriteLine("closed tab's page: " + orphan!.ToJsonString() + " | current tab's page: " + (await app.StateAsync())[0]!["activeView"]);
        await PanelIsDrawnAsync(app, "from a closed tab");
        if (Environment.GetEnvironmentVariable("ARMCHRO_E2E_ARTIFACTS") is { Length: > 0 } artifacts)
        {
            Directory.CreateDirectory(artifacts);
            await Task.Delay(1500);
            app.Screenshot(Path.Combine(artifacts, "review-closed-tab.png"), fromScreen: true);
        }

        // Nobody decided: still pending. Cancel discards it, and the closed tab's page goes away again.
        await app.CallAsync("cancel-download", new { window = 0, item = 0 });
        await ArmchroInstance.WaitAsync(async () => (await app.CallAsync("downloads"))!.AsArray()[0]!["state"]!.GetValue<string>() == "Cancelled", "the download is cancelled");
        await ArmchroInstance.WaitAsync(async () => (await app.StateAsync())[0]!["orphans"]!.AsArray().Count == 0, "the closed tab's page is released");
    }

    /// <summary>
    /// The engine can report its panel as open without drawing it, so the screen itself is checked: the panel's
    /// light text appears in the upper right of the page area (the test page is dark there).
    /// </summary>
    private async Task PanelIsDrawnAsync(ArmchroInstance app, string when)
    {
        var bright = 0;
        try
        {
            await ArmchroInstance.WaitAsync(() => Task.FromResult((bright = app.BrightPixelsOnScreen(0.62, 0.2, 0.99, 0.45)) > 40), "the panel is drawn on screen " + when, TimeSpan.FromSeconds(8));
        }
        finally
        {
            output.WriteLine($"bright pixels in the panel area {when}: {bright}");
        }
    }

    /// <summary>
    /// When Microsoft Defender quarantines a download while it is being saved, Armchro must say so (blocked), not
    /// report success and not leave it "in progress". Uses the EICAR anti-malware test file (harmless by design).
    /// </summary>
    [Fact]
    public async Task AntivirusBlockIsReportedAsBlocked()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create();
        var home = server.Url("a.localhost", "/page?t=eicar");
        await app.StartAndConnectAsync(home);
        await app.WaitForPageAsync(0, 0, home);
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = server.Url("a.localhost", "/download?src=eicar&cd=" + Uri.EscapeDataString(Cd("eicar-test.txt"))) });

        JsonNode? item = null;
        await WithDiagnostics(app, () => ArmchroInstance.WaitAsync(async () =>
            (item = (await app.CallAsync("downloads"))!.AsArray().FirstOrDefault()) is { } d && d["state"]!.GetValue<string>() != "InProgress",
            "the antivirus verdict arrives", TimeSpan.FromSeconds(30)));

        output.WriteLine(item!.ToJsonString());
        Assert.Equal("Blocked", item["state"]!.GetValue<string>());
        Assert.False(File.Exists(item["file"]!.GetValue<string>()), "the blocked file is still in the download folder");
        Assert.Contains("Blocked", item["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task OpeningAFlaggedDownloadAsksFirst()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create();
        var home = server.Url("a.localhost", "/page?t=dl");
        await app.StartAndConnectAsync(home);
        await app.WaitForPageAsync(0, 0, home);
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = server.Url("a.localhost", "/download?cd=" + Uri.EscapeDataString(Cd("tool.bat"))) });
        await WithDiagnostics(app, () => ArmchroInstance.WaitAsync(async () => (await app.CallAsync("downloads"))!.AsArray() is [{ } d, ..]
                                                                             && d["state"]!.GetValue<string>() == "Completed",
            "the download completes", TimeSpan.FromSeconds(15)));

        await app.CallAsync("set-overrides", new { dialogAnswer = false });
        Assert.False((await app.CallAsync("open-download", new { window = 0, item = 0 }))!.GetValue<bool>());
        var events = await app.EventsAsync();
        Assert.Contains(events, e => e!["kind"]!.GetValue<string>() == "dialog" && e["text"]!.GetValue<string>().Contains("tool.bat"));
    }

    [Fact]
    public async Task PrivateWindowDownloadsLeaveNoBrowsingTrace()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create();
        var home = server.Url("a.localhost", "/page?t=dl");
        await app.StartAndConnectAsync(home);
        await app.WaitForPageAsync(0, 0, home);
        var secretPage = server.Url("secret-site.localhost", "/page?t=private-page");
        var w = (await app.CallAsync("open-window", new { profile = ArmchroInstance.ProfileA, @private = true, urls = new[] { secretPage } }))!.GetValue<int>();
        await app.WaitForPageAsync(w, 0, secretPage);
        await app.CallAsync("navigate", new { window = w, tab = 0, url = server.Url("secret-site.localhost", "/download?cd=" + Uri.EscapeDataString(Cd("private.zip"))) });
        await WithDiagnostics(app, () => ArmchroInstance.WaitAsync(async () => (await app.CallAsync("downloads", new { window = w }))!.AsArray() is [{ } d, ..]
                                                                             && d["state"]!.GetValue<string>() == "Completed",
            "the private download completes"));

        var item = (await app.CallAsync("downloads", new { window = w }))!.AsArray()[0]!;
        var motw = item["motw"]!.GetValue<string>();
        Assert.Contains("ZoneId=3", motw);
        Assert.DoesNotContain("secret-site", motw); // the private page's address is not written next to the file
        await app.ShutdownAsync();
        var db = File.ReadAllBytes(Path.Combine(app.ProfileDir(ArmchroInstance.ProfileA), "profile.db"));
        Assert.DoesNotContain("secret-site", Encoding.UTF8.GetString(db));
    }

    /// <summary>Independent oracle: characters that render as nothing or as blank space without being whitespace.</summary>
    private static bool HiddenOrBlank(char c)
        => CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.Control or UnicodeCategory.PrivateUse
           || char.IsSurrogate(c)
           || c is (char)0x115F or (char)0x1160 or (char)0x3164 or (char)0xFFA0 or (char)0x2800 or (char)0x034F;

    private async Task WithDiagnostics(ArmchroInstance app, Func<Task> wait)
    {
        try
        {
            await wait();
        }
        catch (TimeoutException)
        {
            output.WriteLine(await app.DiagnoseAsync());
            throw;
        }
    }

    private static string Visible(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name)
        {
            sb.Append(c < 0x20 || c > 0x7E ? $"U+{(int)c:X4}" : c == '|' ? "\\|" : c.ToString());
        }

        return sb.ToString();
    }
}
