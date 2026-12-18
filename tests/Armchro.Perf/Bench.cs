using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Armchro.Core.Privacy;
using Armchro.Core.Settings;
using Armchro.E2E.Infrastructure;

namespace Armchro.Perf;

/// <summary>Shared helpers: fixture lists, instance start, waiting, measuring, probing responsiveness.</summary>
public sealed class Bench
{
    public static readonly string[] FixtureLists = { "easylist", "easyprivacy", "urlhaus", "phishing" };

    public Bench(string exe, string fixture, TestServer server)
    {
        Exe = exe;
        Fixture = fixture;
        Server = server;
    }

    public string Exe { get; }

    public string Fixture { get; }

    public TestServer Server { get; }

    public static void Log(string text) => Console.WriteLine($"{DateTime.Now:HH:mm:ss} {text}");

    /// <summary>Seeds the four real lists (fixed snapshot) and settings that keep runs comparable.</summary>
    /// <summary>Set by --no-lists: only the small built-in lists (to measure what parsing the full lists costs).</summary>
    public bool NoLists { get; init; }

    /// <summary>Extra environment variables for Armchro (--env KEY=VALUE;KEY2=VALUE2), for experiments.</summary>
    public Dictionary<string, string> ExtraEnvironment { get; } = new();

    public void Configure(ArmchroInstance.Seed seed, StartupBehavior startup = StartupBehavior.RestoreSession)
    {
        foreach (var list in seed.App.FilterLists.Where(l => FixtureLists.Contains(l.Id) && !NoLists))
        {
            list.Enabled = true;
            list.LastUpdated = DateTimeOffset.Now;
            seed.FilterListFiles[list.Id] = File.ReadAllText(Path.Combine(Fixture, list.Id + ".txt"));
        }

        foreach (var settings in seed.ProfileSettings.Values)
        {
            settings.General.StartupBehavior = startup;
            settings.General.ConfirmCloseMultipleTabs = false;
        }
    }

    public async Task<ArmchroInstance> StartAsync(Action<ArmchroInstance.Seed>? extra = null)
    {
        var instance = ArmchroInstance.Create(seed =>
        {
            Configure(seed);
            extra?.Invoke(seed);
        });
        Environment.SetEnvironmentVariable("ARMCHRO_E2E_EXE", Exe);
        foreach (var (k, v) in ExtraEnvironment)
        {
            instance.Environment[k] = v;
        }

        await instance.StartAndConnectAsync();
        return instance;
    }

    public static async Task<JsonArray> TabsAsync(ArmchroInstance instance, int window = 0)
        => (await instance.StateAsync())[window]!["tabs"]!.AsArray();

    /// <summary>Opens <paramref name="count"/> site tabs in window 0 (the first replaces the start tab) and waits until all are loaded.</summary>
    public async Task OpenSitesAsync(ArmchroInstance instance, int count, int firstSite = 1, int window = 0)
    {
        await WaitStartTabAsync(instance, window);
        var tabs = await TabsAsync(instance, window);
        var start = tabs.Count == 1 && !tabs[0]!["url"]!.GetValue<string>().Contains("/site", StringComparison.Ordinal) ? 1 : 0;
        if (start == 1)
        {
            await instance.CallAsync("navigate", new { window, tab = 0, url = Sites.SiteUrl(Server, firstSite) });
            await WaitLoadedAsync(instance, window, 0, firstSite);
        }

        for (var i = start; i < count; i++)
        {
            var site = firstSite + i;
            var index = (await instance.CallAsync("new-tab", new { window, url = Sites.SiteUrl(Server, site) }))!.GetValue<int>();
            await WaitLoadedAsync(instance, window, index, site);
        }
    }

    /// <summary>
    /// Waits until the start tab's web view exists and its page has loaded: 0.3.0 loses an address entered while the
    /// view is still being created (fixed in 0.4.0), and both versions must be measured the same way.
    /// </summary>
    public Task WaitStartTabAsync(ArmchroInstance instance, int window) => ArmchroInstance.WaitAsync(async () =>
    {
        var t = (await TabsAsync(instance, window))[0]!;
        return t["hasWebView"]!.GetValue<bool>() && !t["loading"]!.GetValue<bool>();
    }, "the start tab is ready", TimeSpan.FromSeconds(60));

    public Task WaitLoadedAsync(ArmchroInstance instance, int window, int tab, int site)
        => instance.WaitForPageAsync(window, tab, Server.Url($"site{site}.localhost", "/site"), TimeSpan.FromSeconds(60));

    /// <summary>Navigates and returns the time until the tab reports the page as loaded.</summary>
    public async Task<double> NavigateTimedAsync(ArmchroInstance instance, int window, int tab, string url)
    {
        var sw = Stopwatch.StartNew();
        await instance.CallAsync("navigate", new { window, tab, url });
        await ArmchroInstance.WaitAsync(async () =>
        {
            var t = (await TabsAsync(instance, window))[tab]!;
            return t["hasWebView"]!.GetValue<bool>() && !t["loading"]!.GetValue<bool>() && t["url"]!.GetValue<string>() == url;
        }, "navigation to " + url, TimeSpan.FromSeconds(60));
        return sw.Elapsed.TotalMilliseconds;
    }

