// The disruption's choreography (Phase 7, the user, 13.12.): a gradual spaghettification over a short arc instead of
// the physical fly-by. Pure JavaScript (node tests it); the generator's event is not changed, so saved events stay valid.
//
// Physically the star whips round the hole in a few seconds of this compressed timeline and its debris, on its own
// orbits, wraps all the way round the hole over minutes. Here instead:
//   1. The star follows its path in as before until its angular speed has grown to arc/shed; from there it keeps that
//      speed (no whip): it swings through `arc` degrees in `shed` seconds, stretching along its path and shedding
//      a stream that falls behind it.
//   2. At the end of the arc the last of it is torn apart (the breakup flash); a partial disruption's core survives
//      and leaves along its own path. With SPAG.ride (the default) a full disruption's star instead rides the head of
//      its stream down to the disc, still shedding, and is gone in the flash as it enters the disc.
//   3. The stream runs on along the path, which curls inwards and lands on the disc where the orbit crosses it (at one
//      of the generator's injection points, where a blob lights up as it lands): it speeds up as it falls, glows
//      hotter and splays out over the disc, the tail landing as the generator's flare begins.
// Angles in radians from periapsis, in the orbital plane (x towards periapsis); radii in Rs; times in event seconds.
import { smoothstep } from './tde-generator.js';

const DEG = Math.PI / 180;
const clamp = (x, a, b) => Math.min(b, Math.max(a, x));

/** arc: degrees the star swings through while shedding; shed: seconds; spiral: the preferred degrees of the fall (it
 * lands at the injection point that comes closest; 90-270 degrees); rIn: radius (Rs) it ends at without one; lag: how far behind (share of the swing) the stream's tail trails;
 * coreSpeed: degrees a second at most for a partial disruption's surviving core going past periapsis;
 * ending (the user, 13.12., three to compare): 'arc', torn apart in the flash at the end of the arc; 'ride', a full
 * disruption's star rides the head of its stream down to the disc, still shedding, and is gone in the flash as it
 * enters it; 'plunge', no stream and no stretching at all: the star itself goes the stream's way down to the disc and
 * detonates there (BLAST in tde-timeline.js), a partial disruption's too.
 * The plunge's path (plungeMotion): depart, degrees past periapsis where it leaves its orbit and curls in; dive, how
 * steeply it is still falling where it enters the disc (0: level); swing, seconds at least from periapsis to the impact
 * (a real orbit can take only a few: the clock then eases into a slow-down just before periapsis, plungeMotion). */
export const SPAG = { arc: 60, shed: 40, spiral: 150, rIn: 2.4, lag: 0.92, coreSpeed: 4, ending: 'plunge', depart: 25, dive: 0.8, swing: 8 };

/** The parabola's angle at event time tau (Barker's equation, as the generator's parabola()). */
function natAngle(p, tau) {
  const W = 1.5 * Math.sqrt(0.5 / (2 * p.rp ** 3)) * (tau - p.tauP) / p.k;
  const Y = Math.cbrt(W + Math.sqrt(W * W + 1));
  return 2 * Math.atan(Y - 1 / Y);
}
/** Event time at which the parabola reaches angle nu. */
function natTime(p, nu) {
  const D = Math.tan(nu / 2);
  return p.tauP + p.k * Math.sqrt(2 * p.rp ** 3 / 0.5) * (D + D * D * D / 3);
}
const parR = (p, nu) => 2 * p.rp / (1 + Math.cos(nu));

