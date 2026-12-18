using System.Text;
using Android.Graphics;
using Android.OS;
using Android.Runtime;
using Android.Webkit;
using Armchro.Core.Navigation;
using Armchro.Core.Privacy;
using Armchro.Core.Logging;

namespace Armchro.Mobile;

/// <summary>Navigation, ad and tracker blocking and the dangerous-site check for one tab.</summary>
public sealed class TabWebViewClient : WebViewClient
{
    private static readonly IDictionary<string, string> NoHeaders = new Dictionary<string, string>();
    private readonly MainActivity _activity;
    private readonly BrowserTab _tab;
    private readonly MobileServices _services;

    public TabWebViewClient(MainActivity activity, BrowserTab tab, MobileServices services)
    {
        _activity = activity;
        _tab = tab;
        _services = services;
    }

    public override bool ShouldOverrideUrlLoading(WebView? view, IWebResourceRequest? request)
    {
        var url = request?.Url?.ToString();
        if (url is null)
        {
            return false;
        }

        if (url.StartsWith("armchro:", StringComparison.OrdinalIgnoreCase))
        {
            _activity.HandleInternalLink(_tab, url);
            return true;
        }

        if (MobileServices.IsWebUrl(url) || url.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // tel:, mailto:, intent:, market: and app links open in another app, only after a tap and a confirmation.
        _activity.OpenExternal(url, request!.HasGesture);
        return true;
    }

    public override WebResourceResponse? ShouldInterceptRequest(WebView? view, IWebResourceRequest? request)
    {
        try
        {
            var url = request?.Url?.ToString();
            if (url is null || !(url.StartsWith("http", StringComparison.OrdinalIgnoreCase) || url.StartsWith("ws", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            if (request!.IsForMainFrame)
            {
                _tab.PageHost = DomainUtils.GetHost(url);
                _tab.PageFlags = _services.PageExceptions(url);
                _tab.ResetBlocked();
                var danger = _services.CheckDangerous(url);
                if (danger.Blocked)
                {
                    var html = _activity.DangerousPageHtml(url, _services.ListName(danger));
                    _activity.RunOnUiThread(() => _activity.OnDangerousSiteBlocked(_tab));
                    return new WebResourceResponse("text/html", "utf-8", 200, "OK", NoHeaders,
                        new MemoryStream(Encoding.UTF8.GetBytes(html)));
                }

                return null;
            }

            var type = GuessType(url, request);
            var result = _services.CheckRequest(url, _tab.PageHost, type, _tab.PageFlags);
            if (!result.Blocked)
            {
                return null;
            }

            _tab.AddBlocked();
            Interlocked.Increment(ref _services.BlockedTotal);
            _activity.OnRequestBlocked(_tab);
            return new WebResourceResponse("text/plain", "utf-8", 403, "Blocked by Armchro", NoHeaders, new MemoryStream(Array.Empty<byte>()));
        }
        catch (Exception ex)
        {
            Log.Warn("Request check failed; the request was allowed.", ex);
            return null;
        }
    }

    /// <summary>
    /// Android WebView does not say what kind of resource a request is (WebView2 does), so it is guessed from the
    /// Accept header and the file extension. Requests that could be either a script or a fetch count as both.
    /// </summary>
    internal static ResourceType GuessType(string url, IWebResourceRequest request)
    {
        string? accept = null;
        if (request.RequestHeaders is { } headers)
        {
            foreach (var pair in headers)
            {
                if (string.Equals(pair.Key, "Accept", StringComparison.OrdinalIgnoreCase))
                {
                    accept = pair.Value;
                    break;
                }
            }
        }

        if (accept is not null)
        {
            if (accept.StartsWith("text/css", StringComparison.OrdinalIgnoreCase))
            {
                return ResourceType.Stylesheet;
            }

            if (accept.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                return ResourceType.Image;
            }

            if (accept.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
            {
                return ResourceType.Subdocument;
            }

            if (accept.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase) || accept.Contains("application/json", StringComparison.OrdinalIgnoreCase))
            {
                return ResourceType.XmlHttpRequest;
            }
        }

        if (url.StartsWith("ws", StringComparison.OrdinalIgnoreCase))
        {
            return ResourceType.WebSocket;
        }

        var path = PathOf(url);
        var dot = path.LastIndexOf('.');
        var ext = dot >= 0 && dot > path.LastIndexOf('/') ? path[(dot + 1)..].ToLowerInvariant() : string.Empty;
        return ext switch
        {
            "js" or "mjs" => ResourceType.Script,
            "css" => ResourceType.Stylesheet,
            "png" or "jpg" or "jpeg" or "gif" or "webp" or "svg" or "ico" or "avif" or "bmp" => ResourceType.Image,
            "woff" or "woff2" or "ttf" or "otf" or "eot" => ResourceType.Font,
            "mp4" or "webm" or "m3u8" or "mp3" or "m4a" or "ogg" or "ts" or "m4s" or "mpd" => ResourceType.Media,
            "html" or "htm" => ResourceType.Subdocument,
            _ => ResourceType.Script | ResourceType.XmlHttpRequest | ResourceType.Ping | ResourceType.Other,
        };
    }

    private static string PathOf(string url)
    {
        var start = url.IndexOf("://", StringComparison.Ordinal);
        start = start < 0 ? 0 : url.IndexOf('/', start + 3);
        if (start < 0)
        {
            return string.Empty;
        }

        var end = url.IndexOfAny(new[] { '?', '#' }, start);
        return end < 0 ? url[start..] : url[start..end];
    }

    public override void OnPageStarted(WebView? view, string? url, Bitmap? favicon)
    {
        base.OnPageStarted(view, url, favicon);
        _activity.OnPageStarted(_tab, url ?? string.Empty, favicon);
    }

    public override void OnPageCommitVisible(WebView? view, string? url)
    {
        base.OnPageCommitVisible(view, url);
        InjectCosmeticCss(view);
    }

    public override void OnPageFinished(WebView? view, string? url)
    {
        base.OnPageFinished(view, url);
        InjectCosmeticCss(view);
        _activity.OnPageFinished(_tab, url ?? string.Empty);
    }

    public override void DoUpdateVisitedHistory(WebView? view, string? url, bool isReload)
    {
        base.DoUpdateVisitedHistory(view, url, isReload);
        _activity.OnUrlChanged(_tab, url ?? string.Empty);
    }

    public override void OnReceivedSslError(WebView? view, SslErrorHandler? handler, Android.Net.Http.SslError? error)
    {
        // Never continue on a certificate error: the connection could be intercepted.
        handler?.Cancel();
        _activity.OnCertificateError(_tab, error?.Url);
    }

    public override bool OnRenderProcessGone(WebView? view, RenderProcessGoneDetail? detail)
    {
        Log.Warn($"The web content process stopped (crashed: {detail?.DidCrash()}); the tab is reloaded.");
        _activity.OnRendererGone(_tab);
        return true;
    }

    private void InjectCosmeticCss(WebView? view)
    {
        if (view is null)
        {
            return;
        }

        try
        {
            var css = _services.CosmeticCss(_tab.PageHost, _tab.PageFlags);
            if (css.Length > 0)
            {
                view.EvaluateJavascript(FilterEngine.BuildCssInjectionScript(css), null);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not hide ad elements on the page.", ex);
        }
    }
}

/// <summary>Progress, titles, pop-ups, file uploads, full screen video and permission requests.</summary>
public sealed class TabChromeClient : WebChromeClient
{
    private readonly MainActivity _activity;
    private readonly BrowserTab _tab;

    public TabChromeClient(MainActivity activity, BrowserTab tab)
    {
        _activity = activity;
        _tab = tab;
    }

    public override void OnProgressChanged(WebView? view, int newProgress)
    {
        base.OnProgressChanged(view, newProgress);
        _activity.OnProgress(_tab, newProgress);
    }

    public override void OnReceivedTitle(WebView? view, string? title)
    {
        base.OnReceivedTitle(view, title);
        _activity.OnTitle(_tab, title ?? string.Empty);
    }

    public override void OnReceivedIcon(WebView? view, Bitmap? icon)
    {
        base.OnReceivedIcon(view, icon);
        _activity.OnIcon(_tab, icon);
    }

    public override bool OnCreateWindow(WebView? view, bool isDialog, bool isUserGesture, Message? resultMsg)
    {
        if (!isUserGesture || resultMsg?.Obj is not WebView.WebViewTransport transport)
        {
            _activity.OnPopupBlocked(_tab);
            return false;
        }

        var tab = _activity.CreateTab(null, select: true, opener: _tab);
        transport.WebView = tab.View;
        resultMsg.SendToTarget();
        return true;
    }

    public override void OnCloseWindow(WebView? window)
    {
        base.OnCloseWindow(window);
        if (_tab.Opener is not null)
        {
            _activity.CloseTab(_tab);
        }
    }

    public override bool OnShowFileChooser(WebView? webView, IValueCallback? filePathCallback, FileChooserParams? fileChooserParams)
        => filePathCallback is not null && fileChooserParams is not null && _activity.ShowFileChooser(filePathCallback, fileChooserParams);

    public override void OnShowCustomView(Android.Views.View? view, ICustomViewCallback? callback)
    {
        if (view is not null && callback is not null)
        {
            _activity.ShowFullscreen(view, callback);
        }
    }

    public override void OnHideCustomView() => _activity.HideFullscreen();

    public override void OnPermissionRequest(PermissionRequest? request)
    {
        // Camera and microphone are not supported in this version: refuse instead of granting silently.
        request?.Deny();
        _activity.OnPermissionDenied(_tab, "camera or microphone");
    }

    public override void OnGeolocationPermissionsShowPrompt(string? origin, GeolocationPermissions.ICallback? callback)
    {
        callback?.Invoke(origin, false, false);
        _activity.OnPermissionDenied(_tab, "location");
    }
}

/// <summary>Find-in-page results.</summary>
public sealed class FindListener : Java.Lang.Object, WebView.IFindListener
{
    private readonly Action<int, int, bool> _onResult;

    public FindListener(Action<int, int, bool> onResult) => _onResult = onResult;

    public void OnFindResultReceived(int activeMatchOrdinal, int numberOfMatches, bool isDoneCounting)
        => _onResult(activeMatchOrdinal, numberOfMatches, isDoneCounting);
}

/// <summary>Downloads started by a page.</summary>
public sealed class TabDownloadListener : Java.Lang.Object, IDownloadListener
{
    private readonly MainActivity _activity;
    private readonly BrowserTab _tab;

    public TabDownloadListener(MainActivity activity, BrowserTab tab)
    {
        _activity = activity;
        _tab = tab;
    }

    public void OnDownloadStart(string? url, string? userAgent, string? contentDisposition, string? mimetype, long contentLength)
        => _activity.OnDownloadRequested(_tab, url ?? string.Empty, userAgent, contentDisposition, mimetype, contentLength);
}

/// <summary>Receives the link address of a long-pressed image link (WebView.RequestFocusNodeHref).</summary>
public sealed class HrefHandler : Handler
{
    private readonly Action<string?, string?> _onResult;

    public HrefHandler(Action<string?, string?> onResult)
        : base(Looper.MainLooper!)
    {
        _onResult = onResult;
    }

    public override void HandleMessage(Message msg)
        => _onResult(msg.Data?.GetString("url"), msg.Data?.GetString("src"));
}
