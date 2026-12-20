using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Armchro.App.Browser;
using Armchro.App.Infrastructure;
using Armchro.App.Services;
using Armchro.Core.Data;
using Armchro.Core.Profiles;
using Armchro.Core.Settings;

namespace Armchro.App.Windows;

public sealed record LinkItem(string Glyph, string Title, string Detail, string? Url, object? Tag = null)
{
    /// <summary>What screen readers announce for the row (not the record's field list).</summary>
    public override string ToString() => string.IsNullOrEmpty(Detail) ? Title : Title + ", " + Detail;
}

public partial class MainWindow
{
    private Point _dragStart;
    private BrowserTab? _dragTab;

    // ------------------------------------------------------------------ tab strip

    private void NewTab_Click(object sender, RoutedEventArgs e) => NewTab();

    private void Tab_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: BrowserTab tab } element)
        {
            if (e.OriginalSource is DependencyObject d && FindParent<ButtonBase>(d, element) != null)
            {
                return; // close / mute button
            }

            ActivateTab(tab);
            _dragStart = e.GetPosition(this);
            _dragTab = tab;
            e.Handled = true;
        }
    }

    private void Tab_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragTab is null || e.LeftButton != MouseButtonState.Pressed || sender is not FrameworkElement element)
        {
            return;
        }

        var position = e.GetPosition(this);
        if (Math.Abs(position.X - _dragStart.X) > 8 || Math.Abs(position.Y - _dragStart.Y) > 8)
        {
            var tab = _dragTab;
            _dragTab = null;
            DragDrop.DoDragDrop(element, new DataObject(typeof(BrowserTab), tab), DragDropEffects.Move);
        }
    }

    private void Tab_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(BrowserTab)) || e.Data.GetDataPresent(typeof(TabGroup)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void Tab_Drop(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: BrowserTab target })
        {
            return;
        }

        if (e.Data.GetData(typeof(BrowserTab)) is BrowserTab dragged)
        {
            DropTabOn(dragged, target);
        }
        else if (e.Data.GetData(typeof(TabGroup)) is TabGroup group && Groups.Contains(group))
        {
            MoveGroup(group, target);
        }

        e.Handled = true;
    }

    private void Tab_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragTab = null;
        if (e.ChangedButton == MouseButton.Middle && sender is FrameworkElement { Tag: BrowserTab tab })
        {
            RequestCloseTab(tab);
            e.Handled = true;
        }
    }

    private void TabClose_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BrowserTab tab })
        {
            RequestCloseTab(tab);
        }

        e.Handled = true;
    }

    private void TabAudio_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BrowserTab tab })
        {
            ToggleMute(tab);
        }

        e.Handled = true;
    }

    private static void ToggleMute(BrowserTab tab)
    {
        tab.IsMuted = !tab.IsMuted;
        if (tab.WebView.LiveCore() is { } core)
        {
            core.IsMuted = tab.IsMuted;
        }
    }

    private void Tab_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: BrowserTab tab } element)
        {
            return;
        }

        var menu = new ContextMenu { PlacementTarget = element };
        void Add(string header, string gesture, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        Add("New tab to the right", string.Empty, () => CreateTab(NewTabTarget(), activate: true, index: Tabs.IndexOf(tab) + 1, group: tab.Group));
        Add("Reload", "F5", () =>
        {
            ActivateTab(tab);
            Reload(false);
        });
        Add("Duplicate", string.Empty, () => CreateTab(tab.Url.Length > 0 ? tab.Url : tab.PendingUrl, activate: true, opener: tab));
        Add(tab.IsPinned ? "Unpin" : "Pin", string.Empty, () =>
        {
            RemoveFromGroup(tab);
            tab.IsPinned = !tab.IsPinned;
            var pinnedCount = Tabs.Count(t => t.IsPinned && t != tab);
            Tabs.Move(Tabs.IndexOf(tab), tab.IsPinned ? pinnedCount : Math.Max(pinnedCount, Tabs.Count - 1));
            RecalculateTabWidth();
        });
        Add(tab.IsMuted ? "Unmute site" : "Mute tab", string.Empty, () => ToggleMute(tab));
        menu.Items.Add(new Separator());
        AddGroupItems(menu, tab);
        Add("Put to sleep", string.Empty, () => _ = SleepTabAsync(tab), !tab.IsActive && tab.Lifecycle == TabLifecycle.Live);
        Add("Unload (free memory)", string.Empty, () => _ = RequestUnloadTabAsync(tab), !tab.IsActive && tab.WebView != null);
        menu.Items.Add(new Separator());
        Add("Close", "Ctrl+W", () => RequestCloseTab(tab));
        Add("Close other tabs", string.Empty, () => RequestCloseTabs(Tabs.Where(t => t != tab && !t.IsPinned).ToList()), Tabs.Count > 1);
        Add("Close tabs to the right", string.Empty, () => RequestCloseTabs(Tabs.Skip(Tabs.IndexOf(tab) + 1).Where(t => !t.IsPinned).ToList()),
            Tabs.IndexOf(tab) < Tabs.Count - 1);
        Add("Reopen closed tab", "Ctrl+Shift+T", ReopenClosedTab, Context.Session.RecentlyClosed.Count > 0);
        menu.Items.Add(new Separator());
        Add(Settings.Appearance.TabPosition == TabPosition.Top ? "Show tabs vertically" : "Show tabs on top", "Ctrl+Shift+,", ToggleVerticalTabs);
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static T? FindParent<T>(DependencyObject child, DependencyObject stopAt)
        where T : DependencyObject
    {
        var current = child;
        while (current != null && current != stopAt)
        {
            if (current is T match)
            {
                return match;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    // ------------------------------------------------------------------ keyboard shortcuts

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = NativeMethods.CurrentModifiers();
        var ctrl = (mods & ModifierKeys.Control) != 0;
        var shift = (mods & ModifierKeys.Shift) != 0;
        var alt = (mods & ModifierKeys.Alt) != 0;
        var handled = true;

        if (ctrl && !alt)
        {
            switch (key)
            {
                case Key.T when shift:
                    ReopenClosedTab();
                    break;
                case Key.T:
                    NewTab();
                    break;
                case Key.N when shift:
                    App.Services.OpenWindow(Context, true);
                    break;
                case Key.N:
                    App.Services.OpenWindow(Context, IsPrivate);
                    break;
                case Key.W when shift:
                    Close();
                    break;
                case Key.W:
                case Key.F4:
                    if (_activeTab != null)
                    {
                        RequestCloseTab(_activeTab);
                    }

                    break;
                case Key.Tab:
                    CycleTab(shift ? -1 : 1);
                    break;
                case Key.PageDown when shift:
                    MoveActiveTab(1);
                    break;
                case Key.PageUp when shift:
                    MoveActiveTab(-1);
                    break;
                case Key.PageDown:
                    CycleTab(1);
                    break;
                case Key.PageUp:
                    CycleTab(-1);
                    break;
                case >= Key.D1 and <= Key.D8 when !shift:
                    SelectTabByNumber(key - Key.D1);
                    break;
                case >= Key.NumPad1 and <= Key.NumPad8:
                    SelectTabByNumber(key - Key.NumPad1);
                    break;
                case Key.D9 when !shift:
                case Key.NumPad9:
                    if (Tabs.Count > 0)
                    {
                        ActivateTab(Tabs[^1]);
                    }

                    break;
                case Key.L:
                    FocusAddressBar();
                    break;
                case Key.R when shift:
                    Reload(hard: true);
                    break;
                case Key.R:
                    Reload(hard: false);
                    break;
                case Key.F5:
                    Reload(hard: true);
                    break;
                case Key.D when !shift:
                    ShowBookmarkPopup(addIfMissing: true);
                    break;
                case Key.B when shift:
                    Settings.Appearance.ShowBookmarksBar = !Settings.Appearance.ShowBookmarksBar;
                    Context.SaveSettings();
                    break;
                case Key.O when shift:
                    OpenLibrary("bookmarks");
                    break;
                case Key.H when !shift:
                    OpenLibrary("history");
                    break;
                case Key.J when !shift:
                    OpenLibrary("downloads");
                    break;
                case Key.Delete when shift:
                    OpenLibrary("history", clearData: true);
                    break;
                case Key.F when !shift:
                    OpenFindBar();
                    break;
                case Key.P when !shift:
                    _activeTab?.WebView.LiveCore()?.ShowPrintUI(Microsoft.Web.WebView2.Core.CoreWebView2PrintDialogKind.Browser);
                    break;
                case Key.S when shift:
                    ToggleSidebar();
                    break;
                case Key.OemComma when shift:
                    ToggleVerticalTabs();
                    break;
                case Key.I when shift:
                    _activeTab?.WebView.LiveCore()?.OpenDevToolsWindow();
                    break;
                case Key.OemPlus:
                case Key.Add:
                    Zoom(1);
                    break;
                case Key.OemMinus:
                case Key.Subtract:
                    Zoom(-1);
                    break;
                case Key.D0 when !shift:
                case Key.NumPad0:
                    Zoom(0);
                    break;
                default:
                    handled = false;
                    break;
            }
        }
        else if (alt && !ctrl)
        {
            switch (key)
            {
                case Key.Left:
                    GoBack();
                    break;
                case Key.Right:
                    GoForward();
                    break;
                case Key.Home:
                    NavigateActive(Settings.General.HomepageUrl);
                    break;
                case Key.D:
                    FocusAddressBar();
                    break;
                case Key.F:
                case Key.E:
                    OpenMainMenu();
                    break;
                default:
                    handled = false;
                    break;
            }
        }
        else if (!ctrl && !alt)
        {
            switch (key)
            {
                case Key.F5 when shift:
                    Reload(hard: true);
                    break;
                case Key.F5:
                    Reload(hard: false);
                    break;
                case Key.F6:
                    FocusAddressBar();
                    break;
                case Key.F11:
                    ToggleFullscreen();
                    break;
                case Key.F12:
                    _activeTab?.WebView.LiveCore()?.OpenDevToolsWindow();
                    break;
                case Key.F3 when shift:
                    FindPrevious();
                    break;
                case Key.F3:
                    if (FindBar.Visibility == Visibility.Visible)
                    {
                        FindNext();
                    }
                    else
                    {
                        OpenFindBar();
                    }

                    break;
                case Key.BrowserBack:
                    GoBack();
                    break;
                case Key.BrowserForward:
                    GoForward();
                    break;
                case Key.BrowserRefresh:
                    Reload(false);
                    break;
                case Key.BrowserHome:
                    NavigateActive(Settings.General.HomepageUrl);
                    break;
                case Key.Escape when _fullscreen != null && !AddressBar.IsKeyboardFocused:
                    SetFullscreen(false, false);
                    break;
                case Key.Escape when FindBar.Visibility == Visibility.Visible && !AddressBar.IsKeyboardFocused:
                    CloseFindBar();
                    break;
                case Key.Escape when _activeTab?.IsLoading == true && !AddressBar.IsKeyboardFocused:
                    _activeTab.WebView.LiveCore()?.Stop();
                    break;
                default:
                    handled = false;
                    break;
            }
        }
        else
        {
            handled = false;
        }

        if (handled)
        {
            e.Handled = true;
        }
    }

    private void CycleTab(int delta)
    {
        if (Tabs.Count < 2 || _activeTab is null)
        {
            return;
        }

        var visible = Tabs.Where(t => !IsHidden(t)).ToList(); // tabs of folded groups are skipped
        var index = (visible.IndexOf(_activeTab) + delta + visible.Count) % visible.Count;
        ActivateTab(visible[index]);
    }

    private void SelectTabByNumber(int index)
    {
        if (index < Tabs.Count)
        {
            ActivateTab(Tabs[index]);
        }
    }

    // ------------------------------------------------------------------ main menu

    private void Menu_Click(object sender, RoutedEventArgs e) => OpenMainMenu();

    private void OpenMainMenu()
    {
        var menu = new ContextMenu { PlacementTarget = MenuButton, Placement = PlacementMode.Bottom, HorizontalOffset = -230 };
        MenuItem Item(string header, string glyph, string gesture, Action action, bool enabled = true)
        {
            var item = new MenuItem
            {
                Header = header,
                InputGestureText = gesture,
                IsEnabled = enabled,
                Icon = new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph"), FontSize = 14 },
            };
            item.Click += (_, _) => action();
            return item;
        }

        var core = _activeTab?.WebView.LiveCore();
        menu.Items.Add(Item("New tab", Glyphs.Add, "Ctrl+T", () => NewTab()));
        menu.Items.Add(Item("New window", Glyphs.NewWindow, "Ctrl+N", () => App.Services.OpenWindow(Context, IsPrivate)));
        menu.Items.Add(Item("New private window", Glyphs.Private, "Ctrl+Shift+N", () => App.Services.OpenWindow(Context, true)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("History", Glyphs.History, "Ctrl+H", () => OpenLibrary("history")));
        menu.Items.Add(Item("Downloads", Glyphs.Download, "Ctrl+J", () => OpenLibrary("downloads")));
        menu.Items.Add(Item("Bookmarks", Glyphs.Bookmarks, "Ctrl+Shift+O", () => OpenLibrary("bookmarks")));
        var recent = new MenuItem
        {
            Header = "Recently closed",
            Icon = new TextBlock { Text = Glyphs.Refresh, Style = (Style)FindResource("Glyph"), FontSize = 14 },
            IsEnabled = Context.Session.RecentlyClosed.Count > 0,
        };
        foreach (var closed in Context.Session.RecentlyClosed.Take(10).ToList())
        {
            var entry = new MenuItem { Header = string.IsNullOrWhiteSpace(closed.Title) ? closed.Url : closed.Title };
            entry.Click += (_, _) =>
            {
                Context.Session.RecentlyClosed.Remove(closed);
                CreateTab(closed.Url, activate: true);
            };
            recent.Items.Add(entry);
        }

        menu.Items.Add(recent);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Settings.Appearance.TabPosition == TabPosition.Top ? "Vertical tabs" : "Tabs on top", Glyphs.Sidebar, "Ctrl+Shift+,", ToggleVerticalTabs));
        menu.Items.Add(Item($"Zoom in ({_activeTab?.ZoomText ?? "100%"})", Glyphs.ZoomIn, "Ctrl++", () => Zoom(1), core != null));
        menu.Items.Add(Item("Zoom out", Glyphs.ZoomOut, "Ctrl+-", () => Zoom(-1), core != null));
        menu.Items.Add(Item(IsFullscreen ? "Exit full screen" : "Full screen", Glyphs.FullScreen, "F11", ToggleFullscreen));
        menu.Items.Add(Item("Find on page", Glyphs.Search, "Ctrl+F", OpenFindBar, core != null));
        menu.Items.Add(Item("Print", Glyphs.Print, "Ctrl+P", () => core?.ShowPrintUI(Microsoft.Web.WebView2.Core.CoreWebView2PrintDialogKind.Browser), core != null));
        menu.Items.Add(Item("Save page as", Glyphs.Save, string.Empty, () => _ = core?.ShowSaveAsUIAsync(), core != null));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Privacy dashboard", Glyphs.Shield, string.Empty, OpenPrivacyDashboard));
        menu.Items.Add(Item("Security center", Glyphs.Lock, string.Empty, () => OpenSecurityCenter()));
        menu.Items.Add(Item("Performance manager", Glyphs.Speed, string.Empty, OpenPerformanceManager));
        menu.Items.Add(Item("Network monitor", Glyphs.Network, string.Empty, OpenNetworkMonitor));
        menu.Items.Add(Item("Developer tools", Glyphs.Code, "F12", () => core?.OpenDevToolsWindow(), core != null));
        menu.Items.Add(Item("Engine task manager", Glyphs.Diagnostic, string.Empty, () => core?.OpenTaskManagerWindow(), core != null));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Settings", Glyphs.Settings, string.Empty, () => OpenSettings(null)));
        menu.Items.Add(Item("About Armchro", Glyphs.Info, string.Empty, () => OpenSettings("about")));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Close window", Glyphs.ChromeClose, "Ctrl+Shift+W", Close));
        menu.Items.Add(Item("Exit Armchro", Glyphs.Exit, string.Empty, ExitApplication));
        menu.Placement = PlacementMode.Custom;
        menu.HorizontalOffset = 0;
        menu.CustomPopupPlacementCallback = (popupSize, targetSize, _) =>
            [new CustomPopupPlacement(new Point(targetSize.Width - popupSize.Width, targetSize.Height + 4), PopupPrimaryAxis.Horizontal)];
        ShowMenu(menu);
    }

    /// <summary>
    /// Opens a context menu after the current input event has finished. Opening it synchronously from a
    /// click can make it close again immediately while focus is still moving away from the web view.
    /// </summary>
    private void ShowMenu(ContextMenu menu)
        => Dispatcher.BeginInvoke(() =>
        {
            menu.IsOpen = true;
            menu.Focus();
        }, System.Windows.Threading.DispatcherPriority.Input);

    private async void ExitApplication()
    {
        if (!await ConfirmExitAsync())
        {
            return; // the user kept a tab with typed text
        }

        App.Services.SaveAllSessions();
        foreach (var window in App.Services.Windows.ToList())
        {
            if (window != this)
            {
                window.ForceClose();
            }
        }

        Close();
    }

    // ------------------------------------------------------------------ bookmarks bar

    private void OnBookmarksChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            RefreshBookmarksBar();
            UpdateStar();
            if (SidebarPanel.Visibility == Visibility.Visible && SidebarBookmarksTab.IsChecked == true)
            {
                RefreshSidebar();
            }
        });
    }

    private void RefreshBookmarksBar()
    {
        var repo = Context.Db.Bookmarks;
        var items = repo.GetChildren(repo.BarFolderId);
        BookmarkBarItems.Items.Clear();
        foreach (var bookmark in items)
        {
            BookmarkBarItems.Items.Add(CreateBookmarkBarButton(bookmark));
        }

        var others = repo.GetChildren(repo.OtherFolderId);
        if (others.Count > 0)
        {
            var other = repo.Get(repo.OtherFolderId)!;
            BookmarkBarItems.Items.Add(CreateBookmarkBarButton(other));
        }

        BookmarkBarEmpty.Visibility = BookmarkBarItems.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Button CreateBookmarkBarButton(Bookmark bookmark)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new TextBlock
        {
            Text = bookmark.IsFolder ? Glyphs.Folder : Glyphs.Globe,
            Style = (Style)FindResource("Glyph"),
            FontSize = 12,
            Margin = new Thickness(0, 0, 6, 0),
            Foreground = Dialogs.Brush(this, bookmark.IsFolder ? "WarningBrush" : "TextMutedBrush"),
        });
        content.Children.Add(new TextBlock { Text = bookmark.Title, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis });
        var button = new Button
        {
            Content = content,
            Style = (Style)FindResource("RowButton"),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 2, 2, 0),
            ToolTip = bookmark.IsFolder ? bookmark.Title : $"{bookmark.Title}\n{bookmark.Url}",
            Tag = bookmark,
        };
        AutomationProperties.SetName(button, bookmark.IsFolder ? "Folder: " + bookmark.Title : bookmark.Title);
        button.Click += (_, _) =>
        {
            if (bookmark.IsFolder)
            {
                var menu = BuildFolderMenu(bookmark.Id);
                menu.PlacementTarget = button;
                menu.Placement = PlacementMode.Bottom;
                ShowMenu(menu);
            }
            else if (bookmark.Url != null)
            {
                OpenBookmark(bookmark.Url);
            }
        };
        button.MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle && !bookmark.IsFolder && bookmark.Url != null)
            {
                CreateTab(bookmark.Url, activate: false);
                e.Handled = true;
            }
        };
        button.MouseRightButtonUp += (_, e) =>
        {
            ShowBookmarkContextMenu(bookmark, button);
            e.Handled = true;
        };
        return button;
    }

    private void OpenBookmark(string url)
    {
        if ((NativeMethods.CurrentModifiers() & ModifierKeys.Control) != 0)
        {
            CreateTab(url, activate: false);
        }
        else
        {
            NavigateActive(url);
        }
    }

    private ContextMenu BuildFolderMenu(long folderId)
    {
        var menu = new ContextMenu();
        foreach (var item in BuildFolderItems(folderId))
        {
            menu.Items.Add(item);
        }

        return menu;
    }

    private List<object> BuildFolderItems(long folderId)
    {
        var items = new List<object>();
        var children = Context.Db.Bookmarks.GetChildren(folderId);
        foreach (var child in children)
        {
            var menuItem = new MenuItem
            {
                Header = child.Title,
                Icon = new TextBlock { Text = child.IsFolder ? Glyphs.Folder : Glyphs.Globe, Style = (Style)FindResource("Glyph"), FontSize = 12 },
            };
            if (child.IsFolder)
            {
                foreach (var sub in BuildFolderItems(child.Id))
                {
                    menuItem.Items.Add(sub);
                }

                if (menuItem.Items.Count == 0)
                {
                    menuItem.Items.Add(new MenuItem { Header = "(empty)", IsEnabled = false });
                }
            }
            else if (child.Url != null)
            {
                var url = child.Url;
                menuItem.ToolTip = url;
                menuItem.Click += (_, _) => OpenBookmark(url);
            }

            items.Add(menuItem);
        }

        if (children.Count(c => !c.IsFolder) > 1)
        {
            items.Add(new Separator());
            var openAll = new MenuItem { Header = $"Open all ({children.Count(c => !c.IsFolder)})" };
            openAll.Click += (_, _) =>
            {
                foreach (var child in children.Where(c => !c.IsFolder && c.Url != null))
                {
                    CreateTab(child.Url, activate: false);
                }
            };
            items.Add(openAll);
        }

        if (items.Count == 0)
        {
            items.Add(new MenuItem { Header = "(empty)", IsEnabled = false });
        }

        return items;
    }

    private void ShowBookmarkContextMenu(Bookmark bookmark, FrameworkElement target)
    {
        var menu = new ContextMenu { PlacementTarget = target };
        void Add(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        if (!bookmark.IsFolder && bookmark.Url != null)
        {
            var url = bookmark.Url;
            Add("Open in new tab", () => CreateTab(url, activate: true));
            if (!IsPrivate)
            {
                Add("Open in private window", () => App.Services.OpenWindow(Context, true, urls: [url]));
            }

            menu.Items.Add(new Separator());
        }

        if (bookmark.Special is null)
        {
            Add("Edit…", () => BookmarkEditorWindow.Edit(this, Context.Db.Bookmarks, bookmark, AllFolders()));
            Add("Delete", () => Context.Db.Bookmarks.Delete(bookmark.Id));
        }

        Add("Add folder…", () =>
        {
            var name = Dialogs.Prompt(this, "New folder", "Folder name:", "New folder", "Create");
            if (!string.IsNullOrWhiteSpace(name))
            {
                Context.Db.Bookmarks.AddFolder(bookmark.IsFolder ? bookmark.Id : bookmark.ParentId ?? Context.Db.Bookmarks.BarFolderId, name);
            }
        });
        Add("Bookmark manager", () => OpenLibrary("bookmarks"));
        ShowMenu(menu);
    }

    // ------------------------------------------------------------------ sidebar

    private void SidebarToggle_Click(object sender, RoutedEventArgs e) => ToggleSidebar();

    private void ToggleSidebar()
    {
        Settings.Appearance.SidebarVisible = !Settings.Appearance.SidebarVisible;
        Context.SaveSettings();
    }

    private void SidebarTab_Checked(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
        {
            RefreshSidebar();
        }
    }

    private void SidebarSearch_TextChanged(object sender, TextChangedEventArgs e) => RefreshSidebar();

    private void RefreshSidebar()
    {
        if (SidebarList is null)
        {
            return;
        }

        var filter = SidebarSearch.Text.Trim();
        if (SidebarDownloadsTab.IsChecked == true)
        {
            SidebarList.ItemTemplate = (DataTemplate)FindResource("DownloadTemplate");
            SidebarList.ItemsSource = filter.Length == 0
                ? Downloads.Items
                : Downloads.Items.Where(d => d.FileName.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            return;
        }

        SidebarList.ItemTemplate = LinkTemplate();
        if (SidebarHistoryTab.IsChecked == true)
        {
            SidebarList.ItemsSource = IsPrivate && !Settings.General.RecordHistory
                ? new List<LinkItem>()
                : Context.Db.History.Search(filter.Length == 0 ? null : filter, 300)
                    .Select(h => new LinkItem(Glyphs.History, string.IsNullOrWhiteSpace(h.Title) ? h.Url : h.Title, $"{h.VisitTime:g} · {h.Url}", h.Url, h))
                    .ToList();
        }
        else
        {
            var all = Context.Db.Bookmarks.GetAll();
            var byId = all.ToDictionary(b => b.Id);
            string PathOf(Bookmark b)
            {
                var parts = new List<string>();
                var current = b.ParentId is long p && byId.TryGetValue(p, out var parent) ? parent : null;
                while (current != null)
                {
                    parts.Insert(0, current.Title);
                    current = current.ParentId is long pp && byId.TryGetValue(pp, out var next) ? next : null;
                }

                return string.Join(" / ", parts);
            }

            SidebarList.ItemsSource = all.Where(b => !b.IsFolder && b.Url != null)
                .Where(b => filter.Length == 0 || b.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) || b.Url!.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .Select(b => new LinkItem(Glyphs.StarFilled, b.Title, PathOf(b), b.Url, b))
                .ToList();
        }
    }

    private DataTemplate? _linkTemplate;

    private DataTemplate LinkTemplate()
    {
        if (_linkTemplate != null)
        {
            return _linkTemplate;
        }

        const string xaml = """
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Grid>
                <Grid.ColumnDefinitions><ColumnDefinition Width="24"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                <TextBlock Text="{Binding Glyph}" FontFamily="{DynamicResource IconFont}" FontSize="12" VerticalAlignment="Top" Margin="0,3,0,0" Foreground="{DynamicResource TextMutedBrush}"/>
                <StackPanel Grid.Column="1">
                  <TextBlock Text="{Binding Title}" TextTrimming="CharacterEllipsis"/>
                  <TextBlock Text="{Binding Detail}" TextTrimming="CharacterEllipsis" Foreground="{DynamicResource TextMutedBrush}" FontSize="{DynamicResource UiFontSizeSmall}"/>
                </StackPanel>
              </Grid>
            </DataTemplate>
            """;
        _linkTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
        return _linkTemplate;
    }

    private void SidebarList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => OpenSidebarSelection();

    private void SidebarList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenSidebarSelection();
            e.Handled = true;
        }
    }

    private void OpenSidebarSelection()
    {
        switch (SidebarList.SelectedItem)
        {
            case LinkItem { Url: { } url }:
                OpenBookmark(url);
                break;
            case DownloadItem item:
                Downloads.Open(item, this);
                break;
        }
    }

    // ------------------------------------------------------------------ profiles

    public void RefreshProfileUi() => UpdateProfileButton();

    private void UpdateProfileButton()
    {
        var profile = Context.Info;
        var picture = Infrastructure.ProfileAvatar.LoadPicture(profile);
        ProfileAvatar.Background = Infrastructure.ProfileAvatar.Background(profile, picture);
        ProfileInitials.Text = picture is null ? profile.Initials : string.Empty;
        ProfileButton.ToolTip = IsPrivate ? $"{profile.Name} (private window)" : profile.Name;
    }

    private void Profile_Click(object sender, RoutedEventArgs e)
    {
        BuildProfileMenu();
        ProfilePopup.IsOpen = true;
    }

    private void BuildProfileMenu()
    {
        var panel = ProfileContent;
        panel.Children.Clear();
        var current = Context.Info;
        panel.Children.Add(ProfileRow(current, IsPrivate ? "Private window: nothing is saved" : "Current profile", null));
        panel.Children.Add(new Separator());
        foreach (var profile in App.Services.Profiles.ActiveProfiles.Where(p => p.Id != current.Id))
        {
            var target = profile;
            panel.Children.Add(ProfileRow(profile, "Switch to this profile", () =>
            {
                ProfilePopup.IsOpen = false;
                App.Services.SwitchToProfile(target);
            }));
        }

        panel.Children.Add(MenuRow(Glyphs.Private, "Open private window", () => App.Services.OpenWindow(Context, true)));
        panel.Children.Add(MenuRow(Glyphs.Add, "Add profile", () =>
        {
            var created = ProfileEditorWindow.Create(this, App.Services.Profiles);
            if (created != null)
            {
                App.Services.SwitchToProfile(created);
            }
        }));
        panel.Children.Add(MenuRow(Glyphs.Person, "Who's using Armchro?", () =>
        {
            if (ProfilePickerWindow.Choose(this) is { } chosen)
            {
                App.Services.SwitchToProfile(chosen);
            }
        }));
        panel.Children.Add(MenuRow(Glyphs.People, "Manage profiles", OpenProfileManager));
    }

    private Button ProfileRow(ProfileInfo profile, string subtitle, Action? action)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var avatar = Infrastructure.ProfileAvatar.Create(profile, 30);
        avatar.Margin = new Thickness(0, 0, 10, 0);
        grid.Children.Add(avatar);
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = profile.Name, FontWeight = FontWeights.SemiBold });
        text.Children.Add(new TextBlock { Text = subtitle, Style = (Style)FindResource("Muted") });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var button = new Button { Content = grid, Style = (Style)FindResource("RowButton"), IsEnabled = action != null || true };
        AutomationProperties.SetName(button, $"{profile.Name}, {subtitle}");
        if (action != null)
        {
            button.Click += (_, _) => action();
        }

        return button;
    }

    private Button MenuRow(string glyph, string text, Action action)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph"), Width = 30, HorizontalAlignment = HorizontalAlignment.Left });
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var button = new Button { Content = content, Style = (Style)FindResource("RowButton") };
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) =>
        {
            ProfilePopup.IsOpen = false;
            action();
        };
        return button;
    }

    // ------------------------------------------------------------------ secondary windows

    private T ShowSingleton<T>(Func<T> factory)
        where T : Window
    {
        var existing = OwnedWindows.OfType<T>().FirstOrDefault();
        if (existing != null)
        {
            if (existing.WindowState == WindowState.Minimized)
            {
                existing.WindowState = WindowState.Normal;
            }

            existing.Activate();
            return existing;
        }

        var window = factory();
        Dialogs.PrepareSecondaryWindow(window, this);
        window.Show();
        return window;
    }

    private void Library_Click(object sender, RoutedEventArgs e)
    {
        DownloadsPopup.IsOpen = false;
        OpenLibrary(sender is FrameworkElement { Tag: string section } ? section : "bookmarks");
    }

    private void Downloads_Click(object sender, RoutedEventArgs e) => DownloadsPopup.IsOpen = !DownloadsPopup.IsOpen;

    private void Performance_Click(object sender, RoutedEventArgs e) => OpenPerformanceManager();

    public void OpenLibrary(string section, bool clearData = false)
    {
        var window = ShowSingleton(() => new LibraryWindow(this));
        window.ShowSection(section);
        if (clearData)
        {
            window.ShowClearDataDialog();
        }
    }

    public void OpenSettings(string? section) => ShowSingleton(() => new SettingsWindow(this)).ShowSection(section);

    public void OpenPrivacyDashboard() => ShowSingleton(() => new PrivacyDashboardWindow(this));

    public void OpenSecurityCenter(string? section = null) => ShowSingleton(() => new SecurityCenterWindow(this)).ShowSection(section);

    public void OpenPerformanceManager() => ShowSingleton(() => new PerformanceWindow(this));

    public void OpenNetworkMonitor() => ShowSingleton(() => new NetworkMonitorWindow(this));

    public void OpenProfileManager() => ShowSingleton(() => new ProfilesWindow(this));
}
