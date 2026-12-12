// The room's look on top of its lights (Phase 7, D59).
//
// Adopted, and on by default:
//   - contact shading: screen-space ambient occlusion (GTAO) after the scene pass, radius 0.6 m. It follows the room
//     light: full with the lights on, 40 % in "moody", and switched off (no cost) with the lights off. The room is
//     static, so the AO is worked out again only when the view moves or something changes; frames that only animate
//     the neon, the sky or the screens reuse it.
//   - exposure: 0.92 with the lights on, back to 1 as the room light goes out (lights-off looks as before).
//   (The fill/key strengths are main.js's ROOM_LIGHT; the softer shadow edge is RoomShell's key light.)
//
// The dev command `look <what> <value>` tries other settings, until the next page load:
//   tone neutral|agx|aces       tone mapping (the output pass reads it every frame)
//   exposure <n>|auto           tone-mapping exposure (auto: the adopted one)
//   fill|key|env <n>            the base strengths of the hemisphere fill, the key light, the captured reflections
//   ao off|on|<radius> <blend>  the contact shading (on: the adopted one)
//   area off|on|<intensity>     soft rectangular lights under the ceiling's light panels (from the ceiling model)
//   shadow <radius>             softness of the key light's shadow edge
//   grade off|<vignette> <saturation>   a vignette and a saturation change after tone mapping
//   msaa <n>                    antialiasing samples of the scene pass (8 by default, D61; thin neon breaks up at 4)
//   recapture                   capture the reflections again (after changing lights)
//   probe                       log the glowing parts of the ceiling and the lamps (where the light panels are)
//   lm on|off|room|neon|fill|key|ibl|ao <n>|show   the baked light maps (LightMaps.js)
//   layout                      log where every loaded model sits in the room (for the asset agent's light bake)
//   show                       log the current settings and how often the AO was reused

import * as THREE from '../three.js';
import { GTAOPass } from '../../vendor/three/addons/GTAOPass.js';
import { ShaderPass } from '../../vendor/three/addons/ShaderPass.js';
import { RectAreaLightUniformsLib } from '../../vendor/three/addons/RectAreaLightUniformsLib.js';

const TONES = { neutral: THREE.NeutralToneMapping, agx: THREE.AgXToneMapping, aces: THREE.ACESFilmicToneMapping, none: THREE.NoToneMapping };

const AO_DEFAULT = { radius: 0.6, blend: 1 };
const EXPOSURE_DIP = 0.08;   // exposure 1 - 0.08 = 0.92 with the room light fully on

const GradeShader = {
  uniforms: { tDiffuse: { value: null }, vignette: { value: 0 }, saturation: { value: 1 } },
  vertexShader: /* glsl */`
    varying vec2 vUv;
    void main() { vUv = uv; gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0); }`,
  fragmentShader: /* glsl */`
    uniform sampler2D tDiffuse; uniform float vignette; uniform float saturation;
    varying vec2 vUv;
    void main() {
      vec4 c = texture2D(tDiffuse, vUv);
      float l = dot(c.rgb, vec3(0.2126, 0.7152, 0.0722));
      c.rgb = mix(vec3(l), c.rgb, saturation);
      vec2 d = (vUv - 0.5) * vec2(1.0, 0.75);
      c.rgb *= 1.0 - vignette * smoothstep(0.2, 0.75, length(d) * 1.4);
      gl_FragColor = c;
    }`,
};

/**
 * GTAO that keeps its result while the view and the room stay still: a frame whose camera matrices are unchanged and
 * that the render loop drew only for ambient animation (which moves no geometry) just multiplies the kept AO in.
 */
class CachedGTAOPass extends GTAOPass {
  constructor(scene, camera, width, height, isBusy) {
    super(scene, camera, width, height);
    this.isBusy = isBusy;
    this.stale = true;
    this.lastCamera = new Float64Array(32);
    this.recomputed = 0;
    this.reused = 0;
  }

