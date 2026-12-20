using System.IO;
using System.Windows;
using System.Windows.Threading;
using Armchro.App.Infrastructure;
using Armchro.App.Windows;
using Armchro.Core;
using Armchro.Core.Logging;
using Armchro.Core.Privacy;
using Armchro.Core.Profiles;
using Armchro.Core.Sessions;
using Armchro.Core.Settings;
using Microsoft.Web.WebView2.Core;

namespace Armchro.App.Services;

/// <summary>Outcome of deleting a profile: files still in use, and whether the engine accepted the deletion.</summary>
public sealed record ProfileDeletionResult(IReadOnlyList<string> Leftovers, string? EngineError)
{
    public bool Complete => Leftovers.Count == 0 && EngineError is null;
}

/// <summary>Application-wide services and window bookkeeping.</summary>
public sealed class AppServices
{
    private readonly App _app;
    private readonly Dictionary<string, ProfileContext> _contexts = new();
    private readonly List<MainWindow> _windows = new();
    private readonly DispatcherTimer _maintenanceTimer;
    private readonly DispatcherTimer _filterUpdateTimer;
    private readonly List<string[]> _waitingArguments = new();
    private bool _shuttingDown;
    private bool _started;

    public AppServices(App app)
    {
        _app = app;
        Settings = JsonStore.Load<AppSettings>(AppPaths.AppSettingsFile).Normalize();
        SaveAppSettings();
        Profiles = new ProfileManager();
        Filters = new FilterListManager(Settings, SaveAppSettings);
        Updates = new UpdateService(this);

        _maintenanceTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
        _maintenanceTimer.Tick += (_, _) => Maintenance();
        _filterUpdateTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(20) };
        _filterUpdateTimer.Tick += async (_, _) =>
        {
            _filterUpdateTimer.Interval = TimeSpan.FromHours(1);
            await UpdateFilterListsAsync(force: false);
        };
    }

    public AppSettings Settings { get; }

    public ProfileManager Profiles { get; }

    public FilterListManager Filters { get; }

    public UpdateService Updates { get; }

    public bool CrashDetected { get; private set; }

    public IReadOnlyList<MainWindow> Windows => _windows;

    public MainWindow? LastActiveWindow { get; private set; }

    public IReadOnlyCollection<ProfileContext> OpenContexts => _contexts.Values;

    public void SaveAppSettings() => JsonStore.Save(AppPaths.AppSettingsFile, Settings);

    // ------------------------------------------------------------------ shared browser engine

    private Task<CoreWebView2Environment>? _environment;

    /// <summary>
    /// One browser engine for all profiles. Each profile runs in its own engine profile (separate cookies,
    /// storage, cache and sign-ins), so the browser, GPU, network and storage processes are not duplicated
    /// per open profile (measured: ~180 MB and 6 processes per additional profile with separate engines).
    /// </summary>
    public string EngineDataFolder => Path.Combine(AppPaths.Root, "Engine");

    public CoreWebView2Environment? EnvironmentOrNull => _environment is { IsCompletedSuccessfully: true } env ? env.Result : null;

    public Task<CoreWebView2Environment> GetEnvironmentAsync() => _environment ??= CreateEnvironmentAsync();

    private async Task<CoreWebView2Environment> CreateEnvironmentAsync()
    {
        var arguments = new List<string>();
        if (!Settings.HardwareAcceleration)
        {
            arguments.Add("--disable-gpu");
        }

        var options = new CoreWebView2EnvironmentOptions(string.Join(' ', arguments))
        {
            // Never sign in automatically with the Windows account: profiles stay independent.
            AllowSingleSignOnUsingOSPrimaryAccount = false,
            EnableTrackingPrevention = true,
            AreBrowserExtensionsEnabled = false,
        };

        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, EngineDataFolder, options);
            StartupTimer.Mark("browser engine started");
            environment.BrowserProcessExited += OnBrowserProcessExited;
            environment.NewBrowserVersionAvailable += OnNewBrowserVersionAvailable;
            Log.Info($"Browser engine started (WebView2 {environment.BrowserVersionString}).");
            return environment;
        }
        catch
        {
            _environment = null;
            throw;
        }
    }

    private readonly Queue<DateTime> _engineFailures = new();

    /// <summary>
    /// The engine's browser process ended. A normal exit (it also ends when no web view is left, for example when
    /// the only open page crashed) is not a failure: the next page starts a new engine, and nothing is reloaded
    /// on Armchro's own initiative. After a failure the windows keep all their tabs and reload the visible page,
    /// unless the engine failed three times within a minute (then the user decides, so a page that brings the
    /// engine down cannot cause an endless restart loop).
    /// </summary>
    private void OnBrowserProcessExited(object? sender, CoreWebView2BrowserProcessExitedEventArgs e)
    {
        var failed = e.BrowserProcessExitKind == CoreWebView2BrowserProcessExitKind.Failed;
        if (failed)
        {
            Log.Warn($"Browser engine failed (process {e.BrowserProcessId}).");
        }
        else
        {
            Log.Info($"Browser engine exited normally (process {e.BrowserProcessId}).");
        }

        if (sender is CoreWebView2Environment environment)
        {
            environment.BrowserProcessExited -= OnBrowserProcessExited;
            environment.NewBrowserVersionAvailable -= OnNewBrowserVersionAvailable;
        }

        _environment = null;
        if (_shuttingDown || !failed)
        {
            return;
        }

        var now = DateTime.UtcNow;
        _engineFailures.Enqueue(now);
        while (_engineFailures.Count > 0 && now - _engineFailures.Peek() > TimeSpan.FromMinutes(1))
        {
            _engineFailures.Dequeue();
        }

        var reloadVisiblePages = _engineFailures.Count < 3;
        foreach (var context in _contexts.Values.ToList())
        {
            context.RaiseEnvironmentLost(reloadVisiblePages);
        }
    }

    private string? _announcedEngineVersion;

    /// <summary>
    /// The WebView2 Runtime was updated while Armchro runs. The running engine keeps the old version (and its
    /// security fixes are missing) until every page is closed, so say that a restart applies the update.
    /// </summary>
    private void OnNewBrowserVersionAvailable(object? sender, object e)
    {
        string? available = null;
        try
        {
            available = CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (Exception ex)
        {
            Log.Warn("The updated browser engine version could not be read.", ex);
        }

        var running = (sender as CoreWebView2Environment)?.BrowserVersionString;
        Log.Info($"Browser engine update installed: {available ?? "unknown version"} (running {running}).");
        if (available is null || available == running || available == _announcedEngineVersion)
        {
            return;
        }

        _announcedEngineVersion = available;
        _app.Dispatcher.BeginInvoke(() => LastActiveWindow?.ShowInfoBar(EngineUpdateMessage(available, running), warning: true));
    }

    internal static string EngineUpdateMessage(string available, string? running) =>
        $"A browser engine update (WebView2 {available}) has been installed. It takes effect when you exit and restart Armchro; " +
        $"until then pages run on version {running ?? "unknown"}.";

    /// <summary>The engine's data folder for one engine profile (WebView2 names it WV2Profile_&lt;name&gt;).</summary>
    public string EngineProfileFolder(string profileId) => Path.Combine(EngineDataFolder, "EBWebView", "WV2Profile_" + profileId);

    /// <summary>
    /// Removes the engine data of deleted profiles. Runs at startup, before any engine process exists that could
    /// hold the files open. A folder that still cannot be removed is retried at the next start.
    /// </summary>
    /// <remarks>
    /// Each entry only ever touches its own folder: entries that are not valid profile ids (a damaged or edited
    /// app.json) or that name a profile which can still be opened are dropped without deleting anything, links
    /// inside a folder are removed without following them, and a folder that is in use does not stop the others.
    /// </remarks>
    private void PurgeDeletedEngineProfiles()
    {
        var changed = false;
        var engineProfiles = Path.GetFullPath(Path.Combine(EngineDataFolder, "EBWebView")) + Path.DirectorySeparatorChar;
        foreach (var id in Settings.PendingEngineProfileDeletions.ToList())
        {
            var folder = ProfileManager.IsSafeId(id) ? Path.GetFullPath(EngineProfileFolder(id)) : null;
            if (folder is null || !folder.StartsWith(engineProfiles, StringComparison.OrdinalIgnoreCase))
            {
                Log.Warn("Ignored an invalid entry in the list of deleted profiles.");
                Settings.PendingEngineProfileDeletions.Remove(id);
                changed = true;
                continue;
            }

            if (Profiles.Get(id) is not null)
            {
                Log.Warn($"Profile {id} is listed as deleted but still exists; its data was left untouched.");
                Settings.PendingEngineProfileDeletions.Remove(id);
                changed = true;
                continue;
            }

            var leftovers = ProfileManager.DeleteFolder(folder, 3, 200);
            if (leftovers.Count > 0)
            {
                Log.Warn($"Engine data of deleted profile {id} is still in use ({leftovers.Count} item(s)); it will be removed at the next start.");
                continue;
            }

            Settings.PendingEngineProfileDeletions.Remove(id);
            changed = true;
            Log.Info($"Engine data of deleted profile {id} removed.");
        }

        if (changed)
        {
            SaveAppSettings();
        }
    }

    public void Start(StartupArguments args)
    {
        PurgeDeletedEngineProfiles(); // before the engine starts
        CrashDetected = File.Exists(AppPaths.RunningMarkerFile);
        if (CrashDetected)
        {
            Log.Warn("The previous session did not shut down cleanly; restoring tabs.");
        }

        // Built-in lists immediately; the full lists are loaded in parallel on a low-priority thread while the window
        // is being built (about 0.2 s from the compiled engine cache). No web page loads before they are active
        // (NavigateWhenFiltersReadyAsync), so restored pages get full blocking too.
        // Without a usable cache (the first start of a data folder, or after an Armchro update) the lists are parsed
        // here, and their garbage collections sometimes stall the window. Measured on a 2-core PC and rejected:
        // parsing at normal priority (window and first page later) and parsing only after the window is shown
        // (window ~0.3 s sooner, but sites opened right after the start loaded 0.5-1 s later). See
        // docs/PERFORMANCE_0.4.0.md.
        Filters.LoadBuiltInLists();
        var fullLists = Filters.RebuildAsync(lowPriority: true);

        var profile = Profiles.Get(args.ProfileId);
        if (profile is null && Settings.ShowProfilePickerOnStartup && Profiles.ActiveProfiles.Count > 1 && !args.Private && args.Urls.Count == 0 && !args.RestoreSession)
        {
            // Not for links opened from another program: those go to the last used profile without a question.
#if ARMCHRO_TESTHOOKS
            Testing.TestHooks.Start(); // the tests operate the picker too
#endif
            StartupTimer.Mark("profile picker opened");
            profile = ProfilePickerWindow.Choose(null);
            if (profile is null && _waitingArguments.Count == 0)
            {
                // Closed without a choice. The marker of an earlier crash (if any) stays, so the next start still
                // restores the tabs. (For an update just installed: Armchro did start properly.)
                Updates.OnWindowShown();
                _app.Shutdown();
                return;
            }

            // Closed while a link from another program is waiting: the link opens in the last used profile.
        }

        File.WriteAllText(AppPaths.RunningMarkerFile, Environment.ProcessId.ToString());
        _started = true;
        profile ??= Profiles.Get(Settings.LastProfileId) ?? Profiles.Default;
        var context = GetContext(profile);

        // Note: starting Chromium's processes before the window is built (a hidden warm-up view) was measured
        // and rejected: on a 2-core laptop it delayed the window by ~0.5 s without a consistent gain.
        _ = context.GetEnvironmentAsync();
        OpenStartupWindows(context, args);
        foreach (var waiting in _waitingArguments)
        {
            HandleRemoteArguments(waiting);
        }

        _waitingArguments.Clear();
        _maintenanceTimer.Start();

        // First run (or lists deleted): nothing to load from disk, so the full lists, including the malware and
        // phishing lists, exist only after a download. Start it now instead of after 20 s, and say so.
        var neverDownloaded = ListsWithoutLocalCopy();
        if (neverDownloaded.Count > 0)
        {
            Log.Info($"No local copy of {neverDownloaded.Count} filter list(s); downloading them now.");
            _filterUpdateTimer.Interval = TimeSpan.FromHours(1);
            _ = DownloadFirstListsAsync(LastActiveWindow);
        }

        _filterUpdateTimer.Start();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
        {
            try
            {
                await fullLists;
            }
            catch (Exception ex)
            {
                Log.Error("Filter lists could not be loaded.", ex);
            }

            StartupTimer.Mark("full filter lists loaded", withRuntime: true);
            ReleaseUnusedMemory();
            LogMemory("after filter lists loaded");
            foreach (var open in _contexts.Values)
            {
                _ = Task.Run(() => open.Db.BackupIfDue(TimeSpan.FromHours(24)));
            }
        });
    }

    public ProfileContext GetContext(ProfileInfo profile)
    {
        if (!_contexts.TryGetValue(profile.Id, out var context))
        {
            context = new ProfileContext(this, profile);
            _contexts[profile.Id] = context;
        }

        return context;
    }

    private void OpenStartupWindows(ProfileContext context, StartupArguments args)
    {
        if (args.Private)
        {
            OpenWindow(context, isPrivate: true, urls: args.Urls);
            return;
        }

        var behavior = context.Settings.General.StartupBehavior;
        var restore = CrashDetected || args.RestoreSession || behavior == StartupBehavior.RestoreSession;
        MainWindow? first = null;
        if (restore && context.Session.Windows.Count > 0)
        {
            foreach (var session in context.Session.Windows)
            {
                var window = OpenWindow(context, false, session: session);
                first ??= window;
            }
        }

        if (first is null)
        {
            var startUrls = args.Urls.Count > 0
                ? args.Urls
                : behavior == StartupBehavior.OpenHomepage ? new[] { context.Settings.General.HomepageUrl } : Array.Empty<string>();
            first = OpenWindow(context, false, urls: startUrls);
        }
        else if (args.Urls.Count > 0)
        {
            first.OpenUrls(args.Urls);
        }

        if (CrashDetected)
        {
            first.ShowInfoBar("Armchro didn't shut down correctly last time. Your tabs have been restored.");
        }

        if (context.Db.RecoveryNote is { } note)
        {
            first.ShowInfoBar(note);
        }
    }

    public MainWindow OpenWindow(ProfileContext context, bool isPrivate, WindowSession? session = null, IEnumerable<string>? urls = null)
    {
        StartupTimer.Mark("profile opened");
        var window = new MainWindow(context, isPrivate);
        StartupTimer.Mark("main window constructed");
        window.ContentRendered += (_, _) =>
        {
            StartupTimer.Mark("main window first rendered");
            Updates.OnWindowShown();
        };
        _windows.Add(window);
        context.Windows.Add(window);
        window.Activated += (_, _) => LastActiveWindow = window;
        window.Closed += (_, _) => OnWindowClosed(window);
        if (!isPrivate)
        {
            Settings.LastProfileId = context.Info.Id;
            SaveAppSettings();
        }

        window.Initialize(session, urls?.ToList());
        StartupTimer.Mark("main window initialized");
        window.Show();
        StartupTimer.Mark("main window shown", withRuntime: true);
        if (window.WindowState == WindowState.Minimized)
        {
            // Some launchers start processes minimized; a new browser window should always be visible.
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
        return window;
    }

    /// <summary>
    /// A profile was added. With the second one there is a choice to make, so the picker is shown at startup from then
    /// on (it has its own switch to turn that off again).
    /// </summary>
    public void OnProfileAdded()
    {
        if (Profiles.ActiveProfiles.Count == 2)
        {
            Settings.ShowProfilePickerOnStartup = true;
            SaveAppSettings();
        }
    }

    /// <summary>Activates an open window of the profile, or opens one.</summary>
    public MainWindow SwitchToProfile(ProfileInfo profile)
    {
        var context = GetContext(profile);
        var existing = context.Windows.FirstOrDefault(w => !w.IsPrivate && !w.IsClosing);
        if (existing != null)
        {
            if (existing.WindowState == WindowState.Minimized)
            {
                existing.WindowState = WindowState.Normal;
            }

            existing.Activate();
            return existing;
        }

        return OpenWindow(context, false, session: context.Session.Windows.FirstOrDefault());
    }

    private void OnWindowClosed(MainWindow window)
    {
        _windows.Remove(window);
        window.Context.Windows.Remove(window);
        if (LastActiveWindow == window)
        {
            LastActiveWindow = _windows.LastOrDefault();
        }

        if (!window.IsPrivate && window.Context.Windows.Any(w => !w.IsPrivate))
        {
            window.Context.SaveSession();
        }

        if (window.IsPrivate && !window.Context.Windows.Any(w => w.IsPrivate))
        {
            window.Context.ForgetPrivatePauses();
        }

        if (_windows.Count == 0 && !_shuttingDown)
        {
            _app.Shutdown();
        }
    }

    public void HandleRemoteArguments(string[] raw)
    {
        var args = StartupArguments.Parse(raw);
        if (!_started)
        {
            // The profile picker is open (or Armchro is still starting). Starting it again only brings the picker to
            // the front; links and other requests are handled once a profile is open.
            ProfilePickerWindow.Current?.BringToFront();
            if (args.Urls.Count > 0 || args.Private || args.NewWindow || args.ProfileId is not null)
            {
                _waitingArguments.Add(raw);
            }

            return;
        }

        var context = args.ProfileId is { } id && Profiles.Get(id) is { } p
            ? GetContext(p)
            : LastActiveWindow?.Context ?? _contexts.Values.FirstOrDefault() ?? GetContext(Profiles.Default);

        if (args.Private)
        {
            OpenWindow(context, true, urls: args.Urls);
            return;
        }

        var target = LastActiveWindow is { IsPrivate: false, IsClosing: false } last && last.Context == context ? last : null;
        if (args.Urls.Count > 0 && !args.NewWindow && target != null)
        {
            target.OpenUrls(args.Urls);
            target.BringToFront();
            return;
        }

        OpenWindow(context, false, urls: args.Urls).BringToFront();
    }

    /// <summary>
    /// Building (or loading) the filter engine allocates tens of megabytes of temporary data; afterwards the heap is
    /// compacted and the free memory returned to Windows. Measured: with the plain forced collection of 0.3.0 the
    /// collector kept ~90 MB committed for a 33 MB heap; the aggressive mode also releases the free regions.
    /// </summary>
    private static void ReleaseUnusedMemory()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    /// <summary>Writes the interface process's memory composition to the log (diagnostics).</summary>
    public static void LogMemory(string when)
    {
        var info = GC.GetGCMemoryInfo();
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        Log.Info($"Memory {when}: private {process.PrivateMemorySize64 / 1048576} MB, working set {process.WorkingSet64 / 1048576} MB, " +
                 $"managed heap {info.HeapSizeBytes / 1048576} MB (committed {info.TotalCommittedBytes / 1048576} MB, fragmented {info.FragmentedBytes / 1048576} MB).");
    }

    private List<FilterListSubscription> ListsWithoutLocalCopy()
        => Settings.FilterLists.Where(l => l.Enabled && !l.IsBuiltIn && !Filters.HasCache(l)).ToList();

    /// <summary>
    /// First run: downloads the full lists at once and says what protects the user meanwhile. The notice applies
    /// only while it is true: once the lists are active it is replaced by a short confirmation that closes by itself;
    /// if lists could not be downloaded, by a warning naming them, which closes when a later attempt succeeds.
    /// </summary>
    private async Task DownloadFirstListsAsync(MainWindow? window)
    {
        var notice = window?.ShowInfoBar("Downloading the ad, tracker and dangerous-site lists for the first time. Until they are ready, " +
                                         "only Microsoft Defender SmartScreen and Armchro's small built-in lists protect you.");
        string? failure = null;
        try
        {
            // Returns after the engine was rebuilt with everything that was downloaded.
            if (await Filters.UpdateAsync(force: false) > 0)
            {
                ReleaseUnusedMemory();
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Filter list update failed.", ex);
            failure = ex.Message;
        }

        var missing = ListsWithoutLocalCopy();
        if (window is null || window.IsClosing)
        {
            return;
        }

        window.CloseInfoBar(notice);
        if (failure is null && missing.Count == 0)
        {
            Log.Info($"First download finished; the full filter lists are active ({Filters.Engine.NetworkRuleCount} network rules).");
            window.ShowInfoBar("The ad, tracker and dangerous-site lists are downloaded and active.", closeAfter: TimeSpan.FromSeconds(8));
            return;
        }

        var allMissing = missing.Count > 0 && missing.Count == Settings.FilterLists.Count(l => l.Enabled && !l.IsBuiltIn);
        var message = failure is not null && missing.Count == 0
            ? $"The downloaded lists could not be loaded ({failure}). Until they are, only Microsoft Defender SmartScreen and Armchro's small built-in lists protect you."
            : allMissing
                ? "The ad, tracker and dangerous-site lists could not be downloaded (no internet connection, or the list servers could not be reached). Until they are, only Microsoft Defender " +
                  "SmartScreen and Armchro's small built-in lists protect you. Armchro tries again every hour (or Settings, Privacy and blocking, Update lists now)."
                : $"Not every list could be downloaded: {string.Join(", ", missing.Select(l => l.Name))} {(missing.Count == 1 ? "is" : "are")} not active yet; " +
                  "the other lists are. Armchro tries again every hour (or Settings, Privacy and blocking, Update lists now).";
        var warning = window.ShowInfoBar(message, warning: true);

        // Closes the warning once a later download (hourly, or from Settings) has made every list active.
        EventHandler? onEngineChanged = null;
        onEngineChanged = (_, _) => window.Dispatcher.BeginInvoke(() =>
        {
            if (window.IsClosing || !window.IsLoaded)
            {
                Filters.EngineChanged -= onEngineChanged;
            }
            else if (ListsWithoutLocalCopy().Count == 0)
            {
                Filters.EngineChanged -= onEngineChanged;
                Log.Info("All filter lists are active now.");
                window.CloseInfoBar(warning);
            }
        });
        Filters.EngineChanged += onEngineChanged;
    }

    public async Task<int> UpdateFilterListsAsync(bool force)
    {
        try
        {
            var updated = await Filters.UpdateAsync(force);
            if (updated > 0)
            {
                ReleaseUnusedMemory();
            }

            return updated;
        }
        catch (Exception ex)
        {
            Log.Warn("Filter list update failed.", ex);
            return 0;
        }
    }

    private void Maintenance()
    {
        SaveAllSessions();
        foreach (var context in _contexts.Values)
        {
            context.FlushStats();
        }
    }

    /// <summary>Set while Armchro closes for an update: closing the windows one by one must not shorten the saved session.</summary>
    public bool SessionsFrozen { get; private set; }

    public void SaveAndFreezeSessions()
    {
        SaveAllSessions();
        SessionsFrozen = true;
    }

    public void UnfreezeSessions() => SessionsFrozen = false;

    public void SaveAllSessions()
    {
        foreach (var context in _contexts.Values)
        {
            if (context.Windows.Any(w => !w.IsPrivate))
            {
                context.SaveSession();
            }
        }
    }

    /// <summary>
    /// Deletes a profile: asks the engine to delete that engine profile's data (cookies, storage, cache,
    /// saved passwords), closes the profile's windows and removes Armchro's own data for it.
    /// </summary>
    public async Task<ProfileDeletionResult> DeleteProfileAsync(ProfileInfo profile, Window owner)
    {
        if (Profiles.ActiveProfiles.Count <= 1 && !profile.PendingDeletion)
        {
            throw new InvalidOperationException("The last profile cannot be deleted.");
        }

        // 0. Record the deletion before anything is removed. If Armchro is interrupted from here on, the profile can
        //    no longer be opened half-deleted, and the next start finishes the job: Armchro's data through
        //    ProfileManager, the engine's data through PurgeDeletedEngineProfiles.
        Profiles.MarkForDeletion(profile.Id);
        Updates.Files.DeleteDataBackups(); // a deleted profile must not live on in the backup made before an update
        if (!Settings.PendingEngineProfileDeletions.Contains(profile.Id))
        {
            Settings.PendingEngineProfileDeletions.Add(profile.Id);
        }

        if (Settings.LastProfileId == profile.Id)
        {
            Settings.LastProfileId = Profiles.Default.Id;
        }

        SaveAppSettings();
#if ARMCHRO_TESTHOOKS
        if (Environment.GetEnvironmentVariable("ARMCHRO_E2E_EXIT_DURING_PROFILE_DELETION") == "1")
        {
            Log.Warn("TEST BUILD: exiting in the middle of a profile deletion.");
            Environment.Exit(70); // simulates a crash or power loss right after the deletion was recorded
        }
#endif

        // 1. Close the profile's windows and release its files (database connections, session, statistics).
        if (_contexts.Remove(profile.Id, out var context))
        {
            foreach (var window in context.Windows.ToList())
            {
                window.ForceClose();
            }

            context.Dispose();
        }

        // 2. Engine data (cookies, storage, cache, passwords): mark the engine profile for deletion through a
        //    hidden, temporary view. The engine removes the folder when its browser process exits and retries
        //    at every later start until it succeeds.
        string? engineError = null;
        try
        {
            var environment = await GetEnvironmentAsync();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
            var options = environment.CreateCoreWebView2ControllerOptions();
            options.ProfileName = profile.Id;
            var controller = await environment.CreateCoreWebView2ControllerAsync(hwnd, options);
            controller.IsVisible = false;
            controller.CoreWebView2.Profile.Delete();
            controller.Close();
        }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x8007012F))
        {
            Log.Info("The engine profile was already marked for deletion."); // ERROR_DELETE_PENDING (retrying a deletion)
        }
        catch (Exception ex)
        {
            engineError = ex.Message;
            Log.Error("The engine profile could not be marked for deletion.", ex);
        }

        // The engine removes its folder when its process exits, but not always completely (measured); Armchro
        // checks at the next start (step 0 recorded it) and removes whatever is left before the engine runs again.

        // 3. Armchro's own data. The profile leaves the list only when its folder is really gone.
        var leftovers = await Task.Run(() => Profiles.Delete(profile.Id));

        Log.Info($"Profile {profile.Id} deletion: {(leftovers.Count == 0 ? "data folder removed" : leftovers.Count + " item(s) left for the next start")}; " +
                 $"engine data {(engineError is null ? "marked for deletion" : "NOT marked: " + engineError)}.");
        return new ProfileDeletionResult(leftovers, engineError);
    }

    public void Shutdown()
    {
        _shuttingDown = true;
        _maintenanceTimer.Stop();
        _filterUpdateTimer.Stop();
        foreach (var context in _contexts.Values)
        {
            context.Dispose();
        }

        SaveAppSettings();
        Filters.Dispose();
        if (!_started)
        {
            return; // no profile was opened: the marker, if there is one, belongs to an earlier crash
        }

        try
        {
            File.Delete(AppPaths.RunningMarkerFile);
        }
        catch
        {
            // ignore
        }
    }
}
