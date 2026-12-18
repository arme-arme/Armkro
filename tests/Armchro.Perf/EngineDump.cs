using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;

namespace Armchro.Perf;

/// <summary>
/// Writes everything a filter engine contains, for any Armchro.Core.dll: every field of the engine (the compact host
/// and host+path stores entry by entry, every rule of every index in its stored order, the element-hiding tables and
/// the counters). The engine is built exactly as the app does without a compiled cache (FilterListManager.BuildEngine),
/// and loaded again from the cache that build wrote. Two versions whose dumps are identical contain the same rules in
/// the same order, so they block exactly the same requests: a stronger check than any request sample.
/// </summary>
public static class EngineDump
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly (string Id, int Category)[] Lists = { ("easylist", 0), ("easyprivacy", 1), ("urlhaus", 2), ("phishing", 2) };

    /// <returns>The files written: the freshly built engine and the one loaded from its compiled cache.</returns>
    public static (string Fresh, string Cached) Run(string coreDll, string fixture, string outPrefix)
    {
        var root = Path.Combine(Path.GetTempPath(), "armchro-engine-dump-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(root, "FilterLists"));
        foreach (var (id, _) in Lists)
        {
            File.Copy(Path.Combine(fixture, id + ".txt"), Path.Combine(root, "FilterLists", id + ".txt"));
        }

        try
        {
            var context = new AssemblyLoadContext("dump-" + Guid.NewGuid().ToString("N")[..6]);
            var asm = context.LoadFromAssemblyPath(Path.GetFullPath(coreDll));
            asm.GetType("Armchro.Core.AppPaths", true)!.GetMethod("SetRoot")!.Invoke(null, new object[] { root });
            var managerType = asm.GetType("Armchro.Core.Privacy.FilterListManager", true)!;
            var build = managerType.GetMethod("BuildEngine", All)!;

            object Build()
            {
                var settings = Activator.CreateInstance(asm.GetType("Armchro.Core.Settings.AppSettings", true)!)!;
                settings.GetType().GetMethod("Normalize")!.Invoke(settings, null);
                foreach (var list in (IEnumerable)settings.GetType().GetProperty("FilterLists")!.GetValue(settings)!)
                {
                    if (Lists.Any(l => l.Id == (string)list.GetType().GetProperty("Id")!.GetValue(list)!))
                    {
                        list.GetType().GetProperty("Enabled")!.SetValue(list, true);
                    }
                }

                var manager = Activator.CreateInstance(managerType, All, null, new object?[] { settings, (Action)(() => { }), null }, null)!;
                var tuple = build.Invoke(manager, null)!;
                ((Action?)tuple.GetType().GetField("Item2")!.GetValue(tuple))?.Invoke(); // writes the compiled cache
                return tuple.GetType().GetField("Item1")!.GetValue(tuple)!;
            }

            var fresh = outPrefix + "-fresh.txt";
            var cached = outPrefix + "-cached.txt";
            Write(Build(), fresh);
            Write(Build(), cached); // the cache written by the first build
            return (fresh, cached);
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

    private static void Write(object engine, string file)
    {
        using var writer = new StreamWriter(file, false, new UTF8Encoding(false));
        foreach (var field in engine.GetType().GetFields(All).Where(f => !f.IsStatic).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            writer.WriteLine("## " + field.Name);
            Dump(writer, field.GetValue(engine), "  ");
        }
    }

    private static void Dump(TextWriter w, object? value, string indent)
    {
        switch (value)
        {
            case null:
                w.WriteLine(indent + "null");
                return;
            case string s:
                w.WriteLine(indent + s);
                return;
            case byte[] bytes:
                w.WriteLine(indent + "bytes " + bytes.Length + " " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
                return;
            case int[] ints:
                w.WriteLine(indent + "ints " + ints.Length + " " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(ints.AsSpan()))));
                return;
            case IDictionary dictionary:
                w.WriteLine(indent + "dictionary " + dictionary.Count);
                foreach (DictionaryEntry e in dictionary)
                {
                    w.WriteLine(indent + "[" + e.Key + "]");
                    Dump(w, e.Value, indent + "  ");
                }

                return;
            case IEnumerable sequence when value.GetType().Namespace?.StartsWith("System", StringComparison.Ordinal) == true:
                var items = sequence.Cast<object?>().ToList();
                w.WriteLine(indent + "sequence " + items.Count);
                foreach (var item in items)
                {
                    Dump(w, item, indent + "  ");
                }

                return;
        }

        var type = value.GetType();
        if (type.IsPrimitive || type.IsEnum || value is decimal)
        {
            w.WriteLine(indent + value);
            return;
        }

        if (type.Name == "NetworkFilter")
        {
            // The rule text plus everything parsed from it.
            var parts = type.GetProperties(All).Where(p => p.GetIndexParameters().Length == 0).OrderBy(p => p.Name, StringComparer.Ordinal)
                .Select(p => p.Name + "=" + Text(p.GetValue(value)))
                .Concat(type.GetFields(All).Where(f => !f.IsStatic && !f.Name.Contains("k__BackingField", StringComparison.Ordinal)).OrderBy(f => f.Name, StringComparer.Ordinal)
                    .Select(f => f.Name + "=" + Text(f.GetValue(value))));
            w.WriteLine(indent + string.Join(" | ", parts));
            return;
        }

        // Anything else (compact stores, element-hiding tables, records): every field, recursively.
        w.WriteLine(indent + type.Name);
        foreach (var field in type.GetFields(All).Where(f => !f.IsStatic).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            if (field.FieldType.Name.StartsWith("AlternateLookup", StringComparison.Ordinal) || field.Name == "_slots")
            {
                continue; // a view of another field; a hash table built from per-process string hash codes
            }

            w.WriteLine(indent + "  ." + field.Name);
            Dump(w, field.GetValue(value), indent + "    ");
        }
    }

    private static string Text(object? value) => value switch
    {
        null => "null",
        string s => s,
        IEnumerable e => "[" + string.Join(",", e.Cast<object?>().Select(Text)) + "]",
        _ => value.ToString() ?? string.Empty,
    };
}
