import * as THREE from './three.js';
import * as bridge from './bridge.js';
import { RenderLoop } from './core/RenderLoop.js';
import { CameraController } from './camera/CameraController.js';
import { SceneManager } from './scene/SceneManager.js';
import { InputRouter } from './input/InputRouter.js';
import { WidgetManager } from './widgets/WidgetManager.js';
import { BlackHoleSky, parseBlackHoleSettings } from './scene/sky/BlackHoleSky.js';
import { loadText, loadTexture, initCompressedTextures, checkCompressedTextures, testCompressedTexture, diagnoseTranscoder } from './scene/RoomAssets.js';
import { SHELL } from './scene/RoomShell.js';
import { WindowHud } from './scene/effects/WindowHud.js';
import { LIGHTING, levelsOf, lightMode, setLightMode, cycleLightMode, stepLightingFade, onLightingChange } from './scene/Lighting.js';
import { EffectComposer } from '../vendor/three/addons/EffectComposer.js';
import { RenderPass } from '../vendor/three/addons/RenderPass.js';
import { UnrealBloomPass } from '../vendor/three/addons/UnrealBloomPass.js';
import { OutputPass } from '../vendor/three/addons/OutputPass.js';
import { Look } from './scene/Look.js';
import { LightMaps } from './scene/LightMaps.js';
import { SkyEvent } from './scene/sky/events/SkyEvent.js';
import { ROOM_FLASH } from './scene/sky/events/WindowFlash.js';
import './scene/objects/basic.js';
import './scene/objects/drawer.js';
import './widgets/widgets.js';
import './widgets/audiodial.js';

// Renderer entry point: wires the components together and handles host messages.
// Startup: page loads -> 'ready' to host -> host sends 'init' with this monitor's room view -> build -> first frame.

const pageStart = performance.now();
const monitor = Number(new URLSearchParams(location.search).get('m') || 0);
const canvas = document.getElementById('room');

const renderer = new THREE.WebGLRenderer({ canvas, antialias: true });
renderer.setPixelRatio(Math.min(2, window.devicePixelRatio || 1));
renderer.setSize(window.innerWidth, window.innerHeight, false);
renderer.outputColorSpace = THREE.SRGBColorSpace;
renderer.toneMapping = THREE.NeutralToneMapping;   // keeps the white room and the user's colours neutral
renderer.shadowMap.enabled = true;
renderer.shadowMap.type = THREE.PCFShadowMap;
initCompressedTextures(renderer);   // KTX2 support; the transcoder itself starts only when a KTX2 file arrives
renderer.shadowMap.autoUpdate = false;              // the room is static: shadows are drawn once after loading

const scene = new THREE.Scene();
scene.background = new THREE.Color(0x000000);
const camera = new THREE.PerspectiveCamera(60, window.innerWidth / window.innerHeight, 0.05, 40);

// Bloom: the frame is drawn into a linear HDR target (8x MSAA), only parts brighter than any lit surface (neon, the
// disc, the photon ring) are blurred and added back, then the output pass tone-maps and converts to sRGB once.
// 8x, not 4x: the models' 0.7 mm neon lines are under a pixel wide from the seat and broke into dashes at 4x (D61);
// three.js lowers it to what the GPU allows.
const dpr = renderer.getPixelRatio();
const composer = new EffectComposer(renderer, new THREE.WebGLRenderTarget(window.innerWidth * dpr, window.innerHeight * dpr, { type: THREE.HalfFloatType, samples: 8 }));
composer.addPass(new RenderPass(scene, camera));
const bloom = new UnrealBloomPass(new THREE.Vector2(window.innerWidth, window.innerHeight), 0.15, 0.25, 1.4);
// a soft edge at the threshold: a strip whose brightness sits near the cut-off fades in and out of the bloom instead
// of its bloomed length jumping as the glow breathes
bloom.highPassUniforms.smoothWidth.value = 0.6;
composer.addPass(bloom);
composer.addPass(new OutputPass());

