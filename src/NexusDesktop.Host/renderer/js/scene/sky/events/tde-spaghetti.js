// The disruption's choreography: the plunge (Phase 7, the user, 13.12.-14.12.; generator 5, section 5 of the 14.12.
// follow-ups). Pure JavaScript (node tests it).
//
// The star, round and whole, comes in on its own orbit with its own momentum, swings round the hole, is caught and
// spirals in, and detonates (BLAST in tde-timeline.js) where its path crosses the disc. One integrated path, not
// drawn curves joined together (before generator 5: a parabola, then a curve drawn to an injection point, the clock
// slowed near periapsis so the swing could be followed; that made stars slow down as they neared the hole, and some
// turned sharply or back on screen).
//   The physics: a pseudo-Newtonian (Paczynski-Wiita) potential, -GM / (r - Rs): like the real hole's, circular orbits
// inside 3 Rs (the disc's inner edge) are unstable, so a star that gets there plunges. The star comes in on a parabolic
// orbit (it falls from far away). From shortly before periapsis a drag (the disc and the debris it sheds dragging it;
// tidal dissipation) pulls its sideways speed towards f times the circular speed and damps any outward motion: it is
// caught, and spirals in, speeding up all the way. The drag's strength is set per event so the star turns `turn`
// degrees from periapsis before it plunges (and takes minT seconds at least): a spiral of about one turn.
//   Its pass is the physical one: fast for close passes (a few seconds), slow for far ones (a giant's, a minute).
// Angles in radians in the orbital plane (x towards periapsis, the star moving towards +y); radii in Rs; times in event
// seconds unless said. (Phase 7 compared three other endings; the user chose the plunge, D88, and the rest was removed
// in Phase 6, D89.)
import { smoothstep } from './tde-generator.js';

const MU = 0.5, DEG = Math.PI / 180;
const clamp = (x, a, b) => Math.min(b, Math.max(a, x));

/**
 * turn: the degrees it turns from periapsis to the plunge (drawn per event in this range); minT: event seconds from
 * periapsis to the plunge at least (a close pass can still be followed); f: the sideways speed the drag pulls towards,
 * times the circular; n: the drag's growth inwards, (rp / r)^n; kr: outward motion damped, times; on: degrees from
 * periapsis over which the drag comes on; rPlunge: where it has plunged (Rs; 3: the innermost stable orbit);
 * land: where it detonates, the first crossing of the disc's plane at least `after` degrees and minT seconds past
 * periapsis, between r0 and r1 (inside the disc); step: the integration step, times the local orbital time.
 */
export const SPAG = { turn: [260, 340], minT: 11, f: 0.75, n: 1, kr: 1, on: [-60, 10], rPlunge: 3, step: 0.005,
  land: { after: 60, minT: 7, r0: 3.0, r1: 11 } };

