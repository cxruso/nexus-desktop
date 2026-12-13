// Event time -> shader state (D85/D87, from the Phase 2 prototype). Everything is a function of event time tau and the generated parameters:
// no state carries over between frames, so any moment can be shown directly.
import { parabola, smoothstep, v3, blackbody } from './tde-generator.js';
import { MAP, MAP_WARP } from './tde-debris.js';
import { choreograph, headPos, shedAt } from './tde-spaghetti.js';

const clamp = (x, a, b) => Math.min(b, Math.max(a, x));
const mixv = (a, b, k) => a.map((x, i) => x + (b[i] - x) * k);

/**
 * The breakup flash (Phase 7; the concept handoff's beat): as the last of the star is torn apart at the end of its
 * shedding arc it flares white-hot for a moment. In event seconds after that: rise in `attack`, hold `hold`, then settle (e-folding `settle`,
 * about a second to nearly nothing). gain: the star's brightness at the peak, times its own; size: how much the body
 * grows (negative: shrinks into a compact white-hot core, which reads as violent; a whole star turned white reads as a
 * flat egg); glowGain: the glow's brightness at the peak, times its own (lower than gain: with the full gain the glow
 * is a flat white ball); a partial disruption flashes by the share stripped.
 */
export const FLASH = { gain: 30, glowGain: 6, attack: 0.04, hold: 0.15, settle: 0.3, white: [1, 0.96, 0.82], size: -0.45 };
/**
 * The star's look (Phase 7): body, the brightness of its body (times the generator's surface brightness; below 1 so
 * the limb and surface show instead of one overexposed colour); glow, the corona's brightness (times the same), which
 * carries the star's glare instead.
 */
export const STAR = { body: 0.13, glow: 0.05, bodyMax: 0.9, lit: 0.6 };   // body: 0.07 until the look pass (13.12.): limb darkening and granulation now carry the shape
/**
 * The detonation (SPAG.ending 'plunge'): as the star enters the disc it ignites (brighter and whiter over its last
 * `ignite` seconds), then is gone in a glare drawn over everything, the hole included: gain at its centre (before the
 * sky's brightness cap, which is lowered with it so the bloom blows out too), falling off as (1 + (d / radius)^2)^-1.4
 * with distance d (Rs) from where it went in, so it swamps that whole side of the hole. Envelope: flashBeat with
 * attack, hold, settle (s).
 */
/** The disc's flare: how much brighter than the disc's own its brightness may get (soft; tde-shader.js) */
// halo: in its place a warm glow round the hole, outside its shadow (the sky's halo term)
// gain: how much brighter the disc gets at the flare's peak (2.4 until 14.12.)
// room: the ceiling at the inner edge, rising as (r / R_IN)^roomK outwards
// lift: the response raised to this power (below 1: the build-up and the long tail brighter, the peak unchanged)
export const FLARE_LOOK = { gain: 4.5, room: 0.45, roomK: 1.8, halo: 0.4, lift: 0.7 };   // 14.12.: the user wanted the disc brighter all event

export const BLAST = { gain: 90, radius: 3, attack: 0.03, hold: 0.1, settle: 0.15, ignite: 1.2, white: [1, 0.97, 0.9], cap: 0.92,
  // its colour over time: blue-white at its peak, white, then warm as it settles
  hot: [0.82, 0.9, 1], warm: [1, 0.8, 0.55],
  // on the disc (tde-shader.js eventOnDisc): the flash round the impact, the shock ring, the hot patch it leaves
  disc: 14, ring: 5, ringFade: 0.6, after: 3, afterFade: 4 };
export function flashBeat(dt, f = FLASH) {
  if (dt < 0) return 0;
  if (dt < f.attack) return smoothstep(0, f.attack, dt);
  if (dt < f.attack + f.hold) return 1;
  return Math.exp(-(dt - f.attack - f.hold) / f.settle);
}

/**
 * The blast scaled for its event (Phase 7, the user: bigger and hotter stars a bit longer and brighter, and some
 * chance in it): from the star's mass (log), a little more for the hottest, times a factor from the seed (0.8-1.25,
 * and about one in ten 1.5). Its brightness, size, length, its marks on the disc and its light in the room follow
 * one scale; length more gently. From the seed alone, so the generator (and its version) is unchanged.
 */
