using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Armchro.Core.Sessions;
using Armchro.E2E.Infrastructure;

namespace Armchro.E2E;

/// <summary>
/// Automatic updates with two real single-file builds (tools/build-update-test.ps1): download, signature check,
/// backup, replacing the program, restarting with the same tabs, and going back. The release comes from a folder
/// instead of GitHub and is signed with a key made for the test.
/// </summary>
[Collection("Armchro")]
public sealed class UpdateTests : IDisposable
{
    private const string A = ArmchroInstance.ProfileA;
    private const long Old = 202601010000, New = 202601010001;

    private readonly string _folder = Directory.CreateTempSubdirectory("armchro-e2e-update-").FullName;
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private string Exe => Path.Combine(_folder, "app", "Armchro.exe");

    private string Release => Path.Combine(_folder, "release");

    private static string Build(string name)
    {
        var exe = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".e2e-update", name, "Armchro.exe"));
        return File.Exists(exe) ? exe : throw new FileNotFoundException("Run tools\\build-update-test.ps1 first: " + exe);
    }

    public void Dispose()
    {
        _key.Dispose();
        for (var i = 0; i < 20; i++)
        {
            try
            {
                Directory.Delete(_folder, true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(500);
            }
        }
    }

    private static string Sha(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private void Publish()
    {
        Directory.CreateDirectory(Release);
        var source = Build("new");
        var package = Path.Combine(Release, "Armchro-9.0.1-win-x64.zip");
        using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            zip.CreateEntryFromFile(source, "Armchro.exe", CompressionLevel.Fastest);
        }

        var manifest = Encoding.UTF8.GetBytes(new JsonObject
        {
            ["product"] = "Armchro", ["platform"] = "win-x64", ["version"] = "9.0.1", ["buildId"] = "9.0.1+test", ["buildNumber"] = New,
            ["package"] = Path.GetFileName(package), ["packageBytes"] = new FileInfo(package).Length, ["packageSha256"] = Sha(package),
            ["exeBytes"] = new FileInfo(source).Length, ["exeSha256"] = Sha(source),
        }.ToJsonString());
        File.WriteAllBytes(Path.Combine(Release, "armchro-win-x64.update.json"), manifest);
        File.WriteAllText(Path.Combine(Release, "armchro-win-x64.update.json.sig"), Convert.ToBase64String(_key.SignData(manifest, HashAlgorithmName.SHA256)));
    }

    private ArmchroInstance Create(TestServer server)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Exe)!);
        File.Copy(Build("old"), Exe, overwrite: true);
        var app = ArmchroInstance.Create(seed => seed.Sessions[A] = new SessionState
        {
            Windows =
            [
                new WindowSession
                {
                    Tabs = new[] { "a", "b" }.Select(n => new TabSession { Url = server.Url("a.localhost", "/page?t=" + n), Title = n }).ToList(),
                },
            ],
        });
        app.Program = Exe;
        var q = _key.ExportParameters(false).Q;
        app.Environment["ARMCHRO_E2E_UPDATE_KEY"] = Convert.ToBase64String([.. q.X!, .. q.Y!]);
        app.Environment["ARMCHRO_E2E_UPDATE_DIR"] = Release;
        return app;
    }

    private static async Task<JsonNode> StateAsync(ArmchroInstance app) => (await app.CallAsync("update-state", new { window = 0 }))!;

    private static async Task AssertRunsAsync(ArmchroInstance app, long build) => Assert.Equal(build, (await StateAsync(app))["buildNumber"]!.GetValue<long>());

    private static async Task<bool> CheckAsync(ArmchroInstance app) => (await app.CallAsync("update-check", new { window = 0 }))!.GetValue<bool>();

    private static async Task<string[]> TabsAsync(ArmchroInstance app)
        => (await app.StateAsync()).AsArray().SelectMany(w => w!["tabs"]!.AsArray())
            .Select(t => t!["url"]!.GetValue<string>() is { Length: > 0 } url ? url : t["pendingUrl"]?.GetValue<string>() ?? string.Empty).Select(u => u[^1..]).ToArray();

    [Fact]
    public async Task Update_IsInstalled_KeepsTabs_AndCanBeUndone()
    {
        Publish();
        await using var server = new TestServer();
        await using var app = Create(server);
        await app.StartAndConnectAsync();
        await AssertRunsAsync(app, Old);
        await app.WaitForPageAsync(0, 0, server.Url("a.localhost", "/page?t=a"));

        // A lasting cookie, as sites use to keep people signed in.
        await app.EvalAsync(0, 0, "fetch('/set-cookie?n=login&v=A').then(r => r.status)");

        Assert.True(await CheckAsync(app));
        Assert.Equal("Ready", (await StateAsync(app))["phase"]!.GetValue<string>());
        Assert.Contains(await app.EventsAsync(), e => e!["kind"]!.GetValue<string>() == "infobar" && e["text"]!.GetValue<string>().Contains("9.0.1 is ready"));
        await app.CallAsync("update-restart", new { window = 0 });
        await app.ReconnectAfterRestartAsync();

        // The new build runs from the same place, with the same tabs and sign-ins, and the old one is kept.
        await AssertRunsAsync(app, New);
        Assert.Equal(Sha(Build("new")), Sha(Exe));
        Assert.Equal(["a", "b"], await TabsAsync(app));
        await app.WaitForPageAsync(0, 0, server.Url("a.localhost", "/page?t=a"));
        Assert.Contains("login=A", (await app.EvalAsync(0, 0, "fetch('/cookies').then(r => r.text())"))!.GetValue<string>());
        var state = await StateAsync(app);
        Assert.Equal(Old, state["previous"]!.GetValue<long>());
        Assert.True(state["previousHasData"]!.GetValue<bool>());
        await ArmchroInstance.WaitAsync(async () => (await StateAsync(app))["confirmed"]!.GetValue<bool>(), "the update counts as good", TimeSpan.FromSeconds(40));
        Assert.False(await CheckAsync(app)); // nothing newer

        // Going back: the old build, today's tabs, and the same update is not offered again.
        await app.CallAsync("new-tab", new { window = 0, url = server.Url("a.localhost", "/page?t=c") });
        await app.WaitForPageAsync(0, 2, server.Url("a.localhost", "/page?t=c"));
        await app.CallAsync("update-go-back", new { window = 0 });
        await app.ReconnectAfterRestartAsync();
        await AssertRunsAsync(app, Old);
        Assert.Equal(Sha(Build("old")), Sha(Exe));
        Assert.Equal(["a", "b", "c"], await TabsAsync(app));
        Assert.False(await CheckAsync(app));
        Assert.DoesNotContain("[ERROR]", app.ReadLog());
    }

    [Fact]
    public async Task UpdateThatCannotStart_IsUndoneByItself()
    {
        Publish();
        await using var server = new TestServer();
        await using var app = Create(server);
        app.Environment["ARMCHRO_E2E_FAIL_BUILD"] = New.ToString();
        await app.StartAndConnectAsync();
        Assert.True(await CheckAsync(app));

        // Closed normally: the update is installed without starting Armchro again.
        await app.ShutdownAsync();
        await ArmchroInstance.WaitAsync(() => Task.FromResult(File.Exists(Path.Combine(app.DataDir, "Updates", "installed.json")) && HelpersRunning() == 0 && Sha(Exe) == Sha(Build("new"))),
            "the update is installed after closing", TimeSpan.FromSeconds(60));
        for (var i = 0; i < 2; i++)
        {
            app.Start();
            Assert.True(app.Process!.WaitForExit(20000));
            Assert.Equal(71, app.Process.ExitCode); // the broken build
        }

        app.Start(); // the third start puts the old build back and opens it
        Assert.True(app.Process!.WaitForExit(20000));
        await app.ReconnectAfterRestartAsync();
        await AssertRunsAsync(app, Old);
        Assert.Equal(["a", "b"], await TabsAsync(app));
        await ArmchroInstance.WaitAsync(async () => (await app.EventsAsync()).Any(e => e!["text"]!.GetValue<string>().Contains("did not start properly")), "Armchro says what happened", TimeSpan.FromSeconds(30));
        Assert.False(await CheckAsync(app)); // not installed again
    }

    [Fact]
    public async Task UpdateThatWasChanged_IsRefused_AndNothingIsInstalled()
    {
        Publish();
        await using var server = new TestServer();
        await using var app = Create(server);
        var package = Directory.GetFiles(Release, "*.zip").Single();
        using (var stream = new FileStream(package, FileMode.Open, FileAccess.ReadWrite))
        {
            stream.Position = stream.Length / 2;
            var b = stream.ReadByte();
            stream.Position--;
            stream.WriteByte((byte)(b ^ 1));
        }

        await app.StartAndConnectAsync();
        Assert.False(await CheckAsync(app));
        Assert.Contains("does not match the signed", (await StateAsync(app))["status"]!.GetValue<string>());

        // A description signed by somebody else is refused before anything is downloaded.
        using (var other = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            var manifest = Path.Combine(Release, "armchro-win-x64.update.json");
            File.WriteAllText(manifest + ".sig", Convert.ToBase64String(other.SignData(File.ReadAllBytes(manifest), HashAlgorithmName.SHA256)));
        }

        Assert.False(await CheckAsync(app));
        Assert.Contains("not signed with Armchro's update key", (await StateAsync(app))["status"]!.GetValue<string>());
        await app.ShutdownAsync();
        Assert.Equal(0, HelpersRunning());
        Assert.Equal(Sha(Build("old")), Sha(Exe));
        Assert.False(Directory.Exists(Path.Combine(app.DataDir, "Updates", "Staged")));
    }

    /// <summary>Armchro processes started from this test's data folder (the update helper runs from there).</summary>
    private static int HelpersRunning() => Process.GetProcessesByName("Armchro").Count(p =>
    {
        try
        {
            return p.MainModule?.FileName.Contains("armchro-e2e", StringComparison.OrdinalIgnoreCase) == true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    });
}
