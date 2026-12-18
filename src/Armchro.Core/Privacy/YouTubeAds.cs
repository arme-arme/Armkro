namespace Armchro.Core.Privacy;

/// <summary>
/// YouTube's in-stream (video) ads cannot be stopped by network rules: the player learns about them from the
/// <c>adPlacements</c>, <c>adSlots</c> and <c>playerAds</c> fields of its player response and streams them from the same
/// googlevideo.com servers as the video itself, so blocking those requests would break playback. Filter lists handle
/// this with scriptlets (uBlock Origin's <c>set-constant</c> / <c>json-prune</c> on those fields), which Armchro's list
/// parser does not run. This class provides the equivalent as one fixed, built-in document-start script that runs only on
/// YouTube's own hosts: it removes those three fields from the player response wherever the page reads it
/// (the inline <c>ytInitialPlayerResponse</c>, <c>JSON.parse</c> and <c>Response.json</c>), and as a fallback skips
/// an ad that still starts (player in its "ad-showing" state). It changes nothing else, sends nothing anywhere and gives
/// the page no channel to the browser.
/// </summary>
public static class YouTubeAds
{
    /// <summary>The hosts the script acts on (also when YouTube is embedded in another site's frame).</summary>
    public static readonly IReadOnlyList<string> Hosts =
    [
        "youtube.com", "www.youtube.com", "m.youtube.com", "music.youtube.com",
        "youtube-nocookie.com", "www.youtube-nocookie.com",
    ];

    /// <summary>True if <paramref name="host"/> is one of <see cref="Hosts"/>.</summary>
    public static bool IsYouTubeHost(string? host)
        => host is not null && Hosts.Contains(host.ToLowerInvariant());

    /// <summary>
    /// The document-start script. <paramref name="pausedHosts"/> are YouTube hosts where the user paused blocking
    /// (allowlisted sites) or a rule excepts the whole document; the script does nothing there.
    /// </summary>
    public static string BuildScript(IEnumerable<string> pausedHosts)
    {
        // Only names from the fixed Hosts list end up in the script, so they need no escaping.
        var hosts = JsArray(Hosts);
        var paused = JsArray(pausedHosts.Select(h => h.ToLowerInvariant()).Where(Hosts.Contains).Distinct());
        return ScriptTemplate.Replace("__HOSTS__", hosts, StringComparison.Ordinal).Replace("__PAUSED__", paused, StringComparison.Ordinal);
    }

    private static string JsArray(IEnumerable<string> items) => "[" + string.Join(",", items.Select(i => "'" + i + "'")) + "]";

    // Kept small and allocation-free on the hot path: prune() is a few property checks per parsed object.
    private const string ScriptTemplate = """
        (()=>{try{
        const h=location.hostname.toLowerCase();
        if(!__HOSTS__.includes(h)||__PAUSED__.includes(h)||window.__armchroYt)return;
        Object.defineProperty(window,'__armchroYt',{value:true});
        const K=['adPlacements','adSlots','playerAds'];
        const strip=o=>{if(o&&typeof o==='object'){for(const k of K){if(k in o){try{delete o[k];}catch(e){}}}}};
        const prune=o=>{if(o&&typeof o==='object'){strip(o);strip(o.playerResponse);
          if(Array.isArray(o)){for(const x of o){if(x&&typeof x==='object'){strip(x);strip(x.playerResponse);}}}}return o;};
        JSON.parse=new Proxy(JSON.parse,{apply(t,self,args){return prune(Reflect.apply(t,self,args));}});
        const RP=Response.prototype;
        RP.json=new Proxy(RP.json,{apply(t,self,args){return Reflect.apply(t,self,args).then(prune);}});
        let ipr;
        Object.defineProperty(window,'ytInitialPlayerResponse',{configurable:true,enumerable:true,get(){return ipr;},set(v){ipr=prune(v);}});
        if(window.top!==window&&!h.includes('nocookie')&&!location.pathname.startsWith('/embed'))return;
        let player=null;
        const skip=()=>{
          if(!player||!player.isConnected){player=document.getElementById('movie_player')||document.querySelector('.html5-video-player');}
          if(!player||!player.classList.contains('ad-showing'))return;
          const b=player.querySelector('.ytp-ad-skip-button,.ytp-ad-skip-button-modern,.ytp-skip-ad-button');
          if(b){b.click();}
          const v=player.querySelector('video');
          if(v&&isFinite(v.duration)&&v.duration>0&&v.currentTime<v.duration-0.1){v.currentTime=v.duration;}
        };
        setInterval(skip,400);
        }catch(e){}})();
        """;
}
