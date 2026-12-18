using System.Text.Json.Nodes;
using Armchro.E2E.Infrastructure;
using Microsoft.Data.Sqlite;

namespace Armchro.E2E;

/// <summary>
/// Area 1: data written in one profile must not be visible in another profile or in a private window:
/// cookies (script and HTTP), localStorage, sessionStorage, IndexedDB, Cache Storage, service workers,
/// site permissions, HTTP authentication, HTTP cache and Armchro's own history.
/// </summary>
[Collection("Armchro")]
public sealed class ProfileIsolationTests
{
    private const string WriteAll = """
        (async () => {
          document.cookie = 'jscookie=SECRET; max-age=3600; path=/';
          await fetch('/set-cookie?n=httpcookie&v=SECRET');
          localStorage.setItem('k', 'SECRET');
          sessionStorage.setItem('k', 'SECRET');
          await new Promise((res, rej) => {
            const r = indexedDB.open('e2e', 1);
            r.onupgradeneeded = () => r.result.createObjectStore('kv');
            r.onsuccess = () => {
              const tx = r.result.transaction('kv', 'readwrite');
              tx.objectStore('kv').put('SECRET', 'k');
              tx.oncomplete = () => { r.result.close(); res(); };
              tx.onerror = () => rej(tx.error);
            };
            r.onerror = () => rej(r.error);
          });
          const c = await caches.open('e2e');
          await c.put('/cached-item', new Response('SECRET'));
          await navigator.serviceWorker.register('/sw.js');
          await navigator.serviceWorker.ready;
          await fetch('/cacheable?id=iso');
          return 'ok';
        })()
        """;

    private const string ReadAll = """
        (async () => {
          const out = {};
          out.documentCookie = document.cookie;
          out.serverCookie = await (await fetch('/cookies')).text();
          out.local = localStorage.getItem('k');
          out.session = sessionStorage.getItem('k');
          out.idb = await new Promise(res => {
            const r = indexedDB.open('e2e');
            r.onsuccess = () => {
              const db = r.result;
              if (!db.objectStoreNames.contains('kv')) { db.close(); res(null); return; }
              const g = db.transaction('kv').objectStore('kv').get('k');
              g.onsuccess = () => { db.close(); res(g.result ?? null); };
              g.onerror = () => { db.close(); res('error'); };
            };
            r.onerror = () => res('error');
          });
          out.cache = (await caches.has('e2e')) ? ((await (await caches.open('e2e')).match('/cached-item'))?.text() ?? 'cache-exists') : null;
          if (out.cache && typeof out.cache.then === 'function') out.cache = await out.cache;
          out.serviceWorkers = (await navigator.serviceWorker.getRegistrations()).length;
          out.notification = Notification.permission;
          out.permissionQuery = (await navigator.permissions.query({ name: 'notifications' })).state;
          out.auth = await (await fetch('/basic')).text();
          return out;
        })()
        """;

    [Fact]
    public async Task ProfilesAndPrivateWindowsShareNothing()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create();
        var page = server.Url("a.localhost", "/page?t=iso");
        await app.StartAndConnectAsync(page);
        await app.WaitForPageAsync(0, 0, page);

