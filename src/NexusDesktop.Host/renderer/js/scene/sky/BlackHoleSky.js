import * as THREE from '../../three.js';

// The sky outside the window: a star field and a black hole, both drawn live. The viewer slowly orbits the hole,
// against the disc's spin: the stars turn around the hole's axis and the hole bends them into arcs as they pass.
//
// Physics (units: Schwarzschild radius = 1). Each pixel's ray starts at the viewer, at distance D from the hole, and is
// bent by a = -1.5 h^2 p / |p|^5 (h = |p x v|, conserved), integrated with leapfrog steps that grow with distance.
// Rays that never come near the hole use the weak-field result (deflection (1 + cos theta) / b), so the whole sky is
// lensed without marching every pixel. Inside the marched region the disc (r = 3 .. 12) is sampled where a ray
// crosses its plane, so the far side appears arched over the shadow and a thin ring forms around it.
//
// Every look value (size, tilt, colours via the texture, spin, glow, ...) comes from the user's blackhole-settings.txt;
// this file has no artistic defaults. Missing settings or textures disable the black hole and log why.

const R_IN = 3, R_OUT = 12, R_MARCH = 20;   // R_MARCH: the least the marched radius may be (uRMarch)
/** One orbit around the hole, in seconds (the stars' drift speed). */
export const ORBIT_SECONDS = 1200;
const SHEAR = { none: 0, natural: 1.5, strong: 2.5 };
const CONTRAST = { none: 0, subtle: 0.35, realistic: 1 };
const REQUIRED = ['size', 'height', 'sideways', 'tilt', 'roll', 'spin_direction', 'spin_seconds', 'spin_shear',
  'disc_brightness', 'side_contrast', 'ring_boost', 'halo_colour', 'halo_strength', 'flicker'];

