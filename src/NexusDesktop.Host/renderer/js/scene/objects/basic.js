import * as THREE from '../../three.js';
import { register } from '../ObjectRegistry.js';
import { CanvasPanel, fitText, roundRect, material, theme, disposeTree, panelSize, loadIcon } from '../kit.js';
import { loadTexture } from '../RoomAssets.js';

// Placeholder-quality interactive objects for Phase 3. Phase 4 replaces their looks, not their interface.

/** Shared hover/press/result feedback for clickable objects: a glowing edge strip whose colour shows state. */
function feedbackStrip(width, ctx) {
  const mat = new THREE.MeshBasicMaterial({ color: theme.accentSoft, transparent: true, opacity: 0.5, toneMapped: false });
  const strip = new THREE.Mesh(new THREE.BoxGeometry(width, 0.02, 0.02), mat);
  let hover = false, flashUntil = 0;
  const api = {
    mesh: strip,
    hover(on) { hover = on; set(); },
    flash(color) {
      mat.color.set(color); mat.opacity = 1; flashUntil = performance.now() + 700;
      ctx.loop.animate({ update: () => { if (performance.now() < flashUntil) return true; set(); return false; } });
      ctx.invalidate();
    },
  };
  function set() {
    if (performance.now() < flashUntil) return;
    mat.color.set(hover ? theme.accent : theme.accentSoft);
    mat.opacity = hover ? 1 : 0.5;
    ctx.invalidate();
  }
  return api;
}

register('console', (def, ctx) => {
  const g = new THREE.Group();
  const body = new THREE.Mesh(new THREE.BoxGeometry(0.7, 0.9, 0.45), material('surface'));
  body.position.y = 0.45;
  const top = new THREE.Mesh(new THREE.BoxGeometry(0.74, 0.05, 0.5), material('surfaceDark'));
  top.position.y = 0.92;
  top.rotation.x = -0.25;
  const label = new CanvasPanel(0.66, 0.2, (c, w, h) => {
    roundRect(c, 4, 4, w - 8, h - 8, 12, 'rgba(8,20,28,0.85)', '#2a6a88');
    fitText(c, def.label || def.id, w / 2, h / 2, w - 24, Math.round(h * 0.5), theme.text);
  });
  label.mesh.position.set(0, 1.12, 0.05);
  const fb = feedbackStrip(0.7, ctx);
  fb.mesh.position.set(0, 0.95, 0.24);
  g.add(body, top, label.mesh, fb.mesh);
  return {
    object3d: g,
    pickables: [body, top, label.mesh],
    onHover: (on) => fb.hover(on),
    onActivate: () => fb.flash(theme.accent),
    onActionResult: (r) => fb.flash(r.ok ? theme.ok : theme.warn),
    dispose: () => { label.dispose(); disposeTree(g); },
  };
});

register('button', (def, ctx) => {
  const panel = new CanvasPanel(1.0, 0.28, (c, w, h) => {
    roundRect(c, 4, 4, w - 8, h - 8, h / 2 - 4, 'rgba(10,30,42,0.85)', '#4fd1ff', 3);
    fitText(c, def.label || def.id, w / 2, h / 2, w - 40, Math.round(h * 0.45), theme.text);
  });
  panel.mesh.rotation.x = -0.5;
  const g = new THREE.Group();
  g.add(panel.mesh);
  const baseOpacity = 0.75;
  panel.mesh.material.opacity = baseOpacity;
  return {
    object3d: g,
    pickables: [panel.mesh],
    onHover: (on) => { panel.mesh.material.opacity = on ? 1 : baseOpacity; panel.mesh.scale.setScalar(on ? 1.06 : 1); ctx.invalidate(); },
    onActionResult: () => {},
    dispose: () => panel.dispose(),
  };
});

