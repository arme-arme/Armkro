using System.Diagnostics;
using System.Text.Json.Nodes;
using Armchro.E2E.Infrastructure;
using Armchro.Perf;

// Armchro performance benchmarks. See docs/PERFORMANCE.md and tools/perf-bench.ps1.
//   prepare-fixture --exe <test build> --fixture <dir>      let Armchro download its four lists once and keep them
//   startup  --exe <any build> --label L --out <dir> --fixture <dir> [--cold 3] [--warm 5] [--restore 3] [--update 0]
//            cold = new data folder (no compiled cache), warm = matching cache, update = cache from other inputs
//   suite    --exe <test build> --label L --out <dir> --fixture <dir> --scenarios tabs,profiles,sleep,cpu,lowmem,churn,idle,browse
//            [--idle-minutes 30] [--browse-minutes 60]
//   filters  --core <Armchro.Core.dll> --label L --out <dir> --fixture <dir>
//   engine-dump --core <Armchro.Core.dll> --label L --out <dir> --fixture <dir>
//            every rule of the engine built from the four lists, fresh and from its cache (EngineDump.cs)
//   parse-profile --core <Armchro.Core.dll> --label L --out <dir> --fixture <dir> [--repeats 5]
//            the app's filter engine start paths (no cache, cache write, cache) with allocations and GC (ParseProfile.cs)
//   protection-check --exe <test build> --label L --out <dir> --fixture <dir> [--samples 20]
//            the four real lists in the running app, first start and next start (see ProtectionCheck.cs)
var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
for (var i = 1; i < args.Length - 1; i += 2)
{
    options[args[i].TrimStart('-')] = args[i + 1];
}

