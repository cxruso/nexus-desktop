import * as THREE from '../three.js';

// Seated, first-person camera: the user sits in the middle of the room and looks around (user decision, Phase 3 gate).
// The camera never orbits a target and never walks. Each viewpoint is a seat position plus a look-at point; the default
// room puts every viewpoint on the same central seat, so switching viewpoints only turns the head.
//   look(dx, dy)  turn the head; the scene follows the cursor ("grab the world")
//   zoom(delta)   narrow or widen the field of view; the camera does not move
//   goTo(id)      eased turn (and move, if a viewpoint sits elsewhere) to a viewpoint

const DEG = Math.PI / 180;
const MIN_PITCH = -55 * DEG, MAX_PITCH = 55 * DEG;
const DEFAULT_FOV = 60, MIN_FOV = 25, MAX_FOV = 80;
const TRANSITION_MS = 650;
// arrow keys: hold to turn. Speed eases in and out (time constant), so a tap gives a short smooth nudge.
const TURN_SPEED = 80 * DEG;   // rad/s at full speed
const TURN_EASE = 0.12;        // s

const ease = (t) => (t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2);
const wrap = (a) => Math.atan2(Math.sin(a), Math.cos(a)); // to -PI..PI

export class CameraController {
  constructor(camera, loop, canvas) {
    this.camera = camera;
    this.loop = loop;
    this.canvas = canvas;
    this.seat = new THREE.Vector3(0, 1.2, 0);
    this.yaw = 0;      // 0 = looking along -z; positive = turned right
    this.pitch = 0;    // positive = looking up
    this.fov = DEFAULT_FOV;
    this.viewpoints = new Map();
    this.startViewpoint = null;
    this.transition = null;
    this.turnKeys = new Set();          // arrow keys held
    this.turnVel = { yaw: 0, pitch: 0 }; // rad/s
    this.turner = { update: (dt) => this.stepTurn(dt) };
  }

  /** Arrow key pressed or released (command mode). */
  setTurnKey(key, down) {
    if (down) this.turnKeys.add(key); else this.turnKeys.delete(key);
    if (down) { this.transition = null; this.loop.animate(this.turner); }
  }

  stopTurning() { this.turnKeys.clear(); this.turnVel.yaw = 0; this.turnVel.pitch = 0; }

  stepTurn(dt) {
    const k = this.turnKeys;
    const wantYaw = ((k.has('ArrowRight') ? 1 : 0) - (k.has('ArrowLeft') ? 1 : 0)) * TURN_SPEED;
    const wantPitch = ((k.has('ArrowUp') ? 1 : 0) - (k.has('ArrowDown') ? 1 : 0)) * TURN_SPEED;
    const a = 1 - Math.exp(-dt / TURN_EASE);
    this.turnVel.yaw += (wantYaw - this.turnVel.yaw) * a;
    this.turnVel.pitch += (wantPitch - this.turnVel.pitch) * a;
    if (k.size === 0 && Math.abs(this.turnVel.yaw) < 0.002 && Math.abs(this.turnVel.pitch) < 0.002) { this.stopTurning(); return false; }
    if (k.size > 0) this.transition = null;   // keys take over from a viewpoint move
    this.yaw = wrap(this.yaw + this.turnVel.yaw * dt);
    const p = THREE.MathUtils.clamp(this.pitch + this.turnVel.pitch * dt, MIN_PITCH, MAX_PITCH);
    if (p !== this.pitch + this.turnVel.pitch * dt) this.turnVel.pitch = 0;   // at the limit: stop, no bounce
    this.pitch = p;
    this.apply();
    return true;
  }

  setViewpoints(list, startId) {
    this.viewpoints = new Map(list.map((v) => [v.id, v]));
    this.startViewpoint = startId;
  }

  static anglesFor(pos, target) {
    const d = target.clone().sub(pos);
    const len = d.length() || 1;
    return { yaw: Math.atan2(d.x, -d.z), pitch: THREE.MathUtils.clamp(Math.asin(d.y / len), MIN_PITCH, MAX_PITCH) };
  }

