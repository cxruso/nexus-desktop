// Holograms on the window glass (D54): the Discord feed and the followed Twitch channels that are live.
//
// The user wants them to look like part of the window, not screens floating in front of it: a heads-up display
// projected onto the glass. So each panel is a piece of the glass cylinder itself (a hair in front of it, same radius
// and curve), drawn additively: black adds nothing, so space stays visible through it, and only light is added: a
// faint blue haze rising from the sill (as if projected from there), the text, and neon edge brackets on a brighter
// second layer, so only they reach the bloom threshold and glow (blurred text would be hard to read).
//
// The user can (D54): fold a panel to its title line (click the title bar), move it along the glass (drag anywhere in
// its upper part: the title bar and the band below it) and resize it (drag a bottom corner). The host remembers each panel's place (HudLayoutStore.cs); it arrives
// with the page's init. Text keeps its size: a bigger panel shows more rows.
//
// Layout is in glass coordinates: an angle range (degrees from straight ahead, + = to the left) and heights (m).
// The content comes from the host (FeedService.cs) in 'feed' messages; links stay there: a click on a row sends only
// its index (or -1 for the panel's notice: connect, retry), and the host opens the row's own link.

import * as THREE from '../../three.js';
import { SHELL } from '../RoomShell.js';
import { theme } from '../kit.js';

const DEG = Math.PI / 180;
const R = SHELL.radius + SHELL.windowDepth - 0.012;   // just in front of the glass
const A_MAX = SHELL.windowHalfAngle - 0.3;            // up to the glass's edge (the frame covers any overlap); degrees
const Y_MIN = SHELL.sill + 0.03, Y_MAX = SHELL.head - 0.03;
const HEAD = 0.13;                                    // title bar height, m
const MIN_W = 9, MIN_H = 0.42;                        // smallest panel: degrees, m (expanded)
const GRIP = 0.1;                                     // resize corner hotspot, m
const GRAB = 0.34;                                    // the top band that drags the panel (title bar and below), m
const PX_PER_M = 720, MAX_PX = 2048;
const NEON = 'rgb(30, 155, 255)';
const BODY = HEAD * PX_PER_M + 40;                   // where the notice or the first row starts, px at 720/m
const NOTE_H = 100;                                   // the notice: two lines, px at 720/m

const DEFAULTS = {
  discord: { from: 22, to: 38, bottom: 1.35, top: 2.55, collapsed: false },
  twitch: { from: -38, to: -22, bottom: 1.35, top: 2.55, collapsed: false },
};

export class WindowHud {
  /** ctx: { invalidate(), save(id, state), setCursor(css), open(id, index) } */
  constructor(ctx) {
    this.ctx = ctx;
    this.group = new THREE.Group();
    this.group.name = 'window-hud';
    this.panels = [
      new Panel(this, 'discord', 'DISCORD', drawDiscord, 122),
      new Panel(this, 'twitch', 'TWITCH  ·  LIVE NOW', drawTwitch, 104),
    ];
    this.pickables = this.panels.map((p) => p.hitMesh);
    this.hovered = null;
    this.drag = null;
  }

  /** The remembered layout from the host ({ discord: {...}, twitch: {...} }; missing or bad entries keep their defaults). */
  applyLayout(saved) {
    for (const p of this.panels) {
      const s = saved && saved[p.id];
      if (s && ['from', 'to', 'bottom', 'top'].every((k) => Number.isFinite(s[k]))) p.state = clampState({ ...s, collapsed: !!s.collapsed });
      p.rebuild();
    }
    this.ctx.invalidate();
  }

  /** A feed update from the host: { panel, status, title, note, items: [{ title, text, time, meta, thumb, link }] }. */
  setFeed(msg) {
    const p = this.panels.find((q) => q.id === msg.panel);
    if (!p) return;
    const str = (v, n) => (typeof v === 'string' ? v.slice(0, n) : '');
    const items = (Array.isArray(msg.items) ? msg.items : []).slice(0, 100).map((i) => ({
      title: str(i && i.title, 120), text: str(i && i.text, 200), time: str(i && i.time, 16), meta: str(i && i.meta, 16),
      thumb: i && typeof i.thumb === 'string' && i.thumb.startsWith('data:image/') ? i.thumb : null,
      link: !!(i && i.link),
    }));
    p.setImages(items.map((i) => i.thumb));
    p.feed = { status: str(msg.status, 16), title: str(msg.title, 60) || p.feed.title, note: str(msg.note, 240) || null, items };
    p.rebuild();
    this.ctx.invalidate();
  }

