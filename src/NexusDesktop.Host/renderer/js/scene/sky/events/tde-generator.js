// Tidal disruption encounter generator (D85; from the Phase 2 prototype). Seed -> one coherent set of parameters.
// Pure JavaScript, no three.js: the same seed and view always give the same event, and node can test it
// (app/tests/renderer). GENERATOR_VERSION must change whenever a seed would come out differently, and the host's
// SkyEventEngine.GeneratorVersion with it.
// Units: Schwarzschild radius Rs = 1, c = 1, so GM = 0.5. Physical time t in Rs/c; event time tau in seconds.
// (tde-spaghetti.js imports this module too: neither uses the other's exports while loading, so the cycle is safe.)
import { SPAG } from './tde-spaghetti.js';

export const MU = 0.5;
const RSUN_CM = 6.957e10, RS_PER_MSUN_CM = 2.953e5;

export function rng(seed) {
  let a = seed >>> 0;
  return () => { a = (a + 0x6D2B79F5) >>> 0; let t = a; t = Math.imul(t ^ (t >>> 15), t | 1); t ^= t + Math.imul(t ^ (t >>> 7), t | 61); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
}
const lerp = (a, b, k) => a + (b - a) * k;
const clamp = (x, a, b) => Math.min(b, Math.max(a, x));
export const smoothstep = (a, b, x) => { const k = clamp((x - a) / (b - a), 0, 1); return k * k * (3 - 2 * k); };

// ---- small vector helpers (arrays [x,y,z])
export const v3 = {
  add: (a, b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]],
  sub: (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]],
  mul: (a, k) => [a[0] * k, a[1] * k, a[2] * k],
  dot: (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2],
  cross: (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]],
  len: (a) => Math.hypot(a[0], a[1], a[2]),
  norm: (a) => { const l = Math.hypot(a[0], a[1], a[2]) || 1; return [a[0] / l, a[1] / l, a[2] / l]; },
};
function randomUnit(r) {
  const z = r() * 2 - 1, a = r() * Math.PI * 2, s = Math.sqrt(1 - z * z);
  return [s * Math.cos(a), z, s * Math.sin(a)];
}

/** Parabolic orbit (Barker's equation): position in the orbital plane at time t from periapsis. */
export function parabola(q, t) {
  const W = 1.5 * Math.sqrt(MU / (2 * q * q * q)) * t;
  const Y = Math.cbrt(W + Math.sqrt(W * W + 1));
  const D = Y - 1 / Y;                      // tan(nu/2)
  const nu = 2 * Math.atan(D);
  const r = q * (1 + D * D);
  return { r, nu, x: r * Math.cos(nu), y: r * Math.sin(nu) };
}
/** Time from periapsis to radius r on the parabola. */
export function parabolaTime(q, r) {
  const D = Math.sqrt(Math.max(0, r / q - 1));
  return Math.sqrt(2 * q * q * q / MU) * (D + D * D * D / 3);
}

/**
 * The star types (Phase 7, the user: colours from deep red to Wolf-Rayet blue). w: how often (for variety, not how common
 * they are: real populations are almost all red dwarfs); m: mass range (Msun); T: temperature range (K), m and T rising
 * together within a type; R: radius range (Rsun) where not from the mass; glow: the corona's brightness, times.
 */
