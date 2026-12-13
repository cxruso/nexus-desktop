// Debris stream (D85/D87, from the Phase 2 prototype). Each tracer particle keeps the orbit it had when the star was torn apart at periapsis
// ("frozen-in" energies): the inner side bound (ellipses), the outer side unbound (hyperbolas). Positions come
// from Kepler's problem in universal variables, so one solver covers both. The particles are splatted each frame
// into a small map in the orbital plane; the sky shader samples it where a ray crosses that plane.
import * as THREE from '../../../three.js';
import { MU, smoothstep } from './tde-generator.js';

export const MAP = { size: 1024, rmax: 160, s: 12 };   // radial warp: detail near the hole, coarse far out
const WARP = Math.log(1 + MAP.rmax / MAP.s);

function stumpff(z) {
  if (Math.abs(z) < 0.1) return [0.5 - z / 24 + z * z / 720, 1 / 6 - z / 120 + z * z / 5040];
  if (z > 0) { const s = Math.sqrt(z); return [(1 - Math.cos(s)) / z, (s - Math.sin(s)) / (s * s * s)]; }
  const s = Math.sqrt(-z); return [(Math.cosh(s) - 1) / -z, (Math.sinh(s) - s) / (s * s * s)];
}

/** Position after dt from (r0, v0) (2D, orbital plane). chi: warm start; returns [x, y, chi]. */
export function kepler(r0x, r0y, v0x, v0y, dt, chi) {
  const r0 = Math.hypot(r0x, r0y), sq = Math.sqrt(MU);
  const vr0 = (r0x * v0x + r0y * v0y) / r0, alpha = 2 / r0 - (v0x * v0x + v0y * v0y) / MU;
  let x = chi ?? sq * dt / r0;
  for (let i = 0; i < 40; i++) {
    const z = alpha * x * x, [C, S] = stumpff(z);
    const F = r0 * vr0 / sq * x * x * C + (1 - alpha * r0) * x * x * x * S + r0 * x - sq * dt;
    const dF = r0 * vr0 / sq * x * (1 - alpha * x * x * S) + (1 - alpha * r0) * x * x * C + r0;
    const step = F / dF;
    x -= step;
    if (Math.abs(step) < 1e-7 * Math.max(1, Math.abs(x))) break;
  }
  const z = alpha * x * x, [C, S] = stumpff(z);
  const f = 1 - x * x / r0 * C, g = dt - x * x * x / sq * S;
  return [f * r0x + g * v0x, f * r0y + g * v0y, x];
}

export class Debris {
  constructor(renderer) {
    this.renderer = renderer;
    this.target = new THREE.WebGLRenderTarget(MAP.size, MAP.size, { type: THREE.HalfFloatType, depthBuffer: false });
    this.target.texture.minFilter = this.target.texture.magFilter = THREE.LinearFilter;
    this.scene = new THREE.Scene();
    this.camera = new THREE.OrthographicCamera(0, 1, 1, 0, -1, 1);
    this.geo = null; this.points = null; this.params = null;
  }

  setEvent(p) {
    this.params = p;
    if (this.points) { this.scene.remove(this.points); this.geo.dispose(); this.points.material.dispose(); }
    const n = p.N;
    this.chi = new Float64Array(n).fill(NaN);
    this.pos = new Float32Array(n * 3);      // map uv + point size
    this.col = new Float32Array(n * 4);      // emission rgb, density
    this.geo = new THREE.BufferGeometry();
    this.geo.setAttribute('position', new THREE.BufferAttribute(this.pos, 3));
    this.geo.setAttribute('color', new THREE.BufferAttribute(this.col, 4));
    const mat = new THREE.ShaderMaterial({
      transparent: true, depthTest: false, depthWrite: false,
      blending: THREE.CustomBlending, blendSrc: THREE.OneFactor, blendDst: THREE.OneFactor,
      vertexShader: /* glsl */`
        attribute vec4 color; varying vec4 vC;
        void main() { vC = color; gl_PointSize = position.z; gl_Position = projectionMatrix * modelViewMatrix * vec4(position.xy, 0.0, 1.0); }`,
      fragmentShader: /* glsl */`
        varying vec4 vC;
        void main() { vec2 d = gl_PointCoord - 0.5; float g = exp(-dot(d, d) * 14.0); gl_FragColor = vC * g; }`,
    });
    this.points = new THREE.Points(this.geo, mat);
    this.points.frustumCulled = false;
    this.scene.add(this.points);
  }

