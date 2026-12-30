// Video Monitor browser helper
//
// ゲーム(Unity)から起動される、画面に出ないブラウザ。
// YouTube / ニコニコ動画の公式プレーヤーを画面外で描画し、その映像をTCPでゲームへ送る。
// 音声はこのプロセスからそのまま再生される（音量はゲームから指示）。
//
// 通信（127.0.0.1、ゲーム側が待ち受け）:
//   ゲーム → ここ : 1行1JSON  {"cmd":"load","id":1,"url":"...","volume":0.6,"loops":0} など
//   ここ → ゲーム : "VMON" + type(u8) + id(i32) + w(i32) + h(i32) + len(i32) + payload
//                   type 1 = 映像フレーム(BGRA, 上から下), type 2 = 状態JSON(UTF-8)

'use strict';
const { app, BrowserWindow, session } = require('electron');
const net = require('net');
const http = require('http');

// ニコニコ埋め込みプレーヤーの置き場所（テスト時だけ環境変数で差し替え）
const NICO_ORIGIN = process.env.VM_NICO_ORIGIN || 'https://embed.nicovideo.jp';
const NICO_EMBED = process.env.VM_NICO_EMBED || (NICO_ORIGIN + '/watch/');
let hostPort = 0; // 下の「外側のページ」用ローカルサーバー
let nicoWrapperBroken = false;

// ---------- 開いてよいサイト（YouTube・ニコニコのみ） ----------
// ページ全体（メインフレーム）の移動先をここに限定する。広告などページ内の部品は対象外。
const ALLOWED_HOSTS = [/(^|\.)youtube\.com$/i, /^youtu\.be$/i, /(^|\.)nicovideo\.jp$/i, /^nico\.ms$/i];
const TEST_ALLOW_ANY = process.env.VM_TEST_ALLOW_ANY === '1'; // 開発時のテスト専用
function isAllowedUrl(raw) {
  if (TEST_ALLOW_ANY) return true;
  let u;
  try { u = new URL(raw); } catch (_) { return false; }
  if (u.href === 'about:blank') return true;
  if (u.protocol === 'http:' && u.hostname === '127.0.0.1' && String(u.port) === String(hostPort)) return true; // 外側のページ
  if (u.protocol !== 'https:') return false;
  if (u.origin === NICO_ORIGIN) return true;
  return ALLOWED_HOSTS.some(r => r.test(u.hostname));
} // はめ込み方式がエラーになったら、以後は最初から直接開く

function arg(name, def) {
  const p = `--vm-${name}=`;
  const a = process.argv.find(x => x.startsWith(p));
  return a ? a.substring(p.length) : def;
}
const PORT = parseInt(arg('port', '0'), 10);
const WIDTH = parseInt(arg('width', '960'), 10);
const HEIGHT = parseInt(arg('height', '540'), 10);
const FPS = parseInt(arg('fps', '30'), 10);

app.commandLine.appendSwitch('autoplay-policy', 'no-user-gesture-required');
app.commandLine.appendSwitch('force-device-scale-factor', '1');
app.commandLine.appendSwitch('disable-renderer-backgrounding');
app.commandLine.appendSwitch('disable-background-timer-throttling');
app.commandLine.appendSwitch('disable-backgrounding-occluded-windows');

// "Electron/xx" などの独自トークンを消して、普通のChromeとして振る舞う
app.userAgentFallback = app.userAgentFallback
  .replace(/\sElectron\/\S+/, '')
  .replace(/\svideomonitor-browser\/\S+/, '');

let sock = null;
const views = new Map(); // id -> View

// ---------- 送信 ----------
function packet(type, id, w, h, payload) {
  const head = Buffer.alloc(21);
  head.write('VMON', 0, 'ascii');
  head.writeUInt8(type, 4);
  head.writeInt32LE(id, 5);
  head.writeInt32LE(w, 9);
  head.writeInt32LE(h, 13);
  head.writeInt32LE(payload.length, 17);
  return [head, payload];
}
function sendJson(id, obj) {
  if (!sock || sock.destroyed) return;
  const [h, p] = packet(2, id, 0, 0, Buffer.from(JSON.stringify(obj), 'utf8'));
  sock.write(h); sock.write(p);
}
function sendFrame(id, w, h, bgra) {
  if (!sock || sock.destroyed) return;
  if (sock.writableNeedDrain) return; // ゲーム側が追いつかないときはコマを落とす
  const [hd, p] = packet(1, id, w, h, bgra);
  sock.write(hd); sock.write(p);
}
function log(msg) { sendJson(0, { type: 'log', msg: String(msg) }); }

