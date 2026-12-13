// Debris stream (D85/D87; Phase 7: threads, on the spaghettification path of tde-spaghetti.js). The stream is the gas
// the star sheds as it swings through its arc, falling behind it along its path, then curling into the hole.
//
// The stream is drawn as threads: each runs from the star (its front) to the tail, so its points stay in order however
// far it stretches, and it is drawn as one continuous ribbon (the Phase 2 version drew 12000 loose dots on physical
// orbits, which spread apart into a dotted line and wrapped all the way round the hole). The threads fan out a little
// behind the star, so near it they merge into one ribbon and further back they show as fine strands. Brightness
// follows the gas: the shed gas spread over a longer stream dims it. Clumps are fixed to the gas, so they stretch with
// it. Everything is drawn each frame into a small map in the orbital plane; the sky shader samples it where a ray
// crosses that plane.
import * as THREE from '../../../three.js';
import { smoothstep, rng } from './tde-generator.js';
import { shedAt, streamAngle } from './tde-spaghetti.js';

// radial warp: detail near the hole, coarse far out. Phase 7: the stream stays within 65 Rs (2000 seeds), so the map
// covers 72 Rs at 2048 texels: ~16 texels per Rs at 20 Rs, finer than the screen there (~12 px per Rs; was ~6)
export const MAP = { size: 2048, rmax: 72, s: 8 };
const WARP = Math.log(1 + MAP.rmax / MAP.s);

/**
 * The look of the threads:
 *   strands, nodes: thread count and points per thread; width: a thread's half-width (times the star-size base width);
 *   fan: how far the threads fan out behind the star (times the star's radius);
 *   wander, wanderScale: how far each thread wanders across the stream (share of the fan) and how often, so they braid;
 *   filament, filamentScale: how strongly and how often a thread brightens and dims along its length;
 *   clump, clumpScale: knots along the stream; clumpNeck, clumpFall: how much knottier it is next to the star (torn
 *     off in lumps) and as it falls in (breaking up);
 *   gain: brightness; front: how much denser the gas is at the star than at the tail;
 *   absorb: how much light from behind the gas blocks (1 = as the Phase 2 dots; glowing gas blocks little);
 *   infallGlow: how much hotter it glows as it falls in;
 *   neck: share of the stream next to the star where the gas is being pulled off: there the threads spread over
 *     neckWidth of the star's width, so they leave from across its trailing end and draw together into the stream,
 *     and they are white-hot (neckCol) while the star is there, so the white star and the orange stream join;
 *   fray: how unevenly the threads end, at the tail, at the head once the star is gone, and falling in;
 *   hot, warm: the colours at the star and at the tail; edge: the tint of the stream's edges (cooler, redder) against
 *     its middle.
 */
export const TRAIL = { strands: 28, nodes: 360, width: 0.16, fan: 0.45, wander: 0.22, wanderScale: 5, filament: 0.8, filamentScale: 9,
  clump: 0.5, clumpScale: 14, clumpNeck: 0.8, clumpFall: 1.2, gain: 0.06, front: 1.7, absorb: 0.3, infallGlow: 1.5,
  neck: 0.14, neckWidth: 0.8, neckCol: [1.0, 0.86, 0.62], fray: 1,
  hot: [1.0, 0.56, 0.18], warm: [1.0, 0.42, 0.10], edge: [1.0, 0.62, 0.45] };   // linear light: dim orange shows as tan, so saturated

/** Orbital-plane position (Rs) -> map uv. */
function toMap(x, y, out) {
  const rr = Math.max(1e-4, Math.hypot(x, y)), k = Math.log(1 + rr / MAP.s) / WARP / rr;
  out[0] = 0.5 + 0.5 * x * k; out[1] = 0.5 + 0.5 * y * k;
}

/** Smooth 1D value noise, 0..1. */
function noise1(x, h) {
  const i = Math.floor(x), f = x - i, u = f * f * (3 - 2 * f);
  const a = h[((i % 256) + 256) % 256], b = h[(((i + 1) % 256) + 256) % 256];
  return a + (b - a) * u;
}