export function blastFor(p, base = BLAST) {
  const star = clamp(0.9 + 0.32 * Math.log10(p.star.m) + (p.star.T > 30000 ? 0.08 : 0), 0.65, 1.55);
  const h = (x) => { const v = Math.sin(x) * 43758.5453; return v - Math.floor(v); };
  const u = h(p.seed * 12.9898 + 78.233), luck = h(p.seed * 4.1414 + 3.7) < 0.1 ? 1.5 : 0.8 + 0.45 * u;
  const s = clamp(star * luck, 0.5, 2.3), long = Math.pow(s, 0.6);
  return { ...base, scale: s, gain: base.gain * s, radius: base.radius * Math.sqrt(s), hold: base.hold * long, settle: base.settle * long,
    disc: base.disc * s, ring: base.ring * s, ringFade: base.ringFade * long, after: base.after * s, afterFade: base.afterFade * long, room: s };
}

/** The response lifted (FLARE_LOOK.lift < 1: brighter all along, the same peak at the same time; 14.12., the user) */
function liftResponse(p) { const k = FLARE_LOOK.lift ?? 1; if (k !== 1) for (let i = 0; i < p.resp.length; i++) p.resp[i] = Math.pow(p.resp[i], k); }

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
  p.spag = choreograph(p);   // the disruption's choreography (Phase 7)
  if (p.spag.plunge) {
    // the disc answers the blast at once (the user, 14.12.: its early progression was too slow; the debris' own
    // return, which the response follows, starts ~40 s after the impact): a quarter of its flare within seconds, then
    // a steady build to the same peak at the same time. The peak and the tail are untouched.
    const t0 = p.spag.tGone;
    if (peakAt > t0 + 5) {
      for (let i = Math.max(0, Math.floor(t0)); i < peakAt; i++) {
        const x = (i - t0) / (peakAt - t0);
        const rise = smoothstep(t0, t0 + 3, i) * (0.25 + 0.75 * Math.pow(Math.max(0, x), 1.3));
        resp[i] = Math.max(resp[i], rise * (1 - smoothstep(p.end - 90, p.end, i)));
      }
    }
    p.blast = blastFor(p);
  }
  liftResponse(p);   // after the plunge's rise, so it is lifted with the rest
  // where the stream's head lands on the disc: a blob there, which shears into the disc as the stream keeps landing,
  // before the generator's own blobs (the flare proper)
  const land = p.spag.land;
  if (land && land.t < p.end) {
    // as bright as half the strongest of the flare's blobs there (the first ones are faint: the fallback has barely begun)
    const there = blobs.filter((b) => Math.abs(Math.atan2(Math.sin(b.phi - land.phi), Math.cos(b.phi - land.phi))) < 0.5);
    const amp = 0.5 * Math.max(0.3 * p.flarePeak, ...there.map((b) => b.amp));
    blobs.unshift({ r: land.r, phi: land.phi, t0: land.t, amp, wr: 0.8, wphi: 0.35, spread: 0.008, inward: 0.03 });
    if (blobs.length > 8) blobs.length = 8;   // the shader has 8
  }
  return p;
}
const at = (arr, tau) => { const i = Math.floor(clamp(tau, 0, arr.length - 2)), f = clamp(tau, 0, arr.length - 2) - i; return arr[i] * (1 - f) + arr[i + 1] * f; };

function starPos(p, tau) {
  const o = p.orbit;
  if (p.spag.plunge || tau > p.spag.ta) {
    const [x, y] = headPos(p.spag, p, tau);
    return { P: v3.add(v3.mul(o.e1, x), v3.mul(o.e2, y)), r: Math.hypot(x, y) };
  }
  const s = parabola(p.rp, (tau - p.tauP) / p.k);
  return { P: v3.add(v3.mul(o.e1, s.x), v3.mul(o.e2, s.y)), r: s.r };
}

/**
 * Writes the uniforms (the sky's and the event's, in u) for event time tau. presence (0..1) scales the whole event:
 * 0 draws exactly the sky's own look, so an event that starts drawing mid-way (after a reload) can fade in (D87).
 */
