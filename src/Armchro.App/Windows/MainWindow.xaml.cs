using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Armchro.App.Browser;
using Armchro.App.Infrastructure;
using Armchro.App.Services;
using Armchro.App.Theming;
using Armchro.Core.Data;
using Armchro.Core.Logging;
using Armchro.Core.Privacy;
using Armchro.Core.Sessions;
using Armchro.Core.Settings;
using Microsoft.Web.WebView2.Core;

namespace Armchro.App.Windows;

/// <summary>A browser window: tab strip, toolbar, address bar and the web views of its tabs.</summary>
public partial class MainWindow : Window, INotifyPropertyChanged
{
    private readonly ContentBlocker _blocker;
    private readonly DispatcherTimer _performanceTimer;
    private readonly DispatcherTimer _sessionSaveTimer;
    private BrowserTab? _activeTab;
    private double _tabWidth = 220;
    private bool _forceClose;
    private FullscreenState? _fullscreen;

    private sealed record FullscreenState(WindowState State, Rect Bounds, bool Html);

    public MainWindow(ProfileContext context, bool isPrivate)
    {
        Context = context;
        IsPrivate = isPrivate;
        StartupTimer.Mark("window: constructor entered");
#if ARMCHRO_TESTHOOKS
        var xamlTimer = System.Diagnostics.Stopwatch.StartNew();
#endif
        InitializeComponent();
#if ARMCHRO_TESTHOOKS
        Testing.TestHooks.WindowXamlMs.Add(Math.Round(xamlTimer.Elapsed.TotalMilliseconds, 1));
#endif
        StartupTimer.Mark("window: XAML loaded");
        DataContext = this;

        _blocker = new ContentBlocker(context, isPrivate);
        _blocker.Blocked += OnRequestBlocked;

        ApplyTheme();
        ApplyLayout();
        UpdateProfileButton();
        StartupTimer.Mark("window: theme and layout applied");

        context.SettingsChanged += OnSettingsChanged;
        context.EnvironmentLost += OnEnvironmentLost;
        context.Filters.EngineChanged += OnFilterEngineChanged;
        context.Db.Bookmarks.Changed += OnBookmarksChanged;
        Downloads.Started += OnDownloadStarted;
        Downloads.OwnerIdle += OnDownloadOwnerIdle;
        Downloads.Items.CollectionChanged += (_, _) => UpdateDownloadsBadge();
        DownloadsList.ItemsSource = Downloads.Items;

        Tabs.CollectionChanged += (_, _) =>
        {
            UpdateStrip();
            ScheduleSessionSave();
        };
        TabStripArea.SizeChanged += (_, _) => RecalculateTabWidth();
        StateChanged += (_, _) => OnWindowStateChanged();
        Activated += (_, _) =>
        {
            StartupTimer.Mark("window: activated");
            ThemeManager.Apply(Application.Current.Resources, CurrentTheme());
            StartupTimer.Mark("window: application theme checked");
        };
        LayoutUpdated += OnFirstLayout;
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewMouseDown += OnPreviewMouseDown;
        Closing += OnClosing;
        Closed += OnClosed;
        SourceInitialized += (_, _) =>
        {
            StartupTimer.Mark("window: native window created");
            OnWindowStateChanged();
        };

        _performanceTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };
        _performanceTimer.Tick += async (_, _) => await ManageBackgroundTabsAsync();
        _performanceTimer.Start();

        _sessionSaveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
        _sessionSaveTimer.Tick += (_, _) =>
        {
            _sessionSaveTimer.Stop();
            if (!IsPrivate && !IsClosing)
            {
                Context.SaveSession();
            }
        };

        RefreshBookmarksBar();
        UpdateDownloadsBadge();
        StartupTimer.Mark("window: bookmarks bar and downloads ready");
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised when a tab's web view is ready (used by the network monitor).</summary>
    public event Action<BrowserTab>? WebViewReady;

    public event Action<BrowserTab>? TabClosed;

    public ProfileContext Context { get; }

    public bool IsPrivate { get; }

    public bool IsClosing { get; private set; }