register('screen', (def, ctx) => {
  const text = (def.props && def.props.text) || def.label || '';
  const [pw, ph, pxPerM] = panelSize(def, 3.2, 0.5);
  const panel = new CanvasPanel(pw, ph, (c, w, h) => {
    const grad = c.createLinearGradient(0, 0, w, 0);
    grad.addColorStop(0, 'rgba(79,209,255,0)'); grad.addColorStop(0.5, 'rgba(79,209,255,0.18)'); grad.addColorStop(1, 'rgba(79,209,255,0)');
    c.fillStyle = grad; c.fillRect(0, 0, w, h);
    fitText(c, text.toUpperCase(), w / 2, h / 2, w - 40, Math.round(h * 0.5), theme.text, 300);
  }, { opacity: 0.95, pxPerM });
  // ambient: a slow shimmer of the panel's opacity (only while ambient animation is allowed)
  return {
    object3d: panel.mesh,
    ambient: (dt, t) => { panel.mesh.material.opacity = 0.85 + 0.1 * Math.sin(t * 1.3 + text.length); },
    dispose: () => panel.dispose(),
  };
});

register('placeholder', (def) => {
  const panel = new CanvasPanel(0.8, 0.3, (c, w, h) => {
    roundRect(c, 4, 4, w - 8, h - 8, 8, 'rgba(40,20,10,0.8)', '#ffcf6b');
    fitText(c, `unknown type '${def.type}'`, w / 2, h / 2, w - 20, Math.round(h * 0.3), theme.warn);
  });
  panel.mesh.position.y = 1;
  return { object3d: panel.mesh, dispose: () => panel.dispose() };
});

/**
 * A launch tile: the app's icon (from Windows, via the host) with its name underneath; the label alone where there
 * is no icon. Made to sit on a model's screen (def.fit), it also works floating.
 */
register('app', (def, ctx) => {
  const [pw, ph, pxPerM] = panelSize(def, 0.3, 0.26);
  let icon = null, hover = false, flash = null, flashUntil = 0, disposed = false;
  const label = def.label || def.id;
  const iconOnly = !!(def.props && def.props.iconOnly);   // the name still shows if the icon is missing
  const panel = new CanvasPanel(pw, ph, (c, w, h) => {
    const pad = Math.round(Math.min(w, h) * 0.05), r = Math.round(Math.min(w, h) * 0.08);
    // no box at rest (the user's choice): icon and name sit straight on the glass; a faint one shows on hover or flash
    const lit = flash || (hover ? theme.accent : null);
    if (lit) roundRect(c, pad, pad, w - 2 * pad, h - 2 * pad, r, 'rgba(79,209,255,0.12)',
      typeof lit === 'number' ? '#' + lit.toString(16).padStart(6, '0') : lit, Math.max(2, Math.round(h * 0.012)));
    if (icon && iconOnly) {
      // no name under it (props.iconOnly, the user's choice for the command desk): the icon alone, centred
      const s = Math.min(w * 0.6, h * 0.62);
      c.drawImage(icon, (w - s) / 2, (h - s) / 2, s, s);
    } else if (icon) {
      const s = Math.min(w * 0.6, h * 0.56);
      c.drawImage(icon, (w - s) / 2, h * 0.4 - s / 2, s, s);
      fitText(c, label, w / 2, h * 0.82, w - 4 * pad, Math.round(h * 0.11), hover ? theme.text : theme.textDim, 500);
    } else {
      fitText(c, label, w / 2, h / 2, w - 4 * pad, Math.round(h * 0.2), theme.text, 500);
    }
  }, { pxPerM });
  loadIcon(def.action).then((bmp) => { if (!bmp || disposed) return; icon = bmp; panel.redraw(); ctx.invalidate(); });
  const redraw = () => { panel.redraw(); ctx.invalidate(); };
  return {
    object3d: panel.mesh,
    pickables: [panel.mesh],
    onHover: (on) => { hover = on; redraw(); },
    onActionResult: (res) => {
      flash = res.ok ? theme.ok : theme.warn; flashUntil = performance.now() + 700; redraw();
      ctx.loop.animate({ update: () => { if (performance.now() < flashUntil) return true; flash = null; redraw(); return false; } });
    },
    dispose: () => { disposed = true; if (icon && icon.close) icon.close(); panel.dispose(); },
  };
});

