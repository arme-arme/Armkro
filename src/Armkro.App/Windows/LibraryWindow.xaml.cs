using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Armkro.App.Browser;
using Armkro.App.Infrastructure;
using Armkro.App.Services;
using Armkro.Core.Data;
using Armkro.Core.Logging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Armkro.App.Windows;

/// <summary>Bookmark manager, history and downloads.</summary>
public partial class LibraryWindow : Window
{
    private readonly MainWindow _owner;
    private readonly ProfileContext _context;
    private long _currentFolder;

    public LibraryWindow(MainWindow owner)
    {
        _owner = owner;
        _context = owner.Context;
        InitializeComponent();
        _currentFolder = _context.Db.Bookmarks.BarFolderId;
        DownloadList.ItemsSource = owner.Downloads.Items;
        _context.Db.Bookmarks.Changed += OnBookmarksChanged;
        _context.Db.History.Changed += OnHistoryChanged;
        Closed += (_, _) =>
        {
            _context.Db.Bookmarks.Changed -= OnBookmarksChanged;
            _context.Db.History.Changed -= OnHistoryChanged;
        };
        if (owner.IsPrivate)
        {
            Title = "Library - Armkro (private window: history is not recorded)";
        }

        RefreshFolders();
        RefreshHistory();
    }

    public void ShowSection(string? section)
    {
        Tabs.SelectedItem = section switch
        {
            "history" => HistoryTab,
            "downloads" => DownloadsTab,
            _ => BookmarksTab,
        };
    }

