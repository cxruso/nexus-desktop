import * as THREE from '../three.js';
import * as registry from './ObjectRegistry.js';
import { buildRoomShell, NEON_GLOW, SHELL } from './RoomShell.js';
import { loadModel, loadText, collectGlowMaterials } from './RoomAssets.js';
import { disposeShared, disposeTree } from './kit.js';
import { TravellingGlow } from './effects/TravellingGlow.js';
import { LIGHTING } from './Lighting.js';
import { readSurfaces, screenRegion } from './Surfaces.js';
import * as bridge from '../bridge.js';

const DEG = Math.PI / 180;

// Builds the room from config data: the shell, then each section (a group with origin + rotation) and its objects.
// Keeps the id -> instance map and the list of pickable meshes for the InputRouter.

export class SceneManager {
  constructor(scene, ctx) {
    this.scene = scene;
    this.ctx = ctx;
    this.root = null;
    this.instances = new Map();  // object id -> { def, inst, section }
    this.pickables = [];
    this.sectionGroups = new Map();
    this.glow = [];
    this.travel = [];
    this.travelMats = [];   // the desk's glowing materials (and the travelling light's copies): accents, not breathing
    this.roomLights = [];   // emissive that lights the room (the ceiling's light panel): dimmed with the room
    this.breath = 1;        // the breathing factor of the last ambient frame
    this.generation = 0;
  }

  build(room) {
    this.clear();
    this.generation++;
    this.root = new THREE.Group();
    this.root.name = 'room';
    this.root.add(buildRoomShell());

    for (const section of room.sections) {
      const g = new THREE.Group();
      g.name = `section:${section.id}`;
      g.position.set(...section.origin);
      g.rotation.y = (section.rotationY || 0) * DEG;
      this.sectionGroups.set(section.id, g);
      for (const def of section.objects) {
        let inst;
        try { inst = registry.create(def, this.ctx); }
        catch (e) { bridge.log('error', `object '${def.id}' (${def.type}) failed to build: ${e && e.message}`); continue; }
        const o = inst.object3d;
        o.position.set(...def.position);
        o.rotation.y = (def.rotationY || 0) * DEG;
        o.scale.setScalar(def.scale || 1);
        o.name = `object:${def.id}`;
        g.add(o);
        for (const m of inst.pickables || []) { m.userData.objectId = def.id; this.pickables.push(m); }
        if (inst.ambient) this.ctx.loop.addAmbient(inst);
        this.instances.set(def.id, { def, inst, section: section.id });
      }
      this.root.add(g);
    }
    this.scene.add(this.root);
    this.root.updateMatrixWorld(true);
    return [...this.instances.values()].map((x) => x.inst);
  }

