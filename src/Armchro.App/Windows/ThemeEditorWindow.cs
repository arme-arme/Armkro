using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Armchro.App.Infrastructure;
using Armchro.App.Theming;
using Armchro.Core.Themes;

namespace Armchro.App.Windows;

/// <summary>Custom theme creator: quick (background + accent) or every colour individually, with a live preview.</summary>
public static class ThemeEditorWindow
{
    public static Theme? Show(Window owner, Theme? existing)
    {
        var working = existing?.Copy() ?? Theme.Generate("new", "My theme", "#1B1E24", "#7AA2F7", true);
        var window = new Window
        {
            Title = existing is null ? "Create theme" : "Edit theme",
            Width = 760,
            Height = 640,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Style = (Style)Application.Current.FindResource("ThemedWindow"),
        };
        Dialogs.PrepareSecondaryWindow(window, owner);
        var muted = (Style)Application.Current.FindResource("Muted");

        var root = new Grid { Margin = new Thickness(20) };
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var form = new StackPanel { Margin = new Thickness(0, 0, 20, 0) };
        var scroller = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        root.Children.Add(scroller);

        form.Children.Add(new TextBlock { Text = "Name", Style = muted, Margin = new Thickness(0, 0, 0, 4) });
        var name = new TextBox { Text = working.Name, MaxLength = 40, Margin = new Thickness(0, 0, 0, 12) };
        form.Children.Add(name);
        var dark = new CheckBox { Content = "Dark theme", IsChecked = working.IsDark };
        form.Children.Add(dark);

        form.Children.Add(new TextBlock { Text = "Quick setup", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 4) });
        form.Children.Add(new TextBlock { Text = "Pick a background and an accent colour; all other colours are derived from them.", Style = muted, Margin = new Thickness(0, 0, 0, 6) });
        var quickBackground = new TextBox { Text = working.Frame, Width = 110, Margin = new Thickness(0, 0, 8, 0) };
        var quickAccent = new TextBox { Text = working.Accent, Width = 110, Margin = new Thickness(0, 0, 8, 0) };
        var generate = new Button { Content = "Generate" };
        var quick = new WrapPanel();
        quick.Children.Add(new TextBlock { Text = "Background", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        quick.Children.Add(quickBackground);
        quick.Children.Add(new TextBlock { Text = "Accent", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        quick.Children.Add(quickAccent);
        quick.Children.Add(generate);
        form.Children.Add(quick);

        form.Children.Add(new TextBlock { Text = "Neon accents", Style = muted, Margin = new Thickness(0, 10, 0, 2) });
        var neon = new WrapPanel();
        var iconButton = (Style)Application.Current.FindResource("IconButton");
        var neonButtons = new List<(Button Button, string Color)>();
        foreach (var (neonName, neonColor) in ThemePresets.NeonAccents)
        {
            var dot = new System.Windows.Shapes.Ellipse { Width = 18, Height = 18, Fill = new SolidColorBrush(ThemeManager.Parse(neonColor)) };
            var pick = new Button { Style = iconButton, Width = 30, Height = 30, Content = dot, ToolTip = $"{neonName} ({neonColor})" };
            System.Windows.Automation.AutomationProperties.SetName(pick, "Use the neon accent " + neonName);
            neon.Children.Add(pick);
            neonButtons.Add((pick, neonColor));
        }

        form.Children.Add(neon);

        form.Children.Add(new TextBlock { Text = "Tabs and effects", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 4) });
        form.Children.Add(new TextBlock
        {
            Text = "Tab background: solid, see-through or invisible. Below solid, the active tab is underlined in the accent colour.",
            Style = muted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
        });
        var opacitySlider = new Slider { Width = 180, Minimum = Theme.MinTabOpacity, Maximum = Theme.MaxTabOpacity, TickFrequency = 5, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(opacitySlider, "Tab background opacity");
        var opacityText = new TextBlock { Style = muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0), MinWidth = 125 };
        var opacityRow = new WrapPanel();
        opacityRow.Children.Add(opacitySlider);
        opacityRow.Children.Add(opacityText);
        foreach (var (label, value) in new[] { ("Solid", 100), ("See-through", 50), ("Invisible", 0) })
        {
            var preset = new Button { Content = label, Margin = new Thickness(0, 0, 6, 0) };
            preset.Click += (_, _) => opacitySlider.Value = value;
            opacityRow.Children.Add(preset);
        }

        form.Children.Add(opacityRow);
        var glowBox = new CheckBox { Content = "Neon glow on the active tab (glowing, accent-coloured title)", Margin = new Thickness(0, 8, 0, 0) };
        form.Children.Add(glowBox);
        var gradientRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var gradientSwatch = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(4), Margin = new Thickness(8, 0, 0, 0), BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray };
        var gradientBox = new TextBox { Width = 110 };
        System.Windows.Automation.AutomationProperties.SetName(gradientBox, "Frame gradient end colour");
        DockPanel.SetDock(gradientSwatch, Dock.Right);
        DockPanel.SetDock(gradientBox, Dock.Right);
        gradientRow.Children.Add(gradientSwatch);
        gradientRow.Children.Add(gradientBox);
        gradientRow.Children.Add(new TextBlock { Text = "Frame gradient end colour (empty: plain frame)", VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        form.Children.Add(gradientRow);

        form.Children.Add(new TextBlock { Text = "All colours (#RRGGBB)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 6) });
        var colorBoxes = new Dictionary<string, (TextBox Box, Border Swatch)>();
        var labels = new Dictionary<string, string>
        {
            ["Frame"] = "Window frame and tab strip",
            ["Surface"] = "Toolbar and active tab",
            ["SurfaceAlt"] = "Inputs and cards",
            ["Hover"] = "Hover highlight",
            ["Border"] = "Borders",
            ["Text"] = "Text",
            ["TextMuted"] = "Secondary text",
            ["Accent"] = "Accent",
            ["AccentText"] = "Text on accent",
            ["Danger"] = "Danger",
            ["Success"] = "Success",
            ["Warning"] = "Warning",
            ["PageBackground"] = "New tab page background",
        };
        foreach (var (key, label) in labels)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var swatch = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(4), Margin = new Thickness(8, 0, 0, 0), BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray };
            var box = new TextBox { Width = 110 };
            DockPanel.SetDock(swatch, Dock.Right);
            DockPanel.SetDock(box, Dock.Right);
            row.Children.Add(swatch);
            row.Children.Add(box);
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            form.Children.Add(row);
            colorBoxes[key] = (box, swatch);
        }

        var error = new TextBlock { Foreground = Dialogs.Brush(owner, "DangerBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        form.Children.Add(error);

        // Live preview
        var preview = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), ClipToBounds = true, VerticalAlignment = VerticalAlignment.Top };
        Grid.SetColumn(preview, 1);
        root.Children.Add(preview);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        Grid.SetRow(buttons, 1);
        Grid.SetColumnSpan(buttons, 2);
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var save = new Button { Content = "Save theme", IsDefault = true, Style = (Style)Application.Current.FindResource("AccentButton") };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        root.Children.Add(buttons);
        window.Content = root;

        string Get(string key) => typeof(Theme).GetProperty(key)!.GetValue(working) as string ?? string.Empty;
        void SetValue(string key, string value) => typeof(Theme).GetProperty(key)!.SetValue(working, value);

        var updating = false;
        void LoadBoxes()
        {
            updating = true;
            foreach (var (key, (box, _)) in colorBoxes)
            {
                box.Text = Get(key);
            }

            opacitySlider.Value = working.TabOpacity;
            glowBox.IsChecked = working.Glow;
            gradientBox.Text = working.FrameGradient;
            updating = false;
            Refresh();
        }

        void Refresh()
        {
            foreach (var (key, (_, swatch)) in colorBoxes)
            {
                swatch.Background = Theme.TryParseColor(Get(key), out _) ? new SolidColorBrush(ThemeManager.Parse(Get(key))) : Brushes.Transparent;
            }

            working.Name = name.Text;
            working.IsDark = dark.IsChecked == true;
            working.TabOpacity = (int)Math.Round(opacitySlider.Value);
            working.Glow = glowBox.IsChecked == true;
            working.FrameGradient = gradientBox.Text;
            opacityText.Text = Theme.DescribeTabOpacity(working.TabOpacity);
            gradientSwatch.Background = Theme.TryParseColor(working.FrameGradient, out _) ? ThemeManager.PreviewFrame(working) : Brushes.Transparent;
            var problems = working.Validate();
            error.Text = string.Join("\n", problems);
            save.IsEnabled = problems.Count == 0;
            if (problems.Count == 0)
            {
                preview.Child = BuildPreview(working);
                preview.BorderBrush = new SolidColorBrush(ThemeManager.Parse(working.Border));
            }
        }

        foreach (var (key, (box, _)) in colorBoxes)
        {
            var captured = key;
            box.TextChanged += (_, _) =>
            {
                if (updating)
                {
                    return;
                }

                SetValue(captured, box.Text.Trim());
                Refresh();
            };
        }

        name.TextChanged += (_, _) => Refresh();
        dark.Click += (_, _) => Refresh();
        opacitySlider.ValueChanged += (_, _) =>
        {
            if (!updating)
            {
                Refresh();
            }
        };
        glowBox.Click += (_, _) => Refresh();
        gradientBox.TextChanged += (_, _) =>
        {
            if (!updating)
            {
                Refresh();
            }
        };
        foreach (var (pick, neonColor) in neonButtons)
        {
            pick.Click += (_, _) =>
            {
                working.Accent = neonColor;
                working.AccentText = Theme.ReadableTextOn(neonColor);
                quickAccent.Text = neonColor;
                LoadBoxes();
            };
        }

        generate.Click += (_, _) =>
        {
            var generated = Theme.Generate(working.Id, name.Text, quickBackground.Text.Trim(), quickAccent.Text.Trim(), dark.IsChecked == true);
            generated.FontFamily = working.FontFamily;
            generated.FontSize = working.FontSize;
            generated.Corners = working.Corners;
            generated.Density = working.Density;
            generated.TabOpacity = working.TabOpacity;
            generated.Glow = working.Glow;
            generated.FrameGradient = working.FrameGradient;
            working = generated;
            LoadBoxes();
        };
        save.Click += (_, _) => window.DialogResult = true;
        LoadBoxes();
        return window.ShowDialog() == true ? working : null;
    }

    private static UIElement BuildPreview(Theme theme)
    {
        Brush B(string hex) => new SolidColorBrush(ThemeManager.Parse(hex));
        var stack = new StackPanel { Background = B(theme.PageBackground) };
        var frame = new Border { Background = ThemeManager.PreviewFrame(theme), Height = 34, Padding = new Thickness(8, 6, 8, 0) };
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        var tab = new Border
        {
            Background = ThemeManager.PreviewActiveTab(theme),
            BorderBrush = B(theme.Accent),
            BorderThickness = new Thickness(0, 0, 0, theme.TabOpacity < Theme.MaxTabOpacity ? 2 : 0),
            Width = 120,
            CornerRadius = new CornerRadius(8, 8, 0, 0),
            Padding = new Thickness(10, 4, 10, 4),
            Effect = theme.Glow ? new System.Windows.Media.Effects.DropShadowEffect { Color = ThemeManager.Parse(theme.Accent), ShadowDepth = 0, BlurRadius = 14, Opacity = 0.9 } : null,
        };
        tab.Child = new TextBlock { Text = "Active tab", Foreground = B(theme.Glow ? theme.Accent : theme.Text), FontSize = 12 };
        tabs.Children.Add(tab);
        tabs.Children.Add(new Border { Width = 110, Padding = new Thickness(10, 4, 10, 4), Child = new TextBlock { Text = "Other tab", Foreground = B(theme.TextMuted), FontSize = 12 } });
        frame.Child = tabs;
        stack.Children.Add(frame);
        var toolbar = new Border { Background = B(theme.Surface), Padding = new Thickness(8) };
        var address = new Border { Background = B(theme.SurfaceAlt), CornerRadius = new CornerRadius(14), Padding = new Thickness(12, 5, 12, 5) };
        address.Child = new TextBlock { Text = "https://www.google.com", Foreground = B(theme.TextMuted), FontSize = 12 };
        toolbar.Child = address;
        stack.Children.Add(toolbar);
        var body = new StackPanel { Margin = new Thickness(14) };
        body.Children.Add(new TextBlock { Text = "Preview", Foreground = B(theme.Text), FontSize = 18, FontWeight = FontWeights.SemiBold });
        body.Children.Add(new TextBlock { Text = "Secondary text looks like this.", Foreground = B(theme.TextMuted), Margin = new Thickness(0, 4, 0, 10) });
        var button = new Border { Background = B(theme.Accent), CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Left };
        button.Child = new TextBlock { Text = "Accent button", Foreground = B(theme.AccentText), FontWeight = FontWeights.SemiBold };
        body.Children.Add(button);
        var states = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        foreach (var (label, color) in new[] { ("Danger", theme.Danger), ("Success", theme.Success), ("Warning", theme.Warning) })
        {
            states.Children.Add(new TextBlock { Text = label, Foreground = B(color), Margin = new Thickness(0, 0, 12, 0) });
        }

        body.Children.Add(states);
        var card = new Border { Background = B(theme.SurfaceAlt), BorderBrush = B(theme.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10), Margin = new Thickness(0, 12, 0, 0) };
        card.Child = new TextBlock { Text = "Card / input surface", Foreground = B(theme.Text) };
        body.Children.Add(card);
        stack.Children.Add(body);
        return stack;
    }
}

/// <summary>Cookie manager: cookies per site for the current profile, with deletion.</summary>
public static class CookieManagerWindow
{
    public static async void Show(Window owner, MainWindow browser)
    {
        var core = browser.Tabs.Select(t => t.WebView.LiveCore()).FirstOrDefault(c => c != null);
        if (core is null)
        {
            Dialogs.Info(owner, "Cookies", "Open a web page in this window first; the browser engine is needed to read cookies.");
            return;
        }

        var window = new Window
        {
            Title = $"Cookies - {browser.Context.Info.Name}" + (browser.IsPrivate ? " (private window)" : string.Empty),
            Width = 720,
            Height = 560,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Style = (Style)Application.Current.FindResource("ThemedWindow"),
        };
        Dialogs.PrepareSecondaryWindow(window, owner);
        var dock = new DockPanel { Margin = new Thickness(16) };
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var search = new TextBox { Width = 260, ToolTip = "Filter by site" };
        var summary = new TextBlock { Style = (Style)Application.Current.FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        var deleteAll = new Button { Content = "Delete all cookies", Style = (Style)Application.Current.FindResource("DangerButton") };
        var deleteSelected = new Button { Content = "Delete selected site", Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(deleteAll, Dock.Right);
        DockPanel.SetDock(deleteSelected, Dock.Right);
        top.Children.Add(deleteAll);
        top.Children.Add(deleteSelected);
        top.Children.Add(search);
        top.Children.Add(summary);
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        var list = new ListBox();
        dock.Children.Add(list);
        window.Content = dock;

        List<Microsoft.Web.WebView2.Core.CoreWebView2Cookie> cookies = new();
        async Task Reload()
        {
            cookies = await core.CookieManager.GetCookiesAsync(string.Empty);
            var filter = search.Text.Trim();
            var groups = cookies.GroupBy(c => c.Domain.TrimStart('.'))
                .Where(g => filter.Length == 0 || g.Key.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .OrderBy(g => g.Key)
                .Select(g => new LinkItem(Glyphs.Globe, g.Key, $"{g.Count()} cookie(s)" + (g.Any(c => c.IsSecure) ? " · secure" : string.Empty), null, g.Key))
                .ToList();
            list.ItemsSource = groups;
            summary.Text = $"{cookies.Count} cookies from {cookies.Select(c => c.Domain.TrimStart('.')).Distinct().Count()} sites";
        }

        var template = (DataTemplate)System.Windows.Markup.XamlReader.Parse("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <StackPanel><TextBlock Text="{Binding Title}"/><TextBlock Text="{Binding Detail}" Foreground="{DynamicResource TextMutedBrush}"/></StackPanel>
            </DataTemplate>
            """);
        list.ItemTemplate = template;
        search.TextChanged += async (_, _) => await Reload();
        deleteSelected.Click += async (_, _) =>
        {
            if (list.SelectedItem is LinkItem { Tag: string domain })
            {
                foreach (var cookie in cookies.Where(c => c.Domain.TrimStart('.') == domain))
                {
                    core.CookieManager.DeleteCookie(cookie);
                }

                await Reload();
            }
        };
        deleteAll.Click += async (_, _) =>
        {
            if (Dialogs.Confirm(window, "Delete all cookies?", "You will be signed out of most websites in this profile.", "Delete all", danger: true))
            {
                core.CookieManager.DeleteAllCookies();
                await Reload();
            }
        };
        window.Show();
        await Reload();
    }
}