const loop = new RenderLoop(renderer, scene, camera);
loop.draw = () => composer.render();
const cameraController = new CameraController(camera, loop, canvas);
const ctx = { loop, invalidate: () => loop.invalidate() };
const sceneManager = new SceneManager(scene, ctx);
// drawer link lists: one open at a time, closed when the view moves to another station
ctx.action = (id) => actions.get(id);
ctx.onPopupOpen = (inst) => sceneManager.closePopups(inst);
cameraController.onStationChange = () => sceneManager.closePopups();
const widgets = new WidgetManager();
// the Discord and Twitch holograms on the window glass (D54); their places come with the init
const hud = new WindowHud({
  invalidate: () => loop.invalidate(),
  save: (id, s) => bridge.saveHudLayout(id, s),
  setCursor: (css) => { canvas.style.cursor = css; },
  open: (id, index) => bridge.openFeedItem(id, index),
});
scene.add(hud.group);
sceneManager.onReplace = (oldInst, newInst) => widgets.replace(oldInst, newInst);
let room = null;
let sky = null;
const skyEvent = new SkyEvent({ loop, renderer, camera, scene });   // the rare event outside the window (D85): the host says when
let actions = new Map();

const input = new InputRouter({
  canvas, camera, cameraController, sceneManager, loop,
  onActivate: activate,
  onExitCommand: () => bridge.exitCommandMode(),
  onOpenSettings: () => bridge.openSettings(),
  overlays: [hud],
});

function build(r) {
  room = r;
  actions = new Map(r.actions.map((a) => [a.id, a]));
  loop.maxFps = r.performance.maxFps;
  loop.ambientFps = r.performance.ambientFps || 30;
  loop.ambientEnabled = r.performance.ambientAnimation;
  widgets.detachAll();
  const t0 = performance.now();
  const instances = sceneManager.build(r);
  widgets.attach(instances);
  cameraController.setViewpoints(r.viewpoints, r.startViewpoint);
  cameraController.goTo(r.startViewpoint, false);
  loop.addAmbient(sceneManager);
  buildSky(r);
  Object.assign(lightBase, CAPTURE_LIGHT);   // (until this build's environment capture sets the room's own light)
  applyLighting();        // the remembered mode from the first frame
  const ta = performance.now();
  sceneManager.loadAssets(() => { renderer.shadowMap.needsUpdate = true; loop.invalidate(); })
    .then(async () => {
      bridge.log('info', `room assets loaded in ${(performance.now() - ta).toFixed(0)} ms`);
      if (room !== r) return;
      // the baked light first, so the captured reflections show the room lit by it
      try { await lightMaps.load(); } catch (e) { bridge.log('warn', `light maps not used: ${e.message}`); }
      if (room === r) captureEnvironment(r);
    });
  bridge.log('info', `scene built in ${(performance.now() - t0).toFixed(0)} ms: ${instances.length} objects, ${widgets.channelCount} channels, start view '${r.startViewpoint}'`);
}

// The sky outside the window: built once per room build; the black hole appears once its disc and settings arrive.
function buildSky(r) {
  if (sky) { skyEvent.detach(); scene.remove(sky.mesh); loop.removeAmbient(sky); sky.dispose(); sky = null; }
  const vp = r.viewpoints.find((v) => v.id === r.startViewpoint) || r.viewpoints[0];
  const seat = new THREE.Vector3(...(vp ? vp.position : [0, 1.2, 0]));
  // the window's centre (RoomShell: straight ahead, -z), not the command desk: the desk's origin moved 0.14 m right
  // in D57 and took the black hole ~5 degrees off the window's centre with it
  const ahead = new THREE.Vector3(0, 0, -1);
  const s = sky = new BlackHoleSky({ seat, ahead, camera, renderer });
  scene.add(s.mesh);
  loop.addAmbient(s);
  (async () => {
    const text = await loadText('blackhole-settings.txt');
    const disc = text ? await loadTexture('blackhole-disc.png') : null;
    if (sky !== s) return;
    if (!text || !disc) { bridge.log('info', 'black hole not shown: blackhole-settings.txt or blackhole-disc.png is missing'); }
    else {
      try { s.setBlackHole(parseBlackHoleSettings(text), disc); skyEvent.attach(s); }
      catch (e) { bridge.log('warn', `black hole not shown: blackhole-settings.txt: ${e.message}`); }
    }
    loop.invalidate();
  })();
}

