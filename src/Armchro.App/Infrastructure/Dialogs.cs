using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Armchro.App.Infrastructure;

/// <summary>Small themed message, confirmation and input dialogs.</summary>
public static class Dialogs
{
    public static bool Confirm(Window? owner, string title, string message, string confirmText = "OK", bool danger = false)
        => Show(owner, title, message, confirmText, "Cancel", danger, null, out _) == true;

    public static void Info(Window? owner, string title, string message)
        => Show(owner, title, message, "OK", null, false, null, out _);

    public static void Error(Window? owner, string title, string message)
        => Show(owner, title, message, "OK", null, true, null, out _);

    public static string? Prompt(Window? owner, string title, string message, string initial = "", string confirmText = "OK")
        => Show(owner, title, message, confirmText, "Cancel", false, initial, out var value) == true ? value : null;

    private static bool? Show(Window? owner, string title, string message, string okText, string? cancelText, bool danger, string? input, out string value)
    {
        value = input ?? string.Empty;
#if ARMCHRO_TESTHOOKS
        if (Armchro.App.Testing.TestHooks.DialogAnswer is bool answer)
        {
            Armchro.App.Testing.TestHooks.Record("dialog", title + " | " + message);
            return answer;
        }
#endif
        owner ??= Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        var window = new Window
        {
            Title = title,
            Owner = owner,
            SizeToContent = SizeToContent.Height,
            Width = 460,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = owner is null,
            Style = (Style)Application.Current.FindResource("ThemedWindow"),
        };
        if (owner != null)
        {
            window.Resources.MergedDictionaries.Add(owner.Resources);
        }

        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        root.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 16, Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap });
        root.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
        TextBox? box = null;
        if (input != null)
        {
            box = new TextBox { Text = input, Margin = new Thickness(0, 0, 0, 16) };
            root.Children.Add(box);
            window.Loaded += (_, _) =>
            {
                box.Focus();
                box.SelectAll();
            };
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = okText, IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
        ok.Style = (Style)Application.Current.FindResource(danger ? "DangerButton" : "AccentButton");
        ok.Click += (_, _) => window.DialogResult = true;
        if (cancelText != null)
        {
            var cancel = new Button { Content = cancelText, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
            buttons.Children.Add(cancel);
        }

        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        window.Content = root;
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                window.DialogResult = false;
            }
        };
        window.SourceInitialized += (_, _) =>
        {
            var dark = window.TryFindResource("IsDarkTheme") is true;
            NativeMethods.SetDarkTitleBar(window, dark);
        };

        var result = window.ShowDialog();
        if (box != null)
        {
            value = box.Text;
        }

        return result;
    }

    /// <summary>Applies the owner's theme and a matching title bar to a secondary window.</summary>
    public static void PrepareSecondaryWindow(Window window, Window? owner)
    {
        if (owner != null)
        {
            window.Owner = owner;
            window.Resources.MergedDictionaries.Add(owner.Resources);
        }

        window.SourceInitialized += (_, _) => NativeMethods.SetDarkTitleBar(window, window.TryFindResource("IsDarkTheme") is true);
    }

    public static Brush Brush(FrameworkElement scope, string key)
        => scope.TryFindResource(key) as Brush ?? Brushes.Gray;
}
