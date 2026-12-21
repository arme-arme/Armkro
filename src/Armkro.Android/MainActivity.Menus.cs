using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Webkit;
using Android.Widget;
using Armkro.Core.Navigation;
using Armkro.Core.Settings;
using Armkro.Core.Themes;
using Color = Android.Graphics.Color;
using View = Android.Views.View;
using ArmkroTheme = Armkro.Core.Themes.Theme;

namespace Armkro.Mobile;

public sealed partial class MainActivity
{
    private const int FileChooserRequest = 41;
    private const int StoragePermissionRequest = 42;
    private IValueCallback? _fileCallback;
    private Action<bool>? _afterStoragePermission;

    // ---- Main menu ----

    private void ShowMainMenu()
    {
        var tab = _active;
        if (tab is null)
        {
            return;
        }

        var isWeb = !tab.IsNewTabPage && MobileServices.IsWebUrl(tab.Url);
        var bookmarked = isWeb && _services.Db.Bookmarks.FindByUrl(tab.Url) is not null;
        var popup = new PopupMenu(this, _menuButton);
        var menu = popup.Menu!;
        menu.Add(0, 1, 0, "New tab");
        menu.Add(0, 2, 1, "Forward")!.SetEnabled(tab.View.CanGoForward());
        menu.Add(0, 3, 2, bookmarked ? "Remove bookmark" : "Bookmark this page")!.SetEnabled(isWeb);
        menu.Add(0, 4, 3, "Bookmarks");
        menu.Add(0, 5, 4, "History");
        menu.Add(0, 6, 5, "Find in page")!.SetEnabled(isWeb);
        menu.Add(0, 7, 6, "Share page")!.SetEnabled(isWeb);
        menu.Add(0, 8, 7, "Desktop site")!.SetCheckable(true)!.SetChecked(tab.DesktopMode)!.SetEnabled(isWeb);
        menu.Add(0, 9, 8, "Downloads");
        menu.Add(0, 10, 9, "Settings");
        popup.MenuItemClick += (_, e) => OnMenuItem(tab, e.Item!.ItemId, bookmarked);
        popup.Show();
    }

    private void OnMenuItem(BrowserTab tab, int id, bool bookmarked)
    {
        switch (id)
        {
            case 1:
                CreateTab(null, select: true, opener: null);
                FocusAddressBar();
                break;
            case 2:
                if (tab.View.CanGoForward())
                {
                    tab.View.GoForward();
                }

                break;
            case 3:
                ToggleBookmark(tab, bookmarked);
                break;
            case 4:
                ShowBookmarks();
                break;
            case 5:
                ShowHistory();
                break;
            case 6:
                ShowFind();
                break;
            case 7:
                Share(tab.Url, tab.Title);
                break;
            case 8:
                tab.DesktopMode = !tab.DesktopMode;
                tab.View.Settings!.UserAgentString = tab.DesktopMode ? DesktopUserAgent() : MobileUserAgent();
                tab.View.Reload();
                break;
            case 9:
                TryStart(new Intent(DownloadManager.ActionViewDownloads), "No downloads app was found.");
                break;
            case 10:
                ShowSettings();
                break;
        }
    }

    private void ShowTabMenu(BrowserTab tab)
    {
        var items = new[] { "Close tab", "Close other tabs", "Duplicate tab" };
        Dialog().SetTitle(tab.DisplayTitle)!
            .SetItems(items, (_, e) =>
            {
                switch (e.Which)
                {
                    case 0:
                        CloseTab(tab);
                        break;
                    case 1:
                        foreach (var other in _tabs.Where(t => t != tab).ToList())
                        {
                            CloseTab(other);
                        }

                        SelectTab(tab);
                        break;
                    case 2:
                        var url = tab.PendingUrl ?? tab.Url;
                        CreateTab(MobileServices.IsWebUrl(url) ? url : null, select: true, opener: null);
                        break;
                }
            })!
            .ShowThemed(_style);
    }

