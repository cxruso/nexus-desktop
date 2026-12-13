// The sky shader's event variant (D85/D87): the room's own sky shader (BlackHoleSky.js) with the tidal disruption
// layered in, built from the same source text by patches. Each patch must apply exactly once, or the variant is not
// built (the event is then skipped and logged, never a broken sky). Phase 2's measurements hold for this variant:
//   - the strong-field march is the production one (20 Rs, same steps), so with no event object on screen the hole
//     and disc look the same (207 of 2 million px differed by more than a rounding step in the prototype);
//   - outside 20 Rs event objects are found along the production's own weak-field ray, in straight pieces;
//   - the star: an ellipsoid tested on every ray piece; the debris: a map in the star's orbital plane, sampled where a
//     ray crosses that plane; the disc: flare, heat, turbulence and sheared injection blobs; the jets: Gaussian line
//     integrals along chords of three march steps, behind a per-ray gate.
// Event objects live in the hole frame, which turns with the viewer's orbit (the stars carry the orbit).
import * as THREE from '../../../three.js';
import { SKY_FRAGMENT_TEMPLATE, finishSkyShader } from '../BlackHoleSky.js';

const JET_EVERY = 3;   // march steps per jet chord

const UNIFORMS = /* glsl */`
  // the sky event (tde-shader.js)
  uniform float uEvT;
  uniform float uStarOn; uniform vec3 uStarPos, uStarAxis; uniform float uStarA, uStarB; uniform vec3 uStarCol; uniform float uStarSeed;
  uniform float uDebOn; uniform sampler2D uDebMap; uniform vec3 uOrbN, uOrbE1, uOrbE2; uniform float uMapRmax, uMapS, uMapWarp, uDebGain, uDebFade;
  uniform float uFlare, uHeat, uTurb, uSpinW, uCapK; uniform vec3 uHotCol; uniform vec4 uBlobA[8]; uniform vec4 uBlobB[8];
  uniform float uJetOn; uniform vec3 uJetAxis; uniform float uJetLenP, uJetLenN, uJetW, uJetOpen, uJetPow, uJetGamma, uJetKnot, uJetBoostP, uJetBoostN;
`;

