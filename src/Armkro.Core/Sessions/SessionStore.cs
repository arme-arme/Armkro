using Armkro.Core.Settings;

namespace Armkro.Core.Sessions;

/// <summary>Colours of tab groups.</summary>
public enum TabGroupColor
{
    Grey,
    Blue,
    Red,
    Yellow,
    Green,
    Pink,
    Purple,
    Cyan,
    Orange,
}

public sealed class TabGroupSession
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public TabGroupColor Color { get; set; }

    public bool Collapsed { get; set; }
}

public sealed class TabSession
{
    public string Url { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public bool Pinned { get; set; }

    public bool Muted { get; set; }

    /// <summary>The <see cref="TabGroupSession.Id"/> of the tab's group in the same window, or null.</summary>
    public string? Group { get; set; }
}

public sealed class WindowSession
{
    public List<TabSession> Tabs { get; set; } = new();

    public List<TabGroupSession> Groups { get; set; } = new();

    public int ActiveIndex { get; set; }

    public double Left { get; set; } = double.NaN;

    public double Top { get; set; } = double.NaN;

    public double Width { get; set; } = 1280;

    public double Height { get; set; } = 820;

    public bool Maximized { get; set; }
}

public sealed class SessionState
{
    public DateTime Saved { get; set; }

    public List<WindowSession> Windows { get; set; } = new();

    public List<TabSession> RecentlyClosed { get; set; } = new();
}

/// <summary>Open windows and tabs of a profile, saved regularly so they survive restarts and crashes.</summary>
public static class SessionStore
{
    public const string FileName = "session.json";

    public static SessionState Load(string profileDirectory)
    {
        var state = JsonStore.Load<SessionState>(Path.Combine(profileDirectory, FileName));
        state.Windows ??= new();
        state.RecentlyClosed ??= new();
        foreach (var window in state.Windows)
        {
            window.Tabs ??= new();
            window.Tabs.RemoveAll(t => string.IsNullOrWhiteSpace(t.Url));
            foreach (var tab in window.Tabs)
            {
                tab.Url = Navigation.LegacyNames.UpgradeUrl(tab.Url);
            }
            RepairGroups(window);
        }

        state.Windows.RemoveAll(w => w.Tabs.Count == 0);
        foreach (var tab in state.RecentlyClosed)
        {
            tab.Url = Navigation.LegacyNames.UpgradeUrl(tab.Url);
        }

        return state;
    }

    /// <summary>
    /// Makes the groups of a saved (older, edited or damaged) window consistent: every group has an id and tabs, its
    /// tabs stand next to each other, and pinned tabs are in none.
    /// </summary>
    internal static void RepairGroups(WindowSession window)
    {
        window.Groups = (window.Groups ?? new()).Where(g => g is not null && !string.IsNullOrEmpty(g.Id)).DistinctBy(g => g.Id).ToList();
        foreach (var group in window.Groups)
        {
            group.Name ??= string.Empty;
        }

        var known = window.Groups.Select(g => g.Id).ToHashSet();
        var finished = new HashSet<string>();
        string? current = null;
        foreach (var tab in window.Tabs)
        {
            if (tab.Pinned || tab.Group is null || !known.Contains(tab.Group) || finished.Contains(tab.Group))
            {
                tab.Group = null;
            }

            if (current is not null && tab.Group != current)
            {
                finished.Add(current);
            }

            current = tab.Group;
        }

        window.Groups.RemoveAll(g => window.Tabs.All(t => t.Group != g.Id));
    }

    public static void Save(string profileDirectory, SessionState state)
    {
        // Session files are plain JSON: never write a user name or password from an address into them.
        foreach (var tab in state.Windows.SelectMany(w => w.Tabs).Concat(state.RecentlyClosed))
        {
            tab.Url = Navigation.UrlPrivacy.StripCredentials(tab.Url);
            tab.Title = Navigation.UrlPrivacy.RedactText(tab.Title);
        }

        state.Saved = DateTime.Now;
        JsonStore.Save(Path.Combine(profileDirectory, FileName), state);
    }
}
