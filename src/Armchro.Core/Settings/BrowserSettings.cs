using Armchro.Core.Themes;

namespace Armchro.Core.Settings;

public enum StartupBehavior
{
    RestoreSession,
    OpenHomepage,
    OpenNewTab,
}

public enum NewTabBehavior
{
    NewTabPage,
    Homepage,
    Blank,
}

public enum TabPosition
{
    Top,
    Left,
    Right,
}

public enum SidebarPosition
{
    Left,
    Right,
}

public enum TrackingPreventionLevel
{
    None,
    Basic,
    Balanced,
    Strict,
}

public enum WebColorScheme
{
    FollowTheme,
    System,
    Light,
    Dark,
}

/// <summary>Per-profile settings. Stored as Profiles\&lt;id&gt;\settings.json.</summary>
public sealed class BrowserSettings
{
    public int Version { get; set; } = 1;

    public GeneralSettings General { get; set; } = new();

    public SearchSettings Search { get; set; } = new();

    public AppearanceSettings Appearance { get; set; } = new();

    public NewTabPageSettings NewTabPage { get; set; } = new();

    public PrivacySettings Privacy { get; set; } = new();

    public SecuritySettings Security { get; set; } = new();

    public PerformanceSettings Performance { get; set; } = new();

    public DownloadSettings Downloads { get; set; } = new();

    internal static bool IsPlainFileName(string name)
        => name.Length is > 0 and <= 200
           && name.Trim('.', ' ').Length > 0
           && name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) < 0
           && !name.Contains("..", StringComparison.Ordinal)
           && name.All(c => c >= ' ');

    /// <summary>Repairs values that a hand-edited or older file may have left null or out of range.</summary>
    public BrowserSettings Normalize()
    {
        General ??= new();
        Search ??= new();
        Appearance ??= new();
        NewTabPage ??= new();
        Privacy ??= new();
        Security ??= new();
        Performance ??= new();
        Downloads ??= new();

        Search.CustomEngines ??= new();
        Appearance.CustomThemes ??= new();
        Appearance.ToolbarButtons ??= new();
        NewTabPage.Shortcuts ??= new();
        NewTabPage.HiddenTopSites ??= new();
        Privacy.AllowlistedSites ??= new();
        Privacy.CustomRules ??= string.Empty;
        Performance.NeverSleepSites ??= new();

        if (string.IsNullOrWhiteSpace(General.HomepageUrl))
        {
            General.HomepageUrl = GeneralSettings.DefaultHomepage;
        }

        Performance.SleepAfterMinutes = Math.Clamp(Performance.SleepAfterMinutes, 1, 24 * 60);
        Performance.UnloadAfterMinutes = Math.Clamp(Performance.UnloadAfterMinutes, 0, 7 * 24 * 60);
        NewTabPage.ShortcutColumns = Math.Clamp(NewTabPage.ShortcutColumns, 3, 10);
        NewTabPage.MaxTopSites = Math.Clamp(NewTabPage.MaxTopSites, 0, 20);
        NewTabPage.BackgroundDim = Math.Clamp(NewTabPage.BackgroundDim, 0, 90);

        // Only a file name inside the profile's Assets folder: a path ("..\..\x", "C:\x", "\\server\x") from an
        // edited file or someone else's backup would make Armchro read, replace or delete files elsewhere.
        if (NewTabPage.BackgroundImage is { } image && !IsPlainFileName(image))
        {
            NewTabPage.BackgroundImage = null;
        }

        return this;
    }
}

public sealed class GeneralSettings
{
    public const string DefaultHomepage = "https://www.google.com/";

    public StartupBehavior StartupBehavior { get; set; } = StartupBehavior.RestoreSession;

    public string HomepageUrl { get; set; } = DefaultHomepage;

    public NewTabBehavior NewTabBehavior { get; set; } = NewTabBehavior.NewTabPage;

    public bool ConfirmCloseMultipleTabs { get; set; } = true;

    public bool RecordHistory { get; set; } = true;
}

public sealed class SearchSettings
{
    public string EngineId { get; set; } = "google";

    /// <summary>Sending typed text to the search engine while typing is off unless the user opts in.</summary>
    public bool RemoteSuggestions { get; set; }

    public List<CustomSearchEngine> CustomEngines { get; set; } = new();
}

public sealed class CustomSearchEngine
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    public string Name { get; set; } = string.Empty;

    /// <summary>Search URL with %s where the query goes.</summary>
    public string QueryUrl { get; set; } = string.Empty;
}

