using System.Diagnostics;
using Armchro.Core.Logging;

namespace Armchro.App.Infrastructure;

/// <summary>
/// Logs how long each startup phase took, measured from the moment Windows created the process,
/// so startup regressions are visible in the log without a profiler.
/// </summary>
public static class StartupTimer
{
    private static readonly DateTime ProcessStart = GetProcessStart();
    private static readonly HashSet<string> Logged = new();

    public static double ElapsedMs => (DateTime.Now - ProcessStart).TotalMilliseconds;

    internal static DateTime ProcessStartUtc => ProcessStart.ToUniversalTime();

    /// <summary>Logs a phase once (later calls with the same name are ignored), optionally with runtime counters.</summary>
    public static void Mark(string phase, bool withRuntime = false)
    {
        lock (Logged)
        {
            if (!Logged.Add(phase))
            {
                return;
            }
        }

        Log.Info($"Startup: {phase} at +{ElapsedMs:0} ms");
#if ARMCHRO_TESTHOOKS
        Testing.StartupTrace.Mark(phase);
#endif
        if (withRuntime)
        {
            LogRuntime(phase);
        }
    }

    /// <summary>
    /// Logs what the .NET runtime did so far (garbage collections and the time all threads were paused for them,
    /// allocated memory, methods compiled at run time). Cheap; written at a few startup milestones.
    /// </summary>
    public static void LogRuntime(string when)
    {
        Log.Info($"Startup runtime {when}: GC {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} (gen0/1/2), " +
                 $"GC pauses {GC.GetTotalPauseDuration().TotalMilliseconds:0} ms, allocated {GC.GetTotalAllocatedBytes() / 1048576} MB, " +
                 $"JIT {System.Runtime.JitInfo.GetCompiledMethodCount()} methods in {System.Runtime.JitInfo.GetCompilationTime().TotalMilliseconds:0} ms, " +
                 $"threads {System.Diagnostics.Process.GetCurrentProcess().Threads.Count}");
    }

    private static DateTime GetProcessStart()
    {
        try
        {
            return Process.GetCurrentProcess().StartTime;
        }
        catch
        {
            return DateTime.Now;
        }
    }
}