  // ---- input (from InputRouter: hits on this.pickables carry userData.overlay = this)

  hoverAt(hit) {
    const p = hit && hit.object.userData.panel, part = p ? p.partAt(hit) : null;
    const target = part === 'top' || part === 'body' ? p.targetAt(hit) : null;
    for (const q of this.panels) { if (q === p) q.setHover(part, target); else q.setHover(null); }
    this.ctx.setCursor(target !== null ? 'pointer' : part === 'head' || part === 'top' ? 'grab'
      : part === 'grip-l' ? 'nesw-resize' : part === 'grip-r' ? 'nwse-resize' : '');
    this.ctx.invalidate();
  }

  /** The title bar folds the panel; a row opens it (the host has its link); the notice connects or retries. */
  clickAt(hit) {
    const p = hit.object.userData.panel, part = p.partAt(hit);
    if (part === 'head') {
      p.state = clampState({ ...p.state, collapsed: !p.state.collapsed });
      p.rebuild();
      this.ctx.save(p.id, p.state);
      this.hoverAt(null);
      return;
    }
    const target = part === 'top' || part === 'body' ? p.targetAt(hit) : null;
    if (target !== null) this.ctx.open(p.id, target);
  }

  /** A drag that starts on a title bar or a corner moves or resizes that panel; anywhere else it turns the view. */
  dragStart(hit) {
    const p = hit.object.userData.panel, part = p.partAt(hit);
    if (part !== 'head' && part !== 'top' && part !== 'grip-l' && part !== 'grip-r') return false;
    const at = glassAt(hit.point);
    this.drag = { p, part, a0: at.a, y0: at.y, s0: { ...p.state } };
    this.ctx.setCursor(part === 'head' || part === 'top' ? 'grabbing' : part === 'grip-l' ? 'nesw-resize' : 'nwse-resize');
    return true;
  }

  dragMove(ray) {
    const d = this.drag;
    if (!d) return;
    const at = rayToGlass(ray);
    if (!at) return;
    const da = at.a - d.a0, dy = at.y - d.y0, s = d.s0;
    if (d.part === 'head' || d.part === 'top') {
      d.p.state = clampState({ ...s, from: s.from + da, to: s.to + da, bottom: s.bottom + dy, top: s.top + dy });
      d.p.place();
    } else {
      // grip-r is the corner on the right as seen (the smaller angle), grip-l the left one
      const n = { ...s, bottom: Math.min(s.bottom + dy, s.top - MIN_H) };
      if (d.part === 'grip-r') n.from = Math.min(s.from + da, s.to - MIN_W);
      else n.to = Math.max(s.to + da, s.from + MIN_W);
      d.p.state = clampState(n, true);
      d.p.rebuildSoon();
    }
    this.ctx.invalidate();
  }

  dragEnd() {
    const d = this.drag;
    this.drag = null;
    if (!d) return;
    d.p.rebuild();
    this.ctx.save(d.p.id, d.p.state);
    this.ctx.setCursor('');
    this.ctx.invalidate();
  }

  dispose() { for (const p of this.panels) p.dispose(); }
}

// Keeps a panel inside the window and at least its minimum size; resizing keeps the opposite edges where they are.
function clampState(s, resizing = false) {
  const n = { ...s };
  let w = Math.max(MIN_W, Math.min(n.to - n.from, 2 * A_MAX));
  let h = Math.max(MIN_H, Math.min(n.top - n.bottom, Y_MAX - Y_MIN));
  if (resizing) {
    n.from = Math.max(-A_MAX, n.from); n.to = Math.min(A_MAX, n.to);
    n.bottom = Math.max(Y_MIN, n.bottom); n.top = Math.min(Y_MAX, n.top);
    return n;
  }
  n.from = Math.min(Math.max(n.from, -A_MAX), A_MAX - w); n.to = n.from + w;
  n.top = Math.min(Math.max(n.top, Y_MIN + h), Y_MAX); n.bottom = n.top - h;
  return n;
}

// Glass coordinates of a point: angle (degrees, + = left of straight ahead) and height.
function glassAt(p) { return { a: Math.atan2(-p.x, -p.z) / DEG, y: p.y }; }

