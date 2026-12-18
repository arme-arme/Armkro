using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Armchro.App.Infrastructure;
using Armchro.Core.Data;
using Armchro.Core.Profiles;

namespace Armchro.App.Windows;

/// <summary>Read-only, selectable text (certificate details and similar).</summary>
public static class TextViewerWindow
{
    public static void Show(Window owner, string title, string text)
    {
        var window = new Window
        {
            Title = title,
            Width = 640,
            Height = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Style = (Style)Application.Current.FindResource("ThemedWindow"),
        };
        Dialogs.PrepareSecondaryWindow(window, owner);
        var dock = new DockPanel { Margin = new Thickness(16) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var copy = new Button { Content = "Copy", Margin = new Thickness(0, 0, 8, 0) };
        copy.Click += (_, _) => Clipboard.SetText(text);
        var close = new Button { Content = "Close", IsCancel = true, Style = (Style)Application.Current.FindResource("AccentButton") };
        close.Click += (_, _) => window.Close();
        buttons.Children.Add(copy);
        buttons.Children.Add(close);
        DockPanel.SetDock(buttons, Dock.Bottom);
        dock.Children.Add(buttons);
        dock.Children.Add(new TextBox
        {
            Text = text,
            IsReadOnly = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            TextWrapping = TextWrapping.NoWrap,
            VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new Thickness(10),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        });
        window.Content = dock;
        window.Show();
    }
}

/// <summary>Edit a bookmark's name, address and folder.</summary>
public static class BookmarkEditorWindow
{
    public static bool Edit(Window owner, BookmarkRepository repository, Bookmark bookmark, List<FolderChoice> folders)
    {
        var window = new Window
        {
            Title = bookmark.IsFolder ? "Edit folder" : "Edit bookmark",
            Width = 460,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Style = (Style)Application.Current.FindResource("ThemedWindow"),
        };
        Dialogs.PrepareSecondaryWindow(window, owner);
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "Name", Style = (Style)Application.Current.FindResource("Muted"), Margin = new Thickness(0, 0, 0, 4) });
        var name = new TextBox { Text = bookmark.Title, Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(name);
        TextBox? url = null;
        if (!bookmark.IsFolder)
        {
            panel.Children.Add(new TextBlock { Text = "Address", Style = (Style)Application.Current.FindResource("Muted"), Margin = new Thickness(0, 0, 0, 4) });
            url = new TextBox { Text = bookmark.Url, Margin = new Thickness(0, 0, 0, 12) };
            panel.Children.Add(url);
        }

        panel.Children.Add(new TextBlock { Text = "Folder", Style = (Style)Application.Current.FindResource("Muted"), Margin = new Thickness(0, 0, 0, 4) });
        var validFolders = folders.Where(f => f.Id != bookmark.Id).ToList();
        var folder = new ComboBox { ItemsSource = validFolders, DisplayMemberPath = "Title", Margin = new Thickness(0, 0, 0, 16) };
        folder.SelectedItem = validFolders.FirstOrDefault(f => f.Id == bookmark.ParentId);
        panel.Children.Add(folder);
        var error = new TextBlock { Foreground = Dialogs.Brush(owner, "DangerBrush"), Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var save = new Button { Content = "Save", IsDefault = true, Style = (Style)Application.Current.FindResource("AccentButton") };
        save.Click += (_, _) =>
        {
            string? newUrl = null;
            if (url != null)
            {
                var interpreted = Core.Navigation.Omnibox.Interpret(url.Text);
                if (interpreted.Kind != Core.Navigation.OmniboxKind.Url)
                {
                    error.Text = "Please enter a valid web address.";
                    error.Visibility = Visibility.Visible;
                    return;
                }

                newUrl = interpreted.Value;
            }

            try
            {
                repository.Update(bookmark.Id, string.IsNullOrWhiteSpace(name.Text) ? bookmark.Title : name.Text, newUrl);
                if (folder.SelectedItem is FolderChoice target && target.Id != bookmark.ParentId)
                {
                    repository.Move(bookmark.Id, target.Id);
                }

                window.DialogResult = true;
            }
            catch (InvalidOperationException ex)
            {
                error.Text = ex.Message;
                error.Visibility = Visibility.Visible;
            }
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        panel.Children.Add(buttons);
        window.Content = panel;
        return window.ShowDialog() == true;
    }
}

/// <summary>Create or edit a profile (name, colour, icon).</summary>
public static class ProfileEditorWindow
{
    public static ProfileInfo? Create(Window owner, ProfileManager manager)
    {
        var result = Show(owner, "Add profile", string.Empty, ProfileManager.Palette[manager.Profiles.Count % ProfileManager.Palette.Length], string.Empty);
        return result is null ? null : manager.Create(result.Value.Name, result.Value.Color, result.Value.Icon);
    }

    public static bool Edit(Window owner, ProfileManager manager, ProfileInfo profile)
    {
        var result = Show(owner, "Edit profile", profile.Name, profile.Color, profile.Icon);
        if (result is null)
        {
            return false;
        }

        manager.Update(profile.Id, result.Value.Name, result.Value.Color, result.Value.Icon);
        return true;
    }

    private static (string Name, string Color, string Icon)? Show(Window owner, string title, string name, string color, string icon)
    {
        var window = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Style = (Style)Application.Current.FindResource("ThemedWindow"),
        };
        Dialogs.PrepareSecondaryWindow(window, owner);
        var muted = (Style)Application.Current.FindResource("Muted");
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(new TextBlock
        {
            Text = "Each profile has its own cookies, sign-ins (including Google accounts), history, bookmarks and settings.",
            Style = muted,
            Margin = new Thickness(0, 0, 0, 14),
        });
        panel.Children.Add(new TextBlock { Text = "Name (for example Personal, School, Work)", Style = muted, Margin = new Thickness(0, 0, 0, 4) });
        var nameBox = new TextBox { Text = name, MaxLength = 40, Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(nameBox);
        panel.Children.Add(new TextBlock { Text = "Icon: an emoji or up to two letters (optional)", Style = muted, Margin = new Thickness(0, 0, 0, 4) });
        var iconBox = new TextBox { Text = icon, MaxLength = 4, Width = 80, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(iconBox);
        panel.Children.Add(new TextBlock { Text = "Colour", Style = muted, Margin = new Thickness(0, 0, 0, 6) });
        var swatches = new WrapPanel { Margin = new Thickness(0, 0, 0, 18) };
        var selected = color;
        var converter = new HexToBrushConverter();
        var borders = new List<Border>();
        foreach (var hex in ProfileManager.Palette)
        {
            var swatch = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Margin = new Thickness(0, 0, 8, 8),
                Background = (Brush)converter.Convert(hex, typeof(Brush), null!, System.Globalization.CultureInfo.InvariantCulture),
                BorderThickness = new Thickness(hex == selected ? 3 : 0),
                BorderBrush = Dialogs.Brush(owner, "TextBrush"),
                Cursor = Cursors.Hand,
                Tag = hex,
            };
            swatch.MouseLeftButtonUp += (_, _) =>
            {
                selected = (string)swatch.Tag;
                foreach (var b in borders)
                {
                    b.BorderThickness = new Thickness((string)b.Tag == selected ? 3 : 0);
                }
            };
            borders.Add(swatch);
            swatches.Children.Add(swatch);
        }

        panel.Children.Add(swatches);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var save = new Button { Content = "Save", IsDefault = true, Style = (Style)Application.Current.FindResource("AccentButton") };
        save.Click += (_, _) => window.DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        panel.Children.Add(buttons);
        window.Content = panel;
        window.Loaded += (_, _) => nameBox.Focus();
        return window.ShowDialog() == true ? (nameBox.Text.Trim(), selected, iconBox.Text.Trim()) : null;
    }
}

/// <summary>Startup profile picker (optional, see Settings → Profiles).</summary>
public sealed class ProfilePickerWindow : Window
{
    public ProfilePickerWindow(ProfileManager manager)
    {
        Title = "Armchro - choose a profile";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Style = (Style)Application.Current.FindResource("ThemedWindow");
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/armchro.ico"));
        SourceInitialized += (_, _) => NativeMethods.SetDarkTitleBar(this, true);
        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = "Who's browsing?", FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 16) });
        var converter = new HexToBrushConverter();
        foreach (var profile in manager.ActiveProfiles)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(18),
                Margin = new Thickness(0, 0, 14, 0),
                Background = (Brush)converter.Convert(profile.Color, typeof(Brush), null!, System.Globalization.CultureInfo.InvariantCulture),
                Child = new TextBlock { Text = profile.Initials, Foreground = Brushes.Black, FontWeight = FontWeights.SemiBold, FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
            var label = new TextBlock { Text = profile.Name, FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 1);
            grid.Children.Add(label);
            var button = new Button { Content = grid, Style = (Style)Application.Current.FindResource("RowButton"), Padding = new Thickness(10, 8, 10, 8) };
            System.Windows.Automation.AutomationProperties.SetName(button, "Open profile " + profile.Name);
            var target = profile;
            button.Click += (_, _) =>
            {
                SelectedProfile = target;
                DialogResult = true;
            };
            panel.Children.Add(button);
        }

        Content = panel;
    }

    public ProfileInfo? SelectedProfile { get; private set; }
}