    private void ToggleBookmark(BrowserTab tab, bool bookmarked)
    {
        var db = _services.Db.Bookmarks;
        if (bookmarked)
        {
            db.DeleteByUrl(tab.Url);
            Toast("Bookmark removed");
        }
        else
        {
            db.Add(db.BarFolderId, string.IsNullOrWhiteSpace(tab.Title) ? DomainUtils.GetHost(tab.Url) ?? tab.Url : tab.Title, tab.Url);
            Toast("Bookmarked");
        }
    }

    private void Share(string url, string? title)
    {
        var send = new Intent(Intent.ActionSend);
        send.SetType("text/plain");
        send.PutExtra(Intent.ExtraText, url);
        if (!string.IsNullOrWhiteSpace(title))
        {
            send.PutExtra(Intent.ExtraSubject, title);
        }

        TryStart(Intent.CreateChooser(send, "Share link")!, "No app can share this link.");
    }

    private void CopyText(string label, string text)
    {
        var clipboard = (Android.Content.ClipboardManager?)GetSystemService(ClipboardService);
        if (clipboard is not null)
        {
            clipboard.PrimaryClip = ClipData.NewPlainText(label, text);
            Toast("Copied");
        }
    }

    private void TryStart(Intent intent, string failure)
    {
        try
        {
            StartActivity(intent);
        }
        catch (ActivityNotFoundException)
        {
            Toast(failure);
        }
    }

    private AlertDialog.Builder Dialog()
        => new(this, _style.IsDark ? Android.Resource.Style.ThemeMaterialDialogAlert : Android.Resource.Style.ThemeMaterialLightDialogAlert);

    // ---- Site shield and information ----

    private void ShowShieldDialog()
    {
        var tab = _active;
        if (tab?.PageHost is not { } host)
        {
            return;
        }

        var paused = _services.IsAllowlisted(host);
        var message = paused
            ? $"Ad and tracker blocking is turned off for {host}. Protection from dangerous sites stays on."
            : $"Armkro blocked {tab.BlockedCount} ads and trackers on this page.\n\nIf the site does not work properly, turn blocking off for {host}. Protection from dangerous sites stays on.";
        Dialog().SetTitle(host)!
            .SetMessage(message)!
            .SetPositiveButton(paused ? "Turn blocking on" : "Turn blocking off for this site", (_, _) =>
            {
                _services.SetAllowlisted(host, !paused);
                tab.View.Reload();
                UpdateShield();
            })!
            .SetNegativeButton("Close", (_, _) => { })!
            .ShowThemed(_style);
    }

    private void ShowSiteInfo()
    {
        var tab = _active;
        if (tab is null || !MobileServices.IsWebUrl(tab.Url))
        {
            return;
        }

        var secure = tab.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        var message = secure
            ? "The connection to this site is encrypted (HTTPS). Information you send cannot be read by others on the network."
            : "The connection to this site is not encrypted. Do not enter passwords or payment details here.";
        Dialog().SetTitle(DomainUtils.GetHost(tab.Url) ?? tab.Url)!
            .SetMessage(message)!
            .SetPositiveButton("Close", (_, _) => { })!
            .ShowThemed(_style);
    }

    // ---- Long press on links and images ----

    private bool OnWebViewLongClick(BrowserTab tab)
    {
        var hit = tab.View.GetHitTestResult();
        if (hit is null)
        {
            return false;
        }

        var extra = hit.Extra;
        switch (hit.Type)
        {
            case HitTestResult.SrcAnchorType:
                ShowLinkMenu(tab, extra, null);
                return true;
            case HitTestResult.SrcImageAnchorType:
                var handler = new HrefHandler((href, src) => ShowLinkMenu(tab, href ?? extra, src ?? extra));
                tab.View.RequestFocusNodeHref(handler.ObtainMessage());
                return true;
            case HitTestResult.ImageType:
                ShowLinkMenu(tab, null, extra);
                return true;
            default:
                return false;
        }
    }