// Where a ray from inside the room meets the hologram cylinder (the far root: the camera is inside it).
function rayToGlass(ray) {
  const o = ray.origin, d = ray.direction;
  const a = d.x * d.x + d.z * d.z, b = 2 * (o.x * d.x + o.z * d.z), c = o.x * o.x + o.z * o.z - R * R;
  const disc = b * b - 4 * a * c;
  if (a < 1e-9 || disc < 0) return null;
  const t = (-b + Math.sqrt(disc)) / (2 * a);
  return t > 0 ? glassAt(new THREE.Vector3().copy(d).multiplyScalar(t).add(o)) : null;
}

class Panel {
  constructor(hud, id, title, painter, rowH) {
    Object.assign(this, { hud, id, painter, rowH });
    this.feed = { status: 'loading', title, note: 'Connecting…', items: [] };
    this.imgs = new Map();
    this.state = { ...DEFAULTS[id] };
    this.hover = null;
    this.hoverTarget = null;
    this.group = new THREE.Group();
    this.layers = [['content', 1.0, 1002], ['lines', 2.4, 1003]].map(([name, gain, order]) => {
      const canvas = document.createElement('canvas');
      const tex = new THREE.CanvasTexture(canvas);
      tex.colorSpace = THREE.SRGBColorSpace;
      tex.anisotropy = 8;
      // seen from inside the cylinder the texture's u runs right-to-left: mirror it
      tex.wrapS = THREE.RepeatWrapping; tex.repeat.x = -1; tex.offset.x = 1;
      const mat = new THREE.MeshBasicMaterial({ map: tex, transparent: true, blending: THREE.AdditiveBlending, depthWrite: false, side: THREE.BackSide });
      mat.color.setScalar(gain);
      const mesh = new THREE.Mesh(new THREE.BufferGeometry(), mat);
      mesh.renderOrder = order;   // after the glass (1001)
      mesh.name = `window-hud-${id}-${name}`;
      this.group.add(mesh);
      return { name, canvas, tex, mesh };
    });
    this.hitMesh = this.layers[0].mesh;
    this.hitMesh.userData.overlay = hud;
    this.hitMesh.userData.panel = this;
    hud.group.add(this.group);
    this.rebuild();
  }

  get widthM() { return R * (this.state.to - this.state.from) * DEG; }
  get heightM() { return this.state.collapsed ? HEAD : this.state.top - this.state.bottom; }

  /** Moving only turns and lifts the panel; nothing is redrawn. */
  place() {
    const s = this.state;
    this.group.rotation.y = ((s.from + s.to) / 2) * DEG;
    this.group.position.y = s.top - this.heightM / 2;
    this.group.updateMatrixWorld(true);   // picking is right at once, even before the next frame is drawn
  }

  rebuildSoon() {
    if (this.pending) return;
    this.pending = true;
    requestAnimationFrame(() => { this.pending = false; this.rebuild(); this.hud.ctx.invalidate(); });
  }

  rebuild() {
    const w = this.widthM, h = this.heightM, len = (this.state.to - this.state.from) * DEG;
    const px = Math.min(PX_PER_M, MAX_PX / w, MAX_PX / h), k = px / PX_PER_M;
    const geo = new THREE.CylinderGeometry(R, R, h, Math.max(8, Math.round(len / DEG)), 1, true, Math.PI - len / 2, len);
    for (const L of this.layers) {
      L.canvas.width = Math.max(16, Math.round(w * px)); L.canvas.height = Math.max(16, Math.round(h * px));
      const c = L.canvas.getContext('2d');
      c.clearRect(0, 0, L.canvas.width, L.canvas.height);
      c.fillStyle = '#000'; c.fillRect(0, 0, L.canvas.width, L.canvas.height);
      drawFrame(c, L.canvas.width, L.canvas.height, L.name, k, this);
      if (!this.state.collapsed) this.painter(c, L.canvas.width, L.canvas.height, L.name, k, this);
      // a resized canvas needs a fresh GPU texture
      L.tex.dispose(); L.tex.needsUpdate = true;
      L.mesh.geometry.dispose();
      L.mesh.geometry = geo;
    }
    this.place();
  }