function accel(x, y, vx, vy, th, s, rp, o) {
  const r = Math.hypot(x, y), g = -MU / ((r - 1) * (r - 1) * r);
  let ax = g * x, ay = g * y;
  if (s > 0) {
    const w = s * smoothstep(o.on[0] * DEG, o.on[1] * DEG, th) * Math.pow(rp / r, o.n);
    const tx = -y / r, ty = x / r, vt = vx * tx + vy * ty, vr = (vx * x + vy * y) / r;
    const vc = Math.sqrt(MU * r) / (r - 1);   // circular speed
    const at = -w * (vt - o.f * vc), ar = -w * o.kr * Math.max(0, vr);
    ax += at * tx + ar * x / r; ay += at * ty + ar * y / r;
  }
  return [ax, ay];
}
/** RK4 from state [x, y, vx, vy, t (Rs/c), theta (unwrapped)] with drag s, until stop(state); rec gets every state. */
function integrate(S, s, rp, o, dir, stop, rec) {
  let [x, y, vx, vy, t, th] = S;
  for (let i = 0; i < 100000; i++) {
    const r = Math.hypot(x, y), h = dir * o.step * Math.sqrt((r - 1) ** 3 / MU);
    const f = (X, Y, VX, VY) => accel(X, Y, VX, VY, th, s, rp, o);
    const [a1x, a1y] = f(x, y, vx, vy);
    const [a2x, a2y] = f(x + vx * h / 2, y + vy * h / 2, vx + a1x * h / 2, vy + a1y * h / 2);
    const [a3x, a3y] = f(x + (vx + a1x * h / 2) * h / 2, y + (vy + a1y * h / 2) * h / 2, vx + a2x * h / 2, vy + a2y * h / 2);
    const [a4x, a4y] = f(x + (vx + a2x * h / 2) * h, y + (vy + a2y * h / 2) * h, vx + a3x * h, vy + a3y * h);
    const nx = x + h * vx + h * h * (a1x + a2x + a3x) / 6, ny = y + h * vy + h * h * (a1y + a2y + a3y) / 6;
    vx += h * (a1x + 2 * a2x + 2 * a3x + a4x) / 6; vy += h * (a1y + 2 * a2y + 2 * a3y + a4y) / 6;
    let d = Math.atan2(ny, nx) - Math.atan2(y, x); d -= 2 * Math.PI * Math.round(d / (2 * Math.PI));
    x = nx; y = ny; t += h; th += d;
    if (rec) rec.push(t, x, y, th);
    if (stop(x, y, t, th)) break;
  }
  return [x, y, vx, vy, t, th];
}

/**
 * The star's path for an encounter: periapsis rp (Rs), k (event seconds per Rs/c), tauP (event seconds from the start
 * to periapsis on its own orbit), turn (degrees, SPAG.turn). Returns { s (the drag), T, X, Y, TH (the table: event
 * time, position, angle), plungeAt (event seconds from periapsis) }.
 */
export function capturePath(rp, k, tauP, turn, o = SPAG) {
  const vp = Math.sqrt(2 * MU / (rp - 1));   // parabolic (it falls from far away)
  // back from periapsis to where it starts, on its own orbit (no drag)
  const S0 = integrate([rp, 0, 0, vp, 0, 0], 0, rp, o, -1, (x, y, t) => t <= -tauP / k, null);
  const plunged = (x, y) => Math.hypot(x, y) < o.rPlunge;
  const run = (s) => integrate(S0, s, rp, o, 1, (x, y, t) => plunged(x, y) || t > 3000 / k, null);
  // the drag: the least that makes it plunge within `turn` degrees (more drag, less turn); then less, if that is too
  // quick (minT)
  const bis = (tooLittle) => { let lo = 1e-4, hi = 2; for (let i = 0; i < 32; i++) { const m = Math.sqrt(lo * hi); if (tooLittle(m)) lo = m; else hi = m; } return hi; };
  let s = bis((s) => { const E = run(s); return !plunged(E[0], E[1]) || E[5] > turn * DEG; });
  if (run(s)[4] * k < o.minT) s = bis((s) => { const E = run(s); return !plunged(E[0], E[1]) || E[4] * k > o.minT; });
  const rec = [];
  const E = integrate(S0, s, rp, o, 1, (x, y, t) => Math.hypot(x, y) < 2.2 || t > 3000 / k, rec);
  const n = rec.length / 4, T = new Float64Array(n), X = new Float64Array(n), Y = new Float64Array(n), TH = new Float64Array(n);
  for (let i = 0; i < n; i++) { T[i] = k * rec[4 * i] + tauP; X[i] = rec[4 * i + 1]; Y[i] = rec[4 * i + 2]; TH[i] = rec[4 * i + 3]; }
  let plungeAt = T[n - 1] - tauP;
  for (let i = 0; i < n; i++) if (Math.hypot(X[i], Y[i]) < o.rPlunge && TH[i] > 0) { plungeAt = T[i] - tauP; break; }
  return { s, T, X, Y, TH, plungeAt, turnDone: E[5] / DEG };
}