/**
 * One of the desk's physical keys. Fitted onto a keycap (def.fit.key: its width, depth and height; the object sits
 * at the cap's top centre). props.symbol names a white-on-transparent symbol in the assets folder (the pack's
 * icon-*.png), laid flush on the cap in bright red. No label and no glow: the user wanted only the red symbol,
 * bright but not lit, so it is tone-mapped like the room and stays under the bloom threshold. Hover lightens it.
 */
/** White line symbols on transparent, like the pack's icon-*.png, for keys whose icon the pack does not have yet. */
function drawnSymbol(name) {
  if (name !== 'lightbulb') return null;
  const s = 256, c = document.createElement('canvas');
  c.width = c.height = s;
  const g = c.getContext('2d');
  g.strokeStyle = '#fff'; g.lineWidth = 14; g.lineCap = 'round'; g.lineJoin = 'round';
  // the bulb: a circle narrowing into the neck
  g.beginPath();
  g.arc(128, 104, 62, Math.PI * 0.78, Math.PI * 2.22);
  g.lineTo(158, 176); g.lineTo(98, 176); g.closePath();
  g.stroke();
  // the screw base
  for (const y of [198, 222]) { g.beginPath(); g.moveTo(100, y); g.lineTo(156, y); g.stroke(); }
  g.beginPath(); g.moveTo(114, 244); g.lineTo(142, 244); g.stroke();
  const tex = new THREE.CanvasTexture(c);
  tex.colorSpace = THREE.SRGBColorSpace;
  tex.anisotropy = 4;
  return tex;
}

/** Puts the key's symbol (or the room's drawn stand-in) on mat once loaded; returns { disposed } to cancel. */
function keySymbol(def, mat, ctx) {
  const state = { disposed: false };
  const symbol = def.props && def.props.symbol, fallback = def.props && def.props.fallbackSymbol;
  if (symbol || fallback) (symbol ? loadTexture(symbol) : Promise.resolve(null)).then((tex) => {
    if (!tex && fallback) tex = drawnSymbol(fallback);
    if (!tex) return;
    if (state.disposed) { tex.dispose(); return; }
    mat.map = tex; mat.visible = true; mat.needsUpdate = true; ctx.invalidate();
  });
  return state;
}

/**
 * A key on a screen: the command desk's flush keypad (v6, D56) shows the keys as a grid on its glass (def.fit: the
 * key's cell, w x h metres, in the screen's plane; below: the gap to the next row). Each key is its red symbol; the
 * rows are parted by red lines (the user's choice: horizontal lines only, no boxes or columns), each key drawing the
 * piece under its own cell. Hover lights a faint panel behind the symbol; a press flashes it.
 */