const FUNCTIONS = /* glsl */`
  float erfa(float x) {
    float t = 1.0 / (1.0 + 0.3275911 * abs(x));
    float y = 1.0 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * exp(-x * x);
    return sign(x) * y;
  }

  // the star: an ellipsoid (long axis uStarAxis); hit parameter along p + s d within [0, sMax]
  bool starHit(vec3 p, vec3 d, float sMax, out float s, out vec3 col) {
    vec3 q = p - uStarPos;
    float qa = dot(q, uStarAxis), da = dot(d, uStarAxis);
    vec3 qs = (q - qa * uStarAxis) / uStarB + uStarAxis * (qa / uStarA);
    vec3 ds = (d - da * uStarAxis) / uStarB + uStarAxis * (da / uStarA);
    float A = dot(ds, ds), B = dot(qs, ds), C = dot(qs, qs) - 1.0;
    float D = B * B - A * C;
    if (D < 0.0) return false;
    s = (-B - sqrt(D)) / A;
    if (s < 0.0 || s > sMax) return false;
    vec3 hs = qs + s * ds;
    float mu = clamp(dot(normalize(hs), -normalize(ds)), 0.0, 1.0);
    float limb = 1.0 - 0.55 * (1.0 - mu) - 0.15 * (1.0 - mu) * (1.0 - mu);
    float gr = vnoise(hs * 7.0 + uStarSeed + uEvT * 0.03) * 0.6 + vnoise(hs * 17.0 - uStarSeed) * 0.4;
    col = uStarCol * limb * (0.82 + 0.36 * gr);
    // a stretched star is no longer a ball: its drawn-out ends are thinner, cooler gas
    float stretch = clamp((uStarA / uStarB - 1.5) / 4.0, 0.0, 1.0);
    float tip = smoothstep(0.15, 1.0, abs(dot(hs, uStarAxis)));
    col *= 1.0 - 0.8 * tip * stretch;
    col *= mix(vec3(1.0), vec3(1.0, 0.7, 0.5), tip * stretch);
    return true;
  }

  // the debris map, where a ray crosses the orbital plane
  vec4 debris(vec3 hit, vec3 v) {
    float a = dot(hit, uOrbE1), b = dot(hit, uOrbE2);
    float rr = max(length(vec2(a, b)), 1e-3);
    float k = uMapRmax * log(1.0 + rr / uMapS) / uMapWarp / rr;
    vec2 uv = 0.5 + 0.5 * vec2(a, b) * k / uMapRmax;
    if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0))) || rr < 1.2) return vec4(0.0);
    vec4 m = texture2D(uDebMap, uv);
    float slant = clamp(1.0 / max(abs(dot(normalize(v), uOrbN)), 0.05), 1.0, 3.0);   // a thin sheet seen at a slant
    vec3 e = m.rgb * uDebGain * slant;
    e /= 1.0 + 0.3 * dot(e, vec3(0.2126, 0.7152, 0.0722));   // dense knots saturate instead of burning out
    return vec4(e, min(0.35, 1.0 - exp(-m.a * slant))) * uDebFade;   // the sheet fades out entirely at the end
  }

  // the jets along a ray segment p -> p + d: a Gaussian across the jet, integrated exactly along the segment
  vec3 jetSeg(vec3 p, vec3 d) {
    vec3 ax = uJetAxis;
    vec3 u = p - ax * dot(p, ax), e = d - ax * dot(d, ax);
    float ee = dot(e, e);
    float s0 = ee > 1e-8 ? -dot(u, e) / ee : 0.5;
    vec3 c = p + d * clamp(s0, 0.0, 1.0);
    float z = dot(c, ax), az = abs(z);
    float uJetLen = z > 0.0 ? uJetLenP : uJetLenN;   // per side: the one coming towards the ship stops short of it
    if (az > uJetLen + 4.0 || az < 1.5) return vec3(0.0);
    float w = uJetW + az * uJetOpen;
    vec3 cl = u + e * s0;
    float rho2 = dot(cl, cl);
    float ws = 3.5 * w;   // a faint, wide sheath around the bright spine
    if (rho2 > 9.0 * ws * ws) return vec3(0.0);
    float le = sqrt(ee), ld = length(d);
    float path = le > 1e-4 ? w / le * 0.8862 * (erfa((1.0 - s0) * le / w) + erfa(s0 * le / w)) : 1.0;
    float pathS = le > 1e-4 ? ws / le * 0.8862 * (erfa((1.0 - s0) * le / ws) + erfa(s0 * le / ws)) : 1.0;
    float dens = exp(-rho2 / (w * w)) * path * ld / w + 0.18 * exp(-rho2 / (ws * ws)) * pathS * ld / ws;
    float side = sign(z);
    float L = smoothstep(1.5, 5.0, az) * (1.0 - smoothstep(uJetLen - 6.0, uJetLen + 4.0, az)) / (1.0 + az / 30.0);
    float knots = 0.25 + 1.3 * pow(vnoise(vec3(az * 0.16 - uJetKnot, side * 7.0, 0.5)), 2.0) * (0.4 + 0.8 * vnoise(vec3(az * 0.05 - uJetKnot * 0.3, side * 3.0, 2.0)));
    // beaming, tempered: the side moving towards the viewer is brighter (ratio from the Doppler factors, JS)
    float boost = side > 0.0 ? uJetBoostP : uJetBoostN;
    float core = exp(-rho2 / (w * w * 0.12));
    vec3 tint = mix(vec3(0.55, 0.72, 1.0), vec3(1.0), core * 0.7);
    return tint * dens * L * knots * boost * uJetPow;
  }

  // the event objects along a straight piece of a ray: from p along unit d for length L, in order (jets, sheet, star)
  void straightPart(vec3 p, vec3 d, float L, bool jets, inout vec3 acc, inout float trans, inout bool hidden) {
    if (trans <= 0.0 || L <= 0.0) return;
    float sS = 1e9, sB = 1e9, sh; vec3 starCol = vec3(0.0);
    if (uStarOn > 0.5 && starHit(p, d, L, sh, starCol)) sS = sh;
    float h0 = dot(p, uOrbN), hv = dot(d, uOrbN);
    if (uDebOn > 0.5 && abs(hv) > 1e-5) { float t = -h0 / hv; if (t > 0.0 && t < L) sB = t; }
    if (jets) acc += trans * jetSeg(p, d * min(min(L, sS), 900.0));
    if (sB < sS) { vec4 db = debris(p + d * sB, d); acc += trans * db.rgb; trans *= 1.0 - db.a; }
    if (sS < 1e8) { acc += trans * starCol; trans = 0.0; hidden = true; }
  }

`;

