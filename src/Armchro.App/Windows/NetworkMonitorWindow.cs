using System.ComponentModel;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Armchro.App.Browser;
using Armchro.App.Infrastructure;
using Armchro.App.Services;
using Microsoft.Win32;

namespace Armchro.App.Windows;

/// <summary>Requests made by the tabs of a window. Monitoring only runs while this window is open.</summary>
public sealed class NetworkMonitorWindow : Window
{
    private readonly MainWindow _owner;
    private readonly NetworkMonitor _monitor = new();
    private readonly ICollectionView _view;
    private readonly TextBox _filter = new() { Width = 280, ToolTip = "Filter by address" };
    private readonly ComboBox _type = new() { Width = 150 };
    private readonly CheckBox _blockedOnly = new() { Content = "Blocked only", Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _errorsOnly = new() { Content = "Errors only", Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _count = Ui.Muted(string.Empty);

    public NetworkMonitorWindow(MainWindow owner)
    {
        _owner = owner;
        Title = "Network monitor - Armchro";
        Width = 1200;
        Height = 720;
        MinWidth = 700;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Style = Ui.Style("ThemedWindow");

        _view = CollectionViewSource.GetDefaultView(_monitor.Entries);
        _view.Filter = Matches;
        _type.ItemsSource = new[] { "All types", "Document", "Script", "Stylesheet", "Image", "XHR", "Fetch", "Media", "Font", "WebSocket", "Other" };
        _type.SelectedIndex = 0;
        _filter.TextChanged += (_, _) => _view.Refresh();
        _type.SelectionChanged += (_, _) => _view.Refresh();
        _blockedOnly.Click += (_, _) => _view.Refresh();
        _errorsOnly.Click += (_, _) => _view.Refresh();
        _monitor.Entries.CollectionChanged += (_, _) => _count.Text = $"{_monitor.Entries.Count} request(s)";

        var root = new DockPanel { Margin = new Thickness(16) };
        var toolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        toolbar.Children.Add(_filter);
        toolbar.Children.Add(new Border { Width = 8 });
        toolbar.Children.Add(_type);
        toolbar.Children.Add(_blockedOnly);
        toolbar.Children.Add(_errorsOnly);
        var pause = new CheckBox { Content = "Pause", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        pause.Click += (_, _) => _monitor.Paused = pause.IsChecked == true;
        toolbar.Children.Add(pause);
        toolbar.Children.Add(Ui.Button("Clear", _monitor.Clear, margin: new Thickness(0, 0, 8, 0)));
        toolbar.Children.Add(Ui.Button("Export CSV…", ExportCsv, margin: new Thickness(0, 0, 12, 0)));
        toolbar.Children.Add(_count);
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);

        var dns = Ui.Muted(DescribeDns());
        dns.Margin = new Thickness(0, 10, 0, 0);
        DockPanel.SetDock(dns, Dock.Bottom);
        root.Children.Add(dns);

        var header = Row("Time", "Status", "Method", "Type", "Duration", "Size", "Remote address", "URL", bold: true);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var list = new ListBox { ItemsSource = _view };
        list.ItemTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Grid>
                <Grid.ColumnDefinitions>
                  <ColumnDefinition Width="80"/><ColumnDefinition Width="150"/><ColumnDefinition Width="64"/><ColumnDefinition Width="90"/>
                  <ColumnDefinition Width="80"/><ColumnDefinition Width="80"/><ColumnDefinition Width="150"/><ColumnDefinition Width="*"/>
                </Grid.ColumnDefinitions>
                <TextBlock Text="{Binding Started, StringFormat=HH:mm:ss}"/>
                <TextBlock x:Name="S" Grid.Column="1" Text="{Binding StatusText}" TextTrimming="CharacterEllipsis" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"/>
                <TextBlock Grid.Column="2" Text="{Binding Method}"/>
                <TextBlock Grid.Column="3" Text="{Binding Type}" TextTrimming="CharacterEllipsis"/>
                <TextBlock Grid.Column="4" Text="{Binding DurationText}"/>
                <TextBlock Grid.Column="5" Text="{Binding SizeText}"/>
                <TextBlock Grid.Column="6" Text="{Binding RemoteAddress}" TextTrimming="CharacterEllipsis"/>
                <TextBlock Grid.Column="7" Text="{Binding Url}" TextTrimming="CharacterEllipsis" ToolTip="{Binding Url}"/>
              </Grid>
              <DataTemplate.Triggers>
                <DataTrigger Binding="{Binding Blocked}" Value="True"><Setter TargetName="S" Property="Foreground" Value="{DynamicResource WarningBrush}"/></DataTrigger>
                <DataTrigger Binding="{Binding Failed}" Value="True"><Setter TargetName="S" Property="Foreground" Value="{DynamicResource DangerBrush}"/></DataTrigger>
              </DataTemplate.Triggers>
            </DataTemplate>
            """);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        root.Children.Add(list);
        Content = root;

        Loaded += async (_, _) =>
        {
            owner.NetworkMonitor = _monitor;
            owner.WebViewReady += OnWebViewReady;
            owner.TabClosed += OnTabClosed;
            foreach (var tab in owner.Tabs)
            {
                await _monitor.AttachAsync(tab);
            }
        };
        Closed += (_, _) =>
        {
            owner.WebViewReady -= OnWebViewReady;
            owner.TabClosed -= OnTabClosed;
            if (owner.NetworkMonitor == _monitor)
            {
                owner.NetworkMonitor = null;
            }

            _monitor.Dispose();
        };
    }

    private void OnWebViewReady(BrowserTab tab) => _ = _monitor.AttachAsync(tab);

    private void OnTabClosed(BrowserTab tab) => _monitor.Detach(tab);

    private static Grid Row(string a, string b, string c, string d, string e, string f, string g, string h, bool bold)
    {
        var grid = new Grid { Margin = new Thickness(10, 0, 10, 4) };
        foreach (var width in new[] { 80, 150, 64, 90, 80, 80, 150 })
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        }

        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var values = new[] { a, b, c, d, e, f, g, h };
        for (var i = 0; i < values.Length; i++)
        {
            var text = new TextBlock { Text = values[i], FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
            Grid.SetColumn(text, i);
            grid.Children.Add(text);
        }

        return grid;
    }

    private bool Matches(object item)
    {
        if (item is not NetworkEntry entry)
        {
            return false;
        }

        if (_blockedOnly.IsChecked == true && !entry.Blocked)
        {
            return false;
        }

        if (_errorsOnly.IsChecked == true && !(entry.Failed || entry.Status >= 400))
        {
            return false;
        }

        if (_type.SelectedIndex > 0 && _type.SelectedItem is string type)
        {
            if (type == "Other")
            {
                if (new[] { "Document", "Script", "Stylesheet", "Image", "XHR", "Fetch", "Media", "Font", "WebSocket" }.Contains(entry.Type, StringComparer.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            else if (!entry.Type.Contains(type, StringComparison.OrdinalIgnoreCase) && !(type == "XHR" && entry.Type == "XmlHttpRequest"))
            {
                return false;
            }
        }

        var text = _filter.Text.Trim();
        return text.Length == 0 || entry.Url.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    private void ExportCsv()
    {
        var dialog = new SaveFileDialog { Title = "Export requests", FileName = $"armchro-network-{DateTime.Now:yyyyMMdd-HHmmss}.csv", Filter = "CSV (*.csv)|*.csv" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        static string Q(string? s) => "\"" + (s ?? string.Empty).Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("time,status,method,type,duration_ms,size_bytes,remote,blocked,url\r\n");
        foreach (var entry in _view.Cast<NetworkEntry>())
        {
            sb.Append(Q(entry.Started.ToString("O"))).Append(',').Append(Q(entry.StatusText)).Append(',').Append(Q(entry.Method)).Append(',')
              .Append(Q(entry.Type)).Append(',').Append(entry.DurationMs?.ToString("0") ?? string.Empty).Append(',').Append(entry.Size?.ToString() ?? string.Empty)
              .Append(',').Append(Q(entry.RemoteAddress)).Append(',').Append(entry.Blocked ? "yes" : "no").Append(',').Append(Q(entry.Url)).Append("\r\n");
        }

        File.WriteAllText(dialog.FileName, sb.ToString(), Encoding.UTF8);
    }

    private static string DescribeDns()
    {
        try
        {
            var servers = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().DnsAddresses)
                .Where(a => a.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                .Select(a => a.ToString())
                .Distinct()
                .ToList();
            return "DNS: Armchro uses the DNS servers configured in Windows" + (servers.Count > 0 ? $" ({string.Join(", ", servers)})" : string.Empty) +
                   ". To encrypt DNS lookups (DNS over HTTPS), turn it on for your network connection in Windows Settings (Windows 11) or your router.";
        }
        catch
        {
            return "DNS: Armchro uses the DNS servers configured in Windows.";
        }
    }
}