    private void OnBookmarksChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        RefreshFolders();
        RefreshBookmarks();
    });

    private void OnHistoryChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(RefreshHistory);

    // ------------------------------------------------------------------ bookmarks

    private void RefreshFolders()
    {
        var all = _context.Db.Bookmarks.GetAll();
        FolderTree.Items.Clear();
        TreeViewItem? selected = null;
        TreeViewItem Build(Bookmark folder)
        {
            var item = new TreeViewItem { Header = folder.Title, Tag = folder.Id, IsExpanded = true };
            foreach (var child in all.Where(b => b.IsFolder && b.ParentId == folder.Id).OrderBy(b => b.Position))
            {
                item.Items.Add(Build(child));
            }

            if (folder.Id == _currentFolder)
            {
                selected = item;
            }

            return item;
        }

        foreach (var root in all.Where(b => b.ParentId == null).OrderBy(b => b.Position))
        {
            FolderTree.Items.Add(Build(root));
        }

        if (selected != null)
        {
            selected.IsSelected = true;
        }
        else
        {
            _currentFolder = _context.Db.Bookmarks.BarFolderId;
        }

        RefreshBookmarks();
    }

    private void RefreshBookmarks()
    {
        var repo = _context.Db.Bookmarks;
        var query = BookmarkSearch.Text.Trim();
        IEnumerable<Bookmark> items = query.Length > 0 ? repo.Search(query) : repo.GetChildren(_currentFolder);
        BookmarkList.ItemsSource = items
            .Select(b => new LinkItem(b.IsFolder ? Glyphs.Folder : Glyphs.StarFilled, b.Title, b.IsFolder ? "Folder" : b.Url ?? string.Empty, b.Url, b))
            .ToList();
    }

    private void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (FolderTree.SelectedItem is TreeViewItem { Tag: long id })
        {
            _currentFolder = id;
            BookmarkSearch.Text = string.Empty;
            RefreshBookmarks();
        }
    }

    private void BookmarkSearch_TextChanged(object sender, TextChangedEventArgs e) => RefreshBookmarks();

    private Bookmark? SelectedBookmark => (BookmarkList.SelectedItem as LinkItem)?.Tag as Bookmark;

    private void AddBookmark_Click(object sender, RoutedEventArgs e)
    {
        var url = Dialogs.Prompt(this, "Add bookmark", "Address:", _owner.ActiveTab?.Url ?? "https://", "Next");
        if (url is null)
        {
            return;
        }

        var interpreted = Core.Navigation.Omnibox.Interpret(url);
        if (interpreted.Kind != Core.Navigation.OmniboxKind.Url)
        {
            Dialogs.Error(this, "Invalid address", "Please enter a web address such as https://example.com.");
            return;
        }

        var name = Dialogs.Prompt(this, "Add bookmark", "Name:", Core.Navigation.DomainUtils.GetHost(interpreted.Value) ?? interpreted.Value, "Add");
        if (name != null)
        {
            _context.Db.Bookmarks.Add(_currentFolder, name, interpreted.Value);
        }
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var name = Dialogs.Prompt(this, "New folder", "Folder name:", "New folder", "Create");
        if (!string.IsNullOrWhiteSpace(name))
        {
            _context.Db.Bookmarks.AddFolder(_currentFolder, name);
        }
    }

    private void EditBookmark_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedBookmark is { Special: null } bookmark)
        {
            BookmarkEditorWindow.Edit(this, _context.Db.Bookmarks, bookmark, _owner.AllFolders());
        }
    }

    private void DeleteBookmark_Click(object sender, RoutedEventArgs e) => DeleteSelectedBookmarks();

    private void DeleteSelectedBookmarks()
    {
        var selected = BookmarkList.SelectedItems.OfType<LinkItem>().Select(i => i.Tag).OfType<Bookmark>().Where(b => b.Special is null).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        var folders = selected.Count(b => b.IsFolder);
        if (folders > 0 && !Dialogs.Confirm(this, "Delete folders?", $"{folders} folder(s) and everything inside will be deleted.", "Delete", danger: true))
        {
            return;
        }

        foreach (var bookmark in selected)
        {
            _context.Db.Bookmarks.Delete(bookmark.Id);
        }
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveSelected(-1);

    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveSelected(1);

    private void MoveSelected(int delta)
    {
        if (SelectedBookmark is not { ParentId: long parent } bookmark || BookmarkSearch.Text.Length > 0)
        {
            return;
        }

        var siblings = _context.Db.Bookmarks.GetChildren(parent).ToList();
        var index = siblings.FindIndex(b => b.Id == bookmark.Id);
        var target = Math.Clamp(index + delta, 0, siblings.Count - 1);
        if (target != index)
        {
            _context.Db.Bookmarks.Move(bookmark.Id, parent, target);
            Dispatcher.BeginInvoke(() => BookmarkList.SelectedIndex = target);
        }
    }

    private void ImportBookmarks_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import bookmarks (HTML file exported from Chrome, Edge or Firefox)",
            Filter = "Bookmark files (*.html;*.htm)|*.html;*.htm|All files|*.*",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var html = File.ReadAllText(dialog.FileName);
            var count = BookmarkHtml.Import(_context.Db.Bookmarks, html, $"Imported {DateTime.Now:d}");
            Dialogs.Info(this, "Import complete", $"{count} bookmark(s) imported.");
        }
        catch (Exception ex)
        {
            Log.Warn("Bookmark import failed.", ex);
            Dialogs.Error(this, "Import failed", ex.Message);
        }
    }

    private void ExportBookmarks_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export bookmarks",
            FileName = $"armkro-bookmarks-{DateTime.Now:yyyy-MM-dd}.html",
            Filter = "Bookmark file (*.html)|*.html",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            File.WriteAllText(dialog.FileName, BookmarkHtml.Export(_context.Db.Bookmarks));
            Dialogs.Info(this, "Export complete", "Bookmarks saved to " + dialog.FileName);
        }
        catch (Exception ex)
        {
            Dialogs.Error(this, "Export failed", ex.Message);
        }
    }

    private void BookmarkList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => OpenSelectedBookmark();

    private void BookmarkList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenSelectedBookmark();
        }
        else if (e.Key == Key.Delete)
        {
            DeleteSelectedBookmarks();
        }
    }

    private void OpenSelectedBookmark()
    {
        if (SelectedBookmark is { IsFolder: true } folder)
        {
            _currentFolder = folder.Id;
            BookmarkSearch.Text = string.Empty;
            RefreshFolders();
        }
        else if (SelectedBookmark?.Url is { } url)
        {
            _owner.CreateTab(url, activate: true);
            _owner.Activate();
        }
    }

    // ------------------------------------------------------------------ history

    private void RefreshHistory()
    {
        var query = HistorySearch.Text.Trim();
        var entries = _context.Db.History.Search(query.Length == 0 ? null : query, 2000);
        HistoryList.ItemsSource = entries
            .Select(h => new LinkItem(Glyphs.History, string.IsNullOrWhiteSpace(h.Title) ? h.Url : h.Title, $"{FormatDay(h.VisitTime)} {h.VisitTime:t} · {h.Url}", h.Url, h))
            .ToList();
        HistoryCount.Text = entries.Count >= 2000 ? "Showing the latest 2000 visits" : $"{entries.Count} visit(s)";
    }

    private static string FormatDay(DateTime time)
    {
        var day = time.Date;
        if (day == DateTime.Today)
        {
            return "Today";
        }

        return day == DateTime.Today.AddDays(-1) ? "Yesterday" : day.ToString("ddd d MMM yyyy");
    }

    private void HistorySearch_TextChanged(object sender, TextChangedEventArgs e) => RefreshHistory();

    private void DeleteHistory_Click(object sender, RoutedEventArgs e) => DeleteSelectedHistory();

    private void DeleteSelectedHistory()
    {
        var ids = HistoryList.SelectedItems.OfType<LinkItem>().Select(i => i.Tag).OfType<HistoryEntry>().Select(h => h.VisitId).ToList();
        if (ids.Count > 0)
        {
            _context.Db.History.DeleteVisits(ids);
        }
    }

    private void HistoryList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (HistoryList.SelectedItem is LinkItem { Url: { } url })
        {
            _owner.CreateTab(url, activate: true);
            _owner.Activate();
        }
    }

    private void HistoryList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete)
        {
            DeleteSelectedHistory();
        }
    }

    private void ClearData_Click(object sender, RoutedEventArgs e) => ShowClearDataDialog();

    public void ShowClearDataDialog()
    {
        Dispatcher.BeginInvoke(async () => await ClearBrowsingDataDialog.ShowAsync(this, _owner));
    }

    // ------------------------------------------------------------------ downloads

    private void DownloadAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DownloadItem item, Tag: string action })
        {
            return;
        }

        var service = _owner.Downloads;
        switch (action)
        {
            case "pause":
                service.Pause(item);
                break;
            case "resume":
                service.Resume(item);
                break;
            case "cancel":
                service.Cancel(item);
                break;
            case "open":
                service.Open(item, this);
                break;
            case "review":
                DownloadService.Review(item);
                break;
            case "folder":
                DownloadService.ShowInFolder(item);
                break;
            case "remove":
                service.Remove(item);
                break;
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = _context.Settings.Downloads.Folder is { Length: > 0 } f && Directory.Exists(f) ? f : Core.AppPaths.DefaultDownloadsFolder;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
    }

    private void ClearDownloads_Click(object sender, RoutedEventArgs e) => _owner.Downloads.ClearFinished();
}