export const STAR_TYPES = [
  { name: 'M', w: 0.17, m: [0.25, 0.6], T: [2700, 3800], glow: 0.85 },
  { name: 'K', w: 0.17, m: [0.6, 0.9], T: [3900, 5200], glow: 0.9 },
  { name: 'G', w: 0.13, m: [0.9, 1.15], T: [5300, 6000], glow: 1 },
  { name: 'F/A', w: 0.17, m: [1.15, 2.8], T: [6200, 10000], glow: 1 },
  { name: 'B', w: 0.16, m: [2.8, 15], T: [10500, 28000], glow: 1.25 },
  { name: 'O', w: 0.09, m: [15, 40], T: [30000, 45000], R: [6, 12], glow: 1.7 },
  { name: 'WR', w: 0.05, m: [10, 25], T: [50000, 110000], R: [1, 4], glow: 2.6 },
  { name: 'giant', w: 0.06, giant: true, m: [0.9, 3], T: [3500, 4900], R: [8, 40], glow: 1.1 },
];
/** A type by its weight; giant: true only the giant, false never it, null either. */
function pickStarType(r, giant) {
  const types = STAR_TYPES.filter((t) => giant == null || !!t.giant === giant);
  let x = r() * types.reduce((a, t) => a + t.w, 0);
  for (const t of types) { if ((x -= t.w) < 0) return t; }
  return types[types.length - 1];
}
/**
 * A star's drawn colour: its blackbody colour, more saturated the further from white (about 6000 K) it is, so the ends
 * of the range read as deep red and intense blue rather than pale orange and pale blue (a look, not a measurement);
 * the cool side more (the user: lower K deeper red), its saturation rising quickly below 6000 K.
 */
export function starColour(T) {
  const x = Math.log10(T / 6000), c = blackbody(T);
  const k = x < 0 ? 1 + 1.2 * clamp(-x / 0.2, 0, 1) : 1 + 0.55 * clamp(x / 1.2, 0, 1);
  const lum = 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2];
  const o = c.map((x) => Math.max(0.02, lum + (x - lum) * k)), m = Math.max(...o);
  return o.map((x) => x / m);
}

/** Blackbody temperature -> linear sRGB colour, normalised so the brightest channel is 1. */
export function blackbody(T) {
  // Tanner Helland's fit, then to linear
  const t = T / 100;
  let r, g, b;
  if (t <= 66) { r = 255; g = 99.4708 * Math.log(t) - 161.1196; b = t <= 19 ? 0 : 138.5177 * Math.log(t - 10) - 305.0448; }
  else { r = 329.699 * Math.pow(t - 60, -0.1332); g = 288.1222 * Math.pow(t - 60, -0.0755); b = 255; }
  const lin = (c) => Math.pow(clamp(c, 0, 255) / 255, 2.2);
  const c = [lin(r), lin(g), lin(b)], m = Math.max(...c);
  return c.map((x) => x / m);
}

/**
 * view: { cam: [x,y,z] in the hole frame, toWorld(p) -> world direction from the seat, window: {yaw, pitchLo, pitchHi}, holos: [...] }
 * opts: { massMode: 'big'|'small', jets: 'auto'|'off'|'aligned'|'tilted'|'facing', partial: bool|null, giant: bool|null }
 */
