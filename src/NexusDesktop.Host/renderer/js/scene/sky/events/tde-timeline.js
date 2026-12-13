// Event time -> shader state (D85/D87, from the Phase 2 prototype). Everything is a function of event time tau and the generated parameters:
// no state carries over between frames except the debris solver's warm start, so any moment can be shown directly.
import { parabola, smoothstep, v3, blackbody, MU } from './tde-generator.js';
import { kepler, MAP, MAP_WARP } from './tde-debris.js';

const clamp = (x, a, b) => Math.min(b, Math.max(a, x));

/** The flare response: the disc follows the fallback rate with a lag (lagged once per event). */
export function prepare(p) {
  const n = Math.ceil(p.end) + 2, resp = new Float32Array(n);
  for (let i = 1; i < n; i++) resp[i] = resp[i - 1] + ((p.mdot[i] || 0) - resp[i - 1]) / 22;
  let peak = 0, peakAt = 0;
  for (let i = 0; i < n; i++) if (resp[i] > peak) { peak = resp[i]; peakAt = i; }
  // the tail: t^-5/3, stretched to reach 6 % at the end of the afterglow, then a last fade to nothing
  const span = Math.max(60, p.end - peakAt), tc = span / (Math.pow(0.06, -0.6) - 1);
  for (let i = 0; i < n; i++) {
    resp[i] /= peak || 1;
    if (i > peakAt) resp[i] = Math.max(resp[i], Math.pow(1 + (i - peakAt) / tc, -5 / 3));
    resp[i] *= 1 - smoothstep(p.end - 90, p.end, i);
  }
  p.resp = resp;
  // injection blobs: while debris returns, a new blob every few seconds at alternating crossing points
  const blobs = [];
  let tau = p.tauP + p.fallbackDelay - 4, gap = 7, i = 0;
  while (blobs.length < 8 && tau < p.end) {
    const at = p.inj[i % p.inj.length];
    const amp = 1.6 * p.flarePeak * (p.mdot[Math.floor(tau)] || 0) * at.weight;
    if (amp > 0.02) blobs.push({ r: at.r, phi: at.phi + (i % 3 - 1) * 0.15, t0: tau, amp, wr: 0.7 + 0.25 * (i % 3), wphi: 0.3, spread: 0.008, inward: 0.035 });
    tau += gap; gap *= 1.35; i++;
  }
  p.blobs = blobs;
  const bb = blackbody(9000 + 14000 * p.flareHeat), warmWhite = [1, 0.95, 0.88];
  p.hot = warmWhite.map((w, i) => w + (bb[i] - w) * 0.35 * p.flareHeat);   // white-hot, bluish only when hottest
  return p;
}
const at = (arr, tau) => { const i = Math.floor(clamp(tau, 0, arr.length - 2)), f = clamp(tau, 0, arr.length - 2) - i; return arr[i] * (1 - f) + arr[i + 1] * f; };

function starPos(p, tau) {
  const s = parabola(p.rp, (tau - p.tauP) / p.k);
  const o = p.orbit;
  return { P: v3.add(v3.mul(o.e1, s.x), v3.mul(o.e2, s.y)), r: s.r };
}

/**
 * Writes the uniforms (the sky's and the event's, in u) for event time tau. presence (0..1) scales the whole event:
 * 0 draws exactly the sky's own look, so an event that starts drawing mid-way (after a reload) can fade in (D87).
 */
