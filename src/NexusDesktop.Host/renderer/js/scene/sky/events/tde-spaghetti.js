// The disruption's choreography: the plunge (Phase 7, the user, 13.12.-14.12.; generator 5, section 5 of the 14.12.
// follow-ups). Pure JavaScript (node tests it).
//
// The star, round and whole, comes in on its own orbit with its own momentum, swings round the hole, is caught and
// spirals in, and detonates (BLAST in tde-timeline.js) where its path crosses the disc. One integrated path, not
// drawn curves joined together (before generator 5: a parabola, then a curve drawn to an injection point, the clock
// slowed near periapsis so the swing could be followed; that made stars slow down as they neared the hole, and some
// turned sharply or back on screen).
//   The way in is physics: a pseudo-Newtonian (Paczynski-Wiita) potential, -GM / (r - Rs), and a parabolic orbit
// (it falls from far away), speeding up all the way to periapsis. From periapsis it is caught and spirals in (generator
// 7, 16.12.): a random 0 to 5 orbits (the user: "anywhere between 0 and even 5 orbits ... as long as it keeps
// accelerating always when orbiting close"), its distance only ever falling and its speed only ever rising, until it
// plunges at 3 Rs (the innermost stable orbit). Until generator 7 a drag caught it, set so it plunged within about a
// turn; measured, the star swung back out by 3-5 Rs after periapsis and lost half its speed doing so (39 Rs and 87 %
// for five orbits), so the spiral is now laid out directly: its radius falls as 1 - u^SPIRAL.pr of the way round, from
// periapsis (where the parabola's radius is level too, so the two join without a kink) to the plunge; its speed rises
// from the parabola's at periapsis (same speed, and the parabola's is not changing there either) by u^SPIRAL.pv to the
// circular speed at the plunge or more, so the angular speed, speed over radius, rises all the way.
//   Its pass is the physical one: fast for close passes (a few seconds), slow for far ones (a giant's, a minute).
// Angles in radians in the orbital plane (x towards periapsis, the star moving towards +y); radii in Rs; times in event
// seconds unless said. (Phase 7 compared three other endings; the user chose the plunge, D88, and the rest was removed
// in Phase 6, D89.)
import { smoothstep } from './tde-generator.js';

const MU = 0.5, DEG = Math.PI / 180;
const clamp = (x, a, b) => Math.min(b, Math.max(a, x));

/**
 * orbits: how many whole orbits it makes past periapsis before the plunge (drawn per event in this range, generator),
 * scaled down by `far` for a far pass (from 1 at far[0] Rs to far[2] at far[1]: a circle 20-40 Rs wide does not fit
 * the low window from any side, measured: in 18 of 300 events the star was out of it for 10 s or more of its last 40);
 * swing: the degrees it turns past periapsis besides them (with 0 orbits: swings round past periapsis and in); pr, pv:
 * the spiral's radius and speed curves (above; pr falls to prFar for a far pass, so it comes in sooner); vUp: the speed at the plunge at least this times that at periapsis;
 * maxT, minT: event seconds from periapsis to the plunge at most (fewer orbits for a far, slow pass) and at least (more
 * for a close, fast one: it can still be followed; its speed cannot be lowered, it may only rise); rPlunge: where it has
 * plunged (Rs); land: where it detonates (landing): its last crossing of the disc's plane at least minT seconds past
 * periapsis, between r0 and r1 if that is within `before` degrees of the plunge, else between rIn (the disc's inner
 * edge) and r1; step: the integration step on the way
 * in, times the local orbital time; dth: the spiral's table step (degrees).
 */
export const SPIRAL = { orbits: [0, 5], far: [10, 24, 0.2], swing: 250, pr: 2.2, prFar: 1.3, pv: 1.4, vUp: 1.35, maxT: 75, minT: 11, rPlunge: 3, step: 0.005, dth: 0.5,
  land: { before: 540, minT: 7, r0: 3.6, rIn: 3.05, r1: 11 } };
