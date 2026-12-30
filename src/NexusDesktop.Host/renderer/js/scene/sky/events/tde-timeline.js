// Event time -> shader state (D85/D87, from the Phase 2 prototype). Everything is a function of event time tau and the generated parameters:
// no state carries over between frames, so any moment can be shown directly.
import { smoothstep, v3 } from './tde-generator.js';
import { choreograph, headPos } from './tde-spaghetti.js';

const clamp = (x, a, b) => Math.min(b, Math.max(a, x));
const mixv = (a, b, k) => a.map((x, i) => x + (b[i] - x) * k);

/**
 * The star's ignition (Phase 7): as it plunges into the disc it turns whiter and brighter over its last BLAST.ignite
 * seconds, up to 0.35 of this. gain: its brightness, times its own; size: how much the body grows (negative: it
 * shrinks into a compact white-hot core); glowGain: the glow's brightness (lower than gain: with the full gain the
 * glow is a flat white ball; 6 until 14.12.: with the glow turning white too, a blue star's grew 7 times and spread a
 * blue-white haze over the hole, the user saw it on a G star as well). The glow keeps the star's hue, a little whiter
 * at the same luminance, and draws in tight round the star as it ignites (tde-shader.js starGlow, by uStarRound).
 * gain 30 until 14.12.: the body up to 11.5 times as bright, far over the bloom's threshold, so the room's bloom spread a
 * white haze over the hole and its shadow (worst for big, hot stars, lensed into long crescents near the hole); the
 * flash proper is the blast's, a moment later, so the ignition only builds up to it.
 * (From the breakup flash of the endings removed in Phase 6, D89.)
 */
export const FLASH = { gain: 6, glowGain: 2.5, white: [1, 0.96, 0.82], size: -0.45 };
/**
 * The star's look (Phase 7): body, the brightness of its body (times the generator's surface brightness; below 1 so
 * the limb and surface show instead of one overexposed colour); glow, the corona's brightness (times the same), which
 * carries the star's glare instead.
 */
export const STAR = { body: 0.13, glow: 0.05, bodyMax: 0.9, lit: 0.6 };   // body: 0.07 until the look pass (13.12.): limb darkening and granulation now carry the shape
/**
 * The detonation (the plunge): as the star enters the disc it ignites (brighter and whiter over its last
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
// tint: the outer disc's colour times this at full redness (red reached at resp / red), tintIn: the inner disc's, out: the
// outer disc's brightness against the inner's (16.12., the user: the outer plasma cooler); hot: the fresh debris' colour;
// haloCol: the glow round the hole and the room's wash (16.12., the user: deep crimson, saturated, not pale)
export const FLARE_LOOK = { gain: 4.5, room: 0.45, roomK: 1.8, halo: 0.8, lift: 0.7,   // 14.12.: the user wanted the disc brighter all event
  // max: the flaring disc's brightest channel is held softly below this (the tone mapping whitens anything above)
  tint: [1, 0.03, 0.07], tintIn: [1, 0.4, 0.03], out: 0.45, red: 0.75, max: 1.2, hot: [1, 0.14, 0.1], haloCol: [1, 0.1, 0.06] };

export const BLAST = { gain: 90, radius: 3, attack: 0.03, hold: 0.1, settle: 0.15, ignite: 1.2, white: [1, 0.97, 0.9], cap: 0.92,
  // its colour over time: blue-white at its peak, white, then warm as it settles
  hot: [0.82, 0.9, 1], warm: [1, 0.8, 0.55],
  // on the disc (tde-shader.js eventOnDisc): the flash round the impact, the shock ring, the hot patch it leaves
  disc: 14, ring: 5, ringFade: 0.6, after: 3, afterFade: 4 };
/**
 * What the blast leaves (section 2, the user 14.12.: it was cut in a frame about a second after the impact, and the hot
 * patch at 14 s). It follows the disc's own response, read lead seconds ahead (a share of the afterglow, so it starts
 * fading a little before the disc does: two waves slightly out of phase), as (resp / resp at the start)^k, at most
 * max times. glow: the warm light round where it went in (times the blast's gain; it carries on from where the
 * blast's own glow is when that settles), drifting round with the disc and widening by grow over growTime; hot: the
 * hot patch on the disc (times the blast's), which the disc's shear winds out into a ring over minutes (at 0.3 of the
 * patch's level: tde-shader.js); fadeRing: how much of the glow gives way to the ring as it forms. col: the glow's colour,
 * an orange-red (the blast's own pale warm white washed the disc's reds out, the user 14.12.), as bright to the eye as
 * lum times the blast's warm colour; widening by grow, little (wider, its haze filled the window orange). speed: how
 * much faster than the disc it runs through that (the user, 14.12., after the install: 50 % faster), so it is gone
 * in two thirds of the time.
 */