export function generate(seed, view, opts = {}) {
  const r = rng(seed);
  const massMode = opts.massMode || 'big';
  const M = massMode === 'small' ? 1e6 : 1e7;
  const universe = rng(12345);                 // the hole is the same for every event of an installation
  const spin = lerp(0.3, 0.95, universe());
  const rsCm = RS_PER_MSUN_CM * M;

  // ---- star: a type first (STAR_TYPES: weighted for variety, not by how common they are), then within it, from a
  // conditioned population (a visible disruption; a type whose stars are too small for one is placed as close as allowed)
  let type = pickStarType(r, opts.giant), star, rt, beta, rp, tries = 0;
  for (;;) {
    tries++;
    const giant = !!type.giant, u = r();   // u: where in its type (mass and temperature together: a gradient)
    const m = type.m[0] * Math.pow(type.m[1] / type.m[0], u);
    const R = type.R ? lerp(type.R[0], type.R[1], giant ? Math.pow(r(), 1.5) : r()) : m < 1 ? Math.pow(m, 0.9) : Math.pow(m, 0.75);
    const T = lerp(type.T[0], type.T[1], clamp(u + 0.15 * (r() - 0.5), 0, 1));
    rt = (R * RSUN_CM / rsCm) * Math.cbrt(M / m);       // tidal radius in Rs
    // penetration factor, p(beta) ~ beta^-2 between 0.6 and 4
    const bLo = 0.72, bHi = 4;
    beta = 1 / (1 / bLo - r() * (1 / bLo - 1 / bHi));
    if (opts.partial === true) beta = lerp(0.72, 0.88, r());
    if (opts.partial === false) beta = Math.max(beta, 1.05);
    rp = rt / beta;
    star = { type: type.name, giant, m, R, T };
    // too close: the star falls in whole (no flare); too far: the disruption happens outside the view
    if (rp >= 4.5 && rp <= 40) break;
    if (tries > 80) {
      // a full disruption asked for (a showcase) of a type too small to give one: another type
      if (opts.partial === false && opts.giant !== true && clamp(rp, 4.5, 40) * 1.05 > rt) { const was = type; while (type === was) type = pickStarType(r, opts.giant); tries = 0; continue; }
      // too small to be torn apart here (it would be swallowed whole: red dwarfs, Wolf-Rayets): its pass placed where
      // its swing round the hole can be seen, not skimming the inner disc (plunging, every star goes in whole anyway)
      rp = rp < 4.5 ? lerp(6, 10, r()) : clamp(rp, 4.5, 40); beta = rt / rp; break;
    }
  }
  const stripped = smoothstep(0.6, 1.0, beta);          // < 1: partial disruption, a core survives
  const partial = stripped < 0.97;

  // ---- drawn size: real size in Rs, enlarged in the 'big' mode so the deformation can be seen
  const realRadius = star.R * RSUN_CM / rsCm;
  const drawnRadius = massMode === 'small' ? Math.max(realRadius, 0.12) : clamp(0.55 * Math.sqrt(star.R), 0.35, 1.6);
  const colour = starColour(star.T);
  // HDR surface brightness (blooms a little); the hottest types much brighter, and a wider glow (glare, wind)
  // a cool star's colour has less light in it at the same peak (red carries little luminance): as bright to the eye
  const lumC = 0.2126 * colour[0] + 0.7152 * colour[1] + 0.0722 * colour[2];
  const surface = clamp(5 * Math.pow(star.T / 5800, 0.6), 3.5, type.name === 'WR' ? 24 : 14) * (star.T < 6000 ? Math.sqrt(0.9 / Math.max(0.3, lumC)) : 1);
  const glow = type.glow;

  // ---- timing (event seconds)
  // periapsis passage and the start radius as before v4; they set the speed (k), and the star then starts APPROACH_EXTRA
  // seconds earlier on the same orbit, further out: the added time is spent far off and small, slow, so the fall
  // speeds up the way a real one does (the user, 14.12.). Everything from periapsis on is just that much later.
  const tauP0 = lerp(132, 150, r());
  const rStart0 = lerp(130, 200, r());
  const k = tauP0 / parabolaTime(rp, rStart0);          // event seconds per Rs/c
  const tauP = tauP0 + APPROACH_EXTRA;
  let lo = rStart0, hi = rStart0 * 6;
  for (let i = 0; i < 60; i++) { const mid = (lo + hi) / 2; if (k * parabolaTime(rp, mid) < tauP) lo = mid; else hi = mid; }
  const rStart = lo;
  // first fallback: later for big, loosely bound stars (t_min ~ M^1/2 R^3/2 / m), mapped into 45 - 100 s
  const tminRel = Math.pow(star.R, 1.5) / star.m;
  const fallbackDelay = clamp(62 * Math.pow(tminRel, 0.12) * lerp(0.9, 1.1, r()), 45, 100);
  const Pmin = fallbackDelay / k;                       // most bound debris period, Rs/c
  const aMin = Math.cbrt(MU * Math.pow(Pmin / (2 * Math.PI), 2));
  const dE = MU / (2 * aMin);                           // energy spread (enlarged: real spreads put apocentres far off-screen)

  // ---- orbit orientation: random, kept where the window shows it
  let best = null;
  for (let i = 0; i < 600; i++) {
    const n = randomUnit(r);
    let e1 = v3.norm(v3.cross(n, randomUnit(r)));
    const e2 = v3.cross(n, e1);
    const cand = { n, e1, e2 };
    const s = scoreOrbit(cand, rp, k, tauP, aMin, view);
    if (!best || s > best.s) best = { ...cand, s };
    if (s > 0.92 && i > 60) break;
  }

  // ---- debris particles: frozen-in energies across the star, released at periapsis
  const N = opts.particles || 12000;
  const vp = Math.sqrt(2 * MU / rp);
  const particles = new Float32Array(N * 8);   // x, eps, offPerp, vPerp, seedA, seedB, alive-from, reserved
  {
  // their own stream: the particle count must not change what the rest of the seed draws (jets, afterglow, ...)
  const r = rng((seed ^ 0x5bd1e995) >>> 0);
  for (let i = 0; i < N; i++) {
    // positions across the star: x in [-1, 1] (inner side negative = bound); a partial disruption only loses the ends
    let x = r() * 2 - 1;
    if (partial) { const cut = 1 - stripped; x = Math.sign(x) * lerp(cut, 1, Math.abs(x)); }
    particles[i * 8] = x;
    particles[i * 8 + 1] = x * dE;
    particles[i * 8 + 2] = (r() * 2 - 1) * drawnRadius * 0.3;
    particles[i * 8 + 3] = (r() * 2 - 1) * 0.0025 * vp;   // small: the stream stays a thin curve, as in the frozen-in picture
    particles[i * 8 + 4] = r();
    particles[i * 8 + 5] = r();
  }
  }

  // ---- fallback rate (bound debris returning per second), from the particles' periods
  const bins = 1800, mdot = new Float32Array(bins);
  for (let i = 0; i < N; i++) {
    const eps = particles[i * 8 + 1];
    if (eps >= 0) continue;
    const a = -MU / (2 * eps), P = 2 * Math.PI * Math.sqrt(a * a * a / MU) * k;
    const b = Math.floor(tauP + P);
    if (b < bins) mdot[b] += 1;
  }
  smooth(mdot, 6);
  let peak = 0, peakAt = 0;
  for (let i = 0; i < bins; i++) if (mdot[i] > peak) { peak = mdot[i]; peakAt = i; }
  for (let i = 0; i < bins; i++) mdot[i] /= peak || 1;

  // flare strength: more mass stripped from a heavier star -> brighter, capped (Eddington-like)
  const flarePeak = clamp(0.55 + 0.35 * Math.log10(1 + star.m * stripped * 3) + 0.15 * (beta - 1), 0.35, 1.4);
  const flareHeat = clamp(0.35 + 0.25 * flarePeak + 0.1 * r(), 0.3, 0.85);
  // afterglow, 5 - 30 minutes: longer for more stripped mass, with a random part. The particle histogram's own tail is
  // cut short by the enlarged energy spread, so the decay shape is an analytic t^-5/3 stretched to this length (timeline)
  const afterglow = Math.round(300 + 1500 * clamp(0.3 * Math.log10(1 + star.m * stripped * 4) + 0.55 * r() * r() + 0.1 * r(), 0, 1));

  // ---- jets: more likely with a fast-spinning hole and a strong flare
  // about 1 event in 5 (the user, Phase 2 gate): stronger flares and faster spins are likelier
  const jetChance = clamp(0.5 * (0.15 + 0.55 * spin * spin * (flarePeak - 0.3)), 0, 0.45);
  let jetMode = opts.jets || 'auto';
  if (jetMode === 'auto') jetMode = r() < jetChance ? (r() < 0.75 ? 'tilted' : r() < 0.5 ? 'aligned' : 'facing') : 'off';
  const jet = jetMode === 'off' ? null : {
    mode: jetMode,
    axis: chooseJetAxis(jetMode, r, view),
    start: peakAt + lerp(18, 40, r()),
    gamma: lerp(2.5, 8, r()),
    width: lerp(0.4, 0.8, r()),
    open: lerp(0.012, 0.028, r()),
    power: lerp(0.6, 1.2, r()) * flarePeak,
    speed: lerp(2.2, 3.5, r()),           // head advance, Rs per second
    life: lerp(0.5, 0.9, r()) * afterglow,
  };

  // ---- disc injection: where the returning stream meets the disc plane (y = 0 in the hole frame)
  const inj = discInjection(best, rp);

  return {
    seed, massMode, M, spin, star: { ...star, colour, surface, glow, realRadius, drawnRadius },
    rt, beta, rp, stripped, partial, k, tauP, rStart, dE, aMin, fallbackDelay,
    orbit: { n: best.n, e1: best.e1, e2: best.e2, score: best.s },
    particles, N, mdot, flarePeak, flareHeat, flarePeakAt: peakAt, afterglow,
    end: peakAt + afterglow, jetChance, jet, inj, tries,
    interference: { rate: lerp(0.05, 0.12, r()), seed: Math.floor(r() * 1e9) },
  };
}

