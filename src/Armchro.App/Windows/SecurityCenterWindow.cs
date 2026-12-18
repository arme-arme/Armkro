using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Armchro.App.Browser;
using Armchro.App.Infrastructure;
using Armchro.App.Services;
using Armchro.Core.Data;
using Armchro.Core.Privacy;
using Armchro.Core.Security;
using Microsoft.Web.WebView2.Core;

namespace Armchro.App.Windows;

/// <summary>Security status, current-site connection details, security event history and site permissions.</summary>
public sealed class SecurityCenterWindow : Window
{
    private readonly MainWindow _owner;
    private readonly ProfileContext _context;
    private readonly TabControl _tabs = new();
    private readonly TabItem _overviewTab = new() { Header = "Overview" };
    private readonly TabItem _siteTab = new() { Header = "Current site" };
    private readonly TabItem _eventsTab = new() { Header = "Security events" };
    private readonly TabItem _permissionsTab = new() { Header = "Site permissions" };

    public SecurityCenterWindow(MainWindow owner)
    {
        _owner = owner;
        _context = owner.Context;
        Title = "Security center - Armchro";
        Width = 960;
        Height = 700;
        MinWidth = 620;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Style = Ui.Style("ThemedWindow");
        _tabs.Items.Add(_overviewTab);
        _tabs.Items.Add(_siteTab);
        _tabs.Items.Add(_eventsTab);
        _tabs.Items.Add(_permissionsTab);
        _tabs.Margin = new Thickness(0, 6, 0, 0);
        _tabs.SelectionChanged += (s, e) =>
        {
            if (e.OriginalSource == _tabs)
            {
                Refresh();
            }
        };
        Content = _tabs;
        _context.Db.SecurityEvents.Added += OnEventAdded;
        _context.Db.Permissions.Changed += OnPermissionsChanged;
        Closed += (_, _) =>
        {
            _context.Db.SecurityEvents.Added -= OnEventAdded;
            _context.Db.Permissions.Changed -= OnPermissionsChanged;
        };
        Activated += (_, _) => Refresh();
        Refresh();
    }

    public void ShowSection(string? section)
    {
        _tabs.SelectedItem = section switch
        {
            "permissions" => _permissionsTab,
            "events" => _eventsTab,
            "site" => _siteTab,
            _ => _overviewTab,
        };
    }

    private void OnEventAdded(object? sender, SecurityEvent e) => Dispatcher.BeginInvoke(() =>
    {
        if (_tabs.SelectedItem == _eventsTab || _tabs.SelectedItem == _overviewTab)
        {
            Refresh();
        }
    });

