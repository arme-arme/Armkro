using System.Text.Json.Nodes;
using Armchro.E2E.Infrastructure;
using Xunit.Abstractions;

namespace Armchro.E2E;

/// <summary>
/// 0.3.0 release readiness, area 3: deleting profiles when files are in use, when Armchro is interrupted in the
/// middle, and when the list of pending deletions is damaged. Whatever happens, the cleanup of one profile must
/// never touch another profile's data (Armchro's own folder, or the engine's cookies and storage).
/// </summary>
[Collection("Armchro")]
public sealed class ProfileCleanupTests(ITestOutputHelper output)
{
    private const string ProfileC = "e2eprofilec";
    private const string ProfileD = "e2eprofiled";
    private const string ProfileE = "e2eprofilee";

    private static string EngineFolder(ArmchroInstance app, string profile) => Path.Combine(app.DataDir, "Engine", "EBWebView", "WV2Profile_" + profile);

    private static string AppJson(ArmchroInstance app) => File.ReadAllText(Path.Combine(app.DataDir, "app.json"));

    private static JsonArray PendingEngineDeletions(ArmchroInstance app) => JsonNode.Parse(AppJson(app))!["pendingEngineProfileDeletions"]!.AsArray();

    private static async Task<int> OpenProfileAsync(ArmchroInstance app, string profile, string url)
    {
        var index = (await app.CallAsync("open-window", new { profile, urls = new[] { url } }))!.GetValue<int>();
        await app.WaitForPageAsync(index, 0, url);
        return index;
    }

    private static async Task CloseWindowOfAsync(ArmchroInstance app, string profile)
    {
        var state = await app.StateAsync();
        var index = state.AsArray().Select((w, i) => (w, i)).First(x => x.w!["profile"]!.GetValue<string>() == profile).i;
        await app.CallAsync("close-window", new { window = index, force = true });
        await ArmchroInstance.WaitAsync(async () => (await app.StateAsync()).AsArray().All(w => w!["profile"]!.GetValue<string>() != profile), profile + "'s window closes");
    }

    /// <summary>Starts with profile A (otherwise the last used profile opens) and returns A's visible tab.</summary>
    private static async Task<int> StartAsync(ArmchroInstance app, string page)
    {
        await app.StartAndConnectAsync(page, "--profile=" + ArmchroInstance.ProfileA);
        var active = -1;
        await ArmchroInstance.WaitAsync(async () =>
        {
            var window = (await app.StateAsync())[0]!;
            active = window["activeTab"]!.GetValue<int>();
            var tab = window["tabs"]![active]!;
            return window["profile"]!.GetValue<string>() == ArmchroInstance.ProfileA && tab["hasWebView"]!.GetValue<bool>()
                   && !tab["loading"]!.GetValue<bool>() && tab["url"]!.GetValue<string>() == page;
        }, "profile A shows the page");
        return active;
    }

