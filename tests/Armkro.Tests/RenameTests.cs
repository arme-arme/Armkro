using Armkro.Core;
using Armkro.Core.Navigation;
using Armkro.Core.Sessions;

namespace Armkro.Tests;

/// <summary>Data and addresses saved under the old name (Armchro, 0.5.2 and older) keep working after the rename.</summary>
public class RenameTests
{
    [Theory]
    [InlineData("armchro://settings", "armkro://settings")]
    [InlineData("ARMCHRO://history/", "armkro://history/")]
    [InlineData("https://app.armchro.internal/newtab.html#t=abc", "https://app.armkro.internal/newtab.html#t=abc")]
    [InlineData("http://APP.armchro.internal/warning.html?u=x", "http://app.armkro.internal/warning.html?u=x")]
    [InlineData("https://example.com/?q=app.armchro.internal", "https://example.com/?q=app.armchro.internal")]
    [InlineData("https://app.armchro.internal.example.com/", "https://app.armchro.internal.example.com/")]
    [InlineData("https://www.armchro.com/", "https://www.armchro.com/")]
    [InlineData("armkro://settings", "armkro://settings")]
    [InlineData("", "")]
    public void OldAddressesBecomeTheSamePagesUnderTheNewName(string saved, string expected)
        => Assert.Equal(expected, LegacyNames.UpgradeUrl(saved));

    [Fact]
    public void TypedOldShortcutOpensTheInternalPage()
    {
        var result = Omnibox.Interpret("armchro://settings");
        Assert.Equal(OmniboxKind.Internal, result.Kind);
        Assert.Equal("armkro://settings", result.Value);
    }

    [Fact]
    public void SavedSessionFromBeforeTheRenameRestoresInternalPages()
    {
        var profile = NewFolder();
        var saved = new SessionState();
        saved.Windows.Add(new WindowSession { Tabs = { new TabSession { Url = "https://app.armchro.internal/newtab.html", Title = "New tab" }, new TabSession { Url = "https://example.com/", Title = "Example" } } });
        saved.RecentlyClosed.Add(new TabSession { Url = "armchro://history", Title = "History" });
        SessionStore.Save(profile, saved); // the file format did not change with the rename, only the addresses in it

        var state = SessionStore.Load(profile);

        Assert.Equal("https://app.armkro.internal/newtab.html", state.Windows[0].Tabs[0].Url);
        Assert.Equal("https://example.com/", state.Windows[0].Tabs[1].Url);
        Assert.Equal("armkro://history", state.RecentlyClosed[0].Url);
    }

    [Fact]
    public void OldDataFolderIsRenamedWithEverythingInIt()
    {
        var parent = NewFolder();
        var legacy = Path.Combine(parent, "Armchro");
        var current = Path.Combine(parent, "Armkro");
        Directory.CreateDirectory(Path.Combine(legacy, "Profiles", "p1"));
        File.WriteAllText(Path.Combine(legacy, "Profiles", "p1", "history.db"), "data");
        File.WriteAllText(Path.Combine(legacy, "app.json"), "{}");

        var (root, note) = LegacyDataFolder.Resolve(legacy, current);

        Assert.Equal(current, root);
        Assert.NotNull(note);
        Assert.Equal("data", File.ReadAllText(Path.Combine(current, "Profiles", "p1", "history.db")));
        Assert.True(File.Exists(Path.Combine(current, "app.json")));
        if (OperatingSystem.IsWindows())
        {
            // The junction at the old place lets an older version (after "go back") find the same data.
            Assert.True(LegacyDataFolder.IsLink(legacy));
            Assert.Equal("data", File.ReadAllText(Path.Combine(legacy, "Profiles", "p1", "history.db")));

            // A second start changes nothing.
            var again = LegacyDataFolder.Resolve(legacy, current);
            Assert.Equal(current, again.Root);
            Assert.Null(again.Note);
            Directory.Delete(legacy); // removes only the junction
        }

        Assert.True(File.Exists(Path.Combine(current, "app.json")));
    }

    [Fact]
    public void EmptyNewFolderDoesNotHideTheOldData()
    {
        var parent = NewFolder();
        var legacy = Path.Combine(parent, "Armchro");
        var current = Path.Combine(parent, "Armkro");
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, "profiles.json"), "[]");
        Directory.CreateDirectory(current);

        var (root, _) = LegacyDataFolder.Resolve(legacy, current);

        Assert.Equal(current, root);
        Assert.True(File.Exists(Path.Combine(current, "profiles.json")));
        if (OperatingSystem.IsWindows())
        {
            Directory.Delete(legacy);
        }
    }

    [Fact]
    public void ExistingNewFolderWithDataIsKeptAndTheOldOneLeftAlone()
    {
        var parent = NewFolder();
        var legacy = Path.Combine(parent, "Armchro");
        var current = Path.Combine(parent, "Armkro");
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, "old.txt"), "old");
        Directory.CreateDirectory(current);
        File.WriteAllText(Path.Combine(current, "new.txt"), "new");

        var (root, _) = LegacyDataFolder.Resolve(legacy, current);

        Assert.Equal(current, root);
        Assert.True(File.Exists(Path.Combine(legacy, "old.txt")));
        Assert.False(File.Exists(Path.Combine(current, "old.txt")));
    }

    [Fact]
    public void FreshInstallUsesTheNewFolder()
    {
        var parent = NewFolder();
        var (root, note) = LegacyDataFolder.Resolve(Path.Combine(parent, "Armchro"), Path.Combine(parent, "Armkro"));
        Assert.Equal(Path.Combine(parent, "Armkro"), root);
        Assert.Null(note);
    }

    [Fact]
    public void FolderInUseStaysWhereItIs()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var parent = NewFolder();
        var legacy = Path.Combine(parent, "Armchro");
        var current = Path.Combine(parent, "Armkro");
        Directory.CreateDirectory(legacy);
        using (new FileStream(Path.Combine(legacy, "open.db"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            var (root, note) = LegacyDataFolder.Resolve(legacy, current);
            Assert.Equal(legacy, root);
            Assert.Contains("could not be renamed", note);
        }
    }

    private static string NewFolder()
    {
        var path = Path.Combine(Path.GetTempPath(), "armkro-rename-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
