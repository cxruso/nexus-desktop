import * as THREE from '../../../three.js';
import * as bridge from '../../../bridge.js';
import { generate, skyView, hostOptions, stageAt, afterglowFrom, summarize, GENERATOR_VERSION } from './tde-generator.js';
import { prepare, apply } from './tde-timeline.js';
import { smoothstep } from './tde-generator.js';
import { Debris } from './tde-debris.js';
import { eventFragmentShader, eventUniforms } from './tde-shader.js';

// The page end of the rare sky events (D84-D87). The host decides when an event runs and keeps its clock; this page
// regenerates the event from its seed (the same on every monitor and after every reload), follows the host's clock
// between messages, reports the event's length back, and draws it.
//
// Cost: with no event nothing of this exists beyond this object: the sky keeps its own shader, nothing is registered
// with the render loop. While an event runs, the sky swaps to the event variant (compiled in the background first, so
// the switch never stalls a frame), the debris map is redrawn each ambient frame, and this object is an ambient
// animator. All of it is released when the event ends.

export class SkyEvent {
  constructor({ loop, renderer, camera, scene }) {
    this.loop = loop; this.renderer = renderer; this.camera = camera; this.scene = scene;
    this.sky = null;
    this.msg = null;         // the host's last message: { id, kind, seed, generator, rate, tau, running, jets, encounter }
    this.received = 0;       // performance.now() when it came
    this.params = null;      // the generated event (for msg.id)
    this.stage = null;
    this.live = null;        // while drawn: { id, material, base, uniforms, debris }
    this.starting = null;    // the id whose shader is compiling
    this.lastTau = 0;
    this.failedId = null;    // an event this page could not draw (logged once)
  }

  /** The sky to draw in; the event waits for the black hole (its frame is what the generator scores against). */
  attach(sky) { this.sky = sky; this.params = null; this.update(); }
  detach() { this.stop(); this.sky = null; this.params = null; }

  /** From the host: the running event, or none. */
  onMessage(ev) {
    if (!ev) {
      if (this.msg) bridge.log('info', `sky event ${this.msg.id}: over`);
      this.stop();
      this.msg = null; this.params = null; this.stage = null;
      return;
    }
    if (this.msg && this.msg.id !== ev.id) { this.stop(); this.params = null; this.stage = null; }
    const before = this.tau;
    this.msg = ev;
    this.received = performance.now();
    // a jump (seek, a long hidden spell) starts the debris solver afresh
    if (this.live && Math.abs(this.tau - before) > 5) this.live.debris.reset();
    this.update();
  }

  /** Event time now: the host's value moved on by the time since, if its clock runs. */
  get tau() {
    const m = this.msg;
    if (!m) return 0;
    const t = m.tau + (m.running ? m.rate * (performance.now() - this.received) / 1000 : 0);
    return this.params ? Math.min(t, this.params.end) : t;
  }

  update() {
    const m = this.msg;
    if (!m || !this.sky || !this.sky.settings) return;
    if (!this.params) {
      if (m.kind !== 'tde' || m.generator !== GENERATOR_VERSION) {
        bridge.log('warn', `sky event ${m.id}: ${m.kind} from generator v${m.generator} is not known to this page (v${GENERATOR_VERSION})`);
        return;
      }
      const t0 = performance.now(), u = this.sky.uniforms;
      this.params = prepare(generate(m.seed, skyView(u.uToLocal.value.elements, u.uCamLocal.value.toArray()), hostOptions(m)));
      const from = afterglowFrom(this.params), sum = summarize(this.params);
      bridge.log('info', `sky event ${m.id}: seed ${m.seed} generated in ${(performance.now() - t0).toFixed(0)} ms: ${sum}`);
      bridge.skyEventInfo(m.id, from, this.params.end, sum);
    }
    const stage = stageAt(this.params, this.tau);
    if (stage !== this.stage) {
      bridge.log('info', `sky event ${m.id}: stage ${stage} at ${this.tau.toFixed(0)} s${m.running ? '' : ' (waiting)'}`);
      this.stage = stage;
    }
    if (!this.live && this.starting !== m.id && this.failedId !== m.id) this.start();
  }

