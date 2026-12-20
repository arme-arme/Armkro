using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Armchro.App.Infrastructure;
using Armchro.App.Services;
using Armchro.Core;
using Armchro.Core.Data;
using Armchro.Core.Logging;
using Armchro.Core.Navigation;
using Armchro.Core.Platform;
using Armchro.Core.Privacy;
using Armchro.Core.Security;
using Armchro.Core.Settings;
using Armchro.Core.Themes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Armchro.App.Windows;

public sealed record Choice(int Value, string Label);

public partial class SettingsWindow : Window
{
    private readonly MainWindow _owner;
    private readonly ProfileContext _context;
    private readonly DispatcherTimer _saveTimer;
    private bool _loading;

    public SettingsWindow(MainWindow owner)
    {
        _owner = owner;
        _context = owner.Context;
        InitializeComponent();
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            Save();
        };
        AddHandler(Binding.SourceUpdatedEvent, new EventHandler<DataTransferEventArgs>((_, _) => ScheduleSave()));
        Closed += (_, _) =>
        {
            if (_saveTimer.IsEnabled)
            {
                _saveTimer.Stop();
                Save();
            }

            App.Services.Filters.StatusChanged -= OnFilterStatusChanged;
            App.Services.Updates.Changed -= OnUpdateChanged;
        };
        App.Services.Filters.StatusChanged += OnFilterStatusChanged;
        App.Services.Updates.Changed += OnUpdateChanged;

