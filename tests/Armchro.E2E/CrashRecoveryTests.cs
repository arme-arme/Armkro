using System.Runtime.InteropServices;
using System.Text;
using Armchro.Core.Privacy;
using Armchro.E2E.Infrastructure;
using Xunit.Abstractions;

namespace Armchro.E2E;

/// <summary>
/// 0.3.0 release readiness, area 2: the engine's processes fail (a page's process crashes or is ended, the
/// browser process dies, a page hangs, the WebView2 Runtime is missing). Armchro must keep every tab, never lose
/// typed text in pages that were not affected, never silently discard text in a page it cannot check, and keep
/// blocking ads and dangerous sites after the engine restarts. Failures are caused from outside, the way a crash,
/// Task Manager or an out-of-memory kill would end a process.
/// </summary>
[Collection("Armchro")]
public sealed class CrashRecoveryTests(ITestOutputHelper output)
{
    private static void Pages(TestServer server)
    {
        server.Html("/form.html", "<!doctype html><title>form</title><textarea id=t></textarea>");
        server.Html("/victim.html", "<!doctype html><title>victim</title><p>this page's process will end</p>");
        server.Html("/ads.html", "<!doctype html><title>ads</title><script>"
                                 + $"fetch('http://ads.localhost:{server.Port}/ad.js?'+Date.now()).catch(()=>{{}});"
                                 + $"fetch('http://ok.localhost:{server.Port}/ok.js?'+Date.now()).catch(()=>{{}});</script>");
    }

    private static async Task TypeAsync(ArmchroInstance app, int window, int tab, string text)
    {
        await app.EvalAsync(window, tab, "document.getElementById('t').focus(); 'ok'", userGesture: true);
        await app.CallAsync("cdp", new { window, tab, method = "Input.insertText", @params = new { text } });
    }

    private static async Task<string> TextAsync(ArmchroInstance app, int window, int tab)
        => (await app.EvalAsync(window, tab, "document.getElementById('t').value"))!.GetValue<string>();

    private static async Task<int> EngineProcessAsync(ArmchroInstance app, string kind, string? showing = null)
    {
        var processes = (await app.CallAsync("process-frames"))!.AsArray();
        var match = processes.FirstOrDefault(p => p!["kind"]!.GetValue<string>() == kind
                                                  && (showing is null || p["frames"]!.AsArray().Any(f => f!.GetValue<string>().StartsWith(showing, StringComparison.OrdinalIgnoreCase))));
        return match?["pid"]!.GetValue<int>() ?? throw new InvalidOperationException($"no {kind} process{(showing is null ? string.Empty : " showing " + showing)}: {processes.ToJsonString()}");
    }

    private static void EndProcess(int pid)
    {
        using var process = System.Diagnostics.Process.GetProcessById(pid);
        process.Kill();
        process.WaitForExit(10000);
    }

