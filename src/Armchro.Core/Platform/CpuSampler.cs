using System.Diagnostics;

namespace Armchro.Core.Platform;

public sealed record ProcessSample(int ProcessId, long WorkingSetBytes, long PrivateBytes, double CpuPercent, bool Alive);

/// <summary>
/// Measures memory and CPU usage of processes between successive samples.
/// CPU% is relative to the whole machine (100% = all logical processors busy).
/// </summary>
public sealed class CpuSampler
{
    private readonly Dictionary<int, (TimeSpan Cpu, DateTime At)> _previous = new();

    public ProcessSample Sample(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            process.Refresh();
            var now = DateTime.UtcNow;
            var cpu = process.TotalProcessorTime;
            double percent = 0;
            if (_previous.TryGetValue(processId, out var prev))
            {
                var wall = (now - prev.At).TotalMilliseconds;
                if (wall > 0)
                {
                    percent = (cpu - prev.Cpu).TotalMilliseconds / wall / Environment.ProcessorCount * 100.0;
                }
            }

            _previous[processId] = (cpu, now);
            return new ProcessSample(processId, process.WorkingSet64, process.PrivateMemorySize64, Math.Clamp(percent, 0, 100), true);
        }
        catch (ArgumentException)
        {
            _previous.Remove(processId);
            return new ProcessSample(processId, 0, 0, 0, false);
        }
        catch (InvalidOperationException)
        {
            _previous.Remove(processId);
            return new ProcessSample(processId, 0, 0, 0, false);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new ProcessSample(processId, 0, 0, 0, false);
        }
    }

    /// <summary>Forgets processes not in <paramref name="alive"/>.</summary>
    public void Retain(IEnumerable<int> alive)
    {
        var keep = alive.ToHashSet();
        foreach (var pid in _previous.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            _previous.Remove(pid);
        }
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }
}