  goTo(id, animate = true) {
    const vp = this.viewpoints.get(id);
    if (!vp) return false;
    this.stopTurning();
    if (id !== this.station && this.onStationChange) this.onStationChange(id);
    this.station = id;
    const seat = new THREE.Vector3(...vp.position);
    const { yaw, pitch } = CameraController.anglesFor(seat, new THREE.Vector3(...vp.target));
    if (!animate) {
      this.transition = null;
      this.seat.copy(seat); this.yaw = yaw; this.pitch = pitch;
      this.apply();
      return true;
    }
    this.transition = {
      fromSeat: this.seat.clone(), toSeat: seat,
      fromYaw: this.yaw, dYaw: wrap(yaw - this.yaw),      // shortest way round
      fromPitch: this.pitch, toPitch: pitch,
      fromFov: this.fov, toFov: id === this.startViewpoint ? DEFAULT_FOV : this.fov,
      start: performance.now(),
    };
    this.loop.animate(this);
    return true;
  }

  home() { return this.goTo(this.startViewpoint); }

  viewpointForKey(key) {
    for (const v of this.viewpoints.values()) if (v.key && v.key.toUpperCase() === key.toUpperCase()) return v.id;
    return null;
  }

  /** Drag in CSS pixels. The scene moves with the cursor, so dragging right turns the head left. */
  look(dx, dy) {
    this.transition = null;
    const radPerPx = (this.fov * DEG) / Math.max(1, this.canvas.clientHeight);
    this.yaw = wrap(this.yaw - dx * radPerPx);
    this.pitch = THREE.MathUtils.clamp(this.pitch + dy * radPerPx, MIN_PITCH, MAX_PITCH);
    this.apply();
  }

  /** Turn by fixed angles (keyboard). */
  turn(dYawDeg, dPitchDeg) {
    this.transition = null;
    this.yaw = wrap(this.yaw + dYawDeg * DEG);
    this.pitch = THREE.MathUtils.clamp(this.pitch + dPitchDeg * DEG, MIN_PITCH, MAX_PITCH);
    this.apply();
  }

  /** Wheel: positive delta (wheel up, Windows convention) zooms in by narrowing the field of view. */
  zoom(delta) {
    this.fov = THREE.MathUtils.clamp(this.fov * Math.pow(0.9, delta / 120), MIN_FOV, MAX_FOV);
    this.apply();
  }

  apply() {
    const c = Math.cos(this.pitch);
    const dir = new THREE.Vector3(Math.sin(this.yaw) * c, Math.sin(this.pitch), -Math.cos(this.yaw) * c);
    this.camera.position.copy(this.seat);
    this.camera.lookAt(this.seat.clone().add(dir));
    if (this.camera.fov !== this.fov) { this.camera.fov = this.fov; this.camera.updateProjectionMatrix(); }
    this.camera.updateMatrixWorld();
    this.loop.invalidate();
  }

  // RenderLoop animator
  update() {
    const t = this.transition;
    if (!t) return false;
    const k = Math.min(1, (performance.now() - t.start) / TRANSITION_MS), e = ease(k);
    this.seat.lerpVectors(t.fromSeat, t.toSeat, e);
    this.yaw = wrap(t.fromYaw + t.dYaw * e);
    this.pitch = t.fromPitch + (t.toPitch - t.fromPitch) * e;
    this.fov = t.fromFov + (t.toFov - t.fromFov) * e;
    this.apply();
    if (k >= 1) { this.transition = null; return false; }
    return true;
  }

  describe() {
    const p = this.seat;
    return { seat: [p.x, p.y, p.z].map((v) => +v.toFixed(2)), yawDeg: +(this.yaw / DEG).toFixed(1), pitchDeg: +(this.pitch / DEG).toFixed(1), fov: +this.fov.toFixed(1) };
  }
}
