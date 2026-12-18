using Android.Content;
using Android.Views;
using Android.Widget;
using Color = Android.Graphics.Color;
using View = Android.Views.View;
using ArmchroTheme = Armchro.Core.Themes.Theme;

namespace Armchro.Mobile;

/// <summary>Builds the scrollable rows of the settings and theme dialogs in the theme's colours.</summary>
public sealed class SettingsPage
{
    private readonly Context _context;
    private readonly ThemeStyle _style;
    private readonly LinearLayout _list;

    public SettingsPage(Context context, ThemeStyle style)
    {
        _context = context;
        _style = style;
        _list = new LinearLayout(context) { Orientation = Orientation.Vertical };
        _list.SetPadding(0, _style.Dp(4), 0, _style.Dp(8));
        var scroll = new ScrollView(context);
        scroll.AddView(_list, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        View = scroll;
    }

    public View View { get; }

    private int Dp(double v) => _style.Dp(v);

    private TextView Text(string text, float size, Color color)
    {
        var view = new TextView(_context) { Text = text, TextSize = size };
        view.SetTextColor(color);
        return view;
    }

    public void Section(string title)
    {
        var header = Text(title.ToUpperInvariant(), 12, _style.Accent);
        header.LetterSpacing = 0.08f;
        header.SetPadding(Dp(24), Dp(18), Dp(24), Dp(6));
        _list.AddView(header);
    }

    public void Hint(string text)
    {
        var hint = Text(text, 12, _style.TextMuted);
        hint.SetPadding(Dp(24), 0, Dp(24), Dp(8));
        _list.AddView(hint);
    }

    public void Row(string title, string? summary, Action? onClick, string? actionLabel = null)
    {
        var row = new LinearLayout(_context) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetPadding(Dp(24), Dp(10), Dp(20), Dp(10));
        row.SetMinimumHeight(Dp(52));
        var texts = new LinearLayout(_context) { Orientation = Orientation.Vertical };
        texts.AddView(Text(title, 16, _style.Text));
        if (!string.IsNullOrEmpty(summary))
        {
            texts.AddView(Text(summary, 13, _style.TextMuted));
        }

        row.AddView(texts, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        if (onClick is not null)
        {
            if (actionLabel is not null)
            {
                var action = Text(actionLabel, 14, _style.Accent);
                action.SetPadding(Dp(12), Dp(8), 0, Dp(8));
                row.AddView(action);
            }

            row.Clickable = true;
            row.Click += (_, _) => onClick();
            row.Background = _style.Rounded(Color.Transparent, 0);
            row.Foreground = Ripple();
        }

        _list.AddView(row);
    }

    public void Toggle(string title, string? summary, bool initial, Action<bool> onChanged)
    {
        var row = new LinearLayout(_context) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetPadding(Dp(24), Dp(8), Dp(16), Dp(8));
        row.SetMinimumHeight(Dp(52));
        var texts = new LinearLayout(_context) { Orientation = Orientation.Vertical };
        texts.AddView(Text(title, 16, _style.Text));
        if (!string.IsNullOrEmpty(summary))
        {
            texts.AddView(Text(summary, 13, _style.TextMuted));
        }

        row.AddView(texts, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        var toggle = new Switch(_context) { Checked = initial, ContentDescription = title };
        TintSwitch(toggle);
        toggle.CheckedChange += (_, e) => onChanged(e.IsChecked);
        row.AddView(toggle);
        row.Click += (_, _) => toggle.Toggle();
        _list.AddView(row);
    }

    public void Slider(string title, string valueText, int initial, Func<int, string> onPreview, Action<int> onCommit)
    {
        var block = new LinearLayout(_context) { Orientation = Orientation.Vertical };
        block.SetPadding(Dp(24), Dp(10), Dp(24), Dp(2));
        var header = new LinearLayout(_context) { Orientation = Orientation.Horizontal };
        header.AddView(Text(title, 16, _style.Text), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        var value = Text(valueText, 14, _style.Accent);
        header.AddView(value);
        block.AddView(header);
        var slider = new SeekBar(_context) { Max = 10, Progress = (int)Math.Round(initial / 10.0), ContentDescription = "Tab background opacity" };
        slider.ProgressTintList = Android.Content.Res.ColorStateList.ValueOf(_style.Accent);
        slider.ThumbTintList = Android.Content.Res.ColorStateList.ValueOf(_style.Accent);
        slider.ProgressChanged += (_, e) => value.Text = onPreview(e.Progress * 10);
        slider.StopTrackingTouch += (_, _) => onCommit(slider.Progress * 10);
        block.AddView(slider, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(40)));
        var scale = new LinearLayout(_context) { Orientation = Orientation.Horizontal };
        scale.AddView(Text("Invisible", 11, _style.TextMuted), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        scale.AddView(Text("Solid", 11, _style.TextMuted));
        block.AddView(scale);
        _list.AddView(block);
    }

    public void ThemeRow(ArmchroTheme theme, bool selected, Action onClick)
    {
        var preview = new ThemeStyle(theme, _context.Resources!.DisplayMetrics!.Density);
        var row = new LinearLayout(_context) { Orientation = Orientation.Horizontal, Clickable = true };
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetPadding(Dp(20), Dp(8), Dp(20), Dp(8));

        // Small preview: frame (with gradient), a tab in the theme's tab look and the accent colour.
        var swatch = new FrameLayout(_context) { Background = preview.FrameBackground() };
        swatch.ClipToOutline = true;
        var tab = new View(_context) { Background = preview.ActiveTabBackground() };
        swatch.AddView(tab, new FrameLayout.LayoutParams(Dp(34), Dp(16)) { LeftMargin = Dp(6), TopMargin = Dp(6) });
        var accent = new View(_context) { Background = preview.Rounded(preview.Accent, Dp(5)) };
        swatch.AddView(accent, new FrameLayout.LayoutParams(Dp(10), Dp(10)) { LeftMargin = Dp(44), TopMargin = Dp(9) });
        row.AddView(swatch, new LinearLayout.LayoutParams(Dp(62), Dp(30)) { RightMargin = Dp(14) });

        var texts = new LinearLayout(_context) { Orientation = Orientation.Vertical };
        texts.AddView(Text(theme.Name, 16, selected ? _style.Accent : _style.Text));
        var details = new List<string> { theme.IsDark ? "Dark" : "Light", ArmchroTheme.DescribeTabOpacity(theme.TabOpacity) + " tabs" };
        if (theme.Glow)
        {
            details.Add("neon glow");
        }

        texts.AddView(Text(string.Join(" · ", details), 12, _style.TextMuted));
        row.AddView(texts, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
        if (selected)
        {
            row.AddView(Text("✓", 18, _style.Accent));
        }

        row.Foreground = Ripple();
        row.Click += (_, _) => onClick();
        row.ContentDescription = theme.Name + (selected ? ", selected" : string.Empty);
        _list.AddView(row);
    }

    private Android.Graphics.Drawables.Drawable? Ripple()
    {
        var value = new Android.Util.TypedValue();
        return _context.Theme!.ResolveAttribute(Android.Resource.Attribute.SelectableItemBackground, value, true)
            ? _context.GetDrawable(value.ResourceId)
            : null;
    }

    private void TintSwitch(Switch toggle)
    {
        var states = new[] { new[] { Android.Resource.Attribute.StateChecked }, Array.Empty<int>() };
        toggle.ThumbTintList = new Android.Content.Res.ColorStateList(states, new int[] { _style.Accent.ToArgb(), _style.TextMuted.ToArgb() });
        toggle.TrackTintList = new Android.Content.Res.ColorStateList(states, new int[] { ThemeStyle.WithAlpha(_style.Accent, 0.5).ToArgb(), ThemeStyle.WithAlpha(_style.TextMuted, 0.35).ToArgb() });
    }
}
