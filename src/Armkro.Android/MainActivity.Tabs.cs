using System.Text.RegularExpressions;
using Android.Graphics;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Webkit;
using Android.Widget;
using Armkro.Core.Navigation;
using Color = Android.Graphics.Color;
using View = Android.Views.View;

namespace Armkro.Mobile;

public sealed partial class MainActivity
{
    private readonly List<BrowserTab> _tabs = new();
    private BrowserTab? _active;
    private int _blockedUiPending;
    private long _lastNoticeTicks;
    private static string? _mobileUserAgent;
    private static string? _desktopUserAgent;

    public BrowserTab CreateTab(string? url, bool select, BrowserTab? opener, string? deferredUrl = null)
    {
        var tab = new BrowserTab(new WebView(this)) { Opener = opener };
        ConfigureWebView(tab);
        var index = opener is not null && _tabs.Contains(opener) ? _tabs.IndexOf(opener) + 1 : _tabs.Count;
        _tabs.Insert(index, tab);
        BuildChip(tab, index);
        tab.View.Visibility = ViewStates.Gone;
        _content.AddView(tab.View, 0, new FrameLayout.LayoutParams(Match, Match));

        if (deferredUrl is not null)
        {
            // Restored tabs load when they are first shown, so startup stays fast.
            tab.PendingUrl = deferredUrl;
            tab.Url = deferredUrl;
        }
        else if (url is not null)
        {
            Load(tab, url);
        }
        else if (opener is null)
        {
            ShowNewTabPage(tab);
        }

        StyleChip(tab);
        if (select)
        {
            SelectTab(tab);
        }

        SaveSessionSoon();
        return tab;
    }

    private void ConfigureWebView(BrowserTab tab)
    {
        var view = tab.View;
        var s = view.Settings!;
        s.JavaScriptEnabled = true;
        s.DomStorageEnabled = true;
        s.SetSupportMultipleWindows(true);
        s.JavaScriptCanOpenWindowsAutomatically = false;
        s.AllowFileAccess = false;
        s.AllowContentAccess = false;
        s.AllowFileAccessFromFileURLs = false;
        s.AllowUniversalAccessFromFileURLs = false;
        s.MixedContentMode = MixedContentHandling.NeverAllow;
        s.BuiltInZoomControls = true;
        s.DisplayZoomControls = false;
        s.SetSupportZoom(true);
        s.LoadWithOverviewMode = true;
        s.UseWideViewPort = true;
        s.MediaPlaybackRequiresUserGesture = true;
        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
        {
            s.SafeBrowsingEnabled = true;
        }

        s.UserAgentString = tab.DesktopMode ? DesktopUserAgent() : MobileUserAgent();
        CookieManager.Instance?.SetAcceptThirdPartyCookies(view, !_services.BlockThirdPartyCookies);

        UpdatePageBackground(tab);
        view.SetWebViewClient(new TabWebViewClient(this, tab, _services));
        view.SetWebChromeClient(new TabChromeClient(this, tab));
        view.SetDownloadListener(new TabDownloadListener(this, tab));
        view.SetFindListener(new FindListener((active, count, done) => OnFindResult(tab, active, count, done)));
        view.LongClick += (_, e) => e.Handled = OnWebViewLongClick(tab);
        ResetYouTubeScript(tab);
    }

    /// <summary>
    /// Web pages without their own background colour expect white (as in every browser); only Armkro's own
    /// start page uses the theme's page colour. A dark default made such pages black text on black.
    /// </summary>
    private void UpdatePageBackground(BrowserTab tab)
        => tab.View.SetBackgroundColor(tab.IsNewTabPage ? _style.PageBackground : Color.White);

    /// <summary>
    /// The default WebView user agent marks the browser as an in-app view ("; wv", "Version/4.0"), which makes some
    /// sites show a reduced page. Armkro identifies as a normal mobile Chromium browser instead.
    /// </summary>
    private string MobileUserAgent()
    {
        if (_mobileUserAgent is null)
        {
            var ua = WebSettings.GetDefaultUserAgent(this) ?? string.Empty;
            ua = ua.Replace("; wv)", ")", StringComparison.Ordinal).Replace("Version/4.0 ", string.Empty, StringComparison.Ordinal);
            _mobileUserAgent = Regex.Replace(ua, @" Build/[^;)]+", string.Empty);
        }

        return _mobileUserAgent;
    }

