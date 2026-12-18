namespace Armchro.Core.Themes;

public static class ThemePresets
{
    public const string DefaultId = "midnight";

    public static IReadOnlyList<Theme> All { get; } = new List<Theme>
    {
        new()
        {
            Id = "midnight", Name = "Midnight", IsDark = true,
            Frame = "#17181C", Surface = "#22242A", SurfaceAlt = "#2C2F36", Hover = "#353943", Border = "#33363E",
            Text = "#E8EAED", TextMuted = "#9AA0A6", Accent = "#7AA2F7", AccentText = "#0E1117",
            Danger = "#F7768E", Success = "#9ECE6A", Warning = "#E0AF68", PageBackground = "#1A1B20",
        },
        new()
        {
            Id = "graphite", Name = "Graphite", IsDark = true,
            Frame = "#1B1B1B", Surface = "#262626", SurfaceAlt = "#303030", Hover = "#3A3A3A", Border = "#383838",
            Text = "#EDEDED", TextMuted = "#A3A3A3", Accent = "#2DD4BF", AccentText = "#04201C",
            Danger = "#F87171", Success = "#86EFAC", Warning = "#FCD34D", PageBackground = "#1F1F1F",
        },
        new()
        {
            Id = "ocean", Name = "Ocean", IsDark = true,
            Frame = "#0B1622", Surface = "#12212F", SurfaceAlt = "#1A2C3D", Hover = "#22384C", Border = "#203446",
            Text = "#E3EEF7", TextMuted = "#8DA4B8", Accent = "#4FC3F7", AccentText = "#031520",
            Danger = "#FF7A90", Success = "#7EE0A1", Warning = "#FFC86B", PageBackground = "#0E1B28",
        },
        new()
        {
            Id = "forest", Name = "Forest", IsDark = true,
            Frame = "#121A14", Surface = "#1A241C", SurfaceAlt = "#223025", Hover = "#2A3B2E", Border = "#29382C",
            Text = "#E4EDE5", TextMuted = "#97A99A", Accent = "#8BD17C", AccentText = "#0C1A0A",
            Danger = "#F28B82", Success = "#A8E6A1", Warning = "#E6C670", PageBackground = "#151E17",
        },
        new()
        {
            Id = "rose", Name = "Rose", IsDark = true,
            Frame = "#1C1519", Surface = "#261D22", SurfaceAlt = "#31252C", Hover = "#3C2D36", Border = "#3A2B33",
            Text = "#F2E6EC", TextMuted = "#B39CA8", Accent = "#F49AC2", AccentText = "#2A0E1B",
            Danger = "#FF8A80", Success = "#A5D6A7", Warning = "#FFD180", PageBackground = "#20181C",
        },
        new()
        {
            Id = "daylight", Name = "Daylight", IsDark = false,
            Frame = "#E9ECF1", Surface = "#FFFFFF", SurfaceAlt = "#F2F4F7", Hover = "#E2E6EC", Border = "#D5DAE1",
            Text = "#1F2328", TextMuted = "#5F6368", Accent = "#2F6FEB", AccentText = "#FFFFFF",
            Danger = "#C62839", Success = "#1E7A34", Warning = "#9A6700", PageBackground = "#F6F7F9",
        },
        new()
        {
            Id = "paper", Name = "Paper", IsDark = false,
            Frame = "#EDE8DF", Surface = "#FBF8F2", SurfaceAlt = "#F3EEE5", Hover = "#E8E1D5", Border = "#DCD4C6",
            Text = "#2B2620", TextMuted = "#6E655A", Accent = "#B5562B", AccentText = "#FFFFFF",
            Danger = "#B3261E", Success = "#386A20", Warning = "#8A5A00", PageBackground = "#F7F3EC",
        },
        new()
        {
            Id = "contrast", Name = "High contrast", IsDark = true,
            Frame = "#000000", Surface = "#0A0A0A", SurfaceAlt = "#141414", Hover = "#262626", Border = "#FFFFFF",
            Text = "#FFFFFF", TextMuted = "#E0E0E0", Accent = "#FFE600", AccentText = "#000000",
            Danger = "#FF6B6B", Success = "#6BFF8E", Warning = "#FFD24D", PageBackground = "#000000",
            Corners = CornerStyle.Square,
        },

        // Neon themes: dark frames with bright accents, see-through or invisible tabs and a glowing active tab.
        new()
        {
            Id = "neon-night", Name = "Neon Night", IsDark = true,
            Frame = "#07060F", FrameGradient = "#160A2B", Surface = "#0E0D1C", SurfaceAlt = "#16152A", Hover = "#22203D", Border = "#2B2950",
            Text = "#E8F7FF", TextMuted = "#8E9BBE", Accent = "#00F0FF", AccentText = "#00181C",
            Danger = "#FF4F8B", Success = "#3DFFA8", Warning = "#FFE55C", PageBackground = "#0A0915",
            TabOpacity = 30, Glow = true,
        },
        new()
        {
            Id = "synthwave", Name = "Synthwave", IsDark = true,
            Frame = "#1B0B2E", FrameGradient = "#3A0D3F", Surface = "#231039", SurfaceAlt = "#2D1548", Hover = "#3B1D5A", Border = "#472468",
            Text = "#FFEAFB", TextMuted = "#C2A3D6", Accent = "#FF2BD6", AccentText = "#1A0016",
            Danger = "#FF5C7A", Success = "#72F1B8", Warning = "#FEDE5D", PageBackground = "#1E0C32",
            TabOpacity = 0, Glow = true,
        },
        new()
        {
            Id = "toxic", Name = "Toxic Lime", IsDark = true,
            Frame = "#070C07", Surface = "#0D160D", SurfaceAlt = "#142114", Hover = "#1D2E1D", Border = "#24402A",
            Text = "#EAFFE5", TextMuted = "#93B88C", Accent = "#39FF14", AccentText = "#041A00",
            Danger = "#FF3864", Success = "#7CFFB2", Warning = "#FFF01F", PageBackground = "#0A100A",
            TabOpacity = 50, Glow = true,
        },
        new()
        {
            Id = "neon-sunset", Name = "Neon Sunset", IsDark = true,
            Frame = "#1A0812", FrameGradient = "#2E0F0A", Surface = "#24101A", SurfaceAlt = "#2E1622", Hover = "#3B1D2C", Border = "#4A2234",
            Text = "#FFF1E8", TextMuted = "#C9A79A", Accent = "#FF7A18", AccentText = "#1F0A00",
            Danger = "#FF4D6D", Success = "#8CFFB0", Warning = "#FFD23F", PageBackground = "#1D0A14",
            TabOpacity = 60, Glow = true,
        },
    };

    /// <summary>Bright accent colours offered as one-click picks in the theme editor.</summary>
    public static IReadOnlyList<(string Name, string Color)> NeonAccents { get; } =
    [
        ("Cyan", "#00F0FF"),
        ("Hot pink", "#FF2BD6"),
        ("Lime", "#39FF14"),
        ("Yellow", "#FFF01F"),
        ("Orange", "#FF7A18"),
        ("Red", "#FF3131"),
        ("Violet", "#B026FF"),
        ("Electric blue", "#2979FF"),
    ];

    public static Theme Default => All[0];

    public static Theme? Find(string id) => All.FirstOrDefault(t => t.Id == id);

    public static bool IsPreset(string id) => All.Any(t => t.Id == id);

    /// <summary>Finds a theme by id among presets and the profile's custom themes, falling back to the default.</summary>
    public static Theme Resolve(string? id, IEnumerable<Theme> customThemes)
    {
        if (!string.IsNullOrEmpty(id))
        {
            var custom = customThemes.FirstOrDefault(t => t.Id == id);
            if (custom != null && custom.Validate().Count == 0)
            {
                return custom;
            }

            var preset = Find(id);
            if (preset != null)
            {
                return preset;
            }
        }

        return Default;
    }
}
