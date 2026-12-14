import * as THREE from '../../../three.js';
import * as bridge from '../../../bridge.js';
import { generate, skyView, hostOptions, stageAt, afterglowFrom, summarize, interferenceSchedule, smoothstep, GENERATOR_VERSION, LEAD } from './tde-generator.js';
import { prepare, apply, BLAST, FLARE_LOOK } from './tde-timeline.js';
import { eventFragmentShader, eventUniforms } from './tde-shader.js';
import { ScreenInterference } from './ScreenInterference.js';
import { WindowFlash, ROOM_FLASH } from './WindowFlash.js';

// The page end of the rare sky events (D84-D88). The host decides when an event runs and keeps its clock; this page
// regenerates the event from its seed (the same on every monitor and after every reload), follows the host's clock
// between messages, reports the event's length back, and draws it.
//
// The host's clock starts with a lead-in (LEAD seconds, stage 'lead'): only the odd glitch on the displays, nothing in
// the sky. The star's own timeline (event time tau) starts after it: tau = host time - LEAD.
//
// Cost: with no event nothing of this exists beyond this object: the sky keeps its own shader, nothing is registered
// with the render loop. While an event runs, this object is an ambient animator; the sky's event variant is compiled
// in the background (during the lead-in) and swapped in when the star's timeline starts, so the switch never stalls a
// frame; from then its uniforms are set each ambient frame. All of it is released when the event ends.

/** A cancelled event fades back to the sky's own look over this long (D84: 10-20 s, not a cut). */
const FADE_MS = 12000;

export class SkyEvent {
  constructor({ loop, renderer, camera, scene }) {
    this.loop = loop; this.renderer = renderer; this.camera = camera; this.scene = scene;
    this.sky = null;
    this.msg = null;         // the host's last message: { id, kind, seed, generator, rate, tau, running, jets, encounter }
    this.received = 0;       // performance.now() when it came
    this.params = null;      // the generated event (for msg.id)
    this.stage = null;
    this.live = null;        // once compiled: { id, material, base, uniforms, shown, shownAt }
    this.starting = null;    // the id whose shader is compiling
    this.lastTau = 0;
    this.failedId = null;    // an event this page could not draw (logged once)
    this.armedFor = null;    // the id whose interference was set up (or found already over)
    this.fade = null;        // cancelled early: { L, params, tau, from } while it fades back to the sky's own (Phase 6)
    this.flash = new WindowFlash({ scene, renderer, camera });   // the blast's light through the window (Phase 7)
    this.interference = new ScreenInterference({ scene, camera, renderer });   // lead-in and stages A-B only (D88)
    this.interference.onGlitch = (g, on) => bridge.log('info', `sky event ${this.msg ? this.msg.id : '-'}: glitch at ${g.at.toFixed(1)} s, ${(g.dur * 1000).toFixed(0)} ms, ${on || 'no display in view'}`);
    this.interference.onDone = () => bridge.log('info', `sky event ${this.msg ? this.msg.id : '-'}: interference over, the displays' own materials only`);
  }

  /** The sky to draw in; the event waits for the black hole (its frame is what the generator scores against). */
  attach(sky) { this.sky = sky; this.params = null; this.update(); }
  detach() { this.stop(); this.sky = null; this.params = null; }

  /** From the host: the running event, or none. */
  onMessage(ev) {
    if (!ev) {
      if (this.fade) return;   // already fading out
      if (this.msg) bridge.log('info', `sky event ${this.msg.id}: over`);
      // ended early (cancelled) while drawn: fade back to the sky's own look instead of cutting (FADE_MS); a natural
      // end has faded already (the timeline's last 90 s)
      const L = this.live;
      if (L && L.shown && this.params && this.tau < this.params.end - 2) this.beginFade();
      else this.stop();
      this.msg = null; this.stage = null;
      if (!this.fade) { this.params = null; this.loop.forceAmbient(false); }   // fading: as forced as before, to its end
      return;
    }
    if (this.fade) this.stop();   // a new event: the fading one goes at once
    if (this.msg && this.msg.id !== ev.id) { this.stop(); this.params = null; this.stage = null; }
    this.loop.forceAmbient(!!ev.animate);   // a showcase animates with ambient animation off (D89)
    this.msg = ev;
    this.received = performance.now();
    this.update();
  }

