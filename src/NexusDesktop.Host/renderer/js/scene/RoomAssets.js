import * as THREE from '../three.js';
import { GLTFLoader } from '../../vendor/three/addons/GLTFLoader.js';
import { KTX2Loader } from '../../vendor/three/addons/KTX2Loader.js';
import * as bridge from '../bridge.js';

// Loads the user's assets from the data folder (served by the host as https://assets.nexusdesktop/).
// Every loader resolves to null when a file is missing or broken, and logs why: the room then keeps its placeholder.

export const ASSETS = 'https://assets.nexusdesktop/';

const textureLoader = new THREE.TextureLoader();
const gltfLoader = new GLTFLoader();

// GPU-compressed textures (KTX2 / Basis): a 2048x2048 map takes ~5 MB of graphics memory instead of ~21 MB, and
// each monitor holds its own copy of the room. The Basis transcoder (WebAssembly, in a worker) starts on the first
// KTX2 file, so it costs nothing while the pack has none. Models with KHR_texture_basisu need it; loose textures use
// a .ktx2 next to the .png when there is one.
let ktx2 = null;
export function initCompressedTextures(renderer) {
  try {
    ktx2 = new KTX2Loader()
      .setTranscoderPath(new URL('../../vendor/three/basis/', import.meta.url).href)
      .setWorkerLimit(2)
      .detectSupport(renderer);
    gltfLoader.setKTX2Loader(ktx2);
  } catch (e) { ktx2 = null; bridge.log('warn', `KTX2 textures unavailable: ${e.message}`); }
}

/** Dev check: starts the transcoder (worker + WebAssembly) without a file, to prove the page may run it. */
export async function checkCompressedTextures() {
  if (!ktx2) return 'KTX2 loader not initialised';
  const t0 = performance.now();
  await ktx2.init();
  return `KTX2 transcoder ready in ${(performance.now() - t0).toFixed(0)} ms`;
}

/** Dev check: decodes one .ktx2 asset, reporting worker errors and a 20 s timeout instead of hanging. */
export async function testCompressedTexture(name) {
  if (!ktx2) return 'KTX2 loader not initialised';
  await ktx2.init();
  const errs = [];
  for (const w of ktx2.workerPool.workers || []) {
    w.addEventListener('error', (e) => errs.push(`worker error: ${e.message} @${e.filename}:${e.lineno}`));
    w.addEventListener('messageerror', () => errs.push('worker messageerror'));
    w.addEventListener('message', (e) => { if (e.data && e.data.type === 'error') errs.push(`worker reply error: ${e.data.error}`); });
  }
  const t0 = performance.now();
  const result = await Promise.race([
    ktx2.loadAsync(ASSETS + name).then((t) => `ok ${t.image.width}x${t.image.height} format ${t.format} mips ${t.mipmaps.length}`, (e) => `rejected: ${e && e.message || e}`),
    new Promise((r) => setTimeout(() => r('TIMEOUT after 20 s'), 20000)),
  ]);
  return `${name}: ${result} in ${(performance.now() - t0).toFixed(0)} ms; workers ${(ktx2.workerPool.workers || []).length}; ${errs.join(' | ') || 'no worker errors'}`;
}

/** Dev check: starts the Basis transcoder in a worker exactly as KTX2Loader does, reporting every step. */
export async function diagnoseTranscoder(fileName) {
  const base = new URL('../../vendor/three/basis/', import.meta.url).href;
  const js = await (await fetch(base + 'basis_transcoder.js')).text();
  const wasm = await (await fetch(base + 'basis_transcoder.wasm')).arrayBuffer();
  const file = fileName ? await (await fetch(ASSETS + fileName)).arrayBuffer() : null;
  const body = js + `
    const say = (m) => self.postMessage(String(m));
    self.addEventListener('unhandledrejection', (e) => say('unhandledrejection: ' + (e.reason && (e.reason.stack || e.reason.message) || e.reason)));
    self.onmessage = (e) => {
      say('worker got init, wasm ' + e.data.wasm.byteLength + ' bytes');
      const M = { wasmBinary: e.data.wasm, print: (t) => say('print: ' + t), printErr: (t) => say('printErr: ' + t),
        onAbort: (w) => say('abort: ' + w),
        onRuntimeInitialized: () => {
          say('runtime initialized');
          try {
            M.initializeBasis(); say('initializeBasis ok; KTX2File ' + typeof M.KTX2File);
            if (e.data.file) { const f = new M.KTX2File(new Uint8Array(e.data.file)); say('file valid ' + f.isValid() + ' uastc ' + f.isUASTC() + ' ' + f.getWidth() + 'x' + f.getHeight() + ' levels ' + f.getLevels() + ' startTranscoding ' + f.startTranscoding()); f.close(); f.delete(); }
          } catch (err) { say('after init threw: ' + (err.stack || err)); }
        } };
      try { const r = BASIS(M); say('BASIS() returned ' + typeof r); if (r && r.then) r.then(() => say('BASIS promise resolved'), (err) => say('BASIS promise rejected: ' + (err.stack || err))); }
      catch (err) { say('BASIS() threw: ' + (err.stack || err)); }
    };`;
  const url = URL.createObjectURL(new Blob([body]));
  const lines = [];
  return await new Promise((resolve) => {
    let w;
    try { w = new Worker(url); } catch (err) { resolve('new Worker threw: ' + err.message); return; }
    w.onmessage = (e) => lines.push(e.data);
    w.onerror = (e) => lines.push(`worker onerror: ${e.message} @${e.lineno}`);
    w.postMessage({ wasm, file }, file ? [wasm, file] : [wasm]);
    setTimeout(() => { w.terminate(); URL.revokeObjectURL(url); resolve(lines.join(' || ') || 'no messages at all'); }, 8000);
  });
}

