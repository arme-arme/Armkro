using System.Globalization;
using System.Text.Json;
using Armchro.Core.Settings;

namespace Armchro.Core.Themes;

public enum CornerStyle
{
    Square,
    Slight,
    Rounded,
}

public enum InterfaceDensity
{
    Compact,
    Normal,
    Comfortable,
}

/// <summary>
/// A complete interface theme. Colours are #RRGGBB or #AARRGGBB strings so themes can be
/// exported, imported and edited by hand.
/// </summary>
public sealed class Theme
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public bool IsDark { get; set; } = true;

    /// <summary>Window frame and tab strip.</summary>
    public string Frame { get; set; } = "#17181C";

    /// <summary>Toolbar, active tab and panels.</summary>
    public string Surface { get; set; } = "#22242A";

    /// <summary>Inputs, cards and raised elements.</summary>
    public string SurfaceAlt { get; set; } = "#2C2F36";

    public string Hover { get; set; } = "#353943";

    public string Border { get; set; } = "#33363E";

    public string Text { get; set; } = "#E8EAED";

    public string TextMuted { get; set; } = "#9AA0A6";

    public string Accent { get; set; } = "#7AA2F7";

    public string AccentText { get; set; } = "#0E1117";

    public string Danger { get; set; } = "#F7768E";

    public string Success { get; set; } = "#9ECE6A";

    public string Warning { get; set; } = "#E0AF68";

    /// <summary>New tab page background colour (used when no image is set).</summary>
    public string PageBackground { get; set; } = "#1A1B20";

    public string FontFamily { get; set; } = "Segoe UI Variable Text, Segoe UI";

    public double FontSize { get; set; } = 13;

    public CornerStyle Corners { get; set; } = CornerStyle.Rounded;

    public InterfaceDensity Density { get; set; } = InterfaceDensity.Normal;

    /// <summary>
    /// How much of the tab backgrounds is drawn, in percent: 100 is solid, lower values let the frame show
    /// through, 0 makes the tab backgrounds invisible (only icon and title remain). Below 100 the active tab
    /// gets an accent underline so it stays recognisable.
    /// </summary>
    public int TabOpacity { get; set; } = 100;

    /// <summary>Optional second frame colour: when set, the frame is a gradient from <see cref="Frame"/> to this colour.</summary>
    public string FrameGradient
    {
        get => _frameGradient;
        set => _frameGradient = value?.Trim() ?? string.Empty;
    }

    private string _frameGradient = string.Empty;

    /// <summary>Neon glow: the active tab glows in the accent colour and its title uses the accent colour.</summary>
    public bool Glow { get; set; }

    public const int MinTabOpacity = 0;

    public const int MaxTabOpacity = 100;

    /// <summary>Plain-language name for a tab opacity, as shown in Settings and the theme editor.</summary>
    public static string DescribeTabOpacity(int opacity) => opacity switch
    {
        >= MaxTabOpacity => "Solid",
        <= MinTabOpacity => "Invisible",
        _ => $"See-through ({opacity} %)",
    };

    public Theme Copy(string? newId = null, string? newName = null)
    {
        var clone = JsonStore.Clone(this);
        if (newId != null)
        {
            clone.Id = newId;
        }

        if (newName != null)
        {
            clone.Name = newName;
        }

        return clone;
    }

    /// <summary>Validates every colour and clamps numeric values; returns a list of problems (empty when valid).</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        foreach (var (name, value) in Colors())
        {
            if (!TryParseColor(value, out _))
            {
                problems.Add($"{name} is not a valid colour (expected #RRGGBB or #AARRGGBB): '{value}'");
            }
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            problems.Add("Theme name is empty.");
        }

        if (FontSize is < 9 or > 22)
        {
            problems.Add("Font size must be between 9 and 22.");
        }

        if (TabOpacity is < MinTabOpacity or > MaxTabOpacity)
        {
            problems.Add($"Tab opacity must be between {MinTabOpacity} and {MaxTabOpacity}.");
        }

        if (!string.IsNullOrEmpty(FrameGradient) && !TryParseColor(FrameGradient, out _))
        {
            problems.Add($"{nameof(FrameGradient)} is not a valid colour (expected #RRGGBB, #AARRGGBB or empty): '{FrameGradient}'");
        }

        return problems;
    }

    public IEnumerable<(string Name, string Value)> Colors()
    {
        yield return (nameof(Frame), Frame);
        yield return (nameof(Surface), Surface);
        yield return (nameof(SurfaceAlt), SurfaceAlt);
        yield return (nameof(Hover), Hover);
        yield return (nameof(Border), Border);
        yield return (nameof(Text), Text);
        yield return (nameof(TextMuted), TextMuted);
        yield return (nameof(Accent), Accent);
        yield return (nameof(AccentText), AccentText);
        yield return (nameof(Danger), Danger);
        yield return (nameof(Success), Success);
        yield return (nameof(Warning), Warning);
        yield return (nameof(PageBackground), PageBackground);
    }

    public static bool TryParseColor(string? value, out (byte A, byte R, byte G, byte B) color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(value) || value[0] != '#')
        {
            return false;
        }

        var hex = value[1..];
        if (hex.Length == 3)
        {
            hex = string.Concat(hex.Select(c => new string(c, 2)));
        }

        if (hex.Length == 6)
        {
            hex = "FF" + hex;
        }

        if (hex.Length != 8 || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var argb))
        {
            return false;
        }

        color = ((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        return true;
    }

    /// <summary>Derives a full theme from a few base colours (used by the custom theme creator).</summary>
    public static Theme Generate(string id, string name, string background, string accent, bool isDark)
    {
        if (!TryParseColor(background, out var bg))
        {
            bg = isDark ? ((byte)255, (byte)23, (byte)24, (byte)28) : ((byte)255, (byte)243, (byte)244, (byte)246);
        }

        if (!TryParseColor(accent, out var ac))
        {
            ac = (255, 122, 162, 247);
        }

        string Shift(int amount) => ToHex(Adjust(bg, isDark ? amount : -amount));
        var accentLuma = Luma(ac);
        return new Theme
        {
            Id = id,
            Name = name,
            IsDark = isDark,
            Frame = ToHex(bg),
            Surface = Shift(isDark ? 11 : 8),
            SurfaceAlt = Shift(isDark ? 21 : 14),
            Hover = Shift(isDark ? 30 : 22),
            Border = Shift(isDark ? 28 : 26),
            Text = isDark ? "#E8EAED" : "#1F2328",
            TextMuted = isDark ? "#9AA0A6" : "#5F6368",
            Accent = ToHex(ac),
            AccentText = accentLuma > 0.55 ? "#111318" : "#FFFFFF",
            Danger = isDark ? "#F7768E" : "#C62839",
            Success = isDark ? "#9ECE6A" : "#1E7A34",
            Warning = isDark ? "#E0AF68" : "#9A6700",
            PageBackground = Shift(isDark ? 4 : 2),
        };
    }

    private static (byte A, byte R, byte G, byte B) Adjust((byte A, byte R, byte G, byte B) c, int amount)
        => (c.A, Clamp(c.R + amount), Clamp(c.G + amount), Clamp(c.B + amount));

    private static byte Clamp(int v) => (byte)Math.Clamp(v, 0, 255);

    private static double Luma((byte A, byte R, byte G, byte B) c) => ((0.2126 * c.R) + (0.7152 * c.G) + (0.0722 * c.B)) / 255.0;

    /// <summary>The more readable of near-black and white text on the given colour.</summary>
    public static string ReadableTextOn(string background)
        => ContrastRatio("#111318", background) >= ContrastRatio("#FFFFFF", background) ? "#111318" : "#FFFFFF";

    /// <summary>WCAG contrast ratio (1 to 21) between two opaque colours; 0 when either is not a valid colour.</summary>
    public static double ContrastRatio(string foreground, string background)
    {
        if (!TryParseColor(foreground, out var a) || !TryParseColor(background, out var b))
        {
            return 0;
        }

        static double Channel(byte v)
        {
            var c = v / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        static double Luminance((byte A, byte R, byte G, byte B) c) => (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    public static string ToHex((byte A, byte R, byte G, byte B) c)
        => c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    public string ToJson() => JsonSerializer.Serialize(this, JsonStore.Options);

    /// <summary>Parses an exported theme file. Throws <see cref="FormatException"/> with a readable message when invalid.</summary>
    public static Theme FromJson(string json)
    {
        Theme? theme;
        try
        {
            theme = JsonSerializer.Deserialize<Theme>(json, JsonStore.Options);
        }
        catch (JsonException ex)
        {
            throw new FormatException("The file is not a valid Armchro theme (JSON error: " + ex.Message + ")", ex);
        }

        if (theme is null)
        {
            throw new FormatException("The file is empty.");
        }

        var problems = theme.Validate();
        if (problems.Count > 0)
        {
            throw new FormatException(string.Join(Environment.NewLine, problems));
        }

        return theme;
    }
}