  setSize(width, height) { super.setSize(width, height); this.stale = true; }

  render(renderer, writeBuffer, readBuffer, deltaTime, maskActive) {
    const w = this.camera.matrixWorld.elements, p = this.camera.projectionMatrix.elements;
    let same = !this.stale && !this.isBusy() && this.output === GTAOPass.OUTPUT.Default;
    for (let i = 0; same && i < 16; i++) if (this.lastCamera[i] !== w[i] || this.lastCamera[16 + i] !== p[i]) same = false;
    if (!same) {
      super.render(renderer, writeBuffer, readBuffer, deltaTime, maskActive);
      this.lastCamera.set(w); this.lastCamera.set(p, 16);
      this.stale = false;
      this.recomputed++;
      return;
    }
    // the same as GTAOPass's default output, without working the AO out again
    this.copyMaterial.uniforms.tDiffuse.value = readBuffer.texture;
    this.copyMaterial.blending = THREE.NoBlending;
    this._renderPass(renderer, this.copyMaterial, this.renderToScreen ? null : writeBuffer);
    this.blendMaterial.uniforms.intensity.value = this.blendIntensity;
    this.blendMaterial.uniforms.tDiffuse.value = this.pdRenderTarget.texture;
    this._renderPass(renderer, this.blendMaterial, this.renderToScreen ? null : writeBuffer);
    this.reused++;
  }
}

export class Look {
  /** @param o {renderer, scene, camera, composer, loop, lightBase, relight, recapture, invalidate} (relight: main's applyLighting) */
  constructor(o) {
    Object.assign(this, o);
    this.ao = null;
    this.aoSettings = { ...AO_DEFAULT };   // null: switched off by the dev command
    this.exposure = null;                   // a fixed exposure from the dev command; null: the adopted one
    this.grade = null;
    this.areas = [];
    this.areaIntensity = 0;
    this.state = {};
  }

  /** Called by applyLighting with the light switch's factors, so the look dims with the room. */
  applyLighting(L) {
    for (const a of this.areas) a.intensity = this.areaIntensity * L.room;
    this.renderer.toneMappingExposure = this.exposure ?? 1 - EXPOSURE_DIP * L.room;
    const on = !!this.aoSettings && L.room > 0.01;
    if (on && !this.ao) this.createAo();
    if (this.ao) {
      if (on && !this.ao.enabled) this.ao.stale = true;   // whatever moved while it was off
      this.ao.enabled = on;
      this.ao.blendIntensity = on ? this.aoSettings.blend * L.room : 0;
    }
  }

  createAo() {
    const dpr = this.renderer.getPixelRatio();
    const ao = this.ao = new CachedGTAOPass(this.scene, this.camera, window.innerWidth * dpr, window.innerHeight * dpr,
      () => this.loop.busy);
    // transparent things (window glass, holograms, popups) neither cast nor receive AO: hide them from its pass
    const hide = ao._overrideVisibility.bind(ao), restore = ao._restoreVisibility.bind(ao);
    let hidden = [];
    ao._overrideVisibility = () => {
      hide();
      hidden = [];
      this.scene.traverse((o) => { if (o.isMesh && o.visible && (o.material.transparent || o.userData.noAo)) { o.visible = false; hidden.push(o); } });
    };
    ao._restoreVisibility = () => { restore(); for (const o of hidden) o.visible = true; hidden = []; };
    this.composer.insertPass(ao, 1);   // after the scene pass, before the bloom
    this.updateAo();
  }

  updateAo() {
    if (!this.ao || !this.aoSettings) return;
    this.ao.updateGtaoMaterial({ radius: this.aoSettings.radius, distanceExponent: 1, thickness: 1, scale: 1, samples: 16, distanceFallOff: 1, screenSpaceRadius: false });
    this.ao.updatePdMaterial({ lumaPhi: 10, depthPhi: 2, normalPhi: 3, radius: 6, rings: 2, samples: 16 });
    this.ao.stale = true;
  }