// ------------------------------------------------------------------ light switch
// Full strengths of what the mode dims. The reflections are captured under an even, brighter light; once they take
// over, the flat fill drops and the key above gets stronger, so the furniture has a lit top and shaded sides (D59).
const CAPTURE_LIGHT = { fill: 1.6, key: 1.3 };
const ROOM_LIGHT = { fill: 0.35, key: 1.6 };
const lightBase = { ...CAPTURE_LIGHT, env: 0.9, glass: SHELL.glassReflection };
// the room's look on top of the lights: contact shading (AO) and exposure, both scaled by the room light (D59);
// its dev command `look` tries other settings
// the baked room light (D62): loaded after each build's models
const lightMaps = new LightMaps(scene);
const look = new Look({ renderer, scene, camera, composer, loop, lightBase, lightMaps, relight: () => applyLighting(), recapture: () => room && captureEnvironment(room), invalidate: () => loop.invalidate() });
function applyLighting() {
  const L = LIGHTING;
  const fill = scene.getObjectByName('fill'), key = scene.getObjectByName('key-light'), glass = scene.getObjectByName('window-glass');
  if (fill) fill.intensity = lightBase.fill * L.room;
  if (key) key.intensity = lightBase.key * L.room;
  scene.environmentIntensity = lightBase.env * L.env;
  if (glass) glass.material.envMapIntensity = lightBase.glass * L.env;   // its own envMap ignores the scene's intensity
  if (look) look.applyLighting(L);
  if (lightMaps) lightMaps.applyLighting(L);
  sceneManager.applyLighting();
  loop.invalidate();
}
let fading = false;
onLightingChange(() => {
  applyLighting();
  if (fading) return;
  fading = true;
  loop.animate({ update: () => { const more = stepLightingFade(); if (!more) fading = false; return more; } });
});

// Reflections: once everything is loaded, the room (and the sky through the window) is captured from the seat into
// a pre-filtered environment map, so materials reflect their real surroundings instead of a flat fill light.
let envTarget = null;
function captureEnvironment(r) {
  const t0 = performance.now();
  const vp = r.viewpoints.find((v) => v.id === r.startViewpoint) || r.viewpoints[0];
  const pmrem = new THREE.PMREMGenerator(renderer);
  // captured with the lights on whatever the mode, so dimming scales a lit room's reflections (an 'off' capture would
  // stay black after switching back on)
  const mode = { ...LIGHTING };
  Object.assign(lightBase, CAPTURE_LIGHT);
  Object.assign(LIGHTING, levelsOf('on')); applyLighting();
  renderer.shadowMap.needsUpdate = true;
  const target = pmrem.fromScene(scene, 0.02, 0.05, 40, { position: new THREE.Vector3(...(vp ? vp.position : [0, 1.2, 0])), size: 256 });
  pmrem.dispose();
  Object.assign(LIGHTING, mode);
  if (envTarget) envTarget.dispose();
  envTarget = target;
  scene.environment = target.texture;
  lightBase.env = 0.9;
  // the window glass reflects the captured room with its own (weaker) strength
  const glass = scene.getObjectByName('window-glass');
  if (glass) { glass.material.envMap = target.texture; glass.material.needsUpdate = true; }
  Object.assign(lightBase, ROOM_LIGHT);
  applyLighting();
  renderer.shadowMap.needsUpdate = true;
  loop.invalidate();
  bridge.log('info', `environment captured in ${(performance.now() - t0).toFixed(0)} ms`);
}

