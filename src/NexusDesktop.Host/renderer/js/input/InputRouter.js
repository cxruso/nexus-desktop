import * as THREE from '../three.js';

// Turns pointer and key input into picking, hover, activation and camera moves.
// Two sources, one behaviour:
//   - wallpaper mode: the host forwards raw mouse input as {type:'pointer'} messages (physical pixels)
//   - command mode:   the page has focus, so normal DOM events arrive (CSS pixels)

const DRAG_THRESHOLD = 5; // CSS px before a press becomes a drag instead of a click
const LEFT = 1, MIDDLE = 4; // both buttons turn the head (right-click belongs to Explorer on the desktop)

const HINT_SECONDS = 4;   // the command-mode help line fades after this
const ARROWS = { ArrowLeft: 1, ArrowRight: 1, ArrowUp: 1, ArrowDown: 1 };

export class InputRouter {
  // overlays: things outside the scene manager that take part in picking (the window holograms): an object with
  // pickables (meshes whose userData.overlay is the overlay) and hoverAt(hit|null), clickAt(hit), dragStart(hit) -> bool
  // (true: this drag is the overlay's, not a camera turn), dragMove(ray) and dragEnd().
  // Scene objects may take a drag too: inst.dragStartAt(hit) -> { dragMove(ray), dragEnd() } or nothing.
  constructor({ canvas, camera, cameraController, sceneManager, loop, onActivate, onExitCommand, onOpenSettings, overlays = [] }) {
    Object.assign(this, { canvas, camera, cameraController, sceneManager, loop, onActivate, onExitCommand, onOpenSettings, overlays });
    this.hoveredOverlay = null;
    this.raycaster = new THREE.Raycaster();
    this.ndc = new THREE.Vector2();
    this.hoveredId = null;
    this.press = null;          // { x, y, buttons, dragging }
    this.last = { x: 0, y: 0 };
    this.commandMode = false;
    this.bindDom();
  }

  // ------------------------------------------------------------ host-forwarded pointer (wallpaper mode)

  onHostPointer(msg) {
    if (this.commandMode) return;
    const dpr = window.devicePixelRatio || 1;
    const x = (msg.x || 0) / dpr, y = (msg.y || 0) / dpr;
    switch (msg.e) {
      case 'move': this.move(x, y, msg.b); break;
      case 'down': this.down(x, y, msg.b); break;
      case 'up': this.up(x, y); break;
      case 'wheel': this.wheel(msg.d || 0); break;
      case 'leave': this.setHover(null); this.setOverlayHover(null); this.endGrab(); this.press = null; break;
    }
  }

  // ------------------------------------------------------------ DOM input (command mode)

  bindDom() {
    const c = this.canvas;
    c.addEventListener('pointerdown', (e) => { if (!this.commandMode) return; c.setPointerCapture(e.pointerId); this.down(e.clientX, e.clientY, e.buttons); });
    c.addEventListener('pointermove', (e) => { if (this.commandMode) this.move(e.clientX, e.clientY, e.buttons); });
    c.addEventListener('pointerup', (e) => { if (this.commandMode) this.up(e.clientX, e.clientY); });
    c.addEventListener('pointerleave', () => { if (this.commandMode) { this.setHover(null); this.setOverlayHover(null); } });
    c.addEventListener('wheel', (e) => { if (!this.commandMode) return; e.preventDefault(); this.wheel(-e.deltaY * 1.2); }, { passive: false });
    c.addEventListener('contextmenu', (e) => e.preventDefault());
    window.addEventListener('keydown', (e) => { if (this.commandMode) this.key(e); });
    window.addEventListener('keyup', (e) => { if (ARROWS[e.key]) this.cameraController.setTurnKey(e.key, false); });
    window.addEventListener('blur', () => this.cameraController.stopTurning());
  }

  key(e) {
    const cc = this.cameraController;
    if (e.key === 'Escape') { this.onExitCommand(); return; }
    if (e.ctrlKey && e.key === ',') { e.preventDefault(); if (!e.repeat && this.onOpenSettings) this.onOpenSettings(); return; }
    if (e.key === 'Home') { cc.home(); return; }
    if (ARROWS[e.key]) { e.preventDefault(); if (!e.repeat) cc.setTurnKey(e.key, true); return; }   // held: smooth turn
    switch (e.key) {
      case '+': cc.zoom(120); return;
      case '-': cc.zoom(-120); return;
    }
    if (e.key.length === 1 && !e.ctrlKey && !e.altKey) {
      const id = cc.viewpointForKey(e.key);
      if (id) cc.goTo(id);
    }
  }

  // ------------------------------------------------------------ shared behaviour

  down(x, y, buttons) {
    const hit = buttons & LEFT ? this.pickHit(x, y) : null;
    const overlayHit = hit && hit.object.userData.overlay ? hit : null;
    this.press = { x, y, buttons, dragging: false, overlayHit, objectHit: hit && !overlayHit ? hit : null, grab: null };
    this.last = { x, y };
  }