/** Works out the choreography for an event (call once; prepare() stores it as p.spag). */
export function choreograph(p, o = SPAG) {
  const w = o.arc * DEG / o.shed;
  // the start: where the star's own angular speed has grown to w
  let ta = p.tauP;
  for (let t = p.tauP; t > 1; t -= 0.1) {
    if ((natAngle(p, t + 0.05) - natAngle(p, t - 0.05)) / 0.1 <= w) { ta = t; break; }
  }
  const plunging = o.ending === 'plunge';
  let phiA = natAngle(p, ta), tb = ta + o.shed;
  // plunging: it leaves its orbit a little past periapsis (no shedding arc)
  const phiB = plunging ? o.depart * DEG : Math.min(phiA + o.arc * DEG, 110 * DEG);
  const rB = parR(p, phiB);
  // the landing: the stream ends where it meets the disc, at one of the generator's two injection points (on the line
  // of nodes, where the orbital plane crosses the disc; 180 degrees apart), so the disc lights up where it lands: the
  // one whose fall comes closest to `spiral` degrees (one is always 90-270 degrees on). With no injection point: after
  // `spiral` degrees at rIn.
  let span = o.spiral * DEG, rIn = o.rIn, land = null;
  const e1 = p.orbit.e1, e2 = p.orbit.e2;
  for (const inj of p.inj || []) {
    const nd = [Math.cos(inj.phi), 0, Math.sin(inj.phi)];
    let nu = Math.atan2(nd[0] * e2[0] + nd[2] * e2[2], nd[0] * e1[0] + nd[2] * e1[2]);
    while (nu < phiB + 90 * DEG) nu += 2 * Math.PI;
    if (nu - phiB > 270 * DEG) continue;
    if (land && Math.abs(nu - phiB - o.spiral * DEG) >= Math.abs(span - o.spiral * DEG)) continue;
    span = nu - phiB;
    rIn = clamp(inj.r, 3.6, Math.max(3.6, rB * 0.75));   // inside the arc's end, outside the disc's inner edge
    land = { r: rIn, phi: inj.phi };
  }
  // the fall: from the parabola at phiB, curling in to rIn over span, with no kink where it leaves the parabola
  // (a cubic Hermite in the angle: the parabola's slope at the start; level at the end, or plunging still diving)
  const slope = rB * rB * Math.sin(phiB) / (2 * p.rp);   // dr/dnu of the parabola
  const m0 = slope * span / Math.max(0.1, rB - rIn), m1 = plunging ? -o.dive : 0;
  const pathR = (phi) => {
    if (phi <= phiB) return parR(p, phi);
    const u = Math.min(1, (phi - phiB) / span);
    const f = (2 * u ** 3 - 3 * u * u + 1) + (u ** 3 - 2 * u * u + u) * m0 + (u ** 3 - u * u) * m1;
    return rIn + (rB - rIn) * Math.max(0, f);
  };
  // travel time along the path once the star is gone: angular speed w on the arc, growing as r^-1.5 as it falls
  const phiT0 = phiB - o.lag * o.arc * DEG - 0.05, phiEnd = phiB + span, N = 2048, T = new Float64Array(N + 1);
  const dphi = (phiEnd - phiT0) / N;
  for (let i = 1; i <= N; i++) {
    const ph = phiT0 + (i - 0.5) * dphi, om = ph <= phiB ? w : w * Math.pow(rB / Math.max(rIn, pathR(ph)), 1.5);
    T[i] = T[i - 1] + dphi / om;
  }
  const Tat = (phi) => { const x = clamp((phi - phiT0) / dphi, 0, N), i = Math.min(N - 1, Math.floor(x)); return T[i] + (T[i + 1] - T[i]) * (x - i); };
  const phiAt = (t) => {
    if (t <= 0) return phiT0;
    if (t >= T[N]) return phiEnd;
    let lo = 0, hi = N;
    while (hi - lo > 1) { const mid = (lo + hi) >> 1; if (T[mid] < t) lo = mid; else hi = mid; }
    return phiT0 + (lo + (t - T[lo]) / (T[hi] - T[lo])) * dphi;
  };
  // the drain speeds up as a whole too (a clock running faster), so the tail is in within `drain` seconds
  // the tail goes in as the generator's flare begins (its first blob, fallbackDelay - 4 s after periapsis), 20-60 s
  const need = Tat(phiEnd) - Tat(phiB - o.lag * o.arc * DEG), D = clamp(p.tauP + p.fallbackDelay - 4 - tb, 20, 60);
  const Ta = need > D ? D * D / (2 * (need - D)) : Infinity;
  const drainClock = (s) => s + s * s / (2 * Ta);
  if (land) {   // when the stream's head lands (its drain clock has run the head's way to the end)
    const need0 = Tat(phiEnd) - Tat(phiB);
    land.t = tb + (Ta === Infinity ? need0 : Ta * (Math.sqrt(1 + 2 * need0 / Ta) - 1));
  }
  // a partial disruption's core: on along its own parabola, but no faster than `coreSpeed` degrees a second (its
  // natural whip past periapsis would take it across the sky in a few seconds), easing up to that from the arc's speed;
  // where its natural speed falls below that again, on the way out, it is back on its natural motion
  let core = null;
  if (p.partial) {
    const h = Math.sqrt(p.rp), wNat = (phi) => h / parR(p, phi) ** 2 / p.k;   // parabola: h = sqrt(GM 2 rp), GM 0.5
    const wMax = o.coreSpeed * DEG, ang = [phiB], dtc = 0.1;
    let phi = phiB, t = 0;
    while (phi < 170 * DEG && ang.length < 20000) {
      const cap = w + (wMax - w) * smoothstep(0, 4, t);
      if (phi > 0 && wNat(phi) <= cap) break;   // past periapsis and slowing down: natural from here
      phi += Math.min(wNat(phi), cap) * dtc; t += dtc; ang.push(phi);
    }
    core = { ang, dtc, offset: tb + t - natTime(p, phi) };
  }
  // plunging: its own motion along the path, which sets when it arrives (and the arc's times: tb as it leaves its orbit)
  let motion = null;
  if (plunging && land) {
    motion = plungeMotion(p, o, pathR, phiB, phiEnd, rIn);
    land.t = motion.at(phiEnd); tb = motion.at(phiB);
    ta = Math.max(1, motion.at(Math.max(motion.phi0, -50 * DEG))); phiA = headPhi(motion, ta);
  }
  // when the star is gone: at the arc's end, or (ride, plunge) as it enters the disc where the stream's head lands
  const plunge = !!motion, ride = plunge || !!(o.ending === 'ride' && !p.partial && land);
  const tGone = ride ? land.t : tb;
  return { o, w, ta, tb, tGone, ride, plunge, motion, phiA, phiB, phiEnd, rB, rIn, land, pathR, Tat, phiAt, drainClock, core, drain: D, from: ta, until: tb + D + 2 };
}

