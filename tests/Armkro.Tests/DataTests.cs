using Armkro.Core.Data;
using Armkro.Core.Privacy;
using Armkro.Core.Settings;
using Armkro.Core.Themes;
using Microsoft.Data.Sqlite;

namespace Armkro.Tests;

public sealed class DataTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "armkro-tests-" + Guid.NewGuid().ToString("N"));

    public DataTests() => Directory.CreateDirectory(_dir);

    private ProfileDatabase NewDb() => new(Path.Combine(_dir, "profile.db"), Path.Combine(_dir, "Backups"));

    [Fact]
    public void History_RecordsSearchesAndDeletes()
    {
        var db = NewDb();
        db.History.AddVisit("https://example.com/", "Example", DateTime.Now.AddMinutes(-10), typed: true);
        db.History.AddVisit("https://example.com/", "Example Domain", DateTime.Now.AddMinutes(-5));
        db.History.AddVisit("https://news.site/a", "News", DateTime.Now);

        var all = db.History.Search(null);
        Assert.Equal(3, all.Count);
        Assert.Equal("https://news.site/a", all[0].Url);
        Assert.Equal("Example Domain", all[1].Title);

        Assert.Single(db.History.Search("news"));
        Assert.Equal("https://example.com/", db.History.Suggest("exam")[0].Url);
        Assert.Equal(2, db.History.TopSites(5).Count);

        db.History.DeleteVisits([all[0].VisitId]);
        Assert.Equal(2, db.History.Count());
        Assert.Empty(db.History.Suggest("news"));

        db.History.Clear();
        Assert.Equal(0, db.History.Count());
    }

    [Fact]
    public void PersistedAddresses_NeverContainPasswords()
    {
        var db = NewDb();
        const string withLogin = "https://alice:s3cret@intranet.example/report?x=1";
        db.History.AddVisit(withLogin, withLogin);
        db.History.UpdateTitle(withLogin, "http://bob:pw2@other.example/");
        var bookmark = db.Bookmarks.Add(db.Bookmarks.BarFolderId, string.Empty, "ftp://carol:pw3@files.example/");
        db.Downloads.Insert(new DownloadRecord { Url = "https://dave:pw4@dl.example/a.zip", FilePath = @"C:\t\a.zip", State = DownloadState.Completed, Started = DateTime.Now });
        db.SecurityEvents.Add(SecurityEventKinds.CertificateError, SecuritySeverity.Warning, "https://erin:pw5@bad.example/", "seen at https://erin:pw5@bad.example/");
        SqliteConnection.ClearAllPools();

        var raw = System.Text.Encoding.UTF8.GetString(ReadShared(Path.Combine(_dir, "profile.db")))
                  + System.Text.Encoding.UTF8.GetString(ReadShared(Path.Combine(_dir, "profile.db-wal")));
        foreach (var secret in new[] { "s3cret", "pw2", "pw3", "pw4", "pw5", "alice", "carol" })
        {
            Assert.DoesNotContain(secret, raw);
        }

        Assert.Equal("https://intranet.example/report?x=1", db.History.Search(null).Single().Url);
        Assert.Equal("ftp://files.example/", db.Bookmarks.Get(bookmark)!.Url);

        var session = new Armkro.Core.Sessions.SessionState();
        session.Windows.Add(new Armkro.Core.Sessions.WindowSession { Tabs = { new() { Url = withLogin, Title = withLogin } } });
        session.RecentlyClosed.Add(new() { Url = "http://frank:pw6@x.example/", Title = "t" });
        Armkro.Core.Sessions.SessionStore.Save(_dir, session);
        var json = File.ReadAllText(Path.Combine(_dir, "session.json"));
        Assert.DoesNotContain("s3cret", json);
        Assert.DoesNotContain("pw6", json);
        Assert.Contains("https://intranet.example/report?x=1", json);
    }

    private static byte[] ReadShared(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    [Fact]
    public void History_IgnoresImmediateDuplicateVisits()
    {
        var db = NewDb();
        var now = DateTime.Now;
        db.History.AddVisit("https://a.com/", "A", now);
        db.History.AddVisit("https://a.com/", "A2", now.AddMilliseconds(500));
        Assert.Equal(1, db.History.Count());
    }

    [Fact]
    public void History_SearchEscapesWildcards()
    {
        var db = NewDb();
        db.History.AddVisit("https://a.com/100%25", "100% real", DateTime.Now);
        db.History.AddVisit("https://b.com/x", "nothing", DateTime.Now.AddSeconds(5));
        Assert.Single(db.History.Search("100%"));
        Assert.Empty(db.History.Search("_"));
    }

    [Fact]
    public void Bookmarks_CrudMoveAndHtmlRoundTrip()
    {
        var db = NewDb();
        var bm = db.Bookmarks;
        var folder = bm.AddFolder(bm.BarFolderId, "Dev");
        var a = bm.Add(folder, "Docs & <Guides>", "https://learn.microsoft.com/");
        var b = bm.Add(bm.BarFolderId, "GitHub", "https://github.com/");
        Assert.Equal(2, bm.GetChildren(bm.BarFolderId).Count);

        bm.Move(b, folder, 0);
        var children = bm.GetChildren(folder);
        Assert.Equal(new[] { b, a }, children.Select(c => c.Id));
        Assert.Throws<InvalidOperationException>(() => bm.Move(folder, folder));

        bm.Update(a, "Docs", "https://learn.microsoft.com/dotnet");
        Assert.Equal("https://learn.microsoft.com/dotnet", bm.Get(a)!.Url);
        Assert.NotNull(bm.FindByUrl("https://github.com/"));

        var html = BookmarkHtml.Export(bm);
        Assert.Contains("PERSONAL_TOOLBAR_FOLDER", html);

        var other = new ProfileDatabase(Path.Combine(_dir, "other.db"), Path.Combine(_dir, "OtherBackups"));
        var imported = BookmarkHtml.Import(other.Bookmarks, html, "Imported");
        Assert.Equal(2, imported);
        var barChildren = other.Bookmarks.GetChildren(other.Bookmarks.BarFolderId);
        var devFolder = Assert.Single(barChildren);
        Assert.Equal("Dev", devFolder.Title);
        Assert.Equal(2, other.Bookmarks.GetChildren(devFolder.Id).Count);

        bm.Delete(folder);
        Assert.Empty(bm.GetChildren(bm.BarFolderId));
        Assert.Null(bm.Get(a));
    }

    [Fact]
    public void SecurityLogFlood_KeepsCriticalEvents()
    {
        var db = NewDb();
        db.SecurityEvents.Add(SecurityEventKinds.MaliciousSiteBypassed, SecuritySeverity.Critical, "https://phish.example/", "continued");
        for (var i = 0; i < 6000; i++)
        {
            db.SecurityEvents.Add(SecurityEventKinds.CertificateError, SecuritySeverity.Warning, "https://flood.example/" + i, "expired");
        }

        Assert.Contains(db.SecurityEvents.List(10_000), e => e.Severity == SecuritySeverity.Critical);
        Assert.True(db.SecurityEvents.List(10_000).Count <= 5201);
    }

    [Fact]
    public void BookmarkImport_SkipsScriptUrls()
    {
        var db = NewDb();
        var html = """
            <DL><p>
            <DT><A HREF="javascript:alert(1)">bad</A>
            <DT><A HREF="https://ok.example/">ok</A>
            </DL><p>
            """;
        Assert.Equal(1, BookmarkHtml.Import(db.Bookmarks, html, "Imported"));
    }

    [Fact]
    public void Permissions_DownloadsSecurityAndStats()
    {
        var db = NewDb();
        db.Permissions.Set("https://meet.example", "Camera", SitePermissionState.Allow);
        Assert.Equal(SitePermissionState.Allow, db.Permissions.Get("https://meet.example", "Camera"));
        db.Permissions.Set("https://meet.example", "Camera", SitePermissionState.Ask);
        Assert.Equal(SitePermissionState.Ask, db.Permissions.Get("https://meet.example", "Camera"));

        var record = new DownloadRecord { Url = "https://x/y.zip", FilePath = @"C:\t\y.zip", State = DownloadState.InProgress, Started = DateTime.Now };
        db.Downloads.Insert(record);
        record.State = DownloadState.Completed;
        record.ScanStatus = ScanStatus.Clean;
        db.Downloads.Update(record);
        Assert.Equal(ScanStatus.Clean, db.Downloads.List().Single().ScanStatus);

        db.SecurityEvents.Add(SecurityEventKinds.CertificateError, SecuritySeverity.Warning, "https://bad.example", "expired");
        Assert.Equal(1, db.SecurityEvents.Summary(TimeSpan.FromDays(1)).Warnings);

        var stats = new PrivacyStats();
        stats.Record(new BlockedRequest(DateTime.Now, "https://ads.x/a.js", "site.com", FilterCategory.Ads, "||ads.x^", "list", ResourceType.Script), "ads.x");
        stats.Record(new BlockedRequest(DateTime.Now, "https://ads.x/b.js", "site.com", FilterCategory.Ads, "||ads.x^", "list", ResourceType.Script), "ads.x");
        stats.Flush(db.BlockStats);
        stats.Flush(db.BlockStats);
        Assert.Equal(2, db.BlockStats.TotalsByCategory().Single().Count);
        Assert.Equal("ads.x", db.BlockStats.TopDomains(5).Single().Domain);
        Assert.Equal(2, stats.SessionTotal);
    }

    [Fact]
    public void Database_BackupAndRecoversFromCorruption()
    {
        var path = Path.Combine(_dir, "profile.db");
        var db = NewDb();
        db.History.AddVisit("https://keep.example/", "Keep", DateTime.Now);
        var backup = db.Backup();
        Assert.True(File.Exists(backup));
        SqliteConnection.ClearAllPools();

        File.WriteAllText(path, "this is not a database file at all, it is garbage text...........");
        foreach (var f in new[] { path + "-wal", path + "-shm" })
        {
            if (File.Exists(f))
            {
                File.Delete(f);
            }
        }

        var recovered = NewDb();
        Assert.NotNull(recovered.RecoveryNote);
        Assert.Single(recovered.History.Search("keep"));
    }

    [Fact]
    public void Database_UnreadableFile_IsRecoveredEvenWithoutFullIntegrityCheck()
    {
        var path = Path.Combine(_dir, "fast.db");
        var backups = Path.Combine(_dir, "FastBackups");
        var db = new ProfileDatabase(path, backups, verifyIntegrity: false);
        db.Bookmarks.Add(db.Bookmarks.BarFolderId, "Keep", "https://keep.example/");
        db.Backup();
        SqliteConnection.ClearAllPools();
        File.WriteAllText(path, new string('x', 4096));
        foreach (var f in new[] { path + "-wal", path + "-shm" })
        {
            if (File.Exists(f))
            {
                File.Delete(f);
            }
        }

        var recovered = new ProfileDatabase(path, backups, verifyIntegrity: false);
        Assert.NotNull(recovered.RecoveryNote);
        Assert.NotNull(recovered.Bookmarks.FindByUrl("https://keep.example/"));
    }

    [Fact]
    public void Settings_RoundTripAndBackup()
    {
        var settings = new BrowserSettings();
        settings.Search.EngineId = "duckduckgo";
        settings.Appearance.CustomThemes.Add(Theme.Generate("mine", "Mine", "#101010", "#FF00AA", true));
        var file = Path.Combine(_dir, "settings.json");
        JsonStore.Save(file, settings);
        var loaded = JsonStore.Load<BrowserSettings>(file).Normalize();
        Assert.Equal("duckduckgo", loaded.Search.EngineId);
        Assert.Equal("Mine", loaded.Appearance.CustomThemes.Single().Name);

        var db = NewDb();
        db.Bookmarks.Add(db.Bookmarks.BarFolderId, "A", "https://a.example/");
        var zip = Path.Combine(_dir, "backup.zip");
        BackupService.Export(zip, "Personal", settings, db.Bookmarks, "0.1.0");
        var contents = BackupService.Read(zip);
        Assert.Equal("duckduckgo", contents.Settings.Search.EngineId);
        Assert.Contains("https://a.example/", contents.BookmarksHtml);
    }

    [Fact]
    public void CorruptSettingsFile_FallsBackToDefaults()
    {
        var file = Path.Combine(_dir, "broken.json");
        File.WriteAllText(file, "{ not json");
        var loaded = JsonStore.Load<BrowserSettings>(file).Normalize();
        Assert.Equal("google", loaded.Search.EngineId);
        Assert.Equal(GeneralSettings.DefaultHomepage, loaded.General.HomepageUrl);
        Assert.NotEmpty(Directory.GetFiles(_dir, "broken.json.corrupt-*"));
    }

    [Fact]
    public void Themes_ValidateAndRoundTrip()
    {
        foreach (var preset in ThemePresets.All)
        {
            Assert.Empty(preset.Validate());
        }

        var theme = ThemePresets.Default.Copy("x", "Copy");
        var parsed = Theme.FromJson(theme.ToJson());
        Assert.Equal("Copy", parsed.Name);
        Assert.Throws<FormatException>(() => Theme.FromJson("{\"name\":\"bad\",\"accent\":\"red\"}"));
        Assert.Throws<FormatException>(() => Theme.FromJson("nonsense"));
        Assert.Equal(ThemePresets.DefaultId, ThemePresets.Resolve("missing", []).Id);
    }

    [Fact]
    public void Themes_TabLookAndGradient_ValidateAndRoundTrip()
    {
        // A theme exported before tab transparency existed loads as solid tabs, no glow, plain frame.
        var old = Theme.FromJson("""{"id":"x","name":"Old","frame":"#101010","accent":"#FF00AA"}""");
        Assert.Equal(100, old.TabOpacity);
        Assert.False(old.Glow);
        Assert.Equal(string.Empty, old.FrameGradient);

        var theme = ThemePresets.Default.Copy("x", "Neon test");
        theme.TabOpacity = 0;
        theme.Glow = true;
        theme.FrameGradient = " #3A0D3F ";
        var parsed = Theme.FromJson(theme.ToJson());
        Assert.Equal(0, parsed.TabOpacity);
        Assert.True(parsed.Glow);
        Assert.Equal("#3A0D3F", parsed.FrameGradient);

        theme.FrameGradient = null!;
        Assert.Equal(string.Empty, theme.FrameGradient);
        Assert.Empty(theme.Validate());
        theme.TabOpacity = 101;
        Assert.Contains(theme.Validate(), p => p.Contains("Tab opacity"));
        theme.TabOpacity = -1;
        Assert.Contains(theme.Validate(), p => p.Contains("Tab opacity"));
        theme.TabOpacity = 40;
        theme.FrameGradient = "purple";
        Assert.Contains(theme.Validate(), p => p.Contains("FrameGradient"));
        Assert.Throws<FormatException>(() => Theme.FromJson("""{"name":"bad","tabOpacity":250}"""));

        Assert.Equal("Solid", Theme.DescribeTabOpacity(100));
        Assert.Equal("Invisible", Theme.DescribeTabOpacity(0));
        Assert.Equal("See-through (40 %)", Theme.DescribeTabOpacity(40));
    }

    [Fact]
    public void Themes_NeonPresetsAreReadable()
    {
        Assert.Equal(21, Theme.ContrastRatio("#FFFFFF", "#000000"), 3);
        Assert.Equal(1, Theme.ContrastRatio("#7AA2F7", "#7AA2F7"), 3);
        Assert.Equal("#111318", Theme.ReadableTextOn("#39FF14"));
        Assert.Equal("#FFFFFF", Theme.ReadableTextOn("#2F6FEB"));

        var neon = new[] { "neon-night", "synthwave", "toxic", "neon-sunset" }.Select(id => ThemePresets.Find(id)!).ToList();
        Assert.All(neon, theme =>
        {
            Assert.Empty(theme.Validate());
            Assert.True(theme.Glow);
            Assert.InRange(theme.TabOpacity, 0, 99);

            // Text on every surface it is drawn on, and the glowing (accent-coloured) active tab title on the
            // frame, both ends of a gradient included: at least WCAG AA for normal text (4.5:1).
            foreach (var background in new[] { theme.Frame, theme.Surface, theme.SurfaceAlt, theme.Hover, theme.PageBackground })
            {
                Assert.True(Theme.ContrastRatio(theme.Text, background) >= 4.5, $"{theme.Id}: text on {background}");
                Assert.True(Theme.ContrastRatio(theme.TextMuted, background) >= 4.5, $"{theme.Id}: secondary text on {background}");
            }

            foreach (var frame in new[] { theme.Frame, theme.FrameGradient }.Where(f => f.Length > 0))
            {
                Assert.True(Theme.ContrastRatio(theme.Accent, frame) >= 4.5, $"{theme.Id}: accent title on frame {frame}");
                Assert.True(Theme.ContrastRatio(theme.Text, frame) >= 4.5, $"{theme.Id}: text on frame {frame}");
            }

            Assert.True(Theme.ContrastRatio(theme.AccentText, theme.Accent) >= 4.5, $"{theme.Id}: text on accent");
        });

        Assert.All(ThemePresets.NeonAccents, a => Assert.True(Theme.TryParseColor(a.Color, out _), a.Name));
        Assert.Equal(ThemePresets.All.Count, ThemePresets.All.Select(t => t.Id).Distinct().Count());
    }

    [Fact]
    public void AppSettings_AddsDefaultFilterLists()
    {
        var settings = new AppSettings().Normalize();
        Assert.Contains(settings.FilterLists, l => l.Id == "easylist");
        Assert.Contains(settings.FilterLists, l => l.Id == "armkro-ads" && l.IsBuiltIn);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // ignore
        }
    }
}
