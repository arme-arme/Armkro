using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Armchro.E2E.Infrastructure;

namespace Armchro.Perf;

/// <summary>
/// Checks in the running app that each of the four real lists still blocks what it lists: on a first start (engine
/// parsed from the lists) and on the next start of the same data folder (0.4.0: engine loaded from the compiled cache).
/// Samples are taken at random (fixed seed) from the fixture lists: ad and tracker hosts as images, URLhaus and
/// phishing hosts and host+path rules as images and as page navigations (which must show the warning page).
/// Every host name is resolved to the local test server (--host-resolver-rules), so a request that is not blocked
/// reaches that server instead of the internet: nothing leaves the PC.
/// </summary>
public static class ProtectionCheck
{
    private sealed record Sample(string List, string Kind, string Url);

    /// <param name="noLists">Negative control: without the four lists the same requests must reach the test server.</param>
    public static async Task<JsonObject> RunAsync(string exe, string fixture, int perKind, bool noLists = false)
    {
        await using var server = new TestServer();
        var samples = Samples(fixture, perKind);
        var bench = new Bench(exe, fixture, server) { NoLists = noLists };
        bench.ExtraEnvironment["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS"] = $"--host-resolver-rules=\"MAP * 127.0.0.1:{server.Port}\"";
        foreach (var group in samples.GroupBy(s => s.List))
        {
            var images = string.Concat(group.Select(s => $"<img src=\"{s.Url}\">\n"));
            server.Html("/check-" + group.Key, $"<!doctype html><title>{group.Key}</title>\n{images}<img src=\"{server.Url("ok.localhost", "/done.gif?" + group.Key)}\">");
        }

        await using var instance = await bench.StartAsync();
        var result = new JsonObject { ["samplesPerKind"] = perKind };
        foreach (var start in noLists ? new[] { "firstStart" } : new[] { "firstStart", "nextStart" })
        {
            if (start == "nextStart")
            {
                await instance.ShutdownAsync();
                await instance.StartAndConnectAsync();
            }

            await bench.WaitStartTabAsync(instance, 0);
            await ArmchroInstance.WaitAsync(async () => (await instance.CallAsync("filters", new { window = 0 }))!["fullReady"]!.GetValue<bool>(), "the full lists are active", TimeSpan.FromSeconds(60));
            var lists = new JsonObject();
            foreach (var group in samples.GroupBy(s => s.List))
            {
                lists[group.Key] = await CheckListAsync(instance, server, group.Key, group.ToList(), noLists ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(15));
            }

            var log = instance.ReadLog();
            result[start] = new JsonObject
            {
                ["engineFromCompiledCache"] = log.Contains("Filter engine loaded from the compiled cache.", StringComparison.Ordinal),
                ["lists"] = lists,
            };
            Bench.Log($"{start}: " + lists.ToJsonString());
        }

        return result;
    }

