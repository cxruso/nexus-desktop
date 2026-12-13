import * as THREE from '../../../three.js';

// Interference on the room's displays while a star approaches (D84/D88): short glitches (rows slipping sideways, colour
// channels apart, cells showing other cells, scanlines, a flicker) on one visible display at a time, in a part of it.
//
// The displays are the canvas-drawn panels (desk screens, clock, readouts) and the window holograms (their content and
// line layers glitch together). Their own materials are never changed: at arming, each gets a patched copy, compiled in
// the background; during a glitch (60-250 ms) the copy stands in for the original, with the original's current colour,
// opacity and texture, and the original goes back right after. Text, data, geometry and picking are untouched, so
// nothing the user reads or clicks is affected. Disarming (stage C, or the event's end) drops the copies: no cost after.

const GLITCH_FRAGMENT = /* glsl */`
#ifdef USE_MAP
  vec2 guv = vMapUv;
  vec4 GA = uGlitchArea;
  float inA = uGlitchOn * step(GA.x, guv.x) * step(guv.x, GA.z) * step(GA.y, guv.y) * step(guv.y, GA.w);
  float gseed = uGlitchSeed;
  // some rows slip sideways
  float row = floor(guv.y * 48.0);
  float hr = fract(sin(row * 12.9898 + gseed) * 43758.5453);
  float tear = (hr - 0.5) * 2.0 * uGlitchShift * step(0.5, hr);
  // a few cells show another cell's content
  vec2 cell = floor(guv * vec2(24.0, 12.0));
  float hb = fract(sin(dot(cell, vec2(127.1, 311.7)) + gseed * 1.7) * 43758.5453);
  vec2 jump = (vec2(fract(hb * 7.13), fract(hb * 3.71)) - 0.5) * 0.12 * step(1.0 - uGlitchBlocks, hb);
  vec2 uvG = guv + inA * (vec2(tear, 0.0) + jump);
  float sp = uGlitchSplit * inA;
  vec4 c0 = texture2D(map, uvG), cr = texture2D(map, uvG + vec2(sp, 0.0)), cb = texture2D(map, uvG - vec2(sp, 0.0));
  vec4 sampledDiffuseColor = vec4(cr.r, c0.g, cb.b, max(c0.a, max(cr.a, cb.a)));
  // scanlines and a flicker over the hit area
  sampledDiffuseColor.rgb *= (1.0 - inA * uGlitchScan * step(0.5, fract(guv.y * 90.0))) * (1.0 + inA * uGlitchFlash);
  diffuseColor *= sampledDiffuseColor;
#endif
`;

export class ScreenInterference {
  constructor({ scene, camera, renderer }) {
    this.scene = scene; this.camera = camera; this.renderer = renderer;
    this.uniforms = {
      uGlitchOn: { value: 0 }, uGlitchArea: { value: new THREE.Vector4(0, 0, 1, 1) }, uGlitchSeed: { value: 0 },
      uGlitchShift: { value: 0 }, uGlitchSplit: { value: 0 }, uGlitchBlocks: { value: 0 }, uGlitchScan: { value: 0 }, uGlitchFlash: { value: 0 },
    };
    this.displays = null;   // while armed: [{ meshes: [{ mesh, clone, orig }] }]
    this.schedule = null;
    this.current = null;    // { g, display }
    this.frustum = new THREE.Frustum();
  }

  get armed() { return !!this.displays; }

  /** Finds the displays and compiles their glitch copies in the background. */
  async arm(schedule) {
    this.disarm();
    const groups = new Map();
    this.scene.traverse((o) => {
      const m = o.material;
      if (!o.isMesh || !m || Array.isArray(m) || !m.isMeshBasicMaterial || !m.map || !m.map.isCanvasTexture) return;
      const key = o.name.startsWith('window-hud-') ? o.parent : o;   // a hologram's layers glitch together
      if (!groups.has(key)) groups.set(key, []);
      groups.get(key).push(o);
    });
    const u = this.uniforms, displays = [], probes = new THREE.Group();
    for (const meshes of groups.values()) {
      displays.push({
        meshes: meshes.map((mesh) => {
          const clone = mesh.material.clone();
          clone.onBeforeCompile = (shader) => {
            Object.assign(shader.uniforms, u);
            shader.fragmentShader = 'uniform float uGlitchOn, uGlitchSeed, uGlitchShift, uGlitchSplit, uGlitchBlocks, uGlitchScan, uGlitchFlash;\nuniform vec4 uGlitchArea;\n'
              + shader.fragmentShader.replace('#include <map_fragment>', GLITCH_FRAGMENT);
          };
          clone.customProgramCacheKey = () => 'tde-glitch';
          const probe = new THREE.Mesh(mesh.geometry, clone);
          probe.frustumCulled = false;
          probes.add(probe);
          return { mesh, clone, orig: null };
        }),
      });
    }
    this.displays = displays;
    this.schedule = schedule;
    // compiled for the composer's off-screen target, as the room draws (see SkyEvent.start)
    const prev = this.renderer.getRenderTarget(), target = new THREE.WebGLRenderTarget(1, 1, { type: THREE.HalfFloatType });
    this.renderer.setRenderTarget(target);
    let ready;
    try { ready = this.renderer.compileAsync(probes, this.camera, this.scene); }
    finally { this.renderer.setRenderTarget(prev); }
    try { await ready; } finally { target.dispose(); }
    this.compiled = this.displays === displays;
    return displays.length;
  }

