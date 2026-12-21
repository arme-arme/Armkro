using Armkro.Core;
using Armkro.Core.Data;
using Armkro.Core.Logging;
using Armkro.Core.Navigation;
using Armkro.Core.Privacy;
using Armkro.Core.Sessions;
using Armkro.Core.Settings;
using Armkro.Core.Themes;

namespace Armkro.Mobile;

/// <summary>
/// The Android app's single profile: settings, the history/bookmark database and the shared ad blocker
/// (Armkro.Core, the same code the Windows app uses). Created once per process.
/// </summary>
public sealed class MobileServices
{
    public const string ProfileId = "default";

    private static MobileServices? _instance;
    private readonly object _queueGate = new();
    private readonly object _bypassGate = new();
    private readonly HashSet<string> _bypassedHosts = new(StringComparer.OrdinalIgnoreCase);
    private Task _dbQueue = Task.CompletedTask;
    private int _filterUpdateStarted;

    private MobileServices(string filesDirectory)
    {
        AppPaths.SetRoot(filesDirectory);
        Log.Initialize(AppPaths.LogsDir);
        AppSettings = JsonStore.Load<AppSettings>(AppPaths.AppSettingsFile).Normalize();
        ProfileDirectory = AppPaths.Ensure(System.IO.Path.Combine(AppPaths.ProfilesDir, ProfileId));
        Settings = JsonStore.Load<BrowserSettings>(SettingsPath).Normalize();
        Db = new ProfileDatabase(System.IO.Path.Combine(ProfileDirectory, "profile.db"), System.IO.Path.Combine(ProfileDirectory, "Backups"), verifyIntegrity: false);
        Filters = new FilterListManager(AppSettings, SaveAppSettings);
        Filters.LoadBuiltInLists();
        CustomEngine = FilterListManager.BuildCustomEngine(Settings.Privacy.CustomRules);
        Log.Info($"Armkro for Android {BuildInfo.Version} started.");
    }

    public static MobileServices Get(string filesDirectory) => _instance ??= new MobileServices(filesDirectory);

    public AppSettings AppSettings { get; }

    public BrowserSettings Settings { get; }

    public string ProfileDirectory { get; }

    public string SettingsPath => System.IO.Path.Combine(ProfileDirectory, "settings.json");

    public ProfileDatabase Db { get; }

    public FilterListManager Filters { get; }

    public FilterEngine CustomEngine { get; private set; }

    /// <summary>A secret per app start: only Armkro's own warning page knows it, so a web page cannot fake "continue anyway".</summary>
    private readonly Dictionary<string, string> _continueTokens = new(StringComparer.Ordinal);

    /// <summary>
    /// A one-time secret for the "Continue to the site anyway" link of one blocked address. The warning page is shown
    /// in place of the blocked site, so it lives in that site's origin; a secret that worked for any address, and
    /// more than once, could be read and reused there. Called on WebView's network thread.
    /// </summary>
    public string IssueContinueToken(string url)
    {
        var token = Guid.NewGuid().ToString("N");
        lock (_continueTokens)
        {
            if (_continueTokens.Count >= 64)
            {
                _continueTokens.Clear(); // old warning pages' links simply stop working
            }

            _continueTokens[token] = url;
        }

        return token;
    }

    /// <summary>True once for the token issued for exactly this address.</summary>
    public bool RedeemContinueToken(string token, string url)
    {
        lock (_continueTokens)
        {
            return _continueTokens.TryGetValue(token, out var issued) && issued == url && _continueTokens.Remove(token);
        }
    }

    /// <summary>Total requests blocked since the app started.</summary>
    public int BlockedTotal;

    public Theme Theme => ThemePresets.Resolve(Settings.Appearance.ThemeId, Settings.Appearance.CustomThemes);

    public SearchEngine SearchEngine => SearchEngines.Resolve(Settings.Search);

    public bool BlockThirdPartyCookies => Settings.Privacy.TrackingPrevention == TrackingPreventionLevel.Strict;

