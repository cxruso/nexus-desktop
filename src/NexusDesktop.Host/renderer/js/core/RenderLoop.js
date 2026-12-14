// Draws only when needed. Three reasons to draw:
//   1. invalidate()            something changed (input, data, resize) -> one frame
//   2. animators               camera transitions, hover fades -> frames until they report done
//   3. ambient animation       only in lifecycle state 'active' and if enabled; at ambientFps. ambientForced (a sky
//                              event's showcase, D89) runs it in 'static' too and when it is not enabled
// In 'hidden'/'suspended' nothing is drawn; changes are remembered and drawn when visible again.
//
// Pacing: frames are drawn on every N-th display refresh, N chosen so refresh/N is closest to the target rate,
// so they are evenly spaced (a plain "at least 1000/fps ms" test on a 279 Hz display alternated 4 and 5 refreshes
// per frame at 60, and gave 31-32 fps instead of 30). The refresh period is measured from rAF callbacks.

export class RenderLoop {
  constructor(renderer, scene, camera) {
    this.renderer = renderer;
    this.scene = scene;
    this.camera = camera;
    this.state = 'active';         // lifecycle state from the host
    this.maxFps = 60;
    this.ambientFps = 30;
    this.ambientEnabled = true;
    this.ambientForced = false;    // a showcase the user started animates with ambient animation off (D89)
    this.refreshMs = 1000 / 60;    // measured display refresh period (updated from consecutive rAF callbacks)
    this.lastCallback = 0;
    this.intervals = [];
    this.animators = new Set();    // objects with update(dt, t) -> true while still animating
    this.ambient = new Set();      // objects with ambient(dt, t), run only when ambient animation is allowed
    this.dirty = true;
    this.busy = true;              // the frame being drawn was asked for by a change or an animator (not ambient only)
    this.frameRequested = false;
    this.lastFrame = 0;
    this.framesTotal = 0;
    this.framesThisSecond = 0;
    this.fpsLastSecond = 0;
    this.secondStart = performance.now();
    this.onFirstFrame = null;
    this.drawErrors = 0;           // frames that threw since the watchdog last asked (takeDrawErrors)
    this.lastDrawError = null;
    this.draw = null;              // optional replacement for renderer.render (post-processing)
    this.tick = this.tick.bind(this);
  }

  get visible() { return this.state === 'active' || this.state === 'static'; }
  get ambientRunning() {
    const f = this.ambientForced;
    return (this.state === 'active' || (f && this.state === 'static')) && (this.ambientEnabled || f) && this.ambient.size > 0;
  }

  /** A showcase animates although ambient animation is off here (D89). */
  forceAmbient(on) { if (this.ambientForced === on) return; this.ambientForced = on; this.request(); }

  setState(state) {
    this.state = state;
    if (this.visible) this.request();
  }

  invalidate() { this.dirty = true; this.request(); }

  /** Frames that failed since the last call, and the last error (for the heartbeat). */
  takeDrawErrors() { const n = this.drawErrors, e = this.lastDrawError; this.drawErrors = 0; this.lastDrawError = null; return [n, e]; }

  /** Registers an animator; it is called every frame until update() returns false. */
  animate(obj) { this.animators.add(obj); this.request(); }

  addAmbient(obj) { this.ambient.add(obj); this.request(); }
  removeAmbient(obj) { this.ambient.delete(obj); }

  request() {
    if (this.frameRequested || !this.visible) return;
    if (!this.dirty && this.animators.size === 0 && !this.ambientRunning) return;
    this.frameRequested = true;
    requestAnimationFrame(this.tick);
  }

  /** Display refresh rate as measured (Hz), and the rate a target fps actually paces to. */
  get refreshHz() { return 1000 / this.refreshMs; }
  pacedFps(target) { return this.refreshHz / this.divisor(target); }
  divisor(target) { return Math.max(1, Math.round(this.refreshHz / target)); }

  measureRefresh(now) {
    const d = now - this.lastCallback;
    this.lastCallback = now;
    if (d <= 2 || d > 50) return;            // first call, or a gap (idle, hidden)
    this.intervals.push(d);
    if (this.intervals.length > 60) this.intervals.shift();
    if (this.intervals.length >= 20) {        // while waiting, every rAF callback is one refresh: their median
      const s = [...this.intervals].sort((a, b) => a - b);
      this.refreshMs = s[s.length >> 1];
    }
  }

  tick(now) {
    this.frameRequested = false;
    this.measureRefresh(now);
    if (!this.visible) return;
    const busy = this.dirty || this.animators.size > 0;
    const fps = busy ? this.maxFps : this.ambientFps;
    // draw on every N-th refresh: wait until N refresh periods have passed (half a period of tolerance)
    if (this.lastFrame && now - this.lastFrame < (this.divisor(fps) - 0.5) * this.refreshMs) { this.request(); return; }
    const dt = this.lastFrame ? Math.min(0.1, (now - this.lastFrame) / 1000) : 0;
    this.lastFrame = now;

    for (const a of [...this.animators]) {
      let more = false;
      try { more = a.update(dt, now / 1000); } catch (e) { more = false; console.error(e); }
      if (!more) this.animators.delete(a);
    }
    if (this.ambientRunning) for (const a of this.ambient) a.ambient(dt, now / 1000);

    const t0 = performance.now();
    this.busy = busy;              // read by the AO: a frame drawn only for ambient animation moved no geometry
    // a frame that throws is counted for the watchdog (D70) instead of ending this callback half-way
    try { if (this.draw) this.draw(); else this.renderer.render(this.scene, this.camera); }
    catch (e) { this.drawErrors++; this.lastDrawError = e; }
    if (this.record) {   // dev: frame intervals and draw times
      this.record.frames.push([now, performance.now() - t0, busy]);
      if (now > this.record.until) { const r = this.record; this.record = null; r.done(r.frames); }
    }
    this.dirty = false;
    this.framesTotal++;
    this.framesThisSecond++;
    if (now - this.secondStart >= 1000) { this.fpsLastSecond = this.framesThisSecond; this.framesThisSecond = 0; this.secondStart = now; }
    if (this.framesTotal === 1 && this.onFirstFrame) this.onFirstFrame();

    if (this.animators.size > 0 || this.ambientRunning) this.request();
    else this.lastFrame = 0; // idle: the next frame starts fresh (no huge dt)
  }
}
