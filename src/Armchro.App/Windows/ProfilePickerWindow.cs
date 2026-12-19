using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Armchro.App.Infrastructure;
using Armchro.Core.Logging;
using Armchro.Core.Profiles;

namespace Armchro.App.Windows;

/// <summary>
/// "Who's using Armchro?": one card per profile. Shown at startup (when there are several profiles and the switch in
/// this window or in Settings, Profiles is on) and from the profile menu. Opening a profile never asks for a password:
/// profiles exist only on this PC, and each keeps its own cookies, so sites stay signed in.
/// </summary>
public sealed class ProfilePickerWindow : Window
{
    private readonly MainWindow? _openedFrom;
    private readonly WrapPanel _cards = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly CheckBox _showOnStartup;

    private ProfilePickerWindow(MainWindow? openedFrom)
    {
        _openedFrom = openedFrom;
        Title = "Who's using Armchro?";
        Width = 900;
        Height = 660;
        MinWidth = 460;
        MinHeight = 420;
        WindowStartupLocation = openedFrom is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Style = Ui.Style("ThemedWindow");
        var icon = new BitmapImage(new Uri("pack://application:,,,/Assets/armchro.ico"));
        Icon = icon;
        Dialogs.PrepareSecondaryWindow(this, openedFrom);

        var content = new StackPanel { Margin = new Thickness(24, 32, 24, 16), VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/armchro-256.png")), Width = 56, Height = 56, Margin = new Thickness(0, 0, 0, 18) });
        content.Children.Add(new TextBlock { Text = "Who's using Armchro?", FontSize = 26, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) });
        var hint = Ui.Muted("Each profile has its own sign-ins, history and bookmarks. Sign in to a site once and that profile stays signed in. Profiles exist only on this PC and need no password.");
        hint.MaxWidth = 500;
        hint.TextAlignment = TextAlignment.Center;
        hint.Margin = new Thickness(0, 0, 0, 30);
        content.Children.Add(hint);
        content.Children.Add(_cards);

        _showOnStartup = new CheckBox
        {
            Content = "Show on startup",
            IsChecked = App.Services.Settings.ShowProfilePickerOnStartup,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(24, 8, 24, 20),
        };
        _showOnStartup.Click += (_, _) => SetShowOnStartup(_showOnStartup.IsChecked == true);
        var root = new DockPanel();
        DockPanel.SetDock(_showOnStartup, Dock.Bottom);
        root.Children.Add(_showOnStartup);
        root.Children.Add(new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;

        KeyDown += (_, e) =>
        {
            // Not PreviewKeyDown: keys pressed in a card's open menu pass through this window too, and there Escape
            // only closes the menu (which marks it as handled).
            if (e.Key == Key.Escape && !e.Handled)
            {
                Close();
            }
        };
        EventHandler changed = (_, _) => Dispatcher.BeginInvoke(Build);
        App.Services.Profiles.Changed += changed;
        Closed += (_, _) => App.Services.Profiles.Changed -= changed;
        Loaded += (_, _) => (_cards.Children[0] as Grid)?.Children[0].Focus();
        Build();
    }

    /// <summary>The picker that is open now, if any.</summary>
    internal static ProfilePickerWindow? Current { get; private set; }

    private ProfileInfo? Selected { get; set; }

    /// <summary>Shows the picker and returns the chosen (or newly added) profile; null when it was closed.</summary>
    public static ProfileInfo? Choose(MainWindow? openedFrom)
    {
        if (Current is not null)
        {
            Current.BringToFront();
            return null;
        }

        Current = new ProfilePickerWindow(openedFrom);
        try
        {
            Current.ShowDialog();
            Log.Info($"Profile picker closed ({(Current.Selected is { } chosen ? "profile " + chosen.Id : "no choice")}).");
            return Current.Selected;
        }
        finally
        {
            Current = null;
        }
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    internal void Open(ProfileInfo profile)
    {
        // The list may have changed while the window was open (a deletion that is not finished, for example).
        if (App.Services.Profiles.Get(profile.Id) is { } available)
        {
            Selected = available;
            Close();
        }
    }

    internal void SetShowOnStartup(bool show)
    {
        _showOnStartup.IsChecked = show;
        App.Services.Settings.ShowProfilePickerOnStartup = show;
        App.Services.SaveAppSettings();
    }

    internal async Task DeleteAsync(ProfileInfo profile)
    {
        // The engine needs this window until the deletion is through, so no other card can be opened meanwhile.
        _cards.IsEnabled = false;
        try
        {
            await ProfileDeletion.RunAsync(this, profile, _openedFrom);
        }
        finally
        {
            _cards.IsEnabled = true;
        }
    }

#if ARMCHRO_TESTHOOKS
    /// <summary>Opens the first card's menu and presses Escape in it.</summary>
    internal void TestEscapeInCardMenu()
    {
        var menu = ((Button)((Grid)_cards.Children[0]).Children[0]).ContextMenu!;
        menu.IsOpen = true;
        foreach (var routed in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent })
        {
            menu.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this), 0, Key.Escape) { RoutedEvent = routed });
        }

        menu.IsOpen = false;
    }