    private string DesktopUserAgent()
    {
        if (_desktopUserAgent is null)
        {
            var chrome = Regex.Match(MobileUserAgent(), @"Chrome/([\d.]+)");
            var version = chrome.Success ? chrome.Groups[1].Value : "130.0.0.0";
            _desktopUserAgent = $"Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{version} Safari/537.36";
        }

        return _desktopUserAgent;
    }

    private void BuildChip(BrowserTab tab, int index)
    {
        var chip = new FrameLayout(this) { Clickable = true, ContentDescription = "Tab" };
        var body = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        body.SetGravity(GravityFlags.CenterVertical);
        body.SetPadding(Dp(6), 0, Dp(2), 0);
        var icon = new ImageView(this);
        icon.SetScaleType(ImageView.ScaleType.FitCenter!);
        body.AddView(icon, new LinearLayout.LayoutParams(Dp(16), Dp(16)) { RightMargin = Dp(6) });
        var title = new TextView(this) { TextSize = 13 };
        title.SetSingleLine(true);
        title.Ellipsize = TextUtils.TruncateAt.End;
        title.SetMaxWidth(Dp(144));
        // Room around the text for the neon glow (a text shadow is clipped at the view's edges).
        title.SetPadding(Dp(6), Dp(6), Dp(6), Dp(6));
        body.AddView(title, new LinearLayout.LayoutParams(Wrap, Wrap));
        var close = new TextView(this) { Text = "✕", TextSize = 12, Gravity = GravityFlags.Center, ContentDescription = "Close tab", Clickable = true };
        close.Click += (_, _) => CloseTab(tab);
        body.AddView(close, new LinearLayout.LayoutParams(Dp(34), Match));
        chip.AddView(body, new FrameLayout.LayoutParams(Wrap, Match));
        var indicator = new View(this);
        chip.AddView(indicator, new FrameLayout.LayoutParams(Match, Dp(2), GravityFlags.Bottom) { LeftMargin = Dp(12), RightMargin = Dp(12), BottomMargin = Dp(1) });
        chip.Click += (_, _) => SelectTab(tab);
        chip.LongClick += (_, e) =>
        {
            ShowTabMenu(tab);
            e.Handled = true;
        };
        _tabStrip.AddView(chip, index, new LinearLayout.LayoutParams(Wrap, Match) { LeftMargin = Dp(2), RightMargin = Dp(2), TopMargin = Dp(4), BottomMargin = Dp(4) });
        tab.Chip = chip;
        tab.ChipBody = body;
        tab.ChipIcon = icon;
        tab.ChipTitle = title;
        tab.ChipIndicator = indicator;
        tab.ChipClose = close;
    }

    private void StyleChip(BrowserTab tab)
    {
        if (tab.ChipBody is null || tab.ChipTitle is null)
        {
            return;
        }

        var active = tab == _active;
        tab.ChipBody.Background = active ? _style.ActiveTabBackground() : null;
        tab.ChipTitle.Text = tab.DisplayTitle;
        tab.ChipTitle.SetTextColor(active ? _style.ActiveTabText : _style.TextMuted);
        if (active && _style.Glow)
        {
            tab.ChipTitle.SetShadowLayer(Dp(4), 0, 0, _style.Accent);
        }
        else
        {
            tab.ChipTitle.SetShadowLayer(0, 0, 0, Color.Transparent);
        }

        tab.ChipClose?.SetTextColor(active ? _style.Text : _style.TextMuted);
        if (tab.ChipIndicator is not null)
        {
            tab.ChipIndicator.SetBackgroundColor(_style.Accent);
            tab.ChipIndicator.Visibility = active && _style.ShowTabIndicator ? ViewStates.Visible : ViewStates.Invisible;
        }

        if (tab.ChipIcon is not null)
        {
            if (tab.Icon is not null)
            {
                tab.ChipIcon.SetImageBitmap(tab.Icon);
                tab.ChipIcon.Visibility = ViewStates.Visible;
            }
            else
            {
                tab.ChipIcon.SetImageDrawable(null);
                tab.ChipIcon.Visibility = ViewStates.Gone;
            }
        }

        if (tab.Chip is not null)
        {
            tab.Chip.ContentDescription = (active ? "Current tab: " : "Tab: ") + tab.DisplayTitle;
        }
    }