    private void ShowLinkMenu(BrowserTab tab, string? link, string? image)
    {
        var items = new List<(string Label, Action Run)>();
        if (MobileServices.IsWebUrl(link))
        {
            items.Add(("Open in new tab", () => CreateTab(link!, select: true, opener: tab)));
            items.Add(("Open in background tab", () => CreateTab(link!, select: false, opener: tab)));
            items.Add(("Copy link address", () => CopyText("Link", link!)));
            items.Add(("Share link", () => Share(link!, null)));
        }

        if (MobileServices.IsWebUrl(image))
        {
            items.Add(("Open image in new tab", () => CreateTab(image!, select: true, opener: tab)));
            items.Add(("Download image", () => OnDownloadRequested(tab, image!, tab.View.Settings!.UserAgentString, null, null, -1)));
            items.Add(("Copy image address", () => CopyText("Image", image!)));
        }

        if (items.Count == 0)
        {
            return;
        }

        Dialog().SetTitle(link ?? image)!
            .SetItems(items.Select(i => i.Label).ToArray(), (_, e) => items[e.Which].Run())!
            .ShowThemed(_style);
    }

    // ---- Links to other apps ----

    /// <summary>Opens tel:, mailto:, intent: and other non-web links in another app, after a tap and a confirmation.</summary>
    public void OpenExternal(string url, bool hasGesture)
    {
        if (!hasGesture)
        {
            return; // a page cannot open another app without a tap
        }

        Intent intent;
        string? fallback = null;
        try
        {
            if (url.StartsWith("intent:", StringComparison.OrdinalIgnoreCase))
            {
                intent = Intent.ParseUri(url, IntentUriType.Scheme)!;
                fallback = intent.GetStringExtra("browser_fallback_url");
                // Only open activities that accept links from browsers; never a component the page picked.
                intent.AddCategory(Intent.CategoryBrowsable);
                intent.SetComponent(null);
                intent.Selector = null;
            }
            else
            {
                intent = new Intent(Intent.ActionView, Android.Net.Uri.Parse(url));
                intent.AddCategory(Intent.CategoryBrowsable);
            }
        }
        catch (Exception)
        {
            Toast("Armkro cannot open this link.");
            return;
        }

        var scheme = url.Split(':', 2)[0].ToLowerInvariant();
        var what = scheme switch
        {
            "tel" => "Call " + Uri.UnescapeDataString(url[4..]) + "?",
            "mailto" => "Write an email to " + Uri.UnescapeDataString(url[7..].Split('?')[0]) + "?",
            "sms" or "smsto" => "Send a text message?",
            _ => "This page wants to open another app.",
        };
        Dialog().SetTitle("Open in another app?")!
            .SetMessage(what + "\n\n" + (url.Length > 200 ? url[..200] + "…" : url))!
            .SetPositiveButton("Open", (_, _) =>
            {
                try
                {
                    StartActivity(intent);
                }
                catch (ActivityNotFoundException)
                {
                    if (MobileServices.IsWebUrl(fallback) && _active is { } tab)
                    {
                        Load(tab, fallback!);
                    }
                    else
                    {
                        Toast("No app on this phone can open this link.");
                    }
                }
            })!
            .SetNegativeButton("Cancel", (_, _) => { })!
            .ShowThemed(_style);
    }

    // ---- Downloads ----