function smooth(a, w) {
  const b = Float32Array.from(a);
  for (let i = 0; i < a.length; i++) {
    let s = 0, n = 0;
    for (let j = -w; j <= w; j++) { const k = i + j; if (k >= 0 && k < a.length) { s += b[k]; n++; } }
    a[i] = s / n;
  }
}

/**
 * How well the encounter shows in the window (Phase 7: by the choreography of tde-spaghetti.js, not the physical
 * fly-by): the star's way in (weight 1), the shedding arc (most), the flash at its end, and the stream's fall to the
 * disc. Points well inside the window count fully, points within EDGE degrees of its edge partly, points outside less
 * the further out; points behind a side panel count against it.
 */
const EDGE = 4;
function scoreOrbit(o, rp, k, tauP, aMin, view) {
  let inside = 0, total = 0, holo = 0;
  const pts = [];
  // the arc: it starts where the star's natural angular speed h / r^2 / k (h = sqrt(rp), GM 0.5) has grown to
  // arc / shed, and runs `arc` degrees on (as choreograph() finds it)
  const DEG = Math.PI / 180, w = SPAG.arc * DEG / SPAG.shed, plunge = SPAG.ending === 'plunge';
  // plunging (SPAG.ending): the way in on its orbit to 40 degrees before periapsis, the swing round the hole (most) up to
  // where it leaves the orbit, the curl in and the detonation where it enters the disc (the flash's weight)
  const rA = Math.sqrt(Math.sqrt(rp) / (k * w));
  const phiA = plunge ? -40 * DEG : rA > rp ? -Math.acos(clamp(2 * rp / rA - 1, -1, 1)) : 0;
  const phiB = plunge ? SPAG.depart * DEG : Math.min(phiA + SPAG.arc * DEG, 110 * DEG);
  const D = Math.tan(phiA / 2), ta = tauP + k * Math.sqrt(2 * rp ** 3 / MU) * (D + D * D * D / 3);
  for (let tau = 0; tau < ta; tau += 8) { const p = parabola(rp, (tau - tauP) / k); pts.push([p.x, p.y, 1]); }
  const parR = (nu) => 2 * rp / (1 + Math.cos(nu));
  for (let i = 0; i <= 10; i++) { const nu = phiA + (phiB - phiA) * i / 10; pts.push([parR(nu) * Math.cos(nu), parR(nu) * Math.sin(nu), 3]); }
  if (!plunge) pts.push([parR(phiB) * Math.cos(phiB), parR(phiB) * Math.sin(phiB), 6]);   // the flash
  else {   // the curl and the detonation (it lands 90-270 degrees on, at 3.6 Rs to 3/4 of where it left)
    const rB = parR(phiB), rEnd = clamp(7, 3.6, Math.max(3.6, 0.75 * rB));
    for (let i = 1; i <= 8; i++) {
      const u = i / 8, nu = phiB + SPAG.spiral * DEG * u, rr = rB + (rEnd - rB) * smoothstep(0, 1, u);
      pts.push([rr * Math.cos(nu), rr * Math.sin(nu), i === 8 ? 6 : 2.5]);
    }
  }
  // the stream's fall: curling in from the arc's end towards the disc (it lands 90-270 degrees on, at 4.5-9.5 Rs)
  const rB = parR(phiB);
  for (let i = 1; i <= (plunge ? 0 : 8); i++) {
    const u = i / 8, nu = phiB + SPAG.spiral * DEG * u, rr = rB + (Math.min(rB, 7) - rB) * smoothstep(0, 1, u);
    pts.push([rr * Math.cos(nu), rr * Math.sin(nu), 1.5]);
  }
  let nearCam = 1e9;
  for (const [x, y, wt] of pts) {
    const P = v3.add(v3.mul(o.e1, x), v3.mul(o.e2, y));
    nearCam = Math.min(nearCam, v3.len(v3.sub(P, view.cam)));
    const a = view.angles(P);
    total += wt;
    if (a.inWindow) inside += wt * (0.4 + 0.6 * smoothstep(0, EDGE, a.inset)); else inside += wt * 0.4 * Math.max(0, 1 - a.outBy / 12);
    if (a.inHolo) holo += wt;
  }
  // a stream seen exactly edge-on is a line, and one passing by the ship fills the window: avoid both
  const toCam = v3.norm(view.cam);
  const edge = Math.abs(v3.dot(o.n, toCam));
  return inside / total - 0.8 * holo / total - (edge < 0.2 ? 0.3 * (0.2 - edge) / 0.2 : 0)
    - (nearCam < 32 ? (32 - nearCam) / 32 : 0);
}