function screenKey(def, ctx) {
  const { w, h } = def.fit;
  const g = new THREE.Group();
  const c = document.createElement('canvas');
  c.width = Math.round(256 * Math.max(1, w / h)); c.height = Math.round(256 * Math.max(1, h / w));
  roundRect(c.getContext('2d'), 4, 4, c.width - 8, c.height - 8, Math.min(c.width, c.height) * 0.12, 'rgba(30, 155, 255, 0.16)');
  const tileTex = new THREE.CanvasTexture(c);
  tileTex.colorSpace = THREE.SRGBColorSpace;
  tileTex.anisotropy = 8;   // seen at a shallow angle from the seat
  const DIM = 0;   // the hover panel: hidden until the pointer is on the key
  const tileMat = new THREE.MeshBasicMaterial({ map: tileTex, transparent: true, depthWrite: false, opacity: DIM });
  const tile = new THREE.Mesh(new THREE.PlaneGeometry(w, h), tileMat);
  tile.renderOrder = 1;
  g.add(tile);
  const red = new THREE.Color('#ff1a1a'), redHover = new THREE.Color('#ff6a6a');
  const below = (def.fit.below > 0 && def.fit.below) || 0;
  if (below) {   // the red row divider in the middle of the gap under this cell, across its full width
    const line = new THREE.Mesh(new THREE.PlaneGeometry(w, 0.004), new THREE.MeshBasicMaterial({ color: red.clone() }));
    line.position.set(0, -h / 2 - below / 2, 0.0005);
    line.renderOrder = 1;
    g.add(line);
  }
  const symMat = new THREE.MeshBasicMaterial({ color: red.clone(), transparent: true, depthWrite: false, visible: false });
  const ss = Math.min(w, h) * 0.52;
  const sym = new THREE.Mesh(new THREE.PlaneGeometry(ss, ss), symMat);
  sym.position.z = 0.001;
  sym.renderOrder = 2;
  g.add(sym);
  const loading = keySymbol(def, symMat, ctx);
  let flashUntil = 0;
  const set = (on) => { symMat.color.copy(on ? redHover : red); tileMat.opacity = on ? 1 : DIM; ctx.invalidate(); };
  const flash = (color, ms) => {
    symMat.color.set(color); tileMat.opacity = 1; flashUntil = performance.now() + ms; ctx.invalidate();
    ctx.loop.animate({ update: () => { if (performance.now() < flashUntil) return true; set(false); return false; } });
  };
  return {
    object3d: g,
    pickables: [tile, sym],
    onHover: (on) => { if (performance.now() >= flashUntil) set(on); },
    onActivate: () => flash(theme.ok, 400),
    onActionResult: (r) => { if (!r.ok) flash(theme.warn, 900); },
    dispose: () => { loading.disposed = true; if (symMat.map) symMat.map.dispose(); tileTex.dispose(); disposeTree(g); },
  };
}

register('key', (def, ctx) => {
  if (def.fit && def.fit.w > 0 && def.fit.h > 0) return screenKey(def, ctx);
  const k = (def.fit && def.fit.key) || { w: 0.12, d: 0.12, h: 0.02 };
  const g = new THREE.Group();
  const hitMat = new THREE.MeshBasicMaterial({ visible: false });
  const hit = new THREE.Mesh(new THREE.BoxGeometry(k.w, k.h + 0.06, k.d), hitMat);
  hit.position.y = -k.h / 2 + 0.03;
  g.add(hit);
  const red = new THREE.Color('#ff1a1a'), redHover = new THREE.Color('#ff6a6a');
  const symMat = new THREE.MeshBasicMaterial({ color: red.clone(), transparent: true, depthWrite: false, visible: false });
  const ss = Math.min(k.w, k.d) * 0.7;
  const sym = new THREE.Mesh(new THREE.PlaneGeometry(ss, ss), symMat);
  sym.rotation.x = -Math.PI / 2;   // lying on the cap, its top pointing away from the seat
  sym.position.y = 0.003;
  sym.renderOrder = 1;
  g.add(sym);
  let disposed = false;
  const symbol = def.props && def.props.symbol;
  const fallback = def.props && def.props.fallbackSymbol;
  if (symbol || fallback) (symbol ? loadTexture(symbol) : Promise.resolve(null)).then((tex) => {
    // the pack has no such icon yet: a symbol the room draws itself, in the same white-line style
    if (!tex && fallback) tex = drawnSymbol(fallback);
    if (!tex) return;
    if (disposed) { tex.dispose(); return; }
    symMat.map = tex; symMat.visible = true; symMat.needsUpdate = true; ctx.invalidate();
  });
  let flashUntil = 0;
  const set = (on) => { symMat.color.copy(on ? redHover : red); ctx.invalidate(); };
  // a press tints the symbol briefly: the ok colour when launched, the warning colour when it failed
  const flash = (color, ms) => {
    symMat.color.set(color); flashUntil = performance.now() + ms; ctx.invalidate();
    ctx.loop.animate({ update: () => { if (performance.now() < flashUntil) return true; set(false); return false; } });
  };
  return {
    object3d: g,
    pickables: [hit, sym],
    onHover: (on) => { if (performance.now() >= flashUntil) set(on); },
    onActivate: () => flash(theme.ok, 400),
    onActionResult: (r) => { if (!r.ok) flash(theme.warn, 900); },
    dispose: () => { disposed = true; if (symMat.map) symMat.map.dispose(); disposeTree(g); },
  };
});