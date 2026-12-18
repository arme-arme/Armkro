using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;

namespace Armchro.Perf;

/// <summary>One process of an Armchro instance at one moment.</summary>
public sealed record ProcessSample(int Pid, string Role, double PrivateMB, double WorkingSetMB, double PrivateWorkingSetMB, TimeSpan Cpu, int Handles, int Threads)
{
    /// <summary>CPU time per thread (Armchro.exe only); the main (interface) thread is the one started first.</summary>
    public Dictionary<int, (DateTime Start, TimeSpan Cpu)> ThreadCpu { get; init; } = new();
}

/// <summary>All processes of one Armchro instance: Armchro.exe plus the engine processes of its data folder.</summary>
public sealed class Snapshot
{
    public required DateTime Time { get; init; }

    public required List<ProcessSample> Processes { get; init; }

    public double PrivateMB => Processes.Sum(p => p.PrivateMB);

    public double WorkingSetMB => Processes.Sum(p => p.WorkingSetMB);

    public double PrivateWorkingSetMB => Processes.Sum(p => p.PrivateWorkingSetMB);

    public ProcessSample? Ui => Processes.FirstOrDefault(p => p.Role == "ui");

    public int Count => Processes.Count;

    public Dictionary<string, (int Count, double PrivateMB, double WorkingSetMB)> ByRole()
        => Processes.GroupBy(p => RoleGroup(p.Role))
            .ToDictionary(g => g.Key, g => (g.Count(), Math.Round(g.Sum(p => p.PrivateMB), 1), Math.Round(g.Sum(p => p.WorkingSetMB), 1)));

    public static string RoleGroup(string role) => role.StartsWith("utility", StringComparison.Ordinal) ? "utility" : role;
}

public static class ProcessTree
{
    public static Snapshot Take(int uiPid, string dataDir)
    {
        var processes = new List<(int Pid, string Role)> { (uiPid, "ui") };
        using (var searcher = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'msedgewebview2.exe'"))
        {
            foreach (ManagementObject p in searcher.Get())
            {
                var cmd = p["CommandLine"] as string ?? string.Empty;
                if (cmd.Contains(dataDir, StringComparison.OrdinalIgnoreCase))
                {
                    processes.Add((Convert.ToInt32(p["ProcessId"]), Role(cmd)));
                }
            }
        }

        var privateWs = PrivateWorkingSets(processes.Select(p => p.Pid).ToHashSet());
        var samples = new List<ProcessSample>();
        foreach (var (pid, role) in processes)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                samples.Add(new ProcessSample(pid, role,
                    process.PrivateMemorySize64 / 1048576.0,
                    process.WorkingSet64 / 1048576.0,
                    privateWs.TryGetValue(pid, out var pws) ? pws / 1048576.0 : 0,
                    process.TotalProcessorTime,
                    process.HandleCount,
                    process.Threads.Count) { ThreadCpu = role == "ui" ? Threads(process) : new() });
            }
            catch (ArgumentException)
            {
                // exited between the query and now
            }
            catch (InvalidOperationException)
            {
            }
        }

