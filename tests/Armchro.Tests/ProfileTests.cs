using Armchro.Core;
using Armchro.Core.Data;
using Armchro.Core.Profiles;

namespace Armchro.Tests;

/// <summary>Profile deletion: nothing leaves the list until its data is gone; a database is released when disposed.</summary>
[Collection("AppPaths")]
public sealed class ProfileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "armchro-profiles-" + Guid.NewGuid().ToString("N"));

    public ProfileTests() => AppPaths.SetRoot(_root);

    [Fact]
    public void Picture_IsKeptInTheProfilesOwnFolder_AndGoesWithIt()
    {
        var store = Path.Combine(_root, "profiles.json");
        var manager = new ProfileManager(store);
        var work = manager.Create("Work", "#fff", string.Empty);
        manager.SetPicture(work.Id, [1, 2, 3]);
        var path = ProfileManager.PicturePath(work.Id);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
        Assert.Equal(ProfileManager.DataDirectory(work.Id), Path.GetDirectoryName(path));
        Assert.True(new ProfileManager(store).Get(work.Id)!.HasPicture);

        manager.SetPicture(work.Id, null);
        Assert.False(File.Exists(path));
        Assert.False(new ProfileManager(store).Get(work.Id)!.HasPicture);

        manager.SetPicture(work.Id, [1]);
        Assert.Empty(manager.Delete(work.Id, attempts: 2, retryDelayMs: 10));
        Assert.False(File.Exists(path));
        Assert.Throws<InvalidOperationException>(() => manager.SetPicture(work.Id, [1]));
    }

    [Fact]
    public void Delete_RemovesTheFolderThenTheEntry()
    {
        var manager = new ProfileManager(Path.Combine(_root, "profiles.json"));
        var work = manager.Create("Work", "#fff", string.Empty);
        var db = new ProfileDatabase(Path.Combine(manager.GetDirectory(work.Id), "profile.db"), Path.Combine(manager.GetDirectory(work.Id), "Backups"));
        db.History.AddVisit("https://example.com/", "x");
        db.Dispose(); // what ProfileContext.Dispose does: releases profile.db, -wal and -shm

        var leftovers = manager.Delete(work.Id, attempts: 2, retryDelayMs: 10);
        Assert.Empty(leftovers);
        Assert.False(Directory.Exists(ProfileManager.DataDirectory(work.Id)));
        Assert.Null(manager.Get(work.Id));
        Assert.DoesNotContain(manager.Profiles, p => p.Id == work.Id);
    }

    [Fact]
    public void Delete_WithAFileInUse_KeepsTheProfileListedAsPendingAndFinishesAtNextStart()
    {
        var store = Path.Combine(_root, "profiles.json");
        var manager = new ProfileManager(store);
        var school = manager.Create("School", "#fff", string.Empty);
        var locked = Path.Combine(manager.GetDirectory(school.Id), "in-use.dat");
        using (new FileStream(locked, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            var leftovers = manager.Delete(school.Id, attempts: 2, retryDelayMs: 10);
            Assert.Contains(leftovers, l => l.EndsWith("in-use.dat", StringComparison.Ordinal));
            Assert.Contains(manager.Profiles, p => p.Id == school.Id && p.PendingDeletion);
            Assert.Null(manager.Get(school.Id)); // cannot be opened any more
            Assert.DoesNotContain(manager.ActiveProfiles, p => p.Id == school.Id);
            Assert.Contains("\"pendingDeletion\": true", File.ReadAllText(store));
        }

        var afterRestart = new ProfileManager(store);
        Assert.DoesNotContain(afterRestart.Profiles, p => p.Id == school.Id);
        Assert.False(Directory.Exists(ProfileManager.DataDirectory(school.Id)));
    }

    [Fact]
    public void Delete_RefusesTheLastProfile()
    {
        var manager = new ProfileManager(Path.Combine(_root, "profiles.json"));
        Assert.Throws<InvalidOperationException>(() => manager.Delete(manager.Default.Id));
        Assert.Single(manager.Profiles);
    }

    [Fact]
    public void Delete_RemovesLinksInsideTheProfile_NeverWhatTheyPointTo()
    {
        var manager = new ProfileManager(Path.Combine(_root, "profiles.json"));
        var keep = manager.Create("Keep", "#fff", string.Empty);
        var gone = manager.Create("Gone", "#fff", string.Empty);
        var keepFile = Path.Combine(manager.GetDirectory(keep.Id), "cookies.dat");
        File.WriteAllText(keepFile, "the other profile's data");
        var goneDir = manager.GetDirectory(gone.Id);
        Directory.CreateDirectory(Path.Combine(goneDir, "sub"));
        CreateJunction(Path.Combine(goneDir, "sub", "link-to-keep"), manager.GetDirectory(keep.Id));
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(goneDir, "dir-symlink"), manager.GetDirectory(keep.Id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // symbolic links need Developer Mode or administrator rights; the junction above covers the same path
        }

        Assert.Empty(manager.Delete(gone.Id, attempts: 2, retryDelayMs: 10));
        Assert.False(Directory.Exists(goneDir));
        Assert.Equal("the other profile's data", File.ReadAllText(keepFile));
        Assert.NotNull(manager.Get(keep.Id));
    }

    [Fact]
    public void Delete_WithAFileInUse_RemovesEverythingElse_AndReportsOnlyWhatIsLeft()
    {
        var manager = new ProfileManager(Path.Combine(_root, "profiles.json"));
        var school = manager.Create("School", "#fff", string.Empty);
        var dir = manager.GetDirectory(school.Id);
        File.WriteAllText(Path.Combine(dir, "history.dat"), "x");
        File.WriteAllText(Path.Combine(dir, "readonly.dat"), "x");
        File.SetAttributes(Path.Combine(dir, "readonly.dat"), FileAttributes.ReadOnly);
        Directory.CreateDirectory(Path.Combine(dir, "Cache"));
        File.WriteAllText(Path.Combine(dir, "Cache", "a.bin"), "x");
        using (new FileStream(Path.Combine(dir, "Cache", "in-use.bin"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            var leftovers = manager.Delete(school.Id, attempts: 2, retryDelayMs: 10);
            Assert.Equal(new[] { Path.Combine(dir, "Cache", "in-use.bin") }, leftovers);
            Assert.False(File.Exists(Path.Combine(dir, "history.dat")));
            Assert.False(File.Exists(Path.Combine(dir, "readonly.dat")));
            Assert.False(File.Exists(Path.Combine(dir, "Cache", "a.bin")));
        }
    }

    [Fact]
    public void MarkForDeletion_IsRecordedBeforeAnythingIsRemoved_AndFinishedAfterAnInterruption()
    {
        var store = Path.Combine(_root, "profiles.json");
        var manager = new ProfileManager(store);
        var keep = manager.Create("Keep", "#fff", string.Empty);
        var gone = manager.Create("Gone", "#fff", string.Empty);
        File.WriteAllText(Path.Combine(manager.GetDirectory(gone.Id), "history.dat"), "x");
        File.WriteAllText(Path.Combine(manager.GetDirectory(keep.Id), "history.dat"), "keep");

        manager.MarkForDeletion(gone.Id); // ... and then Armchro is interrupted before deleting anything
        Assert.Null(manager.Get(gone.Id));
        Assert.True(File.Exists(Path.Combine(ProfileManager.DataDirectory(gone.Id), "history.dat")));

        var afterRestart = new ProfileManager(store);
        Assert.DoesNotContain(afterRestart.Profiles, p => p.Id == gone.Id);
        Assert.False(Directory.Exists(ProfileManager.DataDirectory(gone.Id)));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(ProfileManager.DataDirectory(keep.Id), "history.dat")));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("..\\Profiles")]
    [InlineData("a/../b")]
    [InlineData("C:\\Windows")]
    [InlineData("")]
    [InlineData(null)]
    public void UnsafeIds_AreRejected(string? id) => Assert.False(ProfileManager.IsSafeId(id));

    private static void CreateJunction(string link, string target)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        psi.ArgumentList.Add("/c");
        psi.ArgumentList.Add("mklink");
        psi.ArgumentList.Add("/J");
        psi.ArgumentList.Add(link);
        psi.ArgumentList.Add(target);
        using var p = System.Diagnostics.Process.Start(psi)!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    [Fact]
    public void DisposedDatabase_ReleasesItsFilesAndRefusesFurtherUse()
    {
        var dir = Path.Combine(_root, "db");
        var db = new ProfileDatabase(Path.Combine(dir, "profile.db"), Path.Combine(dir, "Backups"));
        db.Bookmarks.Add(db.Bookmarks.BarFolderId, "a", "https://a.example/");
        db.Dispose();
        Directory.Delete(dir, recursive: true); // would throw if profile.db were still open
        Assert.Throws<ObjectDisposedException>(() => db.Open());
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch
        {
            // best effort
        }
    }
}
