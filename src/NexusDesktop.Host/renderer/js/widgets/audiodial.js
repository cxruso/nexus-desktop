import { register } from '../scene/ObjectRegistry.js';
import { CanvasPanel, theme } from '../scene/kit.js';
import * as bridge from '../bridge.js';
import * as THREE from '../three.js';

/**
 * The audio dial (the user's design, D74): a round screen on the desk, left of the keypad.
 *   - The ring is the Windows volume of the default playback device (channel audio.volume, 0..100), red at the low
 *     end through yellow to green at the high end (the user's choice); its gap faces the seat. The percentage sits
 *     under the icon. Muted (audio.muted): the ring dims and the number says so.
 *   - The icon in the middle is where SteelSeries Sonar sends the sound (audio.output: "headset" or "speakers"; no
 *     text, the user's choice). A click on it runs props.toggle (an audio action: swap headset and speakers).
 *   - Set the volume by scrolling over the dial (2 % a notch), clicking the ring, or dragging along it.
 * Fitted onto the desk's round screen (props.surface, def.fit) the model gives the glass and the neon outline; until
 * the desk has that screen, the dial lies on the desk where the config puts it and draws its own glass and outline.
 */
const START = Math.PI * 0.75, SWEEP = Math.PI * 1.5;   // the ring: from lower left, clockwise round to lower right
const STEP = 2;                                        // % per wheel notch
const NEON = '#1E9BFF';

// the two icons, centred on (x, y), s = half the icon's height; line art like the keypad's symbols
function drawHeadset(c, x, y, s, colour) {
  c.strokeStyle = colour; c.fillStyle = colour; c.lineWidth = s * 0.16; c.lineCap = 'round';
  c.beginPath(); c.arc(x, y + s * 0.15, s * 0.82, Math.PI * 1.08, Math.PI * 1.92); c.stroke();   // the band
  for (const side of [-1, 1]) {   // the ear cups
    c.beginPath(); c.roundRect(x + side * s * 0.82 - s * 0.24, y + s * 0.05, s * 0.48, s * 0.9, s * 0.18); c.fill();
  }
}
function drawSpeaker(c, x, y, s, colour) {   // a studio monitor: a cabinet with a tweeter over a woofer
  c.strokeStyle = colour; c.fillStyle = colour; c.lineWidth = s * 0.14;
  c.beginPath(); c.roundRect(x - s * 0.62, y - s, s * 1.24, s * 2, s * 0.16); c.stroke();
  c.beginPath(); c.arc(x, y - s * 0.5, s * 0.17, 0, Math.PI * 2); c.fill();
  c.beginPath(); c.arc(x, y + s * 0.28, s * 0.4, 0, Math.PI * 2); c.stroke();
  c.beginPath(); c.arc(x, y + s * 0.28, s * 0.1, 0, Math.PI * 2); c.fill();
}

