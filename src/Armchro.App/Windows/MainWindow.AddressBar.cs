using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Armchro.App.Browser;
using Armchro.App.Infrastructure;
using Armchro.App.Services;
using Armchro.Core.Data;
using Armchro.Core.Logging;
using Armchro.Core.Navigation;
using Armchro.Core.Performance;
using Armchro.Core.Privacy;
using Armchro.Core.Settings;
using Microsoft.Web.WebView2.Core;

namespace Armchro.App.Windows;

public sealed record SuggestionItem(string Glyph, string Title, string Detail, string Url, bool IsRemote = false)
{
    /// <summary>What screen readers announce for the suggestion (not the record's field list).</summary>
    public override string ToString() => Title == Detail || string.IsNullOrEmpty(Detail) ? Title : Title + ", " + Detail;
}

public partial class MainWindow
{
    private bool _settingAddressText;
    private bool _addressEdited;
    private CancellationTokenSource? _suggestCts;

    // ------------------------------------------------------------------ toolbar state

    private void UpdateToolbar()
    {
        UpdateAddressBarText();
        UpdateNavigationButtons();
        UpdateSiteInfoButton();
        UpdateStar();
        UpdateShield();
        UpdateBlockingButton();
        UpdateZoomButton();
        UpdateWindowTitle();
    }

    private void UpdateWindowTitle()
    {
        var title = _activeTab?.Title ?? "New tab";
        Title = $"{title} - Armchro{(IsPrivate ? " (Private)" : string.Empty)}";
        WindowTitleText.Text = title;
    }

    private void UpdateNavigationButtons()
    {
        var tab = _activeTab;
        BackButton.IsEnabled = tab?.CanGoBack == true;
        ForwardButton.IsEnabled = tab?.CanGoForward == true;
        ReloadButton.Content = tab?.IsLoading == true ? Glyphs.Stop : Glyphs.Refresh;
        ReloadButton.ToolTip = tab?.IsLoading == true ? "Stop (Esc)" : "Reload (F5)";
    }

    private void UpdateAddressBarText()
    {
        if (AddressBar.IsKeyboardFocused && _addressEdited && !_webViewFocused)
        {
            return; // never overwrite what the user is typing
        }

        SetAddressText(_activeTab is { } tab ? WebAssets.DisplayUrl(string.IsNullOrEmpty(tab.Url) ? tab.PendingUrl : tab.Url) : string.Empty);
    }

