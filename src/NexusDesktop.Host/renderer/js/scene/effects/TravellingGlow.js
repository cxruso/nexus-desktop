import * as THREE from '../../three.js';

// A pulse of light that runs along a model's glowing strips: up its vertical strip (a leg), then along the
// strips at the next level above the leg (the desk's front edge) to the far end, then a pause and again from the
// start. Shapes come from the model itself, so a more detailed desk needs no new settings:
//   - the "leg" is the leftmost glowing part much taller than wide; the pulse climbs it first
//   - the path continues only on horizontal strips at the lowest level above the leg's top; every other glowing
//     part (screen edges, status lights) keeps a steady glow, so the pulse never seems to pass through the desk
// The path parts get their own copy of the glow material (models usually share one neon material).
// Path coordinate s = max(x, legX) + min(0, y - top): on the leg s grows upward, above it s is x.
// The emissive brightness is base + peak * pulse(s - head): a short sharp front and a longer fading tail.

const DEFAULTS = { travel: 2.6, pause: 1.8, base: 1.0, peak: 1.6, front: 0.08, tail: 0.45 };

export class TravellingGlow {
  /** @param {THREE.Object3D} root the model  @param {THREE.Material[]} materials its glowing materials */
  constructor(root, materials, options = {}) {
    this.o = { ...DEFAULTS, ...options };
    root.updateMatrixWorld(true);
    const inv = root.matrixWorld.clone().invert();

    // glowing pieces in model space: each connected piece of every glowing mesh (a model may merge all its strips
    // into one mesh, so meshes alone do not tell the strips apart)
    const parts = [];
    root.traverse((m) => {
      if (!m.isMesh || !materials.includes(m.material)) return;
      for (const piece of connectedPieces(m, inv)) parts.push({ mesh: m, ...piece });
    });
    const tall = (p) => p.size.y > 0.15 && p.size.y > 3 * Math.max(p.size.x, p.size.z);
    const long = (p) => p.size.x > 0.2 && p.size.x > 5 * Math.max(p.size.y, p.size.z);
    const leg = parts.filter(tall).sort((a, b) => a.box.min.x - b.box.min.x)[0];
    let path;
    if (leg) {
      const top = leg.box.max.y;
      const above = parts.filter((p) => long(p) && p.box.min.y > top + 0.05);
      const level = Math.min(...above.map((p) => p.box.min.y));
      path = [leg, ...above.filter((p) => p.box.min.y < level + 0.04)];
    } else {
      path = parts.filter(long);                              // no leg: the strips simply run left to right
    }
    const top = leg ? leg.box.max.y : -1e6;
    const legX = leg ? (leg.box.min.x + leg.box.max.x) / 2 : -1e6;
    const s = (x, y) => Math.max(x, legX) + Math.min(0, y - top);
    let sMin = Infinity, sMax = -Infinity;
    for (const { box: b } of path) for (const x of [b.min.x, b.max.x]) for (const y of [b.min.y, b.max.y]) {
      sMin = Math.min(sMin, s(x, y)); sMax = Math.max(sMax, s(x, y));
    }
    this.sMin = sMin; this.sMax = sMax;
    const f = (v) => `${v.x.toFixed(2)},${v.y.toFixed(2)},${v.z.toFixed(2)}`;
    this.describe = `${parts.length} glowing pieces; path: ${path.map((p) => `[${f(p.box.min)} .. ${f(p.box.max)}]`).join(' > ')}; ${(sMax - sMin).toFixed(2)} m`;

    this.uniforms = {
      uTgInv: { value: inv }, uTgTop: { value: top }, uTgLegX: { value: legX }, uTgHead: { value: sMin - 10 },
      uTgBase: { value: this.o.base }, uTgPeak: { value: this.o.peak },
      uTgFront: { value: this.o.front }, uTgTail: { value: this.o.tail },
    };
    // each glowing mesh splits in two at most: its path pieces (a patched copy of the material) and the rest
    const copies = new Map();
    const copyOf = (mat) => { if (!copies.has(mat)) { const c = mat.clone(); this.patch(c); copies.set(mat, c); } return copies.get(mat); };
    for (const mesh of new Set(path.map((p) => p.mesh))) {
      const mine = parts.filter((p) => p.mesh === mesh);
      const onPath = mine.filter((p) => path.includes(p));
      if (onPath.length === mine.length) { mesh.material = copyOf(mesh.material); continue; }
      const pathMesh = new THREE.Mesh(withTriangles(mesh.geometry, onPath), copyOf(mesh.material));
      pathMesh.name = `${mesh.name}:travelling`;
      pathMesh.position.copy(mesh.position); pathMesh.quaternion.copy(mesh.quaternion); pathMesh.scale.copy(mesh.scale);
      pathMesh.castShadow = mesh.castShadow; pathMesh.receiveShadow = mesh.receiveShadow;
      mesh.geometry = withTriangles(mesh.geometry, mine.filter((p) => !path.includes(p)));
      mesh.parent.add(pathMesh);
    }
    this.materials = [...copies.values()];
  }
  patch(mat) {
    const u = this.uniforms;
    mat.onBeforeCompile = (shader) => {
      Object.assign(shader.uniforms, u);
      shader.vertexShader = 'varying vec3 vTgWorld;\n' + shader.vertexShader.replace(
        '#include <project_vertex>',
        '#include <project_vertex>\n  vTgWorld = (modelMatrix * vec4(transformed, 1.0)).xyz;');
      shader.fragmentShader = `varying vec3 vTgWorld;
        uniform mat4 uTgInv; uniform float uTgTop, uTgLegX, uTgHead, uTgBase, uTgPeak, uTgFront, uTgTail;
        ` + shader.fragmentShader.replace('#include <emissivemap_fragment>', `#include <emissivemap_fragment>
        {
          vec3 mp = (uTgInv * vec4(vTgWorld, 1.0)).xyz;
          float s = max(mp.x, uTgLegX) + min(0.0, mp.y - uTgTop);
          float d = uTgHead - s;                       // > 0: behind the head
          float pulse = d >= 0.0 ? exp(-d / uTgTail) : exp(-(d * d) / (uTgFront * uTgFront));
          totalEmissiveRadiance *= uTgBase + uTgPeak * pulse;
        }`);
    };
    mat.customProgramCacheKey = () => 'travelling-glow';
    mat.needsUpdate = true;
  }