/** [what to find in the room's shader, what to put there] */
const PATCHES = [
  ['  uniform float uHaloStrength, uHaloScale;\n', '  uniform float uHaloStrength, uHaloScale;\n' + UNIFORMS],
  // the disc's texture: more turbulence while the flare runs (uTurb 0 gives the room's own values)
  [`    float tt = uTime * 0.05;
    float n1 = vnoise(vec3(q * 0.9, tt + seed));
    float n2 = vnoise(vec3(q * 2.3, tt * 1.7 + seed + 5.0));
    float rr = uvR * (1.0 + 0.018 * (n2 - 0.5));`,
  `    float turb = uTurb;
    float tt = uTime * 0.05 * (1.0 + turb);
    float n1 = vnoise(vec3(q * 0.9, tt + seed));
    float n2 = vnoise(vec3(q * (2.3 + turb), tt * 1.7 + seed + 5.0));
    float rr = uvR * (1.0 + 0.018 * (1.0 + 2.0 * turb) * (n2 - 0.5));`],
  ['    return c * (0.6 + 0.55 * n1 + 0.25 * n2);', '    return c * (0.6 + 0.55 * n1 + (0.25 + 0.45 * turb) * n2);'],
  // the flare: the disc heats (towards the hot colour) and brightens; fresh debris lands as sheared spirals
  ['    col *= uBrightness * beam * fl;', `    float lum0 = dot(col, vec3(0.2126, 0.7152, 0.0722));
    // hotter: green and blue rise towards red (orange -> yellow-white), never through pink
    col *= mix(vec3(1.0), vec3(1.0, 1.8, 3.2), uHeat * 0.75) / (1.0 + 0.6 * uHeat);
    col *= 1.0 + uFlare;
    float om = uSpinW * w, I = 0.0;
    for (int i = 0; i < 8; i++) {
      vec4 A = uBlobA[i], B = uBlobB[i];
      float age = uEvT - A.z;
      if (A.w <= 0.0 || age < 0.0) continue;
      float rc = max(R_IN * 1.05, A.x - B.w * age);
      float wph = B.y + B.z * age;
      float ph = phi - (A.y + uSpinSign * om * age);
      ph = mod(ph + PI, 2.0 * PI) - PI;
      float dr = (r - rc) / B.x;
      I += A.w * exp(-dr * dr) * exp(-ph * ph / (wph * wph)) * exp(-age / 80.0) * smoothstep(0.0, 3.0, age);
    }
    col += uHotCol * I * (0.6 + 0.4 * vnoise(vec3(r * 2.0, phi * 4.0, uTime * 0.2)));
    col *= uBrightness * beam * fl;`],
  ['  vec3 blackHole(vec3 w, out bool captured) {', FUNCTIONS + '  vec3 blackHole(vec3 w, out bool captured) {'],
  // the weak-field branch: event objects along the production's ray, in two straight pieces
  [`    float b = uDist * sinT;
    if (cosT < 0.0 || b > R_MARCH) {
      // weak field: bend the ray toward the hole by the deflection from here to infinity
      float defl = (1.0 + cosT) / max(b, 1e-3);
      return space(rotateToward(w, uHoleDir, min(defl, 0.5)));
    }`,
  `    float b = uDist * sinT;
    vec3 acc = vec3(0.0); float trans = 1.0; bool hid = false;
    bool anyEv = uStarOn + uDebOn + uJetOn > 0.5;
    bool jetsHere = uJetOn > 0.5;
    if (jetsHere) {
      // per-ray gate: the straight ray from the ship against the jet axis; bending is allowed for by a margin
      vec3 c0 = uCamLocal, v0 = normalize(uToLocal * w), nn = cross(v0, uJetAxis);
      float nl = length(nn);
      if (nl > 1e-3) {
        float dist = abs(dot(c0, nn)) / nl;
        vec3 n2 = cross(uJetAxis, nn);
        float sRay = dot(-c0, n2) / dot(v0, n2);
        vec3 q = c0 + v0 * max(sRay, 0.0);
        float zc = abs(dot(q, uJetAxis));
        float wsc = 3.5 * (uJetW + zc * uJetOpen);
        float bend = 2.0 / max(b, 1.0) * abs(max(sRay, 0.0) - uDist);
        if (dist > 3.0 * wsc + bend + 2.0 && b > 6.0) jetsHere = false;
      }
    }
    if (cosT < 0.0 || b > R_MARCH) {
      // weak field: bend the ray toward the hole by the deflection from here to infinity
      float defl = (1.0 + cosT) / max(b, 1e-3);
      vec3 wOut = rotateToward(w, uHoleDir, min(defl, 0.5));
      if (anyEv) {
        // the weak-field ray as two straight pieces: in to the closest approach, then out, bent
        vec3 v0 = normalize(uToLocal * w);
        float L1 = max(0.0, uDist * cosT);
        straightPart(uCamLocal, v0, L1, jetsHere, acc, trans, hid);
        if (!hid) straightPart(uCamLocal + v0 * L1, normalize(uToLocal * wOut), 1e6, jetsHere, acc, trans, hid);
        return hid ? acc : acc + trans * space(wOut);
      }
      return space(wOut);
    }`],
  // the straight inbound piece, from the ship to the marched sphere
  ['      p += v * (-pv - sqrt(max(0.0, pv * pv - (pp - R_MARCH * R_MARCH))));',
    `      float sIn = -pv - sqrt(max(0.0, pv * pv - (pp - R_MARCH * R_MARCH)));
      if (anyEv) { straightPart(p, v, sIn, jetsHere, acc, trans, hid); if (hid) { return acc; } }
      p += v * sIn;`],
  ['    vec3 acc = vec3(0.0); float trans = 1.0; float minR = 1e9;',
    '    float minR = 1e9;\n    vec3 jp = p; float jt = trans;   // the jets are integrated along chords of a few steps'],
  ['      if (r < 1.0) { captured = true; return acc; }',
    '      if (r < 1.0) { if (jetsHere) acc += 0.5 * (jt + trans) * jetSeg(jp, p - jp); captured = true; return acc; }'],
  // the three surfaces a march segment may cross, in order along it: disc, debris sheet, star
  [`      if (sign(pn.y) != sign(p.y) && trans > 0.02) {
        vec3 hit = mix(p, pn, p.y / (p.y - pn.y));
        vec4 dc = disc(hit, normalize(v));
        acc += trans * dc.rgb;
        trans *= 1.0 - dc.a;
      }`,
  `      vec3 dseg = pn - p;
      float sD = 2.0, sB = 2.0, sS = 2.0; vec3 starCol = vec3(0.0);
      if (sign(pn.y) != sign(p.y)) sD = p.y / (p.y - pn.y);
      float h0 = dot(p, uOrbN), h1 = dot(pn, uOrbN);
      if (uDebOn > 0.5 && sign(h0) != sign(h1)) sB = h0 / (h0 - h1);
      float sh;
      if (uStarOn > 0.5 && starHit(p, dseg, 1.0, sh, starCol)) sS = sh;
      for (int k = 0; k < 3; k++) {
        float sm = min(sD, min(sB, sS));
        if (sm > 1.0 || trans <= 0.02) break;
        if (sm == sS) { acc += trans * starCol; trans = 0.0; sS = 2.0; break; }
        if (sm == sD) { vec4 dc = disc(mix(p, pn, sD), normalize(v)); acc += trans * dc.rgb; trans *= 1.0 - dc.a; sD = 2.0; }
        else { vec4 db = debris(mix(p, pn, sB), v); acc += trans * db.rgb; trans *= 1.0 - db.a; sB = 2.0; }
      }
      if (jetsHere && (i % ${JET_EVERY} == ${JET_EVERY - 1} || trans <= 0.0)) { acc += 0.5 * (jt + trans) * jetSeg(jp, pn - jp); jp = pn; jt = trans; }
      if (trans <= 0.0) return acc;`],
  // beyond the marched region the ray is a straight line: the far star, the debris sheet's outer part, the jets
  ['    vec3 vl = normalize(v);\n', `    vec3 vl = normalize(v);
    {
      if (jetsHere) acc += trans * (jetSeg(jp, p - jp) + jetSeg(p, vl * 900.0));
      float sS = 1e9, sB = 1e9; vec3 starCol;
      float sh;
      if (uStarOn > 0.5 && starHit(p, vl, 1e6, sh, starCol)) sS = sh;
      float h0 = dot(p, uOrbN), hv = dot(vl, uOrbN);
      if (uDebOn > 0.5 && abs(hv) > 1e-5 && -h0 / hv > 0.0) sB = -h0 / hv;
      if (sB < sS) { vec4 db = debris(p + vl * sB, vl); acc += trans * db.rgb; trans *= 1.0 - db.a; }
      if (sS < 1e8) { acc += trans * starCol; return acc; }
    }
`],
  // the soft cap eases while the flare runs, so the flare is brighter, not just flatter
  ['    col /= 1.0 + 0.4 * lum;', '    col /= 1.0 + uCapK * lum;'],
];