// Dev measurement: draws n frames back to back and waits for the GPU, so ms/frame is the real per-frame cost.
// Still frames (the default) reuse the AO like ambient frames do; moving ones work it out every frame.
function bench(n, moving = false) {
  const gl = renderer.getContext(), px = new Uint8Array(4);
  const sync = () => gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, px);
  const busy = loop.busy;
  loop.busy = moving;
  loop.draw(); sync();
  const t0 = performance.now();
  for (let i = 0; i < n; i++) {
    const t = performance.now() / 1000;
    if (sky) sky.ambient(1 / 30, t);
    skyEvent.ambient();   // a running sky event's own work (its uniforms, the glitches, the light through the window)
    sceneManager.ambient(1 / 30, t);
    loop.draw();
  }
  sync();
  const ms = (performance.now() - t0) / n;
  loop.busy = busy;
  bridge.log('info', `bench: ${ms.toFixed(2)} ms/frame over ${n} ${moving ? 'moving' : 'still'} frames${skyEvent.live ? ' with the sky event' : ''}; ${canvas.width}x${canvas.height}, fov ${camera.fov.toFixed(0)}, bloom ${bloom.enabled ? 'on' : 'off'}, sky ${sky && sky.mesh.visible ? 'on' : 'off'}, hole ${sky && sky.uniforms.uHole.value ? 'on' : 'off'}, ${look.describe()}, ${renderer.info.render.calls} calls, ${renderer.info.render.triangles} tris, ${renderer.info.memory.textures} textures`);
  loop.invalidate();
}

async function activate(objectId, hit) {
  const entry = sceneManager.get(objectId);
  if (!entry) return;
  const { def, inst } = entry;
  // an object with parts (a drawer's link list) says which of its actions, if any, the click was for
  if (inst.onActivateAt) {
    const actionId = hit && inst.onActivateAt(hit);
    if (actionId) await runAction(actionId, inst);
    return;
  }
  if (inst.onActivate) inst.onActivate();
  if (!def.action) return;
  await runAction(def.action, inst);
}

async function runAction(actionId, inst) {
  const action = actions.get(actionId);
  if (!action) return;
  if (action.type === 'viewpoint') { cameraController.goTo(action.viewpoint); return; }
  if (action.type === 'lights') {
    const now = action.lights === 'cycle' ? cycleLightMode() : (setLightMode(action.lights), lightMode());
    bridge.log('info', `lights: ${now}`);
    if (inst.onActionResult) inst.onActionResult({ ok: true });
    return;
  }
  const result = await bridge.invokeAction(action.id);
  if (inst.onActionResult) inst.onActionResult(result);
  if (!result.ok) bridge.log('warn', `action '${action.id}' failed: ${result.message}`);
}

// ------------------------------------------------------------------ host messages

