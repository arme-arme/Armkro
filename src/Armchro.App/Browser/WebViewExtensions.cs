using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Armchro.App;

public static class WebViewExtensions
{
    /// <summary>
    /// The web view's engine object, or null when it has none yet or the engine's browser process has failed.
    /// After a browser-process failure the WPF control's CoreWebView2 property throws instead of returning null
    /// (measured with WebView2 150); every caller treats such a view like one without a page, until the
    /// recovery code disposes it.
    /// </summary>
    public static CoreWebView2? LiveCore(this WebView2? webView)
    {
        if (webView is null)
        {
            return null;
        }

        try
        {
            return webView.CoreWebView2;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