  setHover(part, target = null) {
    if (part === this.hover && target === this.hoverTarget) return;
    this.hover = part;
    this.hoverTarget = target;
    if (!this.hud.drag) this.rebuild();
  }

  /** Where the notice and the rows are (px at 720/m from the top) and how many rows fit. */
  layout() {
    const f = this.feed, top = BODY + (f.note ? NOTE_H : 0);
    const n = Math.max(0, Math.min(f.items.length, Math.floor((this.heightM * PX_PER_M - top - 20) / this.rowH)));
    return { note: BODY, top, n };
  }

  /** What a click there opens: a row's index (rows with a link), -1 for a notice that acts (connect, retry), or null. */
  targetAt(hit) {
    if (!hit.uv || this.state.collapsed) return null;
    const y = (1 - hit.uv.y) * this.heightM * PX_PER_M, L = this.layout(), f = this.feed;
    if (f.note && y >= L.note && y < L.top) return f.status === 'connect' || f.status === 'error' ? -1 : null;
    const i = Math.floor((y - L.top) / this.rowH);
    return y >= L.top && i < L.n && f.items[i].link ? i : null;
  }

  /** Stream previews (data: URLs from the host), decoded once; the panel redraws when one is ready. */
  setImages(urls) {
    const old = this.imgs, next = new Map();
    for (const u of urls) {
      if (!u || next.has(u)) continue;
      let img = old.get(u);
      if (!img) {
        img = new Image();
        img.onload = () => { if (this.imgs.get(u) === img) this.rebuildSoon(); };
        img.src = u;
      }
      next.set(u, img);
    }
    this.imgs = next;
  }

  image(url) {
    const img = url && this.imgs.get(url);
    return img && img.complete && img.naturalWidth > 0 ? img : null;
  }

  /** Which part of the panel a hit is on: 'head' (title bar: click folds, drag moves), 'top' (the band below it: drag
   *  moves), 'grip-l', 'grip-r' (bottom corners: drag resizes) or 'body'. */
  partAt(hit) {
    if (!hit.uv) return 'body';
    const x = (1 - hit.uv.x) * this.widthM, y = (1 - hit.uv.y) * this.heightM;   // metres from the top-left as seen
    if (y < HEAD) return 'head';
    if (!this.state.collapsed && y > this.heightM - GRIP) {
      if (x < GRIP) return 'grip-l';
      if (x > this.widthM - GRIP) return 'grip-r';
    }
    return y < GRAB ? 'top' : 'body';
  }

  dispose() {
    for (const L of this.layers) { L.tex.dispose(); L.mesh.geometry.dispose(); L.mesh.material.dispose(); }
    this.group.removeFromParent();
  }
}

// ---------------------------------------------------------------- drawing (canvas px; dark = see-through)
// k: canvas px per (1/720 m), so text and lines keep their size whatever the panel's size.