  /** Ambient animation: one run takes 'travel' seconds, then 'pause' seconds of rest at the base glow. */
  ambient(dt, t) {
    const { travel, pause, tail } = this.o;
    const phase = t % (travel + pause);
    const span = this.sMax - this.sMin + 4 * tail;              // run on until the tail has left the far end
    this.uniforms.uTgHead.value = phase < travel ? this.sMin + span * (phase / travel) : this.sMin - 10;
  }
}

/**
 * Splits a mesh into its connected pieces: triangles that share a corner position (welded to 0.1 mm, since exporters
 * duplicate vertices along hard edges) belong to the same piece. Returns each piece's triangles and model-space box.
 */
export function connectedPieces(mesh, inv) {
  const g = mesh.geometry, pos = g.attributes.position;
  const index = g.index ? g.index.array : Uint32Array.from({ length: pos.count }, (_, i) => i);
  // weld: one id per distinct position
  const weld = new Map(), id = new Int32Array(pos.count);
  for (let i = 0; i < pos.count; i++) {
    const k = `${Math.round(pos.getX(i) * 1e4)},${Math.round(pos.getY(i) * 1e4)},${Math.round(pos.getZ(i) * 1e4)}`;
    if (!weld.has(k)) weld.set(k, weld.size);
    id[i] = weld.get(k);
  }
  const parent = Int32Array.from({ length: weld.size }, (_, i) => i);
  const find = (a) => { while (parent[a] !== a) { parent[a] = parent[parent[a]]; a = parent[a]; } return a; };
  for (let t = 0; t < index.length; t += 3) {
    const a = find(id[index[t]]), b = find(id[index[t + 1]]), c = find(id[index[t + 2]]);
    parent[b] = a; parent[find(c)] = a;
  }
  const toModel = inv.clone().multiply(mesh.matrixWorld), v = new THREE.Vector3();
  const pieces = new Map();
  for (let t = 0; t < index.length; t += 3) {
    const r = find(id[index[t]]);
    if (!pieces.has(r)) pieces.set(r, { triangles: [], box: new THREE.Box3() });
    const p = pieces.get(r);
    p.triangles.push(t);
    for (let k = 0; k < 3; k++) p.box.expandByPoint(v.fromBufferAttribute(pos, index[t + k]).applyMatrix4(toModel));
  }
  return [...pieces.values()].map((p) => ({ ...p, size: p.box.getSize(new THREE.Vector3()), index }));
}

/** A geometry sharing the original's vertex data but drawing only the given pieces' triangles. */
function withTriangles(geometry, pieces) {
  const g = new THREE.BufferGeometry();
  for (const [name, attr] of Object.entries(geometry.attributes)) g.setAttribute(name, attr);
  const tris = pieces.flatMap((p) => p.triangles);
  const src = pieces.length ? pieces[0].index : [];
  const idx = new Uint32Array(tris.length * 3);
  tris.forEach((t, i) => { idx[i * 3] = src[t]; idx[i * 3 + 1] = src[t + 1]; idx[i * 3 + 2] = src[t + 2]; });
  g.setIndex(new THREE.BufferAttribute(idx, 1));
  g.computeBoundingBox(); g.computeBoundingSphere();
  return g;
}
