using Armchro.Core.Settings;

namespace Armchro.Core.Sessions;

public sealed class TabSession
{
    public string Url { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public bool Pinned { get; set; }

    public bool Muted { get; set; }
}

public sealed class WindowSession
{
    public List<TabSession> Tabs { get; set; } = new();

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
        }

        state.Windows.RemoveAll(w => w.Tabs.Count == 0);
        return state;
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