function drawFrame(c, w, h, layer, k, panel) {
  const pad = 34 * k, head = HEAD * PX_PER_M * k, folded = panel.state.collapsed, hv = panel.hover;
  if (layer === 'content') {
    // projected haze: strongest at the bottom edge (towards the sill), fading upwards, plus a faint even wash
    const haze = c.createLinearGradient(0, h, 0, 0);
    haze.addColorStop(0, `rgba(30, 155, 255, ${folded ? 0.10 : 0.16})`);
    haze.addColorStop(folded ? 1 : 0.35, 'rgba(30, 155, 255, 0.06)');
    haze.addColorStop(1, 'rgba(30, 155, 255, 0.035)');
    c.fillStyle = haze; c.fillRect(0, 0, w, h);
    if (hv === 'head' || hv === 'top') { c.fillStyle = 'rgba(30, 155, 255, 0.12)'; c.fillRect(0, 0, w, head); }
    c.fillStyle = 'rgba(30, 155, 255, 0.05)';   // scan lines, barely there
    for (let y = 0; y < h; y += 6 * k) c.fillRect(0, y, w, 1.5 * k);
    c.font = `600 ${Math.round(32 * k)}px ${theme.font}`;
    c.textBaseline = 'middle'; c.textAlign = 'left';
    c.fillStyle = 'rgba(150, 210, 255, 0.95)';
    const f = panel.feed;
    spaced(c, f.title, pad, head / 2, 3 * k, w - pad * 2 - 150 * k);
    if (panel.id === 'twitch' && f.status === 'ok' && f.items.length) {
      c.textAlign = 'right'; c.font = `500 ${Math.round(24 * k)}px ${theme.font}`; c.fillStyle = 'rgba(150, 210, 255, 0.7)';
      c.fillText(`${f.items.length} live`, w - pad - 52 * k, head / 2); c.textAlign = 'left';
    }
    if (folded || !f.note) return;
    // the notice: what is going on (loading, sign-in code, an error); clickable when it can do something
    const y0 = BODY * k;
    if (hv && panel.hoverTarget === -1) { c.fillStyle = 'rgba(30, 155, 255, 0.10)'; c.fillRect(pad - 12 * k, y0 - 8 * k, w - pad * 2 + 24 * k, (NOTE_H - 12) * k); }
    c.font = `400 ${Math.round(30 * k)}px ${theme.font}`;
    c.fillStyle = f.status === 'error' ? 'rgba(255, 196, 160, 0.95)' : 'rgba(205, 230, 250, 0.95)';
    wrap(c, f.note, w - pad * 2, 2).forEach((line, i) => c.fillText(line, pad, y0 + (22 + i * 40) * k));
    return;
  }
  // lines: neon corner brackets, a header rule with a notch, a fold chevron, and grip marks in the bottom corners
  c.strokeStyle = NEON; c.lineCap = 'square'; c.lineWidth = 3 * k;
  const b = (folded ? 26 : 46) * k, m = 6 * k;
  for (const [x, y, sx, sy] of [[m, m, 1, 1], [w - m, m, -1, 1], [m, h - m, 1, -1], [w - m, h - m, -1, -1]]) {
    c.beginPath(); c.moveTo(x, y + sy * b); c.lineTo(x, y); c.lineTo(x + sx * b, y); c.stroke();
  }
  // chevron: points down when folded (click to open), up when open
  const cx = w - pad - 14 * k, cy = head / 2, cs = 11 * k, dir = folded ? 1 : -1;
  c.lineWidth = 2.6 * k; c.globalAlpha = hv === 'head' ? 1 : 0.75;
  c.beginPath(); c.moveTo(cx - cs, cy - dir * cs / 2); c.lineTo(cx, cy + dir * cs / 2); c.lineTo(cx + cs, cy - dir * cs / 2); c.stroke();
  c.globalAlpha = 1;
  if (folded) return;
  c.lineWidth = 1.6 * k; c.globalAlpha = 0.8;
  c.beginPath(); c.moveTo(pad, head); c.lineTo(pad + 120 * k, head); c.lineTo(pad + 134 * k, head + 10 * k); c.lineTo(w - pad, head + 10 * k); c.stroke();
  const f = panel.feed;
  if (f.note && (f.status === 'connect' || f.status === 'error')) {   // a clickable notice gets a neon tick beside it
    c.lineWidth = 3 * k; c.globalAlpha = panel.hoverTarget === -1 ? 1 : 0.7;
    c.beginPath(); c.moveTo(pad - 16 * k, BODY * k); c.lineTo(pad - 16 * k, (BODY + 70) * k); c.stroke();
  }
  // grips: three short diagonal strokes in each bottom corner
  for (const [side, part] of [[-1, 'grip-l'], [1, 'grip-r']]) {
    c.globalAlpha = hv === part ? 1 : 0.45; c.lineWidth = 2 * k;
    const x0 = side < 0 ? 18 * k : w - 18 * k, y0 = h - 18 * k;
    for (let i = 1; i <= 3; i++) {
      const s = i * 10 * k;
      c.beginPath(); c.moveTo(x0, y0 - s); c.lineTo(x0 - side * s, y0); c.stroke();
    }
  }
  c.globalAlpha = 1;
}

