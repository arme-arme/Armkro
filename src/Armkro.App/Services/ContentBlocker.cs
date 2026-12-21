using Armkro.App.Browser;
using Armkro.Core.Logging;
using Armkro.Core.Navigation;
using Armkro.Core.Privacy;
using Microsoft.Web.WebView2.Core;

namespace Armkro.App.Services;

/// <summary>
/// Applies the filter engines to every request a tab makes. Runs on the UI thread for each request,
/// so it only does dictionary lookups and a few pattern checks.
/// </summary>
public sealed class ContentBlocker
{
    private const string BlockedReason = "Blocked by Armkro";
    private readonly ProfileContext _context;
    private readonly bool _isPrivate;

    public ContentBlocker(ProfileContext context, bool isPrivate)
    {
        _context = context;
        _isPrivate = isPrivate;
    }

    public PrivacyStats Stats => _isPrivate ? _context.PrivateStats : _context.Stats;

    private IEnumerable<string> PausedSites => _context.PausedSites(_isPrivate);

    public event Action<BrowserTab, BlockedRequest>? Blocked;

    public CategoryMask MaskFor(BrowserTab tab)
    {
        var p = _context.Settings.Privacy;
        var mask = CategoryMask.None;
        if (p.BlockMalicious)
        {
            mask |= CategoryMask.Malicious;
        }

        if (!p.BlockingEnabled || tab.BlockingPausedForSite || (tab.PageExceptions & PageExceptionFlags.Document) != 0)
        {
            return mask; // pausing ad blocking never turns off protection from dangerous sites
        }

        if (p.BlockAds)
        {
            mask |= CategoryMask.Ads;
        }

        if (p.BlockTrackers)
        {
            mask |= CategoryMask.Trackers;
        }

        if (p.BlockAnnoyances)
        {
            mask |= CategoryMask.Annoyances;
        }

        return mask | CategoryMask.Custom;
    }

    /// <summary>Recomputes page-level state when a tab commits a new top-level page.</summary>
    public void OnPageCommitted(BrowserTab tab, string url)
    {
        tab.PageHost = DomainUtils.GetHost(url);
        tab.BlockingPausedForSite = DomainUtils.SiteListContains(PausedSites, tab.PageHost);
        tab.PageExceptions = _context.Filters.Engine.GetPageExceptions(url) | _context.CustomEngine.GetPageExceptions(url);
    }

    public BlockResult CheckNavigation(string url)
    {
        if (!_context.Settings.Privacy.BlockMalicious)
        {
            return BlockResult.Allowed;
        }

        var result = _context.Filters.Engine.Match(url, null, ResourceType.Document, CategoryMask.Malicious);
        return result;
    }

    public string ListName(BlockResult result)
        => result.Category == FilterCategory.Custom ? "Custom rules" : _context.Filters.Engine.ListName(result.ListIndex);