    [Fact]
    public async Task APageProcessCrash_AffectsOnlyThatPage_OtherTabsKeepTheirTypedText()
    {
        await using var server = new TestServer();
        Pages(server);
        await using var app = ArmchroInstance.Create();
        var form = server.Url("a.localhost", "/form.html");
        var victim = server.Url("127.0.0.1", "/victim.html?" + Guid.NewGuid().ToString("N")); // another site: its own process
        await app.StartAndConnectAsync(form);
        await app.WaitForPageAsync(0, 0, form);
        await TypeAsync(app, 0, 0, "letter in tab 1");
        await app.CallAsync("new-tab", new { window = 0, url = victim, activate = true });
        await app.WaitForPageAsync(0, 1, victim);
        await app.CallAsync("open-window", new { profile = ArmchroInstance.ProfileB, urls = new[] { form } });
        await app.WaitForPageAsync(1, 0, form);
        await TypeAsync(app, 1, 0, "notes in the other profile");

        var victimPid = await EngineProcessAsync(app, "Renderer", victim);
        var formPids = new[] { await EngineProcessAsync(app, "Renderer", form) };
        Assert.DoesNotContain(victimPid, formPids);
        EndProcess(victimPid);

        await ArmchroInstance.WaitAsync(async () => (await app.TabAsync(0, 1))["lifecycle"]!.GetValue<string>() == "Crashed", "the crashed tab shows the crash panel");
        var state = await app.StateAsync();
        output.WriteLine(state.ToJsonString());
        var panel = state[0]!["statusPanel"]!.GetValue<string>();
        Assert.Contains("Your other tabs are still open", panel);
        Assert.Contains("could not be kept", panel);
        output.WriteLine("engine's reason: " + app.ReadLog().Split('\n').LastOrDefault(l => l.Contains("RenderProcessExited")));
        Assert.Equal(2, state[0]!["tabs"]!.AsArray().Count);
        Assert.Equal(victim, state[0]!["tabs"]![1]!["pendingUrl"]!.GetValue<string>());

        // Every other page is untouched, typed text included (same profile and the other profile).
        Assert.Equal("letter in tab 1", await TextAsync(app, 0, 0));
        Assert.Equal("notes in the other profile", await TextAsync(app, 1, 0));

        // Reload brings the page back at its address.
        await app.CallAsync("reload-crashed", new { window = 0 });
        await app.WaitForPageAsync(0, 1, victim);
        Assert.Null((await app.StateAsync())[0]!["statusPanel"]);

        // The engine restarts a failed graphics process by itself: pages and their text are unaffected.
        var gpu = (await app.CallAsync("process-frames"))!.AsArray().FirstOrDefault(p => p!["kind"]!.GetValue<string>() == "Gpu");
        if (gpu != null)
        {
            EndProcess(gpu["pid"]!.GetValue<int>());
            await Task.Delay(3000);
            Assert.Equal("letter in tab 1", await TextAsync(app, 0, 0));
            Assert.Equal("notes in the other profile", await TextAsync(app, 1, 0));
            Assert.All((await app.StateAsync())[0]!["tabs"]!.AsArray(), t => Assert.True(t!["hasWebView"]!.GetValue<bool>()));
        }
        else
        {
            output.WriteLine("No graphics process (software rendering); the graphics-process part was skipped.");
        }

        Assert.DoesNotContain("Unhandled", app.ReadLog());
    }