    private static void Junction(string link, string target)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "/c", "mklink", "/J", link, target })
        {
            psi.ArgumentList.Add(a);
        }

        using var p = System.Diagnostics.Process.Start(psi)!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    [Fact]
    public async Task DeferredCleanup_LockedFilesAndInterruptions_NeverTouchAnotherProfile()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create(seed =>
        {
            seed.ExtraProfiles.Add((ProfileC, "Locked"));
            seed.ExtraProfiles.Add((ProfileD, "Linked"));
            seed.ExtraProfiles.Add((ProfileE, "Interrupted"));
        });
        var page = server.Url("a.localhost", "/page?t=cleanup");
        var a = await StartAsync(app, page);

        // Every profile stores a cookie and local storage under the same site.
        foreach (var profile in new[] { ArmchroInstance.ProfileB, ProfileC, ProfileD, ProfileE })
        {
            var w = await OpenProfileAsync(app, profile, page);
            await app.EvalAsync(w, 0, $"document.cookie = 'who={profile}; max-age=3600; path=/'; localStorage.setItem('who', '{profile}'); 'ok'");
        }

        await app.EvalAsync(0, a, "document.cookie = 'who=a; max-age=3600; path=/'; localStorage.setItem('who', 'a'); 'ok'");
        foreach (var profile in new[] { ProfileC, ProfileD, ProfileE })
        {
            await CloseWindowOfAsync(app, profile);
            Assert.True(Directory.Exists(EngineFolder(app, profile)), profile + " has engine data");
        }

        // Links from the profiles about to be deleted into profile B's folders (Armchro's and the engine's).
        File.WriteAllText(Path.Combine(app.ProfileDir(ArmchroInstance.ProfileB), "canary.txt"), "B");
        Directory.CreateDirectory(Path.Combine(EngineFolder(app, ArmchroInstance.ProfileB), "Canary"));
        File.WriteAllText(Path.Combine(EngineFolder(app, ArmchroInstance.ProfileB), "Canary", "canary.txt"), "B");
        Junction(Path.Combine(app.ProfileDir(ProfileD), "link-to-b"), app.ProfileDir(ArmchroInstance.ProfileB));
        Junction(Path.Combine(EngineFolder(app, ProfileD), "link-to-b"), EngineFolder(app, ArmchroInstance.ProfileB));

        // C: another program holds a file in C's folder while C is deleted. D: deleted normally.
        var holderC = new FileStream(Path.Combine(app.ProfileDir(ProfileC), "held-open.txt"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        FileStream? holderCEngine = null;
        try
        {
            var c = (await app.CallAsync("delete-profile", new { window = 0, profile = ProfileC }))!;
            Assert.False(c["complete"]!.GetValue<bool>());
            var d = (await app.CallAsync("delete-profile", new { window = 0, profile = ProfileD }))!;
            Assert.True(d["complete"]!.GetValue<bool>(), d.ToJsonString());
            Assert.False(Directory.Exists(app.ProfileDir(ProfileD)));
            await app.ShutdownAsync();

            // The engine was asked to delete C and D; whatever it left is Armchro's job at the next start. A file in
            // C's engine folder is still held open then (an indexer or backup tool, for example).
            Directory.CreateDirectory(EngineFolder(app, ProfileC));
            holderCEngine = new FileStream(Path.Combine(EngineFolder(app, ProfileC), "held-by-another-program.txt"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            output.WriteLine("after exit: C engine " + Directory.Exists(EngineFolder(app, ProfileC)) + ", D engine " + Directory.Exists(EngineFolder(app, ProfileD)));

            a = await StartAsync(app, page);
            Assert.False(Directory.Exists(EngineFolder(app, ProfileD)), "D's engine data was not removed at the next start");
            Assert.True(Directory.Exists(EngineFolder(app, ProfileC)));
            Assert.Equal(new[] { ProfileC }, PendingEngineDeletions(app).Select(n => n!.GetValue<string>()));
            var store = File.ReadAllText(Path.Combine(app.DataDir, "profiles.json"));
            Assert.Contains(ProfileC, store);
            Assert.DoesNotContain(ProfileD, store);
            await Assert.ThrowsAsync<InvalidOperationException>(() => app.CallAsync("open-window", new { profile = ProfileC, urls = new[] { page } }));

            // B and A are untouched: their files behind the links, their cookies and their storage.
            Assert.Equal("B", File.ReadAllText(Path.Combine(app.ProfileDir(ArmchroInstance.ProfileB), "canary.txt")));
            Assert.Equal("B", File.ReadAllText(Path.Combine(EngineFolder(app, ArmchroInstance.ProfileB), "Canary", "canary.txt")));
            var b = await OpenProfileAsync(app, ArmchroInstance.ProfileB, page);
            Assert.Equal("who=e2eprofileb", (await app.EvalAsync(b, 0, "document.cookie"))!.GetValue<string>());
            Assert.Equal(ArmchroInstance.ProfileB, (await app.EvalAsync(b, 0, "localStorage.getItem('who')"))!.GetValue<string>());
            Assert.Equal("who=a", (await app.EvalAsync(0, a, "document.cookie"))!.GetValue<string>());
            await CloseWindowOfAsync(app, ArmchroInstance.ProfileB);

            // E: Armchro is interrupted (crash, power loss) right after the deletion was recorded.
            app.Environment["ARMCHRO_E2E_EXIT_DURING_PROFILE_DELETION"] = "1";
            await app.ShutdownAsync();
            await StartAsync(app, page);

            try
            {
                await app.CallAsync("delete-profile", new { window = 0, profile = ProfileE });
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException or ObjectDisposedException)
            {
                // the process ended in the middle of the command
            }

            Assert.True(app.Process!.WaitForExit(15000));
            Assert.Equal(70, app.Process.ExitCode);
            Assert.True(Directory.Exists(app.ProfileDir(ProfileE)), "the interruption happened before anything was removed");
            Assert.Contains("\"pendingDeletion\": true", File.ReadAllText(Path.Combine(app.DataDir, "profiles.json")));
            app.Environment.Remove("ARMCHRO_E2E_EXIT_DURING_PROFILE_DELETION");
            await ArmchroInstance.WaitAsync(() => Task.FromResult(app.EngineProcesses().Count == 0), "the engine of the interrupted run exits");
        }
        finally
        {
            holderC.Dispose();
            holderCEngine?.Dispose();
        }

        // Next start, nothing held open any more: C and E are finished, B and A still untouched.
        a = await StartAsync(app, page);
        foreach (var gone in new[] { ProfileC, ProfileD, ProfileE })
        {
            Assert.False(Directory.Exists(app.ProfileDir(gone)), gone + " data folder");
            Assert.False(Directory.Exists(EngineFolder(app, gone)), gone + " engine folder");
            Assert.DoesNotContain(gone, File.ReadAllText(Path.Combine(app.DataDir, "profiles.json")));
        }

        Assert.Empty(PendingEngineDeletions(app));
        var b2 = await OpenProfileAsync(app, ArmchroInstance.ProfileB, page);
        Assert.Equal("who=e2eprofileb", (await app.EvalAsync(b2, 0, "document.cookie"))!.GetValue<string>());
        Assert.Equal("who=a", (await app.EvalAsync(0, a, "document.cookie"))!.GetValue<string>());
        Assert.Equal("B", File.ReadAllText(Path.Combine(EngineFolder(app, ArmchroInstance.ProfileB), "Canary", "canary.txt")));
    }

    /// <summary>A damaged or edited app.json must not make the startup cleanup delete anything that is not a deleted profile's own engine folder.</summary>
    [Fact]
    public async Task DamagedPendingDeletionEntries_DeleteNothingElse()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create(seed =>
            seed.App.PendingEngineProfileDeletions.AddRange([ArmchroInstance.ProfileB, "..\\..\\..\\Profiles", "x\\..\\..\\Canary", ""]));
        var canaries = new[]
        {
            Path.Combine(EngineFolder(app, ArmchroInstance.ProfileB), "canary.txt"), // an existing profile listed by mistake
            Path.Combine(app.DataDir, "Engine", "EBWebView", "Canary", "canary.txt"),
            Path.Combine(app.ProfileDir(ArmchroInstance.ProfileB), "canary.txt"),
        };
        foreach (var canary in canaries)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(canary)!);
            File.WriteAllText(canary, "keep");
        }

        var page = server.Url("a.localhost", "/page?t=damaged");
        var a = await StartAsync(app, page);
        Assert.All(canaries, c => Assert.True(File.Exists(c), c + " was deleted"));
        Assert.Empty(PendingEngineDeletions(app));
        Assert.Contains("listed as deleted but still exists", app.ReadLog());
        Assert.Contains("Ignored an invalid entry", app.ReadLog());
    }
}