function drawDiscord(c, w, h, layer, k, panel) {
  if (layer !== 'content') return;
  const pad = 34 * k, L = panel.layout(), rowH = panel.rowH * k;
  panel.feed.items.slice(0, L.n).forEach((it, i) => {
    const y = L.top * k + i * rowH;
    if (panel.hoverTarget === i) { c.fillStyle = 'rgba(30, 155, 255, 0.10)'; c.fillRect(pad - 12 * k, y - 4 * k, w - pad * 2 + 24 * k, rowH - 8 * k); }
    c.font = `400 ${Math.round(28 * k)}px ${theme.font}`;
    const tw = it.time ? c.measureText(it.time).width : 0;
    c.textAlign = 'right'; c.fillStyle = 'rgba(160, 205, 240, 0.8)';
    c.fillText(it.time, w - pad, y + 29 * k); c.textAlign = 'left';
    c.font = `700 ${Math.round(38 * k)}px ${theme.font}`; c.fillStyle = 'rgba(255, 255, 255, 0.95)';
    c.fillText(fit(c, it.title, w - pad * 2 - tw - 24 * k), pad, y + 26 * k);
    c.font = `400 ${Math.round(40 * k)}px ${theme.font}`; c.fillStyle = 'rgba(230, 242, 255, 0.95)';
    c.fillText(fit(c, it.text, w - pad * 2), pad, y + 78 * k);
    if (i < L.n - 1) { c.fillStyle = 'rgba(30, 155, 255, 0.22)'; c.fillRect(pad, y + rowH - 10 * k, w - pad * 2, 1.5 * k); }
  });
}

function drawTwitch(c, w, h, layer, k, panel) {
  const pad = 34 * k, L = panel.layout(), rowH = panel.rowH * k;
  panel.feed.items.slice(0, L.n).forEach((it, i) => {
    const y = L.top * k + i * rowH, th = rowH - 22 * k, tw = th * 16 / 9;
    if (layer === 'lines') {   // the preview frame glows like the brackets
      c.strokeStyle = NEON; c.lineWidth = 1.6 * k; c.globalAlpha = panel.hoverTarget === i ? 1 : 0.7;
      c.strokeRect(pad, y, tw, th); c.globalAlpha = 1;
      return;
    }
    if (panel.hoverTarget === i) { c.fillStyle = 'rgba(30, 155, 255, 0.10)'; c.fillRect(pad - 12 * k, y - 8 * k, w - pad * 2 + 24 * k, rowH - 6 * k); }
    const img = panel.image(it.thumb);
    if (img) { c.globalAlpha = 0.85; c.drawImage(img, pad, y, tw, th); c.globalAlpha = 1; }
    else { c.fillStyle = 'rgba(30, 155, 255, 0.10)'; c.fillRect(pad, y, tw, th); }   // no preview (yet)
    const x = pad + tw + 22 * k;
    c.textAlign = 'right'; c.font = `600 ${Math.round(30 * k)}px ${theme.font}`; c.fillStyle = 'rgba(255, 120, 130, 0.95)';
    const viewers = it.meta ? `● ${it.meta}` : '';
    c.fillText(viewers, w - pad, y + th * 0.3);
    const vw = viewers ? c.measureText(viewers).width + 20 * k : 0;
    c.textAlign = 'left';
    c.font = `700 ${Math.round(38 * k)}px ${theme.font}`; c.fillStyle = 'rgba(255, 255, 255, 0.95)';
    c.fillText(fit(c, it.title, w - x - pad - vw), x, y + th * 0.3);
    c.font = `400 ${Math.round(30 * k)}px ${theme.font}`; c.fillStyle = 'rgba(195, 222, 245, 0.88)';
    c.fillText(fit(c, it.text, w - x - pad), x, y + th * 0.78);
  });
}

function spaced(c, text, x, y, gap, max) {
  const x0 = x;
  for (const ch of text) {
    const cw = c.measureText(ch).width;
    if (x + cw - x0 > max) { c.fillText('…', x, y); return; }
    c.fillText(ch, x, y); x += cw + gap;
  }
}

function fit(c, text, max) {
  if (c.measureText(text).width <= max) return text;
  let t = text;
  while (t.length > 1 && c.measureText(t + '…').width > max) t = t.slice(0, -1);
  return t + '…';
}

// Words onto at most maxLines lines; the last one is cut with an ellipsis if the text goes on.
function wrap(c, text, max, maxLines) {
  const words = text.split(/\s+/), out = [];
  let line = '';
  for (let i = 0; i < words.length; i++) {
    const t = line ? `${line} ${words[i]}` : words[i];
    if (!line || c.measureText(t).width <= max) { line = t; continue; }
    if (out.length === maxLines - 1) { out.push(fit(c, [line, ...words.slice(i)].join(' '), max)); return out; }
    out.push(fit(c, line, max));
    line = words[i];
  }
  if (line) out.push(fit(c, line, max));
  return out;
}