    private void OnPermissionsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (_tabs.SelectedItem == _permissionsTab)
        {
            Refresh();
        }
    });

    private void Refresh()
    {
        if (_tabs.SelectedItem == _siteTab)
        {
            _siteTab.Content = Scroll(BuildSite());
        }
        else if (_tabs.SelectedItem == _eventsTab)
        {
            _eventsTab.Content = BuildEvents();
        }
        else if (_tabs.SelectedItem == _permissionsTab)
        {
            _permissionsTab.Content = BuildPermissions();
        }
        else
        {
            _overviewTab.Content = Scroll(BuildOverview());
        }
    }

    private static ScrollViewer Scroll(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    private Brush Good => (Brush)FindResource("SuccessBrush");

    private Brush Warn => (Brush)FindResource("WarningBrush");

    private Brush Bad => (Brush)FindResource("DangerBrush");

    private UIElement BuildOverview()
    {
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(Ui.Heading("Security center"));
        var settings = _context.Settings;

        panel.Children.Add(Ui.Card(Ui.Status(Glyphs.Shield, Good, "Microsoft Defender SmartScreen: on",
            "Pages and downloads are checked against Microsoft's reputation service. This protection is always on."), new Thickness(0, 0, 0, 10)));

        var defender = DefenderScanner.IsAvailable;
        panel.Children.Add(Ui.Card(settings.Security.ScanDownloadsWithDefender && defender
            ? Ui.Status(Glyphs.Download, Good, "Download scanning: on", "Finished downloads are scanned with Microsoft Defender.")
            : Ui.Status(Glyphs.Download, Warn, "Download scanning: " + (defender ? "off" : "unavailable"),
                defender ? "Turn it on in Settings → Security." : "Microsoft Defender was not found; another antivirus product may be protecting this PC."),
            new Thickness(0, 0, 0, 10)));

        var malicious = _context.Filters.Subscriptions.Where(s => s.Category == FilterCategory.Malicious && s.Enabled).ToList();
        var freshest = malicious.Where(s => s.LastUpdated != null).Select(s => s.LastUpdated!.Value).DefaultIfEmpty().Max();
        panel.Children.Add(Ui.Card(settings.Privacy.BlockMalicious && malicious.Count > 0
            ? Ui.Status(Glyphs.Warning, Good, "Dangerous-site blocking: on",
                $"{malicious.Count} malware/phishing list(s) · {malicious.Sum(s => s.RuleCount):N0} entries" +
                (freshest == default ? " · not downloaded yet" : $" · updated {freshest.LocalDateTime:g}"))
            : Ui.Status(Glyphs.Warning, Warn, "Dangerous-site blocking: off", "Turn it on in Settings → Privacy and blocking."),
            new Thickness(0, 0, 0, 10)));

        var tab = _owner.ActiveTab;
        var security = tab?.Security ?? SiteSecurity.None;
        var brush = security.Kind switch
        {
            ConnectionKind.Secure => Good,
            ConnectionKind.NotSecure or ConnectionKind.Broken => Bad,
            _ => (Brush)FindResource("TextMutedBrush"),
        };
        panel.Children.Add(Ui.Card(Ui.Status(security.Glyph, brush, "Current tab: " + security.Headline,
            (tab?.PageHost ?? "No web page open") + (security.Description.Length > 0 ? " · " + security.Description : string.Empty)), new Thickness(0, 0, 0, 10)));

        if (!_owner.IsPrivate)
        {
            var (total, warnings, critical) = _context.Db.SecurityEvents.Summary(TimeSpan.FromDays(7));
            panel.Children.Add(Ui.Card(Ui.Status(Glyphs.History, critical > 0 ? Bad : warnings > 0 ? Warn : Good,
                $"Last 7 days: {total} security event(s)", $"{critical} critical, {warnings} warning(s). See the Security events tab."), new Thickness(0, 0, 0, 10)));
        }

        panel.Children.Add(Ui.Muted("Armchro relies on Chromium's sandbox, site isolation and certificate checks, Microsoft Defender SmartScreen and Microsoft Defender. It does not contain its own antivirus engine and never disables the engine's security features."));
        return panel;
    }

    private UIElement BuildSite()
    {
        var panel = new StackPanel { Margin = new Thickness(24) };
        var tab = _owner.ActiveTab;
        if (tab is null || string.IsNullOrEmpty(tab.Url))
        {
            panel.Children.Add(Ui.Muted("No page is open in the active tab."));
            return panel;
        }

        var security = tab.Security;
        panel.Children.Add(Ui.Heading(tab.PageHost ?? tab.DisplayUrl));
        panel.Children.Add(Ui.Text(security.Headline, bold: true));
        panel.Children.Add(Ui.Muted(security.Description));
        var lines = new List<string> { "Address: " + tab.Url };
        if (security.Protocol != null)
        {
            lines.Add($"Protocol: {security.Protocol}");
            lines.Add($"Key exchange: {security.KeyExchange}");
            lines.Add($"Cipher: {security.Cipher}");
        }

        if (security.Certificate is { } cert)
        {
            lines.Add(string.Empty);
            lines.Add($"Certificate issued to: {cert.Subject}");
            lines.Add($"Issued by: {cert.Issuer}");
            lines.Add($"Valid: {cert.ValidFrom:d} – {cert.ValidTo:d}" + (cert.ValidTo < DateTime.Now.AddDays(14) ? "  (expires soon)" : string.Empty));
            lines.Add($"SHA-256: {cert.Sha256}");
            lines.Add($"Chain: {string.Join(" → ", cert.Chain)}");
        }
        else if (security.Kind == ConnectionKind.Secure)
        {
            lines.Add("Certificate details will appear after the page reloads.");
        }

        var details = new TextBox
        {
            Text = string.Join(Environment.NewLine, lines),
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(10),
            Margin = new Thickness(0, 12, 0, 12),
            VerticalContentAlignment = VerticalAlignment.Top,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        };
        panel.Children.Add(details);
        if (security.Certificate != null)
        {
            panel.Children.Add(Ui.Button("Full certificate details", () => TextViewerWindow.Show(this, "Certificate", details.Text)));
        }

        panel.Children.Add(Ui.Muted($"{tab.BlockedCount} request(s) blocked on this page. Permissions for this site are listed in the Site permissions tab."));
        return panel;
    }

    private UIElement BuildEvents()
    {
        var dock = new DockPanel { Margin = new Thickness(24) };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var clear = Ui.Button("Clear history", () =>
        {
            if (Dialogs.Confirm(this, "Clear security history?", "All recorded security events for this profile will be deleted.", "Clear", danger: true))
            {
                _context.Db.SecurityEvents.Clear();
                Refresh();
            }
        });
        DockPanel.SetDock(clear, Dock.Right);
        header.Children.Add(clear);
        header.Children.Add(Ui.Heading("Security events"));
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        if (_owner.IsPrivate)
        {
            dock.Children.Add(Ui.Muted("Private windows do not record security events."));
            return dock;
        }

        var events = _context.Db.SecurityEvents.List(500);
        var list = new ListBox();
        foreach (var ev in events)
        {
            var color = ev.Severity switch
            {
                SecuritySeverity.Critical => Bad,
                SecuritySeverity.Warning => Warn,
                _ => (Brush)FindResource("TextMutedBrush"),
            };
            var row = new StackPanel();
            var title = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
            title.Inlines.Add(new System.Windows.Documents.Run(ev.Severity.ToString().ToUpperInvariant() + "  ") { Foreground = color, FontWeight = FontWeights.SemiBold });
            title.Inlines.Add(new System.Windows.Documents.Run(ev.Kind) { FontWeight = FontWeights.SemiBold });
            row.Children.Add(title);
            row.Children.Add(new TextBlock
            {
                Text = $"{ev.Time:g}" + (ev.Url != null ? " · " + ev.Url : string.Empty) + (ev.Detail != null ? " · " + ev.Detail : string.Empty),
                Style = Ui.Style("Muted"),
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = ev.Detail,
            });
            list.Items.Add(row);
        }

        if (events.Count == 0)
        {
            dock.Children.Add(Ui.Muted("No security events recorded yet."));
        }
        else
        {
            dock.Children.Add(Ui.Card(list, new Thickness(0)));
        }

        return dock;
    }

    private UIElement BuildPermissions()
    {
        var dock = new DockPanel { Margin = new Thickness(24) };
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var reset = Ui.Button("Reset all permissions", () =>
        {
            if (Dialogs.Confirm(this, "Reset all site permissions?", "Every site will have to ask again.", "Reset", danger: true))
            {
                _context.Db.Permissions.ClearAll();
            }
        });
        DockPanel.SetDock(reset, Dock.Right);
        header.Children.Add(reset);
        header.Children.Add(Ui.Heading("Site permissions"));
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        var hint = Ui.Muted("Sites ask before using your camera, microphone, location, notifications, clipboard and similar features. Your answers are listed here; change or remove them at any time.");
        hint.Margin = new Thickness(0, 0, 0, 12);
        DockPanel.SetDock(hint, Dock.Top);
        dock.Children.Add(hint);

        var permissions = _context.Db.Permissions.List();
        if (permissions.Count == 0)
        {
            dock.Children.Add(Ui.Muted("No site has been given or denied a permission yet."));
            return dock;
        }

        var list = new StackPanel();
        foreach (var site in permissions.GroupBy(p => p.Origin))
        {
            var group = new StackPanel();
            group.Children.Add(Ui.Text(site.Key, bold: true));
            foreach (var permission in site)
            {
                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
                var remove = new Button { Content = "Remove", Margin = new Thickness(8, 0, 0, 0) };
                var origin = permission.Origin;
                var kind = permission.Kind;
                remove.Click += (_, _) => Apply(origin, kind, SitePermissionState.Ask);
                DockPanel.SetDock(remove, Dock.Right);
                var combo = new ComboBox { ItemsSource = new[] { "Ask", "Allow", "Block" }, SelectedIndex = (int)permission.State, Width = 120, MinWidth = 120 };
                combo.SelectionChanged += (_, _) => Apply(origin, kind, (SitePermissionState)combo.SelectedIndex);
                DockPanel.SetDock(combo, Dock.Right);
                row.Children.Add(remove);
                row.Children.Add(combo);
                row.Children.Add(new TextBlock { Text = PermissionInfo.Name(kind), VerticalAlignment = VerticalAlignment.Center });
                group.Children.Add(row);
            }

            list.Children.Add(Ui.Card(group, new Thickness(0, 0, 0, 10)));
        }

        dock.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        return dock;
    }

    private void Apply(string origin, string kind, SitePermissionState state)
    {
        _context.Db.Permissions.Set(origin, kind, state);
        if (Enum.TryParse<CoreWebView2PermissionKind>(kind, out var engineKind))
        {
            var core = _owner.Tabs.Select(t => t.WebView.LiveCore()).FirstOrDefault(c => c != null);
            if (core != null)
            {
                var engineState = state switch
                {
                    SitePermissionState.Allow => CoreWebView2PermissionState.Allow,
                    SitePermissionState.Block => CoreWebView2PermissionState.Deny,
                    _ => CoreWebView2PermissionState.Default,
                };
                _ = core.Profile.SetPermissionStateAsync(engineKind, origin, engineState);
            }
        }
    }
}
