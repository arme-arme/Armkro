using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Armchro.App.Infrastructure;
using Armchro.App.Services;
using Armchro.Core.Navigation;
using Armchro.Core.Privacy;

namespace Armchro.App.Windows;

/// <summary>What was blocked, by category, over time, and the live list of blocked requests.</summary>
public sealed class PrivacyDashboardWindow : Window
{
    private readonly MainWindow _owner;
    private readonly ProfileContext _context;
    private readonly PrivacyStats _stats;
    private readonly StackPanel _summary = new();
    private readonly ListBox _recent = new() { MinHeight = 240 };
    private readonly TextBox _filter = new() { Width = 260, ToolTip = "Filter by address, site or rule" };
    private readonly ComboBox _category = new() { Width = 170 };
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private bool _dirty = true;

    public PrivacyDashboardWindow(MainWindow owner)
    {
        _owner = owner;
        _context = owner.Context;
        _stats = owner.Blocker.Stats;
        Title = "Privacy dashboard - Armchro" + (owner.IsPrivate ? " (private window)" : string.Empty);
        Width = 1000;
        Height = 760;
        MinWidth = 620;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Style = Ui.Style("ThemedWindow");

        _category.ItemsSource = new[] { "All categories" }.Concat(Enum.GetValues<FilterCategory>().Select(c => c.DisplayName())).ToList();
        _category.SelectedIndex = 0;
        _category.SelectionChanged += (_, _) => RefreshRecent();
        _filter.TextChanged += (_, _) => RefreshRecent();
        _recent.ItemTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <StackPanel>
                <TextBlock TextTrimming="CharacterEllipsis"><Run Text="{Binding Category, Mode=OneWay}" FontWeight="SemiBold"/><Run Text="  "/><Run Text="{Binding Url, Mode=OneWay}"/></TextBlock>
                <TextBlock Foreground="{DynamicResource TextMutedBrush}" FontSize="{DynamicResource UiFontSizeSmall}" TextTrimming="CharacterEllipsis">
                  <Run Text="{Binding Time, Mode=OneWay, StringFormat=T}"/><Run Text=" · on "/><Run Text="{Binding PageHost, Mode=OneWay}"/><Run Text=" · "/><Run Text="{Binding Type, Mode=OneWay}"/><Run Text=" · "/><Run Text="{Binding ListName, Mode=OneWay}"/><Run Text=": "/><Run Text="{Binding Rule, Mode=OneWay}"/>
                </TextBlock>
              </StackPanel>
            </DataTemplate>
            """);

        var root = new DockPanel { Margin = new Thickness(24) };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Ui.Button("Privacy settings", () => owner.OpenSettings("privacy")));
        buttons.Children.Add(Ui.Button("Reset statistics", ResetStatistics));
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        header.Children.Add(Ui.Heading("Privacy dashboard"));
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var content = new StackPanel();
        content.Children.Add(_summary);
        content.Children.Add(Ui.SubHeading("Recently blocked requests"));
        var filterRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        filterRow.Children.Add(_filter);
        filterRow.Children.Add(new Border { Width = 8 });
        filterRow.Children.Add(_category);
        content.Children.Add(filterRow);
        content.Children.Add(Ui.Card(_recent, new Thickness(0)));
        var scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        root.Children.Add(scroll);
        Content = root;

        _stats.Blocked += OnBlocked;
        _refresh.Tick += (_, _) =>
        {
            if (_dirty)
            {
                _dirty = false;
                RefreshAll();
            }
        };
        _refresh.Start();
        Closed += (_, _) =>
        {
            _stats.Blocked -= OnBlocked;
            _refresh.Stop();
        };
        RefreshAll();
    }

    private void OnBlocked(object? sender, BlockedRequest e) => _dirty = true;

    private void RefreshAll()
    {
        if (!_owner.IsPrivate)
        {
            _context.FlushStats();
        }

        BuildSummary();
        RefreshRecent();
    }

    private void BuildSummary()
    {
        _summary.Children.Clear();
        var accent = (Brush)FindResource("AccentBrush");
        var cards = new WrapPanel();
        cards.Children.Add(Ui.Stat(_stats.SessionTotal.ToString("N0"), "blocked since Armchro started", accent));
        if (!_owner.IsPrivate)
        {
            var db = _context.Db.BlockStats;
            var today = db.TotalsByCategory(DateTime.Today).Sum(t => t.Count);
            var allTime = db.TotalsByCategory().Sum(t => t.Count);
            cards.Children.Add(Ui.Stat(today.ToString("N0"), "blocked today"));
            cards.Children.Add(Ui.Stat(allTime.ToString("N0"), "blocked in total"));
        }

        var engine = _context.Filters.Engine;
        cards.Children.Add(Ui.Stat(engine.NetworkRuleCount.ToString("N0"), "active blocking rules"));
        _summary.Children.Add(cards);

        var categories = new StackPanel();
        categories.Children.Add(Ui.Text("By category" + (_owner.IsPrivate ? " (this private session)" : " (all time)"), bold: true));
        var totals = _owner.IsPrivate
            ? Enum.GetValues<FilterCategory>().Select(c => (Category: c, Count: _stats.SessionCount(c))).ToList()
            : _context.Db.BlockStats.TotalsByCategory().Select(t => (t.Category, t.Count)).ToList();
        var max = Math.Max(1, totals.Count == 0 ? 1 : totals.Max(t => t.Count));
        foreach (var category in Enum.GetValues<FilterCategory>())
        {
            var count = totals.FirstOrDefault(t => t.Category == category).Count;
            categories.Children.Add(Ui.Bar(category.DisplayName(), count, max, count.ToString("N0"), CategoryBrush(category)));
        }

        var row = new WrapPanel();
        var categoryCard = Ui.Card(categories);
        categoryCard.Width = 440;
        row.Children.Add(categoryCard);

        if (!_owner.IsPrivate)
        {
            var days = _context.Db.BlockStats.DailyTotals(14);
            var dayMax = Math.Max(1, days.Max(d => d.Count));
            var chart = new StackPanel();
            chart.Children.Add(Ui.Text("Last 14 days", bold: true));
            foreach (var (day, count) in days)
            {
                chart.Children.Add(Ui.Bar(day.ToString("ddd d MMM"), count, dayMax, count.ToString("N0"), (Brush)FindResource("AccentBrush"), 90));
            }

            var chartCard = Ui.Card(chart);
            chartCard.Width = 440;
            row.Children.Add(chartCard);

            var domains = new StackPanel();
            domains.Children.Add(Ui.Text("Most blocked domains", bold: true));
            var top = _context.Db.BlockStats.TopDomains(12);
            var topMax = Math.Max(1, top.Count == 0 ? 1 : top.Max(t => t.Count));
            foreach (var domain in top)
            {
                domains.Children.Add(Ui.Bar(domain.Domain, domain.Count, topMax, domain.Count.ToString("N0"), CategoryBrush(domain.Category), 220));
            }

            if (top.Count == 0)
            {
                domains.Children.Add(Ui.Muted("Nothing blocked yet."));
            }

            var domainCard = Ui.Card(domains);
            domainCard.Width = 892;
            row.Children.Add(domainCard);
        }

        _summary.Children.Add(row);
    }

    private Brush CategoryBrush(FilterCategory category) => category switch
    {
        FilterCategory.Ads => (Brush)FindResource("AccentBrush"),
        FilterCategory.Trackers => (Brush)FindResource("WarningBrush"),
        FilterCategory.Malicious => (Brush)FindResource("DangerBrush"),
        FilterCategory.Annoyances => (Brush)FindResource("SuccessBrush"),
        _ => (Brush)FindResource("TextMutedBrush"),
    };

    private void RefreshRecent()
    {
        var filter = _filter.Text.Trim();
        FilterCategory? category = _category.SelectedIndex > 0 ? (FilterCategory)(_category.SelectedIndex - 1) : null;
        _recent.ItemsSource = _stats.Recent(1000)
            .Where(r => category is null || r.Category == category)
            .Where(r => filter.Length == 0 || r.Url.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        || (r.PageHost?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false)
                        || r.Rule.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Take(500)
            .ToList();
    }

    private void ResetStatistics()
    {
        if (!Dialogs.Confirm(this, "Reset statistics?", "All blocking statistics for this profile will be deleted.", "Reset", danger: true))
        {
            return;
        }

        _stats.ClearRecent();
        if (!_owner.IsPrivate)
        {
            _context.Db.BlockStats.Clear();
        }

        RefreshAll();
    }

    /// <summary>Host shown for a blocked URL (used in tests and exports).</summary>
    public static string HostOf(BlockedRequest request) => DomainUtils.GetHost(request.Url) ?? request.Url;
}
