using System.Reflection;
using Android.Graphics;
using Android.Graphics.Drawables;
using Armchro.Core.Themes;

namespace Armchro.Mobile;

public static class BuildInfo
{
    /// <summary>"0.4.0+src.abcdef123456" when built with tools/build-android.ps1, otherwise "0.4.0".</summary>
    public static string Version { get; } =
        typeof(BuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.4.0";
}

/// <summary>
/// Android colours and drawables for an Armchro theme, including the see-through / invisible tabs,
/// the neon glow on the active tab and the frame gradient.
/// </summary>
public sealed class ThemeStyle
{
    private readonly float _density;

    public ThemeStyle(Theme theme, float density)
    {
        Theme = theme;
        _density = density;
        Frame = Parse(theme.Frame, Color.Rgb(0x17, 0x18, 0x1C));
        HasGradient = Theme.TryParseColor(theme.FrameGradient, out _);
        FrameEnd = HasGradient ? Parse(theme.FrameGradient, Frame) : Frame;
        Surface = Parse(theme.Surface, Color.Rgb(0x22, 0x24, 0x2A));
        SurfaceAlt = Parse(theme.SurfaceAlt, Surface);
        Hover = Parse(theme.Hover, SurfaceAlt);
        Border = Parse(theme.Border, SurfaceAlt);
        Text = Parse(theme.Text, Color.White);
        TextMuted = Parse(theme.TextMuted, Text);
        Accent = Parse(theme.Accent, Color.Rgb(0x7A, 0xA2, 0xF7));
        AccentText = Parse(theme.AccentText, Color.Black);
        Danger = Parse(theme.Danger, Color.Rgb(0xF7, 0x76, 0x8E));
        Success = Parse(theme.Success, Color.Rgb(0x9E, 0xCE, 0x6A));
        Warning = Parse(theme.Warning, Color.Rgb(0xE0, 0xAF, 0x68));
        PageBackground = Parse(theme.PageBackground, Frame);
    }

    public Theme Theme { get; }

    public bool IsDark => Theme.IsDark;

    public bool HasGradient { get; }

    public Color Frame { get; }

    public Color FrameEnd { get; }

    public Color Surface { get; }

    public Color SurfaceAlt { get; }

    public Color Hover { get; }

    public Color Border { get; }

    public Color Text { get; }

    public Color TextMuted { get; }

    public Color Accent { get; }

    public Color AccentText { get; }

    public Color Danger { get; }

    public Color Success { get; }

    public Color Warning { get; }

    public Color PageBackground { get; }

    /// <summary>0 = invisible tab backgrounds, 1 = solid.</summary>
    public double TabOpacity => Math.Clamp(Theme.TabOpacity, Theme.MinTabOpacity, Theme.MaxTabOpacity) / 100.0;

    public bool Glow => Theme.Glow;

    /// <summary>Below solid, the active tab gets an accent underline so it stays recognisable.</summary>
    public bool ShowTabIndicator => Theme.TabOpacity < Theme.MaxTabOpacity;

    public float CornerRadius => Theme.Corners switch
    {
        CornerStyle.Square => 0,
        CornerStyle.Slight => Dp(4),
        _ => Dp(10),
    };

    public int BarHeight => Dp(Theme.Density switch
    {
        InterfaceDensity.Compact => 44,
        InterfaceDensity.Comfortable => 56,
        _ => 50,
    });

    public int TabHeight => Dp(Theme.Density switch
    {
        InterfaceDensity.Compact => 36,
        InterfaceDensity.Comfortable => 46,
        _ => 40,
    });

    public int Dp(double value) => (int)Math.Round(value * _density);

    public static Color Parse(string? value, Color fallback)
        => Theme.TryParseColor(value, out var c) ? Color.Argb(c.A, c.R, c.G, c.B) : fallback;

    public static Color WithAlpha(Color color, double opacity)
        => Color.Argb((int)Math.Round(Math.Clamp(opacity, 0, 1) * color.A), color.R, color.G, color.B);

    public Drawable FrameBackground()
        => HasGradient
            ? new GradientDrawable(GradientDrawable.Orientation.LeftRight!, new int[] { Frame.ToArgb(), FrameEnd.ToArgb() })
            : new ColorDrawable(Frame);

    public GradientDrawable Rounded(Color fill, float? radius = null, Color? stroke = null, float strokeDp = 1)
    {
        var d = new GradientDrawable();
        d.SetShape(ShapeType.Rectangle);
        d.SetCornerRadius(radius ?? CornerRadius);
        d.SetColor(fill);
        if (stroke is { } s)
        {
            d.SetStroke(Math.Max(1, Dp(strokeDp)), s);
        }

        return d;
    }

    /// <summary>Background of the active tab: faded surface, and with glow a soft neon outline in the accent colour.</summary>
    public Drawable ActiveTabBackground()
    {
        var fill = WithAlpha(Surface, TabOpacity);
        if (!Glow)
        {
            return Rounded(fill);
        }

        // Three outlines from faint and wide to bright and thin: reads as a neon tube on every Android version.
        var radius = CornerRadius;
        var outer = Rounded(Color.Transparent, radius, WithAlpha(Accent, 0.18), 5);
        var middle = Rounded(Color.Transparent, Math.Max(0, radius - Dp(1)), WithAlpha(Accent, 0.4), 2.5f);
        var inner = Rounded(fill, Math.Max(0, radius - Dp(2)), Accent, 1.2f);
        var layers = new LayerDrawable(new Drawable[] { outer, middle, inner });
        layers.SetLayerInset(1, Dp(1), Dp(1), Dp(1), Dp(1));
        layers.SetLayerInset(2, Dp(2), Dp(2), Dp(2), Dp(2));
        return layers;
    }

    public Color ActiveTabText => Glow ? Accent : Text;

    /// <summary>CSS colour for web pages (CSS needs rgba() for colours with alpha).</summary>
    public static string Css(string? value, string fallback = "#000000")
    {
        if (!Theme.TryParseColor(value, out var c))
        {
            return fallback;
        }

        return c.A == 255
            ? $"#{c.R:X2}{c.G:X2}{c.B:X2}"
            : $"rgba({c.R},{c.G},{c.B},{(c.A / 255.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)})";
    }
}
