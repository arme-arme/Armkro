using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Armkro.App.Browser;
using Armkro.App.Infrastructure;
using Armkro.App.Services;
using Armkro.App.Theming;
using Armkro.Core.Data;
using Armkro.Core.Logging;
using Armkro.Core.Navigation;
using Armkro.Core.Performance;
using Armkro.Core.Privacy;
using Armkro.Core.Sessions;
using Armkro.Core.Settings;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Armkro.App.Windows;

public partial class MainWindow
{
    private const string GpcScript =
        "(()=>{try{Object.defineProperty(Navigator.prototype,'globalPrivacyControl',{get:()=>true,configurable:true});}catch(e){}})();";

    private static readonly double[] ZoomLevels = [0.25, 0.33, 0.5, 0.67, 0.75, 0.8, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0, 4.0, 5.0];
    private static readonly BitmapImage AppIcon = LoadAppIcon();

    private readonly List<WebView2> _orphanWebViews = new();

    private static BitmapImage LoadAppIcon()
    {
        var image = new BitmapImage(new Uri("pack://application:,,,/Assets/armkro-256.png"));
        image.Freeze();
        return image;
    }

    // ------------------------------------------------------------------ tab lifecycle

    public string NewTabTarget() => Settings.General.NewTabBehavior switch
    {
        NewTabBehavior.Homepage => Settings.General.HomepageUrl,
        NewTabBehavior.Blank => "about:blank",
        _ => WebAssets.NewTabUrl,
    };

    public BrowserTab NewTab(string? url = null)
    {
        var tab = CreateTab(url ?? NewTabTarget(), activate: true);
        if (url is null)
        {
            Dispatcher.BeginInvoke(FocusAddressBar, System.Windows.Threading.DispatcherPriority.Input);
        }

        return tab;
    }

    public void OpenUrls(IEnumerable<string> urls)
    {
        var first = true;
        foreach (var raw in urls)
        {
            var url = Omnibox.ToNavigableUrl(raw, SearchEngines.Resolve(Settings.Search));
            if (url is null)
            {
                continue;
            }

            CreateTab(url, activate: first);
            first = false;
        }
    }

    public BrowserTab CreateTab(string? url, bool activate, BrowserTab? opener = null, bool loadNow = true, int? index = null, TabGroup? group = null)
    {
        var tab = new BrowserTab { PendingUrl = url, Opener = opener, Title = "New tab" };
        if (!string.IsNullOrEmpty(url) && !WebAssets.IsNewTab(url))
        {
            tab.Title = url;
        }

        int position;
        if (index is int i)
        {
            position = Math.Clamp(i, 0, Tabs.Count);
        }
        else if (opener != null && Tabs.Contains(opener))
        {
            // Open after the opener and after tabs it already opened (like Chrome).
            position = Tabs.IndexOf(opener) + 1;
            while (position < Tabs.Count && Tabs[position].Opener == opener && Tabs[position].Group == opener.Group)
            {
                position++;
            }

            group ??= opener.Group;
        }
        else
        {
            position = Tabs.Count;
        }

        tab.Group = group ?? GroupAround(position);
        Tabs.Insert(position, tab);
        if (activate)
        {
            ActivateTab(tab);
        }
        else if (loadNow && url != null)
        {
            _ = EnsureWebViewAsync(tab);
        }

        return tab;
    }

