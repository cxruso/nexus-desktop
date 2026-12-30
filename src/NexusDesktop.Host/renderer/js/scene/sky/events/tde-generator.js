// Tidal disruption encounter generator (D85; from the Phase 2 prototype). Seed -> one coherent set of parameters.
// Pure JavaScript, no three.js: the same seed and view always give the same event, and node can test it
// (app/tests/renderer). GENERATOR_VERSION must change whenever a seed would come out differently, and the host's
// SkyEventEngine.GeneratorVersion with it.
// Units: Schwarzschild radius Rs = 1, c = 1, so GM = 0.5. Physical time t in Rs/c; event time tau in seconds.
// (tde-spaghetti.js imports this module too: neither uses the other's exports while loading, so the cycle is safe.)
import { SPIRAL, spiralPath, landing } from './tde-spaghetti.js';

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
 * together within a type; R: radius range (Rsun) where not from the mass; glow: the corona's brightness, times; wind:
 * how clumpy and streaky the corona is (tde-shader.js starGlow; section 6: the hottest have the strongest winds).
 */
export const STAR_TYPES = [
  { name: 'M', w: 0.17, m: [0.25, 0.6], T: [2700, 3800], glow: 0.85, wind: 0.3 },
  { name: 'K', w: 0.17, m: [0.6, 0.9], T: [3900, 5200], glow: 0.9, wind: 0.3 },
  { name: 'G', w: 0.13, m: [0.9, 1.15], T: [5300, 6000], glow: 1, wind: 0.3 },
  { name: 'F/A', w: 0.17, m: [1.15, 2.8], T: [6200, 10000], glow: 1, wind: 0.35 },
  { name: 'B', w: 0.16, m: [2.8, 15], T: [10500, 28000], glow: 1.25, wind: 0.55 },
  { name: 'O', w: 0.09, m: [15, 40], T: [30000, 45000], R: [6, 12], glow: 1.7, wind: 0.8 },
  { name: 'WR', w: 0.05, m: [10, 25], T: [50000, 110000], R: [1, 4], glow: 2.6, wind: 1 },
  { name: 'giant', w: 0.06, giant: true, m: [0.9, 3], T: [3500, 4900], R: [8, 40], glow: 1.1, wind: 0.45 },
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
 * opts: { massMode: 'big'|'small', jets: 'auto'|'off'|'aligned'|'tilted'|'facing', partial: bool|null, giant: bool|null,
 *   type: a STAR_TYPES name (a showcase's star; overrides giant), afterglow: 'short'|'long', blast: 'normal'|'big',
 *   from: 'left'|'right'|'above'|'below' (the side of the hole the star comes in from, entrySide) }
 * (partial true gives the fainter flare, false the brighter: since the plunge (D89) the star goes in whole either way,
 * and the share of it torn off only sets how much gas comes back.) Without options a seed's event is unchanged.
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
  const chosen = opts.type ? STAR_TYPES.find((t) => t.name === opts.type) : null;
  const drawn = pickStarType(r, opts.giant);   // drawn even when chosen: the seed's later draws stay where they were
  let type = chosen || drawn, star, rt, beta, rp, tries = 0;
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
      if (opts.partial === false && opts.giant !== true && !chosen && clamp(rp, 4.5, 40) * 1.05 > rt) { const was = type; while (type === was) type = pickStarType(r, opts.giant); tries = 0; continue; }
      // too small to be torn apart here (it would be swallowed whole: red dwarfs, Wolf-Rayets): its pass placed where
      // its swing round the hole can be seen, not skimming the inner disc (plunging, every star goes in whole anyway)
      rp = rp < 4.5 ? lerp(6, 10, r()) : clamp(rp, 4.5, 40); beta = rt / rp;
      // a showcase's flare choice still holds (it only sets how much gas comes back: D89)
      if (opts.partial === false) beta = Math.max(beta, 1.05); else if (opts.partial === true) beta = clamp(beta, 0.72, 0.88);
      break;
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
  const glow = type.glow, wind = type.wind;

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
  // the star's path (tde-spaghetti.js, generator 7): its own orbit in, then caught at periapsis and spiralling in over
  // a random 0 to 5 orbits (fewer for a slow, far pass)
  const path = spiralPath(rp, k, tauP, lerp(SPIRAL.orbits[0], SPIRAL.orbits[1], r()));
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
    const s = scoreOrbit(cand, path, tauP, view);
    if (!best || s > best.s) best = { ...cand, s };
    if (s > 0.92 && i > 60) break;
  }
  // a showcase's side (opts.from): if the seed's own path comes in from elsewhere, the best path from that side, from
  // a stream of its own (the seed's later draws, jets and afterglow, stay the same). Left and right are as well shown as
  // the seed's own; from above or below, a big star's path can run mostly outside the low window (measured, D91): then
  // the seed's own path stays, and the summary says where it came from.
  if (opts.from && entrySide(best, path, view) !== opts.from) {
    const r2 = rng((seed ^ 0x2c1b3c6d) >>> 0);
    let pick = null;
    for (let i = 0; i < 4000; i++) {
      const n = randomUnit(r2), e1 = v3.norm(v3.cross(n, randomUnit(r2))), cand = { n, e1, e2: v3.cross(n, e1) };
      if (entrySide(cand, path, view) !== opts.from) continue;
      const sc = scoreOrbit(cand, path, tauP, view);
      if (!pick || sc > pick.s) pick = { ...cand, s: sc };
      if (sc > 0.92 && i > 120) break;
    }
    if (pick && pick.s >= Math.min(0.55, best.s)) best = pick;
  }

  // ---- debris particles: frozen-in energies across the star, released when it detonates (generator 7: at periapsis
  // until then; with up to five orbits before the impact, the flare would have begun before it; the star goes in whole
  // at the impact anyway, D89)
  const tRel = landing(path, best, tauP).t;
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
    const b = Math.floor(tRel + P);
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
  const ag = clamp(0.3 * Math.log10(1 + star.m * stripped * 4) + 0.55 * r() * r() + 0.1 * r(), 0, 1);
  // a showcase can ask for a short (5-10 min) or long (20-30 min) one: the same draw, within that range
  const afterglow = Math.round(opts.afterglow === 'short' ? 300 + 300 * ag : opts.afterglow === 'long' ? 1200 + 600 * ag : 300 + 1500 * ag);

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
    seed, massMode, M, spin, star: { ...star, colour, surface, glow, wind, realRadius, drawnRadius },
    rt, beta, rp, stripped, partial, k, tauP, tRel, rStart, dE, aMin, fallbackDelay,
    orbit: { n: best.n, e1: best.e1, e2: best.e2, score: best.s, from: entrySide(best, path, view) }, orbits: path.orbits, path,
    particles, N, mdot, flarePeak, flareHeat, flarePeakAt: peakAt, afterglow,
    end: peakAt + afterglow, jetChance, jet, inj, tries, blastMode: opts.blast || null,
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
 * How well the encounter shows in the window (Phase 7: by the plunge of tde-spaghetti.js, not the physical fly-by):
 * the star's way in on its orbit (weight 1), the swing round the hole (most), the curl in and the detonation where it
 * enters the disc (the flash's weight). Points well inside the window count fully, points within EDGE degrees of its
 * edge partly, points outside less the further out; points behind a side panel count against it.
 */
const EDGE = 4;
/**
 * The side of the hole the star comes in from, as seen from the seat (D91): where its first point (tau 0) lies, by the
 * larger of its sideways and up-down offsets from the hole, the up-down one counted double (the window is wide and low,
 * so a path from above or below is one that comes down or up through it).
 */
export function entrySide(o, path, view) {
  const a = view.angles(v3.add(v3.mul(o.e1, path.X[0]), v3.mul(o.e2, path.Y[0]))), h = view.angles([0, 0, 0]);
  const dx = h.yaw - a.yaw, dy = 2 * (a.pitch - h.pitch);   // yaw grows to the left
  return Math.abs(dx) >= Math.abs(dy) ? (dx > 0 ? 'right' : 'left') : (dy > 0 ? 'above' : 'below');
}

/** The star's last seconds before it detonates, by time (scoreOrbit): how long, a point every how many s, its weight. */
export const LATE = { secs: 40, every: 2, w: 1.5 };
/**
 * The way in, seen moving away from the hole on screen (scoreOrbit, generator 7): sampled every `every` s up to
 * periapsis where the window shows it (or nearly), the seconds its distance from the hole's image grows count against
 * the view, from `from` s to the full `w` at `to` s. (Until then, in 139 of 300 events the star came in from nearly
 * behind or in front of the hole, its image moving outwards for 20 s or more, then turned back: the user, 16.12., "not
 * moving toward the black hole in every stage".) Measured over 300 events against keeping the last 40 s in the window
 * (LATE): stronger, the window lost more (w 0.6 from 3 s: 17 out of it for 10 s or more, against 9 without AWAY and 106
 * moving away 20 s or more); this: none moving away 20 s or more, 13 out of the window.
 */
export const AWAY = { every: 2, from: 6, to: 30, w: 0.3 };

function scoreOrbit(o, path, tauP, view) {
  let inside = 0, total = 0, holo = 0;
  const pts = [], DEG = Math.PI / 180, { T, X, Y, TH } = path;
  // its path (tde-spaghetti.js) to where it detonates (landing: on the disc, if it can): the way in every 8 s to 40
  // degrees before periapsis (weight 1), the swing to 90 degrees past it every 13 degrees (3), the spiral in every 25
  // degrees (2.5), the detonation (6; less where it would not be on the disc)
  const land = landing(path, o, tauP);
  let nextT = -1, nextTh = -40 * DEG;
  for (let i = 0; i < land.i; i++) {
    if (TH[i] < -40 * DEG) { if (T[i] >= nextT) { pts.push([X[i], Y[i], 1]); nextT = T[i] + 8; } continue; }
    if (TH[i] >= nextTh) { pts.push([X[i], Y[i], TH[i] <= 90 * DEG ? 3 : 2.5]); nextTh = TH[i] + (TH[i] < 90 * DEG ? 13 : 25) * DEG; }
  }
  pts.push([X[land.i], Y[land.i], land.inDisc ? 6 : 2]);
  // and its last LATE.secs seconds by time, a point every LATE.every s (Phase 8: weighed only by angle, the slow end of
  // the way in counted little, and in 175 of 400 events the star was out of the window for 10 s or more of its last
  // 40 s); these get no credit outside the window
  for (let i = land.i, next = T[land.i]; i >= 0 && T[i] >= T[land.i] - LATE.secs; i--) {
    if (T[i] <= next) { pts.push([X[i], Y[i], LATE.w, true]); next = T[i] - LATE.every; }
  }
  // a swing seen nearly edge-on shows as a hairpin, the star turning back on itself: the sharpest turn on screen
  // between neighbouring points of the swing and spiral, where the window shows it, counts against the view
  let hairpin = 0, prev = null, prevA = null;
  for (const [x, y, wt] of pts) {
    const a = view.angles(v3.add(v3.mul(o.e1, x), v3.mul(o.e2, y)));
    if (wt >= 2 && prevA && a.inWindow) {
      const d = [a.yaw - prevA.yaw, a.pitch - prevA.pitch];
      if (prev && Math.hypot(...d) > 0.05) hairpin = Math.max(hairpin, Math.abs(Math.atan2(prev[0] * d[1] - prev[1] * d[0], prev[0] * d[0] + prev[1] * d[1])) / DEG);
      prev = Math.hypot(...d) > 0.05 ? d : prev;
    } else if (!a.inWindow) prev = null;
    prevA = a;
  }
  // the way in moving away from the hole on screen (AWAY)
  const hole = view.angles([0, 0, 0]);
  let away = 0, prevD = null;
  for (let i = 0, next = T[0]; i < T.length && TH[i] < 0; i++) {
    if (T[i] < next) continue;
    next = T[i] + AWAY.every;
    const a = view.angles(v3.add(v3.mul(o.e1, X[i]), v3.mul(o.e2, Y[i])));
    if (!a.inWindow && a.outBy > 6) { prevD = null; continue; }
    const d = Math.hypot(a.yaw - hole.yaw, a.pitch - hole.pitch);
    if (prevD !== null && d > prevD + 0.002) away += AWAY.every;   // (0.02 missed a slow drift from far off)
    prevD = d;
  }
  let nearCam = 1e9;
  for (const [x, y, wt, late] of pts) {
    const P = v3.add(v3.mul(o.e1, x), v3.mul(o.e2, y));
    nearCam = Math.min(nearCam, v3.len(v3.sub(P, view.cam)));
    const a = view.angles(P);
    total += wt;
    if (a.inWindow) inside += wt * (0.4 + 0.6 * smoothstep(0, EDGE, a.inset)); else if (!late) inside += wt * 0.4 * Math.max(0, 1 - a.outBy / 12);
    if (a.inHolo) holo += wt;
  }
  // a path seen exactly edge-on is a line, and one passing by the ship fills the window: avoid both
  const toCam = v3.norm(view.cam);
  const edge = Math.abs(v3.dot(o.n, toCam));
  return inside / total - 0.8 * holo / total - (edge < 0.2 ? 0.3 * (0.2 - edge) / 0.2 : 0) - 0.3 * smoothstep(70, 130, hairpin)
    - (nearCam < 32 ? (32 - nearCam) / 32 : 0) - AWAY.w * smoothstep(AWAY.from, AWAY.to, away);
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
// choreography shows (Phase 7), so a seed gives another orbit; 4: the approach APPROACH_EXTRA seconds longer; 5: one
// integrated path, caught and spiralling in (tde-spaghetti.js), so every seed's path is new; 6: the star's last 40 s
// scored by time and kept in the window (scoreOrbit, LATE), so a seed may get another orientation; 7: caught at
// periapsis and spiralling in over 0 to 5 orbits (tde-spaghetti.js), the debris released at the impact, and views
// where the star moves away from the hole on its way in avoided (AWAY)
export const GENERATOR_VERSION = 7;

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

/** The host's options (a showcase's choices, D89) as generate()'s options. encounter: before Phase 6 (full, partial,
 * giant), still read so a saved showcase regenerates the same. */
export function hostOptions(ev) {
  const o = { massMode: 'big', jets: ev.jets || 'auto' };
  if (ev.encounter === 'full') { o.partial = false; o.giant = false; }
  else if (ev.encounter === 'partial') { o.partial = true; o.giant = false; }
  else if (ev.encounter === 'giant') o.giant = true;
  if (ev.star && STAR_TYPES.some((t) => t.name === ev.star)) o.type = ev.star;
  if (ev.flare === 'faint') o.partial = true; else if (ev.flare === 'bright') o.partial = false;
  if (ev.afterglow === 'short' || ev.afterglow === 'long') o.afterglow = ev.afterglow;
  if (ev.blast === 'normal' || ev.blast === 'big') o.blast = ev.blast;
  if (['left', 'right', 'above', 'below'].includes(ev.from)) o.from = ev.from;
  return o;
}

/** The event's stage at event time tau (seconds): lead (before the star, tau < 0), A anomaly, B encounter, C disruption, D flare, E jets, F afterglow. */
export function stageAt(p, tau) {
  const j = p.jet;
  if (tau < 0) return 'lead';
  if (tau < 45) return 'A';
  if (tau < p.tauP - 15) return 'B';
  if (tau < p.tRel + p.fallbackDelay) return 'C';
  if (tau >= afterglowFrom(p)) return 'F';
  return j && tau >= j.start ? 'E' : 'D';
}

/** Event time when the afterglow starts: from here on the event runs on while the desktop is hidden (D84). */
export function afterglowFrom(p) { return p.jet ? p.jet.start + 40 : p.flarePeakAt + 30; }

/** One line for the log and the settings window. */
export function summarize(p) {
  return `${p.star.m.toFixed(1)} Msun ${p.star.giant ? 'red giant' : p.star.type === 'WR' ? 'Wolf-Rayet star' : `${p.star.type} star`} (${Math.round(p.star.T)} K), `
    + `from the ${p.orbit.from === 'above' ? 'top' : p.orbit.from === 'below' ? 'bottom' : p.orbit.from}, ${p.partial ? 'fainter' : 'bright'} flare, jets ${p.jet ? p.jet.mode : 'none'}, afterglow ${(p.afterglow / 60).toFixed(1)} min`;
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
