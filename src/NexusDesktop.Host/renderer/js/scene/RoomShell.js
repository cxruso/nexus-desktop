import * as THREE from '../three.js';
import { loadTexture } from './RoomAssets.js';

// The room's architecture around the seat: a round room with a wide window straight ahead (-z), covered with the
// user's tileable PBR textures under neutral white light: tex-<surface>.png plus optional -roughness, -normal, -ao,
// -metalness and -emissive maps (surfaces: wall, floor, ceiling, trim).
// Until the textures load (or if they are missing) the surfaces are plain neutral grey.
// The dimensions are fixed here for the Phase 4 build; moving them into room.json is a listed follow-up.

export const SHELL = {
  radius: 4.6,        // m; the section models stand at 3.5 m and are up to ~0.75 m deep behind that
  height: 3.5,
  windowHalfAngle: 42,  // degrees either side of straight ahead
  sill: 0.95,         // window bottom, m (the command desk is ~1.15 m tall, just in front of it)
  head: 3.05,         // window top, m
  frameModelBottom: 0.6,  // m: where the user's window-frame.glb starts covering the wall (it reaches the ceiling)
  tile: 2,            // m covered by one texture repeat (the asset pack's textureScaleMetres)
  windowDepth: 0.45,  // m: the hull's thickness, so the window is a recess with the glass at its far end
  glassReflection: 0.35,  // how strongly the glass reflects the room (1 = physically real; the user chose this fainter one)
};

const DEG = Math.PI / 180;

// The neon colour the asset request fixes (#1E9BFF); texture pixels of this colour glow. Shared by every shell material.
export const NEON_GLOW = { value: 1.0 };
const NEON_KEY = new THREE.Color('#1E9BFF').convertSRGBToLinear();

function makeNeonKeyed(mat) {
  mat.onBeforeCompile = (shader) => {
    shader.uniforms.uNeonKey = { value: NEON_KEY };
    shader.uniforms.uNeonGlow = NEON_GLOW;
    shader.fragmentShader = 'uniform vec3 uNeonKey;\nuniform float uNeonGlow;\n' + shader.fragmentShader.replace(
      '#include <emissivemap_fragment>',
      `#include <emissivemap_fragment>
       float neonMask = 1.0 - smoothstep(0.10, 0.28, distance(diffuseColor.rgb, uNeonKey));
       totalEmissiveRadiance += diffuseColor.rgb * neonMask * 4.0 * uNeonGlow;`);
  };
  mat.customProgramCacheKey = () => 'neon-keyed';
}

// With an emissive map the inlays are marked exactly; they only need the shared pulse.
// clearWindow (walls only): no light in the window's column, above or below it (the user: a light bar on top of a
// window makes no sense), and the strips beside it fade out before the opening instead of being cut off by it.
function makeNeonMapped(mat, clearWindow = false) {
  mat.onBeforeCompile = (shader) => {
    shader.uniforms.uNeonGlow = NEON_GLOW;
    let fade = '';
    if (clearWindow) {
      shader.vertexShader = 'varying vec3 vShellPos;\n' + shader.vertexShader.replace(
        '#include <project_vertex>', '#include <project_vertex>\n vShellPos = (modelMatrix * vec4(transformed, 1.0)).xyz;');
      shader.uniforms.uWin = { value: new THREE.Vector3(SHELL.windowHalfAngle * DEG, SHELL.radius, WINDOW_LIGHT_CLEARANCE) };
      fade = `
       float offAxis = abs(atan(vShellPos.x, -vShellPos.z));             // angle from straight ahead (the window centre)
       float beside = (offAxis - uWin.x) * uWin.y;                       // metres along the wall from the opening's side
       totalEmissiveRadiance *= smoothstep(uWin.z * 0.5, uWin.z, beside);`;
      shader.fragmentShader = 'varying vec3 vShellPos;\nuniform vec3 uWin;\n' + shader.fragmentShader;
    }
    shader.fragmentShader = 'uniform float uNeonGlow;\n' + shader.fragmentShader.replace(
      '#include <emissivemap_fragment>', '#include <emissivemap_fragment>\n totalEmissiveRadiance *= uNeonGlow;' + fade);
  };
  mat.customProgramCacheKey = () => (clearWindow ? 'neon-mapped-wall' : 'neon-mapped');
}

/** m of wall beside the window opening kept free of light strips (they fade out over the outer half) */
const WINDOW_LIGHT_CLEARANCE = 0.6;