  /**
   * Loads the user's assets into the built room: shell textures and one model per section (section-<id>.glb, front +z
   * facing the seat, origin at its floor centre). A section with a model hides its placeholder consoles, and objects
   * that name one of its screens or keys (props.surface, from <id>-manifest.json) are fitted onto it.
   */
  async loadAssets(invalidateOuter) {
    const gen = this.generation;
    // every arrival takes the current light mode before it is drawn
    const invalidate = () => { this.applyLighting(); invalidateOuter(); };
    const shell = this.root.getObjectByName('shell');
    // the wall's textures at once; the floor, ceiling and trim sets only for stand-ins no model replaced
    const jobs = [
      shell.userData.applyTextures(invalidate, ['wall']),
      this.loadShellModels(gen, shell, invalidate).then((replaced) => {
        if (gen !== this.generation) return;
        const rest = ['floor', 'ceiling', 'trim'].filter((n) => !replaced.includes(n));
        bridge.log('info', `shell: models for ${replaced.join(', ') || 'nothing'}; tiled textures for wall${rest.map((n) => ', ' + n).join('')}`);
        return shell.userData.applyTextures(invalidate, rest);
      }),
    ];
    for (const [id, g] of this.sectionGroups) {
      jobs.push(Promise.all([loadModel(`section-${id}.glb`), loadText(`${id}-manifest.json`)]).then(([model, manifestText]) => {
        if (!model || gen !== this.generation) return;
        model.name = `model:${id}`;
        g.add(model);
        for (const { def, inst, section } of this.instances.values()) {
          if (section !== id) continue;
          // placeholder consoles would sit inside the model; a floating command title would cover the window
          if (def.type === 'console' || (id === 'command' && def.type === 'screen' && !(def.props && def.props.surface))) inst.object3d.visible = false;
        }
        this.fitSection(id, g, model, manifestText);
        model.traverse((o) => { if (o.isMesh) { o.castShadow = true; o.receiveShadow = true; } });
        // small monitors on a desk (*_HOUSING, and the screens' glass) cast no shadow: under the overhead key light
        // they threw hard grey blocks across the desktop. The user had them removed.
        const noCast = [];
        model.traverse((o) => { if (/_HOUSING$|^SCREEN_/.test(o.name)) o.traverse((m) => { if (m.isMesh) { m.castShadow = false; noCast.push(m.name); } }); });
        if (noCast.length) bridge.log('info', `${id}: no shadow from ${noCast.join(', ')}`);

        const all = collectGlowMaterials(model);
        // the thin outlines (material 'neon detail': around the monitors and the key row) breathe like the rest of
        // the room's neon; the travelling light stays on the desk's own strip
        const detail = all.filter((m) => /^neon detail/i.test(m.name || ''));
        const glow = all.filter((m) => !detail.includes(m));
        this.glow.push(...detail);
        // the command desk has its travelling light instead of the breathing, which would fight it
        const travelling = id === 'command' && glow.length > 0;
        if (!travelling) this.glow.push(...glow);
        model.updateMatrixWorld(true);
        // (no light of their own: a point light per station showed as a static hotspot; the user had it removed)
        // the command desk: a pulse of light runs up its leg and along the desk to the far end, then pauses
        if (travelling) {
          const tg = new TravellingGlow(model, glow);
          this.travel.push(tg);
          this.travelMats.push(...glow, ...tg.materials);   // clones keep userData.baseEmissive
          bridge.log('info', `travelling glow on desk: ${tg.describe}`);
        }
        invalidate();
      }));
    }
    jobs.push(this.loadProps(gen, invalidate));
    await Promise.all(jobs);
  }

  /**
   * The room's own architecture, modelled for this room by the user's AI: window-frame.glb, ceiling.glb and
   * floor.glb, each with its origin at the room centre on the floor (no placement). Each one that loads hides the
   * app's tiled stand-in (shell-frame, shell-ceiling, shell-floor); a missing one leaves the stand-in. Resolves to
   * the texture sets the models made unnecessary ('trim', 'ceiling', 'floor').
   */
  async loadShellModels(gen, shell, invalidate) {
    const parts = [
      // file, the stand-in it replaces, casts shadow, receives shadow, glow breathes with the room, texture set
      // (the frame also covers the wall around the opening: the app's wall pieces there go too, or they z-fight)
      ['window-frame.glb', ['shell-frame', 'shell-wall-window'], false, true, true, 'trim'],
      // the ceiling must cast none: the overhead key light is above it, so it would shadow the whole room. Its light
      // panel is room lighting, not an accent, so it does not breathe.
      ['ceiling.glb', 'shell-ceiling', false, false, false, 'ceiling'],
      ['floor.glb', 'shell-floor', false, true, true, 'floor'],
    ];
    const replaced = [];
    await Promise.all(parts.map(async ([file, standIn, cast, receive, breathe, texSet]) => {
      const model = await loadModel(file);
      if (!model || gen !== this.generation) return;
      replaced.push(texSet);
      model.name = `shell:${file}`;
      model.traverse((o) => { if (o.isMesh) { o.castShadow = cast; o.receiveShadow = receive; } });

      const glow = collectGlowMaterials(model);
      if (breathe) this.glow.push(...glow); else this.roomLights.push(...glow);
      const hide = [].concat(standIn);
      shell.traverse((o) => { if (hide.includes(o.name)) o.visible = false; });
      this.root.add(model);
      invalidate();
    }));
    return replaced;
  }

