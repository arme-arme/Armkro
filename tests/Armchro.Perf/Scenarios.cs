using System.Diagnostics;
using System.Text.Json.Nodes;
using Armchro.Core.Sessions;
using Armchro.Core.Settings;
using Armchro.E2E.Infrastructure;

namespace Armchro.Perf;

/// <summary>The benchmark scenarios. Each starts a fresh Armchro instance and returns its results as JSON.</summary>
public sealed class Scenarios
{
    private readonly Bench _b;

    public Scenarios(Bench bench) => _b = bench;

    private static JsonNode? J(object value) => JsonSerializer(value);

    private static JsonNode? JsonSerializer(object value) => JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(value, Bench.Json));

    /// <summary>Time in Armchro's own handlers on the interface thread (0.4.0 test builds; null for older builds).</summary>
    private static async Task<JsonNode?> UiHandlersAsync(ArmchroInstance instance, bool reset)
    {
        try
        {
            return (await instance.CallAsync("ui-perf", new { reset }))?.DeepClone();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>1, 5 and 10 tabs: memory, CPU at rest, page responsiveness, tab switching.</summary>
    public async Task<JsonObject> TabsAsync(int count)
    {
        await using var instance = await _b.StartAsync();
        var sw = Stopwatch.StartNew();
        await _b.OpenSitesAsync(instance, count);
        var openMs = sw.Elapsed.TotalMilliseconds;
        await Task.Delay(TimeSpan.FromSeconds(20));
        var m = await Bench.MeasureAsync(instance, $"{count} tabs", 30);
        var probe = await Bench.ProbeAsync(instance, 0, count - 1);
        var switches = new List<double>();
        if (count > 1)
        {
            for (var round = 0; round < 2; round++)
            {
                for (var t = 0; t < count; t++)
                {
                    switches.Add(await Bench.SwitchTimedAsync(instance, 0, t));
                }
            }
        }

        return new JsonObject
        {
            ["tabs"] = count,
            ["openAllMs"] = Math.Round(openMs),
            ["measurement"] = J(m),
            ["probe"] = J(probe),
            ["tabSwitchMedianMs"] = Bench.Median(switches),
            ["tabSwitchP95Ms"] = Bench.Percentile(switches, 0.95),
        };
    }

    /// <summary>Two profiles with three tabs each: what the second profile adds.</summary>
    public async Task<JsonObject> ProfilesAsync()
    {
        await using var instance = await _b.StartAsync();
        await _b.OpenSitesAsync(instance, 3);
        await Task.Delay(TimeSpan.FromSeconds(15));
        var one = await Bench.MeasureAsync(instance, "profile A, 3 tabs", 20);
        var urls = Enumerable.Range(4, 3).Select(i => Sites.SiteUrl(_b.Server, i)).ToArray();
        var sw = Stopwatch.StartNew();
        await instance.CallAsync("open-window", new { profile = ArmchroInstance.ProfileB, urls });
        for (var t = 0; t < 3; t++)
        {
            await ArmchroInstance.WaitAsync(async () =>
            {
                var state = await instance.StateAsync();
                if (state.AsArray().Count < 2)
                {
                    return false;
                }

                var tabs = state[1]!["tabs"]!.AsArray();
                return tabs.Count == 3 && tabs.All(x => x!["hasWebView"]!.GetValue<bool>() || x!["lifecycle"]!.GetValue<string>() != "Active");
            }, "the second profile's window has its tabs", TimeSpan.FromSeconds(60));
        }

        // Restored or opened background tabs may load only when shown: show each one.
        for (var t = 0; t < 3; t++)
        {
            await instance.CallAsync("activate-tab", new { window = 1, tab = t });
            await instance.WaitForPageAsync(1, t, _b.Server.Url($"site{4 + t}.localhost", "/site"), TimeSpan.FromSeconds(60));
        }

        var openMs = sw.Elapsed.TotalMilliseconds;
        await Task.Delay(TimeSpan.FromSeconds(15));
        var two = await Bench.MeasureAsync(instance, "profiles A + B, 3 tabs each", 20);
        return new JsonObject
        {
            ["oneProfile"] = J(one),
            ["twoProfiles"] = J(two),
            ["secondProfileOpenMs"] = Math.Round(openMs),
            ["addedPrivateMB"] = Math.Round(two.PrivateMB - one.PrivateMB, 1),
            ["addedProcesses"] = two.Processes - one.Processes,
        };
    }

    /// <summary>Sleeping and unloading the four background tabs of five; reactivation time; the automatic policy.</summary>
    public async Task<JsonObject> SleepAsync()
    {
        await using var instance = await _b.StartAsync();
        await _b.OpenSitesAsync(instance, 5);
        await Task.Delay(TimeSpan.FromSeconds(20));
        var normal = await Bench.MeasureAsync(instance, "5 tabs, all awake", 20);
        for (var t = 0; t < 4; t++)
        {
            await instance.CallAsync("sleep-tab", new { window = 0, tab = t });
        }

        await Task.Delay(TimeSpan.FromSeconds(10));
        var asleep = await Bench.MeasureAsync(instance, "4 background tabs asleep", 20);
        var wakeMs = await Bench.SwitchTimedAsync(instance, 0, 0);
        await instance.CallAsync("activate-tab", new { window = 0, tab = 4 });
        await instance.CallAsync("sleep-tab", new { window = 0, tab = 0 });
        for (var t = 0; t < 4; t++)
        {
            await instance.CallAsync("unload-tab", new { window = 0, tab = t });
        }

        await Task.Delay(TimeSpan.FromSeconds(10));
        var unloaded = await Bench.MeasureAsync(instance, "4 background tabs unloaded", 20);
        var reloadMs = await Bench.SwitchTimedAsync(instance, 0, 0);
        await instance.CallAsync("activate-tab", new { window = 0, tab = 4 });

        // The automatic policy (default settings: sleep after 15 min, unload after 120 min), with the clock moved forward.
        var lifecycles = new JsonObject();
        foreach (var minutes in new[] { 16, 130 })
        {
            await instance.CallAsync("set-overrides", new { clockOffsetMinutes = minutes });
            await instance.CallAsync("run-policy", new { window = 0 });
            await Task.Delay(TimeSpan.FromSeconds(5));
            lifecycles[$"after{minutes}min"] = new JsonArray((await Bench.TabsAsync(instance)).Select(t => (JsonNode)t!["lifecycle"]!.GetValue<string>()).ToArray());
        }

        await Task.Delay(TimeSpan.FromSeconds(10));
        var policy = await Bench.MeasureAsync(instance, "after automatic policy (+130 min)", 20);
        await instance.CallAsync("set-overrides", new { clockOffsetMinutes = 0 });
        return new JsonObject
        {
            ["awake"] = J(normal),
            ["asleep"] = J(asleep),
            ["unloaded"] = J(unloaded),
            ["afterPolicy"] = J(policy),
            ["wakeSleepingTabMs"] = Math.Round(wakeMs),
            ["reloadUnloadedTabMs"] = Math.Round(reloadMs),
            ["policyLifecycles"] = lifecycles,
        };
    }

    /// <summary>CPU while idle, browsing, downloading, switching tabs, and with a minimized animation.</summary>
    public async Task<JsonObject> CpuAsync()
    {
        var result = new JsonObject();
        await using (var instance = await _b.StartAsync())
        {
            await _b.OpenSitesAsync(instance, 1);
            await Task.Delay(TimeSpan.FromSeconds(30));
            result["idleOneTab"] = J(await Bench.MeasureAsync(instance, "idle, 1 tab", 60));

            // Browsing: 10 navigations in a row.
            var handlers0 = await UiHandlersAsync(instance, reset: true);
            var a = ProcessTree.Take(instance.Process!.Id, instance.DataDir);
            var times = new List<double>();
            for (var p = 1; p <= 10; p++)
            {
                times.Add(await _b.NavigateTimedAsync(instance, 0, 0, Sites.SiteUrl(_b.Server, 1, p)));
            }

            var b = ProcessTree.Take(instance.Process!.Id, instance.DataDir);
            var cpu = ProcessTree.Cpu(a, b);
            var threads = ProcessTree.UiThreads(a, b);
            result["browsing"] = new JsonObject
            {
                ["uiMainThreadPercentOfOneCpu"] = threads.MainThread,
                ["uiOtherThreadsPercentOfOneCpu"] = threads.OtherThreads,
                ["uiHandlers"] = await UiHandlersAsync(instance, reset: true),
                ["navigations"] = 10,
                ["seconds"] = Math.Round((b.Time - a.Time).TotalSeconds, 1),
                ["navigationMedianMs"] = Bench.Median(times),
                ["navigationP95Ms"] = Bench.Percentile(times, 0.95),
                ["cpuPercent"] = cpu.Total,
                ["uiCpuPercent"] = cpu.Ui,
                ["cpuByRole"] = J(cpu.ByRole),
            };
            Bench.Log($"  browsing: median navigation {Bench.Median(times)} ms, CPU {cpu.Total}% (UI {cpu.Ui}%)");

            // Download of 200 MB (~10 s).
            await UiHandlersAsync(instance, reset: true);
            a = ProcessTree.Take(instance.Process!.Id, instance.DataDir);
            var started = Stopwatch.StartNew();
            await instance.CallAsync("new-tab", new { window = 0, url = _b.Server.Url("dl.localhost", "/big?mb=200") });
            var file = Path.Combine(instance.DownloadsDir, "perf-download.bin");
            await ArmchroInstance.WaitAsync(() => Task.FromResult(File.Exists(file) && new FileInfo(file).Length == 200L * 1048576),
                "the 200 MB download finishes", TimeSpan.FromMinutes(3));
            b = ProcessTree.Take(instance.Process!.Id, instance.DataDir);
            cpu = ProcessTree.Cpu(a, b);
            threads = ProcessTree.UiThreads(a, b);
            result["download200MB"] = new JsonObject
            {
                ["uiMainThreadPercentOfOneCpu"] = threads.MainThread,
                ["uiOtherThreadsPercentOfOneCpu"] = threads.OtherThreads,
                ["uiHandlers"] = await UiHandlersAsync(instance, reset: true),
                ["seconds"] = Math.Round(started.Elapsed.TotalSeconds, 1),
                ["cpuPercent"] = cpu.Total,
                ["uiCpuPercent"] = cpu.Ui,
                ["cpuByRole"] = J(cpu.ByRole),
            };
            Bench.Log($"  download: {started.Elapsed.TotalSeconds:0.0} s, CPU {cpu.Total}% (UI {cpu.Ui}%)");
        }

        await using (var instance = await _b.StartAsync())
        {
            await _b.OpenSitesAsync(instance, 5);
            await Task.Delay(TimeSpan.FromSeconds(15));
            var a = ProcessTree.Take(instance.Process!.Id, instance.DataDir);
            var switches = new List<double>();
            for (var i = 0; i < 40; i++)
            {
                switches.Add(await Bench.SwitchTimedAsync(instance, 0, i % 5));
                await Task.Delay(250);
            }

            var b = ProcessTree.Take(instance.Process!.Id, instance.DataDir);
            var cpu = ProcessTree.Cpu(a, b);
            var threads = ProcessTree.UiThreads(a, b);
            result["tabSwitching"] = new JsonObject
            {
                ["uiMainThreadPercentOfOneCpu"] = threads.MainThread,
                ["uiOtherThreadsPercentOfOneCpu"] = threads.OtherThreads,
                ["switches"] = 40,
                ["medianMs"] = Bench.Median(switches),
                ["p95Ms"] = Bench.Percentile(switches, 0.95),
                ["cpuPercent"] = cpu.Total,
                ["uiCpuPercent"] = cpu.Ui,
            };
            Bench.Log($"  tab switching: median {Bench.Median(switches)} ms, CPU {cpu.Total}% (UI {cpu.Ui}%)");
        }

        await using (var instance = await _b.StartAsync())
        {
            await _b.WaitStartTabAsync(instance, 0);
            await instance.CallAsync("navigate", new { window = 0, tab = 0, url = Sites.AnimationUrl(_b.Server) });
            await instance.WaitForPageAsync(0, 0, Sites.AnimationUrl(_b.Server), TimeSpan.FromSeconds(60));
            await Task.Delay(TimeSpan.FromSeconds(5));
            var visible = await Bench.MeasureAsync(instance, "animation, visible", 20);
            instance.Process!.Refresh();
            ProcessTree.ShowWindow(instance.Process.MainWindowHandle, 6); // SW_MINIMIZE
            await Task.Delay(TimeSpan.FromSeconds(5));
            var minimized = await Bench.MeasureAsync(instance, "animation, minimized", 20);
            ProcessTree.ShowWindow(instance.Process.MainWindowHandle, 9); // SW_RESTORE
            result["animationVisible"] = J(visible);
            result["animationMinimized"] = J(minimized);
        }

        return result;
    }

    /// <summary>Low memory: Windows reports 92% memory in use; the policy unloads idle background tabs one per check.</summary>
    public async Task<JsonObject> LowMemoryAsync()
    {
        await using var instance = await _b.StartAsync();
        await _b.OpenSitesAsync(instance, 8);
        await Task.Delay(TimeSpan.FromSeconds(20));
        var before = await Bench.MeasureAsync(instance, "8 tabs, normal", 20);
        await instance.CallAsync("set-overrides", new { memoryLoad = 92, clockOffsetMinutes = 6 });
        var checks = 0;
        for (; checks < 10; checks++)
        {
            await instance.CallAsync("run-policy", new { window = 0 });
            var tabs = await Bench.TabsAsync(instance);
            if (tabs.Count(t => t!["lifecycle"]!.GetValue<string>() == "Unloaded") >= 7)
            {
                checks++;
                break;
            }
        }

        await Task.Delay(TimeSpan.FromSeconds(10));
        var after = await Bench.MeasureAsync(instance, "8 tabs, under memory pressure", 20);
        var lifecycles = new JsonArray((await Bench.TabsAsync(instance)).Select(t => (JsonNode)t!["lifecycle"]!.GetValue<string>()).ToArray());
        await instance.CallAsync("set-overrides", new { memoryLoad = (int?)null, clockOffsetMinutes = 0 });
        return new JsonObject
        {
            ["before"] = J(before),
            ["after"] = J(after),
            ["policyChecks"] = checks,
            ["lifecycles"] = lifecycles,
            ["freedPrivateMB"] = Math.Round(before.PrivateMB - after.PrivateMB, 1),
        };
    }

    /// <summary>Opening and closing a tab 100 times: does memory, handle or process count grow?</summary>
    public async Task<JsonObject> ChurnAsync(int iterations = 100)
    {
        await using var instance = await _b.StartAsync();
        await _b.OpenSitesAsync(instance, 1);
        await Task.Delay(TimeSpan.FromSeconds(15));
        var points = new JsonArray();
        void Point(int i)
        {
            var s = ProcessTree.Take(instance.Process!.Id, instance.DataDir);
            var gui = ProcessTree.GuiObjects(instance.Process!.Id);
            points.Add(new JsonObject
            {
                ["iteration"] = i,
                ["processes"] = s.Count,
                ["privateMB"] = Math.Round(s.PrivateMB, 1),
                ["uiPrivateMB"] = Math.Round(s.Ui?.PrivateMB ?? 0, 1),
                ["uiHandles"] = s.Ui?.Handles ?? 0,
                ["uiGdi"] = gui.Gdi,
                ["uiUser"] = gui.User,
            });
            Bench.Log($"  churn {i}: {s.Count} processes, private {s.PrivateMB:0} MB, UI {s.Ui?.PrivateMB:0} MB, handles {s.Ui?.Handles}, GDI {gui.Gdi}, USER {gui.User}");
        }

        Point(0);
        var sw = Stopwatch.StartNew();
        var cycle = new List<double>();
        for (var i = 1; i <= iterations; i++)
        {
            var one = Stopwatch.StartNew();
            var site = 2 + i % 10;
            var index = (await instance.CallAsync("new-tab", new { window = 0, url = Sites.SiteUrl(_b.Server, site) }))!.GetValue<int>();
            await _b.WaitLoadedAsync(instance, 0, index, site);
            await instance.CallAsync("close-tab", new { window = 0, tab = index });
            cycle.Add(one.Elapsed.TotalMilliseconds);
            if (i % 20 == 0)
            {
                Point(i);
            }
        }

        var seconds = sw.Elapsed.TotalSeconds;
        await Task.Delay(TimeSpan.FromSeconds(30));
        Point(iterations + 1); // after 30 s of rest
        return new JsonObject
        {
            ["iterations"] = iterations,
            ["seconds"] = Math.Round(seconds, 1),
            ["openLoadCloseMedianMs"] = Bench.Median(cycle),
            ["points"] = points,
        };
    }

    /// <summary>Five tabs left alone; memory and CPU every minute.</summary>
    public async Task<JsonObject> IdleAsync(int minutes)
    {
        await using var instance = await _b.StartAsync();
        await _b.OpenSitesAsync(instance, 5);
        await Task.Delay(TimeSpan.FromSeconds(20));
        var samples = new JsonArray();
        var previous = ProcessTree.Take(instance.Process!.Id, instance.DataDir);
        var cpuTotals = new List<double>();
        var uiCpu = new List<double>();
        for (var minute = 1; minute <= minutes; minute++)
        {
            await Task.Delay(TimeSpan.FromMinutes(1));
            var now = ProcessTree.Take(instance.Process!.Id, instance.DataDir);
            var cpu = ProcessTree.Cpu(previous, now);
            cpuTotals.Add(cpu.Total);
            uiCpu.Add(cpu.Ui);
            var lifecycles = string.Join(",", (await Bench.TabsAsync(instance)).Select(t => t!["lifecycle"]!.GetValue<string>()[0]));
            samples.Add(new JsonObject
            {
                ["minute"] = minute,
                ["processes"] = now.Count,
                ["privateMB"] = Math.Round(now.PrivateMB, 1),
                ["workingSetMB"] = Math.Round(now.WorkingSetMB, 1),
                ["uiPrivateMB"] = Math.Round(now.Ui?.PrivateMB ?? 0, 1),
                ["cpuPercent"] = cpu.Total,
                ["uiCpuPercent"] = cpu.Ui,
                ["tabs"] = lifecycles,
            });
            if (minute % 5 == 0 || minute == 1)
            {
                Bench.Log($"  idle minute {minute}: private {now.PrivateMB:0} MB, CPU {cpu.Total}% (UI {cpu.Ui}%), tabs {lifecycles}");
            }

            previous = now;
        }

        return new JsonObject
        {
            ["minutes"] = minutes,
            ["averageCpuPercent"] = Math.Round(cpuTotals.Average(), 3),
            ["averageUiCpuPercent"] = Math.Round(uiCpu.Average(), 3),
            ["samples"] = samples,
        };
    }

    /// <summary>
    /// A browsing session: every ~10 s an action (navigate the current tab, scroll, open a tab, close a background tab,
    /// switch tab, go back), the same seeded sequence for every build. Memory and CPU every 2 minutes.
    /// </summary>
    public async Task<JsonObject> BrowseAsync(int minutes)
    {
        await using var instance = await _b.StartAsync();
        await _b.OpenSitesAsync(instance, 3);
        var random = new Random(4242);
        var navigations = new List<double>();
        var switches = new List<double>();
        var samples = new JsonArray();
        var actions = 0;
        var end = DateTime.UtcNow + TimeSpan.FromMinutes(minutes);
        var nextSample = DateTime.UtcNow + TimeSpan.FromMinutes(2);
        var previous = ProcessTree.Take(instance.Process!.Id, instance.DataDir);
        while (DateTime.UtcNow < end)
        {
            var tabs = await Bench.TabsAsync(instance);
            var active = tabs.Select((t, i) => (t, i)).First(x => x.t!["active"]!.GetValue<bool>()).i;
            var roll = random.Next(100);
            if (roll < 45)
            {
                var site = 1 + random.Next(12);
                navigations.Add(await _b.NavigateTimedAsync(instance, 0, active, Sites.SiteUrl(_b.Server, site, random.Next(30))));
            }
            else if (roll < 60)
            {
                await instance.EvalAsync(0, active, "window.scrollBy(0, 1500); 1");
            }
            else if (roll < 72 && tabs.Count < 8)
            {
                var site = 1 + random.Next(12);
                var index = (await instance.CallAsync("new-tab", new { window = 0, url = Sites.SiteUrl(_b.Server, site) }))!.GetValue<int>();
                await _b.WaitLoadedAsync(instance, 0, index, site);
            }
            else if (roll < 80 && tabs.Count > 3)
            {
                var victim = Enumerable.Range(0, tabs.Count).Where(i => i != active).ElementAt(random.Next(tabs.Count - 1));
                await instance.CallAsync("close-tab", new { window = 0, tab = victim });
            }
            else if (roll < 95)
            {
                switches.Add(await Bench.SwitchTimedAsync(instance, 0, random.Next(tabs.Count)));
            }
            else
            {
                await instance.EvalAsync(0, active, "history.back(); 1");
                await Task.Delay(2000);
            }

            actions++;
            if (DateTime.UtcNow >= nextSample)
            {
                var now = ProcessTree.Take(instance.Process!.Id, instance.DataDir);
                var cpu = ProcessTree.Cpu(previous, now);
                samples.Add(new JsonObject
                {
                    ["minute"] = Math.Round((now.Time - (end - TimeSpan.FromMinutes(minutes))).TotalMinutes, 1),
                    ["tabs"] = tabs.Count,
                    ["processes"] = now.Count,
                    ["privateMB"] = Math.Round(now.PrivateMB, 1),
                    ["workingSetMB"] = Math.Round(now.WorkingSetMB, 1),
                    ["uiPrivateMB"] = Math.Round(now.Ui?.PrivateMB ?? 0, 1),
                    ["cpuPercent"] = cpu.Total,
                    ["uiCpuPercent"] = cpu.Ui,
                });
                Bench.Log($"  browse {samples.Count * 2} min: {actions} actions, {tabs.Count} tabs, private {now.PrivateMB:0} MB, UI {now.Ui?.PrivateMB:0} MB, CPU {cpu.Total}%");
                previous = now;
                nextSample += TimeSpan.FromMinutes(2);
            }

            await Task.Delay(TimeSpan.FromSeconds(10));
        }

        return new JsonObject
        {
            ["minutes"] = minutes,
            ["actions"] = actions,
            ["navigations"] = navigations.Count,
            ["navigationMedianMs"] = Bench.Median(navigations),
            ["navigationP95Ms"] = Bench.Percentile(navigations, 0.95),
            ["tabSwitchMedianMs"] = Bench.Median(switches),
            ["tabSwitchP95Ms"] = Bench.Percentile(switches, 0.95),
            ["samples"] = samples,
        };
    }
}