/** The star's distance from the hole (Rs) over which its corona's wide part fades out as it nears (the user, 14.12.:
 * by the hole it looked out of place; tde-shader.js starGlow). */
export const CORONA_NEAR = [6, 14];
/** The jets' look (16.12., the user: "in between": more life, modestly brighter, near believable; and extending a
 * little faster, not instantly): power, a factor on the generated power; grow, on how fast the head advances; rise,
 * the seconds over which they come up to strength (10 until then: they faded in more than they shot out). */
export const JET_LOOK = { power: 1.3, grow: 1.6, rise: 4 };

/** A jet's side towards the ship is capped only if its axis passes within this many Rs of the ship (apply). */
export const JET_NEAR = 25;
export const LEFTOVER = { glow: 0.0035, hot: 0.35, lead: 0.08, leadMin: 30, leadMax: 120, k: 0.5, max: 2, grow: 0.5, growTime: 40, fadeRing: 0.8, col: [1, 0.5, 0.24], lum: 0.6, speed: 1.5 };
const luma = (c) => 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2];

/**
 * The star's approach (section 3, the user 14.12.: it grew for ten seconds, then seemed to stand still). Far off it is
 * a few pixels across and grows only ~20 % in the first minute; the eye reads such a point's size from its glow,
 * whose visible radius grows with the log of its brightness. So its brightness rises over time seconds, its log as
 * -(a x + b x^2) with x = 1 - tau / time: from e^-(a+b) of its own at the start (a faint point, faded in over its first
 * fadeIn seconds), its rate easing down to a / time at the join, about the star's own brightening there (measured:
 * ~1 % a second), so the growth slows into the approach's own, without a plateau. Before section 3: a 12 s fade-in.
 */
export const APPROACH = { time: 75, a: 0.8, b: 2.2, fadeIn: 3 };
export function approachRamp(tau) {
  if (tau <= 0) return 0;
  if (tau >= APPROACH.time) return 1;
  const x = 1 - tau / APPROACH.time;
  return Math.exp(-(APPROACH.a * x + APPROACH.b * x * x)) * smoothstep(0, APPROACH.fadeIn, tau);
}