  /** For the log: a display's name. */
  nameOf(d) {
    const m = d.meshes[0].mesh;
    return m.name.startsWith('window-hud-') ? m.name.split('-').slice(0, 3).join('-') : (m.name || m.parent?.name || 'panel');
  }

  /** For the log: the visible displays' shares of the picks, largest first. */
  describeShares(n = 6) {
    if (!this.displays) return 'not armed';
    const v = this.visibleDisplays(), total = v.reduce((s, x) => s + x.area, 0) || 1;
    return `${v.length} visible: ` + v.sort((a, b) => b.area - a.area).slice(0, n).map((x) => `${this.nameOf(x.display)} ${(100 * x.area / total).toFixed(0)}%`).join(', ');
  }

  /** Puts every original back and drops the copies. */
  disarm() {
    if (!this.displays) return;
    this.end();
    for (const d of this.displays) for (const x of d.meshes) x.clone.dispose();
    this.displays = null; this.schedule = null; this.compiled = false;
  }

  /** Event time tau: starts, animates or ends the glitch due now. */
  update(tau) {
    if (!this.displays || !this.compiled) return;
    if (tau >= this.schedule.stopAt) { this.disarm(); this.onDone?.(); return; }
    const g = this.schedule.glitches.find((x) => tau >= x.at && tau < x.at + x.dur) || null;
    if (this.current && this.current.g !== g) this.end();
    if (g && !this.current) this.begin(g);
    if (!this.current) return;
    const u = this.uniforms;
    u.uGlitchOn.value = 1;
    u.uGlitchSeed.value = g.seed + Math.floor(performance.now() / 45);   // the pattern jitters a few times per glitch
  }

  begin(g) {
    // a display is picked by how much of the view it fills: mostly the screens and holograms, an app icon now and then
    const visible = this.visibleDisplays();
    const total = visible.reduce((s, v) => s + v.area, 0);
    if (!visible.length || !(total > 0)) { this.current = { g, display: null }; this.onGlitch?.(g, null); return; }
    let acc = 0, display = visible[visible.length - 1].display;
    for (const v of visible) { acc += v.area / total; if (g.pick < acc) { display = v.display; break; } }
    for (const x of display.meshes) {
      const o = x.mesh.material;
      if (o === x.clone) continue;
      x.orig = o;
      // the copy shows what the original shows now
      x.clone.map = o.map; x.clone.color.copy(o.color); x.clone.opacity = o.opacity; x.clone.visible = o.visible;
      x.mesh.material = x.clone;
    }
    const u = this.uniforms;
    u.uGlitchArea.value.fromArray(g.area);
    u.uGlitchShift.value = g.shift; u.uGlitchSplit.value = g.split; u.uGlitchBlocks.value = g.blocks;
    u.uGlitchScan.value = g.scan; u.uGlitchFlash.value = g.flash;
    this.current = { g, display };
    this.onGlitch?.(g, this.nameOf(display));
  }

  end() {
    const c = this.current;
    this.current = null;
    this.uniforms.uGlitchOn.value = 0;
    if (!c || !c.display) return;
    for (const x of c.display.meshes) if (x.mesh.material === x.clone && x.orig) x.mesh.material = x.orig;
  }

  /** The share of the view (0..1) the mesh's box covers: its corners projected, clipped to the screen. */
  screenShare(geo, world) {
    geo.computeBoundingBox();
    const b = geo.boundingBox, p = new THREE.Vector3();
    let x0 = 1, x1 = -1, y0 = 1, y1 = -1, any = false;
    for (let i = 0; i < 8; i++) {
      p.set(i & 1 ? b.max.x : b.min.x, i & 2 ? b.max.y : b.min.y, i & 4 ? b.max.z : b.min.z).applyMatrix4(world).project(this.camera);
      if (p.z > 1) continue;   // behind the camera
      any = true;
      x0 = Math.min(x0, p.x); x1 = Math.max(x1, p.x); y0 = Math.min(y0, p.y); y1 = Math.max(y1, p.y);
    }
    if (!any) return 0;
    const w = Math.min(1, x1) - Math.max(-1, x0), h = Math.min(1, y1) - Math.max(-1, y0);
    return w > 0 && h > 0 ? w * h / 4 : 0;
  }

  /** The displays on screen now (any of their meshes in the camera's view), with how much of the view they fill. */
  visibleDisplays() {
    this.camera.updateMatrixWorld();
    this.frustum.setFromProjectionMatrix(new THREE.Matrix4().multiplyMatrices(this.camera.projectionMatrix, this.camera.matrixWorldInverse));
    const s = new THREE.Sphere(), out = [];
    for (const d of this.displays) {
      let area = 0;
      for (const { mesh } of d.meshes) {
        let shown = !!mesh.parent;
        for (let o = mesh; o && shown; o = o.parent) { if (!o.visible) shown = false; if (o === this.scene) break; }
        const geo = mesh.geometry;
        if (!shown || !geo.attributes.position || !geo.attributes.position.count) continue;
        geo.computeBoundingSphere();
        s.copy(geo.boundingSphere).applyMatrix4(mesh.matrixWorld);
        if (!this.frustum.intersectsSphere(s)) continue;
        area = Math.max(area, this.screenShare(geo, mesh.matrixWorld));   // a hologram's two layers count once
      }
      if (area > 0) out.push({ display: d, area });
    }
    return out;
  }
}
