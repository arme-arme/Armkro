using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Armchro.Core.Profiles;
using Armchro.Core.Sessions;
using Armchro.Core.Settings;
using Armchro.Core.Themes;

namespace Armchro.Tests;

/// <summary>
/// 0.4.1 reads and writes the stored files (settings, profiles, sessions, themes, backups) with metadata generated at
/// build time instead of System.Text.Json's reflection. Files must be read and written exactly as before: every test
/// compares <see cref="JsonStore.Options"/> with the same options using only the reflection resolver.
/// </summary>
public sealed class StoredJsonTests
{
    private static readonly JsonSerializerOptions Reflection = new(JsonStore.Options) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    public static TheoryData<Type> StoredTypes => new() { typeof(AppSettings), typeof(BrowserSettings), typeof(ProfileStore), typeof(SessionState), typeof(Theme), typeof(BackupManifest) };

    [Theory]
    [MemberData(nameof(StoredTypes))]
    public void DefaultAndFilledObjects_AreWrittenExactlyAsBefore(Type type)
    {
        foreach (var value in new[] { Activator.CreateInstance(type)!, Fill(type, 0, new Counter())! })
        {
            var expected = JsonSerializer.Serialize(value, type, Reflection);
            Assert.Equal(expected, JsonSerializer.Serialize(value, type, JsonStore.Options));

            // And read back exactly as before.
            Assert.Equal(expected, JsonSerializer.Serialize(JsonSerializer.Deserialize(expected, type, JsonStore.Options), type, Reflection));
        }
    }