/** The blast's envelope: rise in attack, hold, settle (e-folding), in seconds after it went in. */
export function flashBeat(dt, f) {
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
  // a showcase can ask for the big one, or never it (p.blastMode, D89)
  const u = h(p.seed * 12.9898 + 78.233), big = p.blastMode ? p.blastMode === 'big' : h(p.seed * 4.1414 + 3.7) < 0.1, luck = big ? 1.5 : 0.8 + 0.45 * u;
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
  let tau = p.tRel + p.fallbackDelay - 4, gap = 7, i = 0;
  while (blobs.length < 8 && tau < p.end) {
    const at = p.inj[i % p.inj.length];
    const amp = 1.6 * p.flarePeak * (p.mdot[Math.floor(tau)] || 0) * at.weight;
    if (amp > 0.02) blobs.push({ r: at.r, phi: at.phi + (i % 3 - 1) * 0.15, t0: tau, amp, wr: 0.7 + 0.25 * (i % 3), wphi: 0.3, spread: 0.008, inward: 0.035 });
    tau += gap; gap *= 1.35; i++;
  }
  p.blobs = blobs;
  p.hot = FLARE_LOOK.hot;   // crimson (16.12.; was white-hot, bluish when hottest)
  p.spag = choreograph(p);   // the disruption's choreography (Phase 7)
  {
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
  {
    // the leftover's clock: the response lead seconds ahead, measured from its level just after the impact
    const t0 = p.spag.tGone, lead = clamp(LEFTOVER.lead * (p.end - t0), LEFTOVER.leadMin, LEFTOVER.leadMax);
    p.leftover = { lead, r0: Math.max(0.05, at(resp, t0 + 2 + lead)) };
  }
  // where the star lands on the disc: a blob there, which shears into the disc, before the generator's own blobs
  // (the flare proper)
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
  const o = p.orbit, [x, y] = headPos(p.spag, p, tau);
  return { P: v3.add(v3.mul(o.e1, x), v3.mul(o.e2, y)), r: Math.hypot(x, y) };
}

/**
 * Writes the uniforms (the sky's and the event's, in u) for event time tau. presence (0..1) scales the whole event:
 * 0 draws exactly the sky's own look, so an event that starts drawing mid-way (after a reload) can fade in (D87).
 */
export function apply(u, p, tau, pixelAngle, presence = 1) {
  u.uEvT.value = tau;
  // the last 90 s: whatever is still out there fades away, so the event ends on exactly
  // the sky it started from and the switch back to the sky's own shader shows nothing (D87)
  const endFade = 1 - smoothstep(p.end - 90, p.end, tau);

  // ---- star body (the plunge of tde-spaghetti.js: round and whole on its path, in to the disc)
  // ts: time since it nears the hole (50 degrees before periapsis); tb: time since it went into the disc
  const c = p.spag, ts = tau - c.ta, tb = tau - c.tGone;
  const { P, r } = starPos(p, tau);
  const vel = v3.norm(v3.sub(starPos(p, tau + 0.05).P, P));
  const R = p.star.drawnRadius;
  let A = R, B = R;   // round (the shader's ellipsoid with equal axes)
  // gone in a moment as it enters the disc
  const fade = 1 - smoothstep(0, 0.06, tb);
  // tidal heating as it nears the hole; the first seconds: no brighter than a bright background star
  const heat = 1 + 0.9 * Math.min(p.beta, 2) * smoothstep(-5, 15, ts) * (tb > 0 ? Math.exp(-tb / 15) : 1);
  const near = approachRamp(tau);   // its approach (APPROACH)
  let bright = p.star.surface * heat * fade * endFade * presence * near;
  // never smaller than a pixel: grow it and dim it by the area (keeps the star from shimmering when far)
  const dist = v3.len(v3.sub(P, u.uCamLocal.value.toArray()));
  const minR = 0.7 * pixelAngle * dist;
  if (B < minR) { const k = minR / B; bright /= k * k; A *= k; B *= k; }
  // the body's middle no brighter than look.bodyMax (luminance, before any flash), so its shading always shows; how
  // bright a type is shows in its glow
  const look = p.starLook || STAR, lc = p.star.colour;
  const bodyCap = Math.min(1, look.bodyMax / Math.max(1e-6, bright * look.body * (0.2126 * lc[0] + 0.7152 * lc[1] + 0.0722 * lc[2])));
  // the blast; before it, the star ignites as it goes in (whiter and brighter over its last seconds)
  const bl = p.blast, blast = flashBeat(tb, bl);
  const fl = 0.35 * smoothstep(-bl.ignite, 0, tb);
  const col = p.star.colour.map((c, i) => c + (FLASH.white[i] - c) * Math.min(1, fl));
  bright *= 1 + FLASH.gain * fl;
  const fs = 1 + FLASH.size * Math.min(1, fl);
  A *= fs; B *= fs; bright /= fs * fs;   // the same light from a smaller body: brighter per area
  // what the blast leaves (LEFTOVER): its level, the warm glow and where it is, the patch winding into a ring
  const ep = endFade * presence, imp = starPos(p, c.tGone).P;
  let lvl = 0, ringK = 0, glowAt = P;
  if (tb > 0 && p.leftover) {
    const lo = p.leftover;
    lvl = Math.min(LEFTOVER.max, Math.pow(at(p.resp, p.spag.tGone + LEFTOVER.speed * tb + lo.lead) / lo.r0, LEFTOVER.k)) * smoothstep(0.2, 0.9, tb);
    // the disc's angular speed at the impact (the sky's: uSpinW at its inner edge, falling off as (R_IN / r)^shear)
    const ri = Math.max(3, Math.hypot(imp[0], imp[2])), shear = u.uShear?.value ?? 1.5, sign = u.uSpinSign?.value ?? 1;
    const om = (u.uSpinW?.value ?? 0) * Math.pow(3 / ri, shear);
    // how far the shear has wound the patch: turns across its width (3.7 Rs once spread)
    ringK = smoothstep(0.4, 1.5, tb * shear * om / ri * 3.7 / (2 * Math.PI));
    const ph = Math.atan2(imp[2], imp[0]) + sign * om * tb, k = Math.exp(-tb);
    glowAt = [ri * Math.cos(ph), imp[1] * k, ri * Math.sin(ph)];
  }
  const glowLeft = bl.gain * LEFTOVER.glow * lvl * (1 - LEFTOVER.fadeRing * ringK) * ep;
  u.uStarOn.value = (fade > 0.01 || blast > 0.002 || glowLeft > 1e-3) && ep > 0.001 ? 1 : 0;
  if (fade < 0.01) { u.uStarCol.value.set(0, 0, 0); A = B = 1e-3; }   // gone: only the blast and what it leaves
  const pk = bl.attack + bl.hold, bc = tb < pk ? mixv(bl.hot, bl.white, smoothstep(0, pk, tb)) : mixv(bl.white, bl.warm, smoothstep(pk, pk + 4 * bl.settle, tb));
  u.uBlastCol.value.fromArray(bc).multiplyScalar(bl.gain * blast * ep);
  u.uLeftCol.value.fromArray(LEFTOVER.col).multiplyScalar(glowLeft * LEFTOVER.lum * luma(bl.warm) / luma(LEFTOVER.col));   // drawn outside the hole's shadow only (tde-shader.js leftGlow)
  // the blast on the disc, and the star lighting the disc round it (tde-shader.js eventOnDisc)
  u.uStarLit.value.fromArray(p.star.colour).multiplyScalar(fade < 0.01 ? 0 : (look.lit ?? 0) * (p.star.glow ?? 1) * ep * near);
  u.uImpPos.value.fromArray(imp);
  u.uImpFlash.value.fromArray(bc).multiplyScalar(bl.disc * blast * ep);
  u.uImpRing.value.set(1, 0.86, 0.66).multiplyScalar(tb > 0 ? bl.ring * Math.exp(-tb / bl.ringFade) * smoothstep(0, 0.05, tb) * ep : 0);
  // the patch: its own cooling, then the leftover's level (the two join without a dip)
  const hot = tb > 0 ? bl.after * (Math.exp(-tb / bl.afterFade) + LEFTOVER.hot * lvl * smoothstep(0, bl.afterFade, tb)) * smoothstep(0, 0.15, tb) * ep : 0;
  u.uImpHot.value.setScalar(hot);
  u.uImpRingK.value = ringK;
  // the disc's marks are drawn while there is anything left of them
  u.uImpAge.value = tb > 0 && hot < 1e-4 && blast < 1e-4 ? -1 : tb;
  u.uBlastR.value = bl.radius * (1 + LEFTOVER.grow * smoothstep(0, LEFTOVER.growTime, Math.max(0, tb)));
  u.uStarPos.value.fromArray(tb > 0 ? glowAt : P); u.uStarAxis.value.fromArray(vel);
  u.uStarA.value = A; u.uStarB.value = B;
  u.uStarCol.value.fromArray(col).multiplyScalar(fade < 0.01 ? 0 : bright * look.body * bodyCap);
  u.uStarPx.value = pixelAngle * dist / B;
  u.uStarGlowR.value = Math.sqrt(A * B);
  u.uStarRound.value = Math.min(1, fl);
  // the glow: the star's hue, whitened as the body is but at the star colour's own luminance (FLASH)
  const gcol = luma(lc) / Math.max(1e-6, luma(col));
  u.uStarGlowCol.value.fromArray(col).multiplyScalar(gcol * bright * look.glow * (p.star.glow ?? 1) * (1 + FLASH.glowGain * fl) / (1 + FLASH.gain * fl));
  u.uStarSeed.value = (p.seed % 997) * 0.37;
  u.uStarWind.value = p.star.wind ?? 0.3;   // the corona's wind (tde-shader.js starGlow)
  // the corona's wide part, gone as the star nears the hole (from just outside the disc's edge, CORONA_NEAR)
  u.uCoronaFar.value = smoothstep(CORONA_NEAR[0], CORONA_NEAR[1], r);

  // ---- disc response
  const resp = at(p.resp, tau) * presence;
  u.uFlare.value = FLARE_LOOK.gain * p.flarePeak * resp;
  u.uHeat.value = Math.min(1, resp / FLARE_LOOK.red);
  u.uFlareTint.value.fromArray(FLARE_LOOK.tint); u.uFlareTintIn.value.fromArray(FLARE_LOOK.tintIn); u.uFlareOut.value = FLARE_LOOK.out; u.uFlareMax.value = FLARE_LOOK.max;
  u.uTurb.value = 1.1 * resp;
  u.uHotCol.value.fromArray(p.hot);
  u.uFlareRoom.value = FLARE_LOOK.room; u.uFlareRoomK.value = FLARE_LOOK.roomK;
  u.uFlareHalo.value.fromArray(FLARE_LOOK.haloCol).multiplyScalar(FLARE_LOOK.halo * resp * p.flarePeak);
  u.uCapK.value = 0.4 / (1 + 1.6 * resp * p.flarePeak) * (1 - bl.cap * blast);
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
    const len = Math.min(600, 6 + age * j.speed * JET_LOOK.grow * (1 + age / 60));
    // the side pointing towards the ship stops well short of it if it would pass close beside the ship (it would fill
    // the window with a wide, close sheath); the cap is 55 % of the distance to the ship along the axis. Only for an
    // axis passing within JET_NEAR of the ship (facing jets): a tilted jet passes 34 Rs or more away, and capped by how
    // much it pointed our way, its near side ended abruptly at 12 Rs while the far side ran on (the user, 14.12.)
    const camL = u.uCamLocal.value.toArray(), along = v3.dot(j.axis, camL), past = v3.len(v3.cross(j.axis, camL));
    const cap = (s) => s * along > 0.35 * v3.len(camL) && past < JET_NEAR ? Math.max(12, 0.55 * Math.abs(along)) : 600;
    u.uJetLenP.value = Math.min(len, cap(1)); u.uJetLenN.value = Math.min(len, cap(-1));
    u.uJetW.value = j.width; u.uJetOpen.value = j.open; u.uJetGamma.value = j.gamma;
    const decay = Math.pow(clamp(resp / Math.max(0.05, at(p.resp, j.start)), 0, 1.2), 0.8);
    u.uJetPow.value = j.power * JET_LOOK.power * smoothstep(0, JET_LOOK.rise, age) * decay * (1 - smoothstep(j.life * 0.6, j.life, age)) * presence;
    u.uJetKnot.value = tau * j.speed * 0.16;
    // Doppler factors of the two sides as seen from the ship; real beaming (delta^2.5) would hide a sideways jet,
    // so the ratio is kept at a gentler power and the brighter side is held at full strength
    const c = v3.norm(u.uCamLocal.value.toArray()), cosA = v3.dot(j.axis, c), beta = Math.sqrt(1 - 1 / (j.gamma * j.gamma));
    const dP = 1 / (j.gamma * (1 - beta * cosA)), dN = 1 / (j.gamma * (1 + beta * cosA)), dm = Math.max(dP, dN);
    u.uJetBoostP.value = clamp(Math.pow(dP / dm, 1.2), 0.12, 1); u.uJetBoostN.value = clamp(Math.pow(dN / dm, 1.2), 0.12, 1);
  } else u.uJetOn.value = 0;

  return { r, resp };
}