    private static async Task<JsonObject> CheckListAsync(ArmchroInstance instance, TestServer server, string list, List<Sample> samples, TimeSpan warningTimeout)
    {
        // As page resources: every listed address must be blocked before it is requested.
        var page = server.Url("check.localhost", "/check-" + list);
        await instance.CallAsync("navigate", new { window = 0, tab = 0, url = page });
        try
        {
            await instance.WaitForPageAsync(0, 0, page, TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException)
        {
            Bench.Log("tab state: " + (await instance.TabAsync(0, 0)).ToJsonString());
            Bench.Log(await instance.DiagnoseAsync());
            throw;
        }
        await ArmchroInstance.WaitAsync(() => Task.FromResult(server.Requests.Any(r => r.PathAndQuery == "/done.gif?" + list)), "the page's last image", TimeSpan.FromSeconds(30));
        await Task.Delay(1500);
        var blocked = (await instance.TabAsync(0, 0))["blocked"]!.GetValue<int>();
        var sampleHosts = samples.Select(s => new Uri(s.Url).Host).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var reached = server.Requests.Where(r => sampleHosts.Contains(r.Host)).Select(r => r.Host + r.PathAndQuery).Distinct().ToList();

        // As pages: the malicious lists must stop the navigation and show the warning page.
        var navigations = 0;
        var warnings = 0;
        var listNames = new HashSet<string>();
        if (list is "urlhaus" or "phishing")
        {
            foreach (var sample in samples.Where((_, i) => i % 2 == 0))
            {
                navigations++;
                await instance.CallAsync("navigate", new { window = 0, tab = 0, url = sample.Url });
                try
                {
                    // The warning page for exactly this address (the tab may still show the previous one).
                    var expected = new Uri(sample.Url).AbsoluteUri;
                    string? url = null;
                    await ArmchroInstance.WaitAsync(async () =>
                    {
                        url = (await instance.TabAsync(0, 0))["url"]!.GetValue<string>();
                        return url.StartsWith("https://app.armchro.internal/warning.html", StringComparison.Ordinal)
                            && Regex.Match(url, "[?&]url=([^&]*)") is { Success: true } blocked
                            && (Uri.UnescapeDataString(blocked.Groups[1].Value) is var shown) && (shown == sample.Url || shown == expected);
                    }, "the warning page for " + sample.Url, warningTimeout);
                    warnings++;
                    if (Regex.Match(url!, "[?&]list=([^&]*)") is { Success: true } m)
                    {
                        listNames.Add(Uri.UnescapeDataString(m.Groups[1].Value));
                    }
                }
                catch (TimeoutException)
                {
                    Bench.Log($"  no warning page for {sample.Url}");
                }
            }

            reached = server.Requests.Where(r => sampleHosts.Contains(r.Host)).Select(r => r.Host + r.PathAndQuery).Distinct().ToList();
        }

        return new JsonObject
        {
            ["resources"] = samples.Count,
            ["resourcesBlocked"] = blocked,
            ["byKind"] = new JsonObject(samples.GroupBy(s => s.Kind).Select(g => KeyValuePair.Create(g.Key, (JsonNode?)g.Count()))),
            ["navigations"] = navigations,
            ["warningPagesShown"] = warnings,
            ["warningListNames"] = new JsonArray(listNames.Select(n => (JsonNode)n).ToArray()),
            ["requestsThatReachedTheServer"] = new JsonArray(reached.Select(r => (JsonNode)r).ToArray()),
        };
    }

    /// <summary>Random samples (fixed seed) of the rules that name an address directly.</summary>
    private static List<Sample> Samples(string fixture, int perKind)
    {
        var random = new Random(4242);
        var samples = new List<Sample>();
        List<string> Pick(IEnumerable<string> lines) => lines.OrderBy(_ => random.Next()).Take(perKind).ToList();
        var hostRule = new Regex(@"^\|\|([a-z0-9.-]+)\^$");
        var domain = new Regex(@"^[a-z0-9][a-z0-9.-]*\.[a-z]{2,}$");
        var pathRule = new Regex(@"^\|\|([a-z0-9.-]+)(/[^$^*|]*)\^\$all$");
        foreach (var (list, file) in new[] { ("easylist", "easylist"), ("easyprivacy", "easyprivacy") })
        {
            foreach (var line in Pick(File.ReadLines(Path.Combine(fixture, file + ".txt")).Where(l => hostRule.IsMatch(l))))
            {
                samples.Add(new Sample(list, "host", $"http://{hostRule.Match(line).Groups[1].Value}/banner.gif?{Guid.NewGuid():N}"));
            }
        }

        foreach (var list in new[] { "urlhaus", "phishing" })
        {
            var lines = File.ReadAllLines(Path.Combine(fixture, list + ".txt"));
            foreach (var line in Pick(lines.Where(l => domain.IsMatch(l))))
            {
                samples.Add(new Sample(list, "host", $"http://{line}/index.html"));
            }

            foreach (var line in Pick(lines.Where(l => pathRule.IsMatch(l))))
            {
                var m = pathRule.Match(line);
                samples.Add(new Sample(list, "host+path", $"http://{m.Groups[1].Value}{m.Groups[2].Value}"));
            }
        }

        return samples;
    }
}