    [Theory]
    [MemberData(nameof(StoredTypes))]
    public void UnusualInput_IsReadExactlyAsBefore(Type type)
    {
        var filled = JsonSerializer.Serialize(Fill(type, 0, new Counter()), type, Reflection);
        var inputs = new List<string>
        {
            "{}",
            "{ /* comment */ \"unknownProperty\": [1, {\"x\": null}], }",
            filled,
            filled.Replace("\n", "\n// a comment line\n", StringComparison.Ordinal),
            Mangle(filled),
        };

        foreach (var json in inputs)
        {
            object? expected, actual;
            try
            {
                expected = JsonSerializer.Deserialize(json, type, Reflection);
            }
            catch (JsonException)
            {
                Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize(json, type, JsonStore.Options));
                continue;
            }

            actual = JsonSerializer.Deserialize(json, type, JsonStore.Options);
            Assert.Equal(WithoutNow(JsonSerializer.Serialize(expected, type, Reflection)), WithoutNow(JsonSerializer.Serialize(actual, type, Reflection)));
        }
    }

    /// <summary>Times set to "now" by a property initializer (when the input has none) differ between two reads.</summary>
    private static string WithoutNow(string json)
        => System.Text.RegularExpressions.Regex.Replace(json, "\"(\\d{4}-\\d{2}-\\d{2}T[^\"]+)\"", m =>
            DateTimeOffset.TryParse(m.Groups[1].Value, out var time) && (DateTimeOffset.Now - time).Duration() < TimeSpan.FromMinutes(1) ? "\"now\"" : m.Value);

    [Fact]
    public void JsonStoreHelpers_UseTheGeneratedMetadataForStoredTypes()
    {
        // The point of the change: no reflection-based metadata for these types.
        foreach (var type in new[] { typeof(AppSettings), typeof(BrowserSettings), typeof(ProfileStore), typeof(SessionState), typeof(Theme), typeof(BackupManifest) })
        {
            var info = JsonStore.Options.GetTypeInfo(type);
            Assert.Equal("StoredJsonContext", info.OriginatingResolver?.GetType().Name);
        }
    }

    /// <summary>Numbers as named literals and enums as numbers, nulls instead of values (what older or edited files may hold).</summary>
    private static string Mangle(string json)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
        var toggle = 0;
        void Walk(System.Text.Json.Nodes.JsonNode? n)
        {
            switch (n)
            {
                case System.Text.Json.Nodes.JsonObject o:
                    foreach (var key in o.Select(p => p.Key).ToList())
                    {
                        var child = o[key];
                        if (child is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<double>(out _) && toggle++ % 3 == 0)
                        {
                            o[key] = "NaN";
                        }
                        else if (child is System.Text.Json.Nodes.JsonValue s && s.TryGetValue<string>(out var text) && toggle++ % 5 == 0)
                        {
                            o[key] = null;
                        }
                        else
                        {
                            Walk(child);
                        }
                    }

                    break;
                case System.Text.Json.Nodes.JsonArray a:
                    foreach (var item in a)
                    {
                        Walk(item);
                    }

                    break;
            }
        }

        Walk(node);
        return node.ToJsonString();
    }

    private sealed class Counter
    {
        public int Next;
    }

    /// <summary>An object with every settable property set to a value that differs from its default.</summary>
    private static object? Fill(Type type, int depth, Counter counter)
    {
        var n = ++counter.Next;
        var underlying = Nullable.GetUnderlyingType(type);
        if (underlying is not null)
        {
            return Fill(underlying, depth, counter);
        }

        if (type == typeof(string))
        {
            return "value-" + n;
        }

        if (type == typeof(bool))
        {
            return true;
        }

        if (type.IsEnum)
        {
            var values = Enum.GetValues(type);
            return values.GetValue(values.Length - 1);
        }

        if (type == typeof(int))
        {
            return 7 + n;
        }

        if (type == typeof(long))
        {
            return 70L + n;
        }

        if (type == typeof(double))
        {
            return 1.5 + n;
        }

        if (type == typeof(float))
        {
            return 2.5f;
        }

        if (type == typeof(byte))
        {
            return (byte)9;
        }

        if (type == typeof(Guid))
        {
            return new Guid(n, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11);
        }

        if (type == typeof(DateTime))
        {
            return new DateTime(2026, 12, 5, 10, 11, n % 60, DateTimeKind.Utc);
        }

        if (type == typeof(DateTimeOffset))
        {
            return new DateTimeOffset(2026, 12, 5, 10, 11, n % 60, TimeSpan.FromHours(1));
        }

        if (type == typeof(TimeSpan))
        {
            return TimeSpan.FromMinutes(n);
        }

        if (depth > 4)
        {
            return null;
        }

        if (type.IsArray)
        {
            var element = type.GetElementType()!;
            var array = Array.CreateInstance(element, 2);
            array.SetValue(Fill(element, depth + 1, counter), 0);
            array.SetValue(Fill(element, depth + 1, counter), 1);
            return array;
        }

        if (type.IsGenericType && type.GetGenericArguments() is { Length: 2 } kv && typeof(IDictionary).IsAssignableFrom(type))
        {
            var dictionary = (IDictionary)Activator.CreateInstance(type)!;
            for (var i = 0; i < 2; i++)
            {
                dictionary[Fill(kv[0], depth + 1, counter)!] = Fill(kv[1], depth + 1, counter);
            }

            return dictionary;
        }

        if (type.IsGenericType && type.GetGenericArguments() is { Length: 1 } one && typeof(IEnumerable).IsAssignableFrom(type))
        {
            var concrete = type.IsInterface ? typeof(List<>).MakeGenericType(one[0]) : type;
            var collection = Activator.CreateInstance(concrete)!;
            var add = concrete.GetMethod("Add")!;
            add.Invoke(collection, new[] { Fill(one[0], depth + 1, counter) });
            add.Invoke(collection, new[] { Fill(one[0], depth + 1, counter) });
            return collection;
        }

        if (type.GetConstructor(Type.EmptyTypes) is null)
        {
            return null;
        }

        var value = Activator.CreateInstance(type)!;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            if (property.SetMethod is { IsPublic: true })
            {
                property.SetValue(value, Fill(property.PropertyType, depth + 1, counter));
            }
            else if (property.GetValue(value) is IList list && property.PropertyType.IsGenericType)
            {
                list.Add(Fill(property.PropertyType.GetGenericArguments()[0], depth + 1, counter));
            }
        }

        return value;
    }
}
