// Baked room light (D60, D62): light maps from the user's AI, baked in Cycles over the assembled room.
//
// lightmap-manifest.json lists, per model, two maps on the model's second UV set (TEXCOORD_1, glTF orientation):
//   room  - light from the cool-white panel, strips and pendant; follows the light switch's room factor
//   neon  - light from the #1E9BFF accents; follows the accents factor
// Each is an 8-bit sRGB PNG: linear = srgb_to_linear(pixel) * scale. A Cycles diffuse bake with colour off gives the
// light a surface reflects per unit of albedo; three's indirect diffuse is irradiance * albedo / pi, so the maps go in
// as irradiance = pi * value.
//
// The app's wall has no second UV set of its own: it gets one here, the wall unrolled as a panorama seen from the seat
// (U = (phi + 180°) / 360°, phi = atan2(x, -z); V = 1 - y / 3.5, top row = ceiling).
//
// On a light-mapped material the bake replaces what the real-time lights faked, so their share there is scaled:
//   fill  - the hemisphere fill (the bake has the bounce light)
//   key   - the key light's diffuse part (its highlights stay)
//   ibl   - diffuse light from the captured reflections
//   ao    - the material's own AO map (the bake already holds the occlusion)
// Dev command `look lm on|off|room|neon|fill|key|ibl|ao <n>|show` tries other values until the next page load.

import * as THREE from '../three.js';
import * as bridge from '../bridge.js';
import { loadText, loadTexture } from './RoomAssets.js';

const ROOM_HEIGHT = 3.5;

// the blend the user approved in the room (D62): the bake a little under full strength, half the key light kept for
// the relief a light map cannot carry (the wall's panels went flat without it)
const DEFAULTS = { room: 0.8, neon: 1, fill: 0, key: 0.5, ibl: 0.5, ao: 0.5 };

// three's lights_fragment_maps with its single light map replaced by the two weighted layers
const MAPS_CHUNK = (() => {
  const src = THREE.ShaderChunk.lights_fragment_maps;
  const lm = 'vec4 lightMapTexel = texture2D( lightMap, vLightMapUv );\n\t\tvec3 lightMapIrradiance = lightMapTexel.rgb * lightMapIntensity;\n\t\tirradiance += lightMapIrradiance;';
  const ibl = 'iblIrradiance += getIBLIrradiance( geometryNormal );';
  if (!src.includes(lm) || !src.includes(ibl)) return null;
  return src
    .replace(lm, 'irradiance *= uLmFill;\n\t\tirradiance += texture2D( lightMap, vLightMapUv ).rgb * uLmRoom + texture2D( lightMapNeon, vLightMapUv ).rgb * uLmNeon;')
    .replace(ibl, 'iblIrradiance += getIBLIrradiance( geometryNormal ) * uLmIbl;');
})();

export class LightMaps {
  constructor(scene) {
    this.scene = scene;
    this.settings = { ...DEFAULTS };
    this.enabled = true;
    this.models = [];          // { name, scale: {room, neon}, uniforms, materials: [{mat, ao}] }
    this.textures = new Map(); // file -> texture (kept across rebuilds)
    this.L = { room: 1, accents: 1 };
  }

  /** After the room's models have loaded: applies every light map the manifest lists. Resolves to the count applied. */
  async load() {
    this.models = [];
    if (!MAPS_CHUNK) { bridge.log('warn', 'light maps not used: this three.js build has a different lights_fragment_maps'); return 0; }
    const text = await loadText('lightmap-manifest.json');
    if (!text) return 0;
    let files;
    try { files = JSON.parse(text).files; if (!Array.isArray(files)) throw new Error('no "files" list'); }
    catch (e) { bridge.log('warn', `lightmap-manifest.json not used: ${e.message}`); return 0; }

    const byModel = new Map();
    for (const f of files) {
      if (!f || typeof f.file !== 'string' || !/^lightmap-[\w-]+\.png$/.test(f.file) || !['room', 'neon'].includes(f.layer)
        || !(Number(f.scale) > 0) || typeof f.model !== 'string') { bridge.log('warn', `lightmap-manifest.json: skipped an entry (${f && f.file})`); continue; }
      if (!byModel.has(f.model)) byModel.set(f.model, {});
      byModel.get(f.model)[f.layer] = f;
    }
    const t0 = performance.now();
    const notes = [];
    await Promise.all([...byModel].map(async ([model, layers]) => {
      if (!layers.room || !layers.neon) { notes.push(`${model}: needs both layers`); return; }
      const target = this.findModel(model);
      if (!target) { notes.push(`${model}: not in the room`); return; }
      const wrap = model === 'wall';
      const [room, neon] = await Promise.all([this.texture(layers.room.file, wrap), this.texture(layers.neon.file, wrap)]);
      if (!room || !neon) { notes.push(`${model}: map missing`); return; }
      notes.push(this.apply(model, target, room, neon, { room: Number(layers.room.scale), neon: Number(layers.neon.scale) }));
    }));
    this.applyLighting(this.L);
    bridge.log('info', `light maps in ${(performance.now() - t0).toFixed(0)} ms: ${notes.join('; ') || 'none listed'}`);
    return this.models.length;
  }

  /** The room object a manifest entry names: 'wall', a shell model, a prop or a section model. */
  findModel(model) {
    if (model === 'wall') {
      const pieces = [];
      this.scene.traverse((o) => { if (o.isMesh && o.userData.wallPiece) pieces.push(o); });
      return pieces.length ? pieces : null;
    }
    const m = /^section-([\w-]+)\.glb$/.exec(model);
    const obj = this.scene.getObjectByName(`shell:${model}`) || this.scene.getObjectByName(`prop:${model}`)
      || (m && this.scene.getObjectByName(`model:${m[1]}`));
    return obj ? [obj] : null;
  }

