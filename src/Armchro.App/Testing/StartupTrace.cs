#if ARMCHRO_TESTHOOKS
using System.Diagnostics.Tracing;
using System.Globalization;
using System.IO;
using System.Text;

namespace Armchro.App.Testing;

/// <summary>
/// Test builds only (0.4.1 profiling): with ARMCHRO_STARTUP_TRACE=&lt;file&gt;, records every method the .NET runtime
/// compiles at run time during startup (the runtime's MethodJittingStarted / MethodLoadVerbose events), with the
/// startup phase it fell in, and writes them to the file a few seconds after the first page loaded. The startup log
/// only says how many methods were compiled; this says which ones, so the cost can be attributed.
/// </summary>
internal sealed class StartupTrace : EventListener
{
    private static StartupTrace? _instance;
    private readonly string _file;
    private readonly object _lock = new();
    private readonly Dictionary<ulong, (DateTime Start, string Name, uint Thread)> _pending = new();
    private readonly List<(DateTime Start, double Ms, string Name, uint Thread, string Flags)> _done = new();
    private readonly List<(DateTime At, string Phase)> _marks = new();
    private readonly Dictionary<ulong, (DateTime Start, int Depth)> _typeStarts = new();
    private readonly Dictionary<long, int> _typeDepth = new();
    private bool _written;

    private StartupTrace(string file) => _file = file;

    public static void Start()
    {
        var file = Environment.GetEnvironmentVariable("ARMCHRO_STARTUP_TRACE");
        if (!string.IsNullOrWhiteSpace(file))
        {
            _instance = new StartupTrace(file.Replace("{pid}", Environment.ProcessId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// Profiling experiment (ARMCHRO_PROFILE_PREWARM=controls,icon): pays a first-use cost before the main window is
    /// built, so the window's XAML phase shows how much of it that cost was. Never used by release builds.
    /// </summary>
    public static void Prewarm()
    {
        var what = Environment.GetEnvironmentVariable("ARMCHRO_PROFILE_PREWARM") ?? string.Empty;
        if (what.Contains("controls", StringComparison.Ordinal))
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            GC.KeepAlive(new System.Windows.Controls.ComboBox());
            GC.KeepAlive(new System.Windows.Controls.ListBox());
            GC.KeepAlive(new System.Windows.Controls.CheckBox());
            GC.KeepAlive(new System.Windows.Controls.RadioButton());
            GC.KeepAlive(new System.Windows.Controls.Primitives.Popup());
            GC.KeepAlive(new System.Windows.Controls.ProgressBar());
            Core.Logging.Log.Info($"Profiling: hidden-part control types created in {sw.Elapsed.TotalMilliseconds:0.0} ms");
        }

        if (what.Contains("icon", StringComparison.Ordinal))
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Assets/armchro.ico"));
            GC.KeepAlive(icon.PixelWidth);
            Core.Logging.Log.Info($"Profiling: window icon decoded in {sw.Elapsed.TotalMilliseconds:0.0} ms");
        }
    }

    public static void Mark(string phase)
    {
        if (_instance is not { } trace)
        {
            return;
        }

        lock (trace._lock)
        {
            trace._marks.Add((DateTime.UtcNow, phase));
        }

        if (phase == "first page loaded")
        {
            _ = Task.Delay(3000).ContinueWith(_ => trace.Write());
        }
    }

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "Microsoft-Windows-DotNETRuntime")
        {
            EnableEvents(source, EventLevel.Verbose, (EventKeywords)(0x10 | 0x8 | 0x8000000000)); // JIT, loader, type loads
        }
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.EventName is null || e.PayloadNames is null)
        {
            return;
        }

        object? Get(string name)
        {
            var i = e.PayloadNames!.IndexOf(name);
            return i >= 0 ? e.Payload![i] : null;
        }

