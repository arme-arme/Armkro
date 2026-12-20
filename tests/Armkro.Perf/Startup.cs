using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Armkro.Core.Sessions;
using Armkro.Core.Settings;
using Armkro.E2E.Infrastructure;

namespace Armkro.Perf;

/// <summary>
/// Startup of any build (release builds have no automation pipe): time until the main window exists, the
/// application's own startup phases from its log, and memory shortly after. "Cold" is the first start with a new
/// data folder (new profile database and engine profile; the operating system's file cache cannot be emptied
/// without administrator rights, so binaries may still be cached). "Warm" repeats starts with the same data folder.
/// </summary>
public static partial class Startup
{
    public static async Task<JsonObject> RunAsync(Bench bench, string exe, int cold, int warm, int restore, int update = 0)
    {
        var url = Sites.SiteUrl(bench.Server, 1);
        var result = new JsonObject();

        // One unmeasured start first: the first launch of a newly written exe is held up by the antivirus scan before
        // the process exists (measured: up to 5 s for the 150 MB file), which is not Armkro's startup time.
        var prime = ArmkroInstance.Create(seed => bench.Configure(seed, StartupBehavior.OpenNewTab));
        await OnceAsync(exe, prime, url, bench);
        await prime.DisposeAsync();

        var coldRuns = new JsonArray();
        for (var i = 0; i < cold; i++)
        {
            var instance = ArmkroInstance.Create(seed => bench.Configure(seed, StartupBehavior.OpenNewTab));
            coldRuns.Add(await OnceAsync(exe, instance, url, bench));
            await instance.DisposeAsync();
        }

        result["cold"] = coldRuns;

        var warmInstance = ArmkroInstance.Create(seed => bench.Configure(seed, StartupBehavior.OpenNewTab));
        await OnceAsync(exe, warmInstance, url, bench); // prime: profile, database and engine profile exist afterwards
        var warmRuns = new JsonArray();
        for (var i = 0; i < warm; i++)
        {
            warmRuns.Add(await OnceAsync(exe, warmInstance, url, bench));
        }

        await warmInstance.DisposeAsync();
        result["warm"] = warmRuns;

        var restoreInstance = ArmkroInstance.Create(seed =>
        {
            bench.Configure(seed, StartupBehavior.RestoreSession);
            seed.Sessions[ArmkroInstance.ProfileA] = new SessionState
            {
                Windows =
                {
                    new WindowSession
                    {
                        Tabs = Enumerable.Range(1, 5).Select(s => new TabSession { Url = Sites.SiteUrl(bench.Server, s), Title = "Site " + s }).ToList(),
                        ActiveIndex = 0,
                    },
                },
            };
        });
        await OnceAsync(exe, restoreInstance, null, bench); // prime
        var restoreRuns = new JsonArray();
        for (var i = 0; i < restore; i++)
        {
            restoreRuns.Add(await OnceAsync(exe, restoreInstance, null, bench));
        }

        await restoreInstance.DisposeAsync();
        result["restore5"] = restoreRuns;

        // First start after an update: profile, database and engine profile exist, and so does a compiled filter cache,
        // but its key no longer matches (as after installing another Armkro version), so the lists are parsed.
        var updateRuns = new JsonArray();
        if (update > 0)
        {
            var updateInstance = ArmkroInstance.Create(seed => bench.Configure(seed, StartupBehavior.OpenNewTab));
            await OnceAsync(exe, updateInstance, url, bench); // prime: writes the compiled cache
            for (var i = 0; i < update; i++)
            {
                MakeCacheStale(updateInstance.DataDir);
                updateRuns.Add(await OnceAsync(exe, updateInstance, url, bench));
            }

            await updateInstance.DisposeAsync();
        }

        result["update"] = updateRuns;

        foreach (var kind in new[] { "cold", "warm", "restore5", "update" })
        {
            var runs = result[kind]!.AsArray();
            result[kind + "WindowMedianMs"] = Bench.Median(runs.Select(r => r!["windowMs"]!.GetValue<double>()));
            result[kind + "FirstPageMedianMs"] = Bench.Median(runs.Select(r => r!["marks"]?["first page loaded"]?.GetValue<double>() ?? 0));
            result[kind + "UiPrivateMedianMB"] = Bench.Median(runs.Select(r => r!["uiPrivateMB"]!.GetValue<double>()));
        }

        return result;
    }

    /// <summary>
    /// Changes one character of the key stored in FilterLists\engine.cache (the third field: after the magic string
    /// and the format version), so the next start finds a cache that belongs to other inputs, like after an update.
    /// </summary>
    private static void MakeCacheStale(string dataDir)
    {
        var path = Path.Combine(dataDir, "FilterLists", "engine.cache");
        if (!File.Exists(path))
        {
            throw new InvalidOperationException("No compiled filter cache to make stale: " + path);
        }

        var bytes = File.ReadAllBytes(path);
        using var reader = new BinaryReader(new MemoryStream(bytes));
        reader.ReadString(); // magic
        reader.ReadInt32(); // format version
        var keyLength = reader.Read7BitEncodedInt();
        var keyStart = (int)reader.BaseStream.Position;
        if (keyLength < 1)
        {
            throw new InvalidDataException("Unexpected compiled cache header.");
        }

        bytes[keyStart] = (byte)(bytes[keyStart] == (byte)'0' ? '1' : '0');
        File.WriteAllBytes(path, bytes);
    }

    private static async Task<JsonObject> OnceAsync(string exe, ArmkroInstance instance, string? url, Bench bench)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        if (url is not null)
        {
            psi.ArgumentList.Add(url);
        }

