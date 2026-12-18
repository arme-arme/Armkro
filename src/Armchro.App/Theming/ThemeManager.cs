using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Armchro.Core.Themes;

namespace Armchro.App.Theming;

/// <summary>
/// Pushes a <see cref="Theme"/> into a resource dictionary. Every control uses DynamicResource lookups,
/// so changing a theme restyles open windows instantly; no restart is ever needed.
/// </summary>
public static class ThemeManager
{
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private const string MarkerKey = "__ArmchroTheme";

    /// <summary>
    /// Applies a theme as one merged dictionary. Swapping a single dictionary invalidates resource references
    /// once; setting ~45 keys one by one invalidated the whole visual tree ~45 times (measured as the largest
    /// part of the window's first Show). Re-applying an identical theme is a no-op.
    /// </summary>
    public static void Apply(ResourceDictionary target, Theme theme)
    {
        var signature = theme.ToJson();
        var existing = target.MergedDictionaries.FirstOrDefault(d => d.Contains(MarkerKey));
        if (existing != null && existing[MarkerKey] is string current && current == signature)
        {
            return;
        }

        var dictionary = new ResourceDictionary();
        Fill(dictionary, theme);
        dictionary[MarkerKey] = signature;
        if (existing != null)
        {
            target.MergedDictionaries[target.MergedDictionaries.IndexOf(existing)] = dictionary;
        }
        else
        {
            target.MergedDictionaries.Add(dictionary);
        }
    }

    private static void Fill(ResourceDictionary resources, Theme theme)
    {
        SetColor(resources, "Frame", theme.Frame);
        SetColor(resources, "Surface", theme.Surface);
        SetColor(resources, "SurfaceAlt", theme.SurfaceAlt);
        SetColor(resources, "Hover", theme.Hover);
        SetColor(resources, "Line", theme.Border);
        SetColor(resources, "Text", theme.Text);
        SetColor(resources, "TextMuted", theme.TextMuted);
        SetColor(resources, "Accent", theme.Accent);
        SetColor(resources, "AccentText", theme.AccentText);
        SetColor(resources, "Danger", theme.Danger);
        SetColor(resources, "Success", theme.Success);
        SetColor(resources, "Warning", theme.Warning);
        SetColor(resources, "Page", theme.PageBackground);

        var accent = Parse(theme.Accent);
        SetBrush(resources, "AccentSoftBrush", Color.FromArgb(48, accent.R, accent.G, accent.B));
        SetBrush(resources, "SelectionBrush", Color.FromArgb(96, accent.R, accent.G, accent.B));
        var text = Parse(theme.Text);
        SetBrush(resources, "PressedBrush", Color.FromArgb(40, text.R, text.G, text.B));

        if (theme.FrameGradient.Length > 0 && Theme.TryParseColor(theme.FrameGradient, out _))
        {
            var gradient = new LinearGradientBrush(Parse(theme.Frame), Parse(theme.FrameGradient), 0);
            gradient.Freeze();
            resources["FrameBrush"] = gradient;
        }

        FillTabs(resources, theme, accent);

        FontFamily font;
        try
        {
            font = new FontFamily(string.IsNullOrWhiteSpace(theme.FontFamily) ? "Segoe UI" : theme.FontFamily);
        }
        catch
        {
            font = new FontFamily("Segoe UI");
        }

        resources["UiFont"] = font;
        resources["IconFont"] = IconFont;
        var size = Math.Clamp(theme.FontSize, 9, 22);
        resources["UiFontSize"] = size;
        resources["UiFontSizeSmall"] = Math.Max(9, size - 1.5);
        resources["UiFontSizeLarge"] = size + 3;
        resources["UiFontSizeTitle"] = size + 9;

        var (small, medium, large) = theme.Corners switch
        {
            CornerStyle.Square => (0d, 0d, 0d),
            CornerStyle.Slight => (3d, 4d, 6d),
            _ => (6d, 8d, 12d),
        };
        resources["RadiusSmall"] = new CornerRadius(small);
        resources["RadiusMedium"] = new CornerRadius(medium);
        resources["RadiusLarge"] = new CornerRadius(large);
        resources["RadiusTab"] = new CornerRadius(medium, medium, 0, 0);
        var (tab, toolbar, control, icon, pad) = theme.Density switch
        {
            InterfaceDensity.Compact => (30d, 38d, 28d, 28d, 4d),
            InterfaceDensity.Comfortable => (40d, 50d, 36d, 36d, 8d),
            _ => (35d, 44d, 32d, 32d, 6d),
        };

        // WPF draws a lens shape when a corner radius exceeds half the element's height, so "pill"
        // radii are exact halves of the heights they are used on.
        var square = theme.Corners == CornerStyle.Square;
        resources["RadiusPill"] = new CornerRadius(square ? 0 : 10);
        resources["RadiusAddress"] = new CornerRadius(square ? 0 : theme.Corners == CornerStyle.Slight ? 6 : (toolbar - 10) / 2);
        resources["TabHeight"] = tab;
        resources["TabStripHeight"] = tab + 8;
        resources["ToolbarHeight"] = toolbar;
        resources["ControlHeight"] = control;
        resources["IconButtonSize"] = icon;
        resources["DensityPadding"] = new Thickness(pad);
        resources["ListItemPadding"] = new Thickness(10, pad, 10, pad);
        resources["IsDarkTheme"] = theme.IsDark;
    }