/** The old name, kept for the test pages (trail.js, lineup.js) */
export const SPAG = SPIRAL;

function accel(x, y) {
  const r = Math.hypot(x, y), g = -MU / ((r - 1) * (r - 1) * r);
  return [g * x, g * y];
}
/** RK4 from state [x, y, vx, vy, t (Rs/c), theta (unwrapped)] until stop(state); rec gets every state. */
function integrate(S, o, dir, stop, rec) {
  let [x, y, vx, vy, t, th] = S;
  for (let i = 0; i < 100000; i++) {
    const r = Math.hypot(x, y), h = dir * o.step * Math.sqrt((r - 1) ** 3 / MU);
    const [a1x, a1y] = accel(x, y);
    const [a2x, a2y] = accel(x + vx * h / 2, y + vy * h / 2);
    const [a3x, a3y] = accel(x + (vx + a1x * h / 2) * h / 2, y + (vy + a1y * h / 2) * h / 2);
    const [a4x, a4y] = accel(x + (vx + a2x * h / 2) * h, y + (vy + a2y * h / 2) * h);
    const nx = x + h * vx + h * h * (a1x + a2x + a3x) / 6, ny = y + h * vy + h * h * (a1y + a2y + a3y) / 6;
    vx += h * (a1x + 2 * a2x + 2 * a3x + a4x) / 6; vy += h * (a1y + 2 * a2y + 2 * a3y + a4y) / 6;
    let d = Math.atan2(ny, nx) - Math.atan2(y, x); d -= 2 * Math.PI * Math.round(d / (2 * Math.PI));
    x = nx; y = ny; t += h; th += d;
    if (rec) rec.push(t, x, y, th);
    if (stop(x, y, t, th)) break;
  }
  return [x, y, vx, vy, t, th];
}

/** The spiral's radius and speed u of the way round (u > 1: past the plunge, on in). */
const spiralPr = (rp, o) => o.pr + (o.prFar - o.pr) * smoothstep(o.far[0], o.far[1], rp);
const spiralR = (rp, u, o) => o.rPlunge + (rp - o.rPlunge) * (1 - Math.pow(u, spiralPr(rp, o)));
const spiralV = (vp, vEnd, u, o) => vp + (vEnd - vp) * Math.pow(u, o.pv);

/** Event seconds from periapsis to the plunge for a spiral of `orbits` (the same sum spiralPath makes, coarser). */
function spiralTime(rp, k, orbits, o) {
  const thP = (o.swing + 360 * orbits) * DEG, vp = Math.sqrt(2 * MU / (rp - 1)), vEnd = Math.max(o.vUp * vp, Math.sqrt(MU * o.rPlunge) / (o.rPlunge - 1));
  let t = 0; const n = 400;
  for (let i = 0; i < n; i++) {
    const u0 = i / n, u1 = (i + 1) / n, r0 = spiralR(rp, u0, o), r1 = spiralR(rp, u1, o), dth = thP / n;
    const ds = Math.hypot((r0 + r1) / 2 * dth, r1 - r0);
    t += ds / spiralV(vp, vEnd, (u0 + u1) / 2, o);
  }
  return t * k;
}

/**
 * The star's path for an encounter: periapsis rp (Rs), k (event seconds per Rs/c), tauP (event seconds from the start
 * to periapsis on its own orbit), orbits (SPIRAL.orbits; fewer if it would take longer than maxT). Returns { T, X, Y,
 * TH (the table: event time, position, angle), plungeAt (event seconds from periapsis), orbits (as made), thPlunge }.
 */