/** The event variant's GLSL. Throws if the room's shader no longer has a place a patch expects. */
export function eventFragmentShader() {
  let src = SKY_FRAGMENT_TEMPLATE;
  for (const [find, put] of PATCHES) {
    const at = src.indexOf(find);
    if (at < 0 || src.indexOf(find, at + 1) >= 0) throw new Error(`sky event shader: patch target ${at < 0 ? 'missing' : 'not unique'}: ${find.trim().slice(0, 60)}`);
    src = src.slice(0, at) + put + src.slice(at + find.length);
  }
  return finishSkyShader(src);
}

/** The event's own uniforms (values set by the timeline each frame). */
export function eventUniforms() {
  return {
    uEvT: { value: 0 },
    uStarOn: { value: 0 }, uStarPos: { value: new THREE.Vector3() }, uStarAxis: { value: new THREE.Vector3(1, 0, 0) },
    uStarA: { value: 1 }, uStarB: { value: 1 }, uStarCol: { value: new THREE.Vector3(1, 1, 1) }, uStarSeed: { value: 0 },
    uDebOn: { value: 0 }, uDebMap: { value: null }, uOrbN: { value: new THREE.Vector3(0, 1, 0) },
    uOrbE1: { value: new THREE.Vector3(1, 0, 0) }, uOrbE2: { value: new THREE.Vector3(0, 0, 1) },
    uMapRmax: { value: 160 }, uMapS: { value: 12 }, uMapWarp: { value: 1 }, uDebGain: { value: 1 }, uDebFade: { value: 1 },
    uFlare: { value: 0 }, uHeat: { value: 0 }, uTurb: { value: 0 }, uSpinW: { value: 0 }, uCapK: { value: 0.4 },
    uHotCol: { value: new THREE.Vector3(1, 1, 1) },
    uBlobA: { value: Array.from({ length: 8 }, () => new THREE.Vector4()) },
    uBlobB: { value: Array.from({ length: 8 }, () => new THREE.Vector4(1, 0.3, 0, 0)) },
    uJetOn: { value: 0 }, uJetAxis: { value: new THREE.Vector3(0, 1, 0) }, uJetLenP: { value: 0 }, uJetLenN: { value: 0 }, uJetW: { value: 1 },
    uJetOpen: { value: 0.04 }, uJetPow: { value: 0 }, uJetGamma: { value: 4 }, uJetKnot: { value: 0 }, uJetBoostP: { value: 1 }, uJetBoostN: { value: 1 },
  };
}