export class Debris {
  constructor(renderer) {
    this.renderer = renderer;
    this.target = new THREE.WebGLRenderTarget(MAP.size, MAP.size, { type: THREE.HalfFloatType, depthBuffer: false });
    this.target.texture.minFilter = this.target.texture.magFilter = THREE.LinearFilter;
    this.scene = new THREE.Scene();
    this.camera = new THREE.OrthographicCamera(0, 1, 1, 0, -1, 1);
    this.mesh = null; this.params = null;
    this.look = { ...TRAIL };
  }

  /** p must have been through prepare() (p.spag). */
  setEvent(p) {
    this.params = p;
    if (this.mesh) { this.scene.remove(this.mesh); this.mesh.geometry.dispose(); this.mesh.material.dispose(); }
    const K = this.look.strands, M = this.look.nodes, n = K * M;
    // each thread: where it sits across the stream, its brightness (most faint, a few bright filaments, brighter in the
    // middle of the stream) and the phases of its wandering, filaments and knots
    const r = rng((p.seed ^ 0x2c1b3c6d) >>> 0);
    this.strand = [];
    for (let s = 0; s < K; s++) {
      const u = K > 1 ? s / (K - 1) * 2 - 1 : 0;   // spread evenly, a little jitter: no two threads on top of each other
      const off = u + (r() - 0.5) / K;
      this.strand.push({ off, gain: (0.3 + 1.4 * r() ** 3) * Math.exp(-1.2 * off * off), phase: r() * 200, phaseW: r() * 200, phaseF: r() * 200,
        // where it ends (frayed ends): at the tail, at the head once the star is gone, falling in
        tail: 1 - (0.08 + 0.22 * r()), head: 0.02 + 0.1 * r(), fall: 0.88 + 0.12 * r() });
    }
    this.hash = new Float32Array(256).map(() => r());
    this.q = new Float32Array(n * 2);          // orbital-plane positions
    this.a = new Float32Array(n);              // visibility
    this.heat = new Float32Array(n);           // extra glow as it falls in
    // two vertices per point (the ribbon's two edges): map uv + side (-1/+1); colour rgb + density
    this.pos = new Float32Array(n * 2 * 3);
    this.col = new Float32Array(n * 2 * 4);
    const idx = [];
    for (let s = 0; s < K; s++) for (let j = 0; j < M - 1; j++) {
      const a = (s * M + j) * 2, b = a + 2;
      idx.push(a, a + 1, b, a + 1, b + 1, b);
    }
    const geo = new THREE.BufferGeometry();
    geo.setAttribute('position', new THREE.BufferAttribute(this.pos, 3));
    geo.setAttribute('color', new THREE.BufferAttribute(this.col, 4));
    geo.setIndex(idx);
    const mat = new THREE.ShaderMaterial({
      transparent: true, depthTest: false, depthWrite: false, side: THREE.DoubleSide,
      blending: THREE.CustomBlending, blendSrc: THREE.OneFactor, blendDst: THREE.OneFactor,
      vertexShader: /* glsl */`
        attribute vec4 color; varying vec4 vC; varying float vS;
        void main() { vC = color; vS = position.z; gl_Position = projectionMatrix * modelViewMatrix * vec4(position.xy, 0.0, 1.0); }`,
      fragmentShader: /* glsl */`
        varying vec4 vC; varying float vS;
        void main() { gl_FragColor = vC * exp(-3.0 * vS * vS); }`,   // a soft profile across the thread
    });
    this.mesh = new THREE.Mesh(geo, mat);
    this.mesh.frustumCulled = false;
    this.scene.add(this.mesh);
  }

  /** Kept for the callers (the old orbit solver warm-started; this one has no state between frames). */
  reset() {}

