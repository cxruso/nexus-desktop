// The blast's light in the room (Phase 7, the user: only if it looks like it comes from outside). A spot light beyond
// the window, on the line to the hole, shining in; its beam is masked to the window opening as seen from it (a light
// cookie), so only what the window lets through is lit (the recess, the desk, the floor and walls behind), and it
// casts shadows, so the desk and consoles throw them away from the window. The room has no light from the window
// otherwise (RoomShell: a static one left a hotspot on the desk); this one exists only around the blast. The flaring
// disc's glow is a separate, shadowless wash (glow()).
//
// Adding a light changes every lit material's shader. arm() compiles them for the room with this light, in the
// background (on a stand-in scene, so the room keeps drawing with its own), during the event's lead-in; after that,
// switching it on and off finds the compiled programs (three.js keeps each material's programs) and costs nothing.
import * as THREE from '../../../three.js';
import { SHELL } from '../../RoomShell.js';
import { RectAreaLightUniformsLib } from '../../../../vendor/three/addons/RectAreaLightUniformsLib.js';

const DEG = Math.PI / 180;
// glow: the flaring disc's light in the room at the flare's peak, a wash (no shadows) from the window's side; bounce:
// what surfaces facing away from the window get of it (light the room throws back)
// pane: the window itself as an area light (its reflections on the glossy frame and walls, which take no light from the wash)
// (tuned in the room 14.12. with the dev command roomglow, then toned down twice at the user's word: at the flare's
// peak the floor goes from 4,15,29 to 27,30,30, the frame and jambs faintly lit)
export const ROOM_FLASH = { peak: 30, after: 1.2, glow: 1.05, bounce: 0.35, pane: 0.24, warm: [1, 0.85, 0.7], outside: 7, eye: 1.2, shadowMap: 1024 };

export class WindowFlash {
  constructor({ scene, renderer, camera }) {
    this.scene = scene; this.renderer = renderer; this.camera = camera;
    this.light = null; this.on = false; this.ready = false;
    this.wash = null; this.washOn = false; this.pane = null;
  }