    public void OnWebResourceRequested(BrowserTab tab, CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            var request = e.Request;
            var uri = request.Uri;
            if (!(uri.StartsWith("http", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("ws", StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            var privacy = _context.Settings.Privacy;
            if (privacy.SendGlobalPrivacyControl)
            {
                request.Headers.SetHeader("Sec-GPC", "1");
            }

            var context = e.ResourceContext;
            ResourceType type;
            if (context == CoreWebView2WebResourceContext.Document)
            {
                if (IsTopLevel(tab, uri))
                {
                    return; // top-level pages are checked in NavigationStarting (dangerous sites only)
                }

                type = ResourceType.Subdocument;
            }
            else
            {
                type = Map(context);
            }

            if (WebAssets.IsInternal(uri))
            {
                return;
            }

            var mask = MaskFor(tab);
            if (mask == CategoryMask.None)
            {
                return;
            }

            var pageHost = tab.PageHost;
            if (uri.Length > LongUrl)
            {
                // A very long address takes noticeably longer to check (a page can send megabytes): check it on a
                // worker thread so the windows stay responsive. The request waits for the answer, so nothing is let
                // through unchecked.
                var deferral = e.GetDeferral();
                var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                _ = Task.Run(() => Check(uri, pageHost, type, mask)).ContinueWith(t => dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        if (t.IsCompletedSuccessfully && t.Result is { } hit)
                        {
                            Block(tab, core, e, uri, pageHost, type, hit.Result, hit.ListName);
                        }
                        else if (t.IsFaulted)
                        {
                            Log.Warn("Request filtering failed for one request.", t.Exception);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("Request filtering failed for one request.", ex);
                    }
                    finally
                    {
                        deferral.Complete();
                    }
                }), TaskScheduler.Default);
                return;
            }

            if (Check(uri, pageHost, type, mask) is { } found)
            {
                Block(tab, core, e, uri, pageHost, type, found.Result, found.ListName);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Request filtering failed for one request.", ex);
        }
    }

    /// <summary>Addresses longer than this are checked on a worker thread (normal ones take well under a millisecond).</summary>
    internal const int LongUrl = 8 * 1024;

    /// <summary>The list and custom-rule decision for one request, or null when it is allowed. Thread-safe.</summary>
    private (BlockResult Result, string ListName)? Check(string uri, string? pageHost, ResourceType type, CategoryMask mask)
    {
        var custom = _context.CustomEngine;
        var engine = _context.Filters.Engine;
        var result = engine.Match(uri, pageHost, type, mask);
        if (result.Blocked)
        {
            return result.Category != FilterCategory.Malicious && custom.IsExcepted(uri, pageHost, type)
                ? null
                : (result, engine.ListName(result.ListIndex));
        }

        if ((mask & CategoryMask.Custom) == 0)
        {
            return null;
        }

        result = custom.Match(uri, pageHost, type, CategoryMask.Custom);
        return result.Blocked ? (result, "Custom rules") : null;
    }

    private void Block(BrowserTab tab, CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e, string uri, string? pageHost,
        ResourceType type, BlockResult result, string listName)
    {
        e.Response = core.Environment.CreateWebResourceResponse(null, 403, BlockedReason, "Content-Type: text/plain");
        tab.BlockedCount++;
        var blocked = new BlockedRequest(DateTime.Now, uri, pageHost, result.Category, result.Rule ?? string.Empty, listName, type);
        Stats.Record(blocked, DomainUtils.GetHost(uri) ?? uri);
        Blocked?.Invoke(tab, blocked);
    }

    /// <summary>
    /// Requests from service workers and shared workers. They belong to no tab: the first party is the site the
    /// worker runs for (its Referer or Origin), and a site where the user paused blocking stays paused.
    /// </summary>
    public void OnWorkerResourceRequested(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            var request = e.Request;
            var uri = request.Uri;
            if (!(uri.StartsWith("http", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("ws", StringComparison.OrdinalIgnoreCase)) || WebAssets.IsInternal(uri))
            {
                return;
            }

            var privacy = _context.Settings.Privacy;
            if (privacy.SendGlobalPrivacyControl)
            {
                request.Headers.SetHeader("Sec-GPC", "1");
            }

            var firstParty = HeaderHost(request, "Referer") ?? HeaderHost(request, "Origin");
            var mask = privacy.BlockMalicious ? CategoryMask.Malicious : CategoryMask.None;
            if (privacy.BlockingEnabled && !DomainUtils.SiteListContains(PausedSites, firstParty))
            {
                mask |= (privacy.BlockAds ? CategoryMask.Ads : CategoryMask.None) | (privacy.BlockTrackers ? CategoryMask.Trackers : CategoryMask.None)
                        | (privacy.BlockAnnoyances ? CategoryMask.Annoyances : CategoryMask.None) | CategoryMask.Custom;
            }

            if (mask == CategoryMask.None)
            {
                return;
            }

            var type = e.ResourceContext == CoreWebView2WebResourceContext.Document ? ResourceType.Subdocument : Map(e.ResourceContext);
            void Respond((BlockResult Result, string ListName) hit)
            {
                e.Response = core.Environment.CreateWebResourceResponse(null, 403, BlockedReason, "Content-Type: text/plain");
                Stats.Record(new BlockedRequest(DateTime.Now, uri, firstParty, hit.Result.Category, hit.Result.Rule ?? string.Empty, hit.ListName, type), DomainUtils.GetHost(uri) ?? uri);
            }

            if (uri.Length > LongUrl)
            {
                var deferral = e.GetDeferral();
                var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                _ = Task.Run(() => Check(uri, firstParty, type, mask)).ContinueWith(t => dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        if (t.IsCompletedSuccessfully && t.Result is { } hit)
                        {
                            Respond(hit);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("Request filtering failed for one worker request.", ex);
                    }
                    finally
                    {
                        deferral.Complete();
                    }
                }), TaskScheduler.Default);
                return;
            }

            if (Check(uri, firstParty, type, mask) is { } found)
            {
                Respond(found);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Request filtering failed for one worker request.", ex);
        }
    }

    private static string? HeaderHost(CoreWebView2WebResourceRequest request, string header)
    {
        try
        {
            return request.Headers.Contains(header) ? DomainUtils.GetHost(request.Headers.GetHeader(header)) : null;
        }
        catch
        {
            return null;
        }
    }

    public string CosmeticCss(BrowserTab tab)
    {
        var p = _context.Settings.Privacy;
        if (!p.BlockingEnabled || !p.CosmeticFiltering || tab.BlockingPausedForSite || tab.PageHost is null
            || (tab.PageExceptions & PageExceptionFlags.Document) != 0)
        {
            return string.Empty;
        }

        var css = _context.Filters.Engine.GetCosmeticCss(tab.PageHost, p.GenericCosmeticFiltering, tab.PageExceptions);
        var custom = _context.CustomEngine.GetCosmeticCss(tab.PageHost, includeGeneric: true, tab.PageExceptions);
        return css + custom;
    }

    /// <summary>
    /// The built-in YouTube ad script (see <see cref="YouTubeAds"/>), or null when ad blocking is off. The script gets the
    /// sites where blocking is paused (the user's allowlist, and YouTube hosts a rule excepts as a whole document) and
    /// checks them against the page in the tab, not against the frame it runs in.
    /// </summary>
    public string? YouTubeAdScript()
    {
        var p = _context.Settings.Privacy;
        if (!p.BlockingEnabled || !p.BlockAds)
        {
            return null;
        }

        var paused = PausedSites.Concat(YouTubeAds.Hosts.Where(h =>
            ((_context.Filters.Engine.GetPageExceptions("https://" + h + "/") | _context.CustomEngine.GetPageExceptions("https://" + h + "/")) & PageExceptionFlags.Document) != 0));
        return YouTubeAds.BuildScript(paused);
    }

    public static bool IsBlockedResponse(string? reason) => reason == BlockedReason;

    private static bool IsTopLevel(BrowserTab tab, string uri)
    {
        var navigating = tab.NavigatingUrl;
        if (navigating is null)
        {
            return false;
        }

        var hash = navigating.IndexOf('#');
        var target = hash >= 0 ? navigating[..hash] : navigating;
        return string.Equals(uri, target, StringComparison.Ordinal) || string.Equals(uri.TrimEnd('/'), target.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    }

    private static ResourceType Map(CoreWebView2WebResourceContext context) => context switch
    {
        CoreWebView2WebResourceContext.Stylesheet => ResourceType.Stylesheet,
        CoreWebView2WebResourceContext.Image => ResourceType.Image,
        CoreWebView2WebResourceContext.Media or CoreWebView2WebResourceContext.TextTrack => ResourceType.Media,
        CoreWebView2WebResourceContext.Font => ResourceType.Font,
        CoreWebView2WebResourceContext.Script => ResourceType.Script,
        CoreWebView2WebResourceContext.XmlHttpRequest or CoreWebView2WebResourceContext.Fetch or CoreWebView2WebResourceContext.EventSource
            => ResourceType.XmlHttpRequest,
        CoreWebView2WebResourceContext.Websocket => ResourceType.WebSocket,
        CoreWebView2WebResourceContext.Ping or CoreWebView2WebResourceContext.CspViolationReport => ResourceType.Ping,
        _ => ResourceType.Other,
    };
}