// ---------- URL の振り分け ----------
function mapUrl(raw) {
  const url = String(raw || '').trim();
  let m = url.match(/(?:youtube\.com\/(?:watch\?(?:.*&)?v=|shorts\/|live\/|embed\/|v\/)|youtu\.be\/)([A-Za-z0-9_-]{11})/i);
  if (m) {
    const t = url.match(/[?&#](?:t|start)=(\d+)/);
    return {
      kind: 'youtube',
      target: `https://www.youtube.com/watch?v=${m[1]}` + (t ? `&t=${t[1]}s` : ''),
      referrer: 'https://www.youtube.com/',
    };
  }
  m = url.match(/(?:nicovideo\.jp\/watch\/|nico\.ms\/)((?:sm|so|nm)?\d+)/i);
  if (m) {
    const t = url.match(/[?&]from=(\d+)/);
    return {
      kind: 'niconico',
      nicoId: m[1],
      from: t ? t[1] : '',
      // 外側のページ（ローカル）の中に埋め込みプレーヤーをはめ込み、そこから命令を送る
      target: `http://127.0.0.1:${hostPort}/nico?id=${encodeURIComponent(m[1])}` + (t ? `&from=${t[1]}` : ''),
      // 外側のページ方式がうまくいかないときの、従来の「直接開く」方式
      direct: `${NICO_EMBED}${m[1]}?jsapi=1&playerId=vm&autoplay=1` + (t ? `&from=${t[1]}` : ''),
      referrer: '',
    };
  }
  return { kind: 'web', target: url, referrer: '' };
}

// YouTube の再生を頼む。<video> を直接いじるとプレーヤーの状態とずれる（広告の切り替えで止まる）ので、
// YouTube のプレーヤー自身の再生命令を使う（無いときだけ <video> を直接）
const YT_PLAY = "(()=>{const p=document.getElementById('movie_player');" +
  "if(p&&typeof p.playVideo==='function'){p.playVideo();return 'api';}" +
  "document.querySelectorAll('video').forEach(v=>{if(v.paused&&!v.ended&&v.readyState>0){const r=v.play();if(r)r.catch(()=>{})}});return 'video';})()";

// YouTube の視聴ページで、プレーヤーだけを画面いっぱいに表示する
const COMMON_CSS = `::-webkit-scrollbar { display: none !important; }`;

const YOUTUBE_CSS = `
html, body { overflow: hidden !important; background: #000 !important; }
#masthead-container, ytd-masthead, #secondary, #below, ytd-popup-container,
tp-yt-iron-overlay-backdrop, ytd-consent-bump-v2-lightbox { display: none !important; }
#movie_player, .html5-video-player {
  position: fixed !important; inset: 0 !important; left: 0 !important; top: 0 !important;
  width: 100vw !important; height: 100vh !important; z-index: 2147483646 !important;
  background: #000 !important;
}
#movie_player .html5-video-container, #movie_player video {
  width: 100vw !important; height: 100vh !important; left: 0 !important; top: 0 !important;
  object-fit: contain !important;
}
.ytp-chrome-top, .ytp-chrome-bottom, .ytp-gradient-top, .ytp-gradient-bottom,
.ytp-pause-overlay, .ytp-ce-element, .ytp-cards-teaser, .ytp-cards-button,
.iv-branding, .ytp-paid-content-overlay, .ytp-watermark, .ytp-show-cards-title,
.ytp-autonav-endscreen-countdown-overlay, .ytp-endscreen-content { display: none !important; }
`;

// 定期的にページ内で実行：音量の反映と状態の取得
function tickScript(volume) {
  return `(() => {
    const vs = Array.from(document.querySelectorAll('video'));
    let main = null;
    for (const v of vs) if (!main || v.videoWidth * v.videoHeight > main.videoWidth * main.videoHeight) main = v;
    for (const v of vs) { v.volume = ${volume}; v.muted = ${volume <= 0}; }
    if (main && main.loop) main.loop = false; // ループはこちらで回数を管理する
    const skip = document.querySelector('.ytp-skip-ad-button, .ytp-ad-skip-button, .ytp-ad-skip-button-modern');
    const ytErr = document.querySelector('.ytp-error');
    return {
      ytError: !!(ytErr && ytErr.offsetParent !== null),
      hasVideo: !!main,
      playing: !!main && !main.paused && !main.ended && main.readyState > 2,
      paused: !!main && main.paused,
      ended: !!main && main.ended,
      rs: main ? main.readyState : -1,
      done: !!window.__vmDone,
      needReload: !!window.__vmNeedReload,
      looped: window.__vmLooped || 0,
      t: main ? main.currentTime : 0,
      d: main && isFinite(main.duration) ? main.duration : 0,
      title: document.title,
      showComment: window.__vmNico ? window.__vmNico.showComment : null,
      error: window.__vmNico ? window.__vmNico.error : null,
      ad: !!document.querySelector('.ad-showing'),
      skip: !!(skip && skip.offsetParent !== null)
    };
  })()`;
}

// 再生終了の扱い：
//  - 指定回数だけ最初から再生し直す（YouTube広告の終了は対象外）
//  - 回数を使い切ったら止める
//  - プレーヤー本来の「終了」処理（YouTubeの次の動画への自動移動など）は起こさない
function loopScript(loops, kind) {
  return `(() => {
    const nico = ${kind === 'niconico'};
    // ニコニコはプレーヤー自身が再生状態を持っているので、<video> を直接いじらず
    // 埋め込みプレーヤーの命令（seek: ミリ秒 / play）で頭に戻す
    window.__vmNicoCmd = (eventName, data) => {
      try { window.postMessage({ eventName, data, sourceConnectorType: 1, playerId: 'vm' }, '*'); } catch (_) {}
    };
    window.__vmLoopsLeft = ${loops | 0};
    window.__vmDone = false;
    window.__vmLooped = 0;
    if (window.__vmLoopHook) return;
    window.__vmLoopHook = true;
    // 終わりの少し手前で頭に戻す（YouTube が自分で「次の動画」へ移るより先に）
    document.addEventListener('timeupdate', e => {
      const v = e.target;
      if (nico) return;
      if (!(v instanceof HTMLVideoElement) || window.__vmLoopsLeft <= 0) return;
      if (document.querySelector('.ad-showing')) return;
      if (!isFinite(v.duration) || v.duration < 3) return;
      if (v.duration - v.currentTime < 0.6) {
        window.__vmLoopsLeft--;
        window.__vmLooped = (window.__vmLooped || 0) + 1;
        v.currentTime = 0;
      }
    }, true);
    document.addEventListener('ended', e => {
      const v = e.target;
      if (!(v instanceof HTMLVideoElement)) return;
      if (document.querySelector('.ad-showing')) return;
      if (!v.videoWidth || !v.videoHeight) return;
      if (nico) {
        // 直接開いたプレーヤーには命令が届かないので、ページを読み込み直して頭から再生する
        if (window.__vmLoopsLeft > 0) window.__vmNeedReload = true;
        else window.__vmDone = true;
        return;
      }
      e.stopImmediatePropagation();
      e.stopPropagation();
      if (window.__vmLoopsLeft > 0) {
        window.__vmLoopsLeft--;
        window.__vmLooped = (window.__vmLooped || 0) + 1;
        v.currentTime = 0;
        const p = v.play(); if (p) p.catch(() => {});
      } else {
        window.__vmDone = true;
        v.pause();
      }
    }, true);
  })()`;
}

// ニコニコ埋め込みプレーヤーのイベントを受け取る（コメント表示状態の確認用）
const NICO_HOOK = `(() => {
  if (window.__vmHook) return;
  window.__vmHook = true;
  window.__vmNico = { showComment: null };
  window.addEventListener('message', e => {
    try {
      const d = e.data;
      if (d && d.eventName === 'playerMetadataChange' && d.data && 'showComment' in d.data)
        window.__vmNico.showComment = !!d.data.showComment;
      if (d && d.eventName === 'error' && d.data) window.__vmNico.error = d.data.code || 'error';
    } catch (_) {}
  });
})()`;

// ---------- ニコニコ: 外側のページ ----------
// 埋め込みプレーヤーを iframe ではめ込み、公式の埋め込みと同じ形（外側→iframe の postMessage）で
// 再生・一時停止・シーク・音量・コメント表示を操作する。プレーヤーの状態も iframe から受け取る。
//   playerStatus: 1 読み込み中 / 2 再生中 / 3 一時停止 / 4 終了、時間はミリ秒
function nicoWrapperHtml(id, from) {
  const src = `${NICO_EMBED}${encodeURIComponent(id)}?jsapi=1&playerId=vm` + (from ? `&from=${parseInt(from, 10) || 0}` : '');
  return `<!doctype html><html><head><meta charset="utf-8"><title>niconico</title>
<style>html,body{margin:0;height:100%;background:#000;overflow:hidden}
iframe{border:0;width:100vw;height:100vh;display:block}</style></head>
<body><iframe id="f" allow="autoplay; fullscreen" src="${src}"></iframe>
<script>
const ORIGIN = ${JSON.stringify(NICO_ORIGIN)};
const f = document.getElementById('f');
const s = window.__vmNico = { status: 0, t: 0, d: 0, showComment: null, loaded: false, title: '',
  error: null, vol: -1, loopsLeft: 0, looped: 0, done: false };
window.__vmNicoCmd = (eventName, data) => {
  try { f.contentWindow.postMessage({ eventName, data, sourceConnectorType: 1, playerId: 'vm' }, ORIGIN); } catch (_) {}
};
function onEnded() {
  if (s.loopsLeft > 0) {
    s.loopsLeft--; s.looped++;
    setTimeout(() => __vmNicoCmd('seek', { time: 0 }), 150);
    setTimeout(() => __vmNicoCmd('play'), 450);
  } else s.done = true;
}
window.addEventListener('message', e => {
  if (e.origin !== ORIGIN) return;
  const m = e.data || {}, d = m.data || {};
  switch (m.eventName) {
    case 'loadComplete':
      s.loaded = true;
      if (d.videoInfo && d.videoInfo.title) { s.title = d.videoInfo.title; document.title = s.title; }
      break;
    case 'statusChange':
    case 'playerStatusChange':
      if (typeof d.playerStatus === 'number') {
        const prev = s.status; s.status = d.playerStatus; s.loaded = true;
        if (d.playerStatus === 4 && prev !== 4) onEnded();
      }
      break;
    case 'playerMetadataChange':
      s.loaded = true;
      if (typeof d.currentTime === 'number') s.t = d.currentTime / 1000;
      if (typeof d.duration === 'number') s.d = d.duration / 1000;
      if ('showComment' in d) s.showComment = !!d.showComment;
      break;
    case 'error':
      s.error = d.code || 'error';
      break;
  }
});
</script></body></html>`;
}

function nicoTickScript(volume) {
  return `(() => {
    const s = window.__vmNico;
    if (!s) return null;
    const v = ${volume};
    if (Math.abs(v - s.vol) > 0.01) {
      s.vol = v;
      __vmNicoCmd('volumeChange', { volume: v });
      __vmNicoCmd('mute', { mute: v <= 0 });
    }
    return { hasVideo: s.loaded, playing: s.status === 2, paused: s.status === 3, ended: s.status === 4,
      status: s.status, done: s.done, looped: s.looped, t: s.t, d: s.d, title: s.title || document.title,
      showComment: s.showComment, error: s.error, ad: false, skip: false };
  })()`;
}

// コメントの表示/非表示。
//  1) 埋め込みプレーヤーのAPI(commentVisibilityChange)も送る（効けばそれでよい）
//  2) それとは別に、OFFのときはコメントの描画レイヤーを必ず隠す
//     - canvas（映像が<video>で見えているときだけ。映像そのものを隠さないため）
//     - canvas が無い場合は、映像の上に重なっている「comment」を含む名前の大きな要素
function nicoCommentScript(on) {
  return `(() => {
    try {
      window.postMessage({ eventName: 'commentVisibilityChange', data: { commentVisibility: ${on} },
        sourceConnectorType: 1, playerId: 'vm' }, '*');
    } catch (_) {}
    const restore = el => { if (el.dataset.vmHidden) { el.style.visibility = el.dataset.vmPrev || ''; delete el.dataset.vmHidden; delete el.dataset.vmPrev; } };
    const hide = el => { if (!el.dataset.vmHidden) { el.dataset.vmPrev = el.style.visibility || ''; el.dataset.vmHidden = '1'; el.style.setProperty('visibility', 'hidden', 'important'); return 1; } return 0; };
    const vids = Array.from(document.querySelectorAll('video'));
    let vr = null;
    for (const v of vids) { const r = v.getBoundingClientRect(); if (r.width > 50 && r.height > 50) { vr = r; break; } }
    const canvases = Array.from(document.querySelectorAll('canvas'));
    const layers = Array.from(document.querySelectorAll('[class*="omment" i], [id*="omment" i]')).filter(el => {
      if (el.querySelector('button, input')) return false;
      const r = el.getBoundingClientRect();
      return vr && r.width > vr.width * 0.5 && r.height > vr.height * 0.5;
    });
    let hidden = 0;
    if (${on}) {
      canvases.forEach(restore);
      document.querySelectorAll('[data-vm-hidden]').forEach(restore);
    } else if (vr) {
      canvases.forEach(c => { hidden += hide(c); });
      if (canvases.length === 0) layers.forEach(el => { hidden += hide(el); });
    }
    return { canvases: canvases.length, layers: layers.length, hidden, videoVisible: !!vr,
             totalHidden: document.querySelectorAll('[data-vm-hidden]').length };
  })()`;
}

class View {
  constructor(id) {
    this.id = id;
    this.volume = 0.6;
    this.loops = 0;
    this.loopInjected = false;
    this.ytId = null;
    this.reportedDone = false;
    this.userPaused = false;
    this.kind = 'web';
    this.loadedAt = 0;
    this.clickedForPlay = false;
    this.lastState = null;
    this.comments = true;
    this.commentSentAt = 0;
    this.finished = false;
    this.raw = '';
    this.nicoDirect = false;   // 外側のページ方式をやめて、埋め込みプレーヤーを直接開いている
    this.nicoErrorSent = false;
    this.lastPlayCmd = 0;
    this.looped = 0;
    this.audio = false;        // 音楽機器用：映像はゲームへ送らない
    this.ytErrorSent = false;

    this.win = new BrowserWindow({
      show: false,
      width: WIDTH,
      height: HEIGHT,
      useContentSize: true,
      frame: false,
      webPreferences: {
        offscreen: true,
        backgroundThrottling: false,
        partition: 'persist:videomonitor',
        autoplayPolicy: 'no-user-gesture-required',
        contextIsolation: true,
        nodeIntegration: false,
        sandbox: true,
      },
    });
    const wc = this.win.webContents;
    wc.setFrameRate(FPS);
    wc.setAudioMuted(false);
    wc.setWindowOpenHandler(() => ({ action: 'deny' }));
    wc.on('paint', (e, dirty, image) => {
      if (this.finished || this.audio) return; // 終了後は最後のコマのまま止める / 音だけのときは送らない
      const s = image.getSize();
      if (s.width <= 0 || s.height <= 0) return;
      sendFrame(this.id, s.width, s.height, image.toBitmap());
    });
    // ページが YouTube・ニコニコ以外へ移動しようとしたら止める
    const guard = (e, url, isMainFrame) => {
      if (isMainFrame === false) return;
      if (!isAllowedUrl(url)) {
        e.preventDefault();
        log(`[${this.id}] blocked navigation to ${url}`);
      }
    };
    wc.on('will-navigate', (e, url) => guard(e, url, true));
    wc.on('will-redirect', (e, url, isInPlace, isMainFrame) => guard(e, url, isMainFrame));
    wc.on('dom-ready', () => this.onDomReady());
    wc.on('did-navigate-in-page', () => this.onDomReady());
    wc.on('did-fail-load', (e, code, desc, url, isMain) => {
      if (isMain && code !== -3) sendJson(this.id, { type: 'error', code, desc, url });
    });
    wc.on('render-process-gone', (e, d) => sendJson(this.id, { type: 'error', code: -1, desc: 'renderer ' + d.reason }));
    this.timer = setInterval(() => this.tick(), 500);
  }

  load(url, volume, loops, comments, forceDirect, looped) {
    if (mapUrl(url).kind === 'web' && !TEST_ALLOW_ANY) {
      log(`[${this.id}] refused (not YouTube/niconico): ${url}`);
      sendJson(this.id, { type: 'error', code: -4, desc: 'YouTube・ニコニコ以外のサイトは開けません', url });
      return;
    }
    this.looped = looped | 0;
    if (!this.looped) this.origLoops = Math.max(0, Math.min(50, loops | 0)); // 「もう一度再生」用
    if (nicoWrapperBroken) forceDirect = true;
    const m = mapUrl(url);
    this.nicoDirect = m.kind === 'niconico' && !!forceDirect;
    this.nicoErrorSent = false;
    this.ytErrorSent = false;
    this.contentNearEnd = false; // YouTube の本編が終わりまで来た
    if (this.nicoDirect) m.target = m.direct;
    if (typeof comments === 'boolean') this.comments = comments;
    this.commentSentAt = 0;
    this.finished = false;
    this.raw = url;
    this.lastState = null;
    this.kind = m.kind;
    if (typeof volume === 'number') this.volume = volume;
    this.loops = Math.max(0, Math.min(50, loops | 0));
    this.loopInjected = false;
    this.reportedDone = false;
    this.pageReady = false;   // 新しいページの dom-ready まで、古いページの状態を読まない
    const yt = String(m.target).match(/[?&]v=([A-Za-z0-9_-]{11})/);
    this.ytId = m.kind === 'youtube' && yt ? yt[1] : null;
    this.userPaused = false;
    this.clickedForPlay = false;
    this.loadedAt = Date.now();
    log(`[${this.id}] load ${m.kind}${this.nicoDirect ? ' (direct)' : ''} ${m.target}`);
    const opts = m.referrer ? { httpReferrer: m.referrer } : {};
    const wc = this.win.webContents;
    if (wc.getURL() === m.target) { wc.reload(); return; } // 同じページを開き直す（ループ）ときは確実に読み込み直す
    wc.loadURL(m.target, opts).catch(err => {
      sendJson(this.id, { type: 'error', code: -2, desc: String(err && err.message || err), url: m.target });
    });
  }

  setAudio(a) {
    this.audio = !!a;
    // 映像を使わないので、描画の回数を最低限にする
    // 描画の回数は下げない（下げると YouTube の広告→本編の切り替えで止まることがあるため）。
    // 音だけのときは、描いた映像をゲームへ送らないだけにする
    try { this.win.webContents.setFrameRate(FPS); } catch (_) {}
  }

  onDomReady() {
    if (this.finished) return;
    this.pageReady = true;
    const wc = this.win.webContents;
    // YouTube が別の動画に移った（自動再生・おすすめ）ら止める
    if (this.ytId) {
      const cur = String(wc.getURL()).match(/[?&]v=([A-Za-z0-9_-]{11})/);
      if (cur && cur[1] !== this.ytId) {
        log(`[${this.id}] YouTube moved to another video (${cur[1]}); closing the page`);
        this.finish('autonav');
        return;
      }
    }
    if (!this.loopInjected) {
      this.loopInjected = true;
      if (this.isNicoWrapped()) wc.executeJavaScript(`window.__vmNico && (window.__vmNico.loopsLeft = ${this.loops | 0})`).catch(() => {});
      else wc.executeJavaScript(loopScript(this.loops, this.kind)).catch(() => {});
    }
    this.win.webContents.insertCSS(COMMON_CSS).catch(() => {});
    if (this.kind === 'niconico' && this.nicoDirect) {
      this.win.webContents.executeJavaScript(NICO_HOOK).catch(() => {});
    }
    if (this.kind === 'youtube') {
      this.win.webContents.insertCSS(YOUTUBE_CSS).catch(() => {});
      // 「自動再生（次の動画）」がオンならオフにする
      this.win.webContents.executeJavaScript(
        "setTimeout(()=>{const t=document.querySelector('.ytp-autonav-toggle-button');" +
        "if(t&&t.getAttribute('aria-checked')==='true')t.click();},3000)").catch(() => {});
      // プレーヤーに大きさの変化を知らせて描き直させる
      this.win.webContents.executeJavaScript(
        "setTimeout(()=>window.dispatchEvent(new Event('resize')),500);" +
        "setTimeout(()=>window.dispatchEvent(new Event('resize')),2000);").catch(() => {});
    }
  }

  async tick() {
    if (this.win.isDestroyed() || this.finished || !this.pageReady) return;
    const wc = this.win.webContents;
    let st;
    const wrapped = this.isNicoWrapped();
    try { st = await wc.executeJavaScript(wrapped ? nicoTickScript(this.volume) : tickScript(this.volume), false); }
    catch (e) { return; }
    if (!st) return;
    if (wrapped) { if (this.nicoTick(st)) return; }
    else if (this.kind === 'niconico' && st.error && !this.nicoErrorSent) {
      this.nicoErrorSent = true;
      sendJson(this.id, { type: 'error', code: -3, desc: 'ニコニコ: ' + st.error, url: this.raw });
    }
    if (this.kind === 'youtube' && st.ytError && !this.ytErrorSent) {
      // 再生できない動画（削除・非公開・年齢制限など）のエラー表示が出ている
      this.ytErrorSent = true;
      log(`[${this.id}] YouTube player shows an error`);
      sendJson(this.id, { type: 'error', code: -5, desc: 'YouTube: この動画は再生できません', url: this.raw });
    }

    // 自動再生の手助け（最初の20秒だけ）
    const since = Date.now() - this.loadedAt;
    if (st.needReload && this.loops > 0) {
      log(`[${this.id}] loop: reloading the niconico player (${this.looped + 1}/${this.looped + this.loops})`);
      this.load(this.raw, this.volume, this.loops - 1, this.comments, true, this.looped + 1);
      return;
    }
    if (st.done && !this.reportedDone) {
      this.reportedDone = true;
      log(`[${this.id}] finished (looped ${this.looped || st.looped} times)`);
      this.finish('ended');
      return;
    }
    // YouTube：本編が終わりまで来たのに「終了」の合図が取れないとき（最後に広告が入った・止まったまま）も終わりにする
    if (this.kind === 'youtube' && this.loops === 0 && !this.reportedDone) {
      if (!st.ad && st.d > 5 && st.t >= st.d - 2) this.contentNearEnd = true;
      if (this.contentNearEnd && (st.ended || st.ad || (st.paused && !this.userPaused))) {
        this.reportedDone = true;
        log(`[${this.id}] finished (end of video${st.ad ? ', skipping the ad after it' : ''})`);
        this.finish('ended');
        return;
      }
    }
    if (!wrapped && !this.userPaused && !st.done && !st.ended && since < 20000) {
      if (st.hasVideo && st.paused && !(this.kind === 'youtube' && (st.ad || st.rs === 0))) {
        wc.executeJavaScript(this.kind === 'youtube' ? YT_PLAY
          : "document.querySelectorAll('video').forEach(v=>{const p=v.play();if(p)p.catch(()=>{})})").catch(() => {});
      } else if (!st.hasVideo && since > 5000 && !this.clickedForPlay) {
        // 動画がまだ無い（再生ボタン待ちのプレーヤー）→ 画面中央をクリック
        this.clickedForPlay = true;
        this.clickAt(0.5, 0.5);
      }
    }

    // 状態の記録（原因調べ用。YouTube のみ、状態が変わったときだけ）
    if (this.kind === 'youtube') {
      const diag = `${st.playing ? 'playing' : 'not-playing'} paused=${st.paused} ended=${st.ended} ad=${st.ad} rs=${st.rs}`;
      if (diag !== this.lastDiag) {
        this.lastDiag = diag;
        log(`[${this.id}] yt state: ${diag} t=${Math.round(st.t)}/${Math.round(st.d)} userPaused=${this.userPaused}`);
      }
    }

    // YouTube が広告ではないのに一時停止したまま続いている：自分で止めていなければ、YouTube のプレーヤーに再生を頼む。
    //  - 広告中・広告どうしの切り替え中（ad=true）は、プレーヤーの処理を邪魔しないよう何もしない
    //  - 広告スキップの直後は、スキップのクリックが本編の「一時停止」として扱われることがあるので、早めに（約1秒で）頼む
    if (this.kind === 'youtube') {
      const selfPaused = !this.userPaused && !st.done && !st.ended && st.hasVideo && st.paused && !st.ad;
      const wait = Date.now() - (this.lastSkip || 0) < 10000 ? 800 : 3000;
      if (!selfPaused) this.pausedSince = 0;
      else if (!this.pausedSince) this.pausedSince = Date.now();
      else if (Date.now() - this.pausedSince > wait && Date.now() - (this.lastKick || 0) > 2500) {
        this.lastKick = Date.now();
        log(`[${this.id}] YouTube paused by itself; asking the player to resume`);
        wc.executeJavaScript(YT_PLAY).catch(() => {});
      }
    }

    // コメントOFF中は、新しく作られた描画レイヤーも隠し続ける
    if (this.kind === 'niconico' && st.hasVideo && !this.comments && Date.now() - this.commentSentAt > 2000)
      this.syncComments(false);

    const key = JSON.stringify([st.playing, st.ad, st.skip, st.title, st.hasVideo, Math.round(st.d), st.showComment, st.done]);
    if (key !== this.lastState) {
      this.lastState = key;
      sendJson(this.id, Object.assign({ type: 'state' }, st));
    }
    // シークバー用：再生位置と長さ（1秒近く動いた・長さが変わった・止まったときに送る）
    if (st.hasVideo) {
      const t = +st.t || 0, d = +st.d || 0;
      const moved = Math.abs(t - (this.sentT == null ? -99 : this.sentT));
      if (moved >= 0.9 || (moved > 0.05 && !st.playing) || Math.round(d) !== this.sentD) {
        this.sentT = t;
        this.sentD = Math.round(d);
        sendJson(this.id, { type: 'time', t, d });
      }
    }
  }

  isNicoWrapped() { return this.kind === 'niconico' && !this.nicoDirect; }

  // 外側のページ方式のときの見張り。true を返したらこの回の処理は終わり
  nicoTick(st) {
    const since = Date.now() - this.loadedAt;
    if (st.error) {
      // はめ込み方式でエラー → 従来の「直接開く」方式で開き直す（そちらでもダメならエラー表示）
      log(`[${this.id}] niconico player error in embedded mode: ${st.error}; opening it directly instead`);
      // はめ込み方式そのものの不調（unexpected_error）のときだけ、以後もずっと直接開く方式にする。
      // sensitive_video など動画ごとのエラーでは切り替えない（次の動画まで直接方式になり、コメントが取れなくなるため）
      if (st.error === 'unexpected_error') nicoWrapperBroken = true;
      this.load(this.raw, this.volume, this.loops, this.comments, true, this.looped);
      return true;
    }
    if (!st.hasVideo) {
      // はめ込みのプレーヤーが応答しない → 従来の「直接開く」方式に切り替える
      if (since > 15000 && !st.error) {
        log(`[${this.id}] embedded player did not respond; falling back to opening it directly`);
        this.load(this.raw, this.volume, this.loops, this.comments, true);
        return true;
      }
      if (since > 6000 && !this.clickedForPlay) { this.clickedForPlay = true; this.clickAt(0.5, 0.5); }
      return false;
    }
    // 自動再生の手助け（最初の20秒、プレーヤーの命令で）
    if (!this.userPaused && !st.done && since < 20000 && st.status !== 2 && st.status !== 4
        && Date.now() - this.lastPlayCmd > 1500) {
      this.lastPlayCmd = Date.now();
      this.win.webContents.executeJavaScript("__vmNicoCmd('play')").catch(() => {});
    }
    return false;
  }

  /** 埋め込みプレーヤー本体（iframe）のフレーム */
  nicoFrame() {
    try {
      const frames = this.win.webContents.mainFrame.framesInSubtree;
      return frames.find(f => f !== this.win.webContents.mainFrame && String(f.url).startsWith(NICO_ORIGIN)) || null;
    } catch (_) { return null; }
  }

  setComments(on) {
    this.comments = !!on;
    log(`[${this.id}] comments ${this.comments ? 'on' : 'off'}`);
    if (this.kind === 'niconico') this.syncComments(true);
  }

  syncComments(report) {
    this.commentSentAt = Date.now();
    let target = this.win.webContents;
    if (this.isNicoWrapped()) {
      // 外側からプレーヤーへ公式の命令を送り、念のためプレーヤー内のコメント描画も隠す
      this.win.webContents.executeJavaScript(
        `__vmNicoCmd('commentVisibilityChange', { commentVisibility: ${this.comments} })`).catch(() => {});
      const fr = this.nicoFrame();
      if (!fr) return;
      target = fr;
    }
    target.executeJavaScript(nicoCommentScript(this.comments))
      .then(r => {
        if (r && (report || r.hidden))
          log(`[${this.id}] comments ${this.comments ? 'shown' : 'hidden'}: canvas=${r.canvases} layers=${r.layers} newlyHidden=${r.hidden} hiddenTotal=${r.totalHidden} videoVisible=${r.videoVisible}`);
      })
      .catch(() => {});
  }

  // 最後まで再生した／別の動画へ移った：最後のコマで止め、ページを閉じる
  finish(reason) {
    if (this.finished) return;
    this.finished = true;
    this.userPaused = true;
    sendJson(this.id, { type: 'ended', reason });
    const wc = this.win.webContents;
    if (this.isNicoWrapped()) wc.executeJavaScript("__vmNicoCmd('pause')").catch(() => {});
    else wc.executeJavaScript("document.querySelectorAll('video').forEach(v=>v.pause())").catch(() => {});
    setTimeout(() => { if (!this.win.isDestroyed() && this.finished) wc.loadURL('about:blank').catch(() => {}); }, 300);
  }

  clickAt(nx, ny) {
    const x = Math.round(WIDTH * nx), y = Math.round(HEIGHT * ny);
    const wc = this.win.webContents;
    wc.sendInputEvent({ type: 'mouseMove', x, y });
    wc.sendInputEvent({ type: 'mouseDown', x, y, button: 'left', clickCount: 1 });
    wc.sendInputEvent({ type: 'mouseUp', x, y, button: 'left', clickCount: 1 });
  }

  async skipAd() {
    // 「スキップ」ボタンが表示されているときだけ、その位置をクリックする
    const r = await this.win.webContents.executeJavaScript(`(() => {
      const b = document.querySelector('.ytp-skip-ad-button, .ytp-ad-skip-button, .ytp-ad-skip-button-modern');
      if (!b || b.offsetParent === null) return null;
      const rc = b.getBoundingClientRect();
      return { x: (rc.left + rc.width / 2) / innerWidth, y: (rc.top + rc.height / 2) / innerHeight };
    })()`).catch(() => null);
    if (r) { this.lastSkip = Date.now(); log(`[${this.id}] skip ad clicked`); this.clickAt(r.x, r.y); }
    sendJson(this.id, { type: 'skip', ok: !!r });
  }

  // シークバー：指定の秒数へ飛ぶ
  seek(sec) {
    if (this.finished || this.win.isDestroyed()) return;
    sec = Math.max(0, +sec || 0);
    const ms = Math.round(sec * 1000);
    this.reportedDone = false;
    this.contentNearEnd = false;
    this.sentT = null; // 次の見張りで新しい位置をすぐ送る
    log(`[${this.id}] seek to ${sec.toFixed(1)}s`);
    const wc = this.win.webContents;
    if (this.isNicoWrapped()) {
      // はめ込み方式：公式の埋め込みと同じ命令（時間はミリ秒）
      wc.executeJavaScript(`(()=>{const s=window.__vmNico;if(s){s.done=false;s.t=${sec};}__vmNicoCmd('seek',{time:${ms}})})()`).catch(() => {});
      return;
    }
    if (this.kind === 'niconico') {
      // 直接開いた方式：プレーヤーの命令を送り、効かなければ <video> を直接動かす
      wc.executeJavaScript(
        `(()=>{try{window.postMessage({eventName:'seek',data:{time:${ms}},sourceConnectorType:1,playerId:'vm'},'*')}catch(_){}` +
        `setTimeout(()=>document.querySelectorAll('video').forEach(v=>{if(Math.abs(v.currentTime-${sec})>2)v.currentTime=${sec}}),700)})()`
      ).catch(() => {});
      return;
    }
    if (this.kind === 'youtube') {
      // YouTube はプレーヤー自身の命令で（<video> を直接いじると広告の切り替えで止まることがある）
      wc.executeJavaScript(
        `(()=>{window.__vmDone=false;const pl=document.getElementById('movie_player');` +
        `if(pl&&typeof pl.seekTo==='function'){pl.seekTo(${sec},true);return;}` +
        `document.querySelectorAll('video').forEach(v=>v.currentTime=${sec})})()`
      ).catch(() => {});
      return;
    }
    wc.executeJavaScript(`(()=>{window.__vmDone=false;document.querySelectorAll('video').forEach(v=>v.currentTime=${sec})})()`).catch(() => {});
  }

  setPaused(p) {
    if (!p && this.finished) {
      log(`[${this.id}] replay`);
      this.load(this.raw, this.volume, this.origLoops | 0, this.comments);
      return;
    }
    this.userPaused = p;
    if (this.isNicoWrapped()) {
      this.win.webContents.executeJavaScript(`__vmNicoCmd('${p ? 'pause' : 'play'}')`).catch(() => {});
      return;
    }
    if (this.kind === 'niconico') {
      // ニコニコはプレーヤーの命令で（効かなければ <video> を直接）
      const cmd = p ? 'pause' : 'play';
      this.win.webContents.executeJavaScript(
        `(()=>{try{window.postMessage({eventName:'${cmd}',sourceConnectorType:1,playerId:'vm'},'*')}catch(_){}` +
        `setTimeout(()=>document.querySelectorAll('video').forEach(v=>{${p ? "if(!v.paused)v.pause()" : "if(v.paused){const r=v.play();if(r)r.catch(()=>{})}"}}),700)})()`
      ).catch(() => {});
      return;
    }
    if (this.kind === 'youtube') {
      // YouTube はプレーヤー自身の命令で（<video> を直接いじると広告の切り替えで止まることがある）
      const yjs = p
        ? "(()=>{const pl=document.getElementById('movie_player');if(pl&&typeof pl.pauseVideo==='function')pl.pauseVideo();else document.querySelectorAll('video').forEach(v=>v.pause())})()"
        : "(()=>{const restart=!!window.__vmDone;window.__vmDone=false;const pl=document.getElementById('movie_player');" +
          "if(pl&&typeof pl.playVideo==='function'){if(restart)pl.seekTo(0,true);pl.playVideo();return;}" +
          "document.querySelectorAll('video').forEach(v=>{if(restart||v.ended)v.currentTime=0;const r=v.play();if(r)r.catch(()=>{})})})()";
      if (!p) this.reportedDone = false;
      this.win.webContents.executeJavaScript(yjs).catch(() => {});
      return;
    }
    const js = p
      ? "document.querySelectorAll('video').forEach(v=>v.pause())"
      : "(()=>{const restart=!!window.__vmDone;window.__vmDone=false;document.querySelectorAll('video').forEach(v=>{if(restart||v.ended)v.currentTime=0;const r=v.play();if(r)r.catch(()=>{})})})()";
    if (!p) this.reportedDone = false;
    this.win.webContents.executeJavaScript(js).catch(() => {});
  }

  close() {
    clearInterval(this.timer);
    if (!this.win.isDestroyed()) this.win.destroy();
  }
}

function getView(id) {
  let v = views.get(id);
  if (!v) { v = new View(id); views.set(id, v); }
  return v;
}

function handle(msg) {
  const id = msg.id | 0;
  switch (msg.cmd) {
    case 'load': {
      const v = getView(id);
      v.setAudio(msg.audio === true);
      v.load(msg.url, msg.volume, msg.loops, msg.comments);
      break;
    }
    case 'comments': { const v = views.get(id); if (v) v.setComments(!!msg.on); break; }
    case 'volume': { const v = views.get(id); if (v) v.volume = Math.max(0, Math.min(1, +msg.v || 0)); break; }
    case 'pause': { const v = views.get(id); if (v) v.setPaused(true); break; }
    case 'play': { const v = views.get(id); if (v) v.setPaused(false); break; }
    case 'skipad': { const v = views.get(id); if (v) v.skipAd(); break; }
    case 'seek': { const v = views.get(id); if (v) v.seek(msg.t); break; }
    case 'click': { const v = views.get(id); if (v) v.clickAt(+msg.x || 0.5, +msg.y || 0.5); break; }
    case 'close': { const v = views.get(id); if (v) { v.close(); views.delete(id); } break; }
    case 'quit': app.exit(0); break;
  }
}

app.on('window-all-closed', () => { /* ゲームとの接続がある限り動き続ける */ });

function startHostServer() {
  return new Promise(resolve => {
    const srv = http.createServer((req, res) => {
      const u = new URL(req.url, 'http://127.0.0.1');
      if (u.pathname === '/nico') {
        const id = (u.searchParams.get('id') || '').replace(/[^a-z0-9]/gi, '');
        const from = (u.searchParams.get('from') || '').replace(/[^0-9]/g, '');
        res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store' });
        res.end(nicoWrapperHtml(id, from));
        return;
      }
      res.writeHead(404); res.end();
    });
    srv.listen(0, '127.0.0.1', () => { hostPort = srv.address().port; resolve(); });
  });
}

app.whenReady().then(async () => {
  if (!PORT) { console.error('no --vm-port'); app.exit(2); return; }
  await startHostServer();
  // はめ込んだニコニコのプレーヤーにも、直接開くときと同じ参照元(nicovideo.jp)を付ける
  try {
    const ses = session.fromPartition('persist:videomonitor');
    // ダウンロード・カメラ/マイク/位置情報/通知などの許可は一切出さない
    ses.on('will-download', e => e.preventDefault());
    ses.setPermissionRequestHandler((wc, permission, cb) => cb(false));
    ses.setPermissionCheckHandler(() => false);
    ses.webRequest.onBeforeSendHeaders({ urls: [NICO_ORIGIN + '/*'] }, (details, cb) => {
      const h = details.requestHeaders;
      if (details.resourceType === 'subFrame') h['Referer'] = 'https://www.nicovideo.jp/';
      cb({ requestHeaders: h });
    });
  } catch (e) { log('referrer hook failed: ' + e.message); }
  sock = net.connect({ host: '127.0.0.1', port: PORT }, () => {
    sock.setNoDelay(true);
    sendJson(0, { type: 'hello', version: process.versions.electron, chrome: process.versions.chrome, w: WIDTH, h: HEIGHT });
    log(`local page server on 127.0.0.1:${hostPort}`);
  });
  let buf = '';
  sock.setEncoding('utf8');
  sock.on('data', d => {
    buf += d;
    let i;
    while ((i = buf.indexOf('\n')) >= 0) {
      const line = buf.substring(0, i).trim();
      buf = buf.substring(i + 1);
      if (!line) continue;
      try { handle(JSON.parse(line)); } catch (e) { log('bad command: ' + e.message); }
    }
  });
  // ゲームが終了・クラッシュしたら一緒に終わる
  sock.on('close', () => app.exit(0));
  sock.on('error', () => app.exit(0));
});