  /** Builds the light for the blast's direction (unit vector, world, from the room to the hole) and compiles for it. */
  async arm(dir) {
    this.disarm();
    const f = ROOM_FLASH, R = SHELL.radius;
    const eye = new THREE.Vector3(0, f.eye, 0);
    const light = new THREE.SpotLight(0xffffff, 0, 0, Math.PI / 4, 0, 0);
    light.name = 'sky-event-window-flash';
    light.position.copy(eye).addScaledVector(dir, R + f.outside);
    light.target.position.copy(eye).addScaledVector(dir, -1);
    // the window opening (its inner rim), as points round its edge
    const w = SHELL.windowHalfAngle * DEG, edge = [];
    for (let i = 0; i <= 24; i++) { const a = -w + 2 * w * i / 24; edge.push(new THREE.Vector3(R * Math.sin(a), SHELL.sill, -R * Math.cos(a))); }
    for (let i = 24; i >= 0; i--) { const a = -w + 2 * w * i / 24; edge.push(new THREE.Vector3(R * Math.sin(a), SHELL.head, -R * Math.cos(a))); }
    // the cone just wide enough for the opening
    const axis = new THREE.Vector3().subVectors(light.target.position, light.position).normalize();
    let ang = 0;
    for (const p of edge) ang = Math.max(ang, axis.angleTo(new THREE.Vector3().subVectors(p, light.position)));
    light.angle = Math.min(1.3, ang * 1.08);
    light.castShadow = true;
    light.shadow.mapSize.set(f.shadowMap, f.shadowMap);
    light.shadow.camera.near = Math.max(0.5, f.outside - 1);
    light.shadow.camera.far = f.outside + 3 * R;
    light.shadow.bias = -0.0005; light.shadow.normalBias = 0.03; light.shadow.radius = 2;
    light.updateMatrixWorld(); light.target.updateMatrixWorld();
    light.shadow.updateMatrices(light);
    // the cookie: the opening drawn where the light's projection puts it
    const S = 256, cv = document.createElement('canvas'); cv.width = cv.height = S;
    const g = cv.getContext('2d');
    g.fillStyle = '#000'; g.fillRect(0, 0, S, S);
    g.filter = 'blur(1.5px)'; g.fillStyle = '#fff'; g.beginPath();
    edge.forEach((p, i) => { const q = p.clone().applyMatrix4(light.shadow.matrix); g[i ? 'lineTo' : 'moveTo'](q.x * S, (1 - q.y) * S); });
    g.closePath(); g.fill();
    light.map = new THREE.CanvasTexture(cv);
    light.map.colorSpace = THREE.SRGBColorSpace;
    this.light = light;
    // compile the room's materials for its lights plus this one, on a stand-in scene (copies of the room's lights),
    // into an HDR target like the composer's (SkyEvent.start: the screen's programs differ)
    const t0 = performance.now(), stand = new THREE.Scene();
    stand.environment = this.scene.environment; stand.fog = this.scene.fog;
    this.scene.updateMatrixWorld();
    this.scene.traverseVisible((o) => { if (o.isLight) { const c = o.clone(); o.getWorldPosition(c.position); c.quaternion.identity(); c.scale.set(1, 1, 1); stand.add(c); if (c.target) { c.target = c.target.clone(); stand.add(c.target); } } });
    // the flaring disc's glow (the user, 14.12.): a hemisphere light pointing out of the window. Through the window as a
    // spot it lit only what faces the window, the backs of things, and showed as one speckled patch under the app
    // panel; the room seen from the seat faces away from the window, so it gets the bounce (groundColor)
    const wash = new THREE.HemisphereLight(0xffffff, 0x000000, 0);
    wash.name = 'sky-event-disc-glow';
    wash.position.copy(dir);
    wash.updateMatrixWorld();
    this.wash = wash;
    // and the window as a pane of light, facing in (metal takes nothing from a hemisphere light: only reflections)
    RectAreaLightUniformsLib.init();
    const pane = new THREE.RectAreaLight(0xffffff, 0, 2 * R * Math.sin(w) * 0.92, SHELL.head - SHELL.sill);
    pane.name = 'sky-event-disc-glow-pane';
    pane.position.set(0, (SHELL.head + SHELL.sill) / 2, -R);
    pane.lookAt(0, pane.position.y, 0);
    pane.updateMatrixWorld();
    this.pane = pane;
    // two light setups to compile: the blast (spot and wash) and the glow after it (wash only)
    const prev = this.renderer.getRenderTarget(), rt = new THREE.WebGLRenderTarget(1, 1, { type: THREE.HalfFloatType });
    try {
      for (const lights of [[light, light.target, wash, pane], [wash, pane]]) {
        stand.add(...lights);
        this.renderer.setRenderTarget(rt);
        let done;
        try { done = this.renderer.compileAsync(this.scene, this.camera, stand); }
        finally { this.renderer.setRenderTarget(prev); }
        try { await done; } finally { stand.remove(...lights); }
      }
    } finally { rt.dispose(); }
    if (this.light !== light) return -1;
    this.ready = true;
    return performance.now() - t0;
  }

  /** colour: [r, g, b] (0..1), k: brightness (0 switches it off and takes it out of the room) */
  set(colour, k) {
    const l = this.light;
    if (!l || !this.ready) return;
    const want = k > 1e-3;
    if (want !== this.on) {
      this.on = want;
      if (want) { this.scene.add(l, l.target); this.renderer.shadowMap.needsUpdate = true; }   // its shadows, drawn once
      else this.scene.remove(l, l.target);
    }
    if (want) { l.color.setRGB(colour[0], colour[1], colour[2]); l.intensity = ROOM_FLASH.peak * k; }
  }

  /** The disc's glow: colour [r, g, b] (0..1), k: brightness (1 = ROOM_FLASH.glow; 0 takes it out of the room) */
  glow(colour, k) {
    const h = this.wash;
    if (!h || !this.ready) return;
    const want = k > 1e-3;
    if (want !== this.washOn) { this.washOn = want; if (want) this.scene.add(h, this.pane); else this.scene.remove(h, this.pane); }
    if (want) {
      const m = ROOM_FLASH.warm;   // warmer than the halo: tone-mapped on the room's surfaces it read beige
      h.color.setRGB(colour[0] * m[0], colour[1] * m[1], colour[2] * m[2]);
      h.groundColor.copy(h.color).multiplyScalar(ROOM_FLASH.bounce);
      h.intensity = ROOM_FLASH.glow * k;
      this.pane.color.copy(h.color); this.pane.intensity = ROOM_FLASH.pane * k;
    }
  }

  disarm() {
    if (!this.light) return;
    if (this.on) this.scene.remove(this.light, this.light.target);
    if (this.washOn) this.scene.remove(this.wash, this.pane);
    this.pane?.dispose();
    this.wash = null; this.washOn = false; this.pane = null;
    this.light.map?.dispose(); this.light.dispose();
    this.light = null; this.on = false; this.ready = false;
  }
}
