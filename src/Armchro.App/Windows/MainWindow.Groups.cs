using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Shapes;
using Armchro.App.Browser;
using Armchro.App.Infrastructure;
using Armchro.Core.Sessions;
using Armchro.Core.Settings;

namespace Armchro.App.Windows;

/// <summary>
/// Tab groups and the vertical tab list. <see cref="Tabs"/> stays the one list of tabs; a group is a property of its
/// tabs, which always stand next to each other. <see cref="StripItems"/> is what the tab strips show.
/// </summary>
public partial class MainWindow
{
    private const double CompactTabsWidth = 48;

    private static readonly TabGroupColor[] ColorOrder =
    [
        TabGroupColor.Blue, TabGroupColor.Red, TabGroupColor.Yellow, TabGroupColor.Green, TabGroupColor.Pink,
        TabGroupColor.Purple, TabGroupColor.Cyan, TabGroupColor.Orange, TabGroupColor.Grey,
    ];

    private bool _stripUpdatesPaused;
    private bool _verticalTabsCompact;
    private Point _groupDragStart;
    private TabGroup? _dragGroup;

    /// <summary>The visible tabs and the group labels in front of them (tabs of folded groups are left out).</summary>
    public ObservableCollection<object> StripItems { get; } = new();

    public IEnumerable<TabGroup> Groups => Tabs.Select(t => t.Group).OfType<TabGroup>().Distinct();

    /// <summary>The vertical tab list shows icons only.</summary>
    public bool VerticalTabsCompact
    {
        get => _verticalTabsCompact;
        private set
        {
            if (_verticalTabsCompact != value)
            {
                _verticalTabsCompact = value;
                OnPropertyChanged();
            }
        }
    }

    private static bool IsHidden(BrowserTab tab) => tab.Group is { IsCollapsed: true };

    /// <summary>Brings <see cref="StripItems"/> up to date with as few changes as possible, so unchanged tabs keep their visuals.</summary>
    private void UpdateStrip()
    {
        if (_stripUpdatesPaused)
        {
            return;
        }

        var wanted = new List<object>(Tabs.Count + 4);
        var counts = new Dictionary<TabGroup, int>();
        foreach (var tab in Tabs)
        {
            if (tab.Group is { } group)
            {
                if (!counts.TryGetValue(group, out var count))
                {
                    wanted.Add(group);
                }

                counts[group] = count + 1;
            }

            if (!IsHidden(tab))
            {
                wanted.Add(tab);
            }
        }

        foreach (var (group, count) in counts)
        {
            group.Count = count;
        }

        var keep = new HashSet<object>(wanted);
        for (var i = StripItems.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(StripItems[i]))
            {
                StripItems.RemoveAt(i);
            }
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < StripItems.Count && ReferenceEquals(StripItems[i], wanted[i]))
            {
                continue;
            }