function chooseJetAxis(mode, r, view) {
  const up = [0, 1, 0];
  if (mode === 'aligned') return up;
  let best = null;
  for (let i = 0; i < 400; i++) {
    const a = randomUnit(r);
    if (a[1] < 0) { a[0] = -a[0]; a[1] = -a[1]; a[2] = -a[2]; }
    const mis = Math.acos(Math.min(1, a[1])) * 180 / Math.PI;
    const toCam = Math.acos(Math.abs(v3.dot(a, v3.norm(view.cam)))) * 180 / Math.PI;
    let s;
    if (mode === 'facing') { if (toCam > 25 || toCam < 12) continue; s = 1 - toCam / 25 + r() * 0.2; }
    else {
      if (mis < 25 || mis > 60 || toCam < 55) continue;   // seen side-on: both jets cross the window
      // visible length of both jets inside the window, sampled along the axis
      let vis = 0;
      for (const sgn of [1, -1]) for (let d = 4; d <= 80; d += 4) if (view.angles(v3.mul(a, d * sgn)).inWindow) vis += 4;
      s = vis + r() * 6;
    }
    if (!best || s > best.s) best = { a, s };
  }
  return best ? best.a : up;
}

function discInjection(o, rp) {
  // line of nodes between the orbital plane and the disc plane (y = 0)
  let node = v3.cross(o.n, [0, 1, 0]);
  if (v3.len(node) < 1e-3) node = o.e1;   // orbit in the disc plane: inject at periapsis
  node = v3.norm(node);
  // radius where the orbit crosses the node line: r = p / (1 + cos(nu)), p = 2 rp for the parabola
  const nu = Math.atan2(v3.dot(node, o.e2), v3.dot(node, o.e1));
  const pts = [];
  for (const [d, s] of [[node, 1], [v3.mul(node, -1), -1]]) {
    const nuS = s > 0 ? nu : nu + Math.PI;
    const rr = 2 * rp / (1 + Math.cos(nuS));
    pts.push({ r: clamp(rr * 0.6, 4.5, 9.5), phi: Math.atan2(d[2], d[0]), weight: rr < 14 ? 1 : 0.5 });   // lands inside the rim and spreads in
  }
  return pts;
}