bridge.on('init', (msg) => {
  // the remembered light mode, at once (no fade, nothing sent back)
  if (msg.lightMode) setLightMode(msg.lightMode, { fade: false, store: false });
  hud.applyLayout(msg.hud);
  try { build(msg.room); }
  catch (e) { bridge.log('error', `building the room failed: ${e && e.stack || e}`); }
});
bridge.on('pointer', (msg) => input.onHostPointer(msg));
bridge.on('telemetry', (msg) => widgets.onTelemetry(msg));
bridge.on('feed', (msg) => hud.setFeed(msg));
bridge.on('lifecycle', (msg) => loop.setState(msg.state));
bridge.on('skyEvent', (msg) => skyEvent.onMessage(msg.ev));
bridge.on('mode', (msg) => input.setCommandMode(msg.mode === 'command'));
bridge.on('diag', (msg) => {
  if (msg.kind === 'stats') {
    bridge.diag('stats', {
      monitor, state: loop.state, framesTotal: loop.framesTotal, fpsLastSecond: loop.fpsLastSecond, ambient: loop.ambientRunning,
      camera: cameraController.describe(), hovered: input.hoveredId, objects: sceneManager.instances.size,
      calls: renderer.info.render.calls, triangles: renderer.info.render.triangles,
      textures: renderer.info.memory.textures, geometries: renderer.info.memory.geometries,
    });
  } else if (msg.kind === 'where') {
    // screen positions (physical px, relative to this monitor) of every clickable object, for scripted click tests
    const dpr = window.devicePixelRatio || 1, w = canvas.clientWidth, h = canvas.clientHeight;
    const items = [];
    for (const [id, { inst }] of sceneManager.instances) {
      if (!inst.pickables || !inst.pickables.length) continue;
      const box = new THREE.Box3().setFromObject(inst.pickables[0]);
      const p = box.getCenter(new THREE.Vector3()).project(camera);
      if (p.z > 1) continue;
      const x = (p.x + 1) / 2 * w, y = (1 - p.y) / 2 * h;
      if (x < 0 || y < 0 || x > w || y > h) continue;
      items.push({ id, x: Math.round(x * dpr), y: Math.round(y * dpr) });
    }
    bridge.diag('where', { items });
  }
});
bridge.on('dev', (msg) => {
  switch (msg.cmd) {
    case 'viewpoint': cameraController.goTo(msg.arg); break;
    case 'ambient': loop.ambientEnabled = msg.arg === 'on'; loop.invalidate(); break;
    case 'lose-context': renderer.getContext().getExtension('WEBGL_lose_context')?.loseContext(); break;
    case 'bench': {   // bench <frames> [moving]: moving works the AO out every frame, as while the view moves
      const [frames, kind] = String(msg.arg || '').split(/\s+/);
      bench(Number(frames) || 120, kind === 'moving');
      break;
    }
    case 'orbit': if (sky && Number(msg.arg) >= 10) sky.orbitSeconds = Number(msg.arg); loop.invalidate(); break;   // seconds per orbit
    case 'sky': if (sky) sky.mesh.visible = msg.arg !== 'off'; loop.invalidate(); break;
    case 'hole': if (sky && sky.settings) sky.uniforms.uHole.value = msg.arg === 'off' ? 0 : 1; loop.invalidate(); break;
    case 'bloom': {   // bloom off | on | <strength> <radius> <threshold>
      const a = String(msg.arg || '').split(/\s+/).map(Number);
      if (msg.arg === 'off' || msg.arg === 'on') bloom.enabled = msg.arg === 'on';
      else if (a.length === 3 && a.every(Number.isFinite)) { [bloom.strength, bloom.radius, bloom.threshold] = a; }
      loop.invalidate(); break;
    }
    case 'roomglow': {   // roomglow <glow> [bounce] [pane]: the flaring disc's light in the room (WindowFlash), for tuning
      const [g, b, pn] = String(msg.arg || '').split(/\s+/).map(Number);
      if (Number.isFinite(g)) ROOM_FLASH.glow = g;
      if (Number.isFinite(b)) ROOM_FLASH.bounce = b;
      if (Number.isFinite(pn)) ROOM_FLASH.pane = pn;
      bridge.log('info', `roomglow ${ROOM_FLASH.glow} ${ROOM_FLASH.bounce} ${ROOM_FLASH.pane}`);
      loop.invalidate(); break;
    }
    case 'pick': {   // pick <x> <y>: what a click at these CSS pixels would hit
      const [x, y] = String(msg.arg || '').split(/\s+/).map(Number);
      const id = input.pick(x, y), e = id && sceneManager.get(id);
      bridge.log('info', `pick ${x},${y}: ${e ? `${id} (${e.def.type}${e.def.action ? `, action ${e.def.action}` : ''})` : id || 'nothing'}`);
      break;
    }
    case 'fov': camera.fov = Number(msg.arg) || 60; camera.updateProjectionMatrix(); loop.invalidate(); break;
    case 'visible': {   // visible <object name> on|off : show or hide one object (diagnostics)
      const [name, state] = String(msg.arg || '').split(' ');
      const o = scene.getObjectByName(name);
      if (o) { o.visible = state !== 'off'; renderer.shadowMap.needsUpdate = true; loop.invalidate(); }
      bridge.log('info', o ? `visible ${name}: ${o.visible}` : `visible: no object '${name}'`);
      break;
    }

    case 'mats': {   // mats <regex> : materials whose name (or mesh's) matches, with their emissive state (diagnostics)
      const re = new RegExp(msg.arg || '.', 'i'), seen = new Set();
      scene.traverse((o) => {
        if (!o.isMesh || seen.has(o.material) || !(re.test(o.material.name || '') || re.test(o.name))) return;
        seen.add(o.material);
        const mt = o.material;
        bridge.log('info', `mats: ${o.name} | ${mt.name} | ${mt.type} | ei ${mt.emissiveIntensity} base ${mt.userData.baseEmissive} | emissive #${mt.emissive ? mt.emissive.getHexString() : '-'} map ${!!mt.emissiveMap} | color #${mt.color ? mt.color.getHexString() : '-'} | visible ${o.visible}`);
      });
      break;
    }
    case 'matmap': {   // matmap <object name> <map property> off|on : drop or restore one texture map (diagnostics)
      const [name, prop, state] = String(msg.arg || '').split(' ');
      const o = name === '*' ? scene : scene.getObjectByName(name);
      let n = 0;
      if (o) o.traverse((x) => {
        if (!x.isMesh || !(prop in x.material)) return;
        const mt = x.material;
        mt.userData.saved ??= {};
        if (state === 'off' && mt[prop]) { mt.userData.saved[prop] = mt[prop]; mt[prop] = null; n++; }
        if (state === 'on' && mt.userData.saved[prop]) { mt[prop] = mt.userData.saved[prop]; n++; }
        mt.needsUpdate = true;
      });
      loop.invalidate();
      bridge.log('info', `matmap ${name} ${prop} ${state}: ${n} material(s)`);
      break;
    }
    case 'frames': {   // frames <ms> : record drawn-frame intervals for that long (start a camera move right after)
      loop.record = { until: performance.now() + (Number(msg.arg) || 2000), frames: [], done: (fr) => {
        const iv = fr.slice(1).map((x, i) => x[0] - fr[i][0]), busy = fr.filter((x) => x[2]).length;
        const s = [...iv].sort((a, b) => a - b), pct = (p) => (s[Math.min(s.length - 1, Math.floor(p * s.length))] || 0).toFixed(1);
        const draw = fr.map((x) => x[1]).sort((a, b) => a - b);
        bridge.log('info', `frames: ${fr.length} drawn (${busy} moving), interval median ${pct(0.5)} ms, p90 ${pct(0.9)}, max ${pct(0.999)}; draw call median ${draw[draw.length >> 1].toFixed(2)} ms, max ${draw[draw.length - 1].toFixed(2)}; ${iv.map((v) => v.toFixed(0)).join(' ')}`);
      } };
      break;
    }
    case 'max-fps': {   // max-fps <n> : target rate while something moves (camera, hover, fades); config maxFps until reload
      const n = Number(msg.arg);
      if (n >= 10 && n <= 300) loop.maxFps = n;
      bridge.log('info', `movement fps: target ${loop.maxFps}, display ${loop.refreshHz.toFixed(1)} Hz -> ${loop.pacedFps(loop.maxFps).toFixed(1)} fps (every ${loop.divisor(loop.maxFps)} refreshes)`);
      break;
    }
    case 'ambient-fps': {   // ambient-fps <n> : target rate of the ambient animation (paced to refresh/N)
      const n = Number(msg.arg);
      if (n >= 5 && n <= 240) { loop.ambientFps = n; loop.invalidate(); }
      bridge.log('info', `ambient fps: target ${loop.ambientFps}, display ${loop.refreshHz.toFixed(1)} Hz -> ${loop.pacedFps(loop.ambientFps).toFixed(1)} fps (every ${loop.divisor(loop.ambientFps)} refreshes)`);
      break;
    }
    case 'lights': {   // lights on | moody | off | cycle
      const now = msg.arg === 'cycle' ? cycleLightMode() : (setLightMode(msg.arg) ? lightMode() : null);
      bridge.log('info', now ? `lights: ${now}` : `lights: unknown mode '${msg.arg}'`);
      break;
    }
    case 'hud': {   // hud on | off : show or hide the window holograms (diagnostics)
      hud.group.visible = hud.visible = msg.arg !== 'off';
      bridge.log('info', `hud: ${hud.visible ? 'on' : 'off'}`);
      loop.invalidate();
      break;
    }
    case 'sky-event': bridge.log('info', skyEvent.describe()); break;
    case 'look': bridge.log('info', look.command(msg.arg)); break;   // look <what> <value>: see scene/Look.js
    case 'basis-diag': diagnoseTranscoder(msg.arg).then((s) => bridge.log('info', 'basis-diag: ' + s)); break;
    case 'ktx2-test': testCompressedTexture(msg.arg || 'tex-wall-metalness.ktx2').then((s) => bridge.log('info', s)); break;
    case 'ktx2-check': checkCompressedTextures().then((r) => bridge.log('info', r), (e) => bridge.log('warn', `KTX2 transcoder failed: ${e && e.message || e}`)); break;
  }
});

