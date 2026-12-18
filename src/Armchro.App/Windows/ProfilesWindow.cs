using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Armchro.App.Infrastructure;
using Armchro.Core.Logging;
using Armchro.Core.Profiles;

namespace Armchro.App.Windows;

/// <summary>Create, edit, open and delete profiles.</summary>
public sealed class ProfilesWindow : Window
{
    private readonly MainWindow _owner;
    private readonly StackPanel _list = new();

    public ProfilesWindow(MainWindow owner)
    {
        _owner = owner;
        Title = "Profiles - Armchro";
        Width = 640;
        Height = 600;
        MinWidth = 480;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Style = Ui.Style("ThemedWindow");
        var root = new StackPanel { Margin = new Thickness(24) };
        var header = new DockPanel();
        var add = Ui.Button("Add profile", AddProfile, "AccentButton");
        DockPanel.SetDock(add, Dock.Right);
        header.Children.Add(add);
        header.Children.Add(Ui.Heading("Profiles"));
        root.Children.Add(header);
        var hint = Ui.Muted("Profiles are fully separate: cookies, Google and other sign-ins, history, bookmarks, settings and site data are never shared between them. Sign in to a different Google account in each profile to keep, for example, school and personal accounts apart.");
        hint.Margin = new Thickness(0, 0, 0, 14);
        root.Children.Add(hint);
        root.Children.Add(_list);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        App.Services.Profiles.Changed += OnChanged;
        Closed += (_, _) => App.Services.Profiles.Changed -= OnChanged;
        Build();
    }

    private void OnChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(Build);

    private void Build()
    {
        _list.Children.Clear();
        var converter = new HexToBrushConverter();
        foreach (var profile in App.Services.Profiles.Profiles)
        {
            var row = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var target = profile;
            if (profile.PendingDeletion)
            {
                // Deletion started but some files were in use: the profile can't be opened; offer to retry.
                actions.Children.Add(Ui.Button("Retry delete", () => _ = DeleteAsync(target, confirm: false), "DangerButton", new Thickness(4, 0, 0, 0)));
                DockPanel.SetDock(actions, Dock.Right);
                row.Children.Add(actions);
                var pending = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                pending.Children.Add(Ui.Text(profile.Name + "  (deletion not finished)", bold: true));
                pending.Children.Add(Ui.Muted("Some files were in use. They are deleted the next time Armchro starts; until then this profile cannot be opened."));
                row.Children.Add(pending);
                _list.Children.Add(Ui.Card(row, new Thickness(0, 0, 0, 10)));
                continue;
            }

            actions.Children.Add(Ui.Button("Open", () => App.Services.SwitchToProfile(target), margin: new Thickness(4, 0, 0, 0)));
            actions.Children.Add(Ui.Button("Edit", () =>
            {
                if (ProfileEditorWindow.Edit(this, App.Services.Profiles, target))
                {
                    foreach (var window in App.Services.Windows)
                    {
                        window.RefreshProfileUi();
                    }
                }
            }, margin: new Thickness(4, 0, 0, 0)));
            var delete = Ui.Button("Delete", () => _ = DeleteAsync(target), "DangerButton", new Thickness(4, 0, 0, 0));
            delete.IsEnabled = App.Services.Profiles.ActiveProfiles.Count > 1;
            actions.Children.Add(delete);
            DockPanel.SetDock(actions, Dock.Right);
            row.Children.Add(actions);
            var avatar = new Border
            {
                Width = 40,
                Height = 40,
                CornerRadius = new CornerRadius(20),
                Margin = new Thickness(0, 0, 14, 0),
                Background = (Brush)converter.Convert(profile.Color, typeof(Brush), null!, System.Globalization.CultureInfo.InvariantCulture),
                Child = new TextBlock { Text = profile.Initials, Foreground = Brushes.Black, FontSize = 16, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            DockPanel.SetDock(avatar, Dock.Left);
            row.Children.Add(avatar);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Ui.Text(profile.Name + (profile.Id == _owner.Context.Info.Id ? "  (this window)" : string.Empty), bold: true));
            var open = App.Services.OpenContexts.FirstOrDefault(c => c.Info.Id == profile.Id);
            text.Children.Add(Ui.Muted($"Created {profile.Created:d}" + (open is { Windows.Count: > 0 } ? $" · {open.Windows.Count} window(s) open" : string.Empty)));
            row.Children.Add(text);
            _list.Children.Add(Ui.Card(row, new Thickness(0, 0, 0, 10)));
        }
    }

    private void AddProfile()
    {
        var created = ProfileEditorWindow.Create(this, App.Services.Profiles);
        if (created != null)
        {
            App.Services.SwitchToProfile(created);
        }
    }

    private async Task DeleteAsync(ProfileInfo profile, bool confirm = true)
    {
        if (profile.Id == _owner.Context.Info.Id)
        {
            Dialogs.Info(this, "Profile in use", "This window uses this profile. Open another profile and delete it from there.");
            return;
        }

        if (confirm && !Dialogs.Confirm(this, $"Delete \"{profile.Name}\"?",
                "All of this profile's data will be permanently deleted from this PC: cookies and sign-ins, history, bookmarks, saved passwords, settings and site data. This cannot be undone.\n\nFiles you downloaded are kept.",
                "Delete permanently", danger: true))
        {
            return;
        }

        try
        {
            var result = await App.Services.DeleteProfileAsync(profile, this);
            Build();
            if (result.Leftovers.Count > 0)
            {
                Dialogs.Error(this, "The profile was not deleted completely",
                    $"{result.Leftovers.Count} file(s) of \"{profile.Name}\" are still in use, for example:\n{result.Leftovers[0]}\n\n" +
                    "The profile can no longer be opened. Armchro deletes the remaining files the next time it starts.");
            }
            else if (result.EngineError != null)
            {
                Dialogs.Error(this, "Site data may remain",
                    $"Armchro's data for \"{profile.Name}\" was deleted, but the browser engine did not accept the request to delete its cookies and site data:\n{result.EngineError}\n\n" +
                    "They stay in the Engine folder until removed manually.");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Profile deletion failed.", ex);
            Build();
            Dialogs.Error(this, "The profile could not be deleted", ex.Message);
        }
    }
}
