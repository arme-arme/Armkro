using Armkro.App.Browser;
using Armkro.App.Infrastructure;
using Armkro.Core.Logging;
using Armkro.Core.Performance;
using Microsoft.Web.WebView2.Core;

namespace Armkro.App.Windows;

/// <summary>
/// Never discard text the user typed without asking. Every page (and every iframe, also cross-site ones)
/// counts trusted user input from the start; before a tab is closed or unloaded, Armkro checks whether a
/// form field still differs from its original value or an editor holds text the user typed. Closing or
/// unloading by hand then asks first; automatic unloading (timer, memory pressure) skips such tabs.
/// Search and password fields do not count as work (nobody loses a draft there).
/// </summary>
public partial class MainWindow
{
    /// <summary>
    /// A fixed name on purpose. It is readable by every page (Object.getOwnPropertyNames(window)); a random part made it
    /// one 48-bit value per Armkro process, the same in every profile and private window, which trackers could use to
    /// link them. It is defined before any page script runs and cannot be redefined, so a page cannot fake it either.
    /// </summary>
    internal const string EditCounterKey = "__armkroEdits";

    private static readonly string EditCounterScript =
        "(()=>{try{const k='" + EditCounterKey + "';if(Object.prototype.hasOwnProperty.call(window,k))return;let n=0;" +
        "Object.defineProperty(window,k,{get:()=>n,configurable:false,enumerable:false});" +
        "addEventListener('input',e=>{if(e.isTrusted)n++;},true);}catch(e){}})();";

    private static readonly string DetectionScript =
        "(()=>{try{const n=window['" + EditCounterKey + "']||0;if(!n)return 0;" +
        "const skip=['hidden','submit','button','reset','image','search','password'];" +
        "const changed=[...document.querySelectorAll('input,textarea,select')].some(el=>{if(el.disabled)return false;" +
        "if(el.tagName==='SELECT')return [...el.options].some(o=>o.selected!==o.defaultSelected);" +
        "const t=(el.type||'').toLowerCase();if(skip.includes(t))return false;" +
        "if(t==='checkbox'||t==='radio')return el.checked!==el.defaultChecked;" +
        "if(t==='file')return !!(el.files&&el.files.length);return el.value!==el.defaultValue;});" +
        "const edited=[...document.querySelectorAll('[contenteditable]')].some(el=>el.isContentEditable&&(el.textContent||'').trim().length>0);" +
        "return changed||edited?1:0;}catch(e){return -1;}})()";

    private bool _unsavedWorkChecked;

    /// <summary>Registers the input counter for every document of this web view; awaited before the first navigation.</summary>
    private async Task TrackUnsavedWorkAsync(BrowserTab tab, CoreWebView2 core)
    {
        core.FrameCreated += (_, e) => TrackFrame(tab, e.Frame);
        try
        {
            await core.AddScriptToExecuteOnDocumentCreatedAsync(EditCounterScript);
        }
        catch (Exception ex)
        {
            Log.Warn("Typed-text tracking could not be installed; this tab is treated as possibly holding typed text.", ex);
        }
    }

    private static void TrackFrame(BrowserTab tab, CoreWebView2Frame frame)
    {
        tab.Frames.Add(frame);
        frame.Destroyed += (_, _) => tab.Frames.Remove(frame);
        try
        {
            frame.FrameCreated += (_, e) => TrackFrame(tab, e.Frame); // nested iframes
        }
        catch (Exception)
        {
            // older runtimes: top-level iframes only
        }
    }

    /// <summary>Checks the page and all of its frames. A sleeping page is judged by the check taken before it slept.</summary>
    internal async Task<UnsavedWork> DetectUnsavedWorkAsync(BrowserTab tab)
    {
        if (tab.WebView.LiveCore() is not { } core)
        {
            return UnsavedWork.None; // nothing loaded, nothing typed
        }

        if (tab.Lifecycle == TabLifecycle.Sleeping)
        {
            return tab.UnsavedWorkBeforeSleep ?? UnsavedWork.Unknown;
        }

        var checks = new List<Task<string>> { core.ExecuteScriptAsync(DetectionScript) };
        foreach (var frame in tab.Frames.ToList())
        {
            try
            {
                if (frame.IsDestroyed() == 0) // COM BOOL
                {
                    checks.Add(frame.ExecuteScriptAsync(DetectionScript));
                }
            }
            catch (Exception)
            {
                // frame went away meanwhile
            }
        }

        var all = Task.WhenAll(checks);
        if (await Task.WhenAny(all, Task.Delay(2000)) != all)
        {
            return UnsavedWork.Unknown; // the page is busy or hung
        }

        try
        {
            var results = await all;
            if (results.Any(r => r == "1"))
            {
                return UnsavedWork.Present;
            }

            return results.Any(r => r == "-1") ? UnsavedWork.Unknown : UnsavedWork.None;
        }
        catch (Exception ex)
        {
            Log.Debug("Typed-text check failed: " + ex.Message);
            return UnsavedWork.Unknown;
        }
    }