    public ObservableCollection<BrowserTab> Tabs { get; } = new();

    public BrowserTab? ActiveTab => _activeTab;

    public DownloadService Downloads => IsPrivate ? Context.PrivateDownloads : Context.Downloads;

    public ContentBlocker Blocker => _blocker;

    public NetworkMonitor? NetworkMonitor { get; set; }

    public double TabWidth
    {
        get => _tabWidth;
        private set
        {
            if (Math.Abs(_tabWidth - value) > 0.5)
            {
                _tabWidth = value;
                OnPropertyChanged();
            }
        }
    }

    private BrowserSettings Settings => Context.Settings;

    private void OnFirstLayout(object? sender, EventArgs e)
    {
        LayoutUpdated -= OnFirstLayout;
        StartupTimer.Mark("window: first layout pass done");
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // ------------------------------------------------------------------ setup

    public void Initialize(WindowSession? session, List<string>? urls)
    {
        PlaceWindow(session);
        if (session != null && session.Tabs.Count > 0)
        {
            var groups = session.Groups.ToDictionary(g => g.Id, g => new TabGroup { Id = g.Id, Name = g.Name, Color = g.Color, IsCollapsed = g.Collapsed });
            _stripUpdatesPaused = true; // one update for all tabs below
            foreach (var saved in session.Tabs)
            {
                Tabs.Add(new BrowserTab
                {
                    PendingUrl = saved.Url,
                    Url = saved.Url,
                    Title = string.IsNullOrWhiteSpace(saved.Title) ? saved.Url : saved.Title,
                    IsPinned = saved.Pinned,
                    IsMuted = saved.Muted,
                    Group = saved.Group is { } id ? groups.GetValueOrDefault(id) : null,
                });
            }

            _stripUpdatesPaused = false;
            UpdateStrip();

            ActivateTab(Tabs[Math.Clamp(session.ActiveIndex, 0, Tabs.Count - 1)]);
        }

        if (urls is { Count: > 0 })
        {
            OpenUrls(urls);
        }

        if (Tabs.Count == 0)
        {
            NewTab();
        }

        StartupTimer.Mark("window: tabs created");
    }

    private void PlaceWindow(WindowSession? session)
    {
        var work = SystemParameters.WorkArea;
        double width = 1280, height = 820;
        double left = double.NaN, top = double.NaN;
        if (session != null)
        {
            width = session.Width;
            height = session.Height;
            left = session.Left;
            top = session.Top;
        }
        else if (App.Services.LastActiveWindow is { WindowState: WindowState.Normal } last && last != this)
        {
            width = last.Width;
            height = last.Height;
            left = last.Left + 28;
            top = last.Top + 28;
        }

        Width = Math.Clamp(width, MinWidth, Math.Max(MinWidth, SystemParameters.VirtualScreenWidth));
        Height = Math.Clamp(height, MinHeight, Math.Max(MinHeight, SystemParameters.VirtualScreenHeight));
        var onScreen = !double.IsNaN(left) && !double.IsNaN(top)
                       && left + 100 > SystemParameters.VirtualScreenLeft && top >= SystemParameters.VirtualScreenTop - 10
                       && left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100
                       && top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100;
        if (onScreen)
        {
            // Keep the whole window inside the virtual screen so the title bar can always be reached.
            var maxLeft = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - Width;
            var maxTop = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - Height;
            Left = Math.Max(SystemParameters.VirtualScreenLeft, Math.Min(left, maxLeft));
            Top = Math.Max(SystemParameters.VirtualScreenTop, Math.Min(top, maxTop));
        }
        else
        {
            Width = Math.Min(Width, work.Width - 40);
            Height = Math.Min(Height, work.Height - 40);
            Left = work.Left + ((work.Width - Width) / 2);
            Top = work.Top + ((work.Height - Height) / 2);
        }

        if (session?.Maximized == true)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private Core.Themes.Theme CurrentTheme() => Context.Theme;

    private void ApplyTheme()
    {
        var theme = CurrentTheme();
        ThemeManager.Apply(Resources, theme);
        if (IsPrivate)
        {
            var frame = theme.IsDark ? Color.FromRgb(0x24, 0x1B, 0x33) : Color.FromRgb(0xE6, 0xDE, 0xF5);
            var brush = new SolidColorBrush(frame);
            brush.Freeze();
            Resources["FrameBrush"] = brush;
            PrivateBadge.Visibility = Visibility.Visible;
        }

        if (IsActive)
        {
            ThemeManager.Apply(Application.Current.Resources, theme);
        }

        foreach (var owned in OwnedWindows.OfType<Window>())
        {
            NativeMethods.SetDarkTitleBar(owned, theme.IsDark);
        }

        foreach (var tab in Tabs)
        {
            if (tab.WebView is { } wv)
            {
                wv.DefaultBackgroundColor = ThemeManager.ToDrawingColor(theme.PageBackground);
                if (wv.LiveCore() is { } core)
                {
                    ApplyEngineSettings(core);
                }
            }
        }
    }

    private void ApplyLayout()
    {
        var appearance = Settings.Appearance;
        var buttons = appearance.ToolbarButtons;
        HomeButton.Visibility = buttons.Home ? Visibility.Visible : Visibility.Collapsed;
        BookmarksButton.Visibility = buttons.Bookmarks ? Visibility.Visible : Visibility.Collapsed;
        HistoryButton.Visibility = buttons.History ? Visibility.Visible : Visibility.Collapsed;
        DownloadsButton.Visibility = buttons.Downloads ? Visibility.Visible : Visibility.Collapsed;
        SidebarButton.Visibility = buttons.Sidebar ? Visibility.Visible : Visibility.Collapsed;
        ShieldButton.Visibility = buttons.Shield ? Visibility.Visible : Visibility.Collapsed;
        PerformanceButton.Visibility = buttons.Performance ? Visibility.Visible : Visibility.Collapsed;
        BookmarksBar.Visibility = appearance.ShowBookmarksBar && _fullscreen is null ? Visibility.Visible : Visibility.Collapsed;

        var vertical = appearance.TabPosition != TabPosition.Top;
        TabStripArea.Visibility = vertical ? Visibility.Collapsed : Visibility.Visible;
        WindowTitleText.Visibility = vertical ? Visibility.Visible : Visibility.Collapsed;
        VerticalTabsPanel.Visibility = vertical && _fullscreen is null ? Visibility.Visible : Visibility.Collapsed;
        ApplyVerticalTabs();

        SidebarPanel.Visibility = appearance.SidebarVisible && _fullscreen is null ? Visibility.Visible : Visibility.Collapsed;
        SidebarPanel.Width = Math.Clamp(appearance.SidebarWidth, 220, 600);
        DockPanel.SetDock(SidebarPanel, appearance.SidebarPosition == SidebarPosition.Left ? Dock.Left : Dock.Right);
        SidebarPanel.BorderThickness = appearance.SidebarPosition == SidebarPosition.Left ? new Thickness(0, 0, 1, 0) : new Thickness(1, 0, 0, 0);

        // Docking order: outermost first. Vertical tabs sit outside the sidebar.
        ContentDock.Children.Remove(VerticalTabsPanel);
        ContentDock.Children.Remove(SidebarPanel);
        ContentDock.Children.Insert(0, SidebarPanel);
        ContentDock.Children.Insert(0, VerticalTabsPanel);

        if (SidebarPanel.Visibility == Visibility.Visible)
        {
            RefreshSidebar();
        }

        RecalculateTabWidth();
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        ApplyTheme();
        ApplyLayout();
        UpdateProfileButton();
        foreach (var tab in Tabs)
        {
            if (tab.WebView.LiveCore() is { } core && WebAssets.IsNewTab(core.Source))
            {
                _ = RenderNewTabPageAsync(tab);
            }

            if (tab.PageHost != null && tab.Url.Length > 0)
            {
                _blocker.OnPageCommitted(tab, tab.Url);
            }

            if (tab.WebView?.LiveCore() is { } live)
            {
                UpdateYouTubeScript(tab, live);
            }
        }

        UpdateToolbar();
    }

    private void OnFilterEngineChanged(object? sender, EventArgs e)
        => Dispatcher.BeginInvoke(() =>
        {
            foreach (var tab in Tabs.Where(t => t.Url.Length > 0))
            {
                _blocker.OnPageCommitted(tab, tab.Url);
            }
        });

    // ------------------------------------------------------------------ window chrome

    /// <summary>
    /// WebView2 keeps rendering a page at full speed when its host window is minimized (measured: an animated
    /// page used ~55% CPU both visible and minimized). Hiding the view while minimized lets Chromium treat the
    /// page as hidden: rendering and animation frames stop and timers are throttled; audio keeps playing.
    /// </summary>
    private void UpdateActiveViewVisibility()
    {
        if (_activeTab?.WebView is not { } view)
        {
            return;
        }

        var minimized = WindowState == WindowState.Minimized;
        view.Visibility = minimized ? Visibility.Hidden : _shownOrphan != null ? Visibility.Collapsed : Visibility.Visible;
        if (view.LiveCore() is { } core)
        {
            core.MemoryUsageTargetLevel = minimized && Settings.Performance.LowMemoryForBackgroundTabs
                ? Microsoft.Web.WebView2.Core.CoreWebView2MemoryUsageTargetLevel.Low
                : Microsoft.Web.WebView2.Core.CoreWebView2MemoryUsageTargetLevel.Normal;
        }
    }

    private Visibility ActiveViewVisibility => WindowState == WindowState.Minimized ? Visibility.Hidden : Visibility.Visible;

    private void OnWindowStateChanged()
    {
        UpdateActiveViewVisibility();
        if (_fullscreen != null)
        {
            return;
        }

        if (WindowState == WindowState.Maximized)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var overhang = NativeMethods.MaximizedOverhang;
            RootBorder.Margin = new Thickness(overhang / dpi.DpiScaleX, overhang / dpi.DpiScaleY, overhang / dpi.DpiScaleX, overhang / dpi.DpiScaleY);
            RootBorder.BorderThickness = new Thickness(0);
            MaximizeButton.Content = Glyphs.Restore;
            MaximizeButton.ToolTip = "Restore";
        }
        else
        {
            RootBorder.Margin = new Thickness(0);
            RootBorder.BorderThickness = new Thickness(1);
            MaximizeButton.Content = Glyphs.Maximize;
            MaximizeButton.ToolTip = "Maximize";
        }

        ScheduleSessionSave();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        NativeMethods.SetForegroundWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle);
    }