/// <summary>"Clear browsing data" with a time range and data types.</summary>
public static class ClearBrowsingDataDialog
{
    public static async Task ShowAsync(Window owner, MainWindow browser)
    {
        var window = new Window
        {
            Title = "Clear browsing data",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Style = (Style)Application.Current.FindResource("ThemedWindow"),
        };
        Dialogs.PrepareSecondaryWindow(window, owner);
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "Clear browsing data", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(new TextBlock { Text = $"Profile: {browser.Context.Info.Name}", Style = (Style)Application.Current.FindResource("Muted"), Margin = new Thickness(0, 0, 0, 12) });
        var range = new ComboBox { ItemsSource = new[] { "Last hour", "Last 24 hours", "Last 7 days", "Last 4 weeks", "All time" }, SelectedIndex = 1, Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(range);
        var history = new CheckBox { Content = "Browsing history", IsChecked = true };
        var downloads = new CheckBox { Content = "Download history (files are kept)", IsChecked = false };
        var cookies = new CheckBox { Content = "Cookies and other site data (signs you out of most sites)", IsChecked = true };
        var cache = new CheckBox { Content = "Cached images and files", IsChecked = true };
        var autofill = new CheckBox { Content = "Autofill form data", IsChecked = false };
        var passwords = new CheckBox { Content = "Saved passwords", IsChecked = false };
        var permissions = new CheckBox { Content = "Site permissions", IsChecked = false };
        foreach (var box in new[] { history, downloads, cookies, cache, autofill, passwords, permissions })
        {
            panel.Children.Add(box);
        }

        var status = new TextBlock { Style = (Style)Application.Current.FindResource("Muted"), Margin = new Thickness(0, 10, 0, 0) };
        panel.Children.Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var clear = new Button { Content = "Clear data", Style = (Style)Application.Current.FindResource("DangerButton") };
        buttons.Children.Add(cancel);
        buttons.Children.Add(clear);
        panel.Children.Add(buttons);
        window.Content = panel;

        clear.Click += async (_, _) =>
        {
            clear.IsEnabled = false;
            status.Text = "Clearing…";
            var since = range.SelectedIndex switch
            {
                0 => DateTime.Now.AddHours(-1),
                1 => DateTime.Now.AddDays(-1),
                2 => DateTime.Now.AddDays(-7),
                3 => DateTime.Now.AddDays(-28),
                _ => DateTime.MinValue,
            };
            var db = browser.Context.Db;
            var done = new List<string>();
            try
            {
                await Task.Run(App.Services.Updates.Files.DeleteDataBackups); // the copy made before an update has the same data
                if (history.IsChecked == true)
                {
                    db.History.DeleteRange(since == DateTime.MinValue ? null : since, null);
                    done.Add("history");
                }

                if (downloads.IsChecked == true)
                {
                    browser.Downloads.ClearFinished();
                    done.Add("download list");
                }

                if (permissions.IsChecked == true)
                {
                    db.Permissions.ClearAll();
                    if (browser.Tabs.Select(t => t.WebView.LiveCore()).FirstOrDefault(c => c != null) is { } permissionCore)
                    {
                        await EnginePermissions.ResetAllAsync(permissionCore.Profile);
                    }

                    done.Add("site permissions");
                }

                var kinds = (CoreWebView2BrowsingDataKinds)0;
                if (cookies.IsChecked == true)
                {
                    kinds |= CoreWebView2BrowsingDataKinds.AllSite;
                }

                if (cache.IsChecked == true)
                {
                    kinds |= CoreWebView2BrowsingDataKinds.DiskCache;
                }

                if (autofill.IsChecked == true)
                {
                    kinds |= CoreWebView2BrowsingDataKinds.GeneralAutofill;
                }

                if (passwords.IsChecked == true)
                {
                    kinds |= CoreWebView2BrowsingDataKinds.PasswordAutosave;
                }

                if (history.IsChecked == true)
                {
                    kinds |= CoreWebView2BrowsingDataKinds.BrowsingHistory;
                }

                if (kinds != 0)
                {
                    var core = browser.Tabs.Select(t => t.WebView.LiveCore()).FirstOrDefault(c => c != null);
                    if (core is null)
                    {
                        status.Text = "Open a web page in this window first, then try again (the browser engine is needed to clear site data).";
                        clear.IsEnabled = true;
                        return;
                    }

                    if (since == DateTime.MinValue)
                    {
                        await core.Profile.ClearBrowsingDataAsync(kinds);
                    }
                    else
                    {
                        await core.Profile.ClearBrowsingDataAsync(kinds, since, DateTime.Now);
                    }

                    done.Add("site data");
                }

                db.SecurityEvents.Add(SecurityEventKinds.BrowsingDataCleared, SecuritySeverity.Info, null, $"{range.SelectedItem}: {string.Join(", ", done)}");
                window.DialogResult = true;
            }
            catch (Exception ex)
            {
                Log.Warn("Clearing browsing data failed.", ex);
                status.Text = "Something could not be cleared: " + ex.Message;
                clear.IsEnabled = true;
            }
        };

        window.ShowDialog();
        await Task.CompletedTask;
    }
}
