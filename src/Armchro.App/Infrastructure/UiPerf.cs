using System.Diagnostics;

namespace Armchro.App.Infrastructure;

/// <summary>
/// Time spent in Armchro's own handlers on the interface thread (engine events, database writes, timers), per
/// handler, so performance work is based on measurements. Only test builds count anything; in release builds
/// <see cref="Measure"/> returns an empty scope that the JIT removes.
/// </summary>
internal static class UiPerf
{
#if ARMCHRO_TESTHOOKS
    private static readonly object Gate = new();
    private static readonly Dictionary<string, (long Count, long Ticks, long MaxTicks)> Totals = new();

    public static Scope Measure(string name) => new(name, Stopwatch.GetTimestamp());

    public readonly struct Scope : IDisposable
    {
        private readonly string _name;
        private readonly long _start;

        public Scope(string name, long start)
        {
            _name = name;
            _start = start;
        }

        public void Dispose()
        {
            var elapsed = Stopwatch.GetTimestamp() - _start;
            lock (Gate)
            {
                var t = Totals.GetValueOrDefault(_name);
                Totals[_name] = (t.Count + 1, t.Ticks + elapsed, Math.Max(t.MaxTicks, elapsed));
            }
        }
    }

    public static System.Text.Json.Nodes.JsonObject Snapshot(bool reset)
    {
        lock (Gate)
        {
            var result = new System.Text.Json.Nodes.JsonObject();
            foreach (var (name, (count, ticks, max)) in Totals.OrderByDescending(t => t.Value.Ticks))
            {
                result[name] = new System.Text.Json.Nodes.JsonObject
                {
                    ["count"] = count,
                    ["totalMs"] = Math.Round(ticks * 1000.0 / Stopwatch.Frequency, 2),
                    ["maxMs"] = Math.Round(max * 1000.0 / Stopwatch.Frequency, 2),
                };
            }

            if (reset)
            {
                Totals.Clear();
            }

            return result;
        }
    }
#else
    public static Scope Measure(string name) => default;

    public readonly struct Scope : IDisposable
    {
        public void Dispose()
        {
        }
    }
#endif
}