    private void RecalculateTabWidth()
    {
        if (Settings.Appearance.TabPosition != TabPosition.Top || TabStripArea.ActualWidth <= 0)
        {
            return;
        }

        const double dragArea = 56;
        var available = TabStripArea.ActualWidth - NewTabButton.ActualWidth - 8 - dragArea;
        var pinned = Tabs.Count(t => t.IsPinned);
        var normal = Tabs.Count(t => !t.IsPinned && !IsHidden(t));
        available -= (pinned * 44) + GroupLabelsWidth();
        TabWidth = normal > 0 ? Math.Clamp(Math.Floor(available / normal) - 2, 76, 232) : 232;
        TabScroller.MaxWidth = Math.Max(0, TabStripArea.ActualWidth - NewTabButton.ActualWidth - dragArea);
    }

    private void TabScroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        TabScroller.ScrollToHorizontalOffset(TabScroller.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    // ------------------------------------------------------------------ fullscreen

    public bool IsFullscreen => _fullscreen != null;

    public void ToggleFullscreen() => SetFullscreen(_fullscreen is null, html: false);

    private void SetFullscreen(bool on, bool html)
    {
        if (on && _fullscreen is null)
        {
            _fullscreen = new FullscreenState(WindowState, new Rect(Left, Top, Width, Height), html);
            TitleBar.Visibility = Visibility.Collapsed;
            Toolbar.Visibility = Visibility.Collapsed;
            BookmarksBar.Visibility = Visibility.Collapsed;
            ToolbarSeparator.Visibility = Visibility.Collapsed;
            InfoBars.Visibility = Visibility.Collapsed;
            FindBar.Visibility = Visibility.Collapsed;
            VerticalTabsPanel.Visibility = Visibility.Collapsed;
            SidebarPanel.Visibility = Visibility.Collapsed;
            RootBorder.BorderThickness = new Thickness(0);
            RootBorder.Margin = new Thickness(0);
            Chrome.CaptionHeight = 0;
            Chrome.ResizeBorderThickness = new Thickness(0);
            WindowState = WindowState.Normal;
            if (NativeMethods.MonitorBoundsDip(this) is Rect screen)
            {
                Left = screen.Left;
                Top = screen.Top;
                Width = screen.Width;
                Height = screen.Height;
            }

            Topmost = true;
        }
        else if (!on && _fullscreen is { } state)
        {
            _fullscreen = null;
            Topmost = false;
            TitleBar.Visibility = Visibility.Visible;
            Toolbar.Visibility = Visibility.Visible;
            ToolbarSeparator.Visibility = Visibility.Visible;
            InfoBars.Visibility = Visibility.Visible;
            Chrome.CaptionHeight = 38;
            Chrome.ResizeBorderThickness = new Thickness(6);
            Left = state.Bounds.Left;
            Top = state.Bounds.Top;
            Width = state.Bounds.Width;
            Height = state.Bounds.Height;
            WindowState = state.State;
            ApplyLayout();
            OnWindowStateChanged();
            if (state.Html && _activeTab?.WebView.LiveCore() is { ContainsFullScreenElement: true } core)
            {
                _ = core.ExecuteScriptAsync("document.exitFullscreen && document.exitFullscreen().catch(()=>{})");
            }
        }
    }

    // ------------------------------------------------------------------ info bars

    /// <summary>Shows a message above the page. Returns the bar so that the caller can close it when it no longer applies.</summary>
    /// <param name="closeAfter">Closes the bar by itself after this time (for confirmations that need no action).</param>
    public Border ShowInfoBar(string message, string? actionText = null, Action? action = null, bool warning = false, TimeSpan? closeAfter = null)
    {
#if ARMCHRO_TESTHOOKS
        Armchro.App.Testing.TestHooks.Record("infobar", message);
#endif
        var bar = new Border
        {
            Padding = new Thickness(12, 6, 8, 6),
            BorderBrush = Dialogs.Brush(this, "LineBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Background = Dialogs.Brush(this, warning ? "SurfaceAltBrush" : "AccentSoftBrush"),
            Tag = message,
        };
        var dock = new DockPanel();
        dock.Children.Add(new TextBlock
        {
            Text = warning ? Glyphs.Warning : Glyphs.Info,
            Style = (Style)FindResource("Glyph"),
            Margin = new Thickness(0, 0, 10, 0),
            Foreground = Dialogs.Brush(this, warning ? "WarningBrush" : "AccentBrush"),
        });
        DockPanel.SetDock(dock.Children[0], Dock.Left);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(right, Dock.Right);
        if (actionText != null && action != null)
        {
            var actionButton = new Button { Content = actionText, Margin = new Thickness(0, 0, 8, 0) };
            actionButton.Click += (_, _) =>
            {
                MessageBars.Children.Remove(bar);
                action();
            };
            right.Children.Add(actionButton);
        }

        var close = new Button { Content = Glyphs.Close, Style = (Style)FindResource("SmallIconButton"), ToolTip = "Dismiss" };
        close.Click += (_, _) => MessageBars.Children.Remove(bar);
        right.Children.Add(close);
        dock.Children.Add(right);
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        dock.Children.Add(text);
        bar.Child = dock;
        MessageBars.Children.Add(bar);
        A11y.Announce(text, (warning ? "Warning: " : string.Empty) + message); // screen readers say it without moving the focus
        while (MessageBars.Children.Count > 3)
        {
            MessageBars.Children.RemoveAt(0);
        }

        if (closeAfter is { } delay)
        {
            var timer = new DispatcherTimer { Interval = delay };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                CloseInfoBar(bar);
            };
            timer.Start();
        }

        return bar;
    }

    /// <summary>Removes a bar shown by <see cref="ShowInfoBar"/> (nothing happens if the user already closed it).</summary>
    public void CloseInfoBar(Border? bar)
    {
        if (bar is not null && MessageBars.Children.Contains(bar))
        {
            MessageBars.Children.Remove(bar);
#if ARMCHRO_TESTHOOKS
            Armchro.App.Testing.TestHooks.Record("infobar-closed", bar.Tag as string ?? string.Empty);
#endif
        }
    }

    // ------------------------------------------------------------------ session

    public WindowSession CaptureSession()
    {
        var bounds = WindowState == WindowState.Normal && _fullscreen is null ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (_fullscreen != null)
        {
            bounds = _fullscreen.Bounds;
        }

        return new WindowSession
        {
            Tabs = Tabs.Select(t => new TabSession
            {
                Url = !string.IsNullOrEmpty(t.Url) ? t.Url : t.PendingUrl ?? string.Empty,
                Title = t.Title,
                Pinned = t.IsPinned,
                Muted = t.IsMuted,
                Group = t.Group?.Id,
            }).Where(t => !string.IsNullOrEmpty(t.Url)).ToList(),
            Groups = Groups.Select(g => new TabGroupSession { Id = g.Id, Name = g.Name, Color = g.Color, Collapsed = g.IsCollapsed }).ToList(),
            ActiveIndex = _activeTab is null ? 0 : Math.Max(0, Tabs.IndexOf(_activeTab)),
            Left = bounds.Left,
            Top = bounds.Top,
            Width = bounds.Width,
            Height = bounds.Height,
            Maximized = (_fullscreen?.State ?? WindowState) == WindowState.Maximized,
        };
    }

    private void ScheduleSessionSave()
    {
        if (IsPrivate || IsClosing)
        {
            return;
        }

        _sessionSaveTimer.Stop();
        _sessionSaveTimer.Start();
    }

    // ------------------------------------------------------------------ closing

    /// <summary>Closes without confirmation prompts (profile deletion, exit).</summary>
    public void ForceClose()
    {
        _forceClose = true;
        Close();
    }

    /// <summary>Before restarting for an update: running downloads of every window would be cancelled, so ask first.</summary>
    internal bool ConfirmCancelDownloads()
    {
        var running = App.Services.Windows.Select(w => w.Downloads).Distinct().Sum(d => d.ActiveCount);
        return running == 0 || Dialogs.Confirm(this, "Downloads in progress", $"{running} download(s) are still running and will be cancelled if Armchro restarts now.", "Restart anyway", danger: true);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_forceClose && !_unsavedWorkChecked && !SessionEnding && Tabs.Count > 0)
        {
            // Checking pages for typed text is asynchronous: keep the window, check, then close again.
            e.Cancel = true;
            CloseAfterTypedTextCheck();
            return;
        }

        _unsavedWorkChecked = false; // a cancelled close below checks again next time
        if (!_forceClose)
        {
            var otherWindowsOfProfile = Context.Windows.Count(w => w != this && w.IsPrivate == IsPrivate && !w.IsClosing);
            if (Downloads.ActiveCount > 0 && otherWindowsOfProfile == 0)
            {
                if (!Dialogs.Confirm(this, "Downloads in progress",
                        $"{Downloads.ActiveCount} download(s) are still running and will be cancelled if you close this window.",
                        "Close anyway", danger: true))
                {
                    e.Cancel = true;
                    return;
                }
            }

            var willRestore = !IsPrivate && Settings.General.StartupBehavior == StartupBehavior.RestoreSession;
            if (Tabs.Count > 1 && Settings.General.ConfirmCloseMultipleTabs && !willRestore)
            {
                if (!Dialogs.Confirm(this, "Close all tabs?", $"You are about to close {Tabs.Count} tabs.", "Close tabs"))
                {
                    e.Cancel = true;
                    return;
                }
            }
        }

        if (!IsPrivate)
        {
            var isLastNormalWindow = !Context.Windows.Any(w => w != this && !w.IsPrivate && !w.IsClosing);
            IsClosing = true;
            if (isLastNormalWindow)
            {
                Context.SaveSession(closingLastWindow: this);
            }
        }

        IsClosing = true;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _performanceTimer.Stop();
        _sessionSaveTimer.Stop();
        Context.SettingsChanged -= OnSettingsChanged;
        Context.EnvironmentLost -= OnEnvironmentLost;
        Context.Filters.EngineChanged -= OnFilterEngineChanged;
        Context.Db.Bookmarks.Changed -= OnBookmarksChanged;
        Downloads.Started -= OnDownloadStarted;
        Downloads.OwnerIdle -= OnDownloadOwnerIdle;
        NetworkMonitor?.Dispose();
        foreach (var tab in Tabs.ToList())
        {
            tab.PendingPermission?.Complete(null);
            DisposeWebView(tab);
        }

        foreach (var orphan in _orphanWebViews.ToList())
        {
            orphan.Dispose();
        }

        _orphanWebViews.Clear();
        foreach (var owned in OwnedWindows.OfType<Window>().ToList())
        {
            owned.Close();
        }
    }

