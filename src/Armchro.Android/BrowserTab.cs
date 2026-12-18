using Android.Graphics;
using Android.Webkit;
using Android.Widget;
using Armchro.Core.Privacy;

namespace Armchro.Mobile;

/// <summary>One tab: its WebView and what the toolbar and tab strip show for it.</summary>
public sealed class BrowserTab
{
    private volatile string? _pageHost;
    private volatile int _pageFlags;
    private int _blockedCount;

    public BrowserTab(WebView view)
    {
        View = view;
    }

    public WebView View { get; set; }

    public string Url { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public bool IsNewTabPage { get; set; }

    public bool Loading { get; set; }

    public int Progress { get; set; }

    public bool DesktopMode { get; set; }

    /// <summary>A restored tab loads this address when it is first shown.</summary>
    public string? PendingUrl { get; set; }

    /// <summary>Opened by a page (target=_blank / window.open): Back closes it again when there is no history.</summary>
    public BrowserTab? Opener { get; set; }

    public Bitmap? Icon { get; set; }

    /// <summary>The YouTube ad script registered on <see cref="View"/> (null: none) and its text.</summary>
    public AndroidX.WebKit.IScriptHandler? YouTubeScript { get; set; }

    public string? YouTubeScriptText { get; set; }

    /// <summary>Host of the page shown in the tab; read on WebView's network thread.</summary>
    public string? PageHost
    {
        get => _pageHost;
        set => _pageHost = value;
    }

    public PageExceptionFlags PageFlags
    {
        get => (PageExceptionFlags)_pageFlags;
        set => _pageFlags = (int)value;
    }

    public int BlockedCount => Volatile.Read(ref _blockedCount);

    public void ResetBlocked() => Interlocked.Exchange(ref _blockedCount, 0);

    public int AddBlocked() => Interlocked.Increment(ref _blockedCount);

    // Tab strip views
    public FrameLayout? Chip { get; set; }

    public LinearLayout? ChipBody { get; set; }

    public ImageView? ChipIcon { get; set; }

    public TextView? ChipTitle { get; set; }

    public TextView? ChipClose { get; set; }

    public Android.Views.View? ChipIndicator { get; set; }

    public string DisplayTitle
        => IsNewTabPage ? "New tab"
            : !string.IsNullOrWhiteSpace(Title) ? Title
            : Armchro.Core.Navigation.DomainUtils.GetHost(Url) ?? (Url.Length > 0 ? Url : "New tab");
}