    public void SelectTab(BrowserTab tab)
    {
        if (!_tabs.Contains(tab))
        {
            return;
        }

        HideFind();
        HideSuggestions();
        var previous = _active;
        if (previous != tab)
        {
            if (previous is not null)
            {
                previous.View.Visibility = ViewStates.Gone;
                previous.View.OnPause();
            }

            _active = tab;
            tab.View.Visibility = ViewStates.Visible;
            tab.View.OnResume();
            if (previous is not null)
            {
                StyleChip(previous);
            }
        }

        if (tab.PendingUrl is { } pending)
        {
            tab.PendingUrl = null;
            Load(tab, pending);
        }

        StyleChip(tab);
        if (tab.Chip is { } chip)
        {
            _tabScroll.Post(() => _tabScroll.SmoothScrollTo(Math.Max(0, chip.Left - Dp(48)), 0));
        }

        UpdateToolbar();
        SaveSessionSoon();
    }

    public void CloseTab(BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0)
        {
            return;
        }

        _tabs.RemoveAt(index);
        if (tab.Chip is not null)
        {
            _tabStrip.RemoveView(tab.Chip);
        }

        foreach (var other in _tabs.Where(t => t.Opener == tab))
        {
            other.Opener = null;
        }

        _content.RemoveView(tab.View);
        tab.View.StopLoading();
        tab.View.Destroy();

        if (_active == tab)
        {
            _active = null;
            if (_tabs.Count == 0)
            {
                CreateTab(null, select: true, opener: null);
            }
            else
            {
                var next = tab.Opener is not null && _tabs.Contains(tab.Opener) ? tab.Opener : _tabs[Math.Min(index, _tabs.Count - 1)];
                SelectTab(next);
            }
        }