// 2: the lead-in (LEAD) before the star, so the host's clock means something else; 3: orbits chosen by how the
// choreography shows (Phase 7), so a seed gives another orbit; 4: the approach APPROACH_EXTRA seconds longer
export const GENERATOR_VERSION = 4;

/** Seconds added to the star's approach in generator 4 (the user, 14.12.: smaller for longer, the fall speeding up) */
export const APPROACH_EXTRA = 60;

/** Seconds of the host's event clock before the star's own timeline starts (the user, 13.12.): a quiet lead-in with
 * only the odd glitch on the displays, a warning before anything shows in the sky. Event time tau = host time - LEAD;
 * the lead-in is tau < 0 (stage 'lead'), and it counts only visible time, as stages A-E do. */
export const LEAD = 120;

/** The window's opening as the generator scores it (degrees, a little inside the glass) and the holograms'
 * default areas: orbits are scored against these, not the live hologram layout, so a seed always gives the same event. */
export const WINDOW = { yaw: 40, pitchLo: -1.5, pitchHi: 19 };
export const DEFAULT_HOLOS = [[22, 38, 1.7, 15.1], [-38, -22, 1.7, 15.1]];

/**
 * The view the generator scores against, from the sky's frame: toLocal is BlackHoleSky's uToLocal (a three.js
 * Matrix3's column-major elements; its rows are the hole frame's axes in world space) and camLocal the seat in that
 * frame (Rs). angles(P) gives where a point of the hole frame shows from the seat, pushed out by the hole's lens as a
 * thin point lens does, and whether that is inside the window or behind a hologram.
 */
