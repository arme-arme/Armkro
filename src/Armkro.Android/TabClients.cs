using System.Text;
using Android.Graphics;
using Android.OS;
using Android.Runtime;
using Android.Webkit;
using Armkro.Core.Navigation;
using Armkro.Core.Privacy;
using Armkro.Core.Logging;

namespace Armkro.Mobile;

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

        if (url.StartsWith("armkro:", StringComparison.OrdinalIgnoreCase))
        {
            _activity.HandleInternalLink(_tab, url, request!.HasGesture);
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
            return new WebResourceResponse("text/plain", "utf-8", 403, "Blocked by Armkro", NoHeaders, new MemoryStream(Array.Empty<byte>()));
        }
        catch (Exception ex)
        {
            Log.Warn("Request check failed; the request was allowed.", ex);
            return null;
        }
    }

    /// <summary>The kind of request, guessed from its headers and address (see <see cref="RequestTypeGuess"/>).</summary>
    internal static ResourceType GuessType(string url, IWebResourceRequest request)
    {
        string? accept = null;
        var ping = false;
        if (request.RequestHeaders is { } headers)
        {
            foreach (var pair in headers)
            {
                if (string.Equals(pair.Key, "Accept", StringComparison.OrdinalIgnoreCase))
                {
                    accept = pair.Value;
                }
                else if (string.Equals(pair.Key, "Ping-To", StringComparison.OrdinalIgnoreCase) || string.Equals(pair.Key, "Ping-From", StringComparison.OrdinalIgnoreCase))
                {
                    ping = true;
                }
            }
        }

        return RequestTypeGuess.Guess(url, accept, ping);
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