  /** Builds the event's GPU side, compiles its shader in the background, then swaps it in. */
  async start() {
    const m = this.msg, p = this.params, sky = this.sky;
    this.starting = m.id;
    let material = null, debris = null;
    try {
      const t0 = performance.now();
      const uniforms = { ...sky.uniforms, ...eventUniforms() };   // the sky's own uniform objects, shared
      uniforms.uSpinW.value = 2 * Math.PI / sky.settings.spinSeconds;
      const base = sky.mesh.material;
      material = new THREE.ShaderMaterial({
        uniforms, vertexShader: base.vertexShader, fragmentShader: eventFragmentShader(),
        side: base.side, depthWrite: base.depthWrite, depthTest: base.depthTest, fog: false,
      });
      debris = new Debris(this.renderer);
      debris.setEvent(p);
      // an event that starts drawing mid-way (the page reloaded, and the shader needed ~2 s to compile) fades in
      // instead of popping up; one that starts at its beginning has its own slow start
      const fadeIn = this.tau > 3;
      this.frame(uniforms, debris, this.tau, fadeIn ? 0 : 1);
      // compile on a stand-in mesh: the sky keeps its own shader until this one is ready
      const probe = new THREE.Mesh(sky.mesh.geometry, material);
      probe.frustumCulled = false;
      // the room draws into an off-screen HDR target (the composer), and three.js compiles a different program for
      // the screen (tone mapping, colour space): compile for a target, or the first event frame compiles again and
      // stalls (measured: 1.8 s)
      const prev = this.renderer.getRenderTarget();
      this.renderer.setRenderTarget(this.compileTarget ??= new THREE.WebGLRenderTarget(1, 1, { type: THREE.HalfFloatType }));
      let ready;
      try { ready = this.renderer.compileAsync(probe, this.camera, this.scene); }
      finally { this.renderer.setRenderTarget(prev); }
      await ready;
      if (!this.msg || this.msg.id !== m.id || this.sky !== sky || this.params !== p) throw new Error('superseded');
      sky.mesh.material = material;
      this.live = { id: m.id, material, base, uniforms, debris, shownAt: fadeIn ? performance.now() : -1e9 };
      this.loop.addAmbient(this);
      this.loop.invalidate();
      bridge.log('info', `sky event ${m.id}: drawing (shader ready in ${(performance.now() - t0).toFixed(0)} ms)`);
    } catch (e) {
      material?.dispose(); debris?.dispose();
      if (e.message !== 'superseded') {
        this.failedId = m.id;
        bridge.log('error', `sky event ${m.id}: cannot be drawn: ${e && e.stack || e}`);
      }
    } finally {
      if (this.starting === m.id) this.starting = null;
      this.compileTarget?.dispose(); this.compileTarget = null;
    }
  }

  /** Puts the sky's own shader back and releases everything the event made. */
  stop() {
    const L = this.live;
    if (!L) return;
    this.live = null;
    this.loop.removeAmbient(this);
    if (this.sky && this.sky.mesh.material === L.material) this.sky.mesh.material = L.base;
    L.material.dispose();
    L.debris.dispose();
    this.loop.invalidate();
    bridge.log('info', `sky event ${L.id}: stopped drawing; the sky's own shader is back`);
  }

  /** Ambient animation: moves the event to the current event time (the render loop draws right after). */
  ambient() {
    const L = this.live;
    if (!L) return;
    this.frame(L.uniforms, L.debris, this.tau, smoothstep(0, 1500, performance.now() - L.shownAt));
  }

  frame(uniforms, debris, tau, presence = 1) {
    const p = this.params;
    if (tau > p.tauP) debris.update(tau);   // before periapsis there is no debris, and the map is not sampled
    apply(uniforms, p, tau, debris.target.texture, uniforms.uPixelAngle.value, presence);
    this.lastTau = tau;
    const stage = stageAt(p, tau);
    if (stage !== this.stage && this.msg) {
      bridge.log('info', `sky event ${this.msg.id}: stage ${stage} at ${tau.toFixed(0)} s`);
      this.stage = stage;
    }
  }

  describe() {
    const m = this.msg;
    if (!m) return 'no sky event';
    return `sky event ${m.id} seed ${m.seed}${m.showcase ? ' (showcase)' : ''}: tau ${this.tau.toFixed(1)} s, rate ${m.rate}, `
      + `${m.running ? 'running' : 'waiting'}, stage ${this.stage || '-'}${this.params ? `, ends at ${this.params.end} s` : ', not generated yet'}, `
      + `${this.live ? 'drawing' : this.starting ? 'compiling' : 'not drawing'}`;
  }
}
