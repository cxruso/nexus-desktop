// Finds pairs of overlapping, (nearly) coplanar triangles in a GLB: the cause of z-fighting inside one model.
import { readFileSync } from 'node:fs';
const buf = readFileSync(process.argv[2]);
const jl = buf.readUInt32LE(12), g = JSON.parse(buf.subarray(20, 20 + jl).toString()), bin = 20 + jl + 8;
const acc = (i) => { const a = g.accessors[i], bv = g.bufferViews[a.bufferView], o = bin + (bv.byteOffset || 0) + (a.byteOffset || 0);
  const n = { SCALAR: 1, VEC2: 2, VEC3: 3, VEC4: 4 }[a.type], C = { 5126: Float32Array, 5125: Uint32Array, 5123: Uint16Array }[a.componentType];
  return new C(buf.buffer.slice(buf.byteOffset + o, buf.byteOffset + o + a.count * n * C.BYTES_PER_ELEMENT)); };
const tris = [];
for (const m of g.meshes) for (const p of m.primitives) {
  const P = acc(p.attributes.POSITION), I = p.indices != null ? acc(p.indices) : null, n = I ? I.length : P.length / 3;
  for (let t = 0; t < n; t += 3) {
    const v = [0, 1, 2].map((k) => { const i = I ? I[t + k] : t + k; return [P[3 * i], P[3 * i + 1], P[3 * i + 2]]; });
    const e1 = v[1].map((x, k) => x - v[0][k]), e2 = v[2].map((x, k) => x - v[0][k]);
    let nn = [e1[1] * e2[2] - e1[2] * e2[1], e1[2] * e2[0] - e1[0] * e2[2], e1[0] * e2[1] - e1[1] * e2[0]];
    const len = Math.hypot(...nn); if (len < 1e-10) continue; nn = nn.map((x) => x / len);
    const c = [0, 1, 2].map((k) => (v[0][k] + v[1][k] + v[2][k]) / 3);
    tris.push({ v, n: nn, d: nn[0] * c[0] + nn[1] * c[1] + nn[2] * c[2], c, area: len / 2,
      min: [0, 1, 2].map((k) => Math.min(...v.map((p) => p[k]))), max: [0, 1, 2].map((k) => Math.max(...v.map((p) => p[k]))) });
  }
}
// bucket by centroid on a 5 cm grid, compare neighbours: same plane within 0.3 mm (either facing), boxes overlapping
const cell = 0.05, grid = new Map(), key = (c) => c.map((x) => Math.floor(x / cell)).join(',');
tris.forEach((t, i) => { const k = key(t.c); if (!grid.has(k)) grid.set(k, []); grid.get(k).push(i); });
const hits = [];
tris.forEach((a, i) => {
  const [cx, cy, cz] = a.c.map((x) => Math.floor(x / cell));
  for (let dx = -1; dx <= 1; dx++) for (let dy = -1; dy <= 1; dy++) for (let dz = -1; dz <= 1; dz++) {
    for (const j of grid.get(`${cx + dx},${cy + dy},${cz + dz}`) || []) {
      if (j <= i) continue;
      const b = tris[j], dot = a.n[0] * b.n[0] + a.n[1] * b.n[1] + a.n[2] * b.n[2];
      if (Math.abs(dot) < 0.999) continue;
      const dist = Math.abs(b.c[0] * a.n[0] + b.c[1] * a.n[1] + b.c[2] * a.n[2] - a.d);
      if (dist > 3e-4) continue;
      const ov = [0, 1, 2].map((k) => Math.min(a.max[k], b.max[k]) - Math.max(a.min[k], b.min[k]));
      if (ov.filter((x) => x > 1e-4).length < 2) continue;   // only touching along an edge
      // shared edge (neighbours in one surface) is not an overlap: require that b's centroid lies inside a
      const inside = (p, t) => { const s = (p1, p2, p3) => (p1[0] - p3[0]) * (p2[2] - p3[2]) - (p2[0] - p3[0]) * (p1[2] - p3[2]);
        const ax = Math.abs(t.n[1]) > 0.7 ? [0, 2] : (Math.abs(t.n[0]) > 0.7 ? [1, 2] : [0, 1]);
        const pr = (q) => [q[ax[0]], 0, q[ax[1]]]; const P0 = pr(p), A = pr(t.v[0]), B = pr(t.v[1]), C = pr(t.v[2]);
        const d1 = s(P0, A, B), d2 = s(P0, B, C), d3 = s(P0, C, A); return !((d1 < 0 || d2 < 0 || d3 < 0) && (d1 > 0 || d2 > 0 || d3 > 0)); };
      if (inside(b.c, a) || inside(a.c, b)) hits.push({ i, j, y: a.c[1], r: Math.hypot(a.c[0], a.c[2]), dist, facing: dot > 0 ? 'same' : 'opposite' });
    }
  }
});
console.log(`${tris.length} triangles; ${hits.length} overlapping coplanar pairs`);
const byBand = new Map();
for (const h of hits) { const k = `y ${(Math.floor(h.y * 10) / 10).toFixed(1)}-${(Math.floor(h.y * 10) / 10 + 0.1).toFixed(1)} m, r ${h.r.toFixed(2)} m, ${h.facing}`; byBand.set(k, (byBand.get(k) || 0) + 1); }
[...byBand].sort((a, b) => b[1] - a[1]).slice(0, 12).forEach(([k, n]) => console.log(`  ${String(n).padStart(5)}  ${k}`));