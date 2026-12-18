using Android.Content;
using Android.Text;
using Android.Views;
using Android.Widget;
using View = Android.Views.View;

namespace Armchro.Mobile;

public sealed record Suggestion(string Title, string Detail, string Url, int Kind)
{
    public const int AddressKind = 0;
    public const int SearchKind = 1;
    public const int BookmarkKind = 2;
    public const int HistoryKind = 3;

    public string Glyph => Kind switch
    {
        AddressKind => "→",
        SearchKind => "⌕",
        BookmarkKind => "★",
        _ => "◷",
    };
}

/// <summary>Two-line rows (title and address) used for suggestions, bookmarks and history.</summary>
public sealed class SuggestionAdapter : BaseAdapter<Suggestion>
{
    private readonly Context _context;
    private List<Suggestion> _items = new();

    public SuggestionAdapter(Context context) => _context = context;

    public ThemeStyle? Style { get; set; }

    public override int Count => _items.Count;

    public override Suggestion this[int position] => _items[position];

    public void SetItems(List<Suggestion> items)
    {
        _items = items;
        NotifyDataSetChanged();
    }

    public override long GetItemId(int position) => position;

    public override View GetView(int position, View? convertView, ViewGroup? parent)
    {
        var item = _items[position];
        var style = Style;
        var density = _context.Resources!.DisplayMetrics!.Density;
        int Dp(double v) => (int)Math.Round(v * density);

        var row = convertView as LinearLayout;
        TextView glyph;
        TextView title;
        TextView detail;
        if (row?.Tag is RowViews views)
        {
            (glyph, title, detail) = (views.Glyph, views.Title, views.Detail);
        }
        else
        {
            row = new LinearLayout(_context) { Orientation = Orientation.Horizontal };
            row.SetGravity(GravityFlags.CenterVertical);
            row.SetPadding(Dp(14), Dp(10), Dp(14), Dp(10));
            row.SetMinimumHeight(Dp(52));
            glyph = new TextView(_context) { TextSize = 16, Gravity = GravityFlags.Center };
            row.AddView(glyph, new LinearLayout.LayoutParams(Dp(28), ViewGroup.LayoutParams.WrapContent) { RightMargin = Dp(10) });
            var texts = new LinearLayout(_context) { Orientation = Orientation.Vertical };
            title = new TextView(_context) { TextSize = 15 };
            title.SetSingleLine(true);
            title.Ellipsize = TextUtils.TruncateAt.End;
            detail = new TextView(_context) { TextSize = 12 };
            detail.SetSingleLine(true);
            detail.Ellipsize = TextUtils.TruncateAt.Middle;
            texts.AddView(title);
            texts.AddView(detail);
            row.AddView(texts, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f));
            row.Tag = new RowViews(glyph, title, detail);
        }

        glyph.Text = item.Glyph;
        title.Text = item.Title;
        detail.Text = item.Detail;
        detail.Visibility = string.IsNullOrEmpty(item.Detail) ? ViewStates.Gone : ViewStates.Visible;
        if (style is not null)
        {
            glyph.SetTextColor(item.Kind == Suggestion.BookmarkKind ? style.Accent : style.TextMuted);
            title.SetTextColor(style.Text);
            detail.SetTextColor(style.TextMuted);
        }

        return row;
    }

    private sealed class RowViews : Java.Lang.Object
    {
        public RowViews(TextView glyph, TextView title, TextView detail)
        {
            Glyph = glyph;
            Title = title;
            Detail = detail;
        }

        public TextView Glyph { get; }

        public TextView Title { get; }

        public TextView Detail { get; }
    }
}