export function buildRoomShell() {
  const g = new THREE.Group();
  g.name = 'shell';
  const { radius: R, height: H, sill, head } = SHELL;
  const w = SHELL.windowHalfAngle * DEG;
  // the wall tile, nudged so a whole number of tiles goes round the room (no half tile anywhere)
  const tile = (2 * Math.PI * R) / Math.round((2 * Math.PI * R) / SHELL.tile);
  const mats = {
    wall: new THREE.MeshStandardMaterial({ color: 0xd8dadc, roughness: 0.85, metalness: 0, side: THREE.BackSide }),
    floor: new THREE.MeshStandardMaterial({ color: 0x9a9da0, roughness: 0.8, metalness: 0.1 }),
    ceiling: new THREE.MeshStandardMaterial({ color: 0xcfd1d3, roughness: 0.9, metalness: 0, side: THREE.BackSide }),
    trim: new THREE.MeshStandardMaterial({ color: 0x3a3e44, roughness: 0.6, metalness: 0.4 }),
  };
  const repeats = [];   // [key, material, repeatX, repeatY, offsetX, offsetY] per mesh, for the textures once they arrive

  // three's cylinder angle 0 points to +z; straight ahead (-z) is pi
  const wallPiece = (y0, y1, thetaStart, thetaLength, r = R, mat = mats.wall, key = 'wall') => {
    const m = mat.clone();
    const mesh = new THREE.Mesh(new THREE.CylinderGeometry(r, r, y1 - y0, 96, 1, true, thetaStart, thetaLength), m);
    mesh.position.y = (y0 + y1) / 2;
    // the texture's phase comes from the room's angle and height, not the piece's own edge, so the pieces above and
    // below the window continue the main wall's pattern (each used to start a fresh tile, light strips at its edges)
    repeats.push([key, m, (r * thetaLength) / tile, (y1 - y0) / tile, (r * thetaStart) / tile, y0 / tile]);
    mesh.receiveShadow = true;
    // the wall proper: LightMaps.js gives it a second UV set for the baked room light from these
    if (key === 'wall' && r === R) mesh.userData.wallPiece = { thetaStart, thetaLength, y0, y1 };
    g.add(mesh);
    return mesh;
  };
  wallPiece(0, H, Math.PI + w, 2 * Math.PI - 2 * w);   // the solid wall
  // below and above the window. Where the user's window-frame.glb covers the wall (from 0.6 m up, on the wall's own
  // radius) these pieces are hidden: two surfaces in one place flickered against each other (z-fighting)
  wallPiece(0, SHELL.frameModelBottom, Math.PI - w, 2 * w);
  wallPiece(SHELL.frameModelBottom, sill, Math.PI - w, 2 * w).name = 'shell-wall-window';
  wallPiece(head, H, Math.PI - w, 2 * w).name = 'shell-wall-window';

  const floorMat = mats.floor.clone();
  const floor = new THREE.Mesh(new THREE.CircleGeometry(R, 96), floorMat);
  floor.name = 'shell-floor';
  floor.rotation.x = -Math.PI / 2;
  repeats.push(['floor', floorMat, (2 * R) / tile, (2 * R) / tile]);
  floor.receiveShadow = true;
  g.add(floor);

  const ceilMat = mats.ceiling.clone();
  const ceiling = new THREE.Mesh(new THREE.CircleGeometry(R, 96), ceilMat);
  ceiling.name = 'shell-ceiling';
  ceiling.rotation.x = -Math.PI / 2;
  ceiling.position.y = H;
  repeats.push(['ceiling', ceilMat, (2 * R) / tile, (2 * R) / tile]);
  g.add(ceiling);

  // window frame: sill and head bands plus the two side posts, in the trim texture
  const band = 0.14, depth = 0.12;
  for (const y of [sill, head]) {
    const m = mats.trim.clone();
    const mesh = new THREE.Mesh(new THREE.CylinderGeometry(R - depth, R - depth, band, 96, 1, true, Math.PI - w, 2 * w), m);
    m.side = THREE.DoubleSide;
    mesh.name = 'shell-frame';
    mesh.position.y = y;
    repeats.push(['trim', m, (R * 2 * w) / tile, band / tile]);
    g.add(mesh);
  }
  for (const s of [-1, 1]) {
    const m = mats.trim.clone();
    const post = new THREE.Mesh(new THREE.BoxGeometry(0.16, head - sill + band, depth * 2), m);
    const a = Math.PI + s * w;
    post.name = 'shell-frame';
    post.position.set(Math.sin(a) * (R - depth), (sill + head) / 2, Math.cos(a) * (R - depth));
    post.rotation.y = a;
    repeats.push(['trim', m, 0.16 / tile, (head - sill) / tile]);
    g.add(post);
  }

  // The window has depth: the hull is SHELL.windowDepth thick, so the opening is a recess (sill, head and side faces in
  // the trim finish) with the glass at its far end. The glass is drawn additively: it only adds a faint reflection of
  // the room (stronger at grazing angles, as real glass does), so space behind it stays black where nothing reflects.
  const D = SHELL.windowDepth;
  const recessMat = () => { const m = mats.trim.clone(); m.side = THREE.DoubleSide; return m; };
  for (const [y, up] of [[sill, true], [head, false]]) {
    const m = recessMat();
    // RingGeometry lies in XY; turned flat, its angle pi/2 (up) or -pi/2 (down) points straight ahead (-z)
    const centre = up ? Math.PI / 2 : -Math.PI / 2;
    const ring = new THREE.Mesh(new THREE.RingGeometry(R, R + D, 96, 1, centre - w, 2 * w), m);
    ring.name = 'shell-frame';
    ring.rotation.x = up ? -Math.PI / 2 : Math.PI / 2;
    ring.position.y = y;
    repeats.push(['trim', m, (R * 2 * w) / tile, D / tile]);
    ring.receiveShadow = true;
    g.add(ring);
  }
  for (const s of [-1, 1]) {
    const m = recessMat();
    const a = Math.PI + s * w;                       // three's angle: 0 = +z, pi = straight ahead
    const jamb = new THREE.Mesh(new THREE.PlaneGeometry(D, head - sill), m);
    jamb.name = 'shell-frame';
    jamb.position.set(Math.sin(a) * (R + D / 2), (sill + head) / 2, Math.cos(a) * (R + D / 2));
    jamb.rotation.y = a + Math.PI / 2;               // the plane runs radially, facing along the wall
    repeats.push(['trim', m, D / tile, (head - sill) / tile]);
    jamb.receiveShadow = true;
    g.add(jamb);
  }
  const glass = new THREE.Mesh(
    new THREE.CylinderGeometry(R + D, R + D, head - sill, 96, 1, true, Math.PI - w, 2 * w),
    new THREE.MeshStandardMaterial({
      color: 0x000000, roughness: 0.04, metalness: 0, side: THREE.BackSide,
      transparent: true, depthWrite: false, blending: THREE.AdditiveBlending,
      envMapIntensity: SHELL.glassReflection,
    }));
  glass.name = 'window-glass';
  glass.position.y = (sill + head) / 2;
  glass.renderOrder = 1001;                          // after the sky
  g.add(glass);

  // (no light from the window: a spot there left a static hotspot on the desk; the user wants no point lights)

  // neutral white light: soft overall fill plus a gentle key from above
  const hemi = new THREE.HemisphereLight(0xffffff, 0xb8bcc0, 1.6);
  hemi.name = 'fill';
  g.add(hemi);
  const key = new THREE.DirectionalLight(0xffffff, 1.3);
  key.name = 'key-light';
  key.position.set(0.8, 7, 1.2);
  key.castShadow = true;               // soft contact shadows under the furniture (drawn once, the room is static)
  key.shadow.mapSize.set(2048, 2048);
  Object.assign(key.shadow.camera, { left: -R, right: R, top: R, bottom: -R, near: 1, far: 12 });
  key.shadow.bias = -0.0004;
  key.shadow.normalBias = 0.02;
  key.shadow.radius = 8;               // a wide, soft edge (Phase 7 lighting, D59)
  g.add(key);

  // names: which sets to load (tex-<name>*.png). Each set is six 2048x2048 maps, about 120 MB of graphics memory
  // per scene, so the floor, ceiling and trim sets are loaded only for stand-ins that no model replaced.
  g.userData.applyTextures = async (invalidate, names = ['wall', 'floor', 'ceiling', 'trim']) => {
    const maps = { map: ['', 'srgb'], rough: ['-roughness', 'data'], normal: ['-normal', 'data'], ao: ['-ao', 'data'],
      metal: ['-metalness', 'data'], glow: ['-emissive', 'srgb'] };
    const loaded = {};
    await Promise.all(names.map(async (n) => {
      loaded[n] = {};
      await Promise.all(Object.entries(maps).map(async ([k, [suffix, kind]]) => { loaded[n][k] = await loadTexture(`tex-${n}${suffix}.png`, kind); }));
    }));
    for (const [key, mat, rx, ry, ox = 0, oy = 0] of repeats) {
      const t = loaded[key];
      if (!t || !t.map) continue;
      // clones share the uploaded image; only the repeat and phase differ
      const tiled = (tex) => {
        const c = tex.clone(); c.wrapS = c.wrapT = THREE.RepeatWrapping;
        // a KTX2 image is stored top-down: flipping V keeps the pattern (and its light strips) at the PNG's heights
        if (tex.userData.flipV) { c.repeat.set(rx, -ry); c.offset.set(ox, 1 - oy); } else { c.repeat.set(rx, ry); c.offset.set(ox, oy); }
        return c;
      };
      mat.map = tiled(t.map);
      mat.color.set(0xffffff);
      if (t.rough) { mat.roughnessMap = tiled(t.rough); mat.roughness = 1; }
      if (t.normal) { mat.normalMap = tiled(t.normal); }   // OpenGL convention (+Y green), as three expects
      if (t.ao) { mat.aoMap = tiled(t.ao); mat.aoMapIntensity = 1; }
      if (t.metal) { mat.metalnessMap = tiled(t.metal); mat.metalness = 1; }
      if (t.glow) {
        mat.emissiveMap = tiled(t.glow);
        mat.emissive.set(0xffffff);
        mat.emissiveIntensity = 4;      // the inlays sit above the bloom threshold, like the furniture neon
        makeNeonMapped(mat, key === 'wall');
      } else {
        makeNeonKeyed(mat);
      }
      mat.needsUpdate = true;
    }
    invalidate();
  };  return g;
}