        psi.Environment["ARMKRO_DATA_DIR"] = instance.DataDir;
        psi.Environment["ARMCHRO_DATA_DIR"] = instance.DataDir; // builds from before the rename (0.5.2 and older)
        foreach (var (k, v) in bench.ExtraEnvironment)
        {
            psi.Environment[k] = v;
        }
        var sw = Stopwatch.StartNew();
        using var process = Process.Start(psi)!;
        double windowMs = -1;
        while (sw.Elapsed < TimeSpan.FromSeconds(60) && !process.HasExited)
        {
            process.Refresh();
            if (process.MainWindowHandle != IntPtr.Zero)
            {
                windowMs = sw.Elapsed.TotalMilliseconds;
                break;
            }

            await Task.Delay(10);
        }

        // Wait for the first page (or 30 s), then let things settle before measuring memory.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        Dictionary<string, double> marks = new();
        while (DateTime.UtcNow < deadline)
        {
            marks = Marks(instance, process.Id);
            if (marks.ContainsKey("first page loaded"))
            {
                break;
            }

            await Task.Delay(100);
        }

        await Task.Delay(TimeSpan.FromSeconds(8));
        marks = Marks(instance, process.Id);
        var snapshot = ProcessTree.Take(process.Id, instance.DataDir);
        var run = new JsonObject
        {
            ["windowMs"] = Math.Round(windowMs),
            ["uiPrivateMB"] = Math.Round(snapshot.Ui?.PrivateMB ?? 0, 1),
            ["totalPrivateMB"] = Math.Round(snapshot.PrivateMB, 1),
            ["processes"] = snapshot.Count,
            ["marks"] = new JsonObject(marks.Select(m => KeyValuePair.Create(m.Key, (JsonNode?)m.Value))),
        };
        Bench.Log($"  startup: window {windowMs:0} ms, first page {(marks.TryGetValue("first page loaded", out var fp) ? fp : -1):0} ms, UI {snapshot.Ui?.PrivateMB:0} MB");

        process.CloseMainWindow();
        if (!process.WaitForExit(30000))
        {
            process.Kill();
            throw new TimeoutException("Armkro did not close.");
        }

        await ArmkroInstance.WaitAsync(() => Task.FromResult(instance.EngineProcesses().Count == 0), "engine exit", TimeSpan.FromSeconds(30));
        await Task.Delay(1500);
        return run;
    }

    /// <summary>"Startup: phase at +N ms" lines logged by this process.</summary>
    public static Dictionary<string, double> Marks(ArmkroInstance instance, int pid)
    {
        // A run starts with the OnStartup mark (written before the "starting (pid N)" line); use the run of this pid.
        var segments = new List<List<string>>();
        foreach (var line in instance.ReadLog().Split('\n'))
        {
            if (line.Contains("Startup: .NET runtime and WPF ready", StringComparison.Ordinal) || segments.Count == 0)
            {
                segments.Add(new List<string>());
            }

            segments[^1].Add(line);
        }

        var run = segments.LastOrDefault(s => s.Any(l => l.Contains($"starting (pid {pid})", StringComparison.Ordinal))) ?? new List<string>();
        var marks = new Dictionary<string, double>();
        foreach (var line in run)
        {
            var m = MarkRegex().Match(line);
            if (m.Success)
            {
                marks.TryAdd(m.Groups[1].Value, double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
            }

            var mem = MemoryRegex().Match(line);
            var committed = CommittedRegex().Match(line);
            if (committed.Success)
            {
                marks.TryAdd("managed committed after lists (MB)", double.Parse(committed.Groups[1].Value, CultureInfo.InvariantCulture));
            }

            if (mem.Success)
            {
                marks.TryAdd("ui private after lists (MB)", double.Parse(mem.Groups[1].Value, CultureInfo.InvariantCulture));
                marks.TryAdd("managed heap after lists (MB)", double.Parse(mem.Groups[2].Value, CultureInfo.InvariantCulture));
            }

            var runtime = RuntimeRegex().Match(line);
            if (runtime.Success)
            {
                var at = runtime.Groups[1].Value;
                marks.TryAdd($"GC pauses until {at} (ms)", double.Parse(runtime.Groups[5].Value, CultureInfo.InvariantCulture));
                marks.TryAdd($"allocated until {at} (MB)", double.Parse(runtime.Groups[6].Value, CultureInfo.InvariantCulture));
                marks.TryAdd($"JIT methods until {at}", double.Parse(runtime.Groups[7].Value, CultureInfo.InvariantCulture));
                marks.TryAdd($"JIT time until {at} (ms)", double.Parse(runtime.Groups[8].Value, CultureInfo.InvariantCulture));
            }

            var engine = EngineRegex().Match(line);
            if (engine.Success)
            {
                marks.TryAdd("filter engine rules", double.Parse(engine.Groups[1].Value, CultureInfo.InvariantCulture));
            }
        }

        return marks;
    }

    [GeneratedRegex(@"Startup: (.+) at \+(\d+) ms")]
    private static partial Regex MarkRegex();

    [GeneratedRegex(@"Memory after filter lists loaded: private (\d+) MB.*managed heap (\d+) MB")]
    private static partial Regex MemoryRegex();

    [GeneratedRegex(@"Memory after filter lists loaded: .*committed (\d+) MB")]
    private static partial Regex CommittedRegex();

    [GeneratedRegex(@"Startup runtime (.+?): GC (\d+)/(\d+)/(\d+) \(gen0/1/2\), GC pauses (\d+) ms, allocated (\d+) MB, JIT (\d+) methods in (\d+) ms")]
    private static partial Regex RuntimeRegex();

    [GeneratedRegex(@"Filter engine built: (\d+) network rules")]
    private static partial Regex EngineRegex();
}