    private void SetAddressText(string text)
    {
        _settingAddressText = true;
        AddressBar.Text = text;
        _settingAddressText = false;
        AddressPlaceholder.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSiteInfoButton()
    {
        var security = _activeTab?.Security ?? SiteSecurity.None;
        SiteInfoButton.Content = security.Glyph;
        SiteInfoButton.Foreground = security.Kind switch
        {
            ConnectionKind.NotSecure or ConnectionKind.Broken => Dialogs.Brush(this, "WarningBrush"),
            ConnectionKind.Internal => Dialogs.Brush(this, "AccentBrush"),
            _ => Dialogs.Brush(this, "TextBrush"),
        };
        SiteInfoButton.ToolTip = security.Headline;
    }

    private void UpdateStar()
    {
        var url = _activeTab?.Url;
        var bookmarked = !string.IsNullOrEmpty(url) && Context.Db.Bookmarks.FindByUrl(url) != null;
        StarButton.Content = bookmarked ? Glyphs.StarFilled : Glyphs.Star;
        StarButton.Foreground = bookmarked ? Dialogs.Brush(this, "AccentBrush") : Dialogs.Brush(this, "TextBrush");
        StarButton.IsEnabled = !string.IsNullOrEmpty(url) && !WebAssets.IsInternal(url);
    }

    private void UpdateShield()
    {
        var tab = _activeTab;
        var mask = tab is null ? CategoryMask.None : _blocker.MaskFor(tab);
        var active = (mask & (CategoryMask.Ads | CategoryMask.Trackers)) != 0;
        ShieldGlyph.Foreground = active ? Dialogs.Brush(this, "AccentBrush") : Dialogs.Brush(this, "TextMutedBrush");
        ShieldCount.Text = tab is { BlockedCount: > 0 } ? tab.BlockedCount.ToString() : string.Empty;
        ShieldCount.Visibility = ShieldCount.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Blocking can be switched per site on web pages, while blocking is on at all.</summary>
    private bool CanSwitchBlocking(BrowserTab? tab)
        => tab is { PageHost.Length: > 0, IsInternalPage: false } && Settings.Privacy.BlockingEnabled;

    /// <summary>Not called for every blocked request (that is <see cref="UpdateShield"/>), only when the page or a setting changes.</summary>
    private void UpdateBlockingButton()
    {
        var tab = _activeTab;
        if (!CanSwitchBlocking(tab) || !Settings.Appearance.ToolbarButtons.Shield)
        {
            BlockingButton.Visibility = Visibility.Collapsed;
            return;
        }

        var site = SitePauses.SiteFor(tab!.PageHost!);
        var paused = tab.BlockingPausedForSite;
        BlockingGlyph.Foreground = Dialogs.Brush(this, paused ? "WarningBrush" : "TextMutedBrush");
        BlockingText.Foreground = BlockingGlyph.Foreground;
        BlockingText.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
        BlockingButton.ToolTip = paused
            ? $"Ad and tracker blocking is off on {site}. Click to turn it back on."
            : $"Ad and tracker blocking is on. Click to turn it off on {site}."; // also the screen reader name
        BlockingButton.Visibility = Visibility.Visible;
    }

    private void UpdateInfoBars()
    {
        var tab = _activeTab;
        if (tab?.PendingPermission is { } prompt)
        {
            PermissionText.Text = prompt.Message;
            PermissionGlyph.Text = prompt.Glyph;
            PermissionRemember.IsChecked = prompt.Remember;
            PermissionRemember.Visibility = IsPrivate ? Visibility.Collapsed : Visibility.Visible;
            PermissionBar.Visibility = Visibility.Visible;
        }
        else
        {
            PermissionBar.Visibility = Visibility.Collapsed;
        }

        if (tab?.BlockedPopupUrl is { } popup)
        {
            PopupText.Text = "Pop-up blocked: " + popup;
            PopupBar.Visibility = Visibility.Visible;
        }
        else
        {
            PopupBar.Visibility = Visibility.Collapsed;
        }
    }

    private void PermissionAllow_Click(object sender, RoutedEventArgs e) => AnswerPermission(true);

    private void PermissionBlock_Click(object sender, RoutedEventArgs e) => AnswerPermission(false);

    private void AnswerPermission(bool allow)
    {
        if (_activeTab?.PendingPermission is { } prompt)
        {
            prompt.Remember = PermissionRemember.IsChecked == true;
            _activeTab.PendingPermission = null;
            prompt.Complete(allow);
            UpdateInfoBars();
        }
    }

    private void PopupOpen_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab is { BlockedPopupUrl: { } url } tab)
        {
            tab.BlockedPopupUrl = null;
            UpdateInfoBars();
            CreateTab(url, activate: true, opener: tab);
        }
    }