    [Fact]
    public async Task ABrowserProcessFailure_KeepsEveryTabAndWindow_AndBlockingAfterTheRestart()
    {
        await using var server = new TestServer();
        Pages(server);
        await using var app = ArmchroInstance.Create(seed =>
            seed.AddList("e2e-ads", server.Url("lists.localhost", "/e2e.txt"), FilterCategory.Ads, "! e2e test list\n||ads.localhost^\n"));
        var background = server.Url("a.localhost", "/victim.html?background");
        var form = server.Url("a.localhost", "/form.html");
        var other = server.Url("b.localhost", "/victim.html?other-profile");
        await app.StartAndConnectAsync(background);
        await app.WaitForPageAsync(0, 0, background);
        await app.CallAsync("new-tab", new { window = 0, url = form, activate = true });
        await app.WaitForPageAsync(0, 1, form);
        await TypeAsync(app, 0, 1, "text that lived in the engine");
        await app.CallAsync("open-window", new { profile = ArmchroInstance.ProfileB, urls = new[] { other } });
        await app.WaitForPageAsync(1, 0, other);

        var oldBrowser = (await app.CallAsync("engine", new { window = 0 }))!["browserPid"]!.GetValue<int>();
        await app.EventsAsync(clear: true);
        EndProcess(oldBrowser);

        // The visible page of every window comes back by itself, on a new engine.
        await app.WaitForPageAsync(0, 1, form, TimeSpan.FromSeconds(45));
        await app.WaitForPageAsync(1, 0, other, TimeSpan.FromSeconds(45));
        var newBrowser = (await app.CallAsync("engine", new { window = 0 }))!["browserPid"]!.GetValue<int>();
        Assert.NotEqual(oldBrowser, newBrowser);
        Assert.False(app.Process!.HasExited);

        var state = await app.StateAsync();
        output.WriteLine(state.ToJsonString());
        Assert.Equal(2, state.AsArray().Count);
        Assert.Equal(2, state[0]!["tabs"]!.AsArray().Count);
        var backgroundTab = state[0]!["tabs"]![0]!;
        Assert.Equal("Unloaded", backgroundTab["lifecycle"]!.GetValue<string>());
        Assert.Equal(background, backgroundTab["pendingUrl"]!.GetValue<string>());
        var message = (await app.EventsAsync()).Where(e => e!["kind"]!.GetValue<string>() == "infobar").Select(e => e!["text"]!.GetValue<string>()).ToList();
        Assert.Contains(message, m => m.Contains("stopped unexpectedly") && m.Contains("could not be kept"));

        // Opening the background tab loads it again.
        await app.CallAsync("activate-tab", new { window = 0, tab = 0 });
        await app.WaitForPageAsync(0, 0, background);

        // Blocking still works on the new engine (page and worker filters were registered again).
        server.Requests.Clear();
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = server.Url("a.localhost", "/ads.html") });
        await ArmchroInstance.WaitAsync(() => Task.FromResult(server.Requests.Any(r => r.Host == "ok.localhost")), "the page's own requests run");
        await Task.Delay(500);
        Assert.DoesNotContain(server.Requests, r => r.Host == "ads.localhost");
        Assert.DoesNotContain("Unhandled", app.ReadLog());
    }

    [Fact]
    public async Task RepeatedBrowserProcessFailures_DoNotRestartPagesEndlessly()
    {
        await using var server = new TestServer();
        Pages(server);
        await using var app = ArmchroInstance.Create();
        var page = server.Url("a.localhost", "/victim.html?loop");
        await app.StartAndConnectAsync(page);
        await app.WaitForPageAsync(0, 0, page);

        for (var failure = 1; failure <= 3; failure++)
        {
            var pid = (await app.CallAsync("engine", new { window = 0 }))!["browserPid"]!.GetValue<int>();
            EndProcess(pid);
            if (failure < 3)
            {
                await app.WaitForPageAsync(0, 0, page, TimeSpan.FromSeconds(45));
            }
        }

        // The third failure within a minute: the page waits for the user instead of starting the engine again.
        await ArmchroInstance.WaitAsync(async () => (await app.TabAsync(0, 0))["lifecycle"]!.GetValue<string>() == "Crashed", "the page waits for the user");
        await Task.Delay(3000);
        Assert.Empty(app.EngineProcesses());
        Assert.Contains("stopped several times", (await app.StateAsync())[0]!["statusPanel"]!.GetValue<string>());
        Assert.Contains(await app.EventsAsync(), e => e!["kind"]!.GetValue<string>() == "infobar" && e["text"]!.GetValue<string>().Contains("keeps stopping"));

        // The user's Reload starts the engine again.
        await app.CallAsync("reload-crashed", new { window = 0 });
        await app.WaitForPageAsync(0, 0, page, TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task AHungPageWithPossiblyTypedText_IsNeverClosedWithoutAsking()
    {
        await using var server = new TestServer();
        Pages(server);
        await using var app = ArmchroInstance.Create();
        var clean = server.Url("a.localhost", "/victim.html?clean");
        var form = server.Url("127.0.0.1", "/form.html");
        await app.StartAndConnectAsync(clean);
        await app.WaitForPageAsync(0, 0, clean);
        await app.CallAsync("new-tab", new { window = 0, url = form, activate = true });
        await app.WaitForPageAsync(0, 1, form);
        await TypeAsync(app, 0, 1, "typed just before the page froze");
        await app.EvalAsync(0, 1, "setTimeout(() => { for (;;) {} }, 100); 'ok'");
        await Task.Delay(1000);

        // The page cannot answer the typed-text check: the user is asked, and "Stay" keeps the tab.
        await app.CallAsync("set-overrides", new { dialogAnswer = false });
        var started = DateTime.UtcNow;
        Assert.False((await app.CallAsync("close-tab", new { window = 0, tab = 1 }))!.GetValue<bool>());
        output.WriteLine($"check took {(DateTime.UtcNow - started).TotalSeconds:F1} s");
        Assert.Equal(2, (await app.StateAsync())[0]!["tabs"]!.AsArray().Count);
        Assert.Contains(await app.EventsAsync(), e => e!["kind"]!.GetValue<string>() == "dialog" && e["text"]!.GetValue<string>().Contains("not responding"));

        // Closing the window asks too; the other, responsive tab is not reported.
        await app.EventsAsync(clear: true);
        await app.CallAsync("close-window", new { window = 0 });
        await ArmchroInstance.WaitAsync(async () => (await app.EventsAsync()).Any(e => e!["kind"]!.GetValue<string>() == "dialog"), "the window asks first", TimeSpan.FromSeconds(10));
        var dialog = (await app.EventsAsync()).First(e => e!["kind"]!.GetValue<string>() == "dialog")!["text"]!.GetValue<string>();
        Assert.Contains("not responding", dialog);
        Assert.DoesNotContain("victim", dialog);
        Assert.Single((await app.StateAsync()).AsArray());

        // "Close tab" closes it, and the rest of Armchro keeps working.
        await app.CallAsync("set-overrides", new { dialogAnswer = true });
        Assert.True((await app.CallAsync("close-tab", new { window = 0, tab = 1 }))!.GetValue<bool>());
        Assert.Single((await app.StateAsync())[0]!["tabs"]!.AsArray());
        Assert.Equal("victim", (await app.EvalAsync(0, 0, "document.title"))!.GetValue<string>());
    }

    /// <summary>
    /// The WebView2 Runtime is missing (simulated by pointing the engine loader at an empty folder, which is how
    /// a missing or removed runtime looks to Armchro). Armchro must say so and exit without touching any data.
    /// </summary>
    [Fact]
    public async Task AMissingRuntime_IsReportedAndNoDataIsTouched()
    {
        await using var app = ArmchroInstance.Create();
        var empty = Directory.CreateDirectory(Path.Combine(app.DataDir + "-no-runtime")).FullName;
        app.Environment["WEBVIEW2_BROWSER_EXECUTABLE_FOLDER"] = empty;
        var before = Snapshot(app.DataDir);
        try
        {
            app.Start();
            string? text = null;
            IntPtr dialog = IntPtr.Zero;
            await ArmchroInstance.WaitAsync(() =>
            {
                app.Process!.Refresh();
                if (app.Process.HasExited)
                {
                    throw new InvalidOperationException($"Armchro exited with code {app.Process.ExitCode} without a message. Log:\n{app.ReadLog()}");
                }

                (dialog, text) = Native.FindMessageBox(app.Process.Id);
                return Task.FromResult(dialog != IntPtr.Zero);
            }, "Armchro reports the missing runtime", TimeSpan.FromSeconds(30));

            output.WriteLine(text);
            Assert.Contains("WebView2 Runtime", text);
            Assert.Contains("not installed", text);
            Native.Answer(dialog, Native.IdNo);
            Assert.True(app.Process!.WaitForExit(15000), "Armchro did not exit after the message");
            Assert.Equal(2, app.Process.ExitCode);
            Assert.Empty(app.EngineProcesses());

            // Nothing was written except the log: profiles, settings, sessions and lists are as they were.
            var after = Snapshot(app.DataDir);
            Assert.Equal(before.Where(kv => !kv.Key.StartsWith("Logs")).OrderBy(kv => kv.Key), after.Where(kv => !kv.Key.StartsWith("Logs")).OrderBy(kv => kv.Key));
            Assert.False(Directory.Exists(Path.Combine(app.DataDir, "Engine")));
        }
        finally
        {
            Directory.Delete(empty, true);
        }
    }

    private static Dictionary<string, string> Snapshot(string dir) => Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
        .ToDictionary(f => Path.GetRelativePath(dir, f), f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));

    private static class Native
    {
        public const int IdNo = 7;

        private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr parent, EnumProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>A visible standard dialog (#32770) of the process and the text of its static controls.</summary>
        public static (IntPtr Dialog, string? Text) FindMessageBox(int pid)
        {
            var found = IntPtr.Zero;
            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out var owner);
                var cls = new StringBuilder(64);
                GetClassName(hwnd, cls, 64);
                if (owner == pid && IsWindowVisible(hwnd) && cls.ToString() == "#32770")
                {
                    found = hwnd;
                    return false;
                }

                return true;
            }, IntPtr.Zero);
            if (found == IntPtr.Zero)
            {
                return (IntPtr.Zero, null);
            }

            var text = new StringBuilder();
            EnumChildWindows(found, (child, _) =>
            {
                var cls = new StringBuilder(64);
                GetClassName(child, cls, 64);
                if (cls.ToString() == "Static")
                {
                    var t = new StringBuilder(2048);
                    GetWindowText(child, t, 2048);
                    text.Append(t).Append('\n');
                }

                return true;
            }, IntPtr.Zero);
            return (found, text.ToString());
        }

        public static void Answer(IntPtr dialog, int button) => SendMessage(dialog, 0x0111 /* WM_COMMAND */, button, IntPtr.Zero);
    }
}