register('audiodial', (def, ctx) => {
  const props = def.props || {};
  // the gap faces the desk's front edge. From the seat (to the dial's right) perspective makes the ring look a little
  // turned; a ring turned 23° toward the seat was tried and the user preferred this (D76).
  const start = START;
  const fitted = !!(def.fit && def.fit.w > 0 && def.fit.h > 0);
  const size = fitted ? Math.min(def.fit.w, def.fit.h) : 0.24;
  const toggleId = typeof props.toggle === 'string' && ctx.action && ctx.action(props.toggle) ? props.toggle : null;
  const v = new Map();
  let hovered = null;                     // 'centre', 'ring' or null
  let flashUntil = 0;
  let assumed = null, assumedUntil = 0;   // after a swap: the output it should lead to, until Sonar confirms (3 s at most)
  const output = () => (assumed != null && performance.now() < assumedUntil ? assumed : v.get('audio.output'));
  // the value shown while the user sets it, held until Windows' level catches up (1.5 s after the last change)
  let dragging = false, held = null, heldUntil = 0;
  const volume = () => (held != null && (dragging || performance.now() < heldUntil) ? held : v.get('audio.volume'));
  let sentAt = 0, sentValue = null, sendTimer = null;
  const sendVolume = () => {
    const now = performance.now(), value = Math.round(held);
    if (value === sentValue) return;
    if (now - sentAt >= 40) { sentAt = now; sentValue = value; bridge.setAudioVolume(value); return; }
    if (!sendTimer) sendTimer = setTimeout(() => { sendTimer = null; sendVolume(); }, 40 - (now - sentAt));
  };
  const later = (ms) => setTimeout(() => { panel.redraw(); ctx.invalidate(); }, ms);
  const setVolume = (value) => {
    held = Math.max(0, Math.min(100, value));
    heldUntil = performance.now() + 1500;
    sendVolume();
    panel.redraw(); ctx.invalidate();
  };

  const panel = new CanvasPanel(size, size, (c, w, h) => {
    const cx = w / 2, cy = h / 2, R = Math.min(w, h) / 2;
    if (!fitted) {   // the stand-in: the keypad's dark glass and its thin neon outline
      c.beginPath(); c.arc(cx, cy, R * 0.985, 0, Math.PI * 2); c.fillStyle = '#060b12'; c.fill();
      c.lineWidth = Math.max(1.5, R * 0.012); c.strokeStyle = NEON; c.stroke();
    }
    const vol = volume(), muted = v.get('audio.muted') === 1;
    const rr = R * 0.8, lw = R * 0.1;
    c.lineCap = 'round';
    c.lineWidth = lw; c.strokeStyle = 'rgba(30,155,255,0.16)';
    c.beginPath(); c.arc(cx, cy, rr, start, start + SWEEP); c.stroke();
    if (vol != null && vol > 0) {
      // the gradient wraps (green back to red) in the middle of the gap at the bottom, not at the ring's start:
      // the round cap reaches a little behind the start and would pick up a sliver of green there
      const gap = Math.PI * 2 - SWEEP, off = gap / 2 / (Math.PI * 2), span = SWEEP / (Math.PI * 2);
      const g = c.createConicGradient(start - gap / 2, cx, cy);
      g.addColorStop(0, '#ff3b4a'); g.addColorStop(off, '#ff3b4a'); g.addColorStop(off + span / 2, '#ffd23f');
      g.addColorStop(off + span, '#3ddc84'); g.addColorStop(1, '#3ddc84');
      c.globalAlpha = muted ? 0.3 : 1;
      c.strokeStyle = g;
      c.beginPath(); c.arc(cx, cy, rr, start, start + SWEEP * vol / 100); c.stroke();
      c.globalAlpha = 1;
    }
    const out = output(), lit = hovered === 'centre' || hovered === 'ring' || dragging;
    const colour = performance.now() < flashUntil ? NEON : out == null ? theme.textDim : hovered === 'centre' ? '#ffffff' : theme.text;
    (out === 'headset' ? drawHeadset : drawSpeaker)(c, cx, cy - R * 0.12, R * 0.26, colour);
    c.font = `400 ${Math.round(R * 0.17)}px ${theme.font}`; c.textAlign = 'center'; c.textBaseline = 'middle';
    c.fillStyle = lit ? theme.text : theme.textDim;
    c.fillText(vol == null ? '–' : muted ? 'muted' : `${Math.round(vol)}%`, cx, cy + R * 0.38);
  }, { pxPerM: 1600 });

  let object3d = panel.mesh;
  if (!fitted) {   // lying on the desk, its top toward the far edge (as the model's flat screens are)
    object3d = new THREE.Group();
    panel.mesh.rotation.x = -Math.PI / 2;
    object3d.add(panel.mesh);
  }

  // a hit's place on the canvas, and what it is on
  const canvasXY = (hit) => [hit.uv.x * panel.canvas.width, (1 - hit.uv.y) * panel.canvas.height];
  const partAtXY = (x, y) => {
    const w = panel.canvas.width, R = w / 2, d = Math.hypot(x - w / 2, y - panel.canvas.height / 2);
    if (d <= R * 0.55) return 'centre';
    if (d <= R * 0.98 && v.get('audio.volume') != null) return 'ring';
    return null;
  };
  const partAt = (hit) => (hit && hit.object === panel.mesh && hit.uv ? partAtXY(...canvasXY(hit)) : null);
  // a point on the canvas -> a volume along the ring; in the gap, the nearer end (while dragging: the side it came from)
  const valueAt = (x, y, previous) => {
    const w = panel.canvas.width, h = panel.canvas.height;
    let a = Math.atan2(y - h / 2, x - w / 2) - start;
    a = ((a % (Math.PI * 2)) + Math.PI * 2) % (Math.PI * 2);
    if (a <= SWEEP) return (a / SWEEP) * 100;
    if (previous != null) return previous > 50 ? 100 : 0;
    return a > SWEEP + (Math.PI * 2 - SWEEP) / 2 ? 0 : 100;
  };
  // a drag's pointer ray onto the dial's plane, as canvas coordinates (also beyond the dial's edge)
  const plane = new THREE.Plane(), normal = new THREE.Vector3(), origin = new THREE.Vector3(), point = new THREE.Vector3();
  const canvasXYOnPlane = (ray) => {
    const m = panel.mesh;
    m.updateWorldMatrix(true, false);
    normal.set(0, 0, 1).transformDirection(m.matrixWorld);
    plane.setFromNormalAndCoplanarPoint(normal, origin.setFromMatrixPosition(m.matrixWorld));
    if (!ray.intersectPlane(plane, point)) return null;
    m.worldToLocal(point);
    return [(point.x / size + 0.5) * panel.canvas.width, (0.5 - point.y / size) * panel.canvas.height];
  };
  const setHovered = (p) => { if (p !== hovered) { hovered = p; panel.redraw(); ctx.invalidate(); } };

  return {
    object3d,
    pickables: [panel.mesh],
    channels: ['audio.volume', 'audio.muted', 'audio.output'],
    onHover: (on) => { if (!on) setHovered(null); },
    onHoverAt: (hit) => setHovered(partAt(hit)),
    /** Scrolling over the dial sets the volume, 2 % a notch (InputRouter.wheel); elsewhere on the panel it zooms. */
    onWheel: (delta) => {
      if (!hovered || volume() == null) return false;
      const notches = Math.abs(delta) >= 60 ? Math.round(delta / 120) || Math.sign(delta) : Math.sign(delta);
      setVolume(Math.round(volume() / STEP) * STEP + notches * STEP);
      later(1520);
      return true;
    },
    /** A drag that starts on the ring sets the volume as it moves round. */
    dragStartAt: (hit) => {
      if (partAt(hit) !== 'ring') return null;
      dragging = true;
      setVolume(valueAt(...canvasXY(hit), null));
      return {
        dragMove: (ray) => { const xy = canvasXYOnPlane(ray); if (xy) setVolume(valueAt(...xy, held)); },
        dragEnd: () => { dragging = false; heldUntil = performance.now() + 1500; sendVolume(); panel.redraw(); ctx.invalidate(); later(1520); },
      };
    },
    /** A click on the ring sets the volume there; on the centre, swaps the output (returns the action to run). */
    onActivateAt: (hit) => {
      const p = partAt(hit);
      if (p === 'ring') { setVolume(valueAt(...canvasXY(hit), null)); later(1520); return null; }
      if (p !== 'centre' || !toggleId) return null;
      flashUntil = performance.now() + 250;
      const out = output();
      assumed = out === 'speakers' ? 'headset' : 'speakers';
      assumedUntil = performance.now() + 3000;
      panel.redraw(); ctx.invalidate();
      later(260); later(3020);
      return toggleId;
    },
    onActionResult: (r) => {
      if (r.ok) return;
      assumed = null; panel.redraw(); ctx.invalidate();
      bridge.log('warn', `audio dial: ${r.message}`);
    },
    setData(channel, value) {
      if (channel === 'audio.output' && value != null && value === assumed) assumed = null;   // Sonar confirmed the swap
      if (channel === 'audio.volume' && !dragging && held != null && value != null && Math.round(value) === Math.round(held)) held = null;
      if (v.get(channel) === value) return;
      v.set(channel, value);
      panel.redraw();
      ctx.invalidate();
    },
    dispose: () => { clearTimeout(sendTimer); panel.dispose(); },
  };
});