        return new Snapshot { Time = DateTime.UtcNow, Processes = samples };
    }

    private static Dictionary<int, (DateTime, TimeSpan)> Threads(Process process)
    {
        var result = new Dictionary<int, (DateTime, TimeSpan)>();
        foreach (ProcessThread thread in process.Threads)
        {
            try
            {
                result[thread.Id] = (thread.StartTime, thread.TotalProcessorTime);
            }
            catch (Exception)
            {
                // the thread ended meanwhile
            }
        }

        return result;
    }

    /// <summary>CPU of Armchro.exe's interface (main) thread and of its other threads between two snapshots, in % of one logical processor.</summary>
    public static (double MainThread, double OtherThreads) UiThreads(Snapshot a, Snapshot b)
    {
        var before = a.Ui?.ThreadCpu ?? new();
        var after = b.Ui?.ThreadCpu ?? new();
        if (after.Count == 0)
        {
            return (0, 0);
        }

        var seconds = (b.Time - a.Time).TotalSeconds;
        var main = after.OrderBy(t => t.Value.Start).First().Key;
        double mainMs = 0, otherMs = 0;
        foreach (var (id, (_, cpu)) in after)
        {
            var delta = (cpu - (before.TryGetValue(id, out var x) ? x.Cpu : TimeSpan.Zero)).TotalMilliseconds;
            if (id == main)
            {
                mainMs += delta;
            }
            else
            {
                otherMs += delta;
            }
        }

        return (Math.Round(mainMs / 10 / seconds, 2), Math.Round(otherMs / 10 / seconds, 2));
    }

    /// <summary>CPU use of the instance between two snapshots, in percent of all logical processors.</summary>
    public static (double Total, double Ui, Dictionary<string, double> ByRole) Cpu(Snapshot a, Snapshot b)
    {
        var seconds = (b.Time - a.Time).TotalSeconds;
        var cores = Environment.ProcessorCount;
        var byRole = new Dictionary<string, double>();
        double total = 0, ui = 0;
        foreach (var p in b.Processes)
        {
            var before = a.Processes.FirstOrDefault(x => x.Pid == p.Pid);
            var delta = (p.Cpu - (before?.Cpu ?? TimeSpan.Zero)).TotalSeconds;
            if (before is null)
            {
                continue; // started during the interval: its start-up is not idle CPU
            }

            var percent = delta / seconds / cores * 100;
            total += percent;
            if (p.Role == "ui")
            {
                ui = percent;
            }

            var group = Snapshot.RoleGroup(p.Role);
            byRole[group] = byRole.GetValueOrDefault(group) + percent;
        }

        return (Math.Round(total, 3), Math.Round(ui, 3), byRole.ToDictionary(k => k.Key, v => Math.Round(v.Value, 3)));
    }

    public static string Role(string commandLine)
    {
        var type = Arg(commandLine, "--type=");
        if (type is null)
        {
            return "browser";
        }

        if (type == "utility")
        {
            var sub = Arg(commandLine, "--utility-sub-type=") ?? "?";
            return "utility:" + sub.Replace(".mojom.", " ").Replace("Service", string.Empty);
        }

        return type switch
        {
            "gpu-process" => "gpu",
            "crashpad-handler" => "crashpad",
            _ => type,
        };
    }

    private static string? Arg(string commandLine, string name)
    {
        var i = commandLine.IndexOf(name, StringComparison.Ordinal);
        if (i < 0)
        {
            return null;
        }

        i += name.Length;
        var end = commandLine.IndexOfAny(new[] { ' ', '"' }, i);
        return end < 0 ? commandLine[i..] : commandLine[i..end];
    }

    /// <summary>"Working Set - Private" per process (memory only this process uses and that is in RAM now).</summary>
    private static Dictionary<int, long> PrivateWorkingSets(HashSet<int> pids)
    {
        var result = new Dictionary<int, long>();
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT IDProcess, WorkingSetPrivate FROM Win32_PerfRawData_PerfProc_Process");
            foreach (ManagementObject p in searcher.Get())
            {
                var pid = Convert.ToInt32(p["IDProcess"]);
                if (pids.Contains(pid))
                {
                    result[pid] = Convert.ToInt64(p["WorkingSetPrivate"]);
                }
            }
        }
        catch (ManagementException)
        {
            // performance counters unavailable: reported as 0
        }

        return result;
    }

    /// <summary>GDI and USER objects of a process (window/handle leaks show up here).</summary>
    public static (int Gdi, int User) GuiObjects(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return (GetGuiResources(process.Handle, 0), GetGuiResources(process.Handle, 1));
        }
        catch
        {
            return (0, 0);
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetGuiResources(IntPtr hProcess, int uiFlags);

    [DllImport("user32.dll")]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}
