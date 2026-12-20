using System.Windows.Media;
using Armchro.App.Infrastructure;
using Armchro.Core.Sessions;

namespace Armchro.App.Browser;

/// <summary>A named, coloured group of neighbouring tabs. Exists as long as a tab belongs to it.</summary>
public sealed class TabGroup : ObservableObject
{
    private static readonly Dictionary<TabGroupColor, Brush> Brushes = Enum.GetValues<TabGroupColor>().ToDictionary(c => c, CreateBrush);

    private string _name = string.Empty;
    private TabGroupColor _color = TabGroupColor.Blue;
    private bool _isCollapsed;
    private int _count;

    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];

    public string Name
    {
        get => _name;
        set
        {
            if (Set(ref _name, (value ?? string.Empty).Trim()))
            {
                OnPropertyChanged(nameof(Label));
                OnPropertyChanged(nameof(Initial));
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    public TabGroupColor Color
    {
        get => _color;
        set
        {
            if (Set(ref _color, value))
            {
                OnPropertyChanged(nameof(Brush));
            }
        }
    }

    public Brush Brush => BrushFor(Color);

    /// <summary>Only the label is shown; the group's tabs are hidden (their pages stay as they are).</summary>
    public bool IsCollapsed
    {
        get => _isCollapsed;
        set
        {
            if (Set(ref _isCollapsed, value))
            {
                OnPropertyChanged(nameof(AccessibleName));
                OnPropertyChanged(nameof(Label));
            }
        }
    }

    public int Count
    {
        get => _count;
        set
        {
            if (Set(ref _count, value))
            {
                OnPropertyChanged(nameof(AccessibleName));
                OnPropertyChanged(nameof(Label));
            }
        }
    }

    /// <summary>What the label shows: the name, and for a folded (or unnamed) group how many tabs it holds.</summary>
    public string Label => Name.Length == 0 ? Count.ToString() : IsCollapsed ? $"{Name} ({Count})" : Name;

    /// <summary>For the icon-only tab list.</summary>
    public string Initial => Name.Length == 0 ? "•" : System.Globalization.StringInfo.GetNextTextElement(Name).ToUpperInvariant();

    public string AccessibleName
        => $"Tab group {(Name.Length == 0 ? "without a name" : Name)}, {Count} {(Count == 1 ? "tab" : "tabs")}, {(IsCollapsed ? "folded; click to unfold" : "unfolded; click to fold")}";

    /// <summary>What screen readers announce for the group in the tab strip.</summary>
    public override string ToString() => AccessibleName;

    public static Brush BrushFor(TabGroupColor color) => Brushes.TryGetValue(color, out var brush) ? brush : Brushes[TabGroupColor.Grey];

    /// <summary>Light enough for dark text on every one of them, strong enough as a line on dark and light themes.</summary>
    private static Brush CreateBrush(TabGroupColor color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color switch
        {
            TabGroupColor.Blue => "#8AB4F8",
            TabGroupColor.Red => "#F28B82",
            TabGroupColor.Yellow => "#FDD663",
            TabGroupColor.Green => "#81C995",
            TabGroupColor.Pink => "#FF8BCB",
            TabGroupColor.Purple => "#C58AF9",
            TabGroupColor.Cyan => "#78D9EC",
            TabGroupColor.Orange => "#FCAD70",
            _ => "#BDC1C6",
        }));
        brush.Freeze();
        return brush;
    }
}