export async function loadText(name) {
  try {
    const r = await fetch(ASSETS + name, { cache: 'no-store' });
    if (!r.ok) { if (r.status !== 404) bridge.log('warn', `asset ${name}: HTTP ${r.status}`); return null; }
    return await r.text();
  } catch (e) { bridge.log('warn', `asset ${name}: ${e.message}`); return null; }
}

/** @param {'srgb'|'data'} kind  colour textures are sRGB; roughness and similar maps are plain data */
export async function loadTexture(name, kind = 'srgb') {
  const t0 = performance.now();
  if (ktx2 && name.endsWith('.png')) {
    const kname = name.slice(0, -4) + '.ktx2';
    try {
      const tex = await ktx2.loadAsync(ASSETS + kname);
      tex.colorSpace = kind === 'srgb' ? THREE.SRGBColorSpace : THREE.NoColorSpace;
      tex.anisotropy = 4;
      // KTX2 rows run top-down and compressed textures cannot be flipped on upload the way a PNG is, so the
      // texture transform flips V instead (users that set their own repeat honour userData.flipV)
      tex.userData.flipV = true;
      tex.repeat.y = -1; tex.offset.y = 1;
      bridge.log('debug', `asset ${kname}: ${tex.image.width}x${tex.image.height} in ${(performance.now() - t0).toFixed(0)} ms`);
      return tex;
    } catch { /* no .ktx2 (or unreadable): the PNG below */ }
  }
  try {
    const tex = await textureLoader.loadAsync(ASSETS + name);
    tex.colorSpace = kind === 'srgb' ? THREE.SRGBColorSpace : THREE.NoColorSpace;
    tex.anisotropy = 4;
    bridge.log('debug', `asset ${name}: ${tex.image.width}x${tex.image.height} in ${(performance.now() - t0).toFixed(0)} ms`);
    return tex;
  } catch (e) { bridge.log('info', `asset ${name} not loaded (${e && e.message || 'missing'})`); return null; }
}

const SKIP_AO = false;   // was a TEMPORARY stop-gap for pass 2's patchy AO (D37); off since the re-bake (D38)
export async function loadModel(name) {
  const t0 = performance.now();
  try {
    const gltf = await gltfLoader.loadAsync(ASSETS + name);
    let tris = 0;
    gltf.scene.traverse((o) => { if (o.isMesh) tris += (o.geometry.index ? o.geometry.index.count : o.geometry.attributes.position.count) / 3; });
    bridge.log('info', `asset ${name}: ${tris} triangles in ${(performance.now() - t0).toFixed(0)} ms${SKIP_AO ? ' (AO map skipped, TEMPORARY)' : ''}`);
    // TEMPORARY (pass 2): the pass-2 AO bakes have hard-edged grey/dark patches (window frame, command desk,
    // monitoring rack...); without AO every model is clean. Remove once the user's AI re-bakes the AO.
    if (SKIP_AO) gltf.scene.traverse((o) => { if (o.isMesh && o.material.aoMap) { o.material.aoMap = null; o.material.needsUpdate = true; } });
    return gltf.scene;
  } catch (e) { bridge.log('info', `asset ${name} not loaded (${e && e.message || 'missing'})`); return null; }
}

/** Neon emissive is boosted above the bloom threshold, which sits above the brightest lit surface. */
export const GLOW_BOOST = 3.5;

/**
 * Collects (and boosts, once) every glowing material of a model, so it can pulse and bloom. The asset request asks
 * for glowing parts in one exact neon colour; models that set glTF emissive factors use those, so no colour search.
 */
export function collectGlowMaterials(root) {
  const mats = new Set();
  root.traverse((o) => {
    if (!o.isMesh) return;
    for (const m of Array.isArray(o.material) ? o.material : [o.material]) {
      if (!mats.has(m) && m.emissive && (m.emissive.r + m.emissive.g + m.emissive.b) > 0.01) {
        m.emissiveIntensity *= GLOW_BOOST;
        m.userData.baseEmissive = m.emissiveIntensity;
        mats.add(m);
      }
    }
  });
  return [...mats];
}