export function skyView(toLocal, camLocal, holos = DEFAULT_HOLOS, win = WINDOW) {
  const e = toLocal, cam = [camLocal[0], camLocal[1], camLocal[2]];
  const toWorld = (l) => [e[0] * l[0] + e[1] * l[1] + e[2] * l[2], e[3] * l[0] + e[4] * l[1] + e[5] * l[2], e[6] * l[0] + e[7] * l[1] + e[8] * l[2]];
  return {
    cam,
    angles(P) {
      let dP = v3.sub(P, cam);
      const dH = v3.mul(cam, -1), DL = v3.len(dH), uH = v3.norm(dH), z = v3.dot(dP, uH);
      if (z > DL) {
        // behind the hole: the primary image of a point lens, theta = (b + sqrt(b^2 + 4 thetaE^2)) / 2
        const DS = v3.len(dP), b = Math.acos(clamp(z / DS, -1, 1)), tE2 = 2 * (z - DL) / (DL * DS);
        const th = (b + Math.sqrt(b * b + 4 * tE2)) / 2;
        const perp = v3.sub(dP, v3.mul(uH, z));
        if (v3.len(perp) > 1e-6) dP = v3.mul(v3.add(v3.mul(uH, Math.cos(th)), v3.mul(v3.norm(perp), Math.sin(th))), DS);
      }
      const d = v3.norm(toWorld(dP));
      const yaw = Math.atan2(-d[0], -d[2]) * 180 / Math.PI, pitch = Math.asin(clamp(d[1], -1, 1)) * 180 / Math.PI;
      const outBy = Math.max(0, Math.abs(yaw) - win.yaw, pitch - win.pitchHi, win.pitchLo - pitch);
      const inset = Math.min(win.yaw - Math.abs(yaw), win.pitchHi - pitch, pitch - win.pitchLo);   // inside: from the edge
      const inHolo = holos.some((h) => yaw > h[0] && yaw < h[1] && pitch > h[2] && pitch < h[3]);
      return { yaw, pitch, inWindow: outBy === 0, outBy, inset, inHolo };
    },
  };
}

/** The host's options (jets mode, encounter kind) as generate()'s options. */
export function hostOptions(ev) {
  const o = { massMode: 'big', jets: ev.jets || 'auto' };
  if (ev.encounter === 'full') { o.partial = false; o.giant = false; }
  else if (ev.encounter === 'partial') { o.partial = true; o.giant = false; }
  else if (ev.encounter === 'giant') o.giant = true;
  return o;
}

/** The event's stage at event time tau (seconds): lead (before the star, tau < 0), A anomaly, B encounter, C disruption, D flare, E jets, F afterglow. */
export function stageAt(p, tau) {
  const j = p.jet;
  if (tau < 0) return 'lead';
  if (tau < 45) return 'A';
  if (tau < p.tauP - 15) return 'B';
  if (tau < p.tauP + p.fallbackDelay) return 'C';
  if (tau >= afterglowFrom(p)) return 'F';
  return j && tau >= j.start ? 'E' : 'D';
}

/** Event time when the afterglow starts: from here on the event runs on while the desktop is hidden (D84). */
export function afterglowFrom(p) { return p.jet ? p.jet.start + 40 : p.flarePeakAt + 30; }

