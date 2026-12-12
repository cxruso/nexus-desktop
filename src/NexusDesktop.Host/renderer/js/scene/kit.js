import * as THREE from '../three.js';
import * as bridge from '../bridge.js';

// Shared building blocks for object types: theme colours, materials and canvas-drawn text panels.
// Phase 4 replaces the look; object modules should only use what is exported here.

export const theme = {
  background: 0x05080c,
  surface: 0x1a2430,
  surfaceDark: 0x0e151d,
  accent: 0x4fd1ff,
  accentSoft: 0x2a6a88,
  text: '#d8f3ff',
  textDim: '#7fb7cf',
  ok: '#7dffb0',
  warn: '#ffcf6b',
  font: '"Segoe UI", "Segoe UI Variable", sans-serif',
};

const shared = new Map();
/** Materials shared by all objects of a kind (cheaper, and disposed once with the scene). */
export function material(name) {
  if (shared.has(name)) return shared.get(name);
  let m;
  switch (name) {
    case 'surface': m = new THREE.MeshStandardMaterial({ color: theme.surface, metalness: 0.6, roughness: 0.45 }); break;
    case 'surfaceDark': m = new THREE.MeshStandardMaterial({ color: theme.surfaceDark, metalness: 0.5, roughness: 0.6 }); break;
    case 'accent': m = new THREE.MeshBasicMaterial({ color: theme.accent }); break;
    case 'accentSoft': m = new THREE.MeshBasicMaterial({ color: theme.accentSoft, transparent: true, opacity: 0.6 }); break;
    default: throw new Error(`unknown material ${name}`);
  }
  shared.set(name, m);
  return m;
}

export function disposeShared() {
  for (const m of shared.values()) m.dispose();
  shared.clear();
}

/**
 * A flat panel whose face is drawn with the 2D canvas API (labels, readouts, graphs).
 * draw(ctx, w, h) is called on creation and on every redraw(); sizes are in metres.
 */
export class CanvasPanel {
  constructor(widthM, heightM, draw, { pxPerM = 256, transparent = true, opacity = 1 } = {}) {
    this.canvas = document.createElement('canvas');
    const k = Math.min(1, 2048 / (Math.max(widthM, heightM) * pxPerM));   // no side over 2048 px
    this.canvas.width = Math.max(16, Math.round(widthM * pxPerM * k));
    this.canvas.height = Math.max(16, Math.round(heightM * pxPerM * k));
    this.ctx = this.canvas.getContext('2d');
    this.draw = draw;
    this.texture = new THREE.CanvasTexture(this.canvas);
    this.texture.colorSpace = THREE.SRGBColorSpace;
    this.texture.anisotropy = 4;
    this.mesh = new THREE.Mesh(
      new THREE.PlaneGeometry(widthM, heightM),
      new THREE.MeshBasicMaterial({ map: this.texture, transparent, opacity, depthWrite: !transparent, toneMapped: false }));
    this.redraw();
  }

  redraw() {
    const { ctx, canvas } = this;
    ctx.clearRect(0, 0, canvas.width, canvas.height);
    this.draw(ctx, canvas.width, canvas.height);
    this.texture.needsUpdate = true;
  }

  dispose() {
    this.texture.dispose();
    this.mesh.geometry.dispose();
    this.mesh.material.dispose();
  }
}

/** Draws centred text that shrinks to fit the width. */
export function fitText(ctx, text, x, y, maxWidth, sizePx, color, weight = 600) {
  let size = sizePx;
  ctx.font = `${weight} ${size}px ${theme.font}`;
  while (size > 8 && ctx.measureText(text).width > maxWidth) { size -= 2; ctx.font = `${weight} ${size}px ${theme.font}`; }
  ctx.fillStyle = color;
  ctx.textAlign = 'center';
  ctx.textBaseline = 'middle';
  ctx.fillText(text, x, y);
}

/** Rounded rectangle outline/fill helper for canvas panels. */
export function roundRect(ctx, x, y, w, h, r, fill, stroke, lineWidth = 3) {
  ctx.beginPath();
  ctx.roundRect(x, y, w, h, r);
  if (fill) { ctx.fillStyle = fill; ctx.fill(); }
  if (stroke) { ctx.strokeStyle = stroke; ctx.lineWidth = lineWidth; ctx.stroke(); }
}

/** Frees geometries and per-object materials/textures under a node (shared materials are kept). */
export function disposeTree(node) {
  node.traverse((o) => {
    if (o.geometry) o.geometry.dispose();
    const mats = Array.isArray(o.material) ? o.material : o.material ? [o.material] : [];
    for (const m of mats) {
      if ([...shared.values()].includes(m)) continue;
      for (const v of Object.values(m)) if (v && v.isTexture) v.dispose();   // map, roughnessMap, normalMap, ...
      m.dispose();
    }
  });
}

/**
 * Pixel density for a canvas panel: objects fitted onto a model's screen (def.fit) are read up close and need far
 * more than the floating placeholders' 256 px per metre.
 */
export const FITTED_PX_PER_M = 900;

/** The panel size: the fitted screen area if there is one, else the type's own default. */
export function panelSize(def, w, h) {
  return def.fit && def.fit.w > 0 && def.fit.h > 0 ? [def.fit.w, def.fit.h, FITTED_PX_PER_M] : [w, h, 256];
}

/** An app's icon as the host extracted it (https://icons.nexusdesktop/<action id>.png), or null if there is none. */
export async function loadIcon(actionId) {
  if (!actionId) return null;
  try {
    const r = await fetch(`https://icons.nexusdesktop/${encodeURIComponent(actionId)}.png`, { cache: 'no-store' });
    if (!r.ok) { if (r.status !== 404) bridge.log('warn', `icon for '${actionId}': HTTP ${r.status}`); return null; }
    return await createImageBitmap(await r.blob());
  } catch (e) { bridge.log('debug', `icon for '${actionId}' not loaded (${e && e.message}): the tile shows its label`); return null; }
}
