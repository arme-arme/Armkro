using System.Text.RegularExpressions;

namespace Armchro.Core.Privacy;

/// <summary>
/// YouTube's in-stream (video) ads cannot be stopped by network rules: the player learns about them from the
/// <c>adPlacements</c>, <c>adSlots</c> and <c>playerAds</c> fields of its player response and streams them from the same
/// googlevideo.com servers as the video itself, so blocking those requests would break playback. Filter lists handle
/// this with scriptlets (uBlock Origin's <c>set-constant</c> / <c>json-prune</c> on those fields), which Armchro's list
/// parser does not run. This class provides the equivalent as one fixed, built-in document-start script that runs only on
/// YouTube's own hosts (Windows and Android use the same script): it removes those three fields from the player response
/// wherever the page reads it (the inline <c>ytInitialPlayerResponse</c>, <c>JSON.parse</c> and <c>Response.json</c>),
/// and as a fallback hurries past an ad that still starts (player in its "ad-showing" state): it presses the skip button
/// and plays the ad muted at 16x speed, then restores the user's speed and sound. It never seeks, because an ad can be
/// stitched into the same stream as the video, where a seek to "the end" would skip the real video. It changes nothing
/// else, sends nothing anywhere and gives the page no channel to the browser.
/// </summary>
public static partial class YouTubeAds
{
    /// <summary>The hosts the script acts on (also when YouTube is embedded in another site's frame).</summary>
    public static readonly IReadOnlyList<string> Hosts =
    [
        "youtube.com", "www.youtube.com", "m.youtube.com", "music.youtube.com",
        "youtube-nocookie.com", "www.youtube-nocookie.com",
    ];

    /// <summary>Origins for Android's document-start script API (one rule per host, HTTPS only).</summary>
    public static IEnumerable<string> OriginRules => Hosts.Select(h => "https://" + h);

    /// <summary>True if <paramref name="host"/> is one of <see cref="Hosts"/>.</summary>
    public static bool IsYouTubeHost(string? host)
        => host is not null && Hosts.Contains(host.ToLowerInvariant());

    /// <summary>
    /// The document-start script. <paramref name="pausedSites"/> are the sites where blocking is paused: the user's
    /// allowlisted sites, plus YouTube hosts a rule excepts as a whole document. Like network blocking, the pause is
    /// decided by the site of the page in the tab (the top frame), not by the frame the script runs in: a YouTube video
    /// embedded in an allowlisted site is left alone, and one embedded in any other site is cleaned even if youtube.com
    /// itself is allowlisted. A site entry also covers its subdomains. Entries that are not plain host names are dropped,
    /// so nothing from the settings can break out of the script's string literals.
    /// </summary>
    public static string BuildScript(IEnumerable<string> pausedSites)
    {
        var hosts = JsArray(Hosts);
        var paused = JsArray(pausedSites
            .Select(s => s?.Trim().ToLowerInvariant())
            .Where(s => s is { Length: > 0 and <= 253 } && SiteName().IsMatch(s))
            .Select(s => s!)
            .Distinct(StringComparer.Ordinal));
        return ScriptTemplate.Replace("__HOSTS__", hosts, StringComparison.Ordinal).Replace("__PAUSED__", paused, StringComparison.Ordinal);
    }

    private static string JsArray(IEnumerable<string> items) => "[" + string.Join(",", items.Select(i => "'" + i + "'")) + "]";

    [GeneratedRegex("^[a-z0-9_-]+(\\.[a-z0-9_-]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SiteName();

    // Kept small and allocation-free on the hot path: prune() is a few property checks per parsed object.
    // page: the tab's page host. In a frame it is the last entry of location.ancestorOrigins (the top frame's origin);
    // when the browser hides it (opaque origin or a no-referrer policy) the page is unknown and the script acts, so a
    // missing answer never turns blocking off.
    private const string ScriptTemplate = """
        (()=>{try{
        const h=location.hostname.toLowerCase();
        if(!__HOSTS__.includes(h)||window.__armchroYt)return;
        let page=h;
        if(window.top!==window){page='';try{const a=location.ancestorOrigins;if(a&&a.length){page=new URL(a[a.length-1]).hostname.toLowerCase();}}catch(e){page='';}}
        if(page&&__PAUSED__.some(s=>page===s||page.endsWith('.'+s)))return;
        Object.defineProperty(window,'__armchroYt',{value:true});
        const K=['adPlacements','adSlots','playerAds'];
        const strip=o=>{if(o&&typeof o==='object'){for(const k of K){if(k in o){try{delete o[k];}catch(e){}}}}};
        const prune=o=>{if(o&&typeof o==='object'){strip(o);strip(o.playerResponse);
          if(Array.isArray(o)){for(const x of o){if(x&&typeof x==='object'){strip(x);strip(x.playerResponse);}}}}return o;};
        JSON.parse=new Proxy(JSON.parse,{apply(t,self,args){return prune(Reflect.apply(t,self,args));}});
        const RP=Response.prototype;
        RP.json=new Proxy(RP.json,{apply(t,self,args){return Reflect.apply(t,self,args).then(prune);}});
        try{if(Object.getOwnPropertyDescriptor(window,'ytInitialPlayerResponse')){prune(window.ytInitialPlayerResponse);}
          else{let ipr;Object.defineProperty(window,'ytInitialPlayerResponse',{configurable:true,enumerable:true,get(){return ipr;},set(v){ipr=prune(v);}});}}catch(e){}
        if(window.top!==window&&!h.includes('nocookie')&&!location.pathname.startsWith('/embed'))return;
        let player=null,obs=null,saved=null;
        const check=()=>{
          if(!player)return;
          const v=player.querySelector('video');
          if(player.classList.contains('ad-showing')){
            const b=player.querySelector('.ytp-ad-skip-button,.ytp-ad-skip-button-modern,.ytp-skip-ad-button');
            if(b){b.click();}
            if(v){if(!saved||saved.v!==v){if(saved){try{saved.v.playbackRate=saved.r;saved.v.muted=saved.m;}catch(e){}}saved={v,r:v.playbackRate,m:v.muted};}
              try{v.muted=true;if(v.playbackRate!==16){v.playbackRate=16;}}catch(e){}}
          }else if(saved){const s=saved;saved=null;try{s.v.playbackRate=s.r;s.v.muted=s.m;}catch(e){}}
        };
        const tick=()=>{
          const p=document.getElementById('movie_player')||document.querySelector('.html5-video-player');
          if(p!==player){if(obs){obs.disconnect();obs=null;}player=p;
            if(p){obs=new MutationObserver(check);obs.observe(p,{attributes:true,attributeFilter:['class']});}}
          check();
        };
        setInterval(tick,500);
        }catch(e){}})();
        """;
}