        var at = e.TimeStamp.ToUniversalTime();
        if (e.EventName == "TypeLoadStart")
        {
            var id = Convert.ToUInt64(Get("TypeLoadStartID"), CultureInfo.InvariantCulture);
            lock (_lock)
            {
                var depth = _typeDepth.GetValueOrDefault(e.OSThreadId);
                _typeDepth[e.OSThreadId] = depth + 1;
                _typeStarts[id] = (at, depth);
            }
        }
        else if (e.EventName == "TypeLoadStop")
        {
            var id = Convert.ToUInt64(Get("TypeLoadStartID"), CultureInfo.InvariantCulture);
            lock (_lock)
            {
                _typeDepth[e.OSThreadId] = Math.Max(0, _typeDepth.GetValueOrDefault(e.OSThreadId) - 1);
                if (_typeStarts.Remove(id, out var started))
                {
                    // Only outermost loads are added up (nested loads are inside them).
                    _done.Add((started.Start, (at - started.Start).TotalMilliseconds, "TYPE " + Get("TypeName"), (uint)e.OSThreadId, started.Depth == 0 ? "type" : "type-nested"));
                }
            }
        }
        else if (e.EventName.StartsWith("AssemblyLoad", StringComparison.Ordinal))
        {
            lock (_lock)
            {
                _done.Add((at, 0, "ASSEMBLY " + Get("FullyQualifiedAssemblyName"), (uint)e.OSThreadId, "assembly"));
            }
        }
        else if (e.EventName.StartsWith("MethodJittingStarted", StringComparison.Ordinal))
        {
            var id = Convert.ToUInt64(Get("MethodID"), CultureInfo.InvariantCulture);
            var name = $"{Get("MethodNamespace")}::{Get("MethodName")}";
            lock (_lock)
            {
                _pending[id] = (at, name, e.OSThreadId > 0 ? (uint)e.OSThreadId : 0);
            }
        }
        else if (e.EventName.StartsWith("MethodLoadVerbose", StringComparison.Ordinal))
        {
            var id = Convert.ToUInt64(Get("MethodID"), CultureInfo.InvariantCulture);
            var flags = Convert.ToUInt32(Get("MethodFlags"), CultureInfo.InvariantCulture);
            lock (_lock)
            {
                if (_pending.Remove(id, out var started))
                {
                    // MethodFlags bits 7-9: optimization tier (1 = minimal opts, 2 = optimized, 3 = quick JIT, 4 = optimized tier 1, 6 = instrumented).
                    _done.Add((started.Start, (at - started.Start).TotalMilliseconds, started.Name, started.Thread, $"tier{(flags >> 7) & 7}"));
                }
            }
        }
    }

    private void Write()
    {
        lock (_lock)
        {
            if (_written)
            {
                return;
            }

            _written = true;
            var start = Infrastructure.StartupTimer.ProcessStartUtc;
            var marks = _marks.OrderBy(m => m.At).ToList();
            string PhaseAt(DateTime at)
            {
                var phase = "before the first mark";
                foreach (var m in marks)
                {
                    if (m.At > at)
                    {
                        break;
                    }

                    phase = "after: " + m.Phase;
                }

                return phase;
            }

            var text = new StringBuilder();
            text.AppendLine("startMs\tms\tthread\ttier\tphase\tmethod");
            foreach (var m in _done.OrderBy(d => d.Start))
            {
                text.Append(((m.Start - start).TotalMilliseconds).ToString("0.0", CultureInfo.InvariantCulture)).Append('\t')
                    .Append(m.Ms.ToString("0.000", CultureInfo.InvariantCulture)).Append('\t').Append(m.Thread).Append('\t').Append(m.Flags).Append('\t')
                    .Append(PhaseAt(m.Start)).Append('\t').AppendLine(m.Name);
            }

            text.AppendLine();
            foreach (var m in marks)
            {
                text.Append("mark\t").Append(((m.At - start).TotalMilliseconds).ToString("0", CultureInfo.InvariantCulture)).Append('\t').AppendLine(m.Phase);
            }

            File.WriteAllText(_file, text.ToString());
        }
    }
}
#endif