  async texture(file, wrap) {
    const key = file + (wrap ? '|wrap' : '');
    if (this.textures.has(key)) return this.textures.get(key);
    const tex = await loadTexture(file, 'srgb');
    if (!tex) return null;
    // glTF orientation: the image's top-left is UV (0, 0)
    if (tex.userData.flipV) { tex.repeat.y = 1; tex.offset.y = 0; } else tex.flipY = false;
    tex.channel = 1;
    if (wrap) tex.wrapS = THREE.RepeatWrapping;   // the wall's panorama runs on round the back of the room
    tex.needsUpdate = true;
    this.textures.set(key, tex);
    return tex;
  }

  apply(name, roots, room, neon, scale) {
    const uniforms = {
      lightMapNeon: { value: neon },
      uLmRoom: { value: 0 }, uLmNeon: { value: 0 }, uLmFill: { value: 1 }, uLmIbl: { value: 1 }, uLmKey: { value: 1 },
    };
    // which materials are drawn with a second UV set, and which also without one (those cannot take a light map)
    const withUv1 = new Set(), without = new Set();
    for (const root of roots) {
      root.traverse((o) => {
        if (!o.isMesh) return;
        if (o.userData.wallPiece && !o.geometry.attributes.uv1) addWallUv(o);
        for (const mat of Array.isArray(o.material) ? o.material : [o.material]) (o.geometry.attributes.uv1 ? withUv1 : without).add(mat);
      });
    }
    const entry = { name, scale, uniforms, materials: [] };
    let shared = 0, other = 0;
    for (const mat of withUv1) {
      if (without.has(mat)) { shared++; continue; }
      if (!mat.isMeshStandardMaterial) { other++; continue; }
      patch(mat, room, uniforms);
      entry.materials.push({ mat, ao: mat.aoMapIntensity });
    }
    this.models.push(entry);
    return `${name} on ${entry.materials.length} material(s)${shared ? `, ${shared} skipped (also used without a second UV set)` : ''}${other ? `, ${other} not standard` : ''}`;
  }

  /** The light switch's factors: called with every change and fade frame. */
  applyLighting(L) {
    this.L = L;
    const s = this.settings, on = this.enabled;
    for (const m of this.models) {
      const u = m.uniforms;
      u.uLmRoom.value = on ? Math.PI * m.scale.room * s.room * L.room : 0;
      u.uLmNeon.value = on ? Math.PI * m.scale.neon * s.neon * L.accents : 0;
      u.uLmFill.value = on ? s.fill : 1;
      u.uLmKey.value = on ? s.key : 1;
      u.uLmIbl.value = on ? s.ibl : 1;
      for (const x of m.materials) x.mat.aoMapIntensity = on ? x.ao * s.ao : x.ao;
    }
  }

  /** Dev: `look lm ...`. Returns a log line. */
  command(args) {
    const [what, v] = args;
    if (what === 'on' || what === 'off') this.enabled = what === 'on';
    else if (what in this.settings && Number.isFinite(Number(v))) this.settings[what] = Number(v);
    else if (what && what !== 'show') return `look lm: unknown '${args.join(' ')}' (on|off|${Object.keys(this.settings).join('|')} <n>|show)`;
    this.applyLighting(this.L);
    return `look lm: ${this.enabled ? 'on' : 'off'} ${JSON.stringify(this.settings)}; ${this.models.map((m) => `${m.name} x${m.materials.length}`).join(', ') || 'no maps'}`;
  }
}

/** Puts the two weighted light maps into a material's shader, keeping whatever it already changes there. */
function patch(mat, room, uniforms) {
  mat.lightMap = room;
  mat.lightMapIntensity = 1;
  const prev = mat.onBeforeCompile;
  const prevKey = mat.customProgramCacheKey();
  mat.onBeforeCompile = (shader, renderer) => {
    if (prev) prev.call(mat, shader, renderer);
    Object.assign(shader.uniforms, uniforms);
    shader.fragmentShader = 'uniform sampler2D lightMapNeon;\nuniform float uLmRoom, uLmNeon, uLmFill, uLmIbl, uLmKey;\n' + shader.fragmentShader
      .replace('#include <lights_fragment_maps>', MAPS_CHUNK)
      .replace('#include <aomap_fragment>', 'reflectedLight.directDiffuse *= uLmKey;\n#include <aomap_fragment>');
  };
  mat.customProgramCacheKey = () => prevKey + '|lightmap2';
  mat.needsUpdate = true;
}

/** A wall piece's second UV set: the room panorama, from the cylinder's own angle and height (see the top). */
function addWallUv(mesh) {
  const { thetaStart, thetaLength, y0, y1 } = mesh.userData.wallPiece;
  const uv = mesh.geometry.attributes.uv;
  const out = new Float32Array(uv.count * 2);
  for (let i = 0; i < uv.count; i++) {
    // three's cylinder: angle theta from +Z toward +X; phi = pi - theta, so U = 1 - theta / 2pi (unwrapped: the
    // texture repeats sideways, so a piece running past the back of the room needs no seam)
    const theta = thetaStart + uv.getX(i) * thetaLength;
    out[2 * i] = 1 - theta / (2 * Math.PI);
    out[2 * i + 1] = 1 - (y0 + uv.getY(i) * (y1 - y0)) / ROOM_HEIGHT;
  }
  mesh.geometry.setAttribute('uv1', new THREE.BufferAttribute(out, 2));
}