  /** Host time now (the lead-in included): the host's value moved on by the time since, if its clock runs. */
  get hostTime() {
    const m = this.msg;
    if (!m) return 0;
    const t = m.tau + (m.running ? m.rate * (performance.now() - this.received) / 1000 : 0);
    return this.params ? Math.min(t, this.params.end + LEAD) : t;
  }

  /** Event time now: the star's own timeline, negative during the lead-in. */
  get tau() { return this.hostTime - LEAD; }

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
      bridge.log('info', `sky event ${m.id}: seed ${m.seed} generated in ${(performance.now() - t0).toFixed(0)} ms: ${sum}${this.params.blast ? `, blast x${this.params.blast.scale.toFixed(2)}` : ''}`);
      bridge.skyEventInfo(m.id, from + LEAD, this.params.end + LEAD, sum);   // in host time
      this.loop.addAmbient(this);
    }
    this.logStage(this.tau, m.running ? '' : ' (waiting)');
    if (!this.live && this.starting !== m.id && this.failedId !== m.id) this.start();
  }

  logStage(tau, note = '') {
    const stage = stageAt(this.params, tau);
    if (stage === this.stage || !this.msg) return;
    bridge.log('info', `sky event ${this.msg.id}: stage ${stage} at ${tau.toFixed(0)} s${note}`);
    this.stage = stage;
  }

  /** Builds the event's GPU side and compiles its shader in the background; it is swapped in when the star's turn comes. */
  async start() {
    const m = this.msg, p = this.params, sky = this.sky;
    this.starting = m.id;
    let material = null;
    try {
      const t0 = performance.now();
      const uniforms = { ...sky.uniforms, ...eventUniforms() };   // the sky's own uniform objects, shared
      uniforms.uSpinW.value = 2 * Math.PI / sky.settings.spinSeconds;
      const base = sky.mesh.material;
      material = new THREE.ShaderMaterial({
        uniforms, vertexShader: base.vertexShader, fragmentShader: eventFragmentShader(),
        side: base.side, depthWrite: base.depthWrite, depthTest: base.depthTest, fog: false,
      });
      this.frame(uniforms, Math.max(0, this.tau), 0);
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
      this.live = { id: m.id, material, base, uniforms, shown: false, shownAt: -1e9 };
      bridge.log('info', `sky event ${m.id}: shader ready in ${(performance.now() - t0).toFixed(0)} ms${this.tau < 0 ? `, the star in ${(-this.tau).toFixed(0)} s` : ''}`);
      if (this.tau >= 0) this.show();
      const id = m.id;
      this.flash.arm(sky.uniforms.uHoleDir.value.clone().normalize()).then(
        (ms) => { if (ms >= 0) bridge.log('info', `sky event ${id}: the blast's light through the window ready in ${ms.toFixed(0)} ms`); },
        (e) => bridge.log('warn', `sky event ${id}: no light through the window: ${e && e.message || e}`));
    } catch (e) {
      material?.dispose();
      if (e.message !== 'superseded') {
        this.failedId = m.id;
        bridge.log('error', `sky event ${m.id}: cannot be drawn: ${e && e.stack || e}`);
      }
    } finally {
      if (this.starting === m.id) this.starting = null;
      this.compileTarget?.dispose(); this.compileTarget = null;
    }
  }

  /** The star's timeline has started: the sky swaps to the event's shader. */
  show() {
    const L = this.live;
    if (!L || L.shown || !this.sky) return;
    // an event that starts drawing mid-way (the page reloaded, and the shader needed ~2 s to compile) fades in
    // instead of popping up; one that starts at its beginning has its own slow start
    L.shownAt = this.tau > 3 ? performance.now() : -1e9;
    this.frame(L.uniforms, this.tau, L.shownAt > 0 ? 0 : 1);
    this.sky.mesh.material = L.material;
    L.shown = true;
    this.loop.invalidate();
    bridge.log('info', `sky event ${L.id}: drawing`);
  }

  /** Back into the lead-in: the sky's own shader again (the event's stays compiled). */
  hide() {
    const L = this.live;
    if (!L || !L.shown) return;
    if (this.sky && this.sky.mesh.material === L.material) this.sky.mesh.material = L.base;
    L.shown = false;
    this.flash.set(null, 0); this.flash.glow(null, 0);
    this.loop.invalidate();
  }

  /** The glitches on the displays: set up once per event, while some are still to come. */
  armInterference() {
    const m = this.msg, sched = interferenceSchedule(this.params);
    this.armedFor = m.id;
    if (this.tau >= sched.stopAt - 1) return;
    this.interference.arm(sched).then(
      (n) => bridge.log('info', `sky event ${m.id}: interference armed on ${n} displays, ${sched.glitches.filter((g) => g.at > this.tau).length} glitches to come; ${this.interference.describeShares()}`),
      (e) => bridge.log('warn', `sky event ${m.id}: no interference: ${e && e.message || e}`));
  }

  /** A cancelled event fades out over FADE_MS where it stands (its clock stopped), then stop(). */
  beginFade() {
    this.fade = { L: this.live, params: this.params, tau: this.tau, from: performance.now() };
    this.interference.disarm();
    this.armedFor = null;
    bridge.log('info', `sky event ${this.live.id}: cancelled at ${this.fade.tau.toFixed(0)} s, fading out over ${FADE_MS / 1000} s`);
  }

  /** Puts the sky's own shader back and releases everything the event made. */
  stop() {
    if (this.fade) { this.params = null; this.fade = null; if (!this.msg) this.loop.forceAmbient(false); }
    this.loop.removeAmbient(this);
    this.interference.disarm();
    this.flash.disarm();
    this.armedFor = null;
    const L = this.live;
    if (!L) return;
    this.live = null;
    if (this.sky && this.sky.mesh.material === L.material) this.sky.mesh.material = L.base;
    L.material.dispose();
    this.loop.invalidate();
    bridge.log('info', `sky event ${L.id}: stopped drawing; the sky's own shader is back`);
  }

  /** Ambient animation: moves the event to the current event time (the render loop draws right after). */
  ambient() {
    const F = this.fade;
    if (F) {
      const k = 1 - smoothstep(0, FADE_MS, performance.now() - F.from);
      if (k <= 0 || this.live !== F.L) { this.stop(); return; }
      this.frame(F.L.uniforms, F.tau, k * smoothstep(0, 1500, performance.now() - F.L.shownAt));
      return;
    }
    if (!this.params || !this.msg) return;
    const tau = this.tau, L = this.live;
    // armed from here, not at generation: the room's displays exist by the first ambient frame
    if (this.armedFor !== this.msg.id) this.armInterference();
    this.interference.update(tau);
    if (L && !L.shown && tau >= 0) this.show();
    else if (L && L.shown && tau < 0) this.hide();   // only a dev seek goes back into the lead-in
    if (L && L.shown) this.frame(L.uniforms, tau, smoothstep(0, 1500, performance.now() - L.shownAt));
    else this.logStage(tau);
  }

  frame(uniforms, tau, presence = 1) {
    const p = this.params;
    apply(uniforms, p, tau, uniforms.uPixelAngle.value, presence);
    if (this.flash.ready) {
      // the blast (its colour and envelope, from the sky's uniforms), then a warm trace of the hot patch it leaves
      const bl = p.blast || BLAST, b = uniforms.uBlastCol.value, bm = Math.max(b.x, b.y, b.z);
      const room = bl.room ?? 1, k1 = room * bm / bl.gain, k2 = room * (ROOM_FLASH.after / ROOM_FLASH.peak) * uniforms.uImpHot.value.x / bl.after, k = k1 + k2;
      const c = k > 0 ? [0, 1, 2].map((i) => ((bm > 0 ? b.getComponent(i) / bm : 0) * k1 + [1, 0.6, 0.3][i] * k2) / k) : null;
      this.flash.set(c, k);
      // and the flaring disc's glow, for as long as it flares (the user, 14.12.), in the colour of its halo
      const h = uniforms.uFlareHalo.value, hm = Math.max(h.x, h.y, h.z);
      this.flash.glow(hm > 0 ? [h.x / hm, h.y / hm, h.z / hm] : null, hm / FLARE_LOOK.halo);
    }
    this.lastTau = tau;
    if (this.live && this.live.shown) this.logStage(tau);
  }

  describe() {
    const m = this.msg;
    if (!m) return 'no sky event';
    return `sky event ${m.id} seed ${m.seed}${m.showcase ? ' (showcase)' : ''}: host time ${this.hostTime.toFixed(1)} s, tau ${this.tau.toFixed(1)} s, rate ${m.rate}, `
      + `${m.running ? 'running' : 'waiting'}, stage ${this.stage || '-'}${this.params ? `, ends at ${this.params.end} s` : ', not generated yet'}, `
      + `${this.live ? (this.live.shown ? 'drawing' : 'compiled, waiting for the star') : this.starting ? 'compiling' : 'not drawing'}`;
  }
}
