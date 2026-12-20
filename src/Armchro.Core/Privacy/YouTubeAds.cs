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
/// stitched into the same stream as the video, where a seek to "the end" would skip the real video.
/// <para>
/// YouTube answers removed ads with "fake buffering": its streaming server holds the video back for about as long as the
/// ad would have run and the page shows "Experiencing interruptions?". On www.youtube.com (top frame only) the script
/// recovers from that the way uBlock Origin's and Brave's current YouTube filters do: when that message comes while the
/// player has received no video data at all, it loads the video again and asks YouTube's player API for a playback that
/// carries no ad slot (one of four known request variants, tried in turn: <c>clientScreen</c> CHANNEL, or one of three
/// <c>params</c> values), and moves on to the next variant if YouTube still holds the video back or refuses it. Nothing
/// is changed before such a stall, and once all four have failed the player is left alone. It also disarms the page's
/// "abnormality detected" handler. The variant applies to later videos of the same page too (no reload needed then).
/// </para>
/// It changes nothing else, sends nothing anywhere and gives the page no channel to the browser.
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
        const W=h==='www.youtube.com'&&window.top===window;
        const S=JSON.stringify,FTS=Function.prototype.toString;
        const M=[o=>{const c=o.context.client;if(c.clientName!=='WEB')return false;c.clientScreen='CHANNEL';return true;},
          o=>{o.params='oAEBogYBLg';return true;},o=>{o.params='eAFgAQ';return true;},o=>{o.params='YAF4AaIGAS4';return true;}];
        let mi=-1,sent=-1,snack=false,reloads=0,rvid='',rold=null,kick=false;
        if(W){
          JSON.stringify=new Proxy(S,{apply(t,self,args){const o=args[0];
            if(o&&typeof o==='object'&&o.attestationRequest&&o.context&&o.context.client&&o.playbackContext){sent=-1;
              if(mi>=0&&mi<M.length){try{const c=o.playbackContext.contentPlaybackContext;if(M[mi](o)){sent=mi;if(c&&typeof c.referer==='string'&&!c.referer.endsWith('#reloadxhr')){c.referer+='#reloadxhr';}}}catch(e){}}}
            return Reflect.apply(t,self,args);}});
          Promise.prototype.then=new Proxy(Promise.prototype.then,{apply(t,self,args){const f=args[0];
            if(typeof f==='function'){try{if(Reflect.apply(FTS,f,[]).includes('onAbnormalityDetected')){args[0]=function(){};}}catch(e){}}
            return Reflect.apply(t,self,args);}});
        }
        const stalled=p=>{try{const s=p.getStatsForNerds(),o=p.getPlayerStateObject();const b=o&&(typeof o.isBuffering==='function'?o.isBuffering():o.isBuffering);return !!(b&&s&&s.buffer_health_seconds==='0.00 s'&&s.resolution==='0x0');}catch(e){return false;}};
        const recover=p=>{
          const seen=snack;snack=false;
          if(!location.pathname.startsWith('/watch'))return;
          let r=null;try{r=p.getPlayerResponse();}catch(e){}
          if(!r||r===rold||!r.videoDetails||!r.videoDetails.videoId)return;
          const vid=r.videoDetails.videoId;
          if(vid!==rvid){rvid=vid;reloads=0;}
          const ps=r.playabilityStatus||{};
          if(kick&&ps.status==='OK'){try{const st=p.getPlayerState();if(st===1||st===2||st===3){kick=false;}else if((st===-1||st===5)&&!stalled(p)){kick=false;p.playVideo();}}catch(e){kick=false;}}
          let next=-2;
          if(ps.status==='UNPLAYABLE'&&sent>=0&&String(Reflect.apply(S,JSON,[ps.errorScreen||{}])).includes('answer/3037019')){next=sent+1;}
          else if(seen&&stalled(p)&&!new URLSearchParams(location.search).has('list')){next=sent>=0?sent+1:Math.max(mi,0);}
          if(next<0||reloads>M.length)return;
          mi=next;
          if(mi>=M.length)return;
          reloads++;rold=r;kick=true;
          const c=r.playerConfig&&r.playerConfig.playbackStartConfig;
          const start=(c&&c.startSeconds)||parseInt(new URLSearchParams(location.search).get('t'),10)||0;
          try{p.loadVideoById(vid,start);}catch(e){}
        };
        let sbc=null;
        const nag=()=>{let found=false;for(const d of sbc.querySelectorAll('.ytSnackbarContainerSnackbarContainer')){
            const n=(d.textContent||'').trim().startsWith('Experiencing interruptions?');
            if(n){found=true;if(d.style.visibility!=='hidden'){d.style.visibility='hidden';}}else if(d.style.visibility==='hidden'){d.style.visibility='';}}
          if(found){onSnack();}};
        const attach=()=>{if(!sbc){const c=document.querySelector('snackbar-container');if(c){sbc=c;new MutationObserver(nag).observe(c,{childList:true,subtree:true,characterData:true});nag();}}};
        function onSnack(b){if(b!==undefined&&b!==1)return;const p=document.getElementById('movie_player');if(p&&stalled(p)){snack=true;}
          if(!sbc){const end=Date.now()+3000;const f=()=>{attach();if(!sbc&&Date.now()<end){requestAnimationFrame(f);}};f();}}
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
            if(p){obs=new MutationObserver(check);obs.observe(p,{attributes:true,attributeFilter:['class']});
              if(W&&p.addEventListener){try{p.addEventListener('onSnackbarMessage',onSnack);}catch(e){}}}}
          check();
          if(W&&!sbc){attach();}
          if(W&&p){recover(p);}
        };
        setInterval(tick,500);
        }catch(e){}})();
        """;
}
