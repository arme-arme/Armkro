// Headless check of YouTube playback with Armchro's built-in YouTube script, in Microsoft Edge (same engine as the
// WebView2 Runtime) or else Google Chrome. Always headless: opens no window. Uses a throwaway profile (signed out) and
// deletes it afterwards. Headless players often stay paused after a reload, so it shows what the script does, not
// whether a video keeps playing.
//
//   node tools/youtube-check.mjs [--mode script|none|file:<path>] [--video <id>] [--seconds 30] [--hold 9000]
//                                [--edge <msedge.exe or chrome.exe>]
//
// --hold <ms> holds back every googlevideo.com/videoplayback request made during the first <ms> milliseconds (then lets
// them go): a stalled start.
// --eval <js|@file> [--eval-at <ms>[,<ms>...]] runs JavaScript in the page at those times and prints the result.
// Prints the player state whenever it changes, the /youtubei/v1/player requests (what the script changed in them),
// and the snackbar messages.
import { spawn } from 'node:child_process';
import { readFileSync, mkdtempSync, rmSync, existsSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { gunzipSync } from 'node:zlib';

const opt = { mode: 'script', video: 'dQw4w9WgXcQ', seconds: '30', hold: '0', edge: ['C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', 'C:/Program Files/Google/Chrome/Application/chrome.exe'].find(existsSync) ?? '', page: '', 'eval-at': '0', eval: '' };
for (let i = 2; i < process.argv.length - 1; i += 2) opt[process.argv[i].replace(/^--/, '')] = process.argv[i + 1];
if (!existsSync(opt.edge)) throw new Error('No Chromium browser found; pass --edge <path to msedge.exe or chrome.exe>');
const repo = join(dirname(fileURLToPath(import.meta.url)), '..');

function armchroScript() {
  if (opt.mode === 'none') return null;
  if (opt.mode.startsWith('file:')) return readFileSync(opt.mode.slice(5), 'utf8');
  const cs = readFileSync(join(repo, 'src/Armchro.Core/Privacy/YouTubeAds.cs'), 'utf8');
  const m = cs.match(/ScriptTemplate = """\r?\n([\s\S]*?)\r?\n\s*""";/);
  const hosts = "['youtube.com','www.youtube.com','m.youtube.com','music.youtube.com','youtube-nocookie.com','www.youtube-nocookie.com']";
  return m[1].split(/\r?\n/).map(l => l.replace(/^ {8}/, '')).join('\n').replaceAll('__HOSTS__', hosts).replaceAll('__PAUSED__', '[]');
}

// Diagnostics only (not part of Armchro): reports snackbars and player events to the console.
const probe = `(()=>{if(location.hostname!=='www.youtube.com'||window.top!==window)return;
  const seen=new WeakSet();
  new MutationObserver(()=>{for(const e of document.querySelectorAll('snackbar-container,tp-yt-paper-toast#toast')){
    const t=(e.innerText||'').trim();if(t&&!seen.has(e)){seen.add(e);console.log('[probe] snackbar: '+t.replace(/\\s+/g,' ').slice(0,80)+' :: '+e.outerHTML.replace(/\\s+/g,' ').slice(0,1500));}
    else if(!t&&seen.has(e)){seen.delete(e);}}}).observe(document,{childList:true,subtree:true,characterData:true});
  let hooked=null;setInterval(()=>{const p=document.getElementById('movie_player');if(p&&p!==hooked&&p.addEventListener){hooked=p;
    p.addEventListener('onSnackbarMessage',a=>console.log('[probe] player event onSnackbarMessage '+JSON.stringify(a)));}},200);
})();`;

const port = 9300 + Math.floor(Math.random() * 500);
const profile = mkdtempSync(join(tmpdir(), 'armchro-ytcheck-'));
const proc = spawn(opt.edge, [`--remote-debugging-port=${port}`, `--user-data-dir=${profile}`, '--headless=new', '--mute-audio',
  '--autoplay-policy=no-user-gesture-required', '--no-first-run', '--no-default-browser-check', '--window-size=1280,800', 'about:blank'], { stdio: 'ignore' });

const sleep = ms => new Promise(r => setTimeout(r, ms));
let ws, id = 0; const pending = new Map();
const t0 = Date.now(); let tNav = t0;
const stamp = () => ((Date.now() - tNav) / 1000).toFixed(1).padStart(5);
const held = [];
let holding = Number(opt.hold) > 0;

async function connect() {
  for (let i = 0; i < 75 && !ws; i++) {
    try {
      const list = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
      const page = list.find(t => t.type === 'page');
      if (page) { const w = new WebSocket(page.webSocketDebuggerUrl); await new Promise((r, j) => { w.onopen = r; w.onerror = j; }); ws = w; }
    } catch { }
    if (!ws) await sleep(200);
  }
  if (!ws) throw new Error('could not connect to Edge');
  ws.onmessage = e => {
    const m = JSON.parse(e.data);
    if (m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); return; }
    onEvent(m);
  };
}
const send = (method, params = {}) => new Promise(r => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
const evalJs = async expr => (await send('Runtime.evaluate', { expression: expr, returnByValue: true })).result?.result?.value;

function onEvent(m) {
  if (m.method === 'Fetch.requestPaused') {
    if (holding) { held.push(m.params.requestId); } else { send('Fetch.continueRequest', { requestId: m.params.requestId }); }
  } else if (m.method === 'Runtime.consoleAPICalled') {
    const text = m.params.args.map(a => a.value ?? a.description ?? '').join(' ');
    if (/^\[(probe|armchro)\]/.test(text)) console.log(stamp(), text);
  } else if (m.method === 'Page.frameNavigated' && !m.params.frame.parentId) {
    console.log(stamp(), 'navigated', m.params.frame.url.slice(0, 120));
  } else if (m.method === 'Network.requestWillBeSent' && /\/youtubei\/v1\/player\?/.test(m.params.request.url)) {
    let body = m.params.request.postData || '';
    if (body && body[0] !== '{') { try { body = gunzipSync(Buffer.from(m.params.request.postDataEntries?.[0]?.bytes ?? '', 'base64')).toString(); } catch { } }
    let info = '';
    try {
      const j = JSON.parse(body);
      info = JSON.stringify({ videoId: j.videoId, clientScreen: j.context?.client?.clientScreen, params: j.params, referer: j.playbackContext?.contentPlaybackContext?.referer?.slice(-40) });
    } catch { info = '(body not JSON, ' + body.length + ' chars)'; }
    console.log(stamp(), 'player request', info);
  } else if (m.method === 'Runtime.exceptionThrown') {
    const d = m.params.exceptionDetails;
    console.log(stamp(), 'page exception', (d.exception?.description || d.text || '').split('\n')[0].slice(0, 160));
  }
}

let exitCode = 0;
try {
  await connect();
  const ua = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/159.0.0.0 Safari/537.36 Edg/159.0.0.0';
  await send('Network.enable');
  await send('Emulation.setUserAgentOverride', { userAgent: ua, userAgentMetadata: { brands: [{ brand: 'Microsoft Edge', version: '159' }, { brand: 'Chromium', version: '159' }, { brand: 'Not?A_Brand', version: '99' }], fullVersionList: [], platform: 'Windows', platformVersion: '10.0.0', architecture: 'x86', model: '', mobile: false } });
  await send('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-color-scheme', value: 'light' }] });
  await send('Page.enable');
  await send('Runtime.enable');
  if (holding) await send('Fetch.enable', { patterns: [{ urlPattern: '*googlevideo.com/videoplayback*', requestStage: 'Request' }] });
  const script = armchroScript();
  if (script) await send('Page.addScriptToEvaluateOnNewDocument', { source: script });
  await send('Page.addScriptToEvaluateOnNewDocument', { source: probe });
  tNav = Date.now();
  await send('Page.navigate', { url: opt.page || `https://www.youtube.com/watch?v=${opt.video}` });
  if (holding) setTimeout(() => { holding = false; console.log(stamp(), `released ${held.length} held videoplayback requests`); for (const r of held.splice(0)) send('Fetch.continueRequest', { requestId: r }); }, Number(opt.hold));

  for (const at of opt['eval-at'].split(',')) if (opt.eval) setTimeout(async () => console.log(stamp(), 'eval:', await evalJs(opt.eval.startsWith('@') ? readFileSync(opt.eval.slice(1), 'utf8') : opt.eval)), Number(at));

  const state = `(()=>{const p=document.getElementById('movie_player');const v=p&&p.querySelector('video');
    let dbg='',res='',bh='';try{const s=p.getStatsForNerds();dbg=(s.debug_info||'').slice(0,14);res=s.resolution;bh=s.buffer_health_seconds;}catch(e){}
    let ads='',status='';try{const r=p.getPlayerResponse();ads=['adPlacements','adSlots','playerAds'].filter(k=>r&&k in r).join(',');status=r.playabilityStatus.status;}catch(e){}
    let buf=null;try{buf=p.getPlayerStateObject().isBuffering;}catch(e){}
    return JSON.stringify({t:v?Math.floor(v.currentTime):null,rate:v?v.playbackRate:null,adShowing:p?p.classList.contains('ad-showing'):null,state:p&&p.getPlayerState?p.getPlayerState():null,buffering:buf,res,bh,dbg,ads,status});})()`;
  let last = '';
  for (let i = 0; i < Number(opt.seconds) * 2; i++) {
    await sleep(500);
    const v = await evalJs(state);
    if (v !== last) { console.log(stamp(), v); last = v; }
  }
} catch (e) {
  console.error(e); exitCode = 1;
} finally {
  try { await send('Browser.close'); } catch { }
  await sleep(1500); try { proc.kill(); } catch { }
  for (let i = 0; i < 10; i++) { try { rmSync(profile, { recursive: true, force: true }); break; } catch { await sleep(500); } }
  process.exit(exitCode);
}