    private void PopupAllow_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab is { BlockedPopupUrl: { } url } tab && DomainUtils.GetOrigin(tab.Url) is { } origin && !IsPrivate)
        {
            Context.Db.Permissions.Set(origin, PermissionInfo.Popups, SitePermissionState.Allow);
            tab.BlockedPopupUrl = null;
            UpdateInfoBars();
            CreateTab(url, activate: true, opener: tab);
        }
    }

    private void PopupDismiss_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab != null)
        {
            _activeTab.BlockedPopupUrl = null;
        }

        UpdateInfoBars();
    }

    // ------------------------------------------------------------------ navigation buttons

    private void GoBack()
    {
        if (_activeTab?.WebView.LiveCore() is { CanGoBack: true } core)
        {
            core.GoBack();
        }
    }

    private void GoForward()
    {
        if (_activeTab?.WebView.LiveCore() is { CanGoForward: true } core)
        {
            core.GoForward();
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if ((NativeMethods.CurrentModifiers() & ModifierKeys.Control) != 0 && _activeTab is { CanGoBack: true } tab)
        {
            _ = DuplicateWithHistoryStepAsync(tab, -1);
            return;
        }

        GoBack();
    }

    private void Forward_Click(object sender, RoutedEventArgs e) => GoForward();

    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab?.IsLoading == true)
        {
            _activeTab.WebView.LiveCore()?.Stop();
            _activeTab.IsLoading = false;
            UpdateNavigationButtons();
        }
        else
        {
            Reload(hard: (NativeMethods.CurrentModifiers() & (ModifierKeys.Shift | ModifierKeys.Control)) != 0);
        }
    }

    public void Reload(bool hard)
    {
        if (_activeTab is { } tab)
        {
            ReloadTab(tab, hard);
        }
    }

    private void ReloadTab(BrowserTab tab, bool hard)
    {
        if (tab.WebView.LiveCore() is not { } core)
        {
            tab.Lifecycle = TabLifecycle.NotLoaded;
            _ = EnsureWebViewAsync(tab);
            return;
        }

        if (hard)
        {
            _ = core.CallDevToolsProtocolMethodAsync("Page.reload", "{\"ignoreCache\":true}");
        }
        else
        {
            core.Reload();
        }
    }

    private void Home_Click(object sender, RoutedEventArgs e) => NavigateActive(Settings.General.HomepageUrl);

    private async Task DuplicateWithHistoryStepAsync(BrowserTab tab, int step)
    {
        // Opens the previous page in a new tab (Ctrl+click on Back).
        if (tab.WebView.LiveCore() is not { } core)
        {
            return;
        }

        try
        {
            var json = await core.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}");
            using var doc = JsonDocument.Parse(json);
            var index = doc.RootElement.GetProperty("currentIndex").GetInt32() + step;
            var entries = doc.RootElement.GetProperty("entries");
            if (index >= 0 && index < entries.GetArrayLength())
            {
                CreateTab(entries[index].GetProperty("url").GetString(), activate: false, opener: tab);
            }
        }
        catch (Exception ex)
        {
            Log.Debug("History lookup failed: " + ex.Message);
        }
    }

    private async void BackForward_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (_activeTab?.WebView.LiveCore() is not { } core || sender is not Button button)
        {
            return;
        }

        try
        {
            var json = await core.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}");
            using var doc = JsonDocument.Parse(json);
            var current = doc.RootElement.GetProperty("currentIndex").GetInt32();
            var entries = doc.RootElement.GetProperty("entries").EnumerateArray()
                .Select((entry, i) => (Index: i, Id: entry.GetProperty("id").GetInt32(), Title: entry.GetProperty("title").GetString(), Url: entry.GetProperty("url").GetString()))
                .ToList();
            var back = (string)button.Tag == "back";
            var list = back ? entries.Where(x => x.Index < current).Reverse() : entries.Where(x => x.Index > current);
            var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var item in list.Take(15))
            {
                var menuItem = new MenuItem { Header = string.IsNullOrWhiteSpace(item.Title) ? item.Url : item.Title };
                var entryId = item.Id;
                menuItem.Click += (_, _) => _ = core.CallDevToolsProtocolMethodAsync("Page.navigateToHistoryEntry", $"{{\"entryId\":{entryId}}}");
                menu.Items.Add(menuItem);
            }

            if (menu.Items.Count > 0)
            {
                ShowMenu(menu);
            }
        }
        catch (Exception ex)
        {
            Log.Debug("History menu failed: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ address bar

    public void FocusAddressBar()
    {
        if (_fullscreen != null)
        {
            return;
        }

        if (_webViewFocused && AddressBar.IsKeyboardFocused)
        {
            // WPF still believes the address bar is focused although the page took focus; reset it.
            Keyboard.ClearFocus();
        }

        _webViewFocused = false;
        AddressBar.Focus();
        Keyboard.Focus(AddressBar);
        AddressBar.SelectAll();
        AddressBox.BorderBrush = Dialogs.Brush(this, "AccentBrush");
    }

    private bool _webViewFocused;

    /// <summary>Called when a web page takes keyboard focus (the address bar is no longer being edited).</summary>
    private void OnWebViewFocused()
    {
        _webViewFocused = true;
        AddressBox.BorderBrush = System.Windows.Media.Brushes.Transparent;
        SuggestionsPopup.IsOpen = false;
        _suggestCts?.Cancel();
        var abandonedEdit = _addressEdited;
        _addressEdited = false;
        if (abandonedEdit)
        {
            UpdateAddressBarText(); // the user typed something and clicked away: show the page address again
        }
    }

    private void AddressBar_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _addressEdited = false;
        _webViewFocused = false;
        AddressBox.BorderBrush = Dialogs.Brush(this, "AccentBrush");
        Dispatcher.BeginInvoke(AddressBar.SelectAll, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void AddressBar_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        AddressBox.BorderBrush = System.Windows.Media.Brushes.Transparent;
        SuggestionsPopup.IsOpen = false;
        _suggestCts?.Cancel();
        UpdateAddressBarText();
    }

    private void AddressBar_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!AddressBar.IsKeyboardFocusWithin || _webViewFocused)
        {
            e.Handled = true;
            FocusAddressBar();
        }
    }

    private void AddressBar_TextChanged(object sender, TextChangedEventArgs e)
    {
        AddressPlaceholder.Visibility = AddressBar.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_settingAddressText || !AddressBar.IsKeyboardFocused || _webViewFocused)
        {
            return;
        }

        _addressEdited = true;
        UpdateSuggestions(AddressBar.Text);
    }

    private void AddressBar_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                {
                    var mods = NativeMethods.CurrentModifiers();
                    string? target = null;
                    if (SuggestionsPopup.IsOpen && SuggestionsList.SelectedItem is SuggestionItem selected)
                    {
                        target = selected.Url;
                    }

                    var text = AddressBar.Text.Trim();
                    if ((mods & ModifierKeys.Control) != 0 && !text.Contains('.') && !text.Contains(' ') && text.Length > 0)
                    {
                        target = $"https://www.{text}.com/";
                    }

                    SuggestionsPopup.IsOpen = false;
                    e.Handled = true;
                    if (target is null && Omnibox.Interpret(text).Kind == OmniboxKind.Internal)
                    {
                        OpenInternalUrl(text);
                        return;
                    }

                    target ??= Omnibox.ToNavigableUrl(text, SearchEngines.Resolve(Settings.Search));
                    if (target is null)
                    {
                        return;
                    }

                    _addressEdited = false;
                    if ((mods & ModifierKeys.Alt) != 0)
                    {
                        CreateTab(target, activate: true, opener: _activeTab);
                    }
                    else
                    {
                        SetAddressText(WebAssets.DisplayUrl(target));
                        NavigateActive(target);
                    }

                    _activeTab?.WebView?.Focus();
                    break;
                }

            case Key.Escape:
                e.Handled = true;
                if (SuggestionsPopup.IsOpen)
                {
                    SuggestionsPopup.IsOpen = false;
                }
                else
                {
                    var display = _activeTab is null ? string.Empty : WebAssets.DisplayUrl(_activeTab.Url);
                    _addressEdited = false;
                    if (AddressBar.Text != display)
                    {
                        SetAddressText(display);
                        AddressBar.SelectAll();
                    }
                    else
                    {
                        _activeTab?.WebView?.Focus();
                    }
                }

                break;
            case Key.Down:
            case Key.Up:
                if (SuggestionsPopup.IsOpen && SuggestionsList.Items.Count > 0)
                {
                    var delta = e.Key == Key.Down ? 1 : -1;
                    var index = (SuggestionsList.SelectedIndex + delta + SuggestionsList.Items.Count) % SuggestionsList.Items.Count;
                    SuggestionsList.SelectedIndex = index;
                    SuggestionsList.ScrollIntoView(SuggestionsList.SelectedItem);
                    e.Handled = true;
                }

                break;
            case Key.Delete when (Keyboard.Modifiers & ModifierKeys.Shift) != 0:
                if (SuggestionsPopup.IsOpen && SuggestionsList.SelectedItem is SuggestionItem { Glyph: Glyphs.History } history && !IsPrivate)
                {
                    Context.Db.History.DeleteUrl(history.Url);
                    UpdateSuggestions(AddressBar.Text);
                    e.Handled = true;
                }

                break;
        }
    }

    private void SuggestionsList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(SuggestionsList, source) is ListBoxItem { DataContext: SuggestionItem item })
        {
            SuggestionsPopup.IsOpen = false;
            NavigateActive(item.Url);
            _activeTab?.WebView?.Focus();
        }
    }

    private void UpdateSuggestions(string text)
    {
        _suggestCts?.Cancel();
        if (string.IsNullOrWhiteSpace(text))
        {
            SuggestionsPopup.IsOpen = false;
            return;
        }

        var engine = SearchEngines.Resolve(Settings.Search);
        var items = new List<SuggestionItem>();
        var interpretation = Omnibox.Interpret(text);
        var search = new SuggestionItem(Glyphs.Search, text.Trim(), $"{engine.Name} search", engine.BuildSearchUrl(text.Trim()));
        if (interpretation.Kind == OmniboxKind.Url)
        {
            items.Add(new SuggestionItem(Glyphs.Globe, interpretation.Value, "Go to site", interpretation.Value));
            items.Add(search);
        }
        else if (interpretation.Kind == OmniboxKind.Internal)
        {
            items.Add(new SuggestionItem(Glyphs.Settings, text.Trim(), "Armchro page", text.Trim()));
        }
        else
        {
            items.Add(search);
        }

        try
        {
            foreach (var bookmark in Context.Db.Bookmarks.Search(text, 3))
            {
                if (bookmark.Url != null && items.All(i => i.Url != bookmark.Url))
                {
                    items.Add(new SuggestionItem(Glyphs.StarFilled, bookmark.Title, bookmark.Url, bookmark.Url));
                }
            }

            foreach (var suggestion in Context.Db.History.Suggest(text, 6))
            {
                if (items.All(i => i.Url != suggestion.Url))
                {
                    items.Add(new SuggestionItem(Glyphs.History, string.IsNullOrWhiteSpace(suggestion.Title) ? suggestion.Url : suggestion.Title, suggestion.Url, suggestion.Url));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug("Local suggestions failed: " + ex.Message);
        }

        ShowSuggestions(items);
        if (Settings.Search.RemoteSuggestions && !IsPrivate && interpretation.Kind == OmniboxKind.Search && engine.SuggestUrl != null)
        {
            var cts = new CancellationTokenSource();
            _suggestCts = cts;
            _ = FetchRemoteSuggestionsAsync(text.Trim(), engine, items, cts.Token);
        }
    }

    private void ShowSuggestions(List<SuggestionItem> items)
    {
        var selected = SuggestionsList.SelectedIndex;
        SuggestionsList.ItemsSource = items;
        SuggestionsList.SelectedIndex = items.Count > 0 ? Math.Clamp(selected < 0 ? 0 : selected, 0, items.Count - 1) : -1;
        SuggestionsPopup.IsOpen = items.Count > 0 && AddressBar.IsKeyboardFocused;
    }

    private async Task FetchRemoteSuggestionsAsync(string query, SearchEngine engine, List<SuggestionItem> local, CancellationToken token)
    {
        try
        {
            await Task.Delay(180, token);
            var url = engine.BuildSuggestUrl(query);
#if ARMCHRO_TESTHOOKS
            if (Environment.GetEnvironmentVariable("ARMCHRO_E2E_SUGGEST_URL") is { Length: > 0 } testUrl)
            {
                url = testUrl.Replace("%s", Uri.EscapeDataString(query), StringComparison.Ordinal);
            }
#endif
            if (url is null)
            {
                return;
            }

            // Per-profile client without cookies: suggestion servers cannot link one profile to another.
            var json = await Context.SuggestionClient.GetStringAsync(url, token);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() < 2)
            {
                return;
            }

            var remote = doc.RootElement[1].EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String)
                .Select(e => e.GetString()!)
                .Where(s => !string.Equals(s, query, StringComparison.OrdinalIgnoreCase))
                .Take(4)
                .Select(s => new SuggestionItem(Glyphs.Search, s, $"{engine.Name} search", engine.BuildSearchUrl(s), IsRemote: true));
            if (token.IsCancellationRequested || !AddressBar.IsKeyboardFocused)
            {
                return;
            }

            var merged = local.Take(1).Concat(remote).Concat(local.Skip(1)).ToList();
            ShowSuggestions(merged);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Debug("Remote suggestions unavailable: " + ex.Message);
        }
    }

    /// <summary>armchro:// addresses open the browser's own pages and tools.</summary>
    public void OpenInternalUrl(string url)
    {
        var path = url.Trim().ToLowerInvariant().Replace("armchro://", string.Empty, StringComparison.Ordinal).Trim('/');
        var section = path.Contains('/') ? path[(path.IndexOf('/') + 1)..] : null;
        var page = path.Split('/')[0];
        switch (page)
        {
            case "newtab":
            case "":
                NavigateActive(WebAssets.NewTabUrl);
                break;
            case "settings":
                OpenSettings(section);
                break;
            case "history":
            case "bookmarks":
            case "downloads":
                OpenLibrary(page);
                break;
            case "privacy":
                OpenPrivacyDashboard();
                break;
            case "security":
                OpenSecurityCenter();
                break;
            case "performance":
                OpenPerformanceManager();
                break;
            case "network":
                OpenNetworkMonitor();
                break;
            case "profiles":
                OpenProfileManager();
                break;
            case "about":
                OpenSettings("about");
                break;
            default:
                ShowInfoBar($"Unknown Armchro page: {url}. Try armchro://settings, armchro://history, armchro://privacy or armchro://security.", warning: true);
                break;
        }
    }

    // ------------------------------------------------------------------ site information

    private void SiteInfo_Click(object sender, RoutedEventArgs e)
    {
        BuildSiteInfo();
        SiteInfoPopup.IsOpen = true;
    }

    private void BuildSiteInfo()
    {
        var panel = SiteInfoContent;
        panel.Children.Clear();
        var tab = _activeTab;
        if (tab is null)
        {
            return;
        }

        var security = tab.Security;
        var host = DomainUtils.GetHost(tab.Url) ?? tab.DisplayUrl;
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        header.Children.Add(new TextBlock
        {
            Text = security.Glyph,
            Style = (Style)FindResource("Glyph"),
            FontSize = 16,
            Margin = new Thickness(0, 0, 10, 0),
            Foreground = security.Kind is ConnectionKind.NotSecure or ConnectionKind.Broken ? Dialogs.Brush(this, "WarningBrush") : Dialogs.Brush(this, "AccentBrush"),
        });
        header.Children.Add(new TextBlock { Text = security.Headline, FontWeight = FontWeights.SemiBold, FontSize = 14 });
        panel.Children.Add(header);
        panel.Children.Add(new TextBlock { Text = host, Style = (Style)FindResource("Muted"), Margin = new Thickness(0, 0, 0, 8) });
        if (security.Description.Length > 0)
        {
            panel.Children.Add(new TextBlock { Text = security.Description, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        }

        if (security.Certificate is { } cert)
        {
            var details = $"Issued to: {cert.Subject}\nIssued by: {cert.Issuer}\nValid until: {cert.ValidTo:d}";
            if (security.Protocol != null)
            {
                details += $"\nConnection: {security.Protocol}, {security.Cipher}";
            }

            panel.Children.Add(new TextBlock { Text = details, Style = (Style)FindResource("Muted"), Margin = new Thickness(0, 0, 0, 8) });
            var button = new Button { Content = "Certificate details", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };
            button.Click += (_, _) =>
            {
                SiteInfoPopup.IsOpen = false;
                TextViewerWindow.Show(this, "Certificate for " + host, FormatCertificate(security, cert));
            };
            panel.Children.Add(button);
        }

        var origin = DomainUtils.GetOrigin(tab.Url);
        if (origin != null && !IsPrivate && !WebAssets.IsInternal(tab.Url))
        {
            panel.Children.Add(new Separator());
            panel.Children.Add(new TextBlock { Text = "Permissions", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
            var stored = Context.Db.Permissions.ForOrigin(origin);
            var kinds = stored.Select(p => p.Kind).ToList();
            if (tab.PendingPermission != null)
            {
                kinds.Add(tab.PendingPermission.Kind.ToString());
            }

            if (kinds.Count == 0)
            {
                panel.Children.Add(new TextBlock { Text = "This site hasn't asked for any permissions.", Style = (Style)FindResource("Muted") });
            }

            foreach (var kind in kinds.Distinct())
            {
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                var combo = new ComboBox { Width = 110, MinWidth = 110, ItemsSource = new[] { "Ask", "Allow", "Block" } };
                combo.SelectedIndex = (int)(stored.FirstOrDefault(p => p.Kind == kind)?.State ?? SitePermissionState.Ask);
                var capturedKind = kind;
                combo.SelectionChanged += (_, _) => SetSitePermission(origin, capturedKind, (SitePermissionState)combo.SelectedIndex);
                DockPanel.SetDock(combo, Dock.Right);
                row.Children.Add(combo);
                row.Children.Add(new TextBlock { Text = PermissionInfo.Name(kind), VerticalAlignment = VerticalAlignment.Center });
                panel.Children.Add(row);
            }

            panel.Children.Add(new Separator());
            var cookies = new Button { Content = "Delete cookies and site data", HorizontalAlignment = HorizontalAlignment.Left };
            cookies.Click += async (_, _) =>
            {
                SiteInfoPopup.IsOpen = false;
                await ClearSiteDataAsync(tab, origin);
            };
            panel.Children.Add(cookies);
            var settings = new Button { Content = "Site settings and permissions", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
            settings.Click += (_, _) =>
            {
                SiteInfoPopup.IsOpen = false;
                OpenSecurityCenter("permissions");
            };
            panel.Children.Add(settings);
        }
    }

    private static string FormatCertificate(SiteSecurity security, CertificateSummary cert)
    {
        var lines = new List<string>
        {
            $"Subject (issued to):  {cert.Subject}",
            $"Issuer (issued by):   {cert.Issuer}",
            $"Valid from:           {cert.ValidFrom:F}",
            $"Valid until:          {cert.ValidTo:F}",
            $"Serial number:        {cert.SerialNumber}",
            $"SHA-256 fingerprint:  {cert.Sha256}",
            $"Signature algorithm:  {cert.SignatureAlgorithm}",
            $"Public key:           {cert.PublicKey}",
            string.Empty,
            $"Protocol:             {security.Protocol}",
            $"Key exchange:         {security.KeyExchange}",
            $"Cipher:               {security.Cipher}",
            string.Empty,
            "Certificate chain:",
        };
        lines.AddRange(cert.Chain.Select((c, i) => $"  {new string(' ', i * 2)}{c}"));
        if (cert.AlternativeNames.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add("Subject alternative names:");
            lines.AddRange(cert.AlternativeNames.Select(n => "  " + n));
        }

        return string.Join(Environment.NewLine, lines);
    }

    private void SetSitePermission(string origin, string kind, SitePermissionState state)
    {
        Context.Db.Permissions.Set(origin, kind, state);
        if (Enum.TryParse<CoreWebView2PermissionKind>(kind, out var permissionKind) && _activeTab?.WebView.LiveCore() is { } core)
        {
            var engineState = state switch
            {
                SitePermissionState.Allow => CoreWebView2PermissionState.Allow,
                SitePermissionState.Block => CoreWebView2PermissionState.Deny,
                _ => CoreWebView2PermissionState.Default,
            };
            _ = core.Profile.SetPermissionStateAsync(permissionKind, origin, engineState);
        }
    }

    private async Task ClearSiteDataAsync(BrowserTab tab, string origin)
    {
        if (tab.WebView.LiveCore() is not { } core)
        {
            return;
        }

        try
        {
            var cookies = await core.CookieManager.GetCookiesAsync(tab.Url);
            foreach (var cookie in cookies)
            {
                core.CookieManager.DeleteCookie(cookie);
            }

            await core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin",
                JsonSerializer.Serialize(new { origin, storageTypes = "all" }));
            LogSecurity(SecurityEventKinds.BrowsingDataCleared, SecuritySeverity.Info, origin, $"Cookies ({cookies.Count}) and site storage deleted.");
            ShowInfoBar($"Deleted {cookies.Count} cookie(s) and stored data for {DomainUtils.GetHost(origin)}.", "Reload", () => Reload(false));
        }
        catch (Exception ex)
        {
            Log.Warn("Clearing site data failed.", ex);
            ShowInfoBar("Site data could not be fully cleared: " + ex.Message, warning: true);
        }
    }

    // ------------------------------------------------------------------ privacy shield

    private async void Blocking_Click(object sender, RoutedEventArgs e)
    {
        if (_activeTab is { } tab && CanSwitchBlocking(tab))
        {
            await SetBlockingPausedAsync(tab, !tab.BlockingPausedForSite);
        }
    }

    /// <summary>
    /// Turns ad and tracker blocking off or back on for the tab's site and reloads the page to show the result. A page
    /// that holds text the user typed (or cannot be checked for it) is not reloaded without asking.
    /// </summary>
    private async Task SetBlockingPausedAsync(BrowserTab tab, bool paused)
    {
        var host = tab.PageHost!;
        Context.SetBlockingPaused(host, paused, IsPrivate);
        var work = await DetectUnsavedWorkAsync(tab);
        if (IsClosing || !Tabs.Contains(tab) || tab.PageHost != host)
        {
            return; // closed or on another site meanwhile
        }

        if (work == UnsavedWork.None)
        {
            ReloadTab(tab, hard: false);
            return;
        }

        ShowInfoBar($"Ad and tracker blocking is now {(paused ? "off" : "on")} for {SitePauses.SiteFor(host)}. Reload the page to see the change; text you typed on it would be lost.",
            "Reload", () =>
            {
                if (Tabs.Contains(tab))
                {
                    ReloadTab(tab, hard: false);
                }
            });
    }

    private void Shield_Click(object sender, RoutedEventArgs e)
    {
        BuildShield();
        ShieldPopup.IsOpen = true;
    }

    private void BuildShield()
    {
        var panel = ShieldContent;
        panel.Children.Clear();
        var tab = _activeTab;
        var host = tab?.PageHost;
        var privacy = Settings.Privacy;
        panel.Children.Add(new TextBlock { Text = "Tracking and ad protection", FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 0, 0, 8) });

        if (!privacy.BlockingEnabled)
        {
            panel.Children.Add(new TextBlock { Text = "Ad and tracker blocking is turned off in Settings.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        }
        else if (host is null || tab!.IsInternalPage)
        {
            panel.Children.Add(new TextBlock { Text = "Nothing to block on this page.", Style = (Style)FindResource("Muted"), Margin = new Thickness(0, 0, 0, 8) });
        }
        else
        {
            var site = SitePauses.SiteFor(host);
            var toggle = new CheckBox { Content = $"Block ads and trackers on {site}", IsChecked = !tab.BlockingPausedForSite };
            toggle.Click += async (_, _) =>
            {
                ShieldPopup.IsOpen = false;
                if (tab.PageHost == host)
                {
                    await SetBlockingPausedAsync(tab, toggle.IsChecked != true);
                }
            };
            panel.Children.Add(toggle);
            var summary = tab.BlockedCount == 0
                ? "Nothing blocked on this page."
                : $"{tab.BlockedCount} request(s) blocked on this page: " +
                  string.Join(", ", tab.BlockedByCategory.OrderByDescending(p => p.Value).Select(p => $"{p.Value} {p.Key.DisplayName().ToLowerInvariant()}"));
            panel.Children.Add(new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) });
        }

        panel.Children.Add(new TextBlock
        {
            Text = privacy.BlockMalicious
                ? "Dangerous-site protection is on (always, even when ad blocking is paused)."
                : "Dangerous-site protection is off.",
            Style = (Style)FindResource("Muted"),
            Margin = new Thickness(0, 0, 0, 10),
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var dashboard = new Button { Content = "Privacy dashboard", Margin = new Thickness(0, 0, 8, 0) };
        dashboard.Click += (_, _) =>
        {
            ShieldPopup.IsOpen = false;
            OpenPrivacyDashboard();
        };
        var settings = new Button { Content = "Settings" };
        settings.Click += (_, _) =>
        {
            ShieldPopup.IsOpen = false;
            OpenSettings("privacy");
        };
        buttons.Children.Add(dashboard);
        buttons.Children.Add(settings);
        panel.Children.Add(buttons);
    }

    // ------------------------------------------------------------------ bookmarks (star)

    private Bookmark? _editingBookmark;

    private void Star_Click(object sender, RoutedEventArgs e) => ShowBookmarkPopup(addIfMissing: true);

    public void ShowBookmarkPopup(bool addIfMissing)
    {
        var tab = _activeTab;
        if (tab is null || string.IsNullOrEmpty(tab.Url) || WebAssets.IsInternal(tab.Url))
        {
            return;
        }

        var repo = Context.Db.Bookmarks;
        var existing = repo.FindByUrl(tab.Url);
        if (existing is null && addIfMissing)
        {
            var id = repo.Add(repo.BarFolderId, tab.Title, tab.Url);
            existing = repo.Get(id);
            BookmarkPopupTitle.Text = "Bookmark added";
        }
        else
        {
            BookmarkPopupTitle.Text = "Edit bookmark";
        }

        if (existing is null)
        {
            return;
        }

        _editingBookmark = existing;
        BookmarkNameBox.Text = existing.Title;
        var folders = AllFolders();
        BookmarkFolderBox.ItemsSource = folders;
        BookmarkFolderBox.SelectedItem = folders.FirstOrDefault(f => f.Id == existing.ParentId) ?? folders.FirstOrDefault();
        UpdateStar();
        BookmarkPopup.IsOpen = true;
        BookmarkNameBox.Focus();
        BookmarkNameBox.SelectAll();
    }

    /// <summary>All bookmark folders with indented titles (for pickers).</summary>
    public List<FolderChoice> AllFolders()
    {
        var all = Context.Db.Bookmarks.GetAll();
        var result = new List<FolderChoice>();
        void Walk(long? parent, int depth)
        {
            foreach (var folder in all.Where(b => b.IsFolder && b.ParentId == parent).OrderBy(b => b.Position))
            {
                result.Add(new FolderChoice(folder.Id, new string(' ', depth * 3) + folder.Title));
                Walk(folder.Id, depth + 1);
            }
        }

        Walk(null, 0);
        return result;
    }

    private void BookmarkDone_Click(object sender, RoutedEventArgs e)
    {
        if (_editingBookmark is { } bookmark)
        {
            var repo = Context.Db.Bookmarks;
            repo.Update(bookmark.Id, string.IsNullOrWhiteSpace(BookmarkNameBox.Text) ? bookmark.Title : BookmarkNameBox.Text, bookmark.Url);
            if (BookmarkFolderBox.SelectedItem is FolderChoice folder && folder.Id != bookmark.ParentId)
            {
                repo.Move(bookmark.Id, folder.Id);
            }
        }

        BookmarkPopup.IsOpen = false;
        UpdateStar();
    }

    private void BookmarkRemove_Click(object sender, RoutedEventArgs e)
    {
        if (_editingBookmark is { } bookmark)
        {
            Context.Db.Bookmarks.Delete(bookmark.Id);
        }

        BookmarkPopup.IsOpen = false;
        UpdateStar();
    }
}

public sealed record FolderChoice(long Id, string Title);