    /// <summary>Raised after every settings change is saved (the tabs then refresh their YouTube ad script).</summary>
    public event EventHandler? SettingsSaved;

    public void SaveSettings()
    {
        try
        {
            JsonStore.Save(SettingsPath, Settings);
        }
        catch (Exception ex)
        {
            Log.Error("Could not save settings.", ex);
        }

        SettingsSaved?.Invoke(this, EventArgs.Empty);
    }

    public void SaveAppSettings()
    {
        try
        {
            JsonStore.Save(AppPaths.AppSettingsFile, AppSettings);
        }
        catch (Exception ex)
        {
            Log.Error("Could not save app settings.", ex);
        }
    }

    /// <summary>Loads the cached filter lists, then downloads lists that are missing or older than 4 days.</summary>
    public void StartFilterUpdates(bool force = false, Action? done = null)
    {
        if (!force && Interlocked.Exchange(ref _filterUpdateStarted, 1) == 1)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                if (Filters.LastBuilt is null)
                {
                    await Filters.RebuildAsync().ConfigureAwait(false);
                }

                await Filters.UpdateAsync(force).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Warn("Filter list update failed.", ex);
            }

            done?.Invoke();
        });
    }

    /// <summary>The theme to change: a custom theme directly, a built-in theme through a personal copy (like the Windows app).</summary>
    public Theme EditableTheme()
    {
        var current = Theme;
        if (!ThemePresets.IsPreset(current.Id))
        {
            return current;
        }

        var copy = current.Copy("custom-" + Guid.NewGuid().ToString("N")[..8], current.Name + " (custom)");
        Settings.Appearance.CustomThemes.Add(copy);
        Settings.Appearance.ThemeId = copy.Id;
        return copy;
    }

    public bool IsAllowlisted(string? host) => DomainUtils.SiteListContains(Settings.Privacy.AllowlistedSites, host);

    public void SetAllowlisted(string host, bool allowlisted)
    {
        var site = DomainUtils.NormalizeSiteInput(host) ?? host;
        var list = Settings.Privacy.AllowlistedSites;
        list.RemoveAll(s => string.Equals(s, site, StringComparison.OrdinalIgnoreCase));
        if (allowlisted)
        {
            list.Add(site);
        }

        SaveSettings();
    }

    /// <summary>Which filter categories apply on a page (same rules as the Windows app's ContentBlocker).</summary>
    public CategoryMask MaskFor(string? pageHost, PageExceptionFlags pageFlags)
    {
        var p = Settings.Privacy;
        var mask = p.BlockMalicious ? CategoryMask.Malicious : CategoryMask.None;
        if (!p.BlockingEnabled || IsAllowlisted(pageHost) || (pageFlags & PageExceptionFlags.Document) != 0)
        {
            return mask; // pausing ad blocking never turns off protection from dangerous sites
        }

        if (p.BlockAds)
        {
            mask |= CategoryMask.Ads;
        }

        if (p.BlockTrackers)
        {
            mask |= CategoryMask.Trackers;
        }

        if (p.BlockAnnoyances)
        {
            mask |= CategoryMask.Annoyances;
        }

        return mask | CategoryMask.Custom;
    }

    /// <summary>
    /// The built-in YouTube ad script (see <see cref="YouTubeAds"/>; the same script as on Windows), or null when ad
    /// blocking is off. Paused sites: the user's allowlist and YouTube hosts a rule excepts as a whole document; the
    /// script checks them against the page in the tab, not against the frame it runs in.
    /// </summary>
    public string? YouTubeAdScript()
    {
        var p = Settings.Privacy;
        if (!p.BlockingEnabled || !p.BlockAds)
        {
            return null;
        }

        var paused = p.AllowlistedSites.Concat(YouTubeAds.Hosts.Where(h => (PageExceptions("https://" + h + "/") & PageExceptionFlags.Document) != 0));
        return YouTubeAds.BuildScript(paused);
    }

    public PageExceptionFlags PageExceptions(string url)
        => Filters.Engine.GetPageExceptions(url) | CustomEngine.GetPageExceptions(url);

    /// <summary>Checks a sub-resource request of a page. Called on WebView's network thread.</summary>
    public BlockResult CheckRequest(string url, string? pageHost, ResourceType type, PageExceptionFlags pageFlags)
    {
        var mask = MaskFor(pageHost, pageFlags);
        if (mask == CategoryMask.None)
        {
            return BlockResult.Allowed;
        }

        var custom = CustomEngine;
        var result = Filters.Engine.Match(url, pageHost, type, mask);
        if (result.Blocked)
        {
            return result.Category != FilterCategory.Malicious && custom.IsExcepted(url, pageHost, type) ? BlockResult.Allowed : result;
        }

        return (mask & CategoryMask.Custom) == 0 ? BlockResult.Allowed : custom.Match(url, pageHost, type, CategoryMask.Custom);
    }

    /// <summary>Dangerous (malware / phishing) page check for a top-level page.</summary>
    public BlockResult CheckDangerous(string url)
    {
        if (!Settings.Privacy.BlockMalicious)
        {
            return BlockResult.Allowed;
        }

        var host = DomainUtils.GetHost(url);
        if (host is not null && IsBypassed(host))
        {
            return BlockResult.Allowed;
        }

        return Filters.Engine.Match(url, null, ResourceType.Document, CategoryMask.Malicious);
    }

    public string ListName(BlockResult result)
        => result.Category == FilterCategory.Custom ? "Custom rules" : Filters.Engine.ListName(result.ListIndex);

    public void BypassDangerousHost(string host)
    {
        lock (_bypassGate)
        {
            _bypassedHosts.Add(host);
        }

        Log.Warn("The user continued to a site on a dangerous-site list (host not logged).");
    }

    private bool IsBypassed(string host)
    {
        lock (_bypassGate)
        {
            return _bypassedHosts.Contains(host);
        }
    }

    /// <summary>CSS that hides ad elements on the page, or empty.</summary>
    public string CosmeticCss(string? pageHost, PageExceptionFlags pageFlags)
    {
        var p = Settings.Privacy;
        if (!p.BlockingEnabled || !p.CosmeticFiltering || !p.BlockAds || string.IsNullOrEmpty(pageHost) || IsAllowlisted(pageHost)
            || (pageFlags & PageExceptionFlags.Document) != 0)
        {
            return string.Empty;
        }

        return Filters.Engine.GetCosmeticCss(pageHost, p.GenericCosmeticFiltering, pageFlags)
               + CustomEngine.GetCosmeticCss(pageHost, includeGeneric: true, pageFlags);
    }

    /// <summary>Runs database work one item at a time off the UI thread.</summary>
    public void Enqueue(Action work)
    {
        lock (_queueGate)
        {
            _dbQueue = _dbQueue.ContinueWith(_ =>
            {
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    Log.Warn("Background database work failed.", ex);
                }
            }, TaskScheduler.Default);
        }
    }

    public void RecordVisit(string url, string? title)
    {
        if (!Settings.General.RecordHistory || !IsWebUrl(url))
        {
            return;
        }

        var clean = UrlPrivacy.StripCredentials(url);
        Enqueue(() => Db.History.AddVisit(clean, title));
    }

    public void UpdateTitle(string url, string title)
    {
        if (!Settings.General.RecordHistory || !IsWebUrl(url) || string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        var clean = UrlPrivacy.StripCredentials(url);
        Enqueue(() => Db.History.UpdateTitle(clean, title));
    }

    public SessionState LoadSession() => SessionStore.Load(ProfileDirectory);

    public void SaveSession(IReadOnlyList<TabSession> tabs, int activeIndex)
    {
        try
        {
            var state = new SessionState();
            if (tabs.Count > 0)
            {
                state.Windows.Add(new WindowSession { Tabs = tabs.ToList(), ActiveIndex = activeIndex });
            }

            SessionStore.Save(ProfileDirectory, state);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not save the open tabs.", ex);
        }
    }

    public static bool IsWebUrl(string? url)
        => url is not null && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase));
}