    public static async Task<Measurement> MeasureAsync(ArmchroInstance instance, string name, int cpuSeconds = 30)
    {
        var a = ProcessTree.Take(instance.Process!.Id, instance.DataDir);
        await Task.Delay(TimeSpan.FromSeconds(cpuSeconds));
        var b = ProcessTree.Take(instance.Process!.Id, instance.DataDir);
        var cpu = ProcessTree.Cpu(a, b);
        var threads = ProcessTree.UiThreads(a, b);
        var gui = ProcessTree.GuiObjects(instance.Process!.Id);
        var m = new Measurement
        {
            UiMainThreadPercentOfOneCpu = threads.MainThread,
            UiOtherThreadsPercentOfOneCpu = threads.OtherThreads,
            Name = name,
            Processes = b.Count,
            PrivateMB = Math.Round(b.PrivateMB, 1),
            WorkingSetMB = Math.Round(b.WorkingSetMB, 1),
            PrivateWorkingSetMB = Math.Round(b.PrivateWorkingSetMB, 1),
            UiPrivateMB = Math.Round(b.Ui?.PrivateMB ?? 0, 1),
            UiWorkingSetMB = Math.Round(b.Ui?.WorkingSetMB ?? 0, 1),
            UiHandles = b.Ui?.Handles ?? 0,
            UiThreads = b.Ui?.Threads ?? 0,
            UiGdi = gui.Gdi,
            UiUser = gui.User,
            CpuPercent = cpu.Total,
            UiCpuPercent = cpu.Ui,
            CpuSeconds = cpuSeconds,
            ByRole = b.ByRole().ToDictionary(k => k.Key, v => new RoleTotals(v.Value.Count, v.Value.PrivateMB, v.Value.WorkingSetMB, cpu.ByRole.GetValueOrDefault(v.Key))),
        };
        Log($"  {name}: {m.Processes} processes, private {m.PrivateMB} MB, WS {m.WorkingSetMB} MB, UI {m.UiPrivateMB} MB, CPU {m.CpuPercent}% (UI {m.UiCpuPercent}%)");
        return m;
    }

    /// <summary>Responsiveness of the page in a tab: script round trip, frame round trip, largest event-loop delay.</summary>
    public static async Task<Probe> ProbeAsync(ArmchroInstance instance, int window, int tab)
    {
        var evals = new List<double>();
        var frames = new List<double>();
        await instance.EvalAsync(window, tab, "window.__maxLag = 0; 1");
        for (var i = 0; i < 7; i++)
        {
            var sw = Stopwatch.StartNew();
            await instance.EvalAsync(window, tab, "1");
            evals.Add(sw.Elapsed.TotalMilliseconds);
            sw.Restart();
            await instance.EvalAsync(window, tab, "new Promise(r => requestAnimationFrame(() => setTimeout(() => r(1), 0)))");
            frames.Add(sw.Elapsed.TotalMilliseconds);
            await Task.Delay(300);
        }

        var lag = (await instance.EvalAsync(window, tab, "window.__maxLag || 0"))?.GetValue<double>() ?? 0;
        return new Probe(Median(evals), Median(frames), Math.Round(lag, 1));
    }

    /// <summary>Time from selecting a tab until its page is visible and has drawn a frame.</summary>
    public static async Task<double> SwitchTimedAsync(ArmchroInstance instance, int window, int tab)
    {
        var sw = Stopwatch.StartNew();
        await instance.CallAsync("activate-tab", new { window, tab });
        await ArmchroInstance.WaitAsync(async () =>
        {
            var t = (await TabsAsync(instance, window))[tab]!;
            if (!t["hasWebView"]!.GetValue<bool>() || t["loading"]!.GetValue<bool>())
            {
                return false;
            }

            var visible = await instance.EvalAsync(window, tab,
                "document.visibilityState === 'visible' ? new Promise(r => requestAnimationFrame(() => r(true))) : false");
            return visible?.GetValue<bool>() == true;
        }, "tab visible", TimeSpan.FromSeconds(60));
        return sw.Elapsed.TotalMilliseconds;
    }

    public static double Median(IEnumerable<double> values)
    {
        var list = values.OrderBy(v => v).ToList();
        return list.Count == 0 ? 0 : Math.Round(list.Count % 2 == 1 ? list[list.Count / 2] : (list[list.Count / 2 - 1] + list[list.Count / 2]) / 2, 1);
    }

    public static double Percentile(IEnumerable<double> values, double p)
    {
        var list = values.OrderBy(v => v).ToList();
        return list.Count == 0 ? 0 : Math.Round(list[Math.Min(list.Count - 1, (int)Math.Ceiling(p * list.Count) - 1)], 1);
    }

    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
}

public sealed record RoleTotals(int Count, double PrivateMB, double WorkingSetMB, double CpuPercent);

public sealed record Probe(double EvalMs, double FrameMs, double MaxLagMs);

public sealed class Measurement
{
    public string Name { get; set; } = string.Empty;

    public int Processes { get; set; }

    public double PrivateMB { get; set; }

    public double WorkingSetMB { get; set; }

    public double PrivateWorkingSetMB { get; set; }

    public double UiPrivateMB { get; set; }

    public double UiWorkingSetMB { get; set; }

    public int UiHandles { get; set; }

    public int UiThreads { get; set; }

    public int UiGdi { get; set; }

    public int UiUser { get; set; }

    public double CpuPercent { get; set; }

    public double UiCpuPercent { get; set; }

    public double UiMainThreadPercentOfOneCpu { get; set; }

    public double UiOtherThreadsPercentOfOneCpu { get; set; }

    public int CpuSeconds { get; set; }

    public Dictionary<string, RoleTotals> ByRole { get; set; } = new();
}
