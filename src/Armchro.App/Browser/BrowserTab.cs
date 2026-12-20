using System.Windows.Media;
using Armchro.App.Infrastructure;
using Armchro.App.Services;
using Armchro.Core.Privacy;
using Microsoft.Web.WebView2.Wpf;

namespace Armchro.App.Browser;

public enum TabLifecycle
{
    /// <summary>Restored from a session or opened in the background; the engine is created when it is first shown.</summary>
    NotLoaded,
    Live,
    Sleeping,
    Unloaded,
    Crashed,
}

/// <summary>State of one browser tab, independent of its (possibly unloaded) web view.</summary>
public sealed class BrowserTab : ObservableObject
{
    private string _title = "New tab";
    private string _url = string.Empty;
    private ImageSource? _favicon;
    private bool _isLoading;
    private bool _canGoBack;
    private bool _canGoForward;
    private bool _isPlayingAudio;
    private bool _isMuted;
    private bool _isPinned;
    private bool _isActive;
    private int _blockedCount;
    private double _zoom = 1.0;
    private TabLifecycle _lifecycle = TabLifecycle.NotLoaded;
    private PermissionPrompt? _pendingPermission;
    private string? _blockedPopupUrl;
    private SiteSecurity _security = SiteSecurity.None;

    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>
    /// Secret for Armchro's own pages in this tab (new tab page, warning page): Armchro opens them with it in the
    /// fragment and only honours actions that carry it, so no web page (an opener scripting a pop-up, a page
    /// navigating itself) can open an internal page or trigger an internal action such as "Continue to the site".
    /// </summary>
    public string InternalToken { get; } = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

    public WebView2? WebView { get; set; }

    /// <summary>URL to load when the web view is created (lazy tabs, unloaded tabs).</summary>
    public string? PendingUrl { get; set; }

    /// <summary>Top-level URL currently being navigated to (used to tell the page document from frames).</summary>
    public string? NavigatingUrl { get; set; }

    /// <summary>Host of the committed top-level page; the "first party" for blocking decisions.</summary>
    public string? PageHost { get; set; }

    public PageExceptionFlags PageExceptions { get; set; }

    public bool BlockingPausedForSite { get; set; }

    public HashSet<string> BypassedDangerousHosts { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The address Armchro itself last blocked in this tab and showed the warning page for. "Continue to the site"
    /// is only honoured for exactly this address, so a page that opens a copy of the warning page (or redirects to
    /// the internal action address) cannot switch off the malicious-site protection for another address.
    /// </summary>
    public string? LastBlockedUrl { get; set; }

    public Dictionary<FilterCategory, int> BlockedByCategory { get; } = new();

    /// <summary>Id of the document-start script that exposes navigator.globalPrivacyControl.</summary>
    public string? GpcScriptId { get; set; }

    /// <summary>Id and text of the document-start YouTube ad script currently registered for this tab (null: none).</summary>
    public string? YouTubeScriptId { get; set; }

    public string? YouTubeScriptText { get; set; }

    public DateTime LastActivated { get; set; } = DateTime.Now;

    public BrowserTab? Opener { get; set; }

    public string Title
    {
        get => _title;
        set => Set(ref _title, string.IsNullOrWhiteSpace(value) ? "Untitled" : Armchro.Core.Navigation.UrlPrivacy.RedactText(value));
    }

    /// <summary>
    /// The page address without any <c>user:password@</c> part: this value is shown and saved (session,
    /// history, bookmarks), so the password typed into an address never reaches the screen or the disk.
    /// The engine keeps the credentials it needs for the page itself.
    /// </summary>
    public string Url
    {
        get => _url;
        set
        {
            if (Set(ref _url, Armchro.Core.Navigation.UrlPrivacy.StripCredentials(value ?? string.Empty)))
            {
                OnPropertyChanged(nameof(DisplayUrl));
                OnPropertyChanged(nameof(IsInternalPage));
            }
        }
    }

    public string DisplayUrl => WebAssets.DisplayUrl(Url);

    public bool IsInternalPage => WebAssets.IsInternal(Url);

    public ImageSource? Favicon
    {
        get => _favicon;
        set => Set(ref _favicon, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        set => Set(ref _isLoading, value);
    }

    public bool CanGoBack
    {
        get => _canGoBack;
        set => Set(ref _canGoBack, value);
    }

    public bool CanGoForward
    {
        get => _canGoForward;
        set => Set(ref _canGoForward, value);
    }

    public bool IsPlayingAudio
    {
        get => _isPlayingAudio;
        set
        {
            if (Set(ref _isPlayingAudio, value))
            {
                OnPropertyChanged(nameof(ShowAudioIndicator));
            }
        }
    }

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (Set(ref _isMuted, value))
            {
                OnPropertyChanged(nameof(ShowAudioIndicator));
            }
        }
    }