  /** For the log: the AO's state and how often it was worked out again or reused. */
  describe() {
    const a = this.ao;
    const ao = !this.aoSettings ? 'off (dev)' : !a || !a.enabled ? `${this.aoSettings.radius} (idle: room light off)` : `${this.aoSettings.radius} x${a.blendIntensity.toFixed(2)}`;
    return `ao ${ao}${a ? `, recomputed ${a.recomputed}, reused ${a.reused}` : ''}, exposure ${this.renderer.toneMappingExposure.toFixed(2)}`;
  }

  command(arg) {
    const [what, ...rest] = String(arg || '').trim().split(/\s+/);
    const n = rest.map(Number);
    const r = this.renderer;
    switch (what) {
      case 'tone':
        if (!(rest[0] in TONES)) return `look: unknown tone '${rest[0]}'`;
        r.toneMapping = TONES[rest[0]]; this.state.tone = rest[0]; break;
      case 'exposure':
        this.exposure = Number.isFinite(n[0]) && n[0] > 0 ? n[0] : null;
        this.state.exposure = this.exposure ?? 'auto'; break;
      case 'fill': case 'key': case 'env':
        if (!Number.isFinite(n[0])) return `look: ${what} needs a number`;
        this.lightBase[what] = n[0]; this.state[what] = n[0]; break;
      case 'ao': this.setAo(rest); break;
      case 'area': this.setArea(rest); break;
      case 'shadow': {
        const key = this.scene.getObjectByName('key-light');
        if (key && Number.isFinite(n[0])) { key.shadow.radius = n[0]; r.shadowMap.needsUpdate = true; this.state.shadow = n[0]; }
        break;
      }
      case 'grade': this.setGrade(rest); break;
      case 'msaa': {
        const gl = r.getContext(), max = gl.getParameter(gl.MAX_SAMPLES);
        if (!Number.isFinite(n[0])) return `look: msaa needs a number (this GPU allows up to ${max})`;
        const samples = Math.max(0, Math.min(max, Math.round(n[0])));
        // the scene pass draws into these; disposed, they are made again with the new count on their next use
        for (const rt of [this.composer.renderTarget1, this.composer.renderTarget2]) { rt.samples = samples; rt.dispose(); }
        if (this.ao) this.ao.stale = true;
        this.state.msaa = `${samples} (max ${max})`;
        break;
      }
      case 'recapture': this.recapture(); return 'look: reflections captured again';
      case 'probe': return this.probe();
      case 'layout': return this.layout();
      case 'lm': {   // the baked light maps' strengths (LightMaps.js)
        if (!this.lightMaps) return 'look lm: no light maps';
        const s = this.lightMaps.command(rest);
        this.relight();
        return s;
      }
      case 'show': break;
      default: return `look: unknown '${what}'`;
    }
    this.relight();
    return `look: ${JSON.stringify(this.state)}; ${this.describe()}`;
  }

  setAo(args) {
    if (args[0] === 'off') { this.aoSettings = null; if (this.ao) this.ao.enabled = false; this.state.ao = 'off'; return; }
    const radius = Number(args[0]), blend = Number(args[1]);
    this.aoSettings = {
      radius: Number.isFinite(radius) && radius > 0 ? radius : AO_DEFAULT.radius,
      blend: Number.isFinite(blend) ? blend : AO_DEFAULT.blend,
    };
    this.updateAo();
    this.state.ao = `${this.aoSettings.radius} ${this.aoSettings.blend}`;
  }

  setArea(args) {
    if (args[0] === 'off') { this.areaIntensity = 0; for (const a of this.areas) a.visible = false; this.state.area = 'off'; return; }
    if (!this.areas.length) {
      RectAreaLightUniformsLib.init();
      for (const p of this.panels()) {
        const l = new THREE.RectAreaLight(0xffffff, 0, p.w, p.d);
        l.position.set(p.x, p.y - 0.02, p.z);
        l.lookAt(p.x, 0, p.z);
        l.name = 'look-area';
        this.scene.add(l);
        this.areas.push(l);
      }
    }
    for (const a of this.areas) a.visible = true;
    this.areaIntensity = Number.isFinite(Number(args[0])) ? Number(args[0]) : 6;
    this.state.area = `${this.areaIntensity} x${this.areas.length}`;
  }