        // HTTP authentication in profile A (credentials in the address, so no login dialog is needed).
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = $"http://e2e:pw@a.localhost:{server.Port}/basic?challenge=1" });
        await ArmchroInstance.WaitAsync(() => Task.FromResult(server.RequestsTo("/basic").Any(r => r.Authorization != null)), "the login is sent");
        await Task.Delay(1000);
        await app.CallAsync("new-tab", new { window = 0, url = $"http://e2e:pw@a.localhost:{server.Port}/basic?challenge=1&tab=2", activate = false });
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = page });
        await app.WaitForPageAsync(0, 0, page);

        Assert.Equal("ok", (await app.EvalAsync(0, 0, WriteAll))!.GetValue<string>());

        // Notifications permission granted (and remembered) in profile A.
        await app.EvalAsync(0, 0, "window.__perm = Notification.requestPermission(); 'started'", userGesture: true);
        await ArmchroInstance.WaitAsync(async () => await app.CallAsync("pending-permission", new { window = 0, tab = 0 }) is not null, "the permission prompt appears");
        await app.CallAsync("answer-permission", new { window = 0, tab = 0, allow = true, remember = true });
        Assert.Equal("granted", (await app.EvalAsync(0, 0, "window.__perm"))!.GetValue<string>());

        var a = (await app.EvalAsync(0, 0, ReadAll))!.AsObject();
        Assert.Contains("jscookie=SECRET", a["documentCookie"]!.GetValue<string>());
        Assert.Contains("httpcookie=SECRET", a["serverCookie"]!.GetValue<string>());
        Assert.Equal("SECRET", a["local"]!.GetValue<string>());
        Assert.Equal("SECRET", a["session"]!.GetValue<string>());
        Assert.Equal("SECRET", a["idb"]!.GetValue<string>());
        Assert.Equal("SECRET", a["cache"]!.GetValue<string>());
        Assert.Equal(1, a["serviceWorkers"]!.GetValue<int>());
        Assert.Equal("granted", a["notification"]!.GetValue<string>());
        Assert.StartsWith("auth:Basic", a["auth"]!.GetValue<string>());
        Assert.Single(server.RequestsTo("/cacheable?id=iso")); // the read did not refetch: A's cache works

        // Profile B, same site.
        var b = await OpenAndReadAsync(app, server, "open-window", new { profile = ArmchroInstance.ProfileB, urls = new[] { page } }, page);
        AssertEmpty(b, "profile B");
        await app.EvalAsync(1, 0, "fetch('/cacheable?id=iso').then(r => r.text())");
        Assert.Equal(2, server.RequestsTo("/cacheable?id=iso").Count()); // not served from A's HTTP cache

        // Private window of profile A.
        var p = await OpenAndReadAsync(app, server, "open-window", new { profile = ArmchroInstance.ProfileA, @private = true, urls = new[] { page } }, page);
        AssertEmpty(p, "private window of profile A");

        // Data written in a private window is gone once the private window is closed.
        await app.EvalAsync(2, 0, "localStorage.setItem('p', 'PRIVATE'); document.cookie = 'pc=PRIVATE; max-age=3600'; 'ok'");
        await app.CallAsync("close-window", new { window = 2, force = true });
        await ArmchroInstance.WaitAsync(async () => (await app.StateAsync()).AsArray().Count == 2, "the private window closes");
        await Task.Delay(1500);
        await app.CallAsync("open-window", new { profile = ArmchroInstance.ProfileA, @private = true, urls = new[] { page } });
        await app.WaitForPageAsync(2, 0, page);
        var again = (await app.EvalAsync(2, 0, "({ local: localStorage.getItem('p'), cookie: document.cookie })"))!.AsObject();
        Assert.Null(again["local"]);
        Assert.Equal(string.Empty, again["cookie"]!.GetValue<string>());

        // Private browsing is not recorded in the profile's history.
        await app.CallAsync("navigate", new { window = 2, tab = 0, url = server.Url("a.localhost", "/page?t=privateonly") });
        await app.WaitForPageAsync(2, 0, server.Url("a.localhost", "/page?t=privateonly"));
        await app.ShutdownAsync();

        // Only profile A opened /basic as a page; both opened /page?t=iso themselves.
        Assert.True(HistoryContains(app, ArmchroInstance.ProfileA, "/basic"));
        Assert.False(HistoryContains(app, ArmchroInstance.ProfileB, "/basic"));
        Assert.False(HistoryContains(app, ArmchroInstance.ProfileA, "privateonly"));
        Assert.False(HistoryContains(app, ArmchroInstance.ProfileB, "privateonly"));
        // A password typed into an address (user:password@host) must not be written to disk in plain text.
        Assert.False(HistoryContains(app, ArmchroInstance.ProfileA, "e2e:pw"), "the password from the address was stored in history");
        Assert.DoesNotContain("e2e:pw", File.ReadAllText(Path.Combine(app.ProfileDir(ArmchroInstance.ProfileA), "session.json")));
        Assert.DoesNotContain("e2e:pw", app.ReadLog());
        foreach (var engineFile in new[] { "History", "Visited Links", "Network Action Predictor", "Top Sites" })
        {
            var path = Path.Combine(app.DataDir, "Engine", "EBWebView", "WV2Profile_" + ArmchroInstance.ProfileA, engineFile);
            if (File.Exists(path))
            {
                Assert.False(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains("e2e:pw"), "the engine's " + engineFile + " file contains the password");
            }
        }
        Assert.True(PermissionStored(app, ArmchroInstance.ProfileA));
        Assert.False(PermissionStored(app, ArmchroInstance.ProfileB));

        // Engine data: one engine profile folder per Armchro profile; B's cookie store has none of A's cookies.
        var engine = Path.Combine(app.DataDir, "Engine", "EBWebView");
        Assert.True(Directory.Exists(Path.Combine(engine, "WV2Profile_" + ArmchroInstance.ProfileA)));
        Assert.True(Directory.Exists(Path.Combine(engine, "WV2Profile_" + ArmchroInstance.ProfileB)));
        Assert.Contains("httpcookie", CookieNames(Path.Combine(engine, "WV2Profile_" + ArmchroInstance.ProfileA)));
        Assert.DoesNotContain("httpcookie", CookieNames(Path.Combine(engine, "WV2Profile_" + ArmchroInstance.ProfileB)));
        Assert.DoesNotContain("pc", CookieNames(Path.Combine(engine, "WV2Profile_" + ArmchroInstance.ProfileA)));
    }

    [Fact]
    public async Task DeletingAProfileRemovesItsEngineData()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create();
        var page = server.Url("b.localhost", "/page?t=del");
        await app.StartAndConnectAsync(page);
        await app.WaitForPageAsync(0, 0, page);
        await app.CallAsync("open-window", new { profile = ArmchroInstance.ProfileB, urls = new[] { page } });
        await app.WaitForPageAsync(1, 0, page);
        Assert.Equal("ok", (await app.EvalAsync(1, 0, WriteAll))!.GetValue<string>());
        await app.CallAsync("close-window", new { window = 1, force = true });
        await ArmchroInstance.WaitAsync(async () => (await app.StateAsync()).AsArray().Count == 1, "B's window closes");

        await app.CallAsync("delete-profile", new { window = 0, profile = ArmchroInstance.ProfileB });
        await app.ShutdownAsync();
        Assert.False(Directory.Exists(app.ProfileDir(ArmchroInstance.ProfileB)));

        // The engine is asked to delete its folder when it exits; it does not always manage (measured: the whole
        // folder or a locked database left behind), so Armchro removes what is left at its next start.
        Assert.Contains(ArmchroInstance.ProfileB, File.ReadAllText(Path.Combine(app.DataDir, "app.json")));
        var engineFolder = Path.Combine(app.DataDir, "Engine", "EBWebView", "WV2Profile_" + ArmchroInstance.ProfileB);
        Environment.SetEnvironmentVariable("ARMCHRO_E2E_LAST_ENGINE_FOLDER_AFTER_EXIT",
            Directory.Exists(engineFolder) ? string.Join(";", Directory.GetFileSystemEntries(engineFolder, "*", SearchOption.AllDirectories).Take(20)) : "(gone)");
        app.Start(page);
        await app.ConnectAsync();
        await app.WaitForPageAsync(0, 0, page);
        await app.ShutdownAsync();
        if (Directory.Exists(engineFolder))
        {
            var left = Directory.GetFileSystemEntries(engineFolder, "*", SearchOption.AllDirectories);
            Assert.Fail($"the deleted profile's engine data folder still exists after a restart ({left.Length} entries): "
                        + string.Join(", ", left.Take(15).Select(p => Path.GetRelativePath(engineFolder, p)))
                        + " | after the first exit: " + Environment.GetEnvironmentVariable("ARMCHRO_E2E_LAST_ENGINE_FOLDER_AFTER_EXIT"));
        }

        Assert.DoesNotContain(ArmchroInstance.ProfileB, File.ReadAllText(Path.Combine(app.DataDir, "app.json"))); // nothing left to do
    }

    [Fact]
    public async Task IncompleteProfileDeletionIsReportedAndFinishedAtNextStart()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create();
        var page = server.Url("b.localhost", "/page?t=locked");
        await app.StartAndConnectAsync(page);
        await app.WaitForPageAsync(0, 0, page);
        await app.CallAsync("open-window", new { profile = ArmchroInstance.ProfileB, urls = new[] { page } });
        await app.WaitForPageAsync(1, 0, page);
        await app.CallAsync("close-window", new { window = 1, force = true });
        await ArmchroInstance.WaitAsync(async () => (await app.StateAsync()).AsArray().Count == 1, "B's window closes");

        // Another program keeps a file in B's folder open (an editor, a backup tool, an indexer...).
        var lockedFile = Path.Combine(app.ProfileDir(ArmchroInstance.ProfileB), "held-open.txt");
        var holder = new FileStream(lockedFile, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        JsonNode result;
        try
        {
            result = (await app.CallAsync("delete-profile", new { window = 0, profile = ArmchroInstance.ProfileB }))!;
            Assert.False(result["complete"]!.GetValue<bool>());
            Assert.Contains(result["leftovers"]!.AsArray(), l => l!.GetValue<string>().EndsWith("held-open.txt"));

            // Still listed, clearly marked, and it can no longer be opened.
            var store = File.ReadAllText(Path.Combine(app.DataDir, "profiles.json"));
            Assert.Contains(ArmchroInstance.ProfileB, store);
            Assert.Contains("\"pendingDeletion\": true", store);
            await Assert.ThrowsAsync<InvalidOperationException>(() => app.CallAsync("open-window", new { profile = ArmchroInstance.ProfileB, urls = new[] { page } }));
        }
        finally
        {
            holder.Dispose();
        }

        await app.ShutdownAsync();
        app.Start(page);
        await app.ConnectAsync();
        await app.WaitForPageAsync(0, 0, page);
        await app.ShutdownAsync();
        Assert.False(Directory.Exists(app.ProfileDir(ArmchroInstance.ProfileB)));
        Assert.DoesNotContain(ArmchroInstance.ProfileB, File.ReadAllText(Path.Combine(app.DataDir, "profiles.json")));
    }

    private static async Task<JsonObject> OpenAndReadAsync(ArmchroInstance app, TestServer server, string cmd, object args, string page)
    {
        var index = (await app.CallAsync(cmd, args))!.GetValue<int>();
        await app.WaitForPageAsync(index, 0, page);
        return (await app.EvalAsync(index, 0, ReadAll))!.AsObject();
    }

    private static void AssertEmpty(JsonObject r, string where)
    {
        Assert.True(r["documentCookie"]!.GetValue<string>() == string.Empty, where + ": document.cookie " + r["documentCookie"]);
        Assert.True(r["serverCookie"]!.GetValue<string>() == string.Empty, where + ": cookies sent " + r["serverCookie"]);
        Assert.True(r["local"] is null, where + ": localStorage");
        Assert.True(r["session"] is null, where + ": sessionStorage");
        Assert.True(r["idb"] is null, where + ": IndexedDB " + r["idb"]);
        Assert.True(r["cache"] is null, where + ": Cache Storage " + r["cache"]);
        Assert.True(r["serviceWorkers"]!.GetValue<int>() == 0, where + ": service workers");
        Assert.True(r["notification"]!.GetValue<string>() == "default", where + ": Notification.permission " + r["notification"]);
        Assert.True(r["permissionQuery"]!.GetValue<string>() == "prompt", where + ": permissions.query " + r["permissionQuery"]);
        Assert.True(r["auth"]!.GetValue<string>() == "no-auth", where + ": HTTP auth " + r["auth"]);
    }

    private static bool HistoryContains(ArmchroInstance app, string profile, string fragment)
        => Query(Path.Combine(app.ProfileDir(profile), "profile.db"), "SELECT COUNT(*) FROM history_urls WHERE url LIKE $p", ("$p", "%" + fragment + "%")) > 0;

    private static bool PermissionStored(ArmchroInstance app, string profile)
        => Query(Path.Combine(app.ProfileDir(profile), "profile.db"), "SELECT COUNT(*) FROM permissions WHERE kind = 'Notifications'") > 0;

    private static long Query(string db, string sql, params (string, object)[] args)
    {
        using var connection = new SqliteConnection($"Data Source={db};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in args)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (long)command.ExecuteScalar()!;
    }

    private static List<string> CookieNames(string engineProfileDir)
    {
        var file = Path.Combine(engineProfileDir, "Network", "Cookies");
        if (!File.Exists(file))
        {
            return new List<string>();
        }

        var copy = Path.GetTempFileName();
        File.Copy(file, copy, true);
        try
        {
            using var connection = new SqliteConnection($"Data Source={copy};Mode=ReadOnly;Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT name FROM cookies";
            using var reader = command.ExecuteReader();
            var names = new List<string>();
            while (reader.Read())
            {
                names.Add(reader.GetString(0));
            }

            return names;
        }
        finally
        {
            File.Delete(copy);
        }
    }
}