export function spiralPath(rp, k, tauP, orbits, o = SPIRAL) {
  const vp = Math.sqrt(2 * MU / (rp - 1));   // parabolic (it falls from far away)
  // the way in: back from periapsis to where it starts, then forward again on the same orbit, recorded
  const S0 = integrate([rp, 0, 0, vp, 0, 0], o, -1, (x, y, t) => t <= -tauP / k, null);
  const rec = [];
  integrate(S0, o, 1, (x, y, t, th) => th >= 0, rec);
  rec.length -= 4;   // the step past periapsis: the spiral starts there
  // the spiral: fewer orbits for a far pass, or if it would take too long; more if it would be over too soon
  orbits *= 1 + (o.far[2] - 1) * smoothstep(o.far[0], o.far[1], rp);
  while (orbits > 0 && spiralTime(rp, k, orbits, o) > o.maxT) orbits = Math.max(0, orbits - 0.25);
  while (orbits < o.orbits[1] && spiralTime(rp, k, orbits, o) < o.minT) orbits += 0.25;
  const thP = (o.swing + 360 * orbits) * DEG, vEnd = Math.max(o.vUp * vp, Math.sqrt(MU * o.rPlunge) / (o.rPlunge - 1));
  let t = 0, th = 0, r = rp;   // (the recorded clock is 0 at periapsis)
  rec.push(0, rp, 0, 0);
  const dth = o.dth * DEG;
  while (r > 2.2) {
    const th1 = th + dth, r1 = spiralR(rp, th1 / thP, o);
    const ds = Math.hypot((r + r1) / 2 * dth, r1 - r);
    t += ds / spiralV(vp, vEnd, (th + th1) / 2 / thP, o);
    th = th1; r = r1;
    rec.push(t, r * Math.cos(th), r * Math.sin(th), th);
  }
  const n = rec.length / 4, T = new Float64Array(n), X = new Float64Array(n), Y = new Float64Array(n), TH = new Float64Array(n);
  for (let i = 0; i < n; i++) { T[i] = k * rec[4 * i] + tauP; X[i] = rec[4 * i + 1]; Y[i] = rec[4 * i + 2]; TH[i] = rec[4 * i + 3]; }
  let plungeAt = T[n - 1] - tauP;
  for (let i = 0; i < n; i++) if (TH[i] > 0 && Math.hypot(X[i], Y[i]) < o.rPlunge) { plungeAt = T[i] - tauP; break; }
  return { T, X, Y, TH, plungeAt, orbits, thPlunge: thP };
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
 * where its path crosses the line of nodes for the last time before it plunges, on its last turns however many it
 * made (SPIRAL.land). Failing that, the last crossing before it plunges; failing that, the plunge.
 * Returns { t, r, phi (the disc's azimuth), i (table index), inDisc }.
 */
export function landing(path, orbit, tauP, o = SPIRAL) {
  let node = [-orbit.n[2], 0, orbit.n[0]];   // n x up: the line of nodes
  if (Math.hypot(node[0], node[2]) < 1e-3) node = orbit.e1;   // orbit in the disc's plane: anywhere is a crossing
  const nu = Math.atan2(node[0] * orbit.e2[0] + node[2] * orbit.e2[2], node[0] * orbit.e1[0] + node[2] * orbit.e1[2]);
  const L = o.land, { T, X, Y, TH } = path;
  let last = null, pref = null, any = null;
  for (let i = 1; i < T.length; i++) {
    if (TH[i] <= 0) continue;
    const r = Math.hypot(X[i], Y[i]);
    if (r < o.rPlunge) break;
    // a crossing: theta passes nu + m pi
    if (Math.floor((TH[i] - nu) / Math.PI) === Math.floor((TH[i - 1] - nu) / Math.PI)) continue;
    const c = { t: T[i], r, i, inDisc: r >= L.rIn && r <= L.r1 };
    if (c.inDisc && T[i] - tauP >= L.minT) { any = c; if (r >= L.r0 && TH[i] >= path.thPlunge - L.before * DEG) pref = c; }
    last = c;
  }
  if (pref || any) return finish(pref || any);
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
export function choreograph(p, o = SPIRAL) {
  const path = p.path || spiralPath(p.rp, p.k, p.tauP, p.orbits ?? 1, o);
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
