// A link folder in one of the archive cabinet's drawers (Phase 6, D53).
//
// The object is fitted onto a drawer front of the model (props.node; def.fit.drawer gives its size). Clicking the
// drawer opens a semi-transparent hologram list over the cabinet: one row per link, the first beside a small x that
// closes it (no title: the user's choice) (props.links: action ids; the row shows the action's label). Clicking a row runs that action. The list
// closes with its x or when the view moves to another station; opening another drawer's list closes this one.
// No drawer animation (the user's choice).

import * as THREE from '../../three.js';
import { register } from '../ObjectRegistry.js';
import { CanvasPanel, theme, disposeTree } from '../kit.js';

const NEON = '#1E9BFF';
const PX = 900;                       // canvas px per metre
const ROW = 0.055, EDGE = 0.012, XW = 0.06;   // row height, top/bottom margin, width of the x's column
const FLOOR_GAP = 0.15, TOP = 2.15;   // keep the list between these heights (section space, metres)

register('drawer', (def, ctx) => {
  const g = new THREE.Group();
  const box = def.fit && def.fit.drawer;
  // not fitted yet (the model is still loading, or the drawer was not found): nothing to show or click
  if (!box) return { object3d: g, pickables: [], dispose: () => disposeTree(g) };

  const links = ((def.props && def.props.links) || [])
    .map((id) => ctx.action && ctx.action(id)).filter(Boolean);

  // the drawer front: an invisible click area and a thin neon frame shown on hover
  const hit = new THREE.Mesh(new THREE.PlaneGeometry(box.w, box.h), new THREE.MeshBasicMaterial({ visible: false }));
  hit.position.z = 0.004;
  g.add(hit);
  const frame = new THREE.LineSegments(
    new THREE.EdgesGeometry(new THREE.PlaneGeometry(box.w + 0.008, box.h + 0.008)),
    new THREE.LineBasicMaterial({ color: NEON, transparent: true, opacity: 0.85, toneMapped: false }));
  frame.position.z = 0.006;
  frame.visible = false;
  g.add(frame);

  // the hologram list
  const W = Math.max(0.42, box.w * 0.9);
  const H = EDGE * 2 + Math.max(1, links.length) * ROW;
  let open = false, hoverRow = -1, hoverClose = false, flashRow = -1, flashColor = null;
  const panel = new CanvasPanel(W, H, (c, w, h) => {
    const k = w / W;   // px per metre in this canvas
    c.save();
    // tinted glass, mostly see-through (the user's choice): a faint dark base, a light neon-blue wash, a neon edge
    c.beginPath(); c.roundRect(2, 2, w - 4, h - 4, 14);
    c.fillStyle = 'rgba(4, 14, 26, 0.30)'; c.fill();
    const tint = c.createLinearGradient(0, 0, 0, h);
    tint.addColorStop(0, 'rgba(30, 155, 255, 0.20)');
    tint.addColorStop(1, 'rgba(30, 155, 255, 0.09)');
    c.fillStyle = tint; c.fill();
    c.lineWidth = 2; c.strokeStyle = NEON; c.stroke();
    // the x sits at the right end of the first row; every row leaves that column free so the names line up
    const row = ROW * k, top = EDGE * k, xw = XW * k, pad = 0.022 * k;
    c.textBaseline = 'middle'; c.textAlign = 'left';
    const xs = row * 0.36, cx = w - xw / 2 - 2, cy = top + row / 2;
    if (hoverClose) { c.fillStyle = 'rgba(30, 155, 255, 0.25)'; c.beginPath(); c.roundRect(cx - row * 0.36, cy - row * 0.36, row * 0.72, row * 0.72, 8); c.fill(); }
    c.strokeStyle = hoverClose ? NEON : 'rgba(255, 255, 255, 0.85)'; c.lineWidth = 3; c.lineCap = 'round';
    c.beginPath(); c.moveTo(cx - xs / 2, cy - xs / 2); c.lineTo(cx + xs / 2, cy + xs / 2);
    c.moveTo(cx + xs / 2, cy - xs / 2); c.lineTo(cx - xs / 2, cy + xs / 2); c.stroke();
    // the links
    const textW = w - pad - xw;
    c.font = `500 ${Math.round(row * 0.45)}px ${theme.font}`;
    if (!links.length) {
      c.fillStyle = 'rgba(255, 255, 255, 0.55)';
      c.fillText(ellipsize(c, 'No links yet. Add them in Settings.', textW), pad, cy);
    }
    links.forEach((a, i) => {
      const y = top + i * row;
      const bg = i === flashRow ? flashColor : i === hoverRow ? 'rgba(30, 155, 255, 0.22)' : null;
      if (bg) { c.fillStyle = bg; c.beginPath(); c.roundRect(pad * 0.5, y + 3, textW + pad * 0.5, row - 6, 8); c.fill(); }
      c.fillStyle = i === hoverRow ? '#ffffff' : 'rgba(255, 255, 255, 0.88)';
      c.fillText(ellipsize(c, a.label || a.id, textW - pad * 0.5), pad, y + row / 2);
    });
    c.restore();
  }, { pxPerM: PX });
  const mesh = panel.mesh;
  mesh.material.depthWrite = false;
  mesh.renderOrder = 2;
  // over the drawer, a little in front of the cabinet, kept off the floor and under the top
  let dy = 0;
  if (box.y - H / 2 < FLOOR_GAP) dy = FLOOR_GAP - (box.y - H / 2);
  if (box.y + dy + H / 2 > TOP) dy = TOP - H / 2 - box.y;
  mesh.position.set(0, dy, 0.03);
  // closed: on layer 31, neither drawn (the camera sees layer 0) nor clicked (nor is the raycaster's layer)
  mesh.layers.set(31);
  g.add(mesh);

  const show = (on) => {
    if (open === on) return;
    open = on;
    hoverRow = -1; hoverClose = false;
    mesh.layers.set(on ? 0 : 31);
    if (on && ctx.onPopupOpen) ctx.onPopupOpen(self);
    panel.redraw(); ctx.invalidate();
  };

  // where on the list a hit lands: 'close', a row index, or null
  const spot = (h) => {
    if (h.object !== mesh || !h.uv) return null;
    const x = h.uv.x * W, y = (1 - h.uv.y) * H;
    if (x > W - XW) return y < EDGE + ROW ? 'close' : null;
    const r = Math.floor((y - EDGE) / ROW);
    return r >= 0 && r < links.length ? r : null;
  };

  let lastRow = -1;
  const self = {
    object3d: g,
    pickables: [hit, mesh],
    onHover: (on) => {
      frame.visible = on;
      if (!on && (hoverRow !== -1 || hoverClose)) { hoverRow = -1; hoverClose = false; panel.redraw(); }
      ctx.invalidate();
    },
    onHoverAt: (h) => {
      const s = open ? spot(h) : null;
      const r = typeof s === 'number' ? s : -1, cl = s === 'close';
      if (r !== hoverRow || cl !== hoverClose) { hoverRow = r; hoverClose = cl; panel.redraw(); ctx.invalidate(); }
    },
    /** Returns the action id to run, if the click was on a link. */
    onActivateAt: (h) => {
      if (h.object === hit) { show(true); return null; }
      const s = spot(h);
      if (s === 'close') { show(false); return null; }
      if (typeof s !== 'number') return null;
      lastRow = s;
      flash(s, 'rgba(110, 220, 160, 0.35)', 400);
      return links[s].id;
    },
    onActionResult: (r) => { if (!r.ok && lastRow >= 0) flash(lastRow, 'rgba(255, 120, 80, 0.4)', 900); },
    closePopup: () => show(false),
    dispose: () => { panel.dispose(); disposeTree(g); },
  };

  let flashUntil = 0;
  function flash(row, color, ms) {
    flashRow = row; flashColor = color; flashUntil = performance.now() + ms;
    panel.redraw(); ctx.invalidate();
    ctx.loop.animate({ update: () => {
      if (performance.now() < flashUntil) return true;
      flashRow = -1; panel.redraw(); ctx.invalidate(); return false;
    } });
  }

  return self;
});

function ellipsize(c, text, max) {
  if (c.measureText(text).width <= max) return text;
  let t = text;
  while (t.length > 1 && c.measureText(t + '…').width > max) t = t.slice(0, -1);
  return t + '…';
}