  /**
   * Room dressing from the user's props.json: each prop's file, position (model bottom at its y) and XYZ rotation in
   * degrees. Props are scenery only: no click areas. Their blue accents breathe with the rest of the room.
   */
  async loadProps(gen, invalidate) {
    const text = await loadText('props.json');
    if (!text || gen !== this.generation) return;
    let list;
    try { list = JSON.parse(text).props; if (!Array.isArray(list)) throw new Error('no "props" list'); }
    catch (e) { bridge.log('warn', `props.json not used: ${e.message}`); return; }
    const DEG = Math.PI / 180;
    await Promise.all(list.map(async (p) => {
      if (!p || typeof p.file !== 'string' || !/^prop-[\w-]+\.glb$/.test(p.file) || !Array.isArray(p.positionXYZ)) {
        bridge.log('warn', `props.json: skipped an entry without a prop-*.glb file and positionXYZ`); return;
      }
      const model = await loadModel(p.file);
      if (!model || gen !== this.generation) return;
      model.name = `prop:${p.file}`;
      const local = new THREE.Box3().setFromObject(model);   // before placing: the model's own extent
      model.position.set(...p.positionXYZ.map(Number));
      const r = p.rotation || {};
      model.rotation.set((+r.x || 0) * DEG, (+r.y || 0) * DEG, (+r.z || 0) * DEG, 'XYZ');
      // Wall-mounted props (off the floor, back near the wall) are pushed flat against the curved wall: a flat back
      // touches the wall where its outer corners meet it, so nothing floats in front of it or pokes through.
      const back = -local.min.z, halfWidth = Math.max(-local.min.x, local.max.x);
      const horiz = new THREE.Vector2(model.position.x, model.position.z), dist = horiz.length();
      const onWall = model.position.y > 0.05 && dist > 0.1 && dist + back > SHELL.radius - 0.4;
      if (onWall) {
        const backPlane = Math.sqrt(SHELL.radius ** 2 - halfWidth ** 2) - 0.004;
        horiz.multiplyScalar((backPlane - back) / dist);
        model.position.x = horiz.x; model.position.z = horiz.y;
      }
      // Wall props cast no shadow: the overhead key light grazes the wall, so their shadow there came out stretched,
      // blurred and shifted down from the prop (it looked detached). A prop a few cm deep under an overhead light
      // would only cast a hairline there anyway.
      model.traverse((o) => { if (o.isMesh) { o.castShadow = !onWall; o.receiveShadow = true; } });
      this.glow.push(...collectGlowMaterials(model));
      this.root.add(model);
      invalidate();
    }));
  }

  /**
   * Re-creates the section's objects that name a surface of its model, at that surface's size, and puts them there.
   * Without a manifest (or with an unknown surface name) objects stay where the config placed them.
   */
  fitSection(id, g, model, manifestText) {
    let surfaces = new Map();
    if (manifestText) {
      try { surfaces = readSurfaces(JSON.parse(manifestText), model, g); }
      catch (e) { bridge.log('warn', `${id}-manifest.json not used: ${e.message}`); }
    }
    const placed = [];
    const auto = autoRegions(id, this.instances, surfaces);
    for (const [objectId, entry] of [...this.instances]) {
      const { def, section } = entry;
      const name = def.props && def.props.surface;
      const nodeName = def.props && def.props.node;
      if (section === id && !name && typeof nodeName === 'string') {
        if (this.fitToNode(objectId, entry, g, model, nodeName)) placed.push(objectId);
        continue;
      }
      if (section !== id || !name) continue;
      const s = surfaces.get(name);
      let fit, position, quaternion;
      if (s && s.kind === 'screen') {
        const region = auto.get(objectId) || validRegion(def.props.region);
        const r = screenRegion(s, region);
        // below: the gap to the next row of the grid, in metres (0 on the last row): keys draw their row divider in it
        fit = { w: r.w, h: r.h, below: (region.below || 0) * s.h }; position = r.position; quaternion = r.quaternion;
      } else if (s && s.kind === 'controls' && s.keys[def.props.key]) {
        const box = s.keys[def.props.key];
        fit = { key: { w: box.max.x - box.min.x, d: box.max.z - box.min.z, h: box.max.y - box.min.y } };
        position = new THREE.Vector3((box.min.x + box.max.x) / 2, box.max.y, (box.min.z + box.max.z) / 2);
        quaternion = new THREE.Quaternion();
      } else {
        bridge.log('warn', `object '${objectId}': surface '${name}'${def.props.key != null ? ` key ${def.props.key}` : ''} not found on the ${id} model; left where the config puts it`);
        continue;
      }
      const fitted = { ...def, fit };
      let inst;
      try { inst = registry.create(fitted, this.ctx); }
      catch (e) { bridge.log('error', `object '${objectId}' failed to fit: ${e && e.message}`); continue; }
      this.replace(objectId, entry, fitted, inst, g);
      inst.object3d.position.copy(position);
      inst.object3d.quaternion.copy(quaternion);
      placed.push(objectId);
    }
    for (const s of surfaces.values()) if (s.kind === 'controls' && !s.keys.length) bridge.log('warn', `${id}: no keys found on ${s.node} (${s.describe.slice(0, 1500)})`);
    if (surfaces.size) bridge.log('info', `${id}: ${surfaces.size} surface(s)${[...surfaces.values()].filter((s) => s.kind === 'controls').map((s) => `, ${s.keys.length} keys${s.ms != null ? ` (found in ${s.ms.toFixed(0)} ms)` : ""}`).join('')}; fitted ${placed.length} object(s)`);
  }