        SaveSessionSoon();
    }

    private void Load(BrowserTab tab, string url)
    {
        url = Armkro.Core.Navigation.LegacyNames.UpgradeUrl(url); // tabs saved before the rename
        if (url.StartsWith("armkro:", StringComparison.OrdinalIgnoreCase))
        {
            HandleInternalLink(tab, url);
            return;
        }

        tab.PendingUrl = null;
        tab.IsNewTabPage = false;
        tab.Url = url;
        UpdatePageBackground(tab);
        UpdateYouTubeScript(tab);
        tab.View.LoadUrl(url);
        if (tab == _active)
        {
            UpdateToolbar();
        }
    }

    private void ShowNewTabPage(BrowserTab tab)
    {
        tab.PendingUrl = null;
        tab.IsNewTabPage = true;
        tab.Url = string.Empty;
        tab.Title = string.Empty;
        tab.Icon = null;
        UpdatePageBackground(tab);
        var html = Pages.NewTab(_style, _services.SearchEngine, NewTabTiles());
        tab.View.LoadDataWithBaseURL(Pages.NewTabUrl, html, "text/html", "utf-8", Pages.NewTabUrl);
        StyleChip(tab);
        if (tab == _active)
        {
            UpdateToolbar();
        }
    }

    private List<Pages.Tile> NewTabTiles()
    {
        var tiles = new List<Pages.Tile>();
        try
        {
            foreach (var site in _services.Db.History.TopSites(8))
            {
                tiles.Add(new Pages.Tile(site.Title, site.Url));
            }

            if (tiles.Count < 8)
            {
                foreach (var bookmark in _services.Db.Bookmarks.GetAll().Where(b => !b.IsFolder && MobileServices.IsWebUrl(b.Url)))
                {
                    if (tiles.Count >= 8)
                    {
                        break;
                    }

                    if (tiles.All(t => t.Url != bookmark.Url))
                    {
                        tiles.Add(new Pages.Tile(bookmark.Title, bookmark.Url!));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Armkro.Core.Logging.Log.Warn("Could not read the new tab page sites.", ex);
        }

        return tiles;
    }

    private void NavigateFromAddressBar()
    {
        var tab = _active;
        var text = (_address.Text ?? string.Empty).Trim();
        var result = Omnibox.Interpret(text);
        if (tab is null || result.Kind == OmniboxKind.None)
        {
            return;
        }

        CommitAddressBar();
        switch (result.Kind)
        {
            case OmniboxKind.Internal:
                HandleInternalLink(tab, result.Value);
                break;
            case OmniboxKind.Url when result.Value.StartsWith("file:", StringComparison.OrdinalIgnoreCase):
                Toast("Armkro does not open files from the phone's storage.");
                break;
            case OmniboxKind.Url when !MobileServices.IsWebUrl(result.Value) && !result.Value.StartsWith("about:", StringComparison.OrdinalIgnoreCase):
                OpenExternal(result.Value, hasGesture: true);
                break;
            case OmniboxKind.Url:
                Load(tab, result.Value);
                break;
            default:
                Load(tab, _services.SearchEngine.BuildSearchUrl(result.Value));
                break;
        }
    }

    /// <summary>armkro: links from Armkro's own pages and the address bar.</summary>
    /// <param name="userGesture">False when a page (not a tap) started the navigation: the continue link then does nothing.</param>
    public void HandleInternalLink(BrowserTab tab, string url, bool userGesture = true)
    {
        var lower = url.ToLowerInvariant();
        if (lower.StartsWith(Pages.FocusAddressUrl, StringComparison.Ordinal))
        {
            if (tab == _active)
            {
                FocusAddressBar();
            }
        }
        else if (lower.StartsWith(Pages.BackUrl, StringComparison.Ordinal))
        {
            if (tab.View.CanGoBack())
            {
                tab.View.GoBack();
            }
            else
            {
                ShowNewTabPage(tab);
            }
        }
        else if (lower.StartsWith(Pages.ContinuePrefix, StringComparison.Ordinal))
        {
            if (userGesture && Pages.ParseContinueUrl(url, _services.RedeemContinueToken) is { } target && DomainUtils.GetHost(target) is { } host)
            {
                _services.BypassDangerousHost(host);
                Load(tab, target);
            }
        }
        else if (lower.StartsWith("armkro://settings", StringComparison.Ordinal))
        {
            ShowSettings();
        }
        else if (lower.StartsWith("armkro://history", StringComparison.Ordinal))
        {
            ShowHistory();
        }
        else if (lower.StartsWith("armkro://bookmarks", StringComparison.Ordinal))
        {
            ShowBookmarks();
        }
        else
        {
            ShowNewTabPage(tab);
        }
    }

    public string DangerousPageHtml(string url, string listName)
        => Pages.DangerousSite(_style, url, listName, Pages.BuildContinueUrl(_services.IssueContinueToken(url), url));

    // ---- Events from the web views ----

    public void OnPageStarted(BrowserTab tab, string url, Bitmap? favicon)
    {
        tab.Loading = true;
        tab.Progress = Math.Max(tab.Progress, 5);
        SetTabUrl(tab, url);
        UpdatePageBackground(tab);
        tab.Icon = favicon;
        UpdateYouTubeScript(tab); // picks up filter list updates for the next document
        RunYouTubeScriptFallback(tab, url);
        StyleChip(tab);
        if (tab == _active)
        {
            UpdateToolbar();
        }
    }

    public void OnPageFinished(BrowserTab tab, string url)
    {
        tab.Loading = false;
        tab.Progress = 100;
        SetTabUrl(tab, url);
        if (!tab.IsNewTabPage)
        {
            _services.RecordVisit(tab.Url, tab.View.Title);
        }

        StyleChip(tab);
        if (tab == _active)
        {
            UpdateToolbar();
        }

        SaveSessionSoon();
    }

    public void OnUrlChanged(BrowserTab tab, string url)
    {
        SetTabUrl(tab, url);
        UpdatePageBackground(tab);
        if (tab == _active)
        {
            UpdateToolbar();
        }
    }

    private static void SetTabUrl(BrowserTab tab, string url)
    {
        if (url.Length == 0 || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        tab.IsNewTabPage = url.StartsWith(Pages.NewTabUrl, StringComparison.OrdinalIgnoreCase);
        tab.Url = tab.IsNewTabPage ? string.Empty : url;
        if (!tab.IsNewTabPage)
        {
            tab.PageHost = DomainUtils.GetHost(url);
        }
    }

    public void OnProgress(BrowserTab tab, int progress)
    {
        tab.Progress = progress;
        if (progress >= 100)
        {
            tab.Loading = false;
        }

        if (tab == _active)
        {
            UpdateProgress();
            _reloadButton.Text = tab.Loading ? "✕" : "↻";
        }
    }

    public void OnTitle(BrowserTab tab, string title)
    {
        if (tab.IsNewTabPage)
        {
            return;
        }

        tab.Title = title;
        StyleChip(tab);
        _services.UpdateTitle(tab.Url, title);
    }

    public void OnIcon(BrowserTab tab, Bitmap? icon)
    {
        tab.Icon = icon;
        StyleChip(tab);
    }

    /// <summary>Called on WebView's network thread for every blocked request; the shield is updated at most every 300 ms.</summary>
    public void OnRequestBlocked(BrowserTab tab)
    {
        if (Interlocked.Exchange(ref _blockedUiPending, 1) == 0)
        {
            RunOnUiThread(() => _root.PostDelayed(() =>
            {
                Interlocked.Exchange(ref _blockedUiPending, 0);
                UpdateShield();
            }, 300));
        }
    }

    public void OnDangerousSiteBlocked(BrowserTab tab)
    {
        tab.Loading = false;
        if (tab == _active)
        {
            UpdateToolbar();
        }
    }

    public void OnPopupBlocked(BrowserTab tab)
    {
        if (tab == _active)
        {
            Notice("Pop-up blocked");
        }
    }

    public void OnPermissionDenied(BrowserTab tab, string what)
    {
        if (tab == _active)
        {
            Notice($"This site asked for {what} access. Armkro for Android does not give sites {what} access yet.");
        }
    }

    public void OnCertificateError(BrowserTab tab, string? url)
    {
        RunOnUiThread(() =>
        {
            tab.Loading = false;
            if (tab == _active)
            {
                UpdateToolbar();
                var host = DomainUtils.GetHost(url) ?? "This site";
                Notice($"{host} has an invalid security certificate, so Armkro did not load it. Someone could be reading or changing the connection.", longer: true);
            }
        });
    }

    public void OnRendererGone(BrowserTab tab)
    {
        // The web content process stopped (crash or low memory): every tab gets a fresh WebView.
        var old = tab.View;
        var index = _content.IndexOfChild(old);
        _content.RemoveView(old);
        old.Destroy();
        tab.View = new WebView(this);
        ConfigureWebView(tab);
        tab.View.Visibility = tab == _active ? ViewStates.Visible : ViewStates.Gone;
        _content.AddView(tab.View, Math.Max(0, Math.Min(index, _content.ChildCount - 1)), new FrameLayout.LayoutParams(Match, Match));
        tab.Loading = false;
        if (tab.IsNewTabPage || tab.Url.Length == 0)
        {
            ShowNewTabPage(tab);
        }
        else if (tab == _active)
        {
            Load(tab, tab.Url);
            Notice("The page stopped working and was reloaded.");
        }
        else
        {
            tab.PendingUrl = tab.Url;
        }
    }

    private void Notice(string text, bool longer = false)
    {
        var now = System.Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastNoticeTicks) < 2500)
        {
            return;
        }

        Interlocked.Exchange(ref _lastNoticeTicks, now);
        RunOnUiThread(() => Toast(text, longer));
    }

    // ---- Address bar suggestions ----

    private CancellationTokenSource? _suggestCancel;

    private void UpdateSuggestions(string text)
    {
        _suggestCancel?.Cancel();
        var query = text.Trim();
        if (query.Length == 0)
        {
            HideSuggestions();
            return;
        }

        var cancel = new CancellationTokenSource();
        _suggestCancel = cancel;
        var engine = _services.SearchEngine;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(120, cancel.Token).ConfigureAwait(false);
                var items = new List<Suggestion>();
                var interpreted = Omnibox.Interpret(query);
                var search = new Suggestion(query, "Search with " + engine.Name, engine.BuildSearchUrl(query), Suggestion.SearchKind);
                if (interpreted.Kind == OmniboxKind.Url && MobileServices.IsWebUrl(interpreted.Value))
                {
                    items.Add(new Suggestion(interpreted.Value, "Open address", interpreted.Value, Suggestion.AddressKind));
                    items.Add(search);
                }
                else
                {
                    items.Add(search);
                }

                foreach (var b in _services.Db.Bookmarks.Search(query, 3).Where(b => !b.IsFolder && MobileServices.IsWebUrl(b.Url)))
                {
                    items.Add(new Suggestion(string.IsNullOrWhiteSpace(b.Title) ? b.Url! : b.Title, b.Url!, b.Url!, Suggestion.BookmarkKind));
                }

                foreach (var h in _services.Db.History.Suggest(query, 6))
                {
                    if (items.All(i => i.Url != h.Url))
                    {
                        items.Add(new Suggestion(string.IsNullOrWhiteSpace(h.Title) ? h.Url : h.Title, h.Url, h.Url, Suggestion.HistoryKind));
                    }
                }

                RunOnUiThread(() =>
                {
                    if (!cancel.IsCancellationRequested && _address.HasFocus)
                    {
                        ShowSuggestions(items);
                    }
                });
            }
            catch (System.OperationCanceledException)
            {
                // a newer query replaced this one
            }
            catch (Exception ex)
            {
                Armkro.Core.Logging.Log.Warn("Address bar suggestions failed.", ex);
            }
        });
    }

    private void ShowSuggestions(List<Suggestion> items)
    {
        _suggestions.SetItems(items);
        _suggestionList.Visibility = items.Count > 0 ? ViewStates.Visible : ViewStates.Gone;
    }

    private void HideSuggestions()
    {
        _suggestCancel?.Cancel();
        if (_suggestionList is not null)
        {
            _suggestionList.Visibility = ViewStates.Gone;
        }
    }
}