export function apply(u, p, tau, debrisTexture, pixelAngle, presence = 1) {
  u.uEvT.value = tau;
  // the last 90 s: whatever is still out there (a surviving star, the debris) fades away, so the event ends on exactly
  // the sky it started from and the switch back to the sky's own shader shows nothing (D87)
  const endFade = 1 - smoothstep(p.end - 90, p.end, tau);

  // ---- star body (the choreography of tde-spaghetti.js: in on its path, then a slow arc shedding the stream)
  // tb: time since the star is gone (the arc's end, or riding its stream: as it enters the disc; a partial: its core leaves)
  const c = p.spag, ts = tau - c.ta, tb = tau - c.tGone;
  const { P, r } = starPos(p, tau);
  const P2 = starPos(p, tau + 0.05).P;
  const vel = v3.norm(v3.sub(P2, P)), radial = v3.norm(P);
  const R = p.star.drawnRadius;
  // elongation a/b from the tidal strength (rt/r)^3, saturating (a stretched star is no longer in equilibrium); on
  // the arc it stretches further as it sheds; a partial disruption's surviving core settles back
  const tidal = (x) => 1 + 4 * (1 - Math.exp(-0.5 * x));
  const s = clamp(ts / c.o.shed, 0, 1);
  let E = tidal(Math.pow(p.rt / Math.max(r, p.rp), 3));
  if (ts > 0) E = Math.max(E, tidal(Math.pow(p.rt / Math.max(c.pathR(c.phiA), p.rp), 3))) + 5 * s;
  if (tb > 0 && p.partial) E = 1.15 + (E - 1.15) * Math.exp(-tb / 20);
  E = clamp(E, 1, 14);
  if (c.plunge) E = 1;   // no stretching: a round star all the way in
  // long axis: towards the hole on the way in, turning along the path as it sheds (the head of the stream behind it)
  const turn = smoothstep(0, 0.3, s);
  let axis = v3.norm(v3.add(v3.mul(radial, 1 - turn), v3.mul(vel, turn)));
  if (tb > 0 && p.partial) axis = v3.norm(v3.add(v3.mul(axis, Math.exp(-tb / 20)), v3.mul(radial, 1 - Math.exp(-tb / 20))));
  // the star shrinks as it sheds (a partial disruption down to its core)
  const coreK = Math.cbrt(Math.max(0.08, 1 - shedAt(c, p, tau)));
  let A = R * coreK * Math.pow(E, 2 / 3), B = R * coreK * Math.pow(E, -1 / 3);
  // fully disrupted: the last of it dies in the breakup flash at the end of the arc and is gone ~2 s later; riding its
  // stream, it stops where it enters the disc, so it goes quicker there (it would sit still)
  const fade = c.plunge ? 1 - smoothstep(0, 0.06, tb) : p.partial ? 1 : c.ride ? 1 - smoothstep(-0.3, 1.0, tb) : 1 - smoothstep(0.2, 2.2, tb);
  // tidal heating while it is torn; the first seconds: no brighter than a bright background star
  const heat = 1 + 0.9 * Math.min(p.beta, 2) * smoothstep(-5, 15, ts) * (tb > 0 ? Math.exp(-tb / 15) : 1);
  let bright = p.star.surface * heat * fade * endFade * presence * smoothstep(0, 12, tau);
  // never smaller than a pixel: grow it and dim it by the area (keeps the star from shimmering when far)
  const dist = v3.len(v3.sub(P, u.uCamLocal.value.toArray()));
  const minR = 0.7 * pixelAngle * dist;
  if (B < minR) { const k = minR / B; bright /= k * k; A *= k; B *= k; }
  // the body's middle no brighter than look.bodyMax (luminance, before any flash), so its shading always shows; how
  // bright a type is shows in its glow
  const look = p.starLook || STAR, lc = p.star.colour;
  const bodyCap = Math.min(1, look.bodyMax / Math.max(1e-6, bright * look.body * (0.2126 * lc[0] + 0.7152 * lc[1] + 0.0722 * lc[2])));
  // the breakup flash: brighter, whiter, a compact core for the moment
  const bl = p.blast || BLAST, blast = c.plunge ? flashBeat(tb, bl) : 0;
  // plunging: no breakup flash; it ignites as it goes in instead (whiter and brighter over its last seconds)
  const fl = c.plunge ? 0.35 * smoothstep(-bl.ignite, 0, tb) : flashBeat(tb, p.flash || FLASH) * (p.partial ? Math.max(0.25, p.stripped) : 1);
  const col = p.star.colour.map((c, i) => c + ((p.flash || FLASH).white[i] - c) * Math.min(1, fl));
  bright *= 1 + (p.flash || FLASH).gain * fl;
  const fs = 1 + (p.flash || FLASH).size * Math.min(1, fl);
  A *= fs; B *= fs; bright /= fs * fs;   // the same light from a smaller body: brighter per area
  u.uStarOn.value = (fade > 0.01 || blast > 0.002) && endFade * presence > 0.001 ? 1 : 0;
  if (fade < 0.01) { u.uStarCol.value.set(0, 0, 0); A = B = 1e-3; }   // gone: only the blast is left
  const pk = bl.attack + bl.hold, bc = tb < pk ? mixv(bl.hot, bl.white, smoothstep(0, pk, tb)) : mixv(bl.white, bl.warm, smoothstep(pk, pk + 4 * bl.settle, tb));
  u.uBlastCol.value.fromArray(bc).multiplyScalar(bl.gain * blast * endFade * presence);
  // the blast on the disc, and the star lighting the disc round it (tde-shader.js eventOnDisc)
  const ep = endFade * presence;
  u.uStarLit.value.fromArray(p.star.colour).multiplyScalar(fade < 0.01 ? 0 : (look.lit ?? 0) * (p.star.glow ?? 1) * ep * smoothstep(0, 12, tau));
  u.uImpAge.value = c.plunge ? tb : -1;
  if (c.plunge) u.uImpPos.value.fromArray(starPos(p, c.tGone).P);
  u.uImpFlash.value.fromArray(bc).multiplyScalar(bl.disc * blast * ep);
  u.uImpRing.value.set(1, 0.86, 0.66).multiplyScalar(tb > 0 ? bl.ring * Math.exp(-tb / bl.ringFade) * smoothstep(0, 0.05, tb) * ep : 0);
  u.uImpHot.value.setScalar(tb > 0 ? bl.after * Math.exp(-tb / bl.afterFade) * smoothstep(0, 0.15, tb) * ep : 0);
  u.uBlastR.value = bl.radius;
  if (v3.dot(axis, vel) < 0) axis = v3.mul(axis, -1);   // the long axis points the way the star moves
  u.uStarPos.value.fromArray(P); u.uStarAxis.value.fromArray(axis);
  u.uStarA.value = A; u.uStarB.value = B;
  u.uStarCol.value.fromArray(col).multiplyScalar(fade < 0.01 ? 0 : bright * look.body * bodyCap);
  u.uStarPx.value = pixelAngle * dist / B;
  u.uStarGlowR.value = Math.sqrt(A * B);
  u.uStarRound.value = Math.min(1, fl);
  const fg = p.flash || FLASH;
  u.uStarGlowCol.value.fromArray(col).multiplyScalar(bright * look.glow * (p.star.glow ?? 1) * (1 + (fg.glowGain ?? fg.gain) * fl) / (1 + fg.gain * fl));
  u.uStarSeed.value = (p.seed % 997) * 0.37;

  // ---- debris sheet
  u.uDebOn.value = tau > p.spag.ta && !c.plunge && endFade * presence > 0.001 ? 1 : 0;
  u.uDebFade.value = endFade * presence;
  u.uDebMap.value = debrisTexture;
  u.uMapRmax.value = MAP.rmax; u.uMapS.value = MAP.s; u.uMapWarp.value = MAP_WARP;
  u.uOrbN.value.fromArray(p.orbit.n); u.uOrbE1.value.fromArray(p.orbit.e1); u.uOrbE2.value.fromArray(p.orbit.e2);
  u.uDebGain.value = 1.4 * (0.6 + 0.4 * p.flarePeak);

  // ---- disc response
  const resp = at(p.resp, tau) * presence;
  u.uFlare.value = FLARE_LOOK.gain * p.flarePeak * resp;
  u.uHeat.value = p.flareHeat * resp;
  u.uTurb.value = 1.1 * resp;
  u.uHotCol.value.fromArray(p.hot);
  u.uFlareRoom.value = FLARE_LOOK.room; u.uFlareRoomK.value = FLARE_LOOK.roomK;
  u.uFlareHalo.value.fromArray(mixv(p.hot, [1, 0.72, 0.28], 0.8)).multiplyScalar(FLARE_LOOK.halo * resp * p.flarePeak);
  u.uCapK.value = 0.4 / (1 + 1.6 * resp * p.flarePeak) * (1 - (p.blast || BLAST).cap * (c.plunge ? flashBeat(tb, p.blast || BLAST) : 0));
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
