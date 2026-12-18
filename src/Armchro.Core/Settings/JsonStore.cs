using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Armchro.Core.Logging;

namespace Armchro.Core.Settings;

/// <summary>
/// Safe JSON persistence: atomic writes (temp file + replace) and corruption recovery
/// (a damaged file is set aside and defaults are used instead of crashing).
/// </summary>
public static class JsonStore
{
    public static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            // Window positions use NaN for "not set" (and WPF reports infinite bounds for some maximized
            // windows); a session must still be written instead of failing with an exception.
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            // Build-time metadata for the stored file types (see StoredJsonContext), reflection for anything else.
            TypeInfoResolver = JsonTypeInfoResolver.Combine(StoredJsonContext.Default, new DefaultJsonTypeInfoResolver()),
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public static T Load<T>(string path)
        where T : new()
    {
        if (!File.Exists(path))
        {
            return new T();
        }

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<T>(json, Options) ?? new T();
        }
        catch (Exception ex)
        {
            Log.Error($"Could not read {Path.GetFileName(path)}; using defaults and keeping the damaged copy.", ex);
            try
            {
                File.Copy(path, path + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
            }
            catch
            {
                // ignore
            }

            return new T();
        }
    }

    public static void Save<T>(string path, T value)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(value, Options);
        var temp = path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, path, overwrite: true);
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);

    /// <summary>Deep copy through JSON (used to snapshot settings before editing).</summary>
    public static T Clone<T>(T value)
        where T : new()
        => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Options), Options) ?? new T();
}
