import * as bridge from '../../../bridge.js';
import { generate, skyView, hostOptions, stageAt, afterglowFrom, summarize, GENERATOR_VERSION } from './tde-generator.js';

// The page end of the rare sky events (D84/D85). The host decides when an event runs and keeps its clock; this page
// regenerates the event from its seed (the same on every monitor and after every reload), follows the host's clock
// between messages and reports the event's length back. Phase 3: the shell only. Nothing is drawn yet, and with no
// event it does nothing at all: no frames, no animation, no memory beyond this object.

export class SkyEvent {
  constructor() {
    this.sky = null;
    this.msg = null;         // the host's last message: { id, kind, seed, generator, rate, tau, running, jets, encounter }
    this.received = 0;       // performance.now() when it came
    this.params = null;      // the generated event (for msg.id)
    this.stage = null;
  }

  /** The sky to draw in; the event waits for the black hole (its frame is what the generator scores against). */
  attach(sky) { this.sky = sky; this.params = null; this.update(); }
  detach() { this.sky = null; this.params = null; }

  /** From the host: the running event, or none. */
  onMessage(ev) {
    if (!ev) {
      if (this.msg) bridge.log('info', `sky event ${this.msg.id}: over`);
      this.msg = null; this.params = null; this.stage = null;
      return;
    }
    if (this.msg && this.msg.id !== ev.id) { this.params = null; this.stage = null; }
    this.msg = ev;
    this.received = performance.now();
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
      this.params = generate(m.seed, skyView(u.uToLocal.value.elements, u.uCamLocal.value.toArray()), hostOptions(m));
      const from = afterglowFrom(this.params), sum = summarize(this.params);
      bridge.log('info', `sky event ${m.id}: seed ${m.seed} generated in ${(performance.now() - t0).toFixed(0)} ms: ${sum}`);
      bridge.skyEventInfo(m.id, from, this.params.end, sum);
    }
    const stage = stageAt(this.params, this.tau);
    if (stage !== this.stage) {
      bridge.log('info', `sky event ${m.id}: stage ${stage} at ${this.tau.toFixed(0)} s${m.running ? '' : ' (waiting)'}`);
      this.stage = stage;
    }
  }

  describe() {
    const m = this.msg;
    if (!m) return 'no sky event';
    return `sky event ${m.id} seed ${m.seed}${m.showcase ? ' (showcase)' : ''}: tau ${this.tau.toFixed(1)} s, rate ${m.rate}, `
      + `${m.running ? 'running' : 'waiting'}, stage ${this.stage || '-'}${this.params ? `, ends at ${this.params.end} s` : ', not generated yet'}`;
  }
}