/** Index of the last table entry at or before event time tau. */
function indexAt(path, tau) {
  const T = path.T;
  if (tau <= T[0]) return 0;
  if (tau >= T[T.length - 1]) return T.length - 1;
  let lo = 0, hi = T.length - 1;
  while (hi - lo > 1) { const mid = (lo + hi) >> 1; if (T[mid] <= tau) lo = mid; else hi = mid; }
  return lo;
}
/** Position on the path at event time tau: [x, y, theta]. */
export function pathAt(path, tau) {
  const i = indexAt(path, tau), j = Math.min(path.T.length - 1, i + 1);
  const f = j > i ? clamp((tau - path.T[i]) / (path.T[j] - path.T[i]), 0, 1) : 0;
  return [path.X[i] + (path.X[j] - path.X[i]) * f, path.Y[i] + (path.Y[j] - path.Y[i]) * f, path.TH[i] + (path.TH[j] - path.TH[i]) * f];
}

/**
 * Where it detonates, for an orbital plane (e1, e2 its axes, n its normal; the disc is the hole frame's y = 0 plane):
 * where its path crosses the line of nodes, the first time at least SPAG.land.after degrees and minT seconds past
 * periapsis, inside the disc (r0 - r1). Failing that, the last crossing before it plunges; failing that, the plunge.
 * Returns { t, r, phi (the disc's azimuth), i (table index), inDisc }.
 */
export function landing(path, orbit, tauP, o = SPAG) {
  let node = [-orbit.n[2], 0, orbit.n[0]];   // n x up: the line of nodes
  if (Math.hypot(node[0], node[2]) < 1e-3) node = orbit.e1;   // orbit in the disc's plane: anywhere is a crossing
  const nu = Math.atan2(node[0] * orbit.e2[0] + node[2] * orbit.e2[2], node[0] * orbit.e1[0] + node[2] * orbit.e1[2]);
  const L = o.land, { T, X, Y, TH } = path;
  let last = null;
  for (let i = 1; i < T.length; i++) {
    if (TH[i] < L.after * DEG) continue;
    const r = Math.hypot(X[i], Y[i]);
    if (r < o.rPlunge) break;
    // a crossing: theta passes nu + m pi
    if (Math.floor((TH[i] - nu) / Math.PI) === Math.floor((TH[i - 1] - nu) / Math.PI)) continue;
    const c = { t: T[i], r, i, inDisc: r >= L.r0 && r <= L.r1 };
    if (c.inDisc && T[i] - tauP >= L.minT) return finish(c);
    last = c;
  }
  if (!last) {
    let i = T.length - 1;
    while (i > 0 && Math.hypot(X[i], Y[i]) < o.rPlunge) i--;
    last = { t: T[i], r: Math.hypot(X[i], Y[i]), i, inDisc: false };
  }
  return finish(last);
  function finish(c) {
    const x = X[c.i], y = Y[c.i];
    const P = [orbit.e1[0] * x + orbit.e2[0] * y, 0, orbit.e1[2] * x + orbit.e2[2] * y];
    return { ...c, phi: Math.atan2(P[2], P[0]) };
  }
}

/** Works out the choreography for an event (call once; prepare() stores it as p.spag). */
export function choreograph(p, o = SPAG) {
  const path = p.path || capturePath(p.rp, p.k, p.tauP, p.turn ?? (o.turn[0] + o.turn[1]) / 2, o);
  const land = landing(path, p.orbit, p.tauP, o);
  // ta: where it nears the hole (50 degrees before periapsis), from where it heats up
  let ta = 1;
  for (let i = 0; i < path.T.length; i++) if (path.TH[i] >= -50 * DEG) { ta = Math.max(1, path.T[i]); break; }
  return { o, path, ta, tGone: land.t, plunge: true, land: { r: clamp(land.r, 3.6, 11), phi: land.phi, t: land.t, inDisc: land.inDisc } };
}

/** The star's position (orbital plane) at tau, on its path: [x, y, theta]. */
export function headPos(c, p, tau) {
  return pathAt(c.path, tau);
}
