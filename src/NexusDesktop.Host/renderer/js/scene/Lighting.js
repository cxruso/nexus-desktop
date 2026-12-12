// The room's light switch: three modes, faded between, remembered and shared by every monitor.
//
// Each mode is a set of factors on what lights the room:
//   room    - the fill and key lights and the ceiling's light panel
//   strips  - the wall's light strips (and the rest of the wall's emissive map)
//   env     - reflections and image-based light from the captured room (scene.environment, the window glass)
//   accents - the blue neon on furniture and props (they breathe on top of this)
// Screens, the sky and the window's view are never dimmed.
//
// The host keeps the mode (LightModeStore.cs): it arrives with the page's init, a switch here is sent to the host, and
// the host passes it on to the other monitor's page. (localStorage was tried first: the browser is shut down when
// the room unloads and lost what it had not written to disk yet.)

import * as bridge from '../bridge.js';

export const LIGHT_MODES = ['on', 'moody', 'off'];

const LEVELS = {
  on: { room: 1, strips: 1, env: 1, accents: 1 },
  // the user's "moody": about 40 % of the room light; the accents stay as they are and read stronger
  moody: { room: 0.4, strips: 0.4, env: 0.4, accents: 1 },
  // off: only the screens, the window and faint accents; a trace of reflection keeps shapes readable
  off: { room: 0, strips: 0, env: 0.05, accents: 0.15 },
};

const FADE_MS = 600;

/** The factors in force right now (they move during a fade). Read by everything that applies light. */
export const LIGHTING = { ...LEVELS.on };

let mode = 'on';

let from = null, to = null, fadeStart = 0;
const listeners = new Set();

export const lightMode = () => mode;
export const levelsOf = (m) => ({ ...LEVELS[m] });

/** Called with no arguments whenever the factors change (each fade frame included). */
export function onLightingChange(fn) { listeners.add(fn); return () => listeners.delete(fn); }

/** Sets a mode; fades unless told not to; tells the host unless it came from there. False for an unknown mode. */
export function setLightMode(m, { fade = true, store = true } = {}) {
  if (!LEVELS[m]) return false;
  mode = m;
  if (store) bridge.setLightMode(m);
  from = { ...LIGHTING }; to = { ...LEVELS[m] }; fadeStart = performance.now();
  if (!fade) { Object.assign(LIGHTING, to); from = to = null; }
  for (const fn of listeners) fn();
  return true;
}

/** on -> moody -> off -> on */
export function cycleLightMode() {
  setLightMode(LIGHT_MODES[(LIGHT_MODES.indexOf(mode) + 1) % LIGHT_MODES.length]);
  return mode;
}

/** Advances a running fade; returns true while there is more to do (for the render loop's animate). */
export function stepLightingFade() {
  if (!to) return false;
  const k = Math.min(1, (performance.now() - fadeStart) / FADE_MS);
  const e = k * k * (3 - 2 * k);
  for (const f of Object.keys(to)) LIGHTING[f] = from[f] + (to[f] - from[f]) * e;
  if (k >= 1) from = to = null;
  for (const fn of listeners) fn();
  return to !== null;
}

// the other monitor switched (passed on by the host)
bridge.on('lightMode', (msg) => { if (LEVELS[msg.mode] && msg.mode !== mode) setLightMode(msg.mode, { store: false }); });