  /**
   * The wheel (positive: up, about 120 a notch): the hovered object's if it takes it (inst.onWheel(delta) -> true, the
   * audio dial's volume; D74), else the camera's zoom.
   */
  wheel(delta) {
    const e = this.hoveredId && this.sceneManager.get(this.hoveredId);
    if (e && e.inst.onWheel && e.inst.onWheel(delta)) return;
    this.cameraController.zoom(delta);
  }

  endGrab() {
    const p = this.press;
    if (p && p.grab) { p.grab.dragEnd(); p.grab = null; }
  }

  move(x, y, buttons) {
    const p = this.press;
    if (p && buttons) {
      if (!p.dragging && Math.hypot(x - p.x, y - p.y) > DRAG_THRESHOLD) {
        p.dragging = true; this.setHover(null);
        // a drag that starts on a hologram's title bar or corner moves or resizes it instead of turning the view
        if (p.overlayHit) { const o = p.overlayHit.object.userData.overlay; if (o.dragStart(p.overlayHit)) p.grab = o; }
        // ... and one that starts on a scene object's draggable part (the volume slider) is that object's:
        // inst.dragStartAt(hit) returns a grab ({ dragMove(ray), dragEnd() }) or nothing
        else if (p.objectHit) {
          const e = this.sceneManager.get(p.objectHit.object.userData.objectId);
          const grab = e && e.inst.dragStartAt && e.inst.dragStartAt(p.objectHit);
          if (grab) p.grab = grab;
        }
        if (!p.grab) this.setOverlayHover(null);
      }
      if (p.dragging) {
        const dx = x - this.last.x, dy = y - this.last.y;
        if (p.grab) { this.rayAt(x, y); p.grab.dragMove(this.raycaster.ray); }
        else if (buttons & (LEFT | MIDDLE)) this.cameraController.look(dx, dy);
      }
      this.last = { x, y };
      return;
    }
    this.endGrab();
    this.press = null;
    const hit = this.pickHit(x, y);
    const overlay = hit && hit.object.userData.overlay;
    this.setOverlayHover(overlay || null, hit);
    if (overlay) { this.setHover(null); return; }
    const id = hit ? hit.object.userData.objectId : null;
    this.setHover(id);
    // objects with parts (a drawer's link list) follow the pointer across them
    const e = id && this.sceneManager.get(id);
    if (e && e.inst.onHoverAt) e.inst.onHoverAt(hit);
  }

  up(x, y) {
    const p = this.press;
    if (p && p.grab) { this.endGrab(); this.press = null; return; }
    this.press = null;
    if (!p || p.dragging || !(p.buttons & LEFT)) return;
    const hit = this.pickHit(x, y);
    if (!hit) return;
    if (hit.object.userData.overlay) hit.object.userData.overlay.clickAt(hit);
    else this.onActivate(hit.object.userData.objectId, hit);
  }

  setOverlayHover(overlay, hit = null) {
    if (this.hoveredOverlay && this.hoveredOverlay !== overlay) this.hoveredOverlay.hoverAt(null);
    this.hoveredOverlay = overlay;
    if (overlay) overlay.hoverAt(hit);
  }

  rayAt(x, y) {
    const w = this.canvas.clientWidth, h = this.canvas.clientHeight;
    this.ndc.set((x / w) * 2 - 1, -(y / h) * 2 + 1);
    this.raycaster.setFromCamera(this.ndc, this.camera);
  }

  pick(x, y) {
    const hit = this.pickHit(x, y);
    return hit ? hit.object.userData.objectId || (hit.object.userData.overlay ? hit.object.name : null) : null;
  }

  /** The nearest interactive hit under (x, y) (three.js intersection: object, point, uv), or null. */
  pickHit(x, y) {
    this.rayAt(x, y);
    const targets = this.overlays.length ? this.sceneManager.pickables.concat(...this.overlays.filter((o) => o.visible !== false).map((o) => o.pickables)) : this.sceneManager.pickables;
    return this.raycaster.intersectObjects(targets, false)[0] || null;
  }

  setHover(id) {
    if (id === this.hoveredId) return;
    const prev = this.hoveredId && this.sceneManager.get(this.hoveredId);
    if (prev && prev.inst.onHover) prev.inst.onHover(false);
    this.hoveredId = id;
    const next = id && this.sceneManager.get(id);
    if (next && next.inst.onHover) next.inst.onHover(true);
    this.loop.invalidate();
  }

  setCommandMode(on) {
    this.commandMode = on;
    this.endGrab();
    this.press = null;
    this.setHover(null);
    this.setOverlayHover(null);
    this.cameraController.stopTurning();
    document.body.classList.toggle('command', on);
    // the help line shows on entry, then fades out (user request)
    const hint = document.getElementById('hint');
    clearTimeout(this.hintTimer);
    if (hint) {
      hint.classList.remove('faded');
      if (on) this.hintTimer = setTimeout(() => hint.classList.add('faded'), HINT_SECONDS * 1000);
    }
    if (on) this.canvas.focus();
  }
}