        PopulateStaticChoices();
        LoadAll();
        Nav.SelectedIndex = 0;
    }

    private BrowserSettings Settings => _context.Settings;

    public void ShowSection(string? section)
    {
        var item = Nav.Items.OfType<ListBoxItem>().FirstOrDefault(i => (string)i.Tag == section) ?? Nav.Items.OfType<ListBoxItem>().First();
        Nav.SelectedItem = item;
        Activate();
    }

    private void ScheduleSave()
    {
        if (_loading)
        {
            return;
        }

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void Save()
    {
        try
        {
            _context.SaveSettings();
        }
        catch (Exception ex)
        {
            Log.Error("Settings could not be saved.", ex);
            Dialogs.Error(this, "Settings could not be saved", ex.Message);
        }
    }

    private void PopulateStaticChoices()
    {
        FontBox.ItemsSource = Fonts.SystemFontFamilies.Select(f => f.Source).Append("Segoe UI Variable Text, Segoe UI").Distinct().OrderBy(f => f).ToList();
        FontSizeBox.ItemsSource = new double[] { 11, 12, 13, 14, 15, 16, 18 };
        CornersBox.ItemsSource = Enum.GetValues<CornerStyle>().Select(c => c switch
        {
            CornerStyle.Square => "Square corners",
            CornerStyle.Slight => "Slightly rounded",
            _ => "Rounded",
        }).ToList();
        DensityBox.ItemsSource = new[] { "Compact", "Normal", "Comfortable" };
        ColumnsBox.ItemsSource = Enumerable.Range(3, 6).ToList();
        TopSitesBox.ItemsSource = new[] { 4, 6, 8, 10, 12, 16 };
        SleepBox.ItemsSource = new[]
        {
            new Choice(5, "5 minutes"), new Choice(10, "10 minutes"), new Choice(15, "15 minutes"), new Choice(30, "30 minutes"),
            new Choice(60, "1 hour"), new Choice(120, "2 hours"), new Choice(240, "4 hours"),
        };
        UnloadBox.ItemsSource = new[]
        {
            new Choice(0, "Never"), new Choice(30, "After 30 minutes"), new Choice(60, "After 1 hour"), new Choice(120, "After 2 hours"),
            new Choice(240, "After 4 hours"), new Choice(480, "After 8 hours"), new Choice(1440, "After 1 day"),
        };
    }

    private void LoadAll()
    {
        _loading = true;
        try
        {
            DataContext = null;
            DataContext = Settings;
            EngineBox.ItemsSource = SearchEngines.All(Settings.Search).ToList();
            EngineBox.SelectedValue = SearchEngines.Resolve(Settings.Search).Id;
            CustomEnginesList.ItemsSource = Settings.Search.CustomEngines.ToList();
            AllowList.ItemsSource = Settings.Privacy.AllowlistedSites.ToList();
            NeverSleepList.ItemsSource = Settings.Performance.NeverSleepSites.ToList();
            CustomRulesBox.Text = Settings.Privacy.CustomRules;
            UpdateCustomRulesStatus();
            HardwareAccelerationBox.IsChecked = App.Services.Settings.HardwareAcceleration;
            GpuInterfaceBox.IsChecked = App.Services.Settings.GpuInterfaceRendering;
            StartWithWindowsBox.IsChecked = StartupRegistration.IsEnabled();
            PickerBox.IsChecked = App.Services.Settings.ShowProfilePickerOnStartup;
            DefenderStatus.Text = DefenderScanner.IsAvailable
                ? "Microsoft Defender was found on this PC."
                : "Microsoft Defender was not found (another antivirus may be installed). Downloads will be marked as not scanned.";
            CurrentProfileText.Text = $"Current profile: {_context.Info.Name}";
            UpdateDownloadFolderText();
            UpdateBackgroundText();
            UpdateBackupText();
            BuildThemeCards();
            LoadThemeOptions();
            BuildFilterLists();
            VersionText.Text = $"Version {App.Version} (build {UpdateService.BuildId.Split("+src.")[^1]})";
            ShowUpdateState();
            string engineVersion;
            try
            {
                engineVersion = CoreWebView2Environment.GetAvailableBrowserVersionString();
            }
            catch
            {
                engineVersion = "not found";
            }

            AboutDetails.Text =
                $"Browser engine: Microsoft Edge WebView2 {engineVersion} (Chromium)\n" +
                $".NET runtime: {Environment.Version}\n" +
                $"Windows: {Environment.OSVersion.VersionString}\n" +
                $"Data folder: {AppPaths.Root}\n\n" +
                "Armchro never collects or sends your browsing history or personal data. Network requests made by the browser itself: " +
                "filter-list updates (from the list publishers), a check for Armchro updates on GitHub every six hours (with the GitHub account signed in on this PC; switch it off above) and, only if you turn them on, search suggestions.";
        }
        finally
        {
            _loading = false;
        }
    }

    // ------------------------------------------------------------------ navigation

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Nav.SelectedItem is not ListBoxItem { Tag: string tag })
        {
            return;
        }

        SearchBox.Text = string.Empty;
        foreach (var section in Sections())
        {
            section.Visibility = ((string)section.Tag).StartsWith(tag, StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;
        }

        Scroller.ScrollToTop();
    }

    private IEnumerable<StackPanel> Sections() =>
    [
        GeneralSection, SearchSection, AppearanceSection, NewTabSection, PrivacySection, SecuritySection,
        PerformanceSection, DownloadsSection, ProfilesSection, BackupSection, AboutSection,
    ];

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var term = SearchBox.Text.Trim();
        if (term.Length == 0)
        {
            Nav_SelectionChanged(Nav, null!);
            return;
        }

        foreach (var section in Sections())
        {
            var haystack = (string)section.Tag + " " + string.Join(' ', TextOf(section));
            section.Visibility = haystack.Contains(term, StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static IEnumerable<string> TextOf(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            switch (child)
            {
                case TextBlock t:
                    yield return t.Text;
                    break;
                case ContentControl { Content: string s }:
                    yield return s;
                    break;
            }

            foreach (var text in TextOf(child))
            {
                yield return text;
            }
        }
    }

    // ------------------------------------------------------------------ general

    private void HomepageBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var interpreted = Omnibox.Interpret(HomepageBox.Text);
        if (interpreted.Kind == OmniboxKind.Url)
        {
            HomepageError.Visibility = Visibility.Collapsed;
            if (Settings.General.HomepageUrl != interpreted.Value)
            {
                Settings.General.HomepageUrl = interpreted.Value;
                HomepageBox.Text = interpreted.Value;
                ScheduleSave();
            }
        }
        else
        {
            HomepageError.Text = "Enter a web address such as https://www.google.com";
            HomepageError.Visibility = Visibility.Visible;
        }
    }

    private void UseGoogleHome_Click(object sender, RoutedEventArgs e)
    {
        Settings.General.HomepageUrl = GeneralSettings.DefaultHomepage;
        HomepageBox.Text = GeneralSettings.DefaultHomepage;
        HomepageError.Visibility = Visibility.Collapsed;
        ScheduleSave();
    }

    // ------------------------------------------------------------------ search

    private void AddEngine_Click(object sender, RoutedEventArgs e)
    {
        var name = CustomEngineName.Text.Trim();
        var url = CustomEngineUrl.Text.Trim();
        if (name.Length == 0 || !SearchEngines.IsValidTemplate(url))
        {
            Dialogs.Error(this, "Invalid search engine", "Enter a name and an http(s) URL containing %s where the search terms go.");
            return;
        }

        Settings.Search.CustomEngines.Add(new CustomSearchEngine { Name = name, QueryUrl = url });
        CustomEngineName.Text = CustomEngineUrl.Text = string.Empty;
        Save();
        LoadAll();
    }

    private void RemoveEngine_Click(object sender, RoutedEventArgs e)
    {
        if (CustomEnginesList.SelectedItem is CustomSearchEngine engine)
        {
            Settings.Search.CustomEngines.RemoveAll(c => c.Id == engine.Id);
            if (Settings.Search.EngineId == engine.Id)
            {
                Settings.Search.EngineId = SearchEngines.DefaultId;
            }

            Save();
            LoadAll();
        }
    }

    // ------------------------------------------------------------------ themes

    private void BuildThemeCards()
    {
        ThemeCards.Children.Clear();
        var current = _context.Theme.Id;
        foreach (var theme in ThemePresets.All.Concat(Settings.Appearance.CustomThemes.Where(t => t.Validate().Count == 0)))
        {
            ThemeCards.Children.Add(ThemeCard(theme, theme.Id == current));
        }
    }

    private Border ThemeCard(Theme theme, bool selected)
    {
        Brush B(string hex) => new SolidColorBrush(Theming.ThemeManager.Parse(hex));
        var preview = new Grid { Height = 54 };
        preview.RowDefinitions.Add(new RowDefinition { Height = new GridLength(14) });
        preview.RowDefinitions.Add(new RowDefinition());
        var frame = new Border { Background = Theming.ThemeManager.PreviewFrame(theme) };
        var body = new Border { Background = B(theme.PageBackground) };
        Grid.SetRow(body, 1);
        var tab = new Border
        {
            Background = Theming.ThemeManager.PreviewActiveTab(theme),
            BorderBrush = B(theme.Accent),
            BorderThickness = new Thickness(0, 0, 0, theme.TabOpacity < Theme.MaxTabOpacity ? 2 : 0),
            Width = 36,
            Height = 10,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(6, 0, 0, 0),
            CornerRadius = new CornerRadius(3, 3, 0, 0),
            Effect = theme.Glow ? new System.Windows.Media.Effects.DropShadowEffect { Color = Theming.ThemeManager.Parse(theme.Accent), ShadowDepth = 0, BlurRadius = 8, Opacity = 0.9 } : null,
        };
        var bar = new Border { Background = B(theme.SurfaceAlt), Height = 8, Margin = new Thickness(6, 6, 6, 0), VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(4) };
        Grid.SetRow(bar, 1);
        var dot = new Border { Background = B(theme.Accent), Width = 14, Height = 14, CornerRadius = new CornerRadius(7), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 8, 8) };
        Grid.SetRow(dot, 1);
        preview.Children.Add(frame);
        preview.Children.Add(tab);
        preview.Children.Add(body);
        preview.Children.Add(bar);
        preview.Children.Add(dot);
        var stack = new StackPanel();
        stack.Children.Add(new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = preview });
        stack.Children.Add(new TextBlock { Text = theme.Name, Margin = new Thickness(2, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        var card = new Border
        {
            Width = 132,
            Padding = new Thickness(6),
            Margin = new Thickness(0, 0, 10, 10),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(2),
            BorderBrush = selected ? Dialogs.Brush(this, "AccentBrush") : Brushes.Transparent,
            Background = Dialogs.Brush(this, "SurfaceAltBrush"),
            Cursor = Cursors.Hand,
            Child = stack,
            ToolTip = theme.Name,
        };
        card.MouseLeftButtonUp += (_, _) =>
        {
            Settings.Appearance.ThemeId = theme.Id;
            Save();
            BuildThemeCards();
            LoadThemeOptions();
        };
        return card;
    }

    private void LoadThemeOptions()
    {
        var wasLoading = _loading;
        _loading = true;
        var theme = _context.Theme;
        FontBox.SelectedItem = FontBox.Items.OfType<string>().FirstOrDefault(f => f == theme.FontFamily) ?? theme.FontFamily;
        if (FontBox.SelectedItem is null)
        {
            FontBox.Text = theme.FontFamily;
        }

        FontSizeBox.SelectedItem = FontSizeBox.Items.OfType<double>().OrderBy(s => Math.Abs(s - theme.FontSize)).First();
        CornersBox.SelectedIndex = (int)theme.Corners;
        DensityBox.SelectedIndex = (int)theme.Density;
        TabOpacitySlider.Value = theme.TabOpacity;
        TabOpacityText.Text = Theme.DescribeTabOpacity(theme.TabOpacity);
        GlowBox.IsChecked = theme.Glow;
        _loading = wasLoading;
    }

    private void TabLook_Changed(object sender, RoutedEventArgs e)
    {
        if (TabOpacityText is null || GlowBox is null)
        {
            return;
        }

        var opacity = (int)Math.Round(TabOpacitySlider.Value);
        TabOpacityText.Text = Theme.DescribeTabOpacity(opacity);
        if (_loading || !IsLoaded)
        {
            return;
        }

        var current = _context.Theme;
        var glow = GlowBox.IsChecked == true;
        if (opacity == current.TabOpacity && glow == current.Glow)
        {
            return;
        }

        var theme = EditableTheme();
        theme.TabOpacity = opacity;
        theme.Glow = glow;
        Save();
        BuildThemeCards();
    }

    /// <summary>The theme being edited: custom themes directly, built-in themes through a personal copy.</summary>
    private Theme EditableTheme()
    {
        var current = _context.Theme;
        if (!ThemePresets.IsPreset(current.Id))
        {
            return current;
        }

        var copy = current.Copy("custom-" + Guid.NewGuid().ToString("N")[..8], current.Name + " (custom)");
        Settings.Appearance.CustomThemes.Add(copy);
        Settings.Appearance.ThemeId = copy.Id;
        return copy;
    }

    private void ThemeOption_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !IsLoaded)
        {
            return;
        }

        var current = _context.Theme;
        var font = FontBox.SelectedItem as string ?? current.FontFamily;
        var size = FontSizeBox.SelectedItem is double d ? d : current.FontSize;
        var corners = CornersBox.SelectedIndex >= 0 ? (CornerStyle)CornersBox.SelectedIndex : current.Corners;
        var density = DensityBox.SelectedIndex >= 0 ? (InterfaceDensity)DensityBox.SelectedIndex : current.Density;
        if (font == current.FontFamily && Math.Abs(size - current.FontSize) < 0.01 && corners == current.Corners && density == current.Density)
        {
            return;
        }

        var theme = EditableTheme();
        theme.FontFamily = font;
        theme.FontSize = size;
        theme.Corners = corners;
        theme.Density = density;
        Save();
        BuildThemeCards();
    }

    private void CreateTheme_Click(object sender, RoutedEventArgs e)
    {
        var created = ThemeEditorWindow.Show(this, null);
        if (created is null)
        {
            return;
        }

        created.Id = "custom-" + Guid.NewGuid().ToString("N")[..8];
        Settings.Appearance.CustomThemes.Add(created);
        Settings.Appearance.ThemeId = created.Id;
        Save();
        BuildThemeCards();
        LoadThemeOptions();
    }

    private void EditTheme_Click(object sender, RoutedEventArgs e)
    {
        var theme = EditableTheme();
        var edited = ThemeEditorWindow.Show(this, theme);
        if (edited is null)
        {
            Save();
            BuildThemeCards();
            return;
        }

        var index = Settings.Appearance.CustomThemes.FindIndex(t => t.Id == theme.Id);
        edited.Id = theme.Id;
        Settings.Appearance.CustomThemes[index] = edited;
        Save();
        BuildThemeCards();
        LoadThemeOptions();
    }

    private void DeleteTheme_Click(object sender, RoutedEventArgs e)
    {
        var current = _context.Theme;
        if (ThemePresets.IsPreset(current.Id))
        {
            Dialogs.Info(this, "Built-in theme", "Built-in themes can't be deleted. Select one of your custom themes first.");
            return;
        }

        if (!Dialogs.Confirm(this, "Delete theme?", $"Delete the theme \"{current.Name}\"?", "Delete", danger: true))
        {
            return;
        }

        Settings.Appearance.CustomThemes.RemoveAll(t => t.Id == current.Id);
        Settings.Appearance.ThemeId = ThemePresets.DefaultId;
        Save();
        BuildThemeCards();
        LoadThemeOptions();
    }

    private void ImportTheme_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Import theme", Filter = "Armchro theme (*.json)|*.json|All files|*.*" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var info = new FileInfo(dialog.FileName);
            if (info.Length > 256 * 1024)
            {
                throw new FormatException("The file is too large to be a theme.");
            }

            var theme = Theme.FromJson(File.ReadAllText(dialog.FileName));
            theme.Id = "custom-" + Guid.NewGuid().ToString("N")[..8];
            Settings.Appearance.CustomThemes.Add(theme);
            Settings.Appearance.ThemeId = theme.Id;
            Save();
            BuildThemeCards();
            LoadThemeOptions();
        }
        catch (Exception ex) when (ex is FormatException or IOException)
        {
            Dialogs.Error(this, "This theme can't be imported", ex.Message);
        }
    }

    private void ExportTheme_Click(object sender, RoutedEventArgs e)
    {
        var theme = _context.Theme;
        var dialog = new SaveFileDialog
        {
            Title = "Export theme",
            FileName = string.Concat(theme.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".json",
            Filter = "Armchro theme (*.json)|*.json",
        };
        if (dialog.ShowDialog(this) == true)
        {
            File.WriteAllText(dialog.FileName, theme.ToJson());
        }
    }

    // ------------------------------------------------------------------ new tab page

    private void UpdateBackgroundText()
        => BackgroundName.Text = Settings.NewTabPage.BackgroundImage is { Length: > 0 } ? "Custom image selected" : "Theme colour";

    private void ChooseBackground_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choose a background image", Filter = "Images|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.gif" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var info = new FileInfo(dialog.FileName);
        if (info.Length > 25 * 1024 * 1024)
        {
            Dialogs.Error(this, "Image too large", "Please choose an image smaller than 25 MB.");
            return;
        }

        var extension = info.Extension.ToLowerInvariant();
        var name = $"background-{Guid.NewGuid():N}{extension}";
        try
        {
            File.Copy(dialog.FileName, Path.Combine(_context.WebDirectory, name));
            RemoveBackgroundFile();
            Settings.NewTabPage.BackgroundImage = name;
            Save();
            UpdateBackgroundText();
        }
        catch (Exception ex)
        {
            Dialogs.Error(this, "The image could not be used", ex.Message);
        }
    }

    private void RemoveBackground_Click(object sender, RoutedEventArgs e)
    {
        RemoveBackgroundFile();
        Settings.NewTabPage.BackgroundImage = null;
        Save();
        UpdateBackgroundText();
    }

    private void RemoveBackgroundFile()
    {
        if (Settings.NewTabPage.BackgroundImage is { Length: > 0 } old && old.StartsWith("background-", StringComparison.Ordinal))
        {
            try
            {
                File.Delete(Path.Combine(_context.WebDirectory, old));
            }
            catch
            {
                // ignore
            }
        }
    }

    private void RestoreTopSites_Click(object sender, RoutedEventArgs e)
    {
        Settings.NewTabPage.HiddenTopSites.Clear();
        Save();
    }

    // ------------------------------------------------------------------ privacy

    private void AddAllowed_Click(object sender, RoutedEventArgs e)
    {
        if (DomainUtils.NormalizeSiteInput(AllowSiteBox.Text) is { } site && !Settings.Privacy.AllowlistedSites.Contains(site))
        {
            Settings.Privacy.AllowlistedSites.Add(site);
            AllowSiteBox.Text = string.Empty;
            Save();
            AllowList.ItemsSource = Settings.Privacy.AllowlistedSites.ToList();
        }
    }

    private void RemoveAllowed_Click(object sender, RoutedEventArgs e)
    {
        if (AllowList.SelectedItem is string site)
        {
            Settings.Privacy.AllowlistedSites.Remove(site);
            Save();
            AllowList.ItemsSource = Settings.Privacy.AllowlistedSites.ToList();
        }
    }

    private void CustomRules_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (CustomRulesBox.Text != Settings.Privacy.CustomRules)
        {
            Settings.Privacy.CustomRules = CustomRulesBox.Text;
            Save();
            UpdateCustomRulesStatus();
        }
    }

    private void UpdateCustomRulesStatus()
    {
        var engine = _context.CustomEngine;
        CustomRulesStatus.Text = string.IsNullOrWhiteSpace(Settings.Privacy.CustomRules)
            ? string.Empty
            : $"{engine.NetworkRuleCount} blocking rule(s), {engine.CosmeticRuleCount} element-hiding rule(s)" +
              (engine.UnsupportedRuleCount > 0 ? $", {engine.UnsupportedRuleCount} line(s) not supported" : string.Empty) + ".";
    }

    private void OnFilterStatusChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(BuildFilterLists);

    private void BuildFilterLists()
    {
        var manager = App.Services.Filters;
        FilterLists.Items.Clear();
        foreach (var list in manager.Subscriptions)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var enabled = new CheckBox { IsChecked = list.Enabled, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
            var target = list;
            enabled.Click += async (_, _) =>
            {
                target.Enabled = enabled.IsChecked == true;
                App.Services.SaveAppSettings();
                if (target.Enabled && !manager.HasCache(target))
                {
                    await App.Services.UpdateFilterListsAsync(force: false);
                }

                await manager.RebuildAsync();
                BuildFilterLists();
            };
            DockPanel.SetDock(enabled, Dock.Left);
            row.Children.Add(enabled);
            if (list.IsUserAdded)
            {
                var remove = new Button { Content = "Remove", VerticalAlignment = VerticalAlignment.Top };
                remove.Click += async (_, _) =>
                {
                    manager.RemoveList(target);
                    await manager.RebuildAsync();
                    BuildFilterLists();
                };
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
            }

            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = $"{list.Name}  ·  {list.Category.DisplayName()}", FontWeight = FontWeights.SemiBold });
            string status;
            if (list.IsBuiltIn)
            {
                status = $"Built in · {list.RuleCount} rules";
            }
            else if (!manager.HasCache(list))
            {
                status = list.Enabled ? "Not downloaded yet" : "Disabled";
            }
            else
            {
                status = $"{list.RuleCount} rules · updated {list.LastUpdated?.LocalDateTime:g}";
            }

            if (list.LastError != null)
            {
                status += " · last update failed: " + list.LastError;
            }

            text.Children.Add(new TextBlock { Text = status, Style = (Style)FindResource("Muted") });
            row.Children.Add(text);
            FilterLists.Items.Add(row);
        }

        var engine = manager.Engine;
        ListsStatus.Text = manager.IsUpdating
            ? "Updating…"
            : $"Active: {engine.NetworkRuleCount:N0} blocking and {engine.CosmeticRuleCount:N0} element-hiding rules";
        UpdateListsButton.IsEnabled = !manager.IsUpdating;
    }

    private async void UpdateLists_Click(object sender, RoutedEventArgs e)
    {
        UpdateListsButton.IsEnabled = false;
        ListsStatus.Text = "Updating…";
        var updated = await App.Services.UpdateFilterListsAsync(force: true);
        BuildFilterLists();
        ListsStatus.Text = $"{updated} list(s) updated. " + ListsStatus.Text;
    }

    private async void AddList_Click(object sender, RoutedEventArgs e)
    {
        var url = Dialogs.Prompt(this, "Add a filter list", "List address (https://…). Adblock Plus, hosts-file and plain domain formats are supported.", "https://", "Next");
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        var name = Dialogs.Prompt(this, "Add a filter list", "Name for this list:", DomainUtils.GetHost(url) ?? "Custom list", "Add");
        if (name is null)
        {
            return;
        }

        try
        {
            App.Services.Filters.AddCustomList(name, url.Trim(), FilterCategory.Ads);
            BuildFilterLists();
            await App.Services.UpdateFilterListsAsync(force: false);
            BuildFilterLists();
        }
        catch (ArgumentException ex)
        {
            Dialogs.Error(this, "This list can't be added", ex.Message);
        }
    }

    private void ManageCookies_Click(object sender, RoutedEventArgs e) => CookieManagerWindow.Show(this, _owner);

    private void ClearData_Click(object sender, RoutedEventArgs e) => _ = ClearBrowsingDataDialog.ShowAsync(this, _owner);

    private void PrivacyDashboard_Click(object sender, RoutedEventArgs e) => _owner.OpenPrivacyDashboard();

    // ------------------------------------------------------------------ security / performance / system

    private void SecurityCenter_Click(object sender, RoutedEventArgs e) => _owner.OpenSecurityCenter();

    private void PerformanceManager_Click(object sender, RoutedEventArgs e) => _owner.OpenPerformanceManager();

    private void AddNeverSleep_Click(object sender, RoutedEventArgs e)
    {
        if (DomainUtils.NormalizeSiteInput(NeverSleepBox.Text) is { } site && !Settings.Performance.NeverSleepSites.Contains(site))
        {
            Settings.Performance.NeverSleepSites.Add(site);
            NeverSleepBox.Text = string.Empty;
            Save();
            NeverSleepList.ItemsSource = Settings.Performance.NeverSleepSites.ToList();
        }
    }

    private void RemoveNeverSleep_Click(object sender, RoutedEventArgs e)
    {
        if (NeverSleepList.SelectedItem is string site)
        {
            Settings.Performance.NeverSleepSites.Remove(site);
            Save();
            NeverSleepList.ItemsSource = Settings.Performance.NeverSleepSites.ToList();
        }
    }

    private void HardwareAcceleration_Click(object sender, RoutedEventArgs e)
    {
        App.Services.Settings.HardwareAcceleration = HardwareAccelerationBox.IsChecked == true;
        App.Services.SaveAppSettings();
    }

    private void GpuInterface_Click(object sender, RoutedEventArgs e)
    {
        App.Services.Settings.GpuInterfaceRendering = GpuInterfaceBox.IsChecked == true;
        App.Services.SaveAppSettings();
    }

    private void StartWithWindows_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            StartupRegistration.SetEnabled(StartWithWindowsBox.IsChecked == true, App.ExecutablePath);
            App.Services.Settings.StartWithWindows = StartWithWindowsBox.IsChecked == true;
            App.Services.SaveAppSettings();
        }
        catch (Exception ex)
        {
            StartWithWindowsBox.IsChecked = StartupRegistration.IsEnabled();
            Dialogs.Error(this, "Startup setting not changed", ex.Message);
        }
    }

    // ------------------------------------------------------------------ downloads

    private void UpdateDownloadFolderText()
        => DownloadFolderText.Text = Settings.Downloads.Folder is { Length: > 0 } f ? f : AppPaths.DefaultDownloadsFolder + " (Windows Downloads folder)";

    private void ChangeDownloadFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose the download folder", InitialDirectory = Settings.Downloads.Folder ?? AppPaths.DefaultDownloadsFolder };
        if (dialog.ShowDialog(this) == true)
        {
            Settings.Downloads.Folder = dialog.FolderName;
            Save();
            UpdateDownloadFolderText();
        }
    }

    private void ResetDownloadFolder_Click(object sender, RoutedEventArgs e)
    {
        Settings.Downloads.Folder = null;
        Save();
        UpdateDownloadFolderText();
    }

    // ------------------------------------------------------------------ profiles

    private void EditProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfileEditorWindow.Edit(this, App.Services.Profiles, _context.Info))
        {
            CurrentProfileText.Text = $"Current profile: {_context.Info.Name}";
        }
    }

    private void ManageProfiles_Click(object sender, RoutedEventArgs e) => _owner.OpenProfileManager();

    private void Picker_Click(object sender, RoutedEventArgs e)
    {
        App.Services.Settings.ShowProfilePickerOnStartup = PickerBox.IsChecked == true;
        App.Services.SaveAppSettings();
    }

    // ------------------------------------------------------------------ backup

    private void UpdateBackupText()
    {
        var latest = Directory.Exists(_context.Db.BackupDirectory)
            ? Directory.GetFiles(_context.Db.BackupDirectory, "profile-*.db").OrderByDescending(f => f).FirstOrDefault()
            : null;
        DbBackupText.Text = (latest is null ? "No backup yet." : $"Latest backup: {File.GetLastWriteTime(latest):g}.") +
                            " Armchro backs up this profile's database (history, bookmarks, downloads, permissions) once a day and keeps the last five; " +
                            "a damaged database is restored from the newest backup automatically.";
    }

    private void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export settings backup",
            FileName = $"armchro-{_context.Info.Name}-{DateTime.Now:yyyy-MM-dd}.zip",
            Filter = "Armchro backup (*.zip)|*.zip",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            BackupService.Export(dialog.FileName, _context.Info.Name, Settings, _context.Db.Bookmarks, App.Version);
            Dialogs.Info(this, "Backup saved", "Settings and bookmarks were saved to " + dialog.FileName);
        }
        catch (Exception ex)
        {
            Dialogs.Error(this, "Backup failed", ex.Message);
        }
    }

    private void ImportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Restore settings backup", Filter = "Armchro backup (*.zip)|*.zip" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var contents = BackupService.Read(dialog.FileName);
            if (!Dialogs.Confirm(this, "Restore this backup?",
                    $"Backup of profile \"{contents.Manifest.ProfileName}\" from {contents.Manifest.Created:g}.\n\n" +
                    "This profile's settings will be replaced and the backup's bookmarks will be added to your bookmarks.", "Restore"))
            {
                return;
            }

            // A backup can come from anywhere: never let it weaken protection without saying what changes.
            var weaker = RestoreSafety.WeakerChanges(Settings, contents.Settings);
            if (weaker.Count > 0
                && !Dialogs.Confirm(this, "This backup weakens your protection",
                    "Restoring it as it is would make these changes:\n\n- " + string.Join("\n- ", weaker) +
                    "\n\nChoose \"Apply these too\" only if you made this backup yourself and want these settings. " +
                    "Otherwise Armchro restores everything else and keeps your current values for these.", "Apply these too"))
            {
                RestoreSafety.KeepProtections(Settings, contents.Settings);
            }

            _context.ReplaceSettings(contents.Settings);
            var count = contents.BookmarksHtml is { } html ? BookmarkHtml.Import(_context.Db.Bookmarks, html, $"Restored {DateTime.Now:d}") : 0;
            LoadAll();
            Dialogs.Info(this, "Backup restored", $"Settings restored and {count} bookmark(s) added.");
        }
        catch (InvalidDataException ex)
        {
            Dialogs.Error(this, "This backup can't be restored", ex.Message);
        }
        catch (Exception ex)
        {
            Log.Warn("Backup restore failed.", ex);
            Dialogs.Error(this, "This backup can't be restored", ex.Message);
        }
    }

    private void BackupNow_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _context.Db.Backup();
            UpdateBackupText();
        }
        catch (Exception ex)
        {
            Dialogs.Error(this, "Backup failed", ex.Message);
        }
    }

    private void OpenProfileFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(_context.Directory);

    // ------------------------------------------------------------------ updates

    private void OnUpdateChanged(object? sender, EventArgs e) => ShowUpdateState();

    private void ShowUpdateState()
    {
        var updates = App.Services.Updates;
        UpdateStatus.Text = updates.Status;
        UpdateCheckButton.IsEnabled = updates.Phase is UpdatePhase.Idle or UpdatePhase.Ready;
        UpdateRestartButton.Visibility = updates.Phase == UpdatePhase.Ready ? Visibility.Visible : Visibility.Collapsed;
        AutomaticUpdatesBox.IsChecked = App.Services.Settings.AutomaticUpdates;
        var previous = updates.Files.PreviousBuild();
        GoBackPanel.Visibility = previous is null ? Visibility.Collapsed : Visibility.Visible;
        if (previous is { } p)
        {
            GoBackButton.Content = $"Go back to version {p.Info.Version} (replaced {p.Info.Created.LocalDateTime:d})";
            GoBackDataBox.Visibility = p.HasData ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void UpdateCheck_Click(object sender, RoutedEventArgs e) => _ = App.Services.Updates.CheckAsync();

    private void UpdateRestart_Click(object sender, RoutedEventArgs e) => _ = App.Services.Updates.RestartAsync(_owner);

    private void AutomaticUpdates_Click(object sender, RoutedEventArgs e)
    {
        App.Services.Settings.AutomaticUpdates = AutomaticUpdatesBox.IsChecked == true;
        App.Services.SaveAppSettings();
    }

    private void GoBack_Click(object sender, RoutedEventArgs e)
    {
        var restoreData = GoBackDataBox.IsVisible && GoBackDataBox.IsChecked == true;
        var message = restoreData
            ? "Armchro restarts with the previous version and your browsing data from before the update. Bookmarks, history and sign-ins from after the update are set aside for two weeks (Open data folder, Updates)."
            : "Armchro restarts with the previous version. Your tabs, bookmarks, history and settings stay as they are now.";
        if (Dialogs.Confirm(this, "Go back to the previous version?", message, "Go back", danger: restoreData))
        {
            _ = App.Services.Updates.GoBackAsync(_owner, restoreData);
        }
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e) => OpenFolder(AppPaths.LogsDir);

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e) => OpenFolder(AppPaths.Root);

    private static void OpenFolder(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("Could not open folder.", ex);
        }
    }
}