    // ------------------------------------------------------------------ helpers

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1)
        {
            GoBack();
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.XButton2)
        {
            GoForward();
            e.Handled = true;
        }
    }

    private void LogSecurity(string kind, SecuritySeverity severity, string? url, string? detail)
    {
        if (IsPrivate)
        {
            return;
        }

        try
        {
            Context.Db.SecurityEvents.Add(kind, severity, url, detail);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not record a security event.", ex);
        }
    }

    private void OnRequestBlocked(BrowserTab tab, BlockedRequest request)
    {
        using var perf = UiPerf.Measure("blocked request: shield and statistics");
        tab.BlockedByCategory[request.Category] = tab.BlockedByCategory.TryGetValue(request.Category, out var n) ? n + 1 : 1;
        if (tab == _activeTab)
        {
            UpdateShield();
        }

        NetworkMonitor?.AddBlocked(tab, request);
    }

    /// <summary>
    /// The engine's browser process failed, taking every page of every window with it. All tabs (addresses,
    /// titles, order, pins) stay; the visible page is reloaded, background tabs reload when opened. Text typed
    /// into pages lived in the engine and cannot be recovered, which the message says.
    /// </summary>
    private void OnEnvironmentLost(object? sender, bool reloadVisiblePage)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (IsClosing)
            {
                return;
            }

            foreach (var tab in Tabs)
            {
                if (tab.WebView != null)
                {
                    tab.PendingUrl = string.IsNullOrEmpty(tab.Url) ? tab.PendingUrl : tab.Url;
                    DisposeWebView(tab);
                    tab.Lifecycle = TabLifecycle.Unloaded;
                    tab.IsLoading = false;
                    tab.IsPlayingAudio = false;
                }
            }

            foreach (var orphan in _orphanWebViews.ToList())
            {
                WebHost.Children.Remove(orphan);
                try
                {
                    orphan.Dispose();
                }
                catch (Exception ex)
                {
                    Log.Debug("Orphan web view disposal failed: " + ex.Message);
                }
            }

            _orphanWebViews.Clear();
            if (reloadVisiblePage)
            {
                ShowInfoBar("The browser engine stopped unexpectedly and was restarted. Your tabs were kept; background tabs reload when you open them. " +
                            "Text typed into pages that had not been sent or saved could not be kept.", warning: true);
                if (_activeTab is { } active)
                {
                    _ = EnsureWebViewAsync(active);
                }
            }
            else
            {
                ShowInfoBar("The browser engine keeps stopping, so pages are not reloaded automatically. Your tabs were kept; use Reload to try again.", warning: true);
                if (_activeTab is { } active)
                {
                    active.FailureReason = "The browser engine stopped several times in a row.";
                    active.Lifecycle = TabLifecycle.Crashed;
                    UpdateTabStatusPanel();
                }
            }
        });
    }
}
