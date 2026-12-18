using Android.Webkit;
using AndroidX.WebKit;
using Armchro.Core.Logging;
using Armchro.Core.Navigation;
using Armchro.Core.Privacy;

namespace Armchro.Mobile;

/// <summary>
/// The built-in YouTube ad script (Armchro.Core's <see cref="YouTubeAds"/>, the same script as on Windows). It is
/// registered on each tab's WebView as a document-start script limited to YouTube's own HTTPS origins, so it runs before
/// YouTube's player code in the page and in YouTube frames embedded in other sites. Older WebView versions without
/// document-start scripts get it when a YouTube page starts loading (top frame only, later than on Windows).
/// </summary>
public sealed partial class MainActivity
{
    private static bool? _documentStartSupported;

    private static bool DocumentStartSupported
        => _documentStartSupported ??= WebViewFeature.IsFeatureSupported(WebViewFeature.DocumentStartScript);

    /// <summary>Registers, replaces or removes the tab's YouTube ad script so it matches the current settings.</summary>
    private void UpdateYouTubeScript(BrowserTab tab)
    {
        try
        {
            var wanted = _services.YouTubeAdScript();
            if (wanted == tab.YouTubeScriptText || !DocumentStartSupported)
            {
                tab.YouTubeScriptText = wanted;
                return;
            }

            tab.YouTubeScript?.Remove();
            tab.YouTubeScript = null;
            tab.YouTubeScriptText = null;
            if (wanted is not null)
            {
                tab.YouTubeScript = WebViewCompat.AddDocumentStartJavaScript(tab.View, wanted, YouTubeAds.OriginRules.ToHashSet());
            }

            tab.YouTubeScriptText = wanted;
        }
        catch (Exception ex)
        {
            tab.YouTubeScriptText = null;
            Log.Warn("Could not update the YouTube ad script.", ex);
        }
    }

    /// <summary>A WebView was (re)created for the tab: any script registered on the previous one is gone.</summary>
    private void ResetYouTubeScript(BrowserTab tab)
    {
        tab.YouTubeScript = null;
        tab.YouTubeScriptText = null;
        UpdateYouTubeScript(tab);
    }

    /// <summary>Fallback for WebView versions without document-start scripts: runs the script as a YouTube page starts.</summary>
    private void RunYouTubeScriptFallback(BrowserTab tab, string url)
    {
        if (DocumentStartSupported || tab.YouTubeScriptText is not { } script || !YouTubeAds.IsYouTubeHost(DomainUtils.GetHost(url)))
        {
            return;
        }

        try
        {
            tab.View.EvaluateJavascript(script, null);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not run the YouTube ad script.", ex);
        }
    }

    private void OnSettingsSaved(object? sender, EventArgs e)
        => RunOnUiThread(() =>
        {
            foreach (var tab in _tabs)
            {
                UpdateYouTubeScript(tab);
            }
        });
}