/** One line for the log and the settings window. */
export function summarize(p) {
  return `${p.partial ? 'partial' : 'full'} disruption of a ${p.star.m.toFixed(1)} Msun ${p.star.giant ? 'giant' : p.star.type === 'WR' ? 'Wolf-Rayet star' : `${p.star.type} star`} (${Math.round(p.star.T)} K), `
    + `jets ${p.jet ? p.jet.mode : 'none'}, afterglow ${(p.afterglow / 60).toFixed(1)} min`;
}

/**
 * The interference in the early stages (D84/D88): short glitches on the room's displays, from the event's own seed, so
 * the same event always glitches the same way. A quiet foot during the lead-in (LEAD) warns of it, then the rate follows
 * a bell curve over the approach (the user, 13.12.):
 * only the odd one at first, just before the star comes into view, then more and more often towards a peak at 60 % of
 * the way to stage C, then fading out before the star is torn apart. The curve is a Gaussian with steeper flanks
 * (exponent 3 instead of 2), rising more slowly than it falls; at its peak the rate is 2.5x the event's own (0.05-0.12
 * per second). Each glitch: event time, length (60-250 ms), which visible display (0..1), the area of it (uv
 * rectangle) and how it breaks up; never two at once (0.3 s apart at least).
 */
export const GLITCH_CURVE = { from: 2, peakAt: 0.6, rise: 0.395, fall: 0.26, power: 3, peak: 2.5, foot: 0.6, footFloor: 0.25 };
/** The glitch rate (per second) at event time tau, for an approach that reaches stage C at stopAt. */
export function glitchRate(p, tau, stopAt = p.tauP - 15) {
  const c = GLITCH_CURVE, x = (tau - c.from) / (stopAt - c.from), rate = p.interference.rate;
  if (tau < -LEAD || x > 1) return 0;
  // the lead-in's foot: the odd glitch from the start of the lead-in, a little more often towards the star, handing
  // over to the bell during the approach
  const peakT = c.from + c.peakAt * (stopAt - c.from);
  const foot = c.foot * rate * (tau < 0 ? c.footFloor + (1 - c.footFloor) * smoothstep(-LEAD, 0, tau) : 1 - smoothstep(0, peakT, tau));
  if (x < 0) return foot;
  const d = (x - c.peakAt) / (x < c.peakAt ? c.rise : c.fall);
  return Math.max(foot, rate * c.peak * Math.exp(-Math.pow(Math.abs(d), c.power)));
}

export function interferenceSchedule(p) {
  const r = rng(p.interference.seed), stopAt = p.tauP - 15, out = [];
  const max = p.interference.rate * GLITCH_CURVE.peak;
  // every event opens with one glitch early in the lead-in, so the warning is always there; the rest are random
  let t = -LEAD + lerp(10, 40, r()), free = -Infinity, opening = true;
  for (;;) {
    // a Poisson process with a changing rate, by thinning: candidates at the peak rate, each kept with rate(t) / peak
    if (!opening) {
      t += -Math.log(1 - r()) / max;
      if (t > stopAt - 0.5) break;
      if (r() * max > glitchRate(p, t, stopAt) || t < free) continue;
    }
    opening = false;
    const w = lerp(0.35, 1, r()), h = lerp(0.08, 0.3, r()), x0 = r() * (1 - w), y0 = r() * (1 - h);
    out.push({
      at: t, dur: lerp(0.06, 0.25, r()), pick: r(), area: [x0, y0, x0 + w, y0 + h],
      shift: lerp(0.008, 0.035, r()),                   // rows slipping sideways
      split: lerp(0.0015, 0.005, r()),                  // colour channels apart
      blocks: r() < 0.5 ? lerp(0.08, 0.3, r()) : 0,     // share of cells showing another cell's content
      scan: lerp(0.15, 0.4, r()),                       // scanline darkening
      flash: (r() - 0.45) * 0.5,                        // a little brighter or darker
      seed: r() * 1000,
    });
    free = t + out[out.length - 1].dur + 0.3;
  }
  return { stopAt, glitches: out };
}