export function apply(u, p, tau, debrisTexture, pixelAngle, presence = 1) {
  u.uEvT.value = tau;
  const dt = tau - p.tauP;
  // the last 90 s: whatever is still out there (a surviving star, the debris) fades away, so the event ends on exactly
  // the sky it started from and the switch back to the sky's own shader shows nothing (D87)
  const endFade = 1 - smoothstep(p.end - 90, p.end, tau);

  // ---- star body
  const { P, r } = starPos(p, tau);
  const P2 = starPos(p, tau + 0.05).P;
  const vel = v3.norm(v3.sub(P2, P)), radial = v3.norm(P);
  const R = p.star.drawnRadius;
  // elongation a/b from the tidal strength (rt/r)^3, saturating (a stretched star is no longer in equilibrium)
  const tidal = (x) => 1 + 4 * (1 - Math.exp(-0.5 * x));
  let E;
  if (dt < 0) E = tidal(Math.pow(p.rt / Math.max(r, p.rp), 3));
  else {
    const Ep = tidal(Math.pow(p.beta, 3));
    E = p.partial ? Math.max(1.15, Ep * Math.exp(-dt / 25) + 1.15 * (1 - Math.exp(-dt / 25))) : Ep + 0.9 * dt * p.stripped;
  }
  E = clamp(E, 1, 14);
  let axis = radial;
  if (dt > 0) {
    // after periapsis the body is the head of the stream: its long axis is the line through the debris on either side
    // (two of the debris particles, at x = -0.6 and +0.6 across the star, propagated the same way as the map)
    const tp = dt / p.k, end = (x) => {
      const r0 = p.rp + x * R * 1.6, v0 = Math.sqrt(Math.max(1e-6, 2 * (x * p.dE + MU / r0)));
      const [qx, qy] = kepler(r0, 0, 0, v0, tp);
      return v3.add(v3.mul(p.orbit.e1, qx), v3.mul(p.orbit.e2, qy));
    };
    const d = v3.sub(end(0.6), end(-0.6));
    if (v3.len(d) > 1e-4) axis = v3.norm(d);
  }
  const core = p.partial ? Math.cbrt(Math.max(0.15, 1 - p.stripped)) : 1;
  const coreK = dt < 0 ? 1 : 1 - (1 - core) * smoothstep(0, 20, dt);
  let A = R * coreK * Math.pow(E, 2 / 3), B = R * coreK * Math.pow(E, -1 / 3);
  // fully disrupted: the body thins into the stream and is gone ~25 s after periapsis
  const fade = p.partial ? 1 : 1 - smoothstep(4, 26, dt);
  // tidal heating near periapsis; the first seconds: no brighter than a bright background star
  const heat = 1 + 0.9 * Math.exp(-((dt / 9) ** 2)) * Math.min(p.beta, 2);
  let bright = p.star.surface * heat * fade * endFade * presence * smoothstep(0, 12, tau);
  // never smaller than a pixel: grow it and dim it by the area (keeps the star from shimmering when far)
  const dist = v3.len(v3.sub(P, u.uCamLocal.value.toArray()));
  const minR = 0.7 * pixelAngle * dist;
  if (B < minR) { const k = minR / B; bright /= k * k; A *= k; B *= k; }
  u.uStarOn.value = fade > 0.01 && endFade * presence > 0.001 ? 1 : 0;
  u.uStarPos.value.fromArray(P); u.uStarAxis.value.fromArray(axis);
  u.uStarA.value = A; u.uStarB.value = B;
  u.uStarCol.value.fromArray(p.star.colour).multiplyScalar(bright);
  u.uStarSeed.value = (p.seed % 997) * 0.37;

  // ---- debris sheet
  u.uDebOn.value = dt > 0 && endFade * presence > 0.001 ? 1 : 0;
  u.uDebFade.value = endFade * presence;
  u.uDebMap.value = debrisTexture;
  u.uMapRmax.value = MAP.rmax; u.uMapS.value = MAP.s; u.uMapWarp.value = MAP_WARP;
  u.uOrbN.value.fromArray(p.orbit.n); u.uOrbE1.value.fromArray(p.orbit.e1); u.uOrbE2.value.fromArray(p.orbit.e2);
  u.uDebGain.value = 1.4 * (0.6 + 0.4 * p.flarePeak);

  // ---- disc response
  const resp = at(p.resp, tau) * presence;
  u.uFlare.value = 2.4 * p.flarePeak * resp;
  u.uHeat.value = p.flareHeat * resp;
  u.uTurb.value = 1.1 * resp;
  u.uHotCol.value.fromArray(p.hot);
  u.uCapK.value = 0.4 / (1 + 1.6 * resp * p.flarePeak);
  for (let i = 0; i < 8; i++) {
    const b = p.blobs[i];
    if (b) { u.uBlobA.value[i].set(b.r, b.phi, b.t0, b.amp * presence); u.uBlobB.value[i].set(b.wr, b.wphi, b.spread, b.inward); }
    else u.uBlobA.value[i].set(0, 0, 0, 0);
  }

  // ---- jets
  const j = p.jet;
  if (j && tau > j.start) {
    const age = tau - j.start;
    u.uJetOn.value = 1;
    u.uJetAxis.value.fromArray(j.axis);
    const len = Math.min(600, 6 + age * j.speed * (1 + age / 60));
    // the side pointing towards the ship stops well short of it (a jet passing beside the ship fills the window
    // with a wide, close sheath); the cap is 55 % of the distance to the ship along the axis
    const camL = u.uCamLocal.value.toArray(), along = v3.dot(j.axis, camL);
    const cap = (s) => s * along > 0.35 * v3.len(camL) ? Math.max(12, 0.55 * Math.abs(along)) : 600;
    u.uJetLenP.value = Math.min(len, cap(1)); u.uJetLenN.value = Math.min(len, cap(-1));
    u.uJetW.value = j.width; u.uJetOpen.value = j.open; u.uJetGamma.value = j.gamma;
    const decay = Math.pow(clamp(resp / Math.max(0.05, at(p.resp, j.start)), 0, 1.2), 0.8);
    u.uJetPow.value = j.power * smoothstep(0, 10, age) * decay * (1 - smoothstep(j.life * 0.6, j.life, age)) * presence;
    u.uJetKnot.value = tau * j.speed * 0.16;
    // Doppler factors of the two sides as seen from the ship; real beaming (delta^2.5) would hide a sideways jet,
    // so the ratio is kept at a gentler power and the brighter side is held at full strength
    const c = v3.norm(u.uCamLocal.value.toArray()), cosA = v3.dot(j.axis, c), beta = Math.sqrt(1 - 1 / (j.gamma * j.gamma));
    const dP = 1 / (j.gamma * (1 - beta * cosA)), dN = 1 / (j.gamma * (1 + beta * cosA)), dm = Math.max(dP, dN);
    u.uJetBoostP.value = clamp(Math.pow(dP / dm, 1.2), 0.12, 1); u.uJetBoostN.value = clamp(Math.pow(dN / dm, 1.2), 0.12, 1);
  } else u.uJetOn.value = 0;

  return { r, E, resp };
}