  /**
   * Fits an object onto a named part of the section's model (a drawer front: props.node). def.fit.drawer gets the
   * part's width and height and its centre height, in section space; the object sits on the part's front face.
   */
  fitToNode(objectId, entry, g, model, nodeName) {
    let node = model.getObjectByName(THREE.PropertyBinding.sanitizeNodeName(nodeName));
    if (!node) model.traverse((o) => { if (!node && o.userData && o.userData.name === nodeName) node = o; });
    if (!node) { bridge.log('warn', `object '${objectId}': part '${nodeName}' not found on the model`); return false; }
    g.updateMatrixWorld(true);
    const toSection = new THREE.Matrix4().copy(g.matrixWorld).invert();
    const box = new THREE.Box3(), part = new THREE.Box3();
    node.traverse((o) => {
      if (!o.isMesh) return;
      if (!o.geometry.boundingBox) o.geometry.computeBoundingBox();
      part.copy(o.geometry.boundingBox).applyMatrix4(new THREE.Matrix4().multiplyMatrices(toSection, o.matrixWorld));
      box.union(part);
    });
    if (box.isEmpty()) { bridge.log('warn', `object '${objectId}': part '${nodeName}' has no mesh`); return false; }
    const size = box.getSize(new THREE.Vector3()), c = box.getCenter(new THREE.Vector3());
    const fitted = { ...entry.def, fit: { drawer: { w: size.x, h: size.y, y: c.y } } };
    let inst;
    try { inst = registry.create(fitted, this.ctx); }
    catch (e) { bridge.log('error', `object '${objectId}' failed to fit: ${e && e.message}`); return false; }
    this.replace(objectId, entry, fitted, inst, g);
    inst.object3d.position.set(c.x, c.y, box.max.z);   // the models' fronts face +Z
    inst.object3d.quaternion.identity();
    return true;
  }

  replace(objectId, old, def, inst, g) {
    const o = old.inst.object3d;
    if (o.parent) o.parent.remove(o);
    this.ctx.loop.removeAmbient(old.inst);
    this.pickables = this.pickables.filter((m) => m.userData.objectId !== objectId);
    try { old.inst.dispose && old.inst.dispose(); } catch (e) { /* keep going */ }
    inst.object3d.name = `object:${objectId}`;
    g.add(inst.object3d);
    for (const m of inst.pickables || []) { m.userData.objectId = objectId; this.pickables.push(m); }
    if (inst.ambient) this.ctx.loop.addAmbient(inst);
    this.instances.set(objectId, { def, inst, section: old.section });
    if (this.onReplace) this.onReplace(old.inst, inst);
  }

  /** Ambient: glowing parts breathe faintly (+-12 % over 4 s), except the desk, whose light travels instead. */
  ambient(dt, t) {
    this.breath = 1 + 0.12 * Math.sin(t * Math.PI / 2);
    this.applyLighting();
    for (const tg of this.travel) tg.ambient(dt, t);
  }

  /** Puts the light mode's factors (Lighting.js) on every emissive the room owns, with the current breathing. */
  applyLighting() {
    const k = this.breath, L = LIGHTING;
    for (const m of this.glow) m.emissiveIntensity = m.userData.baseEmissive * k * L.accents;
    for (const m of this.travelMats) m.emissiveIntensity = m.userData.baseEmissive * L.accents;
    for (const m of this.roomLights) m.emissiveIntensity = m.userData.baseEmissive * L.room;
    NEON_GLOW.value = k * L.strips;
  }