    public void OnDownloadRequested(BrowserTab tab, string url, string? userAgent, string? contentDisposition, string? mimeType, long length)
    {
        RunOnUiThread(() =>
        {
            if (!MobileServices.IsWebUrl(url))
            {
                Toast("Armkro for Android cannot save this kind of download yet.", longer: true);
                return;
            }

            // Android's download manager fetches the file again on its own, past Armkro's request filter: check the
            // address against the dangerous-site lists here (a link that only downloads never shows a page to block).
            var danger = _services.CheckDangerous(url);
            if (danger.Blocked)
            {
                Dialog().SetTitle("Download blocked")!
                    .SetMessage((DomainUtils.GetHost(url) ?? url) + " is on the list " + _services.ListName(danger)
                                + " of sites that spread malware or try to steal passwords. Armkro did not download the file.")!
                    .SetPositiveButton("OK", (_, _) => { })!
                    .ShowThemed(_style);
                return;
            }

            var name = URLUtil.GuessFileName(url, contentDisposition, mimeType) ?? "download";
            var host = DomainUtils.GetHost(url) ?? url;
            var size = length > 0 ? Android.Text.Format.Formatter.FormatShortFileSize(this, length) : "unknown size";
            var risky = name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".apks", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".xapk", StringComparison.OrdinalIgnoreCase) || mimeType == "application/vnd.android.package-archive";
            var message = $"{name}\n{size} · from {host}";
            if (risky)
            {
                message += "\n\nThis file can install an app on your phone. Only open it if you trust " + host + ".";
            }

            Dialog().SetTitle("Download file?")!
                .SetMessage(message)!
                .SetPositiveButton("Download", (_, _) => WithStoragePermission(publicFolder => StartDownload(url, name, userAgent, mimeType, host, publicFolder)))!
                .SetNegativeButton("Cancel", (_, _) => { })!
                .ShowThemed(_style);
        });
    }

    private void StartDownload(string url, string name, string? userAgent, string? mimeType, string host, bool publicFolder)
    {
        try
        {
            var request = new DownloadManager.Request(Android.Net.Uri.Parse(url));
            if (!string.IsNullOrEmpty(mimeType))
            {
                request.SetMimeType(mimeType);
            }

            request.AddRequestHeader("User-Agent", userAgent ?? MobileUserAgent());
            if (CookieManager.Instance?.GetCookie(url) is { Length: > 0 } cookie)
            {
                request.AddRequestHeader("Cookie", cookie);
            }

            request.SetTitle(name);
            request.SetDescription(host);
            request.SetNotificationVisibility(DownloadVisibility.VisibleNotifyCompleted);
            if (publicFolder)
            {
                request.SetDestinationInExternalPublicDir(Android.OS.Environment.DirectoryDownloads, name);
            }
            else
            {
                request.SetDestinationInExternalFilesDir(this, Android.OS.Environment.DirectoryDownloads, name);
            }

            var manager = (DownloadManager?)GetSystemService(DownloadService);
            manager?.Enqueue(request);
            Toast("Downloading " + name);
        }
        catch (Exception ex)
        {
            Armkro.Core.Logging.Log.Warn("Download could not start.", ex);
            Toast("The download could not start.");
        }
    }

    /// <summary>Android 9 and older need a permission to save into the shared Downloads folder.</summary>
    private void WithStoragePermission(Action<bool> run)
    {
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Q
            || CheckSelfPermission(Manifest.Permission.WriteExternalStorage) == Permission.Granted)
        {
            run(true);
            return;
        }

        _afterStoragePermission = run;
        RequestPermissions(new[] { Manifest.Permission.WriteExternalStorage }, StoragePermissionRequest);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == StoragePermissionRequest && _afterStoragePermission is { } run)
        {
            _afterStoragePermission = null;
            run(grantResults.Length > 0 && grantResults[0] == Permission.Granted);
        }
    }

    // ---- File uploads ----

    public bool ShowFileChooser(IValueCallback callback, WebChromeClient.FileChooserParams parameters)
    {
        _fileCallback?.OnReceiveValue(null);
        _fileCallback = callback;
        try
        {
            StartActivityForResult(parameters.CreateIntent(), FileChooserRequest);
            return true;
        }
        catch (ActivityNotFoundException)
        {
            _fileCallback = null;
            Toast("No app was found to choose a file.");
            return false;
        }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == FileChooserRequest && _fileCallback is { } callback)
        {
            _fileCallback = null;
            var files = WebChromeClient.FileChooserParams.ParseResult((int)resultCode, data);
            callback.OnReceiveValue(files is null ? null : Java.Lang.Object.FromArray(files));
        }
    }

    // ---- Bookmarks and history ----

    private void ShowBookmarks()
    {
        var bookmarks = _services.Db.Bookmarks.GetAll()
            .Where(b => !b.IsFolder && MobileServices.IsWebUrl(b.Url))
            .OrderByDescending(b => b.Created)
            .ToList();
        var items = bookmarks.Select(b => new Suggestion(string.IsNullOrWhiteSpace(b.Title) ? b.Url! : b.Title, b.Url!, b.Url!, Suggestion.BookmarkKind)).ToList();
        ShowList("Bookmarks", items, "No bookmarks yet. Use ⋮ → Bookmark this page.",
            open: item => OpenFromList(item.Url),
            delete: (item, index) =>
            {
                _services.Db.Bookmarks.Delete(bookmarks[index].Id);
                Toast("Bookmark deleted");
            },
            deleteLabel: "Delete bookmark",
            extraButton: null);
    }

    private void ShowHistory()
    {
        var entries = _services.Db.History.Search(null, 300).ToList();
        var items = entries.Select(h => new Suggestion(
            string.IsNullOrWhiteSpace(h.Title) ? h.Url : h.Title,
            h.VisitTime.ToLocalTime().ToString("g") + " · " + (DomainUtils.GetHost(h.Url) ?? h.Url),
            h.Url,
            Suggestion.HistoryKind)).ToList();
        ShowList("History", items, _services.Settings.General.RecordHistory ? "No history yet." : "History is turned off in Settings.",
            open: item => OpenFromList(item.Url),
            delete: (_, index) => _services.Enqueue(() => _services.Db.History.DeleteVisits(new[] { entries[index].VisitId })),
            deleteLabel: "Delete from history",
            extraButton: ("Clear history", () => ConfirmClearHistory()));
    }

    private void OpenFromList(string url)
    {
        if (_active is { } tab)
        {
            Load(tab, url);
        }
    }

    private void ConfirmClearHistory()
    {
        Dialog().SetTitle("Clear all history?")!
            .SetMessage("Every visited page is removed from Armkro's history. This cannot be undone.")!
            .SetPositiveButton("Clear history", (_, _) =>
            {
                _services.Enqueue(() => _services.Db.History.Clear());
                Toast("History cleared");
            })!
            .SetNegativeButton("Cancel", (_, _) => { })!
            .ShowThemed(_style);
    }

    private void ShowList(string title, List<Suggestion> items, string emptyText, Action<Suggestion> open, Action<Suggestion, int> delete,
        string deleteLabel, (string Label, Action Run)? extraButton)
    {
        var builder = Dialog().SetTitle(title)!;
        AlertDialog? dialog = null;
        if (items.Count == 0)
        {
            builder.SetMessage(emptyText);
        }
        else
        {
            var adapter = new SuggestionAdapter(this) { Style = _style };
            adapter.SetItems(items);
            var list = new ListView(this) { Adapter = adapter, DividerHeight = 0 };
            list.ItemClick += (_, e) =>
            {
                dialog?.Dismiss();
                open(items[e.Position]);
            };
            list.ItemLongClick += (_, e) =>
            {
                var index = e.Position;
                Dialog().SetTitle(items[index].Title)!
                    .SetItems(new[] { "Open in new tab", "Copy link address", deleteLabel }, (_, choice) =>
                    {
                        switch (choice.Which)
                        {
                            case 0:
                                dialog?.Dismiss();
                                CreateTab(items[index].Url, select: true, opener: null);
                                break;
                            case 1:
                                CopyText("Link", items[index].Url);
                                break;
                            case 2:
                                delete(items[index], index);
                                dialog?.Dismiss();
                                break;
                        }
                    })!
                    .ShowThemed(_style);
                e.Handled = true;
            };
            builder.SetView(list);
        }

        builder.SetNegativeButton("Close", (_, _) => { });
        if (extraButton is { } extra && items.Count > 0)
        {
            builder.SetNeutralButton(extra.Label, (_, _) => extra.Run());
        }

        dialog = builder.ShowThemed(_style);
    }

    // ---- Settings ----

    private void ShowSettings()
    {
        var p = _services.Settings.Privacy;
        var general = _services.Settings.General;
        var page = new SettingsPage(this, _style);
        AlertDialog? dialog = null;

        page.Section("Appearance");
        page.Row("Theme", _services.Theme.Name, () =>
        {
            dialog?.Dismiss();
            ShowThemePicker();
        });
        var theme = _services.Theme;
        page.Slider("Tab look", ArmkroTheme.DescribeTabOpacity(theme.TabOpacity), theme.TabOpacity,
            onPreview: value => ArmkroTheme.DescribeTabOpacity(value),
            onCommit: value =>
            {
                var editable = _services.EditableTheme();
                editable.TabOpacity = value;
                _services.SaveSettings();
                ApplyTheme();
            });
        page.Toggle("Neon glow on the active tab", "The active tab glows in the accent colour.", theme.Glow, on =>
        {
            var editable = _services.EditableTheme();
            editable.Glow = on;
            _services.SaveSettings();
            ApplyTheme();
        });
        page.Hint("Solid, see-through or invisible tab backgrounds. Below solid, the active tab is underlined. Changing a built-in theme makes your own copy.");

        page.Section("Search");
        page.Row("Search engine", _services.SearchEngine.Name, () =>
        {
            dialog?.Dismiss();
            ShowSearchEnginePicker();
        });

        page.Section("Privacy and security");
        page.Toggle("Block ads", null, p.BlockAds, on => { p.BlockAds = on; _services.SaveSettings(); });
        page.Toggle("Block trackers", null, p.BlockTrackers, on => { p.BlockTrackers = on; _services.SaveSettings(); });
        page.Toggle("Block dangerous sites", "Malware and phishing lists (URLhaus, Phishing URL Blocklist). Android's own Safe Browsing is also on.", p.BlockMalicious,
            on => { p.BlockMalicious = on; _services.SaveSettings(); });
        page.Toggle("Hide ad elements on pages", "Removes empty ad boxes left behind by blocked ads.", p.CosmeticFiltering,
            on => { p.CosmeticFiltering = on; _services.SaveSettings(); });
        page.Toggle("Block third-party cookies", "Strict: stops other sites from recognising you across sites. A few logins inside other sites may stop working.",
            _services.BlockThirdPartyCookies, on =>
            {
                p.TrackingPrevention = on ? TrackingPreventionLevel.Strict : TrackingPreventionLevel.Balanced;
                _services.SaveSettings();
                foreach (var tab in _tabs)
                {
                    CookieManager.Instance?.SetAcceptThirdPartyCookies(tab.View, !on);
                }
            });
        var engine = _services.Filters.Engine;
        var lists = _services.Filters.Subscriptions.Where(s => s.Enabled && !s.IsBuiltIn).ToList();
        var updated = lists.Where(s => s.LastUpdated is not null).Select(s => s.LastUpdated!.Value).DefaultIfEmpty().Max();
        var listStatus = $"{engine.NetworkRuleCount:N0} blocking rules active"
                         + (updated == default ? " (lists not downloaded yet)" : $" · lists updated {updated.LocalDateTime:g}")
                         + $"\n{_services.BlockedTotal:N0} requests blocked since Armkro started";
        page.Row("Filter lists", listStatus, () =>
        {
            Toast("Updating filter lists…");
            _services.StartFilterUpdates(force: true, done: () => RunOnUiThread(() =>
                Toast($"Filter lists updated: {_services.Filters.Engine.NetworkRuleCount:N0} rules")));
        }, actionLabel: "Update now");

        page.Section("History and tabs");
        page.Toggle("Save history", "Pages you visit are kept on this phone only.", general.RecordHistory, on => { general.RecordHistory = on; _services.SaveSettings(); });
        page.Toggle("Reopen tabs from last time", null, general.StartupBehavior == StartupBehavior.RestoreSession, on =>
        {
            general.StartupBehavior = on ? StartupBehavior.RestoreSession : StartupBehavior.OpenNewTab;
            _services.SaveSettings();
        });
        page.Row("Clear browsing data…", "History, cookies and site data, cached files", () =>
        {
            dialog?.Dismiss();
            ShowClearData();
        });

        page.Section("About");
        var webView = Build.VERSION.SdkInt >= BuildVersionCodes.O ? WebView.CurrentWebViewPackage?.VersionName : null;
        page.Row("Armkro " + BuildInfo.Version + " for Android",
            "Test release, installed outside Google Play. Signed with Armkro's own key."
            + (webView is null ? string.Empty : "\nWeb engine: Android System WebView " + webView), null);

        dialog = Dialog().SetTitle("Settings")!
            .SetView(page.View)!
            .SetPositiveButton("Done", (_, _) => ReloadAfterSettings())!
            .ShowThemed(_style);
    }

    private void ReloadAfterSettings() => UpdateToolbar();

    private void ShowThemePicker()
    {
        var themes = ThemePresets.All.Concat(_services.Settings.Appearance.CustomThemes).ToList();
        var page = new SettingsPage(this, _style);
        AlertDialog? dialog = null;
        foreach (var theme in themes)
        {
            page.ThemeRow(theme, theme.Id == _services.Theme.Id, () =>
            {
                _services.Settings.Appearance.ThemeId = theme.Id;
                _services.SaveSettings();
                dialog?.Dismiss();
                ApplyTheme();
                ShowSettings();
            });
        }

        dialog = Dialog().SetTitle("Theme")!
            .SetView(page.View)!
            .SetNegativeButton("Close", (_, _) => { })!
            .ShowThemed(_style);
    }

    private void ShowSearchEnginePicker()
    {
        var engines = SearchEngines.All(_services.Settings.Search).ToList();
        var current = engines.FindIndex(e => e.Id == _services.SearchEngine.Id);
        Dialog().SetTitle("Search engine")!
            .SetSingleChoiceItems(engines.Select(e => e.Name).ToArray(), current, (sender, e) =>
            {
                _services.Settings.Search.EngineId = engines[e.Which].Id;
                _services.SaveSettings();
                (sender as IDialogInterface)?.Dismiss();
                foreach (var tab in _tabs.Where(t => t.IsNewTabPage))
                {
                    ShowNewTabPage(tab);
                }

                ShowSettings();
            })!
            .SetNegativeButton("Cancel", (_, _) => { })!
            .ShowThemed(_style);
    }

    private void ShowClearData()
    {
        var labels = new[] { "Browsing history", "Cookies and site data (signs you out of sites)", "Cached images and files" };
        var chosen = new[] { true, true, true };
        Dialog().SetTitle("Clear browsing data")!
            .SetMultiChoiceItems(labels, chosen, (_, e) => chosen[e.Which] = e.IsChecked)!
            .SetPositiveButton("Clear", (_, _) =>
            {
                if (chosen[0])
                {
                    _services.Enqueue(() => _services.Db.History.Clear());
                }

                if (chosen[1])
                {
                    CookieManager.Instance?.RemoveAllCookies(null);
                    CookieManager.Instance?.Flush();
                    WebStorage.Instance?.DeleteAllData();
                }

                if (chosen[2])
                {
                    _active?.View.ClearCache(true);
                }

                Toast("Browsing data cleared");
            })!
            .SetNegativeButton("Cancel", (_, _) => { })!
            .ShowThemed(_style);
    }
}

internal static class DialogExtensions
{
    /// <summary>Shows a dialog in the colours of the current Armkro theme.</summary>
    public static AlertDialog ShowThemed(this AlertDialog.Builder builder, ThemeStyle style)
    {
        var dialog = builder.Create()!;
        dialog.Show();
        dialog.Window?.SetBackgroundDrawable(style.Rounded(style.Surface, style.Dp(18), style.Glow ? ThemeStyle.WithAlpha(style.Accent, 0.6) : null));
        foreach (var which in new[] { DialogButtonType.Positive, DialogButtonType.Negative, DialogButtonType.Neutral })
        {
            dialog.GetButton((int)which)?.SetTextColor(style.Accent);
        }

        return dialog;
    }
}
