import * as THREE from '../three.js';
import { connectedPieces } from './effects/TravellingGlow.js';

// The places on a section model where live content goes, read from the model's manifest (<section>-manifest.json):
//   screens   "screen" / "screens" / "keypad" / "dial": centre, facing direction (normal) and usable width x height, in model
//             metres. A screen lying flat (the desk's keypad, v6) has its top at the far edge, away from the seat.
//   controls  "controls": the key row on a desk; its node's separate pieces (the keycaps) are found in the model
// Config objects name a surface in props.surface (and props.region / props.key); the SceneManager fits them there.

const UP = new THREE.Vector3(0, 1, 0);
const GAP = 0.004;   // content floats this far in front of the glass, so it never fights the screen for depth

/** @returns {Map<string, object>} surfaces by node name, positions in the section group's coordinates */
export function readSurfaces(manifest, model, group) {
  const out = new Map();
  // dial: the round audio dial's glass (D74), a screen whose usable square is its diameter
  const dial = manifest.dial && { ...manifest.dial, usableWidth: manifest.dial.usableWidth || manifest.dial.usableDiameter, usableHeight: manifest.dial.usableHeight || manifest.dial.usableDiameter };
  const screens = [].concat(manifest.screens || [], manifest.screen ? [manifest.screen] : [], manifest.keypad ? [manifest.keypad] : [], dial ? [dial] : []);
  for (const s of screens) {
    if (!s || !s.node || !vec(s.center) || !vec(s.normal) || !(s.usableWidth > 0) || !(s.usableHeight > 0)) continue;
    const normal = new THREE.Vector3(...s.normal).normalize();
    const right = new THREE.Vector3().crossVectors(UP, normal);
    if (right.lengthSq() < 1e-6) right.set(1, 0, 0);   // a screen lying flat: "right" is the model's +x
    right.normalize();
    const up = new THREE.Vector3().crossVectors(normal, right).normalize();
    out.set(s.node, { kind: 'screen', node: s.node, center: new THREE.Vector3(...s.center), normal, right, up, w: s.usableWidth, h: s.usableHeight });
  }
  const c = manifest.controls;
  if (c && c.node) {
    const mesh = model.getObjectByName(c.node);
    let keys = [], pieces = [];
    if (mesh && mesh.isMesh) {
      group.updateMatrixWorld(true);
      const inv = group.matrixWorld.clone().invert();
      pieces = connectedPieces(mesh, inv);
      // keycaps: the node's separate pieces that are small and roughly square (the tray itself is long and thin);
      // where the node is only the tray, the separate shapes standing on it (keys merged into another mesh)
      const isKey = (b) => { const x = b.max.x - b.min.x, z = b.max.z - b.min.z; return x > 0.02 && x < 0.3 && z > 0.02 && z < 0.3; };
      keys = pieces.map((p) => p.box).filter(isKey);
      if (keys.length < 2) keys = keysOnTray(model, mesh, inv).filter(isKey);
      keys.sort((a, b) => a.min.x - b.min.x);
    }
    const describe = pieces.map((p) => `${p.size.x.toFixed(3)}x${p.size.y.toFixed(3)}x${p.size.z.toFixed(3)}@${p.box.min.x.toFixed(2)},${p.box.min.y.toFixed(3)},${p.box.min.z.toFixed(2)}`).join(' ');
    out.set(c.node, { kind: 'controls', node: c.node, keys, describe: `${mesh ? mesh.type : 'no node'}; ${pieces.length} pieces: ${describe}`, ms: keysOnTray.lastMs });
  }
  return out;
}

/**
 * Where content for a region of a screen goes. region = [left, top, right, bottom] as fractions of the usable area
 * (0,0 = top left). Returns the centre, orientation (+z out of the screen, +y up along it) and size in metres.
 */
export function screenRegion(s, region = [0, 0, 1, 1]) {
  const [l, t, r, b] = region;
  const w = s.w * (r - l), h = s.h * (b - t);
  const u = ((l + r) / 2 - 0.5) * s.w, v = (0.5 - (t + b) / 2) * s.h;
  const position = s.center.clone().addScaledVector(s.right, u).addScaledVector(s.up, v).addScaledVector(s.normal, GAP);
  const quaternion = new THREE.Quaternion().setFromRotationMatrix(new THREE.Matrix4().makeBasis(s.right, s.up, s.normal));
  return { position, quaternion, w, h };
}

function vec(a) { return Array.isArray(a) && a.length === 3 && a.every(Number.isFinite); }


/**
 * Keys standing on the tray, whichever of the model's meshes they were merged into: triangles above the tray's top
 * (up to 10 cm) within its footprint, grouped by shared corners. Each box reaches down to the tray's top.
 */
function keysOnTray(model, tray, inv) {
  const t0 = performance.now();
  const trayBox = new THREE.Box3().setFromObject(tray).applyMatrix4(inv);
  const top = trayBox.max.y, x0 = trayBox.min.x - 0.01, x1 = trayBox.max.x + 0.01, z0 = trayBox.min.z - 0.01, z1 = trayBox.max.z + 0.01;
  const boxes = [];
  model.traverse((mesh) => {
    if (!mesh.isMesh || mesh === tray) return;
    const pos = mesh.geometry.attributes.position, g = mesh.geometry;
    const index = g.index ? g.index.array : Uint32Array.from({ length: pos.count }, (_, i) => i);
    const toModel = inv.clone().multiply(mesh.matrixWorld);
    const p = (i) => new THREE.Vector3().fromBufferAttribute(pos, i).applyMatrix4(toModel);
    const sel = [], cache = new Map(), at = (i) => { let v = cache.get(i); if (!v) cache.set(i, v = p(i)); return v; };
    for (let t = 0; t < index.length; t += 3) {
      const a = at(index[t]), b = at(index[t + 1]), c = at(index[t + 2]);
      const cx = (a.x + b.x + c.x) / 3, cy = (a.y + b.y + c.y) / 3, cz = (a.z + b.z + c.z) / 3;
      if (cx > x0 && cx < x1 && cz > z0 && cz < z1 && cy > top + 0.001 && cy < top + 0.1) sel.push(t);
    }
    if (!sel.length) return;
    const weld = new Map(), wid = (i) => { const v = at(i), k = `${Math.round(v.x * 1e4)},${Math.round(v.y * 1e4)},${Math.round(v.z * 1e4)}`; if (!weld.has(k)) weld.set(k, weld.size); return weld.get(k); };
    const ids = sel.map((t) => [wid(index[t]), wid(index[t + 1]), wid(index[t + 2])]);
    const parent = Int32Array.from({ length: weld.size }, (_, i) => i);
    const find = (x) => { while (parent[x] !== x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; };
    for (const [a, b, c] of ids) { const r = find(a); parent[find(b)] = r; parent[find(c)] = r; }
    const groups = new Map();
    sel.forEach((t, k) => {
      const r = find(ids[k][0]);
      if (!groups.has(r)) groups.set(r, new THREE.Box3());
      for (let j = 0; j < 3; j++) groups.get(r).expandByPoint(at(index[t + j]));
    });
    for (const b of groups.values()) { b.min.y = top; boxes.push(b); }
  });
  keysOnTray.lastMs = performance.now() - t0;
  return boxes;
}