using System.IO;
using Armkro.App.Windows;
using Armkro.Core;
using Armkro.Core.Data;
using Armkro.Core.Logging;
using Armkro.Core.Privacy;
using Armkro.Core.Profiles;
using Armkro.Core.Sessions;
using Armkro.Core.Settings;
using Armkro.Core.Themes;
using Microsoft.Web.WebView2.Core;

namespace Armkro.App.Services;

/// <summary>
/// Everything that belongs to one profile: settings, database, its own browser engine instance
/// (separate user data folder = separate cookies, storage and sign-ins), downloads and statistics.
/// </summary>
public sealed class ProfileContext : IDisposable
{
    private readonly AppServices _services;
    private string _customRulesCompiled;
    private string? _lastSessionSignature;

    public ProfileContext(AppServices services, ProfileInfo info)
    {
        _services = services;
        Info = info;
        Directory = services.Profiles.GetDirectory(info.Id);
        Settings = JsonStore.Load<BrowserSettings>(SettingsPath).Normalize();
        var dbTimer = System.Diagnostics.Stopwatch.StartNew();
        var dbPath = Path.Combine(Directory, "profile.db");
        var verify = services.CrashDetected || File.Exists(dbPath + ".verify");
        Db = new ProfileDatabase(dbPath, Path.Combine(Directory, "Backups"), verifyIntegrity: verify);
        if (verify)
        {
            File.Delete(dbPath + ".verify");
        }

        Log.Info($"Profile database opened in {dbTimer.ElapsedMilliseconds} ms{(verify ? " (with integrity check)" : string.Empty)}.");
        Db.Downloads.MarkStaleInterrupted();
        WebDirectory = AppPaths.Ensure(Path.Combine(Directory, "Web"));
        WebAssets.Extract(WebDirectory);
        _customRulesCompiled = Settings.Privacy.CustomRules;
        CustomEngine = FilterListManager.BuildCustomEngine(_customRulesCompiled);
        Downloads = new DownloadService(this, persistent: true);
        PrivateDownloads = new DownloadService(this, persistent: false);
        Session = SessionStore.Load(Directory);
        Log.Info($"Profile context opened ({info.Id}).");
    }

    public ProfileInfo Info { get; }

    public string Directory { get; }

    public string WebDirectory { get; }

    public string SettingsPath => Path.Combine(Directory, "settings.json");

    /// <summary>
    /// Name of this profile inside the shared browser engine. Each name has its own cookie store, storage,
    /// cache and sign-ins; nothing is shared between names.
    /// </summary>
    public string EngineProfileName => Info.Id;

    public BrowserSettings Settings { get; private set; }

    public ProfileDatabase Db { get; }

    public PrivacyStats Stats { get; } = new();

    /// <summary>Blocked requests of private windows; a new, empty one after the last private window closes.</summary>
    public PrivacyStats PrivateStats { get; private set; } = new();

    public FilterEngine CustomEngine { get; private set; }

    public DownloadService Downloads { get; }

    public DownloadService PrivateDownloads { get; }

    public SessionState Session { get; private set; }

    public List<MainWindow> Windows { get; } = new();

    public CoreWebView2Environment? EnvironmentOrNull => _services.EnvironmentOrNull;

    public Theme Theme => ThemePresets.Resolve(Settings.Appearance.ThemeId, Settings.Appearance.CustomThemes);

    public FilterListManager Filters => _services.Filters;

    public event EventHandler? SettingsChanged;

    /// <summary>The engine failed. The argument says whether windows reload their visible page (false after repeated failures).</summary>
    public event EventHandler<bool>? EnvironmentLost;

    /// <summary>The browser engine shared by all profiles (one browser, GPU and network process in total).</summary>
    public Task<CoreWebView2Environment> GetEnvironmentAsync() => _services.GetEnvironmentAsync();

    /// <summary>Controller options that place a web view in this profile's engine profile.</summary>
    public CoreWebView2ControllerOptions CreateControllerOptions(CoreWebView2Environment environment, bool isPrivate)
    {
        var options = environment.CreateCoreWebView2ControllerOptions();
        options.ProfileName = EngineProfileName;
        options.IsInPrivateModeEnabled = isPrivate;
        return options;
    }

    internal void RaiseEnvironmentLost(bool reloadVisiblePages) => EnvironmentLost?.Invoke(this, reloadVisiblePages);

    private readonly CoreWebView2?[] _workerFilterOwners = new CoreWebView2?[2];