  get(id) { return this.instances.get(id); }

  /** Closes every open link list (a drawer's), except the given object's. */
  closePopups(except) {
    for (const { inst } of this.instances.values()) if (inst !== except && inst.closePopup) inst.closePopup();
  }

  clear() {
    for (const { inst } of this.instances.values()) {
      this.ctx.loop.removeAmbient(inst);
      try { inst.dispose && inst.dispose(); } catch (e) { /* keep going */ }
    }
    this.instances.clear();
    this.pickables = [];
    this.sectionGroups.clear();
    this.glow = [];
    this.travel = [];
    this.travelMats = [];   // the desk's glowing materials (and the travelling light's copies): accents, not breathing
    this.roomLights = [];   // emissive that lights the room (the ceiling's light panel): dimmed with the room
    this.breath = 1;        // the breathing factor of the last ambient frame
    if (this.root) { this.scene.remove(this.root); disposeTree(this.root); this.root = null; }
    disposeShared();
  }
}

function validRegion(r) {
  if (!Array.isArray(r) || r.length !== 4 || !r.every((v) => Number.isFinite(v) && v >= 0 && v <= 1) || r[2] <= r[0] || r[3] <= r[1]) return [0, 0, 1, 1];
  return r;
}

/**
 * Screens whose objects (shortcuts, and the desk's keys on its keypad screen) give no region of their own get a grid
 * (Phase 6, D50, D56): the settings window lists a screen's
 * shortcuts in order and leaves the layout to this. Columns are chosen so the cells are as large as possible for the
 * screen's shape; a part-filled last row is centred. Objects with an explicit props.region keep it.
 * Returns objectId -> [x0, y0, x1, y1] (fractions of the screen, top-left origin, as props.region).
 */
function autoRegions(sectionId, instances, surfaces) {
  const bySurface = new Map();
  for (const [objectId, { def, section }] of instances) {
    const name = def.props && def.props.surface;
    if (section !== sectionId || (def.type !== 'app' && def.type !== 'key') || !name || Array.isArray(def.props.region)) continue;
    const s = surfaces.get(name);
    if (!s || s.kind !== 'screen') continue;
    if (!bySurface.has(name)) bySurface.set(name, { s, ids: [] });
    bySurface.get(name).ids.push(objectId);
  }
  // desk keys go in their own order (props.key); apps keep the order they are listed in (the sort is stable)
  const order = (id) => { const k = instances.get(id).def.props.key; return Number.isInteger(k) ? k : 1e9; };
  for (const v of bySurface.values()) v.ids.sort((a, b) => order(a) - order(b));
  const out = new Map();
  for (const { s, ids } of bySurface.values()) {
    const full = screenRegion(s, [0, 0, 1, 1]);
    const aspect = full.w / Math.max(1e-6, full.h), n = ids.length;
    let best = { cols: 1, rows: n, cell: 0 };
    for (let cols = 1; cols <= n; cols++) {
      const rows = Math.ceil(n / cols);
      const cell = Math.min(aspect / cols, 1 / rows);   // cell side in screen heights
      if (cell > best.cell + 1e-9) best = { cols, rows, cell };
    }
    const { cols, rows } = best;
    // icon-only rows (the command desk) use the full height, as its hand-made layout did
    const iconOnly = ids.every((id) => { const d = instances.get(id).def; return !!(d.props && d.props.iconOnly); });
    const pad = rows > 1 ? 0.03 : iconOnly ? 0 : 0.04, gap = rows > 1 ? 0.02 : 0;
    const rowH = (1 - 2 * pad - gap * (rows - 1)) / rows;
    ids.forEach((objectId, i) => {
      const row = Math.floor(i / cols), inRow = Math.min(cols, n - row * cols), col = i - row * cols;
      const x0 = (cols - inRow) / (2 * cols) + col / cols;   // centre a part-filled row
      const y0 = pad + row * (rowH + gap);
      const region = [x0, y0, x0 + 1 / cols, y0 + rowH];
      region.below = row < rows - 1 ? gap : 0;   // the gap under this cell's row, as a fraction of the screen height
      out.set(objectId, region);
    });
  }
  return out;
}