    public bool ShowAudioIndicator => IsPlayingAudio || IsMuted;

    public bool IsPinned
    {
        get => _isPinned;
        set => Set(ref _isPinned, value);
    }

    private TabGroup? _group;

    /// <summary>The tab group this tab belongs to. Changed only by MainWindow, which keeps a group's tabs together.</summary>
    public TabGroup? Group
    {
        get => _group;
        set => Set(ref _group, value);
    }

    public bool IsActive
    {
        get => _isActive;
        set => Set(ref _isActive, value);
    }

    public int BlockedCount
    {
        get => _blockedCount;
        set => Set(ref _blockedCount, value);
    }

    public double Zoom
    {
        get => _zoom;
        set
        {
            if (Set(ref _zoom, value))
            {
                OnPropertyChanged(nameof(ZoomText));
                OnPropertyChanged(nameof(IsZoomed));
            }
        }
    }

    public string ZoomText => $"{Math.Round(Zoom * 100)}%";

    public bool IsZoomed => Math.Abs(Zoom - 1.0) > 0.001;

    public TabLifecycle Lifecycle
    {
        get => _lifecycle;
        set
        {
            if (Set(ref _lifecycle, value))
            {
                OnPropertyChanged(nameof(IsDormant));
                OnPropertyChanged(nameof(IsCrashed));
            }
        }
    }

    /// <summary>Sleeping or unloaded: shown faded in the tab strip.</summary>
    public bool IsDormant => Lifecycle is TabLifecycle.Sleeping or TabLifecycle.Unloaded;

    public bool IsCrashed => Lifecycle == TabLifecycle.Crashed;

    /// <summary>Why the page cannot be shown (null: the page's own process crashed). Shown on the crash panel.</summary>
    public string? FailureReason { get; set; }

    /// <summary>What screen readers announce for the tab in the tab strip (UI Automation uses the item's text).</summary>
    public override string ToString()
    {
        var name = string.IsNullOrWhiteSpace(Title) ? "New tab" : Title;
        var state = new List<string>();
        if (IsActive)
        {
            state.Add("current tab");
        }

        if (IsPinned)
        {
            state.Add("pinned");
        }

        if (Group is { } group)
        {
            state.Add(group.Name.Length == 0 ? "in a group" : "in group " + group.Name);
        }

        if (IsCrashed)
        {
            state.Add("crashed");
        }

        if (IsPlayingAudio)
        {
            state.Add("playing audio");
        }

        return state.Count == 0 ? name : name + " (" + string.Join(", ", state) + ")";
    }

    public PermissionPrompt? PendingPermission
    {
        get => _pendingPermission;
        set => Set(ref _pendingPermission, value);
    }

    public string? BlockedPopupUrl
    {
        get => _blockedPopupUrl;
        set => Set(ref _blockedPopupUrl, value);
    }

    public SiteSecurity Security
    {
        get => _security;
        set => Set(ref _security, value);
    }

    /// <summary>Main-frame id reported by the engine (used to map renderer processes to tabs).</summary>
    public uint? FrameId { get; set; }

    /// <summary>The page's iframes (also cross-site ones), for checking typed text inside them.</summary>
    public List<Microsoft.Web.WebView2.Core.CoreWebView2Frame> Frames { get; } = new();

    /// <summary>When the tab last played sound (a recently audible tab counts as in use).</summary>
    public DateTime? LastAudible { get; set; }

    /// <summary>The current page was allowed to use the camera or microphone, or started screen sharing.</summary>
    public bool UsesCaptureDevices { get; set; }

    /// <summary>Typed-text check taken right before the tab went to sleep (a sleeping page cannot change).</summary>
    public Armchro.Core.Performance.UnsavedWork? UnsavedWorkBeforeSleep { get; set; }
}