    /// <summary>
    /// Asks before discarding typed text in any of <paramref name="tabs"/>. True means go ahead. A page that
    /// cannot be checked (it is not responding, or busy for more than two seconds) may hold typed text too, so
    /// the user is asked about it as well instead of losing it silently.
    /// </summary>
    private async Task<bool> ConfirmDiscardTypedTextAsync(IReadOnlyCollection<BrowserTab> tabs, string action, string confirmText)
    {
        var list = tabs.ToList();
        var results = await Task.WhenAll(list.Select(DetectUnsavedWorkAsync)); // in parallel: hung pages wait 2 s each
        var withWork = list.Where((_, i) => results[i] == UnsavedWork.Present).ToList();
        var notChecked = list.Where((_, i) => results[i] == UnsavedWork.Unknown).ToList();
        if (withWork.Count == 0 && notChecked.Count == 0)
        {
            return true;
        }

        var lines = new List<string>();
        if (withWork.Count == 1 && notChecked.Count == 0)
        {
            lines.Add($"\"{withWork[0].Title}\" contains text you typed that has not been sent or saved.");
        }
        else if (withWork.Count == 0 && notChecked.Count == 1)
        {
            lines.Add($"\"{notChecked[0].Title}\" is not responding, so Armkro cannot check whether it contains text you typed.");
        }
        else
        {
            if (withWork.Count > 0)
            {
                lines.Add($"{withWork.Count} tab(s) contain text you typed that has not been sent or saved:");
                lines.AddRange(withWork.Take(5).Select(t => "• " + t.Title));
            }

            if (notChecked.Count > 0)
            {
                lines.Add($"{notChecked.Count} tab(s) are not responding and could not be checked for typed text:");
                lines.AddRange(notChecked.Take(5).Select(t => "• " + t.Title));
            }
        }

        var message = string.Join("\n", lines) + $"\n\nIf you {action}, typed text that has not been sent or saved will be lost.";
        return Dialogs.Confirm(this, "Discard typed text?", message, confirmText, danger: true);
    }

    /// <summary>What a user's "close tab" (button, middle click, Ctrl+W, menu) does. True when the tabs were closed.</summary>
    internal async Task<bool> RequestCloseTabsAsync(IReadOnlyCollection<BrowserTab> tabs)
    {
        var live = tabs.Where(Tabs.Contains).ToList();
        if (live.Count == 0 || !await ConfirmDiscardTypedTextAsync(live, live.Count == 1 ? "close this tab" : "close these tabs", live.Count == 1 ? "Close tab" : "Close tabs"))
        {
            return false;
        }

        foreach (var tab in live.Where(Tabs.Contains))
        {
            CloseTab(tab);
        }

        return true;
    }

    public void RequestCloseTab(BrowserTab tab) => _ = RequestCloseTabsAsync([tab]);

    public void RequestCloseTabs(IReadOnlyCollection<BrowserTab> tabs) => _ = RequestCloseTabsAsync(tabs);

    /// <summary>What the "Unload (free memory)" menu item and the Performance manager do.</summary>
    public async Task<bool> RequestUnloadTabAsync(BrowserTab tab)
    {
        if (tab.IsActive || tab.WebView is null)
        {
            return false;
        }

        if (!await ConfirmDiscardTypedTextAsync([tab], "unload this tab", "Unload tab"))
        {
            return false;
        }

        return UnloadTab(tab);
    }

    /// <summary>Window and application closing: check every tab once, then close for real.</summary>
    private async void CloseAfterTypedTextCheck()
    {
        // Called from the Closing event. With no page loaded yet the check finishes at once, and closing a window from
        // inside its own Closing event fails (the window stayed open): let that event end first.
        await System.Windows.Threading.Dispatcher.Yield();
        if (await ConfirmDiscardTypedTextAsync(Tabs.ToList(), "close this window", "Close window"))
        {
            _unsavedWorkChecked = true;
            Close();
        }
    }

    /// <summary>"Exit Armkro": one question for typed text in any window, then every window closes.</summary>
    internal async Task<bool> ConfirmExitAsync()
    {
        foreach (var window in App.Services.Windows.ToList())
        {
            if (!await window.ConfirmDiscardTypedTextAsync(window.Tabs.ToList(), "exit Armkro", "Exit"))
            {
                return false;
            }
        }

        foreach (var window in App.Services.Windows)
        {
            window._unsavedWorkChecked = true;
        }

        return true;
    }

    /// <summary>Set while Windows signs out or shuts down: closing must not wait for a question then.</summary>
    internal static bool SessionEnding { get; set; }
}