// ------------------------------------------------------------------ window and GPU events

window.addEventListener('resize', () => {
  camera.aspect = window.innerWidth / window.innerHeight;
  camera.updateProjectionMatrix();
  renderer.setSize(window.innerWidth, window.innerHeight, false);
  composer.setSize(window.innerWidth, window.innerHeight);
  loop.invalidate();
});

let glLost = false;   // told to the watchdog (D70): a context not restored within 15 s gets the page reloaded
canvas.addEventListener('webglcontextlost', (e) => { e.preventDefault(); glLost = true; bridge.log('warn', 'WebGL context lost'); });
canvas.addEventListener('webglcontextrestored', () => {
  glLost = false;
  bridge.log('info', 'WebGL context restored; rebuilding the scene');
  if (room) build(room);
  loop.invalidate();
});

loop.onFirstFrame = () => {
  const gl = renderer.getContext();
  const dbg = gl.getExtension('WEBGL_debug_renderer_info');
  const gpu = dbg ? gl.getParameter(dbg.UNMASKED_RENDERER_WEBGL) : 'unknown';
  bridge.log('info', `first frame ${(performance.now() - pageStart).toFixed(0)} ms after page start; ${canvas.width}x${canvas.height} dpr=${window.devicePixelRatio}; ${gpu}`);
};

window.addEventListener('error', (e) => bridge.log('error', `${e.message} at ${e.filename}:${e.lineno}`));
window.addEventListener('unhandledrejection', (e) => bridge.log('error', `unhandled rejection: ${e.reason && e.reason.stack || e.reason}`));

bridge.ready(`monitor ${monitor}, three r${THREE.REVISION}`);

// the watchdog's heartbeat (D70): the host reloads a shown page that goes silent, keeps failing to draw, or stays
// without WebGL. A suspended page sends nothing, and the host does not judge it then.
setInterval(() => {
  const [errors, last] = loop.takeDrawErrors();
  if (errors > 0) bridge.log('error', `${errors} frame(s) failed to draw: ${last && last.stack || last}`);
  bridge.alive(errors, glLost);
}, 5000);