  /** Forgets the solver's warm start (after a jump in event time). */
  reset() { if (this.chi) this.chi.fill(NaN); }

  /** Updates the particles for event time tau and redraws the map. Returns how many are shown and still bound. */
  update(tau) {
    const p = this.params;
    if (!p) return null;
    const t = (tau - p.tauP) / p.k;        // physical time since periapsis
    const parts = p.particles, n = p.N, rp = p.rp, vp = Math.sqrt(2 * MU / rp);
    let shown = 0, bound = 0;
    const px = MAP.size / 2;
    for (let i = 0; i < n; i++) {
      const o = i * 8, x = parts[o], eps = parts[o + 1];
      let size = 0, a = 0;
      if (t > 0) {
        // start: across the star along the radius (frozen-in), with the speed its energy needs
        const r0 = rp + x * p.star.drawnRadius * 1.6;
        const v0 = Math.sqrt(Math.max(1e-6, 2 * (eps + MU / r0)));
        const off = parts[o + 2], vperp = parts[o + 3];
        const [qx, qy, chi] = kepler(r0, off, vperp, v0, t, Number.isNaN(this.chi[i]) ? undefined : this.chi[i]);
        this.chi[i] = chi;
        const rr = Math.hypot(qx, qy);
        // the warp: radius -> map radius
        const k = MAP.rmax * Math.log(1 + rr / MAP.s) / WARP / rr;
        this.pos[i * 3] = 0.5 + 0.5 * qx * k / MAP.rmax;
        this.pos[i * 3 + 1] = 0.5 + 0.5 * qy * k / MAP.rmax;
        // particle size: about 0.7 Rs (growing slowly as the stream spreads), in map texels at this radius
        const sz = Math.min(0.3, Math.max(0.15, 0.5 * p.star.drawnRadius)) + 0.00025 * t;
        size = Math.min(64, 2 * sz * px / (WARP * (MAP.s + rr)) * 2.2);
        // fade in as it leaves the star; bound debris fades after its first return (it joins the disc)
        a = smoothstep(0, 6 / p.k, t);
        if (eps < 0) {
          const am = -MU / (2 * eps), P = 2 * Math.PI * Math.sqrt(am * am * am / MU);
          a *= 1 - smoothstep(0.93 * P, 1.02 * P, t);
          if (t < P) bound++;
        }
        if (rr < 2.2) a = 0;
        a *= 1 - smoothstep(110, 155, rr);   // the far tail thins out before the map's edge
        if (a > 0.001) shown++;
      }
      this.pos[i * 3 + 2] = size;
      // colour: hot near the hole, cooling as it spreads; the bound side slightly hotter (it will shock on return)
      const heat = 1 - smoothstep(0, 600, t) * 0.6;
      const c0 = eps < 0 ? [1.0, 0.82, 0.62] : [1.0, 0.62, 0.42];
      // a partial disruption puts all the particles into the little that was stripped: weigh them by that mass
      const massK = p.partial ? Math.max(0.12, p.stripped) : 1;
      const lum = 0.07 * a * heat * massK * (0.6 + 0.4 * parts[o + 4]) * 6000 / n;
      const o4 = i * 4;
      this.col[o4] = c0[0] * lum; this.col[o4 + 1] = c0[1] * lum; this.col[o4 + 2] = c0[2] * lum; this.col[o4 + 3] = a * massK * 0.025 * 6000 / n;
    }
    this.geo.attributes.position.needsUpdate = true;
    this.geo.attributes.color.needsUpdate = true;
    const prev = this.renderer.getRenderTarget(), prevClear = this.renderer.getClearAlpha();
    this.renderer.setRenderTarget(this.target);
    this.renderer.setClearColor(0x000000, 0);
    this.renderer.clear();
    this.renderer.render(this.scene, this.camera);
    this.renderer.setRenderTarget(prev);
    this.renderer.setClearColor(0x000000, prevClear);
    return { shown, bound };
  }

  dispose() {
    this.target.dispose();
    if (this.geo) { this.geo.dispose(); this.points.material.dispose(); }
  }
}

export const MAP_WARP = WARP;
