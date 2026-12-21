using System.Diagnostics;
using Armkro.E2E.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit.Abstractions;

namespace Armkro.E2E;

/// <summary>
/// 0.3.0 release readiness, area 6: a profile created by the previous release (0.2.0) keeps its sign-ins (cookies),
/// site storage, history, settings and open tabs when 0.3.0 opens it, and 0.2.0 can still open the same data after
/// a rollback (install.ps1 -Rollback). Runs the real 0.2.0 release build (dist\Armchro-0.2.0-win-x64).
/// </summary>
[Collection("Armkro")]
public sealed class DataCompatibilityTests(ITestOutputHelper output)
{
    private static readonly string Repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static string OldRelease => Environment.GetEnvironmentVariable("ARMKRO_E2E_OLD_RELEASE")
                                        ?? Path.Combine(Repo, "dist", "Armchro-0.2.0-win-x64", "Armchro.exe"); // released before the rename

    private static Process StartOld(ArmkroInstance app, params string[] args)
    {
        var psi = new ProcessStartInfo(OldRelease) { UseShellExecute = false };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        psi.Environment["ARMKRO_DATA_DIR"] = app.DataDir;
        psi.Environment["ARMCHRO_DATA_DIR"] = app.DataDir; // builds from before the rename (0.5.2 and older)
        return Process.Start(psi)!;
    }

    private static async Task CloseOldAsync(Process old)
    {
        await ArmkroInstance.WaitAsync(() =>
        {
            old.Refresh();
            return Task.FromResult(old.MainWindowHandle != IntPtr.Zero);
        }, "0.2.0 shows its window");
        old.CloseMainWindow(); // what clicking the window's close button does
        Assert.True(old.WaitForExit(30000), "0.2.0 did not exit after its window was closed");
        Assert.Equal(0, old.ExitCode);
    }

    private static long Count(ArmkroInstance app, string sql, string like)
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(app.ProfileDir(ArmkroInstance.ProfileA), "profile.db")};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$p", "%" + like + "%");
        return (long)command.ExecuteScalar()!;
    }

    [Fact]
    public async Task AProfileFrom020_SurvivesTheUpgrade_AndARollbackTo020()
    {
        Assert.True(File.Exists(OldRelease), "the 0.2.0 release build is needed: " + OldRelease);
        await using var server = new TestServer();
        server.Html("/site.html", "<!doctype html><title>site</title><script>"
                                  + "if (!document.cookie.includes('signedin=')) document.cookie = 'signedin=yes-020; max-age=86400; path=/';"
                                  + "if (!localStorage.getItem('draft')) localStorage.setItem('draft', 'saved by 0.2.0');"
                                  + "fetch('/stored?' + encodeURIComponent(document.cookie));</script>");
        await using var app = ArmkroInstance.Create(seed => seed.ProfileSettings[ArmkroInstance.ProfileA].General.HomepageUrl = "https://example.org/kept-across-versions");
        var site = server.Url("a.localhost", "/site.html");
        var later = server.Url("a.localhost", "/site.html?visited-with-030");

        // 0.2.0 signs in (cookie), stores site data, records history and leaves the tab open.
        var old = StartOld(app, site);
        await ArmkroInstance.WaitAsync(() => Task.FromResult(server.RequestsTo("/stored").Any()), "0.2.0 loads the site and stores its data", TimeSpan.FromSeconds(60));
        await Task.Delay(2000);
        await CloseOldAsync(old);
        Assert.True(Count(app, "SELECT COUNT(*) FROM history_urls WHERE url LIKE $p", "/site.html") > 0, "0.2.0 recorded no history");

        // Upgrade: 0.3.0 opens the same data.
        await app.StartAndConnectAsync();
        await app.WaitForPageAsync(0, 0, site, TimeSpan.FromSeconds(45)); // the tab 0.2.0 left open is restored
        Assert.Contains("signedin=yes-020", (await app.EvalAsync(0, 0, "document.cookie"))!.GetValue<string>());
        Assert.Equal("saved by 0.2.0", (await app.EvalAsync(0, 0, "localStorage.getItem('draft')"))!.GetValue<string>());
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = later });
        await app.WaitForPageAsync(0, 0, later);
        await app.ShutdownAsync();
        Assert.Contains("kept-across-versions", File.ReadAllText(Path.Combine(app.ProfileDir(ArmkroInstance.ProfileA), "settings.json")));
        Assert.True(Count(app, "SELECT COUNT(*) FROM history_urls WHERE url LIKE $p", "visited-with-030") > 0);
        Assert.True(Count(app, "SELECT COUNT(*) FROM history_urls WHERE url LIKE $p", "/site.html") > 0, "history from 0.2.0 was lost");

        // Rollback: 0.2.0 opens data written by 0.3.0, restores the tab and still has the sign-in.
        var logBefore = app.ReadLog().Length;
        server.Requests.Clear();
        old = StartOld(app);
        await ArmkroInstance.WaitAsync(() => Task.FromResult(server.RequestsTo("/site.html?visited-with-030").Any() && server.RequestsTo("/stored").Any()),
            "0.2.0 restores the tab saved by 0.3.0", TimeSpan.FromSeconds(60));
        var stored = server.RequestsTo("/stored").Last().PathAndQuery;
        output.WriteLine("cookie seen by 0.2.0 after the rollback: " + Uri.UnescapeDataString(stored));
        Assert.Contains("signedin=yes-020", Uri.UnescapeDataString(stored));
        await Task.Delay(1000);
        await CloseOldAsync(old);

        var rollbackLog = app.ReadLog()[logBefore..];
        output.WriteLine(rollbackLog.Length > 3000 ? rollbackLog[..3000] : rollbackLog);
        Assert.DoesNotContain("[ERROR]", rollbackLog);
        Assert.DoesNotContain("Could not read", rollbackLog);
        Assert.True(Count(app, "SELECT COUNT(*) FROM history_urls WHERE url LIKE $p", "visited-with-030") > 0);
        Assert.Contains("kept-across-versions", File.ReadAllText(Path.Combine(app.ProfileDir(ArmkroInstance.ProfileA), "settings.json")));
    }
}
