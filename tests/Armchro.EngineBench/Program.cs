using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Armchro.Perf;

// Armchro.EngineBench: the filter engine on any OS.
//   parse-profile --core <Armchro.Core.dll> --fixture <dir> --out <file.json> [--repeats 5]
//   engine-dump   --core <Armchro.Core.dll> --fixture <dir> --out <prefix>
var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
for (var i = 1; i < args.Length - 1; i += 2)
{
    options[args[i].TrimStart('-')] = args[i + 1];
}

string Opt(string name, string? fallback = null) => options.TryGetValue(name, out var v) ? v : fallback ?? throw new ArgumentException("--" + name + " is required");

// Armchro.Core's own dependencies are next to it, not next to this tool.
var coreDir = Path.GetDirectoryName(Path.GetFullPath(Opt("core")))!;
AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
{
    var file = Path.Combine(coreDir, new AssemblyName(e.Name).Name + ".dll");
    return File.Exists(file) ? Assembly.LoadFrom(file) : null;
};

var machine = $"{Environment.ProcessorCount} logical CPUs, {RuntimeInformation.OSDescription}, .NET {Environment.Version}";
switch (args.Length > 0 ? args[0] : "help")
{
    case "parse-profile":
    {
        var result = ParseProfile.Run(Opt("core"), Path.GetFullPath(Opt("fixture")), int.Parse(Opt("repeats", "5")));
        result["machine"] = machine;
        File.WriteAllText(Opt("out"), result.ToJsonString(Bench.Json));
        Console.WriteLine(result.ToJsonString(Bench.Json));
        break;
    }

    case "engine-dump":
    {
        var (fresh, cached) = EngineDump.Run(Opt("core"), Path.GetFullPath(Opt("fixture")), Opt("out"));
        Console.WriteLine($"wrote {fresh} and {cached} ({machine})");
        break;
    }

    default:
        Console.WriteLine("Commands: parse-profile, engine-dump (see Program.cs).");
        break;
}

namespace Armchro.Perf
{
    /// <summary>The parts of the Windows harness's Bench class that the shared engine code uses.</summary>
    public static class Bench
    {
        public static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

        public static double Median(IEnumerable<double> values)
        {
            var list = values.OrderBy(v => v).ToList();
            return list.Count == 0 ? 0 : Math.Round(list.Count % 2 == 1 ? list[list.Count / 2] : (list[list.Count / 2 - 1] + list[list.Count / 2]) / 2, 1);
        }
    }
}