    public void ActivateTab(BrowserTab tab)
    {
        if (_activeTab == tab || !Tabs.Contains(tab))
        {
            return;
        }

        if (tab.Group is { IsCollapsed: true } folded)
        {
            folded.IsCollapsed = false;
            OnGroupsChanged();
        }

        HideOrphanPanelPage(); // a closed tab's page shown for its download panel gives way
        var previous = _activeTab;
        if (previous != null)
        {
            previous.IsActive = false;
            previous.LastActivated = DateTime.Now;
            if (previous.WebView is { } prevView)
            {
                prevView.Visibility = Visibility.Collapsed;
            }

            if (FindBar.Visibility == Visibility.Visible)
            {
                CloseFindBar();
            }
        }

        _activeTab = tab;
        tab.IsActive = true;
        tab.LastActivated = DateTime.Now;
        OnPropertyChanged(nameof(ActiveTab));

        if (tab.WebView is null || tab.Lifecycle is TabLifecycle.NotLoaded or TabLifecycle.Unloaded or TabLifecycle.Crashed)
        {
            if (tab.Lifecycle != TabLifecycle.Crashed)
            {
                _ = EnsureWebViewAsync(tab);
            }
        }
        else
        {
            tab.WebView.Visibility = ActiveViewVisibility;
            if (tab.WebView.LiveCore() is { } core)
            {
                core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            }

            if (tab.Lifecycle == TabLifecycle.Sleeping)
            {
                tab.Lifecycle = TabLifecycle.Live;
            }
        }

        UpdateTabStatusPanel();
        UpdateToolbar();
        UpdateInfoBars();
        ScrollActiveTabIntoView();
        if (WebAssets.IsNewTab(tab.Url ?? tab.PendingUrl) || string.IsNullOrEmpty(tab.Url) && WebAssets.IsNewTab(tab.PendingUrl))
        {
            Dispatcher.BeginInvoke(FocusAddressBar, System.Windows.Threading.DispatcherPriority.Input);
        }
        else
        {
            Dispatcher.BeginInvoke(() => tab.WebView?.Focus(), System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void ScrollActiveTabIntoView()
    {
        if (_activeTab is null)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (TabStrip.ItemContainerGenerator.ContainerFromItem(_activeTab) is FrameworkElement container)
            {
                container.BringIntoView();
            }

            if (VerticalTabStrip.ItemContainerGenerator.ContainerFromItem(_activeTab) is FrameworkElement vertical)
            {
                vertical.BringIntoView();
            }
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void CloseTab(BrowserTab tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0)
        {
            return;
        }

        var url = string.IsNullOrEmpty(tab.Url) ? tab.PendingUrl : tab.Url;
        if (!IsPrivate && !string.IsNullOrEmpty(url) && !WebAssets.IsInternal(url))
        {
            Context.AddRecentlyClosed(new TabSession { Url = url, Title = tab.Title, Pinned = tab.IsPinned, Group = tab.Group?.Id });
        }

        tab.PendingPermission?.Complete(null);
        var wasActive = tab == _activeTab;
        if (wasActive)
        {
            _activeTab = null;
        }

        Tabs.Remove(tab);
        TabClosed?.Invoke(tab);
        NetworkMonitor?.Detach(tab);

        if (tab.WebView is { } webView)
        {
            var core = webView.LiveCore();
            if (core != null && Downloads.HasActiveDownloads(core))
            {
                // Keep the engine alive (hidden and muted) until its downloads finish.
                webView.Visibility = Visibility.Collapsed;
                core.IsMuted = true;
                _orphanWebViews.Add(webView);
                tab.WebView = null;
            }
            else
            {
                DisposeWebView(tab);
            }
        }

        foreach (var other in Tabs.Where(t => t.Opener == tab))
        {
            other.Opener = tab.Opener;
        }

        if (Tabs.Count == 0)
        {
            Close();
            return;
        }

        if (wasActive)
        {
            var next = tab.Opener != null && Tabs.Contains(tab.Opener) && index > 0 && Tabs.ElementAtOrDefault(index) is { } right && right.Opener != tab.Opener
                ? tab.Opener
                : NextVisibleTab(index);
            ActivateTab(next);
        }
    }

    /// <summary>The tab to show after the one at this position was closed: the next, else the previous, outside folded groups if possible.</summary>
    private BrowserTab NextVisibleTab(int index)
        => Tabs.Skip(index).Concat(Tabs.Take(index).Reverse()).FirstOrDefault(t => !IsHidden(t)) ?? Tabs[Math.Min(index, Tabs.Count - 1)];

    public void ReopenClosedTab()
    {
        if (Context.Session.RecentlyClosed.Count == 0)
        {
            return;
        }

        var closed = Context.Session.RecentlyClosed[0];
        Context.Session.RecentlyClosed.RemoveAt(0);
        var group = Groups.FirstOrDefault(g => g.Id == closed.Group);
        var tab = CreateTab(closed.Url, activate: true, index: group is null ? null : EndOf(group), group: group);
        tab.IsPinned = closed.Pinned;
    }

    private void DisposeWebView(BrowserTab tab)
    {
        var webView = tab.WebView;
        if (webView is null)
        {
            return;
        }

        tab.WebView = null;
        tab.GpcScriptId = null;
        NetworkMonitor?.Detach(tab);
        WebHost.Children.Remove(webView);
        try
        {
            webView.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn("Web view disposal failed.", ex);
        }

        Context.EnsureWorkerRequestFilter(IsPrivate); // hand the worker filter to another web view if this one had it
    }

    private void OnDownloadOwnerIdle(object? sender, CoreWebView2 owner)
    {
        var orphan = _orphanWebViews.FirstOrDefault(w => ReferenceEquals(w.LiveCore(), owner));
        if (orphan != null)
        {
            if (ReferenceEquals(_shownOrphan, orphan))
            {
                HideOrphanPanelPage();
            }

            _orphanWebViews.Remove(orphan);
            WebHost.Children.Remove(orphan);
            orphan.Dispose();
        }
    }

    private WebView2? _shownOrphan;

    /// <summary>
    /// Shows the engine's download panel of <paramref name="owner"/> if it is a page of this window (an open tab,
    /// or a closed tab kept alive for its downloads). Measured with WebView2 150: a panel the engine opens while
    /// the window is in the background, or while the page is hidden, is not drawn, yet the engine reports it as
    /// open and ignores further requests to open it. So the window and page come to the front first and the
    /// panel is closed and opened again.
    /// </summary>
    internal bool ShowEngineDownloadPanel(CoreWebView2 owner)
    {
        var tab = Tabs.FirstOrDefault(t => ReferenceEquals(t.WebView.LiveCore(), owner));
        var orphan = tab is null ? _orphanWebViews.FirstOrDefault(w => ReferenceEquals(w.LiveCore(), owner)) : null;
        if (tab is null && orphan is null)
        {
            return false;
        }

        DownloadsPopup.IsOpen = false; // Armkro's own list would cover the panel
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        if (tab != null)
        {
            if (tab != _activeTab)
            {
                ActivateTab(tab);
            }
        }
        else
        {
            // The tab was closed while SmartScreen still held its download: show that page until the panel closes.
            // Web views are separate native windows, so the current page is hidden meanwhile and the closed tab's
            // page raised explicitly.
            _activeTab?.WebView?.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
            orphan!.Visibility = Visibility.Visible;
            orphan.UpdateLayout();
            if (orphan.Handle != IntPtr.Zero)
            {
                NativeMethods.BringChildToTop(orphan.Handle);
            }

            _shownOrphan = orphan;
            owner.IsDefaultDownloadDialogOpenChanged += OnShownOrphanPanelChanged;
            ShowInfoBar("The tab that started this download was closed. Its page is shown until you close the download panel.");
        }

        _ = ReopenEngineDownloadPanelAsync(owner, tab?.WebView ?? orphan!);
        return true;
    }

    private async Task ReopenEngineDownloadPanelAsync(CoreWebView2 owner, WebView2 view)
    {
        try
        {
            await Dispatcher.InvokeAsync(() => view.Focus(), System.Windows.Threading.DispatcherPriority.Background);

            // Measured: a panel requested while the page is not yet drawing again (it was hidden a moment ago) is
            // reported open but not drawn. Wait until the page has painted two frames (animation frames run only
            // for a visible page), at most two seconds (a frozen page never paints).
            var painted = owner.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                "{\"expression\":\"new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(()=>r(1))))\",\"awaitPromise\":true}");
            await Task.WhenAny(painted, Task.Delay(2000));
            if (owner.IsDefaultDownloadDialogOpen)
            {
                owner.CloseDefaultDownloadDialog();
                await Task.Delay(150);
            }

            owner.OpenDefaultDownloadDialog();
        }
        catch (Exception ex)
        {
            Log.Warn("The engine's download panel could not be opened.", ex);
        }
    }

    private void OnShownOrphanPanelChanged(object? sender, object e)
    {
        if (sender is CoreWebView2 { IsDefaultDownloadDialogOpen: false })
        {
            HideOrphanPanelPage();
        }
    }

    private void HideOrphanPanelPage()
    {
        if (_shownOrphan is not { } orphan)
        {
            return;
        }

        _shownOrphan = null;
        if (orphan.LiveCore() is { } core)
        {
            core.IsDefaultDownloadDialogOpenChanged -= OnShownOrphanPanelChanged;
        }

        orphan.Visibility = Visibility.Collapsed;
        UpdateActiveViewVisibility();
    }

    /// <summary>Frees a background tab's engine but keeps its place, title and address (Performance manager, auto-unload).</summary>
    public bool UnloadTab(BrowserTab tab)
    {
        if (tab.IsActive || tab.WebView is null)
        {
            return false;
        }

        if (tab.WebView.LiveCore() is { } core && Downloads.HasActiveDownloads(core))
        {
            return false;
        }

        tab.PendingUrl = string.IsNullOrEmpty(tab.Url) ? tab.PendingUrl : tab.Url;
        DisposeWebView(tab);
        tab.Lifecycle = TabLifecycle.Unloaded;
        tab.IsLoading = false;
        tab.IsPlayingAudio = false;
        return true;
    }

    public async Task<bool> SleepTabAsync(BrowserTab tab)
    {
        if (tab.IsActive || tab.Lifecycle != TabLifecycle.Live || tab.WebView.LiveCore() is not { } core)
        {
            return false;
        }

        // A sleeping page cannot change, so the typed-text check taken now stays valid until it wakes up.
        var work = await DetectUnsavedWorkAsync(tab);
        try
        {
            if (tab.Lifecycle == TabLifecycle.Live && !tab.IsActive && await core.TrySuspendAsync())
            {
                tab.UnsavedWorkBeforeSleep = work;
                tab.Lifecycle = TabLifecycle.Sleeping;
                return true;
            }
        }
        catch (Exception ex)
        {
            Log.Debug("Tab could not sleep: " + ex.Message);
        }

        return false;
    }

    private TabFacts Facts(BrowserTab tab)
    {
        var core = tab.WebView.LiveCore();
        return new TabFacts(
            tab.IsActive, tab.IsPinned, core != null, tab.Lifecycle == TabLifecycle.Sleeping, tab.IsPlayingAudio, tab.LastAudible,
            tab.UsesCaptureDevices, tab.PendingPermission != null, core != null && Downloads.HasActiveDownloads(core),
            DomainUtils.SiteListContains(Settings.Performance.NeverSleepSites, tab.PageHost), tab.LastActivated);
    }

    /// <summary>
    /// Background-tab policy (see <see cref="TabLifecyclePolicy"/>): low memory priority, then sleep, then unload.
    /// A tab holding text the user typed is never unloaded automatically.
    /// </summary>
    private async Task ManageBackgroundTabsAsync()
    {
        var perf = Settings.Performance;
        var now = TestOverrides.Now;
        foreach (var tab in Tabs.ToList())
        {
            if (tab.IsActive || tab.WebView.LiveCore() is not { } core)
            {
                continue;
            }

            if (perf.LowMemoryForBackgroundTabs && core.MemoryUsageTargetLevel != CoreWebView2MemoryUsageTargetLevel.Low)
            {
                core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            }

            switch (TabLifecyclePolicy.Scheduled(Facts(tab), perf, now))
            {
                case TabAction.Unload:
                    await UnloadAutomaticallyAsync(tab, "unused for " + (int)(now - tab.LastActivated).TotalMinutes + " minutes");
                    break;
                case TabAction.Sleep:
                    await SleepTabAsync(tab);
                    break;
            }
        }

        await UnloadUnderMemoryPressureAsync();
    }

    /// <summary>Unloads a tab on Armkro's own initiative, unless the page holds typed text (or cannot be checked).</summary>
    private async Task<bool> UnloadAutomaticallyAsync(BrowserTab tab, string why)
    {
        var work = await DetectUnsavedWorkAsync(tab);
        if (work != UnsavedWork.None)
        {
            Log.Info($"Kept a background tab loaded ({why}): it {(work == UnsavedWork.Present ? "holds text the user typed" : "could not be checked for typed text")}.");
            return false;
        }

        return Tabs.Contains(tab) && UnloadTab(tab);
    }

    /// <summary>
    /// Sleeping tabs keep their memory (measured: suspending 4 background tabs freed no private memory, while
    /// unloading them freed ~500 MB). When Windows itself is short of memory, unload the background tab unused
    /// the longest (one per check) that is not in use and holds no typed text.
    /// </summary>
    private async Task UnloadUnderMemoryPressureAsync()
    {
        var load = TestOverrides.SystemMemoryLoad();
        if (!TabLifecyclePolicy.UnderMemoryPressure(load))
        {
            return;
        }

        var tabs = Tabs.ToList();
        foreach (var index in TabLifecyclePolicy.PressureCandidates(tabs.Select(Facts).ToList(), Settings.Performance, TestOverrides.Now))
        {
            if (await UnloadAutomaticallyAsync(tabs[index], $"Windows memory use at {load}%"))
            {
                Log.Info($"Unloaded a background tab because Windows memory use is at {load}%.");
                return;
            }
        }
    }

    // ------------------------------------------------------------------ web view creation

    private async Task EnsureWebViewAsync(BrowserTab tab, bool navigate = true)
    {
        if (tab.WebView != null)
        {
            return;
        }

        var url = tab.PendingUrl ?? NewTabTarget();
        var theme = CurrentTheme();
        var webView = new WebView2
        {
            Visibility = tab.IsActive ? ActiveViewVisibility : Visibility.Collapsed,
            DefaultBackgroundColor = ThemeManager.ToDrawingColor(theme.PageBackground),
        };
        tab.WebView = webView;
        tab.Lifecycle = TabLifecycle.Live;
        tab.IsLoading = navigate;
        WebHost.Children.Insert(0, webView);
        UpdateTabStatusPanel();

        try
        {
            var environment = await Context.GetEnvironmentAsync();
            await webView.EnsureCoreWebView2Async(environment, Context.CreateControllerOptions(environment, IsPrivate));
        }
        catch (Exception ex)
        {
            Log.Error("Could not create a web view.", ex);
            if (tab.WebView == webView)
            {
                DisposeWebView(tab);
                tab.FailureReason = "The browser engine could not be started (" + ex.Message.Trim() + ").";
                tab.Lifecycle = TabLifecycle.Crashed;
                tab.IsLoading = false;
                tab.PendingUrl = url;
                UpdateTabStatusPanel();
            }

            return;
        }

        if (tab.WebView != webView || !Tabs.Contains(tab))
        {
            webView.Dispose();
            return;
        }

        if (webView.LiveCore() is not { } created)
        {
            // The engine failed while this view was being created; the tab waits for the next load.
            DisposeWebView(tab);
            tab.Lifecycle = TabLifecycle.Unloaded;
            tab.IsLoading = false;
            tab.PendingUrl = url;
            return;
        }

        StartupTimer.Mark("first web view created");
        ConfigureWebView(tab, webView);
        Context.EnsureWorkerRequestFilter(IsPrivate);
        await TrackUnsavedWorkAsync(tab, created); // before the first document loads
        if (tab.WebView != webView || !Tabs.Contains(tab))
        {
            return;
        }

        // An address entered while the view was being created (typed right after Ctrl+T or at startup) replaced the
        // pending address: that one is wanted, not the one this method started with (0.3.0 lost it).
        var target = tab.PendingUrl ?? url;
        tab.PendingUrl = null;
        if (navigate || target != url)
        {
            NavigateTab(tab, target); // waits for the full filter lists if they are still loading
        }

        WebViewReady?.Invoke(tab);
    }

    private void ApplyEngineSettings(CoreWebView2 core)
    {
        var privacy = Settings.Privacy;
        var s = core.Settings;
        s.IsPasswordAutosaveEnabled = privacy.PasswordAutosave && !IsPrivate;
        s.IsGeneralAutofillEnabled = privacy.GeneralAutofill && !IsPrivate;
        try
        {
            var profile = core.Profile;
            profile.PreferredTrackingPreventionLevel = privacy.TrackingPrevention switch
            {
                TrackingPreventionLevel.None => CoreWebView2TrackingPreventionLevel.None,
                TrackingPreventionLevel.Basic => CoreWebView2TrackingPreventionLevel.Basic,
                TrackingPreventionLevel.Strict => CoreWebView2TrackingPreventionLevel.Strict,
                _ => CoreWebView2TrackingPreventionLevel.Balanced,
            };
            profile.PreferredColorScheme = Settings.Appearance.WebColorScheme switch
            {
                WebColorScheme.Light => CoreWebView2PreferredColorScheme.Light,
                WebColorScheme.Dark => CoreWebView2PreferredColorScheme.Dark,
                WebColorScheme.System => CoreWebView2PreferredColorScheme.Auto,
                _ => CurrentTheme().IsDark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light,
            };
            var folder = Settings.Downloads.Folder;
            if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
            {
                profile.DefaultDownloadFolderPath = folder;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not apply engine profile settings.", ex);
        }
    }

    private async void UpdateGpcScript(BrowserTab tab, CoreWebView2 core)
    {
        var wanted = Settings.Privacy.SendGlobalPrivacyControl;
        if (wanted && tab.GpcScriptId is null)
        {
            tab.GpcScriptId = "pending";
            try
            {
                tab.GpcScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(GpcScript);
            }
            catch
            {
                tab.GpcScriptId = null;
            }
        }
        else if (!wanted && tab.GpcScriptId is { } id && id != "pending")
        {
            core.RemoveScriptToExecuteOnDocumentCreated(id);
            tab.GpcScriptId = null;
        }
    }

    /// <summary>Registers, replaces or removes the built-in YouTube ad script so it matches the current settings.</summary>
    private async void UpdateYouTubeScript(BrowserTab tab, CoreWebView2 core)
    {
        var wanted = _blocker.YouTubeAdScript();
        if (wanted == tab.YouTubeScriptText)
        {
            return;
        }

        var old = tab.YouTubeScriptId;
        tab.YouTubeScriptText = wanted;
        tab.YouTubeScriptId = null;
        try
        {
            if (old is not null)
            {
                core.RemoveScriptToExecuteOnDocumentCreated(old);
            }

            if (wanted is not null)
            {
                var id = await core.AddScriptToExecuteOnDocumentCreatedAsync(wanted);
                if (tab.YouTubeScriptText == wanted)
                {
                    tab.YouTubeScriptId = id;
                }
                else
                {
                    core.RemoveScriptToExecuteOnDocumentCreated(id); // settings changed again meanwhile
                }
            }
        }
        catch (Exception ex)
        {
            tab.YouTubeScriptText = null;
            Log.Warn("Could not update the YouTube ad script.", ex);
        }
    }

    private void ConfigureWebView(BrowserTab tab, WebView2 webView)
    {
        var core = webView.LiveCore()!; // checked by the caller
        var s = core.Settings;
        s.AreBrowserAcceleratorKeysEnabled = false; // Armkro handles browser shortcuts itself
        s.AreDefaultContextMenusEnabled = true;
        s.AreDevToolsEnabled = true;
        s.IsStatusBarEnabled = true;
        s.IsZoomControlEnabled = true;
        s.IsPinchZoomEnabled = true;
        s.IsSwipeNavigationEnabled = true;
        s.IsBuiltInErrorPageEnabled = true;
        s.IsReputationCheckingRequired = true; // Microsoft Defender SmartScreen stays on
        s.AreHostObjectsAllowed = false;
        s.IsWebMessageEnabled = false; // pages never get a channel to the browser
        ApplyEngineSettings(core);
        UpdateGpcScript(tab, core);
        UpdateYouTubeScript(tab, core);

        core.SetVirtualHostNameToFolderMapping(WebAssets.Host, Context.WebDirectory, CoreWebView2HostResourceAccessKind.Deny);

        // Requests made by the page, all of its iframes (also cross-site ones in their own process) and its
        // dedicated workers. (The older two-argument overload is deprecated and missed cross-site iframes.)
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.Document);
        core.WebResourceRequested += (_, e) =>
        {
            using var perf = UiPerf.Measure("engine: WebResourceRequested");
            if (e.RequestedSourceKind == CoreWebView2WebResourceRequestSourceKinds.Document)
            {
                _blocker.OnWebResourceRequested(tab, core, e);
            }
            else
            {
                _blocker.OnWorkerResourceRequested(core, e); // service and shared workers (see EnsureWorkerRequestFilter)
            }
        };

        core.NavigationStarting += (_, e) => { using var perf = UiPerf.Measure("engine: NavigationStarting"); OnNavigationStarting(tab, core, e); };
        core.SourceChanged += (_, e) => { using var perf = UiPerf.Measure("engine: SourceChanged"); OnSourceChanged(tab, core, e); };
        core.ContentLoading += (_, _) =>
        {
            using var perf = UiPerf.Measure("engine: ContentLoading");
            _blocker.OnPageCommitted(tab, core.Source);
            try
            {
                tab.FrameId = core.FrameId; // the main frame can change on cross-site navigations
            }
            catch
            {
                // older runtimes
            }

            if (tab == _activeTab)
            {
                UpdateSiteInfoButton();
                UpdateShield();
                UpdateBlockingButton();
            }
        };
        core.DOMContentLoaded += (_, _) => { using var perf = UiPerf.Measure("engine: DOMContentLoaded (element hiding)"); InjectCosmeticFilters(tab, core); };
        core.NavigationCompleted += (_, e) => { using var perf = UiPerf.Measure("engine: NavigationCompleted"); OnNavigationCompleted(tab, core, e); };
        core.HistoryChanged += (_, _) =>
        {
            using var perf = UiPerf.Measure("engine: HistoryChanged");
            tab.CanGoBack = core.CanGoBack;
            tab.CanGoForward = core.CanGoForward;
            if (tab == _activeTab)
            {
                UpdateNavigationButtons();
            }
        };
        core.DocumentTitleChanged += (_, _) => { using var perf = UiPerf.Measure("engine: DocumentTitleChanged"); OnTitleChanged(tab, core); };
        core.FaviconChanged += async (_, _) => await LoadFaviconAsync(tab, core);
        core.IsDocumentPlayingAudioChanged += (_, _) =>
        {
            tab.IsPlayingAudio = core.IsDocumentPlayingAudio;
            tab.LastAudible = DateTime.Now; // started or stopped: a paused video or call still counts as in use for a while
        };
        core.ScreenCaptureStarting += (_, _) => tab.UsesCaptureDevices = true;
        core.IsMutedChanged += (_, _) => tab.IsMuted = core.IsMuted;
        core.ContainsFullScreenElementChanged += (_, _) =>
        {
            if (tab == _activeTab)
            {
                SetFullscreen(core.ContainsFullScreenElement, html: true);
            }
        };
        core.NewWindowRequested += (_, e) => OnNewWindowRequested(tab, core, e);
        core.WindowCloseRequested += (_, _) => Dispatcher.BeginInvoke(() => CloseTab(tab));
        core.DownloadStarting += (_, e) => Downloads.HandleDownloadStarting(core, e, this);
        core.PermissionRequested += (_, e) => OnPermissionRequested(tab, e);
        EnginePermissions.CleanOnce(core.Profile);
        core.ProcessFailed += (_, e) => OnProcessFailed(tab, e);
        core.ContextMenuRequested += (_, e) => OnContextMenuRequested(tab, core, e);
        core.ServerCertificateErrorDetected += (_, e) =>
            LogSecurity(SecurityEventKinds.CertificateError, SecuritySeverity.Warning, e.RequestUri, e.ErrorStatus.ToString());
        webView.GotFocus += (_, _) =>
        {
            if (tab == _activeTab)
            {
                OnWebViewFocused();
            }
        };
        webView.ZoomFactorChanged += (_, _) =>
        {
            tab.Zoom = webView.ZoomFactor;
            if (tab == _activeTab)
            {
                UpdateZoomButton();
            }
        };

        if (tab.IsMuted)
        {
            core.IsMuted = true;
        }

        try
        {
            tab.FrameId = core.FrameId;
        }
        catch
        {
            tab.FrameId = null;
        }

        // Connection/certificate details for the site-information panel.
        var securityEvents = core.GetDevToolsProtocolEventReceiver("Security.visibleSecurityStateChanged");
        securityEvents.DevToolsProtocolEventReceived += (_, e) =>
        {
            if (WebAssets.IsInternal(core.Source))
            {
                return;
            }

            tab.Security = SiteSecurity.FromDevTools(e.ParameterObjectAsJson, core.Source);
            if (tab == _activeTab)
            {
                UpdateSiteInfoButton();
            }
        };
        _ = EnableSecurityDomainAsync(core);
    }

    private static async Task EnableSecurityDomainAsync(CoreWebView2 core)
    {
        try
        {
            await core.CallDevToolsProtocolMethodAsync("Security.enable", "{}");
        }
        catch (Exception ex)
        {
            Log.Debug("Security domain unavailable: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ navigation

    public void NavigateActive(string url) => NavigateTab(_activeTab ?? NewTab(), url);

    public void NavigateTab(BrowserTab tab, string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        if (!Context.Filters.FullEngineReady.IsCompleted && !WebAssets.IsInternal(url) && tab.WebView.LiveCore() != null)
        {
            // Right after startup: no web page loads before the full lists (including the malicious-site lists)
            // are active, however long building them takes on this PC.
            _ = NavigateWhenFiltersReadyAsync(tab, url);
            return;
        }

        if (tab.WebView.LiveCore() is { } core)
        {
            try
            {
                core.Navigate(WebAssets.WithToken(url, tab.InternalToken));
            }
            catch (ArgumentException)
            {
                ShowInfoBar($"Armkro can't open this address: {url}", warning: true);
            }
        }
        else
        {
            tab.PendingUrl = url;
            if (tab.IsActive || tab.Lifecycle == TabLifecycle.Live)
            {
                if (tab.Lifecycle == TabLifecycle.Crashed)
                {
                    tab.Lifecycle = TabLifecycle.NotLoaded;
                }

                _ = EnsureWebViewAsync(tab);
            }
        }
    }

    private static bool _filterWaitWarningShown;

    private async Task NavigateWhenFiltersReadyAsync(BrowserTab tab, string url)
    {
        tab.IsLoading = true;
        tab.PendingUrl = url;
        await Context.Filters.WaitForFullEngineAsync(TimeSpan.FromSeconds(60));
        StartupTimer.Mark("first navigation released after the full filter lists");
        if (!Context.Filters.FullEngineReady.IsCompleted && !_filterWaitWarningShown)
        {
            // Safety net only (a build that never finishes): say so instead of pretending to be protected.
            _filterWaitWarningShown = true;
            Log.Error("The full filter lists were not ready after 60 s; continuing with the built-in lists.");
            ShowInfoBar("Ad, tracker and dangerous-site lists are still loading. Pages opened now are not fully protected.", warning: true);
        }

        if (!Tabs.Contains(tab) || tab.WebView.LiveCore() is not { } core)
        {
            return;
        }

        tab.PendingUrl = null;
        try
        {
            core.Navigate(WebAssets.WithToken(url, tab.InternalToken));
        }
        catch (ArgumentException)
        {
            ShowInfoBar($"Armkro can't open this address: {url}", warning: true);
        }
    }

    private void OnNavigationStarting(BrowserTab tab, CoreWebView2 core, CoreWebView2NavigationStartingEventArgs e)
    {
        var uri = e.Uri;
        if (WebAssets.IsAction(uri))
        {
            e.Cancel = true;
            // Only Armkro's own pages send actions, and never through a redirect: a server that answers a
            // navigation started from the new tab page with a redirect to the action address must not be able to
            // trigger one (the engine still reports the internal page as the source during that redirect).
            // The action must also carry this tab's secret, which only the internal page shown in this tab knows:
            // a page that opened this tab as a pop-up and sets its location to an action address does not.
            if (WebAssets.IsInternal(core.Source) && !e.IsRedirected
                && WebAssets.TokenMatches(WebAssets.ActionToken(uri), tab.InternalToken)
                && WebAssets.TokenMatches(WebAssets.PageToken(core.Source), tab.InternalToken))
            {
                Dispatcher.BeginInvoke(() => HandleInternalAction(tab, uri));
            }
            else
            {
                Log.Warn("Ignored an internal action that Armkro's own page in this tab did not send.");
            }

            return;
        }

        if (WebAssets.IsInternalHost(uri)
            && !(WebAssets.IsInternal(uri) && WebAssets.TokenMatches(WebAssets.PageToken(uri), tab.InternalToken)))
        {
            // Armkro's pages are opened only by Armkro (with the tab's secret). A web page may not navigate a tab
            // to them, for example to show its own text under "armkro://warning".
            e.Cancel = true;
            Log.Warn("Blocked a navigation to an internal page that Armkro did not start.");
            return;
        }

        if (!WebAssets.IsInternal(uri) && DomainUtils.GetHost(uri) is { } host && !tab.BypassedDangerousHosts.Contains(host))
        {
            var verdict = _blocker.CheckNavigation(uri);
            if (verdict.Blocked)
            {
                e.Cancel = true;
                var list = _blocker.ListName(verdict);
                LogSecurity(SecurityEventKinds.MaliciousSiteBlocked, SecuritySeverity.Critical, uri, $"Listed in {list}");
                tab.LastBlockedUrl = uri;
                Dispatcher.BeginInvoke(() => core.Navigate(WebAssets.WithToken(WebAssets.WarningUrl(uri,
                    "This site is on a list of sites known to distribute malware or steal personal information.", list), tab.InternalToken)));
                return;
            }
        }

        tab.NavigatingUrl = uri;
        tab.IsLoading = true;
        if (!e.IsRedirected)
        {
            tab.UsesCaptureDevices = false; // a new page has not been allowed the camera or microphone yet
            tab.UnsavedWorkBeforeSleep = null;
            tab.Security = SiteSecurity.ForUrl(uri);
            tab.BlockedCount = 0;
            tab.BlockedByCategory.Clear();
            tab.BlockedPopupUrl = null;
            if (tab.PendingPermission is { } pending)
            {
                pending.Complete(null);
                tab.PendingPermission = null;
            }
        }

        if (tab == _activeTab)
        {
            UpdateNavigationButtons();
            UpdateInfoBars();
            UpdateShield();
        }
    }

    private void OnSourceChanged(BrowserTab tab, CoreWebView2 core, CoreWebView2SourceChangedEventArgs e)
    {
        tab.Url = core.Source;
        if (WebAssets.IsInternal(tab.Url))
        {
            tab.Favicon = AppIcon;
        }
        else if (e.IsNewDocument && ReferenceEquals(tab.Favicon, AppIcon))
        {
            tab.Favicon = null; // FaviconChanged supplies the site's icon if it has one
        }

        if (!e.IsNewDocument)
        {
            // Same-document navigation (single-page apps): record it like a visit.
            RecordHistory(tab, core.Source, core.DocumentTitle);
        }

        if (tab == _activeTab)
        {
            UpdateAddressBarText();
            UpdateStar();
            UpdateSiteInfoButton();
        }

        ScheduleSessionSave();
    }

    private void OnNavigationCompleted(BrowserTab tab, CoreWebView2 core, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.IsSuccess && tab.NavigatingUrl is { } target && target.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            tab.Url = target; // the engine keeps the previous Source for data: URLs
        }
        else if (!string.IsNullOrEmpty(core.Source) && core.Source != tab.Url)
        {
            tab.Url = core.Source;
        }

        StartupTimer.Mark("first page loaded", withRuntime: true);
        tab.IsLoading = false;
        tab.NavigatingUrl = null;
        tab.CanGoBack = core.CanGoBack;
        tab.CanGoForward = core.CanGoForward;
        if (e.IsSuccess)
        {
            if (WebAssets.IsInternal(tab.Url))
            {
                tab.Security = SiteSecurity.None with { Kind = ConnectionKind.Internal };
            }
            else if (tab.Security.Kind == ConnectionKind.None && tab.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                // The engine only completes an HTTPS navigation after validating the certificate;
                // details are filled in by the DevTools security event when it arrives.
                tab.Security = SiteSecurity.None with { Kind = ConnectionKind.Secure };
            }

            RecordHistory(tab, core.Source, core.DocumentTitle);
            if (WebAssets.IsNewTab(core.Source))
            {
                _ = RenderNewTabPageAsync(tab);
            }
        }
        else if (e.WebErrorStatus is CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect or CoreWebView2WebErrorStatus.CertificateExpired
                     or CoreWebView2WebErrorStatus.CertificateRevoked or CoreWebView2WebErrorStatus.CertificateIsInvalid
                     or CoreWebView2WebErrorStatus.ClientCertificateContainsErrors)
        {
            tab.Security = new SiteSecurity(ConnectionKind.Broken, null, null, null, null, "The site's certificate is not valid: " + e.WebErrorStatus);
        }

        if (tab == _activeTab)
        {
            UpdateAddressBarText();
            UpdateNavigationButtons();
            UpdateSiteInfoButton();
            UpdateStar();
            if (WebAssets.IsNewTab(core.Source) && !AddressBar.IsKeyboardFocused)
            {
                FocusAddressBar();
            }
        }
    }

    private void RecordHistory(BrowserTab tab, string url, string? title)
    {
        if (IsPrivate || !Settings.General.RecordHistory || string.IsNullOrEmpty(url)
            || !(url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            || WebAssets.IsInternal(url))
        {
            return;
        }

        try
        {
            using (UiPerf.Measure("database: history visit")) { Context.Db.History.AddVisit(url, title); }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not record history.", ex);
        }
    }

    private void OnTitleChanged(BrowserTab tab, CoreWebView2 core)
    {
        var title = core.DocumentTitle;
        if (string.IsNullOrWhiteSpace(title))
        {
            title = WebAssets.IsNewTab(core.Source) ? "New tab" : DomainUtils.GetHost(core.Source) ?? core.Source;
        }

        tab.Title = title;
        if (!IsPrivate && Settings.General.RecordHistory && !WebAssets.IsInternal(core.Source))
        {
            try
            {
                using (UiPerf.Measure("database: history title")) { Context.Db.History.UpdateTitle(core.Source, title); }
            }
            catch
            {
                // non-critical
            }
        }

        if (tab == _activeTab)
        {
            UpdateWindowTitle();
        }
    }

    private static async Task LoadFaviconAsync(BrowserTab tab, CoreWebView2 core)
    {
        if (WebAssets.IsInternal(core.Source))
        {
            tab.Favicon = AppIcon;
            return;
        }

        try
        {
            if (string.IsNullOrEmpty(core.FaviconUri))
            {
                tab.Favicon = null;
                return;
            }

            using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream is null)
            {
                tab.Favicon = null;
                return;
            }

            // The engine's stream is not seekable; the image decoder needs a seekable copy.
            var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            if (memory.Length == 0)
            {
                tab.Favicon = null;
                return;
            }

            memory.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 32;
            image.StreamSource = memory;
            image.EndInit();
            image.Freeze();
            tab.Favicon = image;
        }
        catch (Exception ex)
        {
            Log.Warn("Favicon unavailable: " + ex.GetType().Name + ": " + ex.Message);
            tab.Favicon = null;
        }
    }

    private void InjectCosmeticFilters(BrowserTab tab, CoreWebView2 core)
    {
        var css = _blocker.CosmeticCss(tab);
        if (css.Length > 0)
        {
            _ = core.ExecuteScriptAsync(FilterEngine.BuildCssInjectionScript(css));
        }
    }

    private async void OnNewWindowRequested(BrowserTab tab, CoreWebView2 core, CoreWebView2NewWindowRequestedEventArgs e)
    {
        var uri = e.Uri;
        if (WebAssets.IsInternal(uri) && !WebAssets.IsInternal(core.Source))
        {
            e.Handled = true; // web pages may not open Armkro's internal pages
            return;
        }

        if (!e.IsUserInitiated)
        {
            var origin = DomainUtils.GetOrigin(core.Source);
            var allowed = !IsPrivate && origin != null && Context.Db.Permissions.Get(origin, PermissionInfo.Popups) == SitePermissionState.Allow;
            if (!allowed)
            {
                e.Handled = true;
                tab.BlockedPopupUrl = uri;
                if (tab == _activeTab)
                {
                    UpdateInfoBars();
                }

                return;
            }
        }

        var deferral = e.GetDeferral();
        try
        {
            var background = (NativeMethods.CurrentModifiers() & ModifierKeys.Control) != 0;
            // Activate only after the engine exists: activating first started a normal load of the new tab page in
            // it, so the engine was not ready here, the pop-up lost its address and opener, and showed the new tab
            // page instead (measured with the end-to-end test WarningPageTests).
            var newTab = CreateTab(null, activate: false, opener: tab, loadNow: false);
            newTab.Title = uri;
            await EnsureWebViewAsync(newTab, navigate: false);
            if (newTab.WebView.LiveCore() is { } newCore)
            {
                e.NewWindow = newCore;
            }

            e.Handled = true;
            if (!background && Tabs.Contains(newTab))
            {
                ActivateTab(newTab);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not open the new window as a tab.", ex);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void OnPermissionRequested(BrowserTab tab, CoreWebView2PermissionRequestedEventArgs e)
    {
        if (!PermissionInfo.IsManaged(e.PermissionKind))
        {
            return; // the engine's own policy applies (autoplay, storage, ...)
        }

        var origin = DomainUtils.GetOrigin(e.Uri) ?? e.Uri;
        var kind = e.PermissionKind.ToString();
        if (!IsPrivate)
        {
            var stored = Context.Db.Permissions.Get(origin, kind);
            if (stored != SitePermissionState.Ask)
            {
                if (stored == SitePermissionState.Allow && e.PermissionKind is CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone)
                {
                    tab.UsesCaptureDevices = true;
                }

                e.State = stored == SitePermissionState.Allow ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                e.SavesInProfile = false;
                e.Handled = true;
                return;
            }
        }

        var deferral = e.GetDeferral();
        try
        {
            tab.PendingPermission?.Complete(null);
            var prompt = new PermissionPrompt(origin, e.PermissionKind);
            tab.PendingPermission = prompt;
            if (tab == _activeTab)
            {
                UpdateInfoBars();
            }

            var allow = await prompt.Result;
            if (tab.PendingPermission == prompt)
            {
                tab.PendingPermission = null;
            }

            if (tab == _activeTab)
            {
                UpdateInfoBars();
            }

            e.State = allow switch
            {
                true => CoreWebView2PermissionState.Allow,
                false => CoreWebView2PermissionState.Deny,
                _ => CoreWebView2PermissionState.Default,
            };
            if (allow == true && e.PermissionKind is CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone)
            {
                tab.UsesCaptureDevices = true; // never put a call or recording to sleep
            }
            e.SavesInProfile = false;
            e.Handled = true;
            if (allow.HasValue && !IsPrivate)
            {
                if (prompt.Remember)
                {
                    Context.Db.Permissions.Set(origin, kind, allow.Value ? SitePermissionState.Allow : SitePermissionState.Block);
                }

                LogSecurity(allow.Value ? SecurityEventKinds.PermissionGranted : SecurityEventKinds.PermissionDenied, SecuritySeverity.Info, origin,
                    PermissionInfo.Name(e.PermissionKind) + (prompt.Remember ? " (remembered)" : " (this time only)"));
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Permission request failed.", ex);
        }
        finally
        {
            deferral.Complete();
        }
    }

    /// <summary>
    /// A page's own process ended: only the tabs whose page lived in that process show the crash panel (with
    /// their address kept for Reload); every other tab, and its typed text, is untouched. Failures of the
    /// engine's browser process are handled once for all windows (AppServices.OnBrowserProcessExited); GPU,
    /// network and utility processes are restarted by the engine itself.
    /// </summary>
    private void OnProcessFailed(BrowserTab tab, CoreWebView2ProcessFailedEventArgs e)
    {
        Log.Warn($"Process failure: {e.ProcessFailedKind} ({e.Reason}, exit {e.ExitCode}).");
        switch (e.ProcessFailedKind)
        {
            case CoreWebView2ProcessFailedKind.RenderProcessExited:
                Dispatcher.BeginInvoke(() =>
                {
                    if (!Tabs.Contains(tab) || tab.WebView is null)
                    {
                        return;
                    }

                    tab.PendingUrl = string.IsNullOrEmpty(tab.Url) ? tab.PendingUrl : tab.Url;
                    DisposeWebView(tab);
                    tab.FailureReason = e.Reason switch
                    {
                        CoreWebView2ProcessFailedReason.OutOfMemory => "The page ran out of memory.",
                        CoreWebView2ProcessFailedReason.Terminated => "The page's process was ended by another program (for example Task Manager).",
                        CoreWebView2ProcessFailedReason.LaunchFailed => "The page's process could not be started.",
                        _ => null,
                    };
                    tab.Lifecycle = TabLifecycle.Crashed;
                    tab.IsLoading = false;
                    tab.IsPlayingAudio = false;
                    if (tab == _activeTab)
                    {
                        UpdateTabStatusPanel();
                    }
                });
                break;
            case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
                Dispatcher.BeginInvoke(() => ShowInfoBar($"\"{tab.Title}\" is not responding.", "Reload page", () => ReloadCrashed(tab), warning: true));
                break;
        }
    }

    private void ReloadCrashed(BrowserTab tab)
    {
        if (!Tabs.Contains(tab))
        {
            return;
        }

        tab.PendingUrl = string.IsNullOrEmpty(tab.Url) ? tab.PendingUrl : tab.Url;
        DisposeWebView(tab);
        tab.FailureReason = null;
        tab.Lifecycle = TabLifecycle.NotLoaded;
        if (tab.IsActive)
        {
            _ = EnsureWebViewAsync(tab);
        }
    }

    private void TabStatusButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab is { } tab)
        {
            tab.FailureReason = null;
            tab.Lifecycle = TabLifecycle.NotLoaded;
            _ = EnsureWebViewAsync(tab);
        }
    }

    private void UpdateTabStatusPanel()
    {
        var tab = _activeTab;
        if (tab is { IsCrashed: true })
        {
            TabStatusGlyph.Text = Glyphs.Error;
            TabStatusTitle.Text = tab.FailureReason is null ? "This page crashed" : "This page could not be displayed";
            TabStatusText.Text = (tab.FailureReason ?? "Something went wrong while displaying this page.") +
                                 " Your other tabs are still open. Text typed into this page that had not been sent or saved could not be kept.";
            TabStatusButton.Content = "Reload";
            TabStatusPanel.Visibility = Visibility.Visible;
            A11y.Announce(TabStatusText, TabStatusTitle.Text + ". " + TabStatusText.Text);
#if ARMKRO_TESTHOOKS
            Armkro.App.Testing.TestHooks.Record("crash-panel", TabStatusTitle.Text + " | " + TabStatusText.Text);
#endif
        }
        else
        {
            TabStatusPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void OnContextMenuRequested(BrowserTab tab, CoreWebView2 core, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        try
        {
            var environment = core.Environment;
            var target = e.ContextMenuTarget;
            var items = e.MenuItems;

            CoreWebView2ContextMenuItem Item(string label, Action action)
            {
                var item = environment.CreateContextMenuItem(label, null, CoreWebView2ContextMenuItemKind.Command);
                item.CustomItemSelected += (_, _) => Dispatcher.BeginInvoke(action);
                return item;
            }

            if (target.HasLinkUri && IsOpenableUrl(target.LinkUri))
            {
                var link = target.LinkUri;
                var position = items.ToList().FindIndex(i => i.Name == "openLinkInNewWindow");
                if (position >= 0)
                {
                    items.RemoveAt(position);
                }
                else
                {
                    position = 0;
                }

                items.Insert(position, Item("Open link in new tab", () => CreateTab(link, activate: false, opener: tab)));
                if (!IsPrivate)
                {
                    items.Insert(position + 1, Item("Open link in private window", () => App.Services.OpenWindow(Context, true, urls: [link])));
                }
            }

            if (target.HasSelection && !string.IsNullOrWhiteSpace(target.SelectionText))
            {
                var text = target.SelectionText.Trim();
                var engine = SearchEngines.Resolve(Settings.Search);
                var label = text.Length > 30 ? text[..30] + "…" : text;
                label = label.Replace('\n', ' ').Replace('\r', ' ');
                var copyIndex = items.ToList().FindIndex(i => i.Name == "copy");
                items.Insert(copyIndex >= 0 ? copyIndex + 1 : 0,
                    Item($"Search {engine.Name} for “{label}”", () => CreateTab(engine.BuildSearchUrl(text), activate: true, opener: tab)));
            }

            if (target.Kind == CoreWebView2ContextMenuTargetKind.Image && target.HasSourceUri && IsOpenableUrl(target.SourceUri))
            {
                var source = target.SourceUri;
                items.Insert(0, Item("Open image in new tab", () => CreateTab(source, activate: false, opener: tab)));
            }

            if (target.Kind == CoreWebView2ContextMenuTargetKind.Page && !target.HasLinkUri && !target.HasSelection && !target.IsEditable)
            {
                items.Add(environment.CreateContextMenuItem(string.Empty, null, CoreWebView2ContextMenuItemKind.Separator));
                items.Add(Item("Bookmark this page", () => ShowBookmarkPopup(addIfMissing: true)));
                if (!WebAssets.IsInternal(core.Source))
                {
                    items.Add(Item("View page source", () => CreateTab("view-source:" + core.Source, activate: true, opener: tab)));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Context menu customisation failed.", ex);
        }
    }

    private static bool IsWebUrl(string? url)
        => url != null && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    private static bool IsOpenableUrl(string? url)
        => url != null && (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                           || url.StartsWith("file:", StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------ internal pages

    private async Task RenderNewTabPageAsync(BrowserTab tab)
    {
        var core = tab.WebView.LiveCore();
        if (core is null || !WebAssets.IsNewTab(core.Source))
        {
            return;
        }

        var ntp = Settings.NewTabPage;
        var engine = SearchEngines.Resolve(Settings.Search);
        var theme = CurrentTheme();
        var shortcuts = ntp.Shortcuts.Where(s => IsOpenableUrl(s.Url)).ToList();
        IReadOnlyList<TopSite> topSites = Array.Empty<TopSite>();
        if (ntp.ShowTopSites && !IsPrivate)
        {
            try
            {
                topSites = Context.Db.History.TopSites(ntp.MaxTopSites, ntp.HiddenTopSites.Concat(shortcuts.Select(s => s.Url)));
            }
            catch (Exception ex)
            {
                Log.Warn("Could not read top sites.", ex);
            }
        }

        var background = ntp.BackgroundImage is { Length: > 0 } file && File.Exists(Path.Combine(Context.WebDirectory, file)) ? file : null;
        var data = new
        {
            engineName = engine.Name,
            showSearch = ntp.ShowSearchBox,
            showClock = ntp.ShowClock,
            showShortcuts = ntp.ShowShortcuts,
            showTopSites = ntp.ShowTopSites && !IsPrivate,
            columns = ntp.ShortcutColumns,
            greeting = ntp.Greeting,
            isPrivate = IsPrivate,
            background,
            dim = ntp.BackgroundDim,
            shortcuts = shortcuts.Select(s => new { title = s.Title, url = s.Url }),
            topSites = topSites.Select(t => new { title = string.IsNullOrWhiteSpace(t.Title) ? DomainUtils.GetHost(t.Url) : t.Title, url = t.Url }),
            theme = new
            {
                page = theme.PageBackground,
                surface = theme.SurfaceAlt,
                hover = theme.Hover,
                border = theme.Border,
                text = theme.Text,
                muted = theme.TextMuted,
                accent = theme.Accent,
                accentText = theme.AccentText,
                font = theme.FontFamily,
                radius = theme.Corners switch { Core.Themes.CornerStyle.Square => 0, Core.Themes.CornerStyle.Slight => 6, _ => 14 },
                dark = theme.IsDark,
            },
        };
        var json = JsonSerializer.Serialize(data);
        try
        {
            await core.ExecuteScriptAsync($"window.armkroRender && window.armkroRender({json});");
        }
        catch (Exception ex)
        {
            Log.Debug("New tab page render failed: " + ex.Message);
        }
    }

    private void HandleInternalAction(BrowserTab tab, string actionUrl)
    {
        var query = ParseQuery(actionUrl);
        var type = query.GetValueOrDefault("type");
        var ntp = Settings.NewTabPage;
        switch (type)
        {
            case "search":
                if (Omnibox.ToNavigableUrl(query.GetValueOrDefault("q"), SearchEngines.Resolve(Settings.Search)) is { } target)
                {
                    if (Omnibox.Interpret(query.GetValueOrDefault("q")).Kind == OmniboxKind.Internal)
                    {
                        OpenInternalUrl(query.GetValueOrDefault("q")!);
                    }
                    else
                    {
                        NavigateTab(tab, target);
                    }
                }

                break;
            case "open":
                if (query.GetValueOrDefault("url") is { } url && IsWebUrl(url) && !WebAssets.IsInternalHost(url))
                {
                    NavigateTab(tab, url);
                }

                break;
            case "addShortcut":
                {
                    var raw = query.GetValueOrDefault("url");
                    var normalized = Omnibox.Interpret(raw);
                    if (normalized.Kind == OmniboxKind.Url && IsOpenableUrl(normalized.Value) && !WebAssets.IsInternalHost(normalized.Value)
                        && ntp.Shortcuts.Count < 40)
                    {
                        var title = query.GetValueOrDefault("title");
                        ntp.Shortcuts.Add(new NewTabShortcut
                        {
                            Url = normalized.Value,
                            Title = string.IsNullOrWhiteSpace(title) ? DomainUtils.GetHost(normalized.Value) ?? normalized.Value : title.Trim(),
                        });
                        Context.SaveSettings();
                    }
                    else
                    {
                        _ = RenderNewTabPageAsync(tab);
                    }

                    break;
                }

            case "removeShortcut":
                ntp.Shortcuts.RemoveAll(s => s.Url == query.GetValueOrDefault("url"));
                Context.SaveSettings();
                break;
            case "hideTopSite":
                if (query.GetValueOrDefault("url") is { } hidden && !ntp.HiddenTopSites.Contains(hidden))
                {
                    ntp.HiddenTopSites.Add(hidden);
                    Context.SaveSettings();
                }

                break;
            case "customize":
                OpenSettings("newtab");
                break;
            case "proceed":
                if (query.GetValueOrDefault("url") is { } dangerous && IsOpenableUrl(dangerous) && DomainUtils.GetHost(dangerous) is { } host)
                {
                    if (!string.Equals(dangerous, tab.LastBlockedUrl, StringComparison.Ordinal))
                    {
                        // Not the address Armkro blocked here (a copied or restored warning page): check it again.
                        // If it is listed, the real warning page is shown and remembers it for the next click.
                        NavigateTab(tab, dangerous);
                        break;
                    }

                    tab.LastBlockedUrl = null;
                    tab.BypassedDangerousHosts.Add(host);
                    LogSecurity(SecurityEventKinds.MaliciousSiteBypassed, SecuritySeverity.Critical, dangerous, "The user chose to continue to a site on a malicious-site list.");
                    NavigateTab(tab, dangerous);
                }

                break;
            case "back":
                if (tab.WebView.LiveCore() is { CanGoBack: true } core)
                {
                    core.GoBack();
                }
                else
                {
                    NavigateTab(tab, NewTabTarget());
                }

                break;
        }
    }

    private static Dictionary<string, string> ParseQuery(string url)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var q = url.IndexOf('?');
        if (q < 0)
        {
            return result;
        }

        foreach (var pair in url[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = Uri.UnescapeDataString((eq < 0 ? pair : pair[..eq]).Replace('+', ' '));
            var value = eq < 0 ? string.Empty : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            result[key] = value;
        }

        return result;
    }

    // ------------------------------------------------------------------ find on page

    public void OpenFindBar()
    {
        if (_activeTab?.WebView.LiveCore() is null)
        {
            return;
        }

        FindBar.Visibility = Visibility.Visible;
        FindBox.Focus();
        FindBox.SelectAll();
        if (FindBox.Text.Length > 0)
        {
            _ = StartFindAsync();
        }
    }

    private void CloseFindBar()
    {
        FindBar.Visibility = Visibility.Collapsed;
        FindCount.Text = string.Empty;
        try
        {
            _activeTab?.WebView.LiveCore()?.Find.Stop();
        }
        catch
        {
            // ignore
        }

        _activeTab?.WebView?.Focus();
    }

    private CoreWebView2Find? _subscribedFind;

    private async Task StartFindAsync()
    {
        if (_activeTab?.WebView.LiveCore() is not { } core)
        {
            return;
        }

        var find = core.Find;
        if (!ReferenceEquals(find, _subscribedFind))
        {
            if (_subscribedFind != null)
            {
                _subscribedFind.MatchCountChanged -= OnFindResultsChanged;
                _subscribedFind.ActiveMatchIndexChanged -= OnFindResultsChanged;
            }

            find.MatchCountChanged += OnFindResultsChanged;
            find.ActiveMatchIndexChanged += OnFindResultsChanged;
            _subscribedFind = find;
        }

        if (string.IsNullOrEmpty(FindBox.Text))
        {
            find.Stop();
            FindCount.Text = string.Empty;
            return;
        }

        var options = core.Environment.CreateFindOptions();
        options.FindTerm = FindBox.Text;
        options.IsCaseSensitive = FindMatchCase.IsChecked == true;
        options.ShouldHighlightAllMatches = true;
        options.SuppressDefaultFindDialog = true;
        try
        {
            await find.StartAsync(options);
        }
        catch (Exception ex)
        {
            Log.Debug("Find failed: " + ex.Message);
        }
    }

    private void OnFindResultsChanged(object? sender, object e)
    {
        if (sender is CoreWebView2Find find)
        {
            FindCount.Text = find.MatchCount == 0 ? "No results" : $"{find.ActiveMatchIndex} of {find.MatchCount}";
        }
    }

    private void FindBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => _ = StartFindAsync();

    private void FindOptions_Changed(object sender, RoutedEventArgs e) => _ = StartFindAsync();

    private void FindBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                FindPrevious();
            }
            else
            {
                FindNext();
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseFindBar();
            e.Handled = true;
        }
    }

    private void FindNext()
    {
        if (_activeTab?.WebView.LiveCore() is { } core && FindBox.Text.Length > 0)
        {
            core.Find.FindNext();
        }
    }

    private void FindPrevious()
    {
        if (_activeTab?.WebView.LiveCore() is { } core && FindBox.Text.Length > 0)
        {
            core.Find.FindPrevious();
        }
    }

    private void FindNext_Click(object sender, RoutedEventArgs e) => FindNext();

    private void FindPrevious_Click(object sender, RoutedEventArgs e) => FindPrevious();

    private void FindClose_Click(object sender, RoutedEventArgs e) => CloseFindBar();

    // ------------------------------------------------------------------ zoom

    public void Zoom(int direction)
    {
        if (_activeTab?.WebView is not { } webView || webView.LiveCore() is null)
        {
            return;
        }

        var current = webView.ZoomFactor;
        double next;
        if (direction == 0)
        {
            next = 1.0;
        }
        else if (direction > 0)
        {
            next = ZoomLevels.FirstOrDefault(z => z > current + 0.001, ZoomLevels[^1]);
        }
        else
        {
            next = ZoomLevels.LastOrDefault(z => z < current - 0.001, ZoomLevels[0]);
        }

        webView.ZoomFactor = next;
        _activeTab.Zoom = next;
        UpdateZoomButton();
    }

    private void ZoomReset_Click(object sender, RoutedEventArgs e) => Zoom(0);

    private void UpdateZoomButton()
    {
        var tab = _activeTab;
        ZoomButton.Visibility = tab is { IsZoomed: true } ? Visibility.Visible : Visibility.Collapsed;
        ZoomButton.Content = tab?.ZoomText;
    }

    // ------------------------------------------------------------------ downloads

    private void OnDownloadStarted(object? sender, DownloadItem item)
    {
        UpdateDownloadsBadge();
        if (Settings.Downloads.OpenPanelWhenStarted && IsActive)
        {
            DownloadsPopup.IsOpen = true;
        }

        item.PropertyChanged += (_, _) => UpdateDownloadsBadge();
    }

    private void UpdateDownloadsBadge()
    {
        var active = Downloads.ActiveCount;
        DownloadsBadge.Visibility = active > 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadsBadgeText.Text = active.ToString();
        DownloadsEmpty.Visibility = Downloads.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DownloadAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DownloadItem item, Tag: string action })
        {
            return;
        }

        switch (action)
        {
            case "pause":
                Downloads.Pause(item);
                break;
            case "resume":
                Downloads.Resume(item);
                break;
            case "cancel":
                Downloads.Cancel(item);
                break;
            case "open":
                Downloads.Open(item, this);
                break;
            case "review":
                DownloadService.Review(item);
                break;
            case "folder":
                DownloadService.ShowInFolder(item);
                break;
        }
    }

    private void DownloadsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DownloadsList.SelectedItem is DownloadItem item)
        {
            Downloads.Open(item, this);
        }
    }

    private void OpenDownloadsFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = Settings.Downloads.Folder is { Length: > 0 } f && Directory.Exists(f) ? f : Core.AppPaths.DefaultDownloadsFolder;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("Could not open the downloads folder.", ex);
        }
    }
}