  /** Updates the threads for event time tau and redraws the map. Returns how many points are shown. */
  update(tau) {
    const p = this.params, c = p && p.spag;
    if (!c) return null;
    const L = this.look, K = L.strands, M = L.nodes, R = p.star.drawnRadius, q = this.q, A = this.a, H = this.heat;
    let shown = 0;
    // the star's width (its minor radius) as it sheds, for the neck
    const starW = R * Math.cbrt(Math.max(0.08, 1 - shedAt(c, p, tau))) * 0.6, fr = L.fray;
    // ---- positions: along the path, the threads fanning out behind the star
    for (let s = 0; s < K; s++) {
      const st = this.strand[s];
      for (let j = 0; j < M; j++) {
        const i = s * M + j, m = j / (M - 1);
        const sa = streamAngle(c, p, tau, m);
        if (!sa) { A[i] = 0; H[i] = 0; const r0 = c.pathR(c.phiA); q[i * 2] = r0 * Math.cos(c.phiA); q[i * 2 + 1] = r0 * Math.sin(c.phiA); continue; }
        const [phi, fall] = sa;
        // across the stream: a little at the star, more behind it, drawn in as it falls
        const off = st.off + L.wander * 2 * (noise1(m * L.wanderScale + st.phaseW, this.hash) - 0.5);
        const neckK = 1 - smoothstep(0, L.neck, m);   // 1 at the star .. 0 where the neck has drawn together
        const spread = R * L.fan * (0.15 + 0.85 * Math.sqrt(m)) + starW * L.neckWidth * neckK * neckK;
        // drawn together as it falls, then splaying out over the disc as it lands
        const rr = c.pathR(phi) + off * spread * (1 - 0.5 * smoothstep(0, 0.5, fall)) * (1 + 3 * smoothstep(0.7, 1, fall) ** 2);
        q[i * 2] = rr * Math.cos(phi); q[i * 2 + 1] = rr * Math.sin(phi);
        // sucked in: gone into the inner disc before it bunches up there, each thread at its own point
        const fEnd = 0.94 + (st.fall - 0.94) * fr;
        let a = 1 - smoothstep(fEnd - 0.2, fEnd, fall);
        const tEnd = 1 + (st.tail - 1) * fr, hEnd = 0.06 * (1 - fr) + st.head * fr;
        a *= smoothstep(tEnd, tEnd - 0.2, m);                                    // the tail frays out
        a *= 1 - smoothstep(0, 2, tau - c.tGone) * (1 - smoothstep(0, hEnd, m));    // and its head, once the star is gone
        A[i] = a; H[i] = 1 + L.infallGlow * smoothstep(0.1, 0.6, fall);
        if (a > 0.001) shown++;
      }
    }
    // ---- ribbons: per point, the two edges and the brightness
    const age = Math.max(0, tau - c.ta);
    const sz = Math.min(0.3, Math.max(0.15, 0.5 * R)) + 0.002 * age;   // ~0.15-0.3 Rs, spreading slowly
    const w = sz * L.width;                                            // the thread's half-width (Rs)
    const shed = shedAt(c, p, tau);
    // the same total light as the Phase 2 dots (12000 dots of 0.07 * 6000 / 12000, each ~4.34 sz^2 in area),
    // shared out over the stream by the share of the shed gas each point stands for
    const lightPerMass = L.gain * 0.07 * 0.8 * 6000 * 4.34 * sz * sz / K;
    const densPerMass = L.absorb * 0.025 * 6000 * 4.34 * sz * sz / K;
    // denser at the star, falling linearly to the tail (front times as dense), the mean over the stream 1
    const dm = shed / (M - 1), wf = (f) => (L.front + (1 - L.front) * f) / ((L.front + 1) / 2);
    const minHalf = 1.3 / MAP.size, cc = [0, 0], e1 = [0, 0], e2 = [0, 0], cl = [0, 0, 0];
    const neckOn = 1 - smoothstep(0, 3, tau - c.tGone);   // the neck cools within seconds of the star being gone
    const neckLump = L.clumpNeck * neckOn;
    for (let s = 0; s < K; s++) {
      const st = this.strand[s];
      for (let j = 0; j < M; j++) {
        const i = s * M + j, v = i * 2, o3 = v * 3, o4 = v * 4, a = A[i];   // a hidden point keeps its place (dark)
        const jp = Math.max(0, j - 1), jn = Math.min(M - 1, j + 1), ip = s * M + jp, inx = s * M + jn;
        let tx = q[inx * 2] - q[ip * 2], ty = q[inx * 2 + 1] - q[ip * 2 + 1];
        const span = Math.hypot(tx, ty) || 1e-6;
        tx /= span; ty /= span;
        const len = Math.max(1e-4, span / Math.max(1, jn - jp));   // length of thread this point stands for (Rs)
        const qx = q[v], qy = q[v + 1];
        toMap(qx, qy, cc);
        toMap(qx - ty * w, qy + tx * w, e1);
        toMap(qx + ty * w, qy - tx * w, e2);
        // never thinner than about a texel: widen it in the map and dim it by as much (no shimmer, same light)
        const half = Math.hypot(e1[0] - e2[0], e1[1] - e2[1]) / 2;
        let k = 1;
        if (half < minHalf) {
          k = minHalf / Math.max(half, 1e-7);
          e1[0] = cc[0] + (e1[0] - cc[0]) * k; e1[1] = cc[1] + (e1[1] - cc[1]) * k;
          e2[0] = cc[0] + (e2[0] - cc[0]) * k; e2[1] = cc[1] + (e2[1] - cc[1]) * k;
        }
        this.pos[o3] = e1[0]; this.pos[o3 + 1] = e1[1]; this.pos[o3 + 2] = -1;
        this.pos[o3 + 3] = e2[0]; this.pos[o3 + 4] = e2[1]; this.pos[o3 + 5] = 1;
        // brightness: the light of the gas this point stands for, over the area it now covers (length x width)
        const m = j / (M - 1), fall = Math.max(0, H[i] - 1) / Math.max(1e-6, L.infallGlow);   // (H: 1 + infallGlow * fall)
        const knot = L.clump * (1 + neckLump * (1 - smoothstep(0, 2 * L.neck, m)) + L.clumpFall * fall);
        const clump = Math.max(0.05, 1 + knot * 2 * (noise1(m * L.clumpScale * 4 + st.phase, this.hash) - 0.5))
          * (1 - L.filament + L.filament * 2.2 * noise1(m * L.filamentScale + st.phaseF, this.hash) ** 2);
        const per = a <= 0.001 ? 0 : a * dm * clump * wf(m) / (len * 2 * w * 1.009 * k);
        const lum = lightPerMass * st.gain * H[i] * per, d = densPerMass * per;
        const nk = neckOn * (1 - smoothstep(0, L.neck, m));
        const ed = Math.min(1, st.off * st.off);   // across the stream: hotter in the middle, cooler and redder at the edges
        for (let ch = 0; ch < 3; ch++) {
          const base = (L.hot[ch] + (L.warm[ch] - L.hot[ch]) * m) * (1 + (L.edge[ch] - 1) * ed);
          cl[ch] = base + (L.neckCol[ch] - base) * nk;
        }
        for (let e = 0; e < 2; e++) {
          const b = o4 + e * 4;
          for (let ch = 0; ch < 3; ch++) this.col[b + ch] = cl[ch] * lum * (1 + 0.5 * nk);
          this.col[b + 3] = d;
        }
      }
    }
    const g = this.mesh.geometry;
    g.attributes.position.needsUpdate = true;
    g.attributes.color.needsUpdate = true;
    const prev = this.renderer.getRenderTarget(), prevClear = this.renderer.getClearAlpha();
    this.renderer.setRenderTarget(this.target);
    this.renderer.setClearColor(0x000000, 0);
    this.renderer.clear();
    this.renderer.render(this.scene, this.camera);
    this.renderer.setRenderTarget(prev);
    this.renderer.setClearColor(0x000000, prevClear);
    return { shown, bound: 0 };
  }

  dispose() {
    this.target.dispose();
    if (this.mesh) { this.mesh.geometry.dispose(); this.mesh.material.dispose(); }
  }
}

export const MAP_WARP = WARP;