            var at = StripItems.IndexOf(wanted[i]);
            if (at >= 0)
            {
                StripItems.Move(at, i);
            }
            else
            {
                StripItems.Insert(i, wanted[i]);
            }
        }

        RecalculateTabWidth();
    }

    private void OnGroupsChanged()
    {
        UpdateStrip();
        ScheduleSessionSave();
    }

    // ------------------------------------------------------------------ changing groups

    /// <summary>The group a tab inserted at this position belongs to: a tab placed between two tabs of a group joins it.</summary>
    private TabGroup? GroupAround(int position)
        => position > 0 && position < Tabs.Count && Tabs[position - 1].Group is { } left && left == Tabs[position].Group ? left : null;

    public TabGroup? AddToNewGroup(BrowserTab tab, string name)
    {
        if (tab.IsPinned)
        {
            return null;
        }

        RemoveFromGroup(tab);
        var used = Groups.Select(g => g.Color).ToHashSet();
        var group = new TabGroup { Name = name, Color = ColorOrder.FirstOrDefault(c => !used.Contains(c), TabGroupColor.Blue) };
        tab.Group = group;
        OnGroupsChanged();
        return group;
    }

    /// <summary>Puts a tab at the end of a group.</summary>
    public void AddToGroup(BrowserTab tab, TabGroup group)
    {
        if (tab.IsPinned || tab.Group == group || !Groups.Contains(group))
        {
            return;
        }

        MoveTab(tab, group, Tabs.Last(t => t.Group == group), after: true);
        if (tab.IsActive)
        {
            group.IsCollapsed = false; // the page on screen keeps its tab in the strip
        }

        OnGroupsChanged();
    }

    /// <summary>Takes a tab out of its group; it stays right after it.</summary>
    public void RemoveFromGroup(BrowserTab tab)
    {
        if (tab.Group is not { } group)
        {
            return;
        }

        var last = Tabs.Last(t => t.Group == group);
        if (last == tab)
        {
            tab.Group = null;
        }
        else
        {
            MoveTab(tab, null, last, after: true);
        }

        OnGroupsChanged();
    }

    public void Ungroup(TabGroup group)
    {
        foreach (var tab in Tabs.Where(t => t.Group == group))
        {
            tab.Group = null;
        }

        OnGroupsChanged();
    }

    /// <summary>Folds or unfolds a group. If the page on screen belongs to it, another tab is shown first.</summary>
    public void ToggleGroup(TabGroup group)
    {
        if (!group.IsCollapsed && _activeTab is { } active && active.Group == group)
        {
            var index = Tabs.IndexOf(active);
            var next = Tabs.Skip(index).Concat(Tabs.Take(index).Reverse()).FirstOrDefault(t => t.Group != group && !IsHidden(t));
            if (next is null)
            {
                NewTab();
            }
            else
            {
                ActivateTab(next);
            }
        }

        group.IsCollapsed = !group.IsCollapsed;
        OnGroupsChanged();
    }

    /// <summary>Moves a tab next to another one and gives it a group, as one change of the strip.</summary>
    private void MoveTab(BrowserTab tab, TabGroup? group, BrowserTab target, bool after)
    {
        var from = Tabs.IndexOf(tab);
        var to = Tabs.IndexOf(target) + (after ? 1 : 0);
        if (from < to)
        {
            to--;
        }

        _stripUpdatesPaused = true;
        try
        {
            tab.Group = group;
            if (from != to)
            {
                Tabs.Move(from, to);
            }
        }
        finally
        {
            _stripUpdatesPaused = false;
        }
    }

    /// <summary>Moves a whole group to the other side of the tab or group it was dropped on.</summary>
    public void MoveGroup(TabGroup group, BrowserTab target)
    {
        if (target.Group == group)
        {
            return;
        }

        var members = Tabs.Where(t => t.Group == group).ToList();
        var block = target.Group is { } other ? Tabs.Where(t => t.Group == other).ToList() : [target];
        var toTheRight = Tabs.IndexOf(members[0]) < Tabs.IndexOf(target);
        var order = Tabs.Where(t => t.Group != group).ToList();
        var at = toTheRight ? order.IndexOf(block[^1]) + 1 : order.IndexOf(block[0]);
        order.InsertRange(Math.Max(at, order.Count(t => t.IsPinned)), members); // never in front of pinned tabs
        _stripUpdatesPaused = true;
        try
        {
            for (var i = 0; i < order.Count; i++)
            {
                var from = Tabs.IndexOf(order[i]);
                if (from != i)
                {
                    Tabs.Move(from, i);
                }
            }
        }
        finally
        {
            _stripUpdatesPaused = false;
        }

        OnGroupsChanged();
    }

    /// <summary>Drag and drop of a tab onto another tab: it takes that tab's place and group.</summary>
    public void DropTabOn(BrowserTab dragged, BrowserTab target)
    {
        if (dragged == target || dragged.IsPinned != target.IsPinned || !Tabs.Contains(dragged))
        {
            return;
        }

        MoveTab(dragged, target.Group, target, after: Tabs.IndexOf(dragged) < Tabs.IndexOf(target));
        OnGroupsChanged();
    }

    /// <summary>Ctrl+Shift+Page Up / Page Down: one step along the strip, into and out of groups on the way.</summary>
    private void MoveActiveTab(int delta)
    {
        if (_activeTab is not { } tab)
        {
            return;
        }

        var neighbour = Tabs.ElementAtOrDefault(Tabs.IndexOf(tab) + delta);
        if (neighbour is not null && neighbour.IsPinned != tab.IsPinned)
        {
            return;
        }

        if (tab.Group is not null && neighbour?.Group != tab.Group)
        {
            tab.Group = null; // at the edge of its group: step out of it
        }
        else if (neighbour is null)
        {
            return;
        }
        else if (neighbour.Group is { IsCollapsed: false } group && tab.Group is null)
        {
            tab.Group = group;
        }
        else if (neighbour.Group is { } folded && tab.Group is null)
        {
            MoveTab(tab, null, delta > 0 ? Tabs.Last(t => t.Group == folded) : Tabs.First(t => t.Group == folded), after: delta > 0);
        }
        else
        {
            MoveTab(tab, tab.Group, neighbour, after: delta > 0);
        }

        OnGroupsChanged();
    }

    public BrowserTab NewTabInGroup(TabGroup group)
    {
        group.IsCollapsed = false;
        var tab = CreateTab(NewTabTarget(), activate: true, index: EndOf(group), group: group);
        Dispatcher.BeginInvoke(FocusAddressBar, System.Windows.Threading.DispatcherPriority.Input);
        return tab;
    }

    /// <summary>The position right after a group's last tab.</summary>
    private int EndOf(TabGroup group) => Tabs.IndexOf(Tabs.Last(t => t.Group == group)) + 1;

    // ------------------------------------------------------------------ menus and mouse

    private void AddGroupItems(ContextMenu menu, BrowserTab tab)
    {
        if (tab.IsPinned)
        {
            return;
        }

        var add = new MenuItem { Header = "Add to group" };
        var fresh = new MenuItem { Header = "New group…" };
        fresh.Click += (_, _) =>
        {
            if (Dialogs.Prompt(this, "New tab group", "Name of the group (you can leave it empty):", string.Empty, "Create") is { } name)
            {
                AddToNewGroup(tab, name);
            }
        };
        add.Items.Add(fresh);
        foreach (var group in Groups.Where(g => g != tab.Group))
        {
            // A text block, because a plain header would treat "_" in a name as a shortcut key.
            var item = new MenuItem { Header = new TextBlock { Text = group.Name.Length == 0 ? $"Group of {group.Count}" : group.Name }, Icon = Dot(group.Color) };
            item.Click += (_, _) => AddToGroup(tab, group);
            add.Items.Add(item);
        }

        menu.Items.Add(add);
        if (tab.Group is not null)
        {
            var remove = new MenuItem { Header = "Remove from group" };
            remove.Click += (_, _) => RemoveFromGroup(tab);
            menu.Items.Add(remove);
        }

        menu.Items.Add(new Separator());
    }

    private static Ellipse Dot(TabGroupColor color) => new() { Width = 12, Height = 12, Fill = TabGroup.BrushFor(color) };

    private void Group_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TabGroup group })
        {
            ToggleGroup(group);
        }
    }

    private void Group_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TabGroup group } element)
        {
            return;
        }

        e.Handled = true;
        var menu = new ContextMenu { PlacementTarget = element };
        void Add(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        Add(group.IsCollapsed ? "Unfold" : "Fold", () => ToggleGroup(group));
        Add("New tab in group", () => NewTabInGroup(group));
        Add("Rename…", () =>
        {
            if (Dialogs.Prompt(this, "Rename tab group", "Name of the group:", group.Name, "Rename") is { } name)
            {
                group.Name = name;
                OnGroupsChanged();
            }
        });
        var colors = new MenuItem { Header = "Color" };
        foreach (var color in ColorOrder)
        {
            var item = new MenuItem { Header = color.ToString(), Icon = Dot(color), FontWeight = color == group.Color ? FontWeights.Bold : FontWeights.Normal };
            item.Click += (_, _) =>
            {
                group.Color = color;
                OnGroupsChanged();
            };
            colors.Items.Add(item);
        }

        menu.Items.Add(colors);
        menu.Items.Add(new Separator());
        Add("Ungroup", () => Ungroup(group));
        Add("Close group", () => RequestCloseTabs(Tabs.Where(t => t.Group == group).ToList()));
        ShowMenu(menu);
    }

    private void Group_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragGroup = (sender as FrameworkElement)?.DataContext as TabGroup;
        _groupDragStart = e.GetPosition(this);
    }

    private void Group_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragGroup is not { } group || e.LeftButton != MouseButtonState.Pressed || sender is not ButtonBase element)
        {
            return;
        }

        var position = e.GetPosition(this);
        if (Math.Abs(position.X - _groupDragStart.X) > 8 || Math.Abs(position.Y - _groupDragStart.Y) > 8)
        {
            _dragGroup = null;
            element.ReleaseMouseCapture(); // otherwise the end of the drag would also count as a click
            DragDrop.DoDragDrop(element, new DataObject(typeof(TabGroup), group), DragDropEffects.Move);
        }
    }

    private void Group_Drop(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TabGroup target })
        {
            return;
        }

        if (e.Data.GetData(typeof(BrowserTab)) is BrowserTab tab && Tabs.Contains(tab))
        {
            AddToGroup(tab, target);
        }
        else if (e.Data.GetData(typeof(TabGroup)) is TabGroup dragged && dragged != target && Groups.Contains(dragged))
        {
            MoveGroup(dragged, Tabs.First(t => t.Group == target));
        }

        e.Handled = true;
    }

    private void Group_SizeChanged(object sender, SizeChangedEventArgs e) => RecalculateTabWidth();

    /// <summary>Width the group labels take in the horizontal strip.</summary>
    private double GroupLabelsWidth() => StripItems.OfType<TabGroup>()
        .Sum(g => TabStrip.ItemContainerGenerator.ContainerFromItem(g) is FrameworkElement { ActualWidth: > 0 } label ? label.ActualWidth : 48);

    // ------------------------------------------------------------------ vertical tab list

    private void ApplyVerticalTabs()
    {
        var appearance = Settings.Appearance;
        var compact = appearance.VerticalTabsCollapsed;
        var right = appearance.TabPosition == TabPosition.Right;
        VerticalTabsCompact = compact;
        VerticalTabsPanel.Width = compact ? CompactTabsWidth : Math.Clamp(appearance.VerticalTabsWidth, 160, 480);
        DockPanel.SetDock(VerticalTabsPanel, right ? Dock.Right : Dock.Left);
        VerticalTabsPanel.BorderThickness = right ? new Thickness(1, 0, 0, 0) : new Thickness(0, 0, 1, 0);
        DockPanel.SetDock(VerticalTabsToggle, compact ? Dock.Top : Dock.Left);
        VerticalTabsToggle.ToolTip = compact ? "Show tab titles" : "Shrink the tab list to icons";
        VerticalNewTabText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        VerticalTabsGrip.HorizontalAlignment = right ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    private void VerticalTabsToggle_Click(object sender, RoutedEventArgs e)
    {
        Settings.Appearance.VerticalTabsCollapsed = !Settings.Appearance.VerticalTabsCollapsed;
        Context.SaveSettings();
    }

    /// <summary>Switches between tabs on top and the vertical list (Ctrl+Shift+comma).</summary>
    public void ToggleVerticalTabs()
    {
        Settings.Appearance.TabPosition = Settings.Appearance.TabPosition == TabPosition.Top ? TabPosition.Left : TabPosition.Top;
        Context.SaveSettings();
        ScrollActiveTabIntoView();
    }

    private void VerticalTabsGrip_DragDelta(object sender, DragDeltaEventArgs e)
    {
        var change = Settings.Appearance.TabPosition == TabPosition.Right ? -e.HorizontalChange : e.HorizontalChange;
        VerticalTabsPanel.Width = Math.Clamp(VerticalTabsPanel.Width + change, CompactTabsWidth, 480);
    }

    private void VerticalTabsGrip_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        var width = VerticalTabsPanel.Width;
        Settings.Appearance.VerticalTabsCollapsed = width < 110; // dragged (almost) shut: icons only
        if (width >= 110)
        {
            Settings.Appearance.VerticalTabsWidth = Math.Clamp(width, 160, 480);
        }

        Context.SaveSettings();
    }
}
