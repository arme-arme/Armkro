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

/// <summary>Create or edit a profile (name, picture, colour, icon).</summary>
public static class ProfileEditorWindow
{
    /// <summary>What the user entered. <paramref name="Picture"/> is a new picture; null keeps the old one unless it was removed.</summary>
    private sealed record Entry(string Name, string Color, string Icon, byte[]? Picture, bool RemovePicture);

    public static ProfileInfo? Create(Window owner, ProfileManager manager)
    {
        var entry = Show(owner, "Add profile", new ProfileInfo { Color = ProfileManager.Palette[manager.Profiles.Count % ProfileManager.Palette.Length] });
        if (entry is null)
        {
            return null;
        }

        var created = manager.Create(entry.Name, entry.Color, entry.Icon);
        SavePicture(owner, manager, created.Id, entry);
        App.Services.OnProfileAdded();
        return created;
    }

    public static bool Edit(Window owner, ProfileManager manager, ProfileInfo profile)
    {
        var entry = Show(owner, "Edit profile", profile);
        if (entry is null)
        {
            return false;
        }

        manager.Update(profile.Id, entry.Name, entry.Color, entry.Icon);
        SavePicture(owner, manager, profile.Id, entry);
        foreach (var window in App.Services.Windows)
        {
            window.RefreshProfileUi();
        }

        return true;
    }

    private static void SavePicture(Window owner, ProfileManager manager, string id, Entry entry)
    {
        if (entry.Picture is null && !entry.RemovePicture)
        {
            return;
        }

        try
        {
            manager.SetPicture(id, entry.Picture);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Dialogs.Error(owner, "The picture could not be saved", ex.Message);
        }
    }

    private static Entry? Show(Window owner, string title, ProfileInfo profile)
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
            Text = "Each profile has its own cookies, sign-ins (including Google accounts), history, bookmarks and settings. It exists only on this PC and needs no account or password.",
            Style = muted,
            Margin = new Thickness(0, 0, 0, 14),
        });
        panel.Children.Add(new TextBlock { Text = "Name (for example Personal, School, Work)", Style = muted, Margin = new Thickness(0, 0, 0, 4) });
        var nameBox = new TextBox { Text = profile.Name, MaxLength = 40, Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(nameBox);

        // Picture: what is shown is what will be saved.
        byte[]? picture = null;
        var removePicture = false;
        var selected = profile.Color;
        var preview = new ContentControl { Margin = new Thickness(0, 0, 14, 0), Focusable = false };
        var choose = new Button { Content = "Choose picture…", Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var remove = new Button { Content = "Remove", VerticalAlignment = VerticalAlignment.Center };
        var pictureRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        pictureRow.Children.Add(preview);
        pictureRow.Children.Add(choose);
        pictureRow.Children.Add(remove);
        panel.Children.Add(pictureRow);
        panel.Children.Add(new TextBlock { Text = "Icon: an emoji or up to two letters (optional)", Style = muted, Margin = new Thickness(0, 0, 0, 4) });
        var iconBox = new TextBox { Text = profile.Icon, MaxLength = 4, Width = 80, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) };
        panel.Children.Add(iconBox);
        panel.Children.Add(new TextBlock { Text = "Colour", Style = muted, Margin = new Thickness(0, 0, 0, 6) });
        var swatches = new WrapPanel { Margin = new Thickness(0, 0, 0, 18) };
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

                UpdatePreview();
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

        void UpdatePreview()
        {
            var image = picture is not null ? ProfileAvatar.Decode(picture) : removePicture ? null : ProfileAvatar.LoadPicture(profile);
            var shown = new ProfileInfo { Name = nameBox.Text, Color = selected, Icon = iconBox.Text.Trim() };
            preview.Content = ProfileAvatar.Create(shown, 56, image);
            remove.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
        }

        choose.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose a profile picture", Filter = "Images|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.gif;*.tif;*.tiff;*.heic;*.avif|All files|*.*" };
            if (dialog.ShowDialog(window) != true)
            {
                return;
            }

            try
            {
                picture = ProfileAvatar.Import(dialog.FileName);
                removePicture = false;
                UpdatePreview();
            }
            catch (Exception ex)
            {
                Core.Logging.Log.Warn("A profile picture could not be read.", ex);
                Dialogs.Error(window, "This picture can't be used", "The file could not be read as an image. Try a JPG or PNG file.");
            }
        };
        remove.Click += (_, _) =>
        {
            picture = null;
            removePicture = true;
            UpdatePreview();
        };
        nameBox.TextChanged += (_, _) => UpdatePreview();
        iconBox.TextChanged += (_, _) => UpdatePreview();
        UpdatePreview();
        return window.ShowDialog() == true ? new Entry(nameBox.Text.Trim(), selected, iconBox.Text.Trim(), picture, removePicture) : null;
    }
}
