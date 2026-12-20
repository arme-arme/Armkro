using Armchro.Core.Sessions;
using Armchro.Core.Settings;

namespace Armchro.Tests;

/// <summary>Saved tab groups: kept as they were, and repaired when the file is older, edited or damaged.</summary>
public sealed class TabGroupSessionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("armchro-groups-").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private static TabSession Tab(string url, string? group = null, bool pinned = false) => new() { Url = url, Title = url, Group = group, Pinned = pinned };

    private WindowSession RoundTrip(WindowSession window)
    {
        SessionStore.Save(_folder, new SessionState { Windows = [window] });
        return SessionStore.Load(_folder).Windows.Single();
    }

    [Fact]
    public void Groups_SurviveSavingAndLoading()
    {
        var loaded = RoundTrip(new WindowSession
        {
            Tabs = [Tab("a"), Tab("b", "g1"), Tab("c", "g1"), Tab("d", "g2")],
            Groups = [new() { Id = "g1", Name = "School", Color = TabGroupColor.Pink, Collapsed = true }, new() { Id = "g2" }],
        });
        Assert.Equal([null, "g1", "g1", "g2"], loaded.Tabs.Select(t => t.Group));
        Assert.Equal(("School", TabGroupColor.Pink, true), (loaded.Groups[0].Name, loaded.Groups[0].Color, loaded.Groups[0].Collapsed));
    }

    [Fact]
    public void SplitUnknownPinnedAndEmptyGroups_AreRepaired()
    {
        var loaded = RoundTrip(new WindowSession
        {
            Tabs = [Tab("p", "g1", pinned: true), Tab("a", "g1"), Tab("b"), Tab("c", "g1"), Tab("d", "gone"), Tab("e", "g2")],
            Groups = [new() { Id = "g1" }, new() { Id = "g1", Name = "twice" }, new() { Id = "g2" }, new() { Id = "empty" }, new() { Id = "" }],
        });
        Assert.Equal([null, "g1", null, null, null, "g2"], loaded.Tabs.Select(t => t.Group));
        Assert.Equal(["g1", "g2"], loaded.Groups.Select(g => g.Id));
    }

    [Fact]
    public void SessionsFromOlderVersions_HaveNoGroups()
    {
        File.WriteAllText(Path.Combine(_folder, SessionStore.FileName), """{"windows":[{"tabs":[{"url":"https://a.example/","title":"A","pinned":false,"muted":false}],"activeIndex":0}]}""");
        var window = SessionStore.Load(_folder).Windows.Single();
        Assert.Empty(window.Groups);
        Assert.Null(window.Tabs[0].Group);

        File.WriteAllText(Path.Combine(_folder, SessionStore.FileName), """{"windows":[{"groups":null,"tabs":[{"url":"https://a.example/","group":"x"}]}]}""");
        Assert.Null(SessionStore.Load(_folder).Windows.Single().Tabs[0].Group);
        Assert.False(new BrowserSettings().Appearance.VerticalTabsCollapsed);
    }
}
