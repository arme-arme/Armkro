using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json.Nodes;

namespace Armchro.Perf;

/// <summary>
/// The filter engine's start paths exactly as the app runs them, for any Armchro.Core.dll (loaded in its own load
/// context with its own data folder): <c>FilterListManager.BuildEngine</c> without a compiled cache (the first start, or
/// after an update), the cache write that follows it, and the start with a matching cache. Each is measured several
/// times on one thread: time, bytes allocated, large-object-heap allocations, garbage collections and their pauses.
/// One more uncached build runs under an in-process listener for the runtime's allocation events (one sample about
/// every 100 KB, with the type of the object that crossed it), which shows which types the allocations come from.
/// </summary>
public static class ParseProfile
{
    private static readonly (string Id, int Category)[] Lists = { ("easylist", 0), ("easyprivacy", 1), ("urlhaus", 2), ("phishing", 2) };

    public static JsonObject Run(string coreDll, string fixture, int repeats)
    {
        var root = Path.Combine(Path.GetTempPath(), "armchro-parse-profile-" + Guid.NewGuid().ToString("N")[..8]);
        var lists = Path.Combine(root, "FilterLists");
        Directory.CreateDirectory(lists);
        foreach (var (id, _) in Lists)
        {
            File.Copy(Path.Combine(fixture, id + ".txt"), Path.Combine(lists, id + ".txt"));
        }

        try
        {
            var context = new AssemblyLoadContext("parse-" + Guid.NewGuid().ToString("N")[..6]);
            var asm = context.LoadFromAssemblyPath(Path.GetFullPath(coreDll));
            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            asm.GetType("Armchro.Core.AppPaths", true)!.GetMethod("SetRoot")!.Invoke(null, new object[] { root });
            var managerType = asm.GetType("Armchro.Core.Privacy.FilterListManager", true)!;
            var build = managerType.GetMethod("BuildEngine", flags)!;
            var cacheFile = (string)managerType.GetProperty("CompiledCacheFile")!.GetValue(null)!;

            object NewManager()
            {
                var settings = Activator.CreateInstance(asm.GetType("Armchro.Core.Settings.AppSettings", true)!)!;
                settings.GetType().GetMethod("Normalize")!.Invoke(settings, null);
                foreach (var list in (System.Collections.IEnumerable)settings.GetType().GetProperty("FilterLists")!.GetValue(settings)!)
                {
                    var id = (string)list.GetType().GetProperty("Id")!.GetValue(list)!;
                    if (Lists.Any(l => l.Id == id))
                    {
                        list.GetType().GetProperty("Enabled")!.SetValue(list, true);
                    }
                }

                return Activator.CreateInstance(managerType, flags, null, new object?[] { settings, (Action)(() => { }), null }, null)!;
            }

            // (engine, write action) from BuildEngine; ValueTuple fields Item1/Item2.
            (object Engine, Action? Write) Build(object manager)
            {
                var tuple = build.Invoke(manager, null)!;
                return (tuple.GetType().GetField("Item1")!.GetValue(tuple)!, (Action?)tuple.GetType().GetField("Item2")!.GetValue(tuple));
            }

            // Warm-up (run-time compilation), then the measured repeats.
            File.Delete(cacheFile);
            Build(NewManager()).Write?.Invoke();
            var uncached = new List<Stage>();
            var save = new List<Stage>();
            var cached = new List<Stage>();
            object? lastEngine = null;
            for (var i = 0; i < repeats; i++)
            {
                File.Delete(cacheFile);
                var manager = NewManager();
                Action? write = null;
                uncached.Add(Stage.Measure(() =>
                {
                    var built = Build(manager);
                    write = built.Write;
                    lastEngine = built.Engine;
                }));
                save.Add(Stage.Measure(() => write!.Invoke()));
                var loadManager = NewManager();
                cached.Add(Stage.Measure(() => lastEngine = Build(loadManager).Engine));
            }

            // Memory the engine keeps (after a full collection), for the cached and the uncached engine.
            lastEngine = null;
            var before = GC.GetTotalMemory(true);
            lastEngine = Build(NewManager()).Engine;
            var cachedRetainedMB = (GC.GetTotalMemory(true) - before) / 1048576.0;
            lastEngine = null;
            File.Delete(cacheFile);
            before = GC.GetTotalMemory(true);
            lastEngine = Build(NewManager()).Engine;
            var uncachedRetainedMB = (GC.GetTotalMemory(true) - before) / 1048576.0;
            var rules = (int)lastEngine.GetType().GetProperty("NetworkRuleCount")!.GetValue(lastEngine)!;
            var cosmetic = (int)lastEngine.GetType().GetProperty("CosmeticRuleCount")!.GetValue(lastEngine)!;
            lastEngine = null;

            // Allocation profile of one more uncached build.
            File.Delete(cacheFile);
            var profileManager = NewManager();
            JsonObject types;
            using (var listener = new AllocationListener())
            {
                Thread.Sleep(500);
                listener.Start();
                Build(profileManager);
                listener.Stop();
                Thread.Sleep(2000); // the runtime delivers events with a short delay
                types = listener.Summary(15);
            }

            return new JsonObject
            {
                ["coreDll"] = coreDll,
                ["networkRules"] = rules,
                ["cosmeticRules"] = cosmetic,
                ["repeats"] = repeats,
                ["uncachedBuild"] = Stage.Median(uncached),
                ["cacheWrite"] = Stage.Median(save),
                ["cachedLoad"] = Stage.Median(cached),
                ["uncachedEngineRetainedMB"] = Math.Round(uncachedRetainedMB, 1),
                ["cachedEngineRetainedMB"] = Math.Round(cachedRetainedMB, 1),
                ["cacheFileKB"] = new FileInfo(cacheFile).Exists ? new FileInfo(cacheFile).Length / 1024 : 0,
                ["uncachedAllocationsByType"] = types,
            };
        }
        finally
        {
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException)
            {
            }
        }
    }

    private sealed record Stage(double Ms, double AllocatedMB, int Gen0, int Gen1, int Gen2, double PauseMs)
    {
        public static Stage Measure(Action action)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var gen0 = GC.CollectionCount(0);
            var gen1 = GC.CollectionCount(1);
            var gen2 = GC.CollectionCount(2);
            var pause = GC.GetTotalPauseDuration();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var sw = Stopwatch.StartNew();
            action();
            var ms = sw.Elapsed.TotalMilliseconds;
            return new Stage(ms, (GC.GetAllocatedBytesForCurrentThread() - allocated) / 1048576.0,
                GC.CollectionCount(0) - gen0, GC.CollectionCount(1) - gen1, GC.CollectionCount(2) - gen2,
                (GC.GetTotalPauseDuration() - pause).TotalMilliseconds);
        }

        public static JsonObject Median(List<Stage> stages)
        {
            double M(Func<Stage, double> f) => Bench.Median(stages.Select(f));
            return new JsonObject
            {
                ["ms"] = Math.Round(M(s => s.Ms)),
                ["msAll"] = new JsonArray(stages.Select(s => (JsonNode)Math.Round(s.Ms)).ToArray()),
                ["allocatedMB"] = Math.Round(M(s => s.AllocatedMB), 1),
                ["gen0"] = M(s => s.Gen0),
                ["gen1"] = M(s => s.Gen1),
                ["gen2"] = M(s => s.Gen2),
                ["gcPauseMs"] = Math.Round(M(s => s.PauseMs), 1),
            };
        }
    }

    /// <summary>The runtime's GCAllocationTick events (GC keyword, verbose), summed by type and by heap.</summary>
    private sealed class AllocationListener : EventListener
    {
        private readonly Dictionary<string, long> _byType = new();
        private long _small;
        private long _large;
        private long _pinned;
        private volatile bool _on;

        public void Start() => _on = true;

        public void Stop() => _on = false;

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
            {
                EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x1);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (!_on || e.EventName is null || !e.EventName.StartsWith("GCAllocationTick", StringComparison.Ordinal) || e.PayloadNames is null)
            {
                return;
            }

            long amount = 0;
            uint kind = 0;
            var type = "?";
            for (var i = 0; i < e.PayloadNames.Count; i++)
            {
                switch (e.PayloadNames[i])
                {
                    case "AllocationAmount64":
                        amount = Convert.ToInt64(e.Payload![i]);
                        break;
                    case "AllocationKind":
                        kind = Convert.ToUInt32(e.Payload![i]);
                        break;
                    case "TypeName":
                        type = e.Payload![i] as string ?? "?";
                        break;
                }
            }

            lock (_byType)
            {
                _byType[type] = _byType.GetValueOrDefault(type) + amount;
                switch (kind)
                {
                    case 1:
                        _large += amount;
                        break;
                    case 2:
                        _pinned += amount;
                        break;
                    default:
                        _small += amount;
                        break;
                }
            }
        }

        public JsonObject Summary(int top)
        {
            lock (_byType)
            {
                return new JsonObject
                {
                    ["sampledSmallMB"] = Math.Round(_small / 1048576.0, 1),
                    ["sampledLargeObjectHeapMB"] = Math.Round(_large / 1048576.0, 1),
                    ["sampledPinnedMB"] = Math.Round(_pinned / 1048576.0, 1),
                    ["topTypesMB"] = new JsonObject(_byType.OrderByDescending(p => p.Value).Take(top)
                        .Select(p => KeyValuePair.Create(p.Key, (JsonNode?)Math.Round(p.Value / 1048576.0, 1)))),
                };
            }
        }
    }
}