  setGrade(args) {
    if (args[0] === 'off') { if (this.grade) this.grade.enabled = false; this.state.grade = 'off'; return; }
    if (!this.grade) { this.grade = new ShaderPass(GradeShader); this.composer.addPass(this.grade); }
    this.grade.enabled = true;
    this.grade.uniforms.vignette.value = Number(args[0]) || 0;
    this.grade.uniforms.saturation.value = Number.isFinite(Number(args[1])) ? Number(args[1]) : 1;
    this.state.grade = `${this.grade.uniforms.vignette.value} ${this.grade.uniforms.saturation.value}`;
  }

  /** Glowing, light-coloured (not neon-blue) parts near the ceiling: the light panels. Merged per mesh. */
  panels() {
    const out = [];
    this.scene.updateMatrixWorld(true);
    this.scene.traverse((o) => {
      if (!o.isMesh || !o.material || !o.material.emissive) return;
      const m = o.material, e = m.emissive;
      if (e.r + e.g + e.b < 0.01 && !m.emissiveMap) return;
      const box = new THREE.Box3().setFromObject(o);
      if (box.max.y < 2.6) return;
      const s = box.getSize(new THREE.Vector3()), c = box.getCenter(new THREE.Vector3());
      // flat, wide, white parts only: a light panel or diffuser (not the neon, not a wall with a glow map)
      if (m.emissiveMap || Math.min(e.r, e.g, e.b) < 0.6 || Math.min(s.x, s.z) < 0.12 || s.y > 0.1) return;
      out.push({ x: c.x, y: box.min.y, z: c.z, w: s.x, d: s.z, name: o.name });
    });
    if (!out.length) out.push({ x: 0, y: 3.4, z: -1, w: 2.4, d: 1.2, name: '(stand-in)' });
    return out;
  }

  /** Where every loaded model sits in the room (for a light bake of the assembled room): world position, turn, scale. */
  layout() {
    const lines = [];
    this.scene.updateMatrixWorld(true);
    const p = new THREE.Vector3(), q = new THREE.Quaternion(), s = new THREE.Vector3(), e = new THREE.Euler();
    this.scene.traverse((o) => {
      if (!/^(model|shell|prop):/.test(o.name)) return;
      o.matrixWorld.decompose(p, q, s);
      e.setFromQuaternion(q, 'YXZ');
      const f = (v) => v.toArray().map((x) => x.toFixed(4)).join(',');
      const deg = [e.x, e.y, e.z].map((a) => (a * 180 / Math.PI).toFixed(3)).join(',');
      lines.push(`${o.name}|pos ${f(p)}|rotYXZ deg ${deg}|scale ${f(s)}`);
    });
    return `look layout: ${lines.length} model(s): ${lines.join(' ;; ')}`;
  }

  probe() {
    const lines = [];
    this.scene.updateMatrixWorld(true);
    this.scene.traverse((o) => {
      if (!o.isMesh || !o.material || !o.material.emissive) return;
      const m = o.material, e = m.emissive;
      if (e.r + e.g + e.b < 0.01 && !m.emissiveMap) return;
      const box = new THREE.Box3().setFromObject(o);
      if (box.max.y < 2.4) return;
      const f = (v) => v.toArray().map((x) => x.toFixed(2)).join(',');
      lines.push(`${o.name}|${m.name}|#${e.getHexString()}${m.emissiveMap ? '+map' : ''}|min ${f(box.min)}|max ${f(box.max)}`);
    });
    return `look probe: ${lines.length} glowing part(s) above 2.4 m: ${lines.join(' ;; ')}`;
  }
}