    /// <summary>
    /// Service workers and shared workers do not belong to one page, so the engine raises their requests on any
    /// web view of the engine profile that asked for them. Exactly one live web view per engine profile (the
    /// normal one and the private one are different engine profiles) registers that filter; when it closes, the
    /// next live web view takes over. Called whenever a web view is created or disposed.
    /// </summary>
    public void EnsureWorkerRequestFilter(bool isPrivate)
    {
        var slot = isPrivate ? 1 : 0;
        var live = Windows.Where(w => w.IsPrivate == isPrivate && !w.IsClosing)
            .SelectMany(w => w.Tabs)
            .Select(t => t.WebView.LiveCore())
            .OfType<CoreWebView2>()
            .ToList();
        if (_workerFilterOwners[slot] is { } owner && live.Any(c => ReferenceEquals(c, owner)))
        {
            return;
        }

        _workerFilterOwners[slot] = null;
        foreach (var candidate in live)
        {
            try
            {
                candidate.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                    CoreWebView2WebResourceRequestSourceKinds.ServiceWorker | CoreWebView2WebResourceRequestSourceKinds.SharedWorker);
                _workerFilterOwners[slot] = candidate;
                return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                // That web view is going away; try the next one.
            }
        }
    }

    /// <summary>Persists settings and notifies open windows so changes apply immediately.</summary>
    public void SaveSettings()
    {
        Settings.Normalize();
        JsonStore.Save(SettingsPath, Settings);
        if (!string.Equals(_customRulesCompiled, Settings.Privacy.CustomRules, StringComparison.Ordinal))
        {
            _customRulesCompiled = Settings.Privacy.CustomRules;
            CustomEngine = FilterListManager.BuildCustomEngine(_customRulesCompiled);
        }

        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private readonly PrivateSitePauses _privatePauses = new();

    /// <summary>Sites where ad and tracker blocking is turned off, in this profile's normal or private windows.</summary>
    public IEnumerable<string> PausedSites(bool isPrivate)
        => isPrivate ? _privatePauses.Apply(Settings.Privacy.AllowlistedSites) : Settings.Privacy.AllowlistedSites;

    /// <summary>
    /// Turns ad and tracker blocking off or back on for the site of <paramref name="host"/>. Saved with the profile;
    /// a change made in a private window is never written to disk and only applies to private windows.
    /// </summary>
    public void SetBlockingPaused(string host, bool paused, bool isPrivate)
    {
        if (isPrivate)
        {
            _privatePauses.Set(Settings.Privacy.AllowlistedSites, host, paused);
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        SitePauses.Set(Settings.Privacy.AllowlistedSites, host, paused);
        SaveSettings();
    }

    /// <summary>Called when the last private window of this profile has closed.</summary>
    public void ForgetPrivatePauses() => _privatePauses.Clear();

    /// <summary>
    /// The last private window of this profile closed: nothing from that private session stays visible to the next one
    /// (its finished downloads with their sources, its blocked requests with the pages they came from). Downloads still
    /// running are left alone and disappear once finished and the next private session ends.
    /// </summary>
    public void ForgetPrivateSession()
    {
        _privatePauses.Clear();
        PrivateStats = new PrivacyStats();
        foreach (var item in PrivateDownloads.Items.Where(i => !i.IsActive).ToList())
        {
            PrivateDownloads.Items.Remove(item);
        }
    }

    public void ReplaceSettings(BrowserSettings settings)
    {
        Settings = settings.Normalize();
        SaveSettings();
    }

    /// <summary>Saves the open (non-private) windows and their tabs.</summary>
    public void SaveSession(MainWindow? closingLastWindow = null)
    {
        if (_services.SessionsFrozen)
        {
            return;
        }

        using var perf = Infrastructure.UiPerf.Measure("session save");
        var windows = Windows.Where(w => !w.IsPrivate && (closingLastWindow != null || !w.IsClosing)).ToList();
        if (windows.Count == 0 && closingLastWindow is null)
        {
            return;
        }

        var state = new SessionState
        {
            Windows = windows.Select(w => w.CaptureSession()).Where(s => s.Tabs.Count > 0).ToList(),
            RecentlyClosed = Session.RecentlyClosed.Take(25).ToList(),
        };
        if (closingLastWindow != null && state.Windows.Count == 0)
        {
            return;
        }

        // Skip the disk write when nothing changed since the last save (the maintenance timer calls this often).
        var signature = JsonStore.Serialize(state);
        if (signature == _lastSessionSignature)
        {
            return;
        }

        try
        {
            SessionStore.Save(Directory, state);
            Session = state;
            _lastSessionSignature = signature;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not save the session.", ex);
        }
    }

    public void AddRecentlyClosed(TabSession tab)
    {
        Session.RecentlyClosed.Insert(0, tab);
        if (Session.RecentlyClosed.Count > 25)
        {
            Session.RecentlyClosed.RemoveAt(Session.RecentlyClosed.Count - 1);
        }
    }

    public void FlushStats()
    {
        try
        {
            Stats.Flush(Db.BlockStats);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not save blocking statistics.", ex);
        }
    }

    private System.Net.Http.HttpClient? _suggestionClient;

    /// <summary>
    /// This profile's client for search suggestions: no cookies, its own connections (never shared with another
    /// profile). Private windows never request suggestions.
    /// </summary>
    public System.Net.Http.HttpClient SuggestionClient => _suggestionClient ??= Armkro.Core.Net.PrivateHttp.Create(TimeSpan.FromSeconds(3));

    public void Dispose()
    {
        _suggestionClient?.Dispose();
        FlushStats();
        Db.Dispose(); // releases profile.db so the profile folder can be deleted
        Log.Info($"Profile context closed ({Info.Id}).");
    }
}
