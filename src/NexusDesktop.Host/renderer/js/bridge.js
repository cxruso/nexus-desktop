// The renderer's only channel to the host. The host validates everything it receives (BridgeProtocol.cs);
// the renderer has no other access to the machine.

const webview = window.chrome && window.chrome.webview;
const handlers = new Map();
const pending = new Map();
let nextRequest = 1;

if (webview) {
  webview.addEventListener('message', (e) => {
    const msg = e.data;
    if (!msg || typeof msg.type !== 'string') return;
    if (msg.type === 'actionResult') {
      const p = pending.get(msg.requestId);
      if (p) { pending.delete(msg.requestId); clearTimeout(p.timer); p.resolve(msg); }
      return;
    }
    for (const fn of handlers.get(msg.type) || []) {
      try { fn(msg); } catch (err) { log('error', `handler for '${msg.type}' failed: ${err && err.stack || err}`); }
    }
  });
}

function send(msg) {
  if (webview) webview.postMessage(msg);
}

export function on(type, fn) {
  if (!handlers.has(type)) handlers.set(type, []);
  handlers.get(type).push(fn);
}

export function log(level, msg) {
  send({ type: 'log', level, msg: String(msg).slice(0, 2000) });
  if (!webview) console[level === 'error' ? 'error' : 'log'](msg);
}

export function ready(info) { send({ type: 'ready', info }); }
/** The watchdog's heartbeat (D70): frames that failed to draw since the last one, and whether WebGL is lost. */
export function alive(drawErrors, glLost) { send({ type: 'alive', drawErrors, glLost }); }

/** Asks the host to run a configured action by id. Resolves with {ok, message}. */
export function invokeAction(actionId) {
  const requestId = nextRequest++;
  return new Promise((resolve) => {
    const timer = setTimeout(() => { pending.delete(requestId); resolve({ ok: false, message: 'no answer from host' }); }, 10000);
    pending.set(requestId, { resolve, timer });
    send({ type: 'invokeAction', requestId, action: actionId });
  });
}

export function subscribe(channels) { if (channels.length) send({ type: 'subscribe', channels }); }
export function unsubscribe(channels) { if (channels.length) send({ type: 'unsubscribe', channels }); }
export function exitCommandMode() { send({ type: 'exitCommandMode' }); }
export function openSettings() { send({ type: 'openSettings' }); }
/** This page generated sky event id: when its afterglow starts and when it ends, in event seconds (D85). */
export function skyEventInfo(id, afterglowFrom, end, summary) { send({ type: 'skyEventInfo', id, afterglowFrom, end, summary }); }
/** Tells the host the room's light mode changed (it remembers it and passes it to the other monitors). */
export function setLightMode(mode) { send({ type: 'lightMode', mode }); }
/** A window hologram was moved, resized or folded: the host remembers it (D54). */
export function saveHudLayout(panel, s) {
  send({ type: 'hudLayout', panel, from: s.from, to: s.to, bottom: s.bottom, top: s.top, collapsed: !!s.collapsed });
}
/** A hologram row (index) or its notice (-1) was clicked: the host opens the row's link, or connects / retries (D54). */
export function openFeedItem(panel, index) { send({ type: 'openFeedItem', panel, index }); }
/** Spotify's Volume Mixer level, 0..100 (the now-playing display's slider; D65). */
export function setMediaVolume(percent) { send({ type: 'mediaVolume', value: Math.max(0, Math.min(100, Math.round(percent))) }); }
/** Plays Spotify's track from this many seconds (the now-playing timeline; D75). */
export function seekMedia(seconds) { send({ type: 'mediaSeek', value: Math.max(0, Math.round(seconds * 10) / 10) }); }
/** The audio dial's volume, 0..100: Sonar's master volume, or without Sonar the Windows volume (D74). */
export function setAudioVolume(percent) { send({ type: 'audioVolume', value: Math.max(0, Math.min(100, Math.round(percent))) }); }
export function diag(kind, data) { send({ type: 'diag', kind, ...data }); }

export const connected = !!webview;