string Opt(string name, string? fallback = null) => options.TryGetValue(name, out var v) ? v : fallback ?? throw new ArgumentException("--" + name + " is required");
var command = args.Length > 0 ? args[0] : "help";
var outDir = options.TryGetValue("out", out var o) ? Directory.CreateDirectory(o).FullName : Directory.GetCurrentDirectory();
var label = Opt("label", "run");
var fixture = Path.GetFullPath(Opt("fixture", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Armchro-dev", "perf", "fixtures")));

void Save(string name, JsonNode node)
{
    var file = Path.Combine(outDir, $"{label}-{name}.json");
    node["label"] = label;
    node["machine"] = $"{Environment.ProcessorCount} logical CPUs, {Environment.OSVersion}";
    node["finished"] = DateTime.Now.ToString("s");
    File.WriteAllText(file, node.ToJsonString(Bench.Json));
    Bench.Log("saved " + file);
}

switch (command)
{
    case "prepare-fixture":
    {
        Environment.SetEnvironmentVariable("ARMCHRO_E2E_EXE", Path.GetFullPath(Opt("exe")));
        await using var instance = ArmchroInstance.Create(seed =>
        {
            foreach (var list in seed.App.FilterLists.Where(l => Bench.FixtureLists.Contains(l.Id)))
            {
                list.Enabled = true; // Armchro downloads them on its first start, as it does for every new user
            }
        });
        await instance.StartAndConnectAsync();
        var files = Bench.FixtureLists.Select(id => Path.Combine(instance.DataDir, "FilterLists", id + ".txt")).ToList();
        await ArmchroInstance.WaitAsync(() => Task.FromResult(files.All(File.Exists)), "the four lists are downloaded", TimeSpan.FromMinutes(5));
        await Task.Delay(3000);
        Directory.CreateDirectory(fixture);
        foreach (var f in files)
        {
            File.Copy(f, Path.Combine(fixture, Path.GetFileName(f)), overwrite: true);
            Bench.Log($"fixture {Path.GetFileName(f)}: {new FileInfo(f).Length / 1024} KB");
        }

        break;
    }

    case "startup":
    {
        await using var server = new TestServer();
        Sites.Register(server);
        var bench = new Bench(Path.GetFullPath(Opt("exe")), fixture, server) { NoLists = Opt("no-lists", "false") == "true" };
        foreach (var pair in Opt("env", string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            bench.ExtraEnvironment[pair[..pair.IndexOf('=')]] = pair[(pair.IndexOf('=') + 1)..];
        }
        Bench.Log($"startup {label}: {bench.Exe}{(bench.NoLists ? " (built-in lists only)" : string.Empty)}");
        var result = await Startup.RunAsync(bench, bench.Exe, int.Parse(Opt("cold", "3")), int.Parse(Opt("warm", "5")), int.Parse(Opt("restore", "3")), int.Parse(Opt("update", "0")));
        Save("startup", result);
        break;
    }

    case "suite":
    {
        await using var server = new TestServer();
        Sites.Register(server);
        var bench = new Bench(Path.GetFullPath(Opt("exe")), fixture, server);
        foreach (var pair in Opt("env", string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            bench.ExtraEnvironment[pair[..pair.IndexOf('=')]] = pair[(pair.IndexOf('=') + 1)..];
        }

        var scenarios = new Scenarios(bench);
        foreach (var name in Opt("scenarios", "tabs,profiles,sleep,cpu,lowmem,churn").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            Bench.Log($"== {label}: {name}");
            var sw = Stopwatch.StartNew();
            JsonObject result;
            switch (name)
            {
                case "tabs":
                    result = new JsonObject
                    {
                        ["tabs1"] = await scenarios.TabsAsync(1),
                        ["tabs5"] = await scenarios.TabsAsync(5),
                        ["tabs10"] = await scenarios.TabsAsync(10),
                    };
                    break;
                case "profiles":
                    result = await scenarios.ProfilesAsync();
                    break;
                case "sleep":
                    result = await scenarios.SleepAsync();
                    break;
                case "cpu":
                    result = await scenarios.CpuAsync();
                    break;
                case "lowmem":
                    result = await scenarios.LowMemoryAsync();
                    break;
                case "churn":
                    result = await scenarios.ChurnAsync(int.Parse(Opt("churn", "100")));
                    break;
                case "idle":
                    result = await scenarios.IdleAsync(int.Parse(Opt("idle-minutes", "30")));
                    break;
                case "browse":
                    result = await scenarios.BrowseAsync(int.Parse(Opt("browse-minutes", "60")));
                    break;
                default:
                    throw new ArgumentException("unknown scenario " + name);
            }

            result["durationSeconds"] = Math.Round(sw.Elapsed.TotalSeconds);
            Save(name, result);
        }

        break;
    }

    case "thread-profile":
    {
        // Which threads of Armchro.exe use CPU while pages load: CPU per thread, grouped by the module the thread started in.
        await using var server = new TestServer();
        Sites.Register(server);
        var bench = new Bench(Path.GetFullPath(Opt("exe")), fixture, server);
        foreach (var pair in Opt("env", string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            bench.ExtraEnvironment[pair[..pair.IndexOf('=')]] = pair[(pair.IndexOf('=') + 1)..];
        }

        await using var instance = await bench.StartAsync();
        await bench.OpenSitesAsync(instance, 1);
        await Task.Delay(5000);
        using var process = Process.GetProcessById(instance.Process!.Id);
        Dictionary<int, (TimeSpan Cpu, string Module)> Sample()
        {
            process.Refresh();
            var modules = process.Modules.Cast<ProcessModule>().Select(m => (Base: (long)m.BaseAddress, End: (long)m.BaseAddress + m.ModuleMemorySize, m.ModuleName)).ToList();
            var map = new Dictionary<int, (TimeSpan, string)>();
            foreach (ProcessThread t in process.Threads)
            {
                try
                {
                    var start = (long)Native.Win32StartAddress(t.Id);
                    var module = modules.FirstOrDefault(m => start >= m.Base && start < m.End).ModuleName ?? $"0x{start:x}";
                    map[t.Id] = (t.TotalProcessorTime, module);
                }
                catch (Exception)
                {
                }
            }

            return map;
        }

        for (var round = 1; round <= 2; round++)
        {
        JsonNode? runtime0 = null;
        try { runtime0 = (await instance.CallAsync("runtime"))?.DeepClone(); } catch (InvalidOperationException) { }
        var before = Sample();
        var sw = Stopwatch.StartNew();
        for (var p = 1; p <= int.Parse(Opt("navigations", "20")); p++)
        {
            await bench.NavigateTimedAsync(instance, 0, 0, Sites.SiteUrl(server, 1, p + round * 100));
        }

        var after = Sample();
        if (runtime0 is not null && await instance.CallAsync("runtime") is { } runtime1)
        {
            Bench.Log($"round {round} runtime: JIT +{runtime1["jitMethods"]!.GetValue<int>() - runtime0["jitMethods"]!.GetValue<int>()} methods +{runtime1["jitMs"]!.GetValue<double>() - runtime0["jitMs"]!.GetValue<double>():0} ms, " +
                      $"GC +{runtime1["gen0"]!.GetValue<int>() - runtime0["gen0"]!.GetValue<int>()}/{runtime1["gen1"]!.GetValue<int>() - runtime0["gen1"]!.GetValue<int>()}/{runtime1["gen2"]!.GetValue<int>() - runtime0["gen2"]!.GetValue<int>()}, " +
                      $"pauses +{runtime1["gcPauseMs"]!.GetValue<double>() - runtime0["gcPauseMs"]!.GetValue<double>():0} ms, allocated +{runtime1["allocatedMB"]!.GetValue<double>() - runtime0["allocatedMB"]!.GetValue<double>():0} MB, heap {runtime1["heapMB"]} MB");
        }
        var seconds = sw.Elapsed.TotalSeconds;
        var rows = after.Select(a => (a.Key, a.Value.Module, Ms: (a.Value.Cpu - (before.TryGetValue(a.Key, out var b) ? b.Cpu : TimeSpan.Zero)).TotalMilliseconds))
            .Where(r => r.Ms > 1).ToList();
        Bench.Log($"{rows.Sum(r => r.Ms):0} ms CPU in Armchro.exe over {seconds:0.0} s:");
        var mainThread = process.Threads.Cast<ProcessThread>().OrderBy(x => x.StartTime).First().Id;
        foreach (var r in rows.OrderByDescending(r => r.Ms).Take(6))
        {
            Bench.Log($"  thread {r.Key,6} {(r.Key == mainThread ? "(main)" : "      ")} {r.Module,-30} {r.Ms,8:0} ms");
        }

        foreach (var g in rows.GroupBy(r => r.Module).OrderByDescending(g => g.Sum(r => r.Ms)))
        {
            Bench.Log($"  {g.Key,-40} {g.Count(),3} threads {g.Sum(r => r.Ms),8:0} ms   (largest thread {g.Max(r => r.Ms):0} ms)");
        }
        }

        break;
    }

    case "protection-check":
    {
        Environment.SetEnvironmentVariable("ARMCHRO_E2E_EXE", Path.GetFullPath(Opt("exe")));
        var noLists = Opt("no-lists", "false") == "true";
        var result = await ProtectionCheck.RunAsync(Path.GetFullPath(Opt("exe")), fixture, int.Parse(Opt("samples", "20")), noLists);
        Save(noLists ? "protection-control" : "protection", result);
        break;
    }

    case "ui-thread":
    {
        // The CPU scenario's browsing step (10 page loads after the same 30 s settle and 60 s idle), repeated in one
        // session, with the interface thread's CPU for each repetition: is a difference between builds real or noise?
        await using var server = new TestServer();
        Sites.Register(server);
        var bench = new Bench(Path.GetFullPath(Opt("exe")), fixture, server);
        foreach (var pair in Opt("env", string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            bench.ExtraEnvironment[pair[..pair.IndexOf('=')]] = pair[(pair.IndexOf('=') + 1)..];
        }

        await using var instance = await bench.StartAsync();
        await bench.OpenSitesAsync(instance, 1);
        await Task.Delay(TimeSpan.FromSeconds(90));
        var main = new JsonArray();
        var other = new JsonArray();
        for (var r = 0; r < int.Parse(Opt("repeats", "8")); r++)
        {
            var a = ProcessTree.Take(instance.Process!.Id, instance.DataDir);
            for (var p = 1; p <= 10; p++)
            {
                await bench.NavigateTimedAsync(instance, 0, 0, Sites.SiteUrl(server, 1, p));
            }

            var b = ProcessTree.Take(instance.Process!.Id, instance.DataDir);
            var threads = ProcessTree.UiThreads(a, b);
            main.Add(threads.MainThread);
            other.Add(threads.OtherThreads);
            Bench.Log($"  repetition {r + 1}: interface thread {threads.MainThread}% of one CPU, other threads {threads.OtherThreads}%");
            await Task.Delay(3000);
        }

        Save("ui-thread", new JsonObject { ["mainThreadPercentOfOneCpu"] = main, ["otherThreadsPercentOfOneCpu"] = other, ["env"] = Opt("env", string.Empty) });
        break;
    }

    case "window-cost":
    {
        // The first main window's XAML load against later windows in the same process (one-time costs).
        await using var server = new TestServer();
        Sites.Register(server);
        var bench = new Bench(Path.GetFullPath(Opt("exe")), fixture, server);
        await using var instance = await bench.StartAsync();
        await bench.WaitStartTabAsync(instance, 0);
        for (var i = 0; i < int.Parse(Opt("windows", "3")); i++)
        {
            await Task.Delay(1500);
            await instance.CallAsync("open-window", new { profile = ArmchroInstance.ProfileA });
            await Task.Delay(1500);
        }

        var runtime = await instance.CallAsync("runtime", new { });
        Bench.Log("window XAML ms: " + runtime!["windowXamlMs"]!.ToJsonString());
        Save("window-cost", new JsonObject { ["windowXamlMs"] = runtime["windowXamlMs"]!.DeepClone() });
        break;
    }

    case "engine-dump":
    {
        var (fresh, cached) = EngineDump.Run(Opt("core"), fixture, Path.Combine(outDir, label + "-engine"));
        Bench.Log($"wrote {fresh} and {cached}");
        break;
    }

    case "parse-profile":
    {
        var result = ParseProfile.Run(Opt("core"), fixture, int.Parse(Opt("repeats", "5")));
        Bench.Log(result.ToJsonString(Bench.Json));
        Save("parse-profile", result);
        break;
    }

    case "filters":
    {
        var corpus = FilterBench.Corpus(fixture);
        File.WriteAllLines(Path.Combine(fixture, "corpus.txt"), corpus.Select(c => $"{c.Url}\t{c.PageHost}\t{c.Type}"));
        var result = FilterBench.Run(Opt("core"), fixture, corpus, Path.Combine(outDir, $"{label}-filter-decisions.txt"));
        Bench.Log(result.ToJsonString());
        Save("filters", result);
        break;
    }

    default:
        Console.WriteLine("Commands: prepare-fixture, startup, suite, filters (see Program.cs).");
        break;
}

internal static class Native
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr OpenThread(int access, bool inherit, int threadId);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    private static extern int NtQueryInformationThread(IntPtr thread, int infoClass, out IntPtr info, int length, IntPtr returned);

    /// <summary>The thread's real start routine (not ntdll's start wrapper).</summary>
    public static IntPtr Win32StartAddress(int threadId)
    {
        var handle = OpenThread(0x0040, false, threadId); // THREAD_QUERY_INFORMATION
        if (handle == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        try
        {
            return NtQueryInformationThread(handle, 9, out var address, IntPtr.Size, IntPtr.Zero) == 0 ? address : IntPtr.Zero; // ThreadQuerySetWin32StartAddress
        }
        finally
        {
            CloseHandle(handle);
        }
    }
}