/**
 * The plunge's motion along pathR from where the star is at tau = 0 (its own orbit) to phiEnd, by the vis-viva law
 * v^2 = GM (2 / r - 1 / a) in event seconds (through p.k): on its orbit 1 / a = 0 (it falls from far away); once it has
 * left the orbit at phiB and curls in, it loses energy as a captured body does, 1 / a growing to 1 / rIn, so it enters
 * the disc at the speed of a circular orbit there. Real orbits swing round the hole in a few seconds: if its swing from
 * periapsis to the impact takes less than SPAG.swing seconds, the clock eases into a slow-down from 40 degrees before
 * periapsis (found by bisection; 1 = none), so the finale can be followed. Returns the time table over the angle and at(phi).
 */
function plungeMotion(p, o, pathR, phiB, phiEnd, rIn) {
  const phi0 = natAngle(p, 0), N = 4096, dph = (phiEnd - phi0) / N;
  const dt = new Float64Array(N), ramp = new Float64Array(N);   // natural seconds per step; how much of the slow-down
  for (let i = 0; i < N; i++) {
    const ph = phi0 + (i + 0.5) * dph, r = pathR(ph), dr = (pathR(ph + 1e-4) - pathR(ph - 1e-4)) / 2e-4;
    const inv = ph <= phiB ? 0 : smoothstep(0, 1, (ph - phiB) / (phiEnd - phiB)) / rIn;   // 1 / a
    const v = Math.sqrt(0.5 * Math.max(1e-6, 2 / r - inv)) / p.k;                         // GM 0.5, Rs per event second
    dt[i] = Math.sqrt(r * r + dr * dr) * dph / v;
    ramp[i] = smoothstep(-40 * DEG, 0, ph);
  }
  const i0 = clamp(Math.round(-phi0 / dph), 0, N);   // periapsis
  const swingAt = (slow) => { let t = 0; for (let i = i0; i < N; i++) t += dt[i] * (1 + (slow - 1) * ramp[i]); return t; };
  let slow = 1;
  if (swingAt(1) < o.swing) {
    let lo = 1, hi = 50;   // swingAt grows with slow
    for (let it = 0; it < 50 && hi - lo > 1e-6; it++) { const mid = (lo + hi) / 2; if (swingAt(mid) < o.swing) lo = mid; else hi = mid; }
    slow = (lo + hi) / 2;
  }
  const T = new Float64Array(N + 1);
  for (let i = 0; i < N; i++) T[i + 1] = T[i] + dt[i] * (1 + (slow - 1) * ramp[i]);
  const at = (phi) => { const x = clamp((phi - phi0) / dph, 0, N), i = Math.min(N - 1, Math.floor(x)); return T[i] + (T[i + 1] - T[i]) * (x - i); };
  return { phi0, dph, N, T, slow, swing0: swingAt(1), at };
}
/** The plunge's angle at tau (from its time table). */
function headPhi(m, tau) {
  const T = m.T;
  if (tau <= 0) return m.phi0;
  if (tau >= T[m.N]) return m.phi0 + m.N * m.dph;
  let lo = 0, hi = m.N;
  while (hi - lo > 1) { const mid = (lo + hi) >> 1; if (T[mid] < tau) lo = mid; else hi = mid; }
  return m.phi0 + (lo + (tau - T[lo]) / (T[hi] - T[lo])) * m.dph;
}