#endif

    private void Build()
    {
        _cards.Children.Clear();
        var profiles = App.Services.Profiles.ActiveProfiles;
        foreach (var profile in profiles)
        {
            _cards.Children.Add(Card(profile, canDelete: profiles.Count > 1));
        }

        _cards.Children.Add(AddCard());
        _showOnStartup.IsChecked = App.Services.Settings.ShowProfilePickerOnStartup;
        _showOnStartup.Visibility = profiles.Count > 1 ? Visibility.Visible : Visibility.Collapsed; // nothing to choose between
    }

    private Grid Card(ProfileInfo profile, bool canDelete)
    {
        var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var avatar = ProfileAvatar.Create(profile, 76);
        avatar.HorizontalAlignment = HorizontalAlignment.Center;
        content.Children.Add(avatar);
        content.Children.Add(Label(profile.Name));
        var open = CardButton(content, "Open profile " + profile.Name, () => Open(profile));
        open.SetResourceReference(BackgroundProperty, "SurfaceAltBrush");

        var more = new Button { Content = Glyphs.More, Style = Ui.Style("SmallIconButton"), ToolTip = "Edit or delete", HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6) };
        AutomationProperties.SetName(more, "More options for " + profile.Name);
        var edit = new MenuItem { Header = "Edit" };
        edit.Click += (_, _) => ProfileEditorWindow.Edit(this, App.Services.Profiles, profile);
        var delete = new MenuItem { Header = "Delete", IsEnabled = canDelete };
        delete.Click += (_, _) => _ = DeleteAsync(profile);
        var menu = new ContextMenu { PlacementTarget = more, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.Items.Add(edit);
        menu.Items.Add(delete);
        more.Click += (_, _) => menu.IsOpen = true;
        open.ContextMenu = menu;

        var card = new Grid { Width = 162, Height = 178, Margin = new Thickness(8) };
        card.Children.Add(open);
        card.Children.Add(more);
        return card;
    }

    private Grid AddCard()
    {
        var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var plus = new Border { Width = 76, Height = 76, CornerRadius = new CornerRadius(38), HorizontalAlignment = HorizontalAlignment.Center, Child = new TextBlock { Text = Glyphs.Add, Style = Ui.Style("Glyph"), FontSize = 26 } };
        plus.SetResourceReference(Border.BackgroundProperty, "HoverBrush");
        content.Children.Add(plus);
        content.Children.Add(Label("Add"));
        var outline = new Rectangle { StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 }, RadiusX = 8, RadiusY = 8, IsHitTestVisible = false };
        outline.SetResourceReference(Shape.StrokeProperty, "TextMutedBrush");
        var card = new Grid { Width = 162, Height = 178, Margin = new Thickness(8) };
        card.Children.Add(CardButton(content, "Add profile", () =>
        {
            if (ProfileEditorWindow.Create(this, App.Services.Profiles) is { } created)
            {
                Open(created);
            }
        }));
        card.Children.Add(outline);
        return card;
    }

    private static Button CardButton(UIElement content, string name, Action action)
    {
        var button = new Button { Content = content, Style = Ui.Style("RowButton"), HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(10), Height = 178 };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => action();
        return button;
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text,
        FontWeight = FontWeights.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextAlignment = TextAlignment.Center,
        MaxWidth = 138,
        Margin = new Thickness(0, 16, 0, 0),
    };
}