/** Parses blackhole-settings.txt ("name: value" lines). Throws with a readable message if a value is missing or invalid. */
export function parseBlackHoleSettings(text) {
  const raw = {};
  for (const line of text.split(/\r?\n/)) {
    const m = /^\s*([a-z_]+)\s*:\s*(.*?)\s*$/.exec(line);
    if (m) raw[m[1]] = m[2];
  }
  const missing = REQUIRED.filter((k) => raw[k] === undefined || raw[k] === '');
  if (missing.length) throw new Error(`missing values: ${missing.join(', ')}`);
  const num = (k, lo, hi) => {
    const v = Number(raw[k]);
    if (!Number.isFinite(v) || v < lo || v > hi) throw new Error(`${k} must be a number from ${lo} to ${hi} (got '${raw[k]}')`);
    return v;
  };
  const pick = (k, table) => {
    if (!(raw[k] in table)) throw new Error(`${k} must be one of ${Object.keys(table).join(', ')} (got '${raw[k]}')`);
    return table[raw[k]];
  };
  if (!/^#[0-9a-fA-F]{6}$/.test(raw.halo_colour)) throw new Error(`halo_colour must be a colour like #FF9B42 (got '${raw.halo_colour}')`);
  return {
    size: num('size', 10, 70), height: num('height', 0, 30), sideways: num('sideways', -30, 30),
    tilt: num('tilt', 0, 90), roll: num('roll', -45, 45),
    spinSign: pick('spin_direction', { clockwise: -1, counterclockwise: 1 }),
    spinSeconds: num('spin_seconds', 10, 600), shear: pick('spin_shear', SHEAR),
    discBrightness: num('disc_brightness', 0.5, 3), sideContrast: pick('side_contrast', CONTRAST),
    ringBoost: num('ring_boost', 0, 2), haloColour: raw.halo_colour, haloStrength: num('halo_strength', 0, 1),
    flicker: num('flicker', 0, 0.3),
  };
}

const vertexShader = /* glsl */`
  varying vec3 vDir;
  void main() {
    vDir = position;
    vec4 p = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
    gl_Position = p.xyww; // on the far plane: drawn behind everything, never clipped
  }`;

// The fragment shader before its constants are filled in: the sky event (events/tde-shader.js) builds its variant from
// this same text, so the two can never drift apart.
export const SKY_FRAGMENT_TEMPLATE = /* glsl */`
  precision highp float;
  varying vec3 vDir;

  uniform float uTime;
  uniform float uPixelAngle;          // radians per screen pixel (for star size and texture detail)
  uniform mat3 uOrbit;                // the viewer's orbit: turns the star field around the hole's axis

  uniform float uHole;                // 0 = no black hole
  uniform mat3 uToLocal;              // world -> hole frame (rows: disc x axis, disc normal, disc z axis)
  uniform vec3 uCamLocal;             // the viewer in the hole frame
  uniform vec3 uHoleDir;              // world direction to the hole
  uniform float uDist;                // viewer distance, in Schwarzschild radii
  uniform float uMarchFar;
  uniform float uRMarch;              // rays are marched inside this radius: just past the viewer, so every ray through the window is
  uniform sampler2D uDisc;
  uniform float uDiscSize;            // texture width in px
  uniform float uDiscFlipY;           // -1 for a KTX2 disc (stored top-down), 1 for a PNG
  uniform float uSpinPhaseA, uSpinPhaseB, uSpinBlend, uShear, uSpinSign;
  uniform float uBrightness, uContrast, uRingBoost, uFlicker;
  uniform vec3 uRingColour, uHaloColour;
  uniform float uHaloStrength, uHaloScale;

  const float PI = 3.14159265;

  float hash(vec3 p) { p = fract(p * 0.3183099 + 0.1); p *= 17.0; return fract(p.x * p.y * p.z * (p.x + p.y + p.z)); }

  // smooth value noise, 0..1
  float vnoise(vec3 x) {
    vec3 i = floor(x), f = fract(x);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(mix(hash(i), hash(i + vec3(1, 0, 0)), f.x), mix(hash(i + vec3(0, 1, 0)), hash(i + vec3(1, 1, 0)), f.x), f.y),
               mix(mix(hash(i + vec3(0, 0, 1)), hash(i + vec3(1, 0, 1)), f.x), mix(hash(i + vec3(0, 1, 1)), hash(i + vec3(1, 1, 1)), f.x), f.y), f.z);
  }

  // One layer of stars on a cube-map grid: each cube face is split into N x N cells, at most one star per cell, kept
  // away from the cell edges so no star is ever cut off. Stars are pixel-sized points, so they stay sharp in motion.
  vec3 starLayer(vec3 d, float N, float density, float gain, float seed) {
    vec3 a = abs(d);
    vec2 uv; float face;
    if (a.x >= a.y && a.x >= a.z) { uv = d.yz / a.x; face = d.x > 0.0 ? 0.0 : 1.0; }
    else if (a.y >= a.z)          { uv = d.xz / a.y; face = d.y > 0.0 ? 2.0 : 3.0; }
    else                          { uv = d.xy / a.z; face = d.z > 0.0 ? 4.0 : 5.0; }
    vec2 c = floor((uv * 0.5 + 0.5) * N);
    vec3 id = vec3(c, face * 131.0 + seed);
    if (hash(id) > density) return vec3(0.0);
    vec2 suv = (c + 0.25 + 0.5 * vec2(hash(id + 1.3), hash(id + 2.7))) / N * 2.0 - 1.0;
    vec3 sd = face < 1.5 ? vec3(sign(d.x), suv) : face < 3.5 ? vec3(suv.x, sign(d.y), suv.y) : vec3(suv, sign(d.z));
    float dist = length(d - normalize(sd));            // angle to the star, radians
    float size = max(uPixelAngle * 0.8, 0.0001);
    float m = pow(hash(id + 9.1), 6.0);                // most stars faint, a few bright
    float b = exp(-dist * dist / (size * size)) * gain * (0.15 + 2.5 * m);
    float t = hash(id + 3.3);                           // star colours: orange, warm white, white, blue-white
    vec3 tint = t < 0.12 ? vec3(1.0, 0.75, 0.5) : t < 0.4 ? vec3(1.0, 0.92, 0.82) : t < 0.82 ? vec3(0.93, 0.95, 1.0) : vec3(0.7, 0.8, 1.0);
    return tint * b;
  }

  // The sky behind the hole: stars only. A faint band where small stars crowd together gives the sky a direction.
  vec3 space(vec3 d) {
    d = uOrbit * d;
    float band = exp(-pow(dot(d, normalize(vec3(0.35, 0.8, 0.45))) / 0.28, 2.0)) * (0.5 + 0.8 * vnoise(d * 6.0));
    return starLayer(d, 70.0, 0.125, 1.0, 0.0)
         + starLayer(d, 180.0, 0.15, 0.45, 17.0)
         + starLayer(d, 420.0, 0.015 + 0.175 * band, 0.2, 43.0);
  }

  vec3 rotateToward(vec3 v, vec3 target, float angle) {
    vec3 perp = target - dot(target, v) * v;
    float l = length(perp);
    if (l < 1e-6) return v;
    return normalize(v * cos(angle) + perp / l * sin(angle));
  }

  // The user's disc texture, plus motion the eye can follow: brightness clumps and a gentle radial slither that
  // travel with the flow (a is the angle in the disc's own rotating frame) and slowly evolve over time.
  vec3 plasma(float a, float r, float uvR, float lod, float seed) {
    vec2 q = r * vec2(cos(a), sin(a));
    float tt = uTime * 0.05;
    float n1 = vnoise(vec3(q * 0.9, tt + seed));
    float n2 = vnoise(vec3(q * 2.3, tt * 1.7 + seed + 5.0));
    float rr = uvR * (1.0 + 0.018 * (n2 - 0.5));
    vec3 c = textureLod(uDisc, 0.5 + rr * vec2(cos(a), uDiscFlipY * sin(a)), lod).rgb;
    return c * (0.6 + 0.55 * n1 + 0.25 * n2);
  }

  vec4 disc(vec3 hit, vec3 rayDir) {
    float r = length(hit.xz);
    if (r < R_IN * 0.92 || r > R_OUT) return vec4(0.0);
    float phi = atan(hit.z, hit.x);
    float w = pow(R_IN / r, uShear);              // angular speed relative to the inner edge
    // two phases, cross-faded, so differential rotation never winds the texture up (flow-map technique)
    float a1 = phi - uSpinSign * uSpinPhaseA * w, a2 = phi - uSpinSign * uSpinPhaseB * w;
    float uvR = 0.5 * r / R_OUT;
    float lod = log2(max(1.0, uDiscSize * uPixelAngle * uDist / (2.0 * R_OUT)));
    vec3 c1 = plasma(a1, r, uvR, lod, 0.0);
    vec3 c2 = plasma(a2, r, uvR, lod, 31.7);
    vec3 col = mix(c1, c2, uSpinBlend);
    // relativistic beaming: the side moving toward the viewer is brighter
    float beta = sqrt(0.5 / r);
    vec3 tangent = uSpinSign * normalize(vec3(-hit.z, 0.0, hit.x));
    float g = sqrt(1.0 - beta * beta) / (1.0 - beta * dot(tangent, -rayDir));
    float beam = mix(1.0, g * g * g, uContrast);
    float fl = 1.0 + uFlicker * sin(uTime * 0.9 + phi * 3.0 + r) * sin(uTime * 0.37 - phi * 5.0);
    col *= uBrightness * beam * fl;
    float alpha = clamp(max(col.r, max(col.g, col.b)) * 1.5, 0.0, 1.0);
    return vec4(col, alpha);
  }

  vec3 blackHole(vec3 w, out bool captured) {
    captured = false;
    float cosT = dot(w, uHoleDir);
    float sinT = sqrt(max(0.0, 1.0 - cosT * cosT));
    float b = uDist * sinT;
    if (cosT < 0.0 || b > R_MARCH) {
      // weak field: bend the ray toward the hole by the deflection from here to infinity
      float defl = (1.0 + cosT) / max(b, 1e-3);
      return space(rotateToward(w, uHoleDir, min(defl, 0.5)));
    }
    vec3 p = uCamLocal, v = normalize(uToLocal * w);
    // Out here the ray is straight but for weak-field bending: jump to where it enters the marched sphere and bend it
    // by what it gathers on the way, (cosT - sqrt(1 - b^2/R^2)) / b. Outgoing rays get the matching remainder below,
    // so a ray grazing the sphere gets exactly the weak-field total and there is no seam at b = R_MARCH.
    float pv = dot(p, v), pp = dot(p, p);
    if (pp > R_MARCH * R_MARCH) {
      vec3 toHole0 = -p / sqrt(pp);
      p += v * (-pv - sqrt(max(0.0, pv * pv - (pp - R_MARCH * R_MARCH))));
      float bb = max(b, 1e-3);
      v = rotateToward(v, toHole0, (cosT - sqrt(max(0.0, 1.0 - bb * bb / (R_MARCH * R_MARCH)))) / bb);
    }
    float h2 = dot(cross(p, v), cross(p, v));
    vec3 acc = vec3(0.0); float trans = 1.0; float minR = 1e9;
    float y0 = p.y;
    for (int i = 0; i < 220; i++) {
      float r = length(p);
      minR = min(minR, r);
      if (r < 1.0) { captured = true; return acc; }              // fell in: the shadow
      if (r > R_MARCH && dot(p, v) > 0.0) break;                 // left the strong field, heading out
      // as before inside 16 Rs (the hole, the disc); longer strides out where the field is weak, now that the march reaches
      // past the viewer (uRMarch)
      float dt = clamp(0.09 * r + uMarchFar * max(0.0, r - 16.0), 0.02, mix(3.0, 12.0, step(0.001, uMarchFar)));
      vec3 a = -1.5 * h2 * p / pow(r * r, 2.5);
      v += a * (0.5 * dt);
      vec3 pn = p + v * dt;
      float rn = length(pn);
      v += -1.5 * h2 * pn / pow(rn * rn, 2.5) * (0.5 * dt);
      if (sign(pn.y) != sign(p.y) && trans > 0.02) {
        vec3 hit = mix(p, pn, p.y / (p.y - pn.y));
        vec4 dc = disc(hit, normalize(v));
        acc += trans * dc.rgb;
        trans *= 1.0 - dc.a;
      }
      p = pn;
    }
    vec3 vl = normalize(v);
    // remaining weak-field bending beyond the marched region
    vec3 toHole = -normalize(p);
    float bOut = length(cross(p, vl));
    vl = rotateToward(vl, toHole, (1.0 + dot(vl, toHole)) / max(bOut, 1e-3));
    vec3 outWorld = transpose(uToLocal) * vl;
    vec3 col = acc + trans * space(outWorld);
    // thin bright ring: rays that skimmed the photon sphere (r = 1.5) and escaped
    col += uRingBoost * uRingColour * exp(-max(0.0, minR - 1.5) / 0.06) * step(1.5, minR + 0.02);
    return col;
  }

  void main() {
    vec3 w = normalize(vDir);
    vec3 col;
    if (uHole > 0.5) {
      bool captured;
      col = blackHole(w, captured);
      // soft glow around the disc; never inside the shadow, which stays black
      float ang = acos(clamp(dot(w, uHoleDir), -1.0, 1.0));
      if (!captured) col += uHaloColour * uHaloStrength * exp(-ang / uHaloScale);
    } else {
      col = space(w);
    }
    // soft cap: the beamed side can be ~10x brighter than white; capped near 2.5 it still blooms gently but no longer
    // floods the shadow. The output pass tone-maps the whole frame afterwards.
    float lum = dot(col, vec3(0.2126, 0.7152, 0.0722));
    col /= 1.0 + 0.4 * lum;
    gl_FragColor = vec4(col, 1.0);
    #include <colorspace_fragment>
  }`;
/** Fills in the radii (R_IN, R_OUT as GLSL float literals; R_MARCH as the uniform uRMarch, which follows the viewer's distance) */
export const finishSkyShader = (src) => src.replace(/R_IN/g, R_IN.toFixed(1)).replace(/R_OUT/g, R_OUT.toFixed(1)).replace(/R_MARCH/g, 'uRMarch');
const fragmentShader = finishSkyShader(SKY_FRAGMENT_TEMPLATE);

export class BlackHoleSky {
  /**
   * @param {object} o
   * @param {THREE.Vector3} o.seat   the viewer's position (the sky is centred on it)
   * @param {THREE.Vector3} o.ahead  horizontal world direction the panorama centre and the hole's sideways=0 face
   */
  constructor({ seat, ahead, camera, renderer }) {
    this.camera = camera;
    this.renderer = renderer;
    this.ahead = ahead.clone().setY(0).normalize();
    this.settings = null;
    this.orbitSeconds = ORBIT_SECONDS;
    this.orbitAxis = new THREE.Vector3(0, 1, 0);   // the disc's normal once the hole is set
    this.orbitSign = 1;
    this.uniforms = {
      uTime: { value: 0 }, uPixelAngle: { value: 0.001 },
      uOrbit: { value: new THREE.Matrix3() },
      uHole: { value: 0 }, uToLocal: { value: new THREE.Matrix3() }, uCamLocal: { value: new THREE.Vector3() },
      uHoleDir: { value: new THREE.Vector3(0, 0, -1) }, uDist: { value: 40 }, uRMarch: { value: R_MARCH }, uMarchFar: { value: 0.3 },
      uDisc: { value: null }, uDiscSize: { value: 4096 }, uDiscFlipY: { value: 1 },
      uSpinPhaseA: { value: 0 }, uSpinPhaseB: { value: 0 }, uSpinBlend: { value: 0 }, uShear: { value: 0 }, uSpinSign: { value: 1 },
      uBrightness: { value: 1 }, uContrast: { value: 0 }, uRingBoost: { value: 0 }, uFlicker: { value: 0 },
      uRingColour: { value: new THREE.Color(1, 1, 1) }, uHaloColour: { value: new THREE.Color(0, 0, 0) },
      uHaloStrength: { value: 0 }, uHaloScale: { value: 0.2 },
    };
    const mat = new THREE.ShaderMaterial({
      uniforms: this.uniforms, vertexShader, fragmentShader,
      side: THREE.BackSide, depthWrite: false, depthTest: true, fog: false,
    });
    this.mesh = new THREE.Mesh(new THREE.SphereGeometry(30, 48, 24), mat);
    this.mesh.name = 'sky';
    this.mesh.position.copy(seat);
    this.mesh.renderOrder = 1000;       // after the room, so only pixels the window leaves visible are shaded
    this.mesh.frustumCulled = false;
    this.mesh.onBeforeRender = () => this.updateView();
  }

  setBlackHole(settings, discTexture) {
    discTexture.colorSpace = THREE.SRGBColorSpace;
    // a compressed (KTX2) disc brings its own mipmaps; the GPU cannot generate them for compressed data
    if (!discTexture.isCompressedTexture) discTexture.generateMipmaps = true;
    discTexture.minFilter = THREE.LinearMipmapLinearFilter;
    const s = this.settings = settings, u = this.uniforms, DEG = Math.PI / 180;

    // direction to the hole: 'sideways' degrees to the right of ahead, 'height' degrees up
    const up = new THREE.Vector3(0, 1, 0);
    const f = this.ahead.clone().applyAxisAngle(up, -s.sideways * DEG);
    const right0 = new THREE.Vector3().crossVectors(f, up).normalize();
    f.applyAxisAngle(right0, s.height * DEG).normalize();
    // disc frame: tilt 0 = edge-on (normal perpendicular to the view), tilt 90 = face-on; then roll around the view axis
    const right = new THREE.Vector3().crossVectors(f, up).normalize();
    const u0 = new THREE.Vector3().crossVectors(right, f).normalize();
    const n = u0.clone().multiplyScalar(Math.cos(s.tilt * DEG)).addScaledVector(f, -Math.sin(s.tilt * DEG)).normalize();
    n.applyAxisAngle(f, s.roll * DEG);
    right.applyAxisAngle(f, s.roll * DEG);
    const ez = new THREE.Vector3().crossVectors(right, n).normalize();
    // rows of the world->local matrix are the local axes
    u.uToLocal.value.set(right.x, right.y, right.z, n.x, n.y, n.z, ez.x, ez.y, ez.z);
    const dist = R_OUT / Math.tan(s.size / 2 * DEG);   // the disc's width spans 'size' degrees
    u.uDist.value = dist;
    // 14.12.: the marched sphere reaches just past the viewer. At a fixed 20 Rs its edge showed as a faint arc across the
    // window (the weak-field ray outside it bends a little differently), and an event's star lost its glow crossing it
    u.uRMarch.value = Math.max(R_MARCH, dist * 1.02);
    u.uCamLocal.value.copy(f.clone().multiplyScalar(-dist)).applyMatrix3(u.uToLocal.value);
    u.uHoleDir.value.copy(f);

    u.uDisc.value = discTexture;
    u.uDiscSize.value = discTexture.image.width;
    u.uDiscFlipY.value = discTexture.userData.flipV ? -1 : 1;
    u.uShear.value = s.shear;
    u.uSpinSign.value = s.spinSign;
    u.uBrightness.value = s.discBrightness;
    u.uContrast.value = s.sideContrast;
    u.uRingBoost.value = s.ringBoost;
    u.uFlicker.value = s.flicker;
    u.uHaloColour.value.set(s.haloColour).convertSRGBToLinear();
    u.uHaloStrength.value = s.haloStrength;
    u.uHaloScale.value = s.size / 2 * DEG * 0.35;   // falls to ~6 % at the disc's edge
    u.uRingColour.value.copy(this.ringColourFrom(discTexture));
    u.uHole.value = 1;
    // orbit against the disc: the disc turns by -spinSign around its normal, the viewer by +spinSign
    this.orbitAxis.copy(n);
    this.orbitSign = s.spinSign;
  }

  /** The ring takes the colour of the disc's inner edge (the user's texture), averaged around the ring. */
  ringColourFrom(texture) {
    const d = this.pixels256(texture);
    let r = 0, gg = 0, b = 0, k = 0;
    for (let i = 0; i < 64; i++) {
      const a = i / 64 * Math.PI * 2, x = Math.round(128 + Math.cos(a) * 128 * 0.29), y = Math.round(128 + Math.sin(a) * 128 * 0.29);
      const o = (y * 256 + x) * 4; r += d[o]; gg += d[o + 1]; b += d[o + 2]; k++;
    }
    return new THREE.Color(r / k / 255, gg / k / 255, b / k / 255).convertSRGBToLinear();
  }

  /** The texture at 256x256 as sRGB bytes. A PNG is drawn on a canvas; a compressed (KTX2) texture has no image a
   *  canvas can draw, so the GPU draws it into a small sRGB target that is read back (rows bottom-up, which the
   *  ring average, a full circle around the centre, does not notice). */
  pixels256(texture) {
    if (!texture.isCompressedTexture) {
      const cv = document.createElement('canvas');
      cv.width = cv.height = 256;
      const g = cv.getContext('2d');
      g.drawImage(texture.image, 0, 0, 256, 256);
      return g.getImageData(0, 0, 256, 256).data;
    }
    const rt = new THREE.WebGLRenderTarget(256, 256);
    rt.texture.colorSpace = THREE.SRGBColorSpace;
    const scene = new THREE.Scene(), cam = new THREE.OrthographicCamera(-1, 1, 1, -1, 0, 1);
    const quad = new THREE.Mesh(new THREE.PlaneGeometry(2, 2), new THREE.MeshBasicMaterial({ map: texture, toneMapped: false }));
    scene.add(quad);
    const prev = this.renderer.getRenderTarget();
    this.renderer.setRenderTarget(rt);
    this.renderer.render(scene, cam);
    this.renderer.setRenderTarget(prev);
    const d = new Uint8Array(256 * 256 * 4);
    this.renderer.readRenderTargetPixels(rt, 0, 0, 256, 256, d);
    quad.geometry.dispose(); quad.material.dispose(); rt.dispose();
    return d;
  }

  updateView() {
    const h = this.renderer.getDrawingBufferSize(new THREE.Vector2()).y;
    this.uniforms.uPixelAngle.value = (this.camera.fov * Math.PI / 180) / h;
  }

  /** Ambient animation (only in the Active state). */
  ambient(dt, t) {
    const u = this.uniforms;
    u.uTime.value = t % 3600;
    // the orbit: a viewer ray w sees the star direction R(axis, angle) w
    const angle = this.orbitSign * 2 * Math.PI * (t % this.orbitSeconds) / this.orbitSeconds;
    u.uOrbit.value.setFromMatrix4(new THREE.Matrix4().makeRotationAxis(this.orbitAxis, angle));
    if (this.settings) {
      // two spin phases cycling over P seconds and cross-fading, so sheared rotation never accumulates
      const P = 4 * this.settings.spinSeconds, w = 2 * Math.PI / this.settings.spinSeconds;
      const ta = t % P, tb = (t + P / 2) % P;
      u.uSpinPhaseA.value = ta * w;
      u.uSpinPhaseB.value = tb * w;
      u.uSpinBlend.value = Math.abs(ta / P - 0.5) * 2;  // 1 when phase A is about to wrap, 0 when B is
    }
  }

  dispose() {
    this.mesh.geometry.dispose();
    this.mesh.material.dispose();
    this.uniforms.uDisc.value?.dispose();
  }
}