public sealed class AppearanceSettings
{
    public string ThemeId { get; set; } = ThemePresets.DefaultId;

    public List<Theme> CustomThemes { get; set; } = new();

    public TabPosition TabPosition { get; set; } = TabPosition.Top;

    public bool SidebarVisible { get; set; }

    public SidebarPosition SidebarPosition { get; set; } = SidebarPosition.Right;

    public double SidebarWidth { get; set; } = 320;

    public double VerticalTabsWidth { get; set; } = 240;

    /// <summary>The vertical tab list shows only icons.</summary>
    public bool VerticalTabsCollapsed { get; set; }

    public bool ShowBookmarksBar { get; set; } = true;

    public WebColorScheme WebColorScheme { get; set; } = WebColorScheme.FollowTheme;

    public ToolbarButtons ToolbarButtons { get; set; } = new();

    public bool AnimationsEnabled { get; set; } = true;
}

public sealed class ToolbarButtons
{
    public bool Home { get; set; } = true;

    public bool Bookmarks { get; set; } = true;

    public bool History { get; set; }

    public bool Downloads { get; set; } = true;

    public bool Sidebar { get; set; } = true;

    public bool Shield { get; set; } = true;

    public bool Performance { get; set; }
}

public sealed class NewTabPageSettings
{
    public bool ShowSearchBox { get; set; } = true;

    public bool ShowClock { get; set; } = true;

    public bool ShowShortcuts { get; set; } = true;

    public bool ShowTopSites { get; set; } = true;

    public int MaxTopSites { get; set; } = 8;

    public int ShortcutColumns { get; set; } = 6;

    public List<NewTabShortcut> Shortcuts { get; set; } = new();

    public List<string> HiddenTopSites { get; set; } = new();

    /// <summary>File name inside the profile's Assets folder, or null for the theme colour.</summary>
    public string? BackgroundImage { get; set; }

    /// <summary>Darkening applied over the background image, in percent.</summary>
    public int BackgroundDim { get; set; } = 35;

    public string Greeting { get; set; } = string.Empty;
}

public sealed class NewTabShortcut
{
    public string Title { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;
}

public sealed class PrivacySettings
{
    public bool BlockingEnabled { get; set; } = true;

    public bool BlockAds { get; set; } = true;

    public bool BlockTrackers { get; set; } = true;

    public bool BlockMalicious { get; set; } = true;

    public bool BlockAnnoyances { get; set; }

    /// <summary>Element hiding for site-specific cosmetic rules.</summary>
    public bool CosmeticFiltering { get; set; } = true;

    /// <summary>Generic (all-site) element hiding is heavier, so it is opt-in.</summary>
    public bool GenericCosmeticFiltering { get; set; }

    /// <summary>User rules in Adblock Plus / uBlock / hosts syntax.</summary>
    public string CustomRules { get; set; } = string.Empty;

    /// <summary>Hosts where blocking is paused (registrable domain or full host).</summary>
    public List<string> AllowlistedSites { get; set; } = new();

    public TrackingPreventionLevel TrackingPrevention { get; set; } = TrackingPreventionLevel.Balanced;

    /// <summary>Sends the Global Privacy Control signal (Sec-GPC: 1).</summary>
    public bool SendGlobalPrivacyControl { get; set; } = true;

    public bool PasswordAutosave { get; set; }

    public bool GeneralAutofill { get; set; } = true;
}

public sealed class SecuritySettings
{
    public bool ScanDownloadsWithDefender { get; set; } = true;

    public bool WarnDangerousDownloads { get; set; } = true;

    public bool AddMarkOfTheWeb { get; set; } = true;
}

public sealed class PerformanceSettings
{
    public bool SleepingTabsEnabled { get; set; } = true;

    public int SleepAfterMinutes { get; set; } = 15;

    /// <summary>0 disables automatic unloading.</summary>
    public int UnloadAfterMinutes { get; set; } = 120;

    public bool LowMemoryForBackgroundTabs { get; set; } = true;

    public List<string> NeverSleepSites { get; set; } = new();
}

public sealed class DownloadSettings
{
    /// <summary>Null means the Windows Downloads folder.</summary>
    public string? Folder { get; set; }

    public bool AskWhereToSave { get; set; }

    public bool OpenPanelWhenStarted { get; set; } = true;
}