    /// <summary>
    /// Tab look: <see cref="Theme.TabOpacity"/> fades the tab backgrounds (0 = invisible); below 100 the
    /// active tab gets an accent underline (left bar for vertical tabs) so it is still recognisable.
    /// <see cref="Theme.Glow"/> adds an accent glow and accent title to the active tab. Every key is always
    /// set (the glow to null when off) so a window never picks up another window's tab look.
    /// </summary>
    private static void FillTabs(ResourceDictionary resources, Theme theme, Color accent)
    {
        var opacity = Math.Clamp(theme.TabOpacity, Theme.MinTabOpacity, Theme.MaxTabOpacity) / 100.0;
        SetBrush(resources, "TabActiveBrush", Fade(Parse(theme.Surface), opacity));
        SetBrush(resources, "TabHoverBrush", Fade(Parse(theme.Hover), Math.Max(opacity, 0.45)));
        SetBrush(resources, "TabActiveVerticalBrush", Color.FromArgb((byte)Math.Round(48 * opacity), accent.R, accent.G, accent.B));
        var underline = opacity < 1;
        resources["TabIndicatorThickness"] = underline ? new Thickness(0, 0, 0, 2) : new Thickness(0);
        resources["TabIndicatorThicknessVertical"] = underline ? new Thickness(3, 0, 0, 0) : new Thickness(0);
        resources["TabActiveTextBrush"] = theme.Glow ? resources["AccentBrush"] : resources["TextBrush"];
        if (theme.Glow)
        {
            var glow = new DropShadowEffect
            {
                Color = Color.FromRgb(accent.R, accent.G, accent.B),
                ShadowDepth = 0,
                BlurRadius = 14,
                Opacity = 0.9,
                RenderingBias = RenderingBias.Performance,
            };
            glow.Freeze();
            resources["TabGlowEffect"] = glow;
        }
        else
        {
            resources["TabGlowEffect"] = null;
        }
    }

    private static Color Fade(Color color, double opacity) => Color.FromArgb((byte)Math.Round(color.A * opacity), color.R, color.G, color.B);

    /// <summary>The frame brush of a theme (solid or gradient), for theme previews.</summary>
    public static Brush PreviewFrame(Theme theme)
        => theme.FrameGradient.Length > 0 && Theme.TryParseColor(theme.FrameGradient, out _)
            ? new LinearGradientBrush(Parse(theme.Frame), Parse(theme.FrameGradient), 0)
            : new SolidColorBrush(Parse(theme.Frame));

    /// <summary>The active tab background of a theme (faded by its tab opacity), for theme previews.</summary>
    public static Brush PreviewActiveTab(Theme theme)
        => new SolidColorBrush(Fade(Parse(theme.Surface), Math.Clamp(theme.TabOpacity, Theme.MinTabOpacity, Theme.MaxTabOpacity) / 100.0));

    public static Color Parse(string hex)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }
        catch
        {
            return Colors.Magenta;
        }
    }

    public static System.Drawing.Color ToDrawingColor(string hex)
    {
        var c = Parse(hex);
        return System.Drawing.Color.FromArgb(255, c.R, c.G, c.B);
    }

    private static void SetColor(ResourceDictionary resources, string name, string hex)
    {
        var color = Parse(hex);
        resources[name + "Color"] = color;
        SetBrush(resources, name + "Brush", color);
    }

    private static void SetBrush(ResourceDictionary resources, string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        resources[key] = brush;
    }
}