/** The share of the star shed into the stream at tau (0..1; a partial disruption sheds only its stripped share);
 * riding down to the disc, it keeps shedding until it is gone. */
export function shedAt(c, p, tau) {
  if (c.plunge) return 0;   // nothing shed: it goes in whole
  const s = clamp((tau - c.ta) / (c.tGone - c.ta), 0, 1);
  return (p.partial ? Math.max(0.12, p.stripped) : 1) * Math.pow(smoothstep(0, 1, s), 0.85);
}

/** The star's angle on its path at tau. */
export function headAngle(c, p, tau) {
  if (c.plunge) return headPhi(c.motion, tau);   // its own motion, from the start
  if (tau <= c.ta) return natAngle(p, tau);
  if (tau > c.tb && c.ride) return streamAngle(c, p, tau, 0)[0];   // at the head of its stream, falling in
  if (tau <= c.tb || !p.partial) return c.phiA + c.w * (tau - c.ta);
  // the surviving core: its capped pace past periapsis, then its natural motion
  const { ang, dtc, offset } = c.core, x = (tau - c.tb) / dtc;
  if (x < ang.length - 1) { const i = Math.floor(x); return ang[i] + (ang[i + 1] - ang[i]) * (x - i); }
  return natAngle(p, tau - offset);
}

/** The star's position (orbital plane) at tau; on the shedding arc and after, on the path (a partial core: its parabola). */
export function headPos(c, p, tau) {
  const phi = headAngle(c, p, tau), r = tau > c.tb && p.partial && !c.ride ? parR(p, phi) : c.pathR(phi);
  return [r * Math.cos(phi), r * Math.sin(phi), phi];
}

/**
 * Angle along the path of the stream's point m (0 = the front, next to the star; 1 = the tail) at tau, and how far
 * it has fallen in (0 on the arc .. 1 at the end of the fall). null before the shedding starts.
 */
export function streamAngle(c, p, tau, m) {
  if (tau <= c.ta) return null;
  if (tau <= c.tb) {
    const ph = c.phiA + c.w * (tau - c.ta), L = c.o.lag * (ph - c.phiA);
    return [ph - m * L, 0];
  }
  const phi0 = c.phiB - m * c.o.lag * c.o.arc * DEG;
  const phi = c.phiAt(c.Tat(phi0) + c.drainClock(tau - c.tb));
  return [phi, Math.max(0, (phi - c.phiB) / (c.phiEnd - c.phiB))];
}
