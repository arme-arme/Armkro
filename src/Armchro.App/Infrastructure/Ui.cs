using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Armchro.App.Infrastructure;

/// <summary>Small helpers for windows whose content is built in code.</summary>
public static class Ui
{
    public static Style Style(string key) => (Style)Application.Current.FindResource(key);

    public static TextBlock Heading(string text) => new() { Text = text, Style = Style("Heading") };

    public static TextBlock SubHeading(string text) => new() { Text = text, Style = Style("SubHeading") };

    public static TextBlock Muted(string text) => new() { Text = text, Style = Style("Muted") };

    public static TextBlock Text(string text, bool bold = false) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
    };

    public static Border Card(UIElement child, Thickness? margin = null) => new()
    {
        Style = Style("Card"),
        Child = child,
        Margin = margin ?? new Thickness(0, 0, 12, 12),
    };

    public static Button Button(string text, Action onClick, string? style = null, Thickness? margin = null)
    {
        var button = new Button { Content = text, Margin = margin ?? new Thickness(0, 0, 8, 8) };
        if (style != null)
        {
            button.Style = Style(style);
        }

        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>A large number with a caption, for dashboard cards.</summary>
    public static Border Stat(string value, string label, Brush? accent = null, double width = 200)
    {
        var stack = new StackPanel();
        var number = new TextBlock { Text = value, FontSize = 28, FontWeight = FontWeights.SemiBold };
        if (accent != null)
        {
            number.Foreground = accent;
        }

        stack.Children.Add(number);
        stack.Children.Add(Muted(label));
        var card = Card(stack);
        card.Width = width;
        return card;
    }

    /// <summary>Status line with a coloured glyph.</summary>
    public static StackPanel Status(string glyph, Brush color, string title, string detail)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = glyph, Style = Style("Glyph"), FontSize = 20, Foreground = color, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Top });
        var text = new StackPanel { MaxWidth = 560 };
        text.Children.Add(Text(title, bold: true));
        text.Children.Add(Muted(detail));
        row.Children.Add(text);
        return row;
    }

    public static Window CreateWindow(Window owner, string title, double width, double height)
    {
        var window = new Window
        {
            Title = title,
            Width = width,
            Height = height,
            MinWidth = 520,
            MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Style = Style("ThemedWindow"),
        };
        Dialogs.PrepareSecondaryWindow(window, owner);
        return window;
    }

    /// <summary>A simple horizontal bar for charts.</summary>
    public static Grid Bar(string label, double value, double max, string valueText, Brush fill, double labelWidth = 110)
    {
        var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
        grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var track = new Border { Height = 10, CornerRadius = new CornerRadius(5), Background = (Brush)Application.Current.FindResource("HoverBrush") };
        var fraction = max <= 0 ? 0 : Math.Clamp(value / max, 0, 1);
        var bar = new Border { Height = 10, CornerRadius = new CornerRadius(5), Background = fill, HorizontalAlignment = HorizontalAlignment.Left };
        var host = new Grid { VerticalAlignment = VerticalAlignment.Center };
        host.Children.Add(track);
        host.Children.Add(bar);
        host.SizeChanged += (_, e) => bar.Width = Math.Max(fraction > 0 ? 4 : 0, e.NewSize.Width * fraction);
        Grid.SetColumn(host, 1);
        grid.Children.Add(host);
        var text = new TextBlock { Text = valueText, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(text, 2);
        grid.Children.Add(text);
        return grid;
    }
}
