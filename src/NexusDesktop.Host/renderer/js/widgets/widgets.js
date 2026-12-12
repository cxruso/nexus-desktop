import { register } from '../scene/ObjectRegistry.js';
import { CanvasPanel, fitText, roundRect, theme, panelSize } from '../scene/kit.js';
import * as bridge from '../bridge.js';
import * as THREE from '../three.js';

// Widget object types. A widget lists its telemetry channels; the WidgetManager subscribes and calls setData().
// Widgets redraw only when a value actually changes.

function formatValue(v, props) {
  if (v === null || v === undefined) return '—';
  if (props.format === 'rate') {
    const units = ['B/s', 'KB/s', 'MB/s', 'GB/s'];
    let i = 0; while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
    return `${v.toFixed(v >= 100 || i === 0 ? 0 : 1)} ${units[i]}`;
  }
  const digits = Math.abs(v) >= 100 ? 0 : 1;
  return `${v.toFixed(digits)}${props.unit ? (props.unit === '%' ? '%' : ' ' + props.unit) : ''}`;
}

register('metric', (def, ctx) => {
  const props = def.props || {};
  const channels = def.channels || [];
  const values = new Map(channels.map((c) => [c, undefined]));
  const [pw, ph, pxPerM] = panelSize(def, 1.0, 0.8);
  const panel = new CanvasPanel(pw, ph, (c, w, h) => {
    roundRect(c, 4, 4, w - 8, h - 8, 14, 'rgba(6,18,26,0.78)', '#2a6a88', 3);
    fitText(c, (def.label || def.id).toUpperCase(), w / 2, h * 0.18, w - 30, Math.round(h * 0.11), theme.textDim, 500);
    if (props.format === 'rate') {
      fitText(c, '↓ ' + formatValue(values.get(channels[0]), props), w / 2, h * 0.48, w - 30, Math.round(h * 0.15), theme.text);
      fitText(c, '↑ ' + formatValue(values.get(channels[1]), props), w / 2, h * 0.72, w - 30, Math.round(h * 0.15), theme.text);
      return;
    }
    const v = values.get(channels[0]);
    const max = props.maxChannel ? values.get(props.maxChannel) : props.max;
    fitText(c, formatValue(v, props), w / 2, h * 0.52, w - 30, Math.round(h * 0.24), v == null ? theme.textDim : theme.text);
    if (v != null && max) {
      const frac = Math.max(0, Math.min(1, v / max));
      roundRect(c, 30, h * 0.78, w - 60, h * 0.07, 6, 'rgba(79,209,255,0.15)');
      roundRect(c, 30, h * 0.78, (w - 60) * frac, h * 0.07, 6, frac > 0.9 ? theme.warn : '#4fd1ff');
    }
    if (v === null) fitText(c, 'not available', w / 2, h * 0.82, w - 30, Math.round(h * 0.08), theme.textDim, 400);
  }, { pxPerM });
  return {
    object3d: panel.mesh,
    channels,
    setData(channel, value) {
      if (values.get(channel) === value) return;
      values.set(channel, value);
      panel.redraw();
      ctx.invalidate();
    },
    dispose: () => panel.dispose(),
  };
});

/**
 * A compact live readout of several values, one row each: name, value and a bar. props.items lists the rows:
 * { label, channel, unit, max } (max: the bar's full scale; maxChannel: a channel holding it instead).
 */
register('stats', (def, ctx) => {
  const props = def.props || {};
  const items = (Array.isArray(props.items) ? props.items : []).filter((i) => i && typeof i.channel === 'string');
  const channels = [...new Set(items.flatMap((i) => i.maxChannel ? [i.channel, i.maxChannel] : [i.channel]))];
  const values = new Map();
  const [pw, ph, pxPerM] = panelSize(def, 0.8, 0.6);
  const panel = new CanvasPanel(pw, ph, (c, w, h) => {
    const pad = w * 0.07, top = props.title ? h * 0.2 : h * 0.06;
    if (props.title) fitText(c, String(props.title).toUpperCase(), w / 2, h * 0.1, w - 2 * pad, Math.round(h * 0.07), theme.textDim, 500);
    const rowH = (h - top - h * 0.04) / Math.max(1, items.length);
    items.forEach((it, i) => {
      const y = top + i * rowH, v = values.get(it.channel);
      const max = it.maxChannel ? values.get(it.maxChannel) : it.max;
      const size = Math.round(Math.min(rowH * 0.34, w * 0.08));
      c.font = `500 ${size}px ${theme.font}`; c.textBaseline = 'middle';
      c.fillStyle = theme.textDim; c.textAlign = 'left'; c.fillText(String(it.label || it.channel).toUpperCase(), pad, y + rowH * 0.36);
      c.fillStyle = v == null ? theme.textDim : theme.text; c.textAlign = 'right';
      c.font = `600 ${Math.round(size * 1.15)}px ${theme.font}`;
      c.fillText(format(v, it), w - pad, y + rowH * 0.36);
      roundRect(c, pad, y + rowH * 0.66, w - 2 * pad, rowH * 0.12, rowH * 0.06, 'rgba(79,209,255,0.15)');
      if (v != null && max) {
        const frac = Math.max(0, Math.min(1, v / max));
        roundRect(c, pad, y + rowH * 0.66, (w - 2 * pad) * frac, rowH * 0.12, rowH * 0.06, frac > 0.9 ? theme.warn : '#4fd1ff');
      }
    });
  }, { pxPerM });
  function format(v, it) {
    if (v === null) return 'n/a';
    if (v === undefined) return '—';
    return formatValue(v, { unit: it.unit });
  }
  return {
    object3d: panel.mesh,
    channels,
    setData(channel, value) {
      if (values.get(channel) === value) return;
      values.set(channel, value);
      panel.redraw();
      ctx.invalidate();
    },
    dispose: () => panel.dispose(),
  };
});

// The clock needs no host data. It redraws once per minute (or per second if props.seconds), not every frame.
// The user's format: time HH.MM (24 h), then the weekday and the date as DD.MM. Fits onto a model's screen (def.fit).
const two = (n) => String(n).padStart(2, '0');
register('clock', (def, ctx) => {
  const showSeconds = !!(def.props && def.props.seconds);
  const [pw, ph, pxPerM] = panelSize(def, 1.2, 0.45);
  const panel = new CanvasPanel(pw, ph, (c, w, h) => {
    const now = new Date();
    const time = `${two(now.getHours())}.${two(now.getMinutes())}` + (showSeconds ? `.${two(now.getSeconds())}` : '');
    const day = now.toLocaleDateString([], { weekday: 'long' });
    fitText(c, time, w / 2, h * 0.4, w * 0.92, Math.round(h * 0.52), theme.text, 300);
    fitText(c, `${day.charAt(0).toUpperCase()}${day.slice(1)}  ${two(now.getDate())}.${two(now.getMonth() + 1)}`,
      w / 2, h * 0.82, w * 0.92, Math.round(h * 0.18), theme.textDim, 400);
  }, { pxPerM });
  let timer = 0;
  const schedule = () => {
    const now = new Date();
    const ms = showSeconds ? 1000 - now.getMilliseconds() : (60 - now.getSeconds()) * 1000 - now.getMilliseconds();
    timer = setTimeout(() => { panel.redraw(); ctx.invalidate(); schedule(); }, ms + 20);
  };
  schedule();
  return { object3d: panel.mesh, dispose: () => { clearTimeout(timer); panel.dispose(); } };
});

/**
 * What Spotify is playing (the user's choice: song name, a small timeline and the time; no cover).
 * Channels from the host's media source: media.title, media.artist (text), media.playing (1/0, null: no Spotify),
 * media.position, media.duration (s). Redraws only when a value changes, i.e. about once a second while playing.
 * Made for the desk's small media monitor (def.fit); floats where the config puts it until that screen exists.
 * Buttons (the user's request, D64): props.playPause and props.next name media actions; each gets a round button
 * over the timeline (play/pause right, next left), drawn only while Spotify has a session. The play/pause icon
 * shows what a click does.
 * Volume (the user's request, D65): props.volume true adds a slider with its percentage between the two times, as
 * one element centred between them. It sets Spotify's Volume Mixer level (channel media.volume, 0..100; null: no
 * audio session yet, then the slider shows a dash and does nothing). Click to set, or drag.
 */
const CH = ['media.title', 'media.artist', 'media.playing', 'media.position', 'media.duration', 'media.volume'];
const clockTime = (s) => (s == null ? '-:--' : `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, '0')}`);
// fitText shrinks without limit, so a long song title became unreadably small: shrink to 70 % at most, then cut
// what still does not fit with an ellipsis
const clipToWidth = (c, text, maxW, sizePx, weight) => {
  c.font = `${weight} ${Math.round(sizePx * 0.7)}px ${theme.font}`;
  if (c.measureText(text).width <= maxW) return text;
  let t = text;
  while (t.length > 1 && c.measureText(`${t}…`).width > maxW) t = t.slice(0, -1);
  return `${t.trimEnd()}…`;
};
// the media buttons' icons, centred on (x, y), s = half the icon's height
function drawMediaIcon(c, kind, x, y, s, colour) {
  c.fillStyle = colour;
  c.beginPath();
  if (kind === 'pause') {
    c.rect(x - s * 0.8, y - s, s * 0.55, s * 2);
    c.rect(x + s * 0.25, y - s, s * 0.55, s * 2);
  } else if (kind === 'play') {
    c.moveTo(x - s * 0.6, y - s); c.lineTo(x + s, y); c.lineTo(x - s * 0.6, y + s); c.closePath();
  } else {   // next: a triangle against a bar
    c.moveTo(x - s * 0.9, y - s); c.lineTo(x + s * 0.45, y); c.lineTo(x - s * 0.9, y + s); c.closePath();
    c.rect(x + s * 0.45, y - s, s * 0.45, s * 2);
  }
  c.fill();
}

register('nowplaying', (def, ctx) => {
  const v = new Map();
  const props = def.props || {};
  const fitted = !!def.fit;
  const [pw, ph, pxPerM] = fitted ? panelSize(def, 0.36, 0.205) : [0.36, 0.205, 900];
  // the buttons, left to right: those whose action exists in the config
  const buttons = [['playPause', props.playPause], ['next', props.next]]
    .filter(([, id]) => typeof id === 'string' && ctx.action && ctx.action(id))
    .map(([kind, id]) => ({ kind, id, x: 0, y: 0, r: 0 }));
  let hovered = null, pressed = null, pressedUntil = 0;
  // after a play/pause click: the state it should lead to, shown until Spotify's own state arrives (at most 2.5 s;
  // the host sends only changes, so a click Spotify ignored must not leave the icon wrong)
  let assumed = null, assumedUntil = 0;
  const isPlaying = () => (assumed != null && performance.now() < assumedUntil ? assumed : v.get('media.playing'));
  // the user's layout: play/pause above the total time, next above the elapsed time, over the timeline, each icon's
  // outer edge lined up with its time's; bare icons (the user: no outlines). Fractions of the panel's height.
  const ICON_S = 0.055, BUTTON_Y = 0.53, HIT_R = 0.085;
  // the timeline (the user): centred between the icons' bottom and the times' digits (digits ~0.72 of the 0.1 h
  // font), which also puts it a little lower than before (0.695 h instead of 0.6675 h)
  const TRACK_MID = buttons.length ? ((BUTTON_Y + ICON_S) + (0.84 - 0.036)) / 2 : 0.6675;
  const layoutButtons = (w, h, pad) => {
    const s = h * ICON_S;
    for (const b of buttons) { b.s = s; b.r = h * HIT_R; b.y = h * BUTTON_Y; b.x = b.kind === 'next' ? pad + 0.9 * s : w - pad - s; }
  };

  // the volume slider: where its bar is (canvas px, set while drawing), and the value shown while the user sets it
  // (held until Spotify's level catches up, at most 1.5 s after the last change)
  const hasVolume = props.volume === true;
  const slider = { x0: 0, x1: 0, y: 0, h: 0 };
  let dragging = false, held = null, heldUntil = 0;
  const volume = () => (held != null && (dragging || performance.now() < heldUntil) ? held : v.get('media.volume'));
  // to the host at most every 40 ms while dragging, always the last value
  let sentAt = 0, sentValue = null, sendTimer = null;
  const sendVolume = () => {
    const now = performance.now(), value = Math.round(held);
    if (value === sentValue) return;
    if (now - sentAt >= 40) { sentAt = now; sentValue = value; bridge.setMediaVolume(value); return; }
    if (!sendTimer) sendTimer = setTimeout(() => { sendTimer = null; sendVolume(); }, 40 - (now - sentAt));
  };
  const setVolumeAt = (x) => setVolume(((x - slider.x0) / (slider.x1 - slider.x0)) * 100);
  const setVolume = (value) => {
    held = Math.max(0, Math.min(100, value));
    heldUntil = performance.now() + 1500;
    sendVolume();
    panel.redraw(); ctx.invalidate();
  };
  // the timeline (D75): like Spotify's own, a click plays from there; a drag shows where it will play from and seeks
  // when let go. Where its track is (canvas px, set while drawing); the position shown while the user sets it, held
  // until Spotify's position catches up (at most 2.5 s after the seek)
  const track = { x0: 0, x1: 0, y: 0, h: 0 };
  let seeking = false, seekHeld = null, seekHeldUntil = 0;
  const position = () => (seekHeld != null && (seeking || performance.now() < seekHeldUntil) ? seekHeld : v.get('media.position'));
  const seekAt = (x) => {
    const dur = v.get('media.duration');
    if (!dur) return;
    seekHeld = Math.max(0, Math.min(dur, ((x - track.x0) / (track.x1 - track.x0)) * dur));
    panel.redraw(); ctx.invalidate();
  };
  const sendSeek = () => {
    if (seekHeld == null) return;
    seekHeldUntil = performance.now() + 2500;
    bridge.seekMedia(seekHeld);
    setTimeout(() => { panel.redraw(); ctx.invalidate(); }, 2520);   // then Spotify's own position shows
  };
  // a drag's pointer ray onto the panel's plane: canvas x, also beyond the panel's edges (then clamped by the value)
  const plane = new THREE.Plane(), normal = new THREE.Vector3(), origin = new THREE.Vector3(), point = new THREE.Vector3();
  const canvasXOnPlane = (ray) => {
    const m = panel.mesh;
    m.updateWorldMatrix(true, false);
    normal.set(0, 0, 1).transformDirection(m.matrixWorld);
    plane.setFromNormalAndCoplanarPoint(normal, origin.setFromMatrixPosition(m.matrixWorld));
    if (!ray.intersectPlane(plane, point)) return null;
    m.worldToLocal(point);
    return (point.x / m.geometry.parameters.width + 0.5) * panel.canvas.width;
  };
  // the slider and its percentage: one element, centred between the two times' inner edges. The percentage's room
  // is two digits wide, so 10..99 % sit exactly centred (the digits are equally wide) and the bar never moves while
  // dragging; 100 % reaches one digit further right.
  const drawVolume = (c, w, h, ly, innerL, innerR, th) => {
    const size = Math.round(h * 0.085);
    c.font = `400 ${size}px ${theme.font}`;
    // the gap is measured from the knob's edge at 100 %, not the bar's end, so the knob never touches the number
    const slot = c.measureText('00%').width, gap = w * 0.03 + h * 0.04, margin = w * 0.04;
    const barW = Math.max(w * 0.08, Math.min(w * 0.28, innerR - innerL - 2 * margin - gap - slot));
    const x0 = (innerL + innerR) / 2 - (barW + gap + slot) / 2;
    Object.assign(slider, { x0, x1: x0 + barW, y: ly, h: h * 0.08 });
    const vol = volume(), lit = dragging || hovered === 'volume';
    roundRect(c, x0, ly - th / 2, barW, th, th / 2, 'rgba(79,209,255,0.18)');
    if (vol != null) {
      const kx = x0 + barW * vol / 100;
      if (vol > 0) roundRect(c, x0, ly - th / 2, Math.max(th, kx - x0), th, th / 2, '#4fd1ff');
      c.beginPath(); c.arc(kx, ly, h * (lit ? 0.04 : 0.032), 0, Math.PI * 2);
      c.fillStyle = lit ? theme.text : '#4fd1ff'; c.fill();
    }
    c.textAlign = 'left'; c.fillStyle = theme.textDim;
    c.fillText(vol == null ? '–' : `${Math.round(vol)}%`, x0 + barW + gap, ly);
    c.textAlign = 'center';
  };
  const panel = new CanvasPanel(pw, ph, (c, w, h) => {
    if (!fitted) roundRect(c, 3, 3, w - 6, h - 6, Math.round(h * 0.06), 'rgba(6,18,26,0.85)', '#2a6a88', 2);
    const pad = w * 0.08, playing = isPlaying();
    if (playing == null) {   // Spotify is not running, or has nothing loaded
      fitText(c, 'Spotify', w / 2, h * 0.42, w - 2 * pad, Math.round(h * 0.17), theme.textDim, 500);
      fitText(c, 'not playing', w / 2, h * 0.64, w - 2 * pad, Math.round(h * 0.1), theme.textDim, 400);
      return;
    }
    const title = v.get('media.title') || 'Unknown track', artist = v.get('media.artist') || '';
    const pos = position(), dur = v.get('media.duration');
    const tw0 = w - 2 * pad, ts = Math.round(h * 0.17), as = Math.round(h * 0.1);
    fitText(c, clipToWidth(c, title, tw0, ts, 500), w / 2, h * 0.27, tw0, ts, playing ? theme.text : theme.textDim, 500);
    // the artist shares its row with the buttons: kept between them
    const aw = buttons.length ? w - 2 * (pad + 2 * h * ICON_S + w * 0.04) : tw0;
    if (artist) fitText(c, clipToWidth(c, artist, aw, as, 400), w / 2, h * 0.47, aw, as, theme.textDim, 400);
    // the timeline: a thin track with the played part in the accent colour
    const th = Math.max(3, h * 0.035), ty = h * TRACK_MID - th / 2, tw = w - 2 * pad;
    roundRect(c, pad, ty, tw, th, th / 2, 'rgba(79,209,255,0.18)');
    const frac = pos != null && dur ? Math.max(0, Math.min(1, pos / dur)) : 0;
    const seekLit = seeking || hovered === 'timeline';
    if (frac > 0) roundRect(c, pad, ty, Math.max(th, tw * frac), th, th / 2, playing || seekLit ? '#4fd1ff' : 'rgba(79,209,255,0.5)');
    Object.assign(track, { x0: pad, x1: pad + tw, y: ty + th / 2, h: h * 0.05 });
    if (seekLit && dur) {   // the knob shows only while the timeline is pointed at or dragged, as in Spotify's own
      c.beginPath(); c.arc(pad + tw * frac, ty + th / 2, h * (seeking ? 0.04 : 0.034), 0, Math.PI * 2);
      c.fillStyle = theme.text; c.fill();
    }
    const tsize = Math.round(h * 0.1), ly = h * 0.84;
    c.font = `400 ${tsize}px "Segoe UI", sans-serif`; c.textBaseline = 'middle';
    c.fillStyle = theme.textDim;
    // with buttons, the play/pause icon says whether it is paused; without them, the word does
    const leftText = clockTime(pos) + (playing || buttons.length ? '' : '  paused'), rightText = clockTime(dur);
    c.textAlign = 'left'; c.fillText(leftText, pad, ly);
    c.textAlign = 'right'; c.fillText(rightText, w - pad, ly);
    c.textAlign = 'center';
    if (hasVolume) drawVolume(c, w, h, ly, pad + c.measureText(leftText).width, w - pad - c.measureText(rightText).width, th);
    layoutButtons(w, h, pad);
    const flash = pressed && performance.now() < pressedUntil ? pressed : null;
    for (const b of buttons) {
      // just the icon: brighter on hover, the accent colour for a moment when clicked
      const icon = b.kind === 'next' ? 'next' : playing ? 'pause' : 'play';
      drawMediaIcon(c, icon, b.x, b.y, b.s, b === flash ? '#4fd1ff' : b === hovered ? theme.text : theme.textDim);
    }
  }, { pxPerM });

  // what a hit on the panel is on: a button (a round area somewhat larger than the bare icon, so it is easy to hit
  // from the seat; it stays clear of the timeline), 'volume' (the slider's bar, a little beyond its ends), or null
  const canvasXY = (hit) => [hit.uv.x * panel.canvas.width, (1 - hit.uv.y) * panel.canvas.height];
  const partAt = (hit) => {
    if (!hit || hit.object !== panel.mesh || !hit.uv || v.get('media.playing') == null) return null;
    const [x, y] = canvasXY(hit);
    const b = buttons.find((bb) => Math.hypot(x - bb.x, y - bb.y) <= bb.r * 1.25);
    if (b) return b;
    const slack = slider.h * 0.6;
    if (hasVolume && v.get('media.volume') != null && x >= slider.x0 - slack && x <= slider.x1 + slack && Math.abs(y - slider.y) <= slider.h) return 'volume';
    // the timeline: its track and a band around it (it is thin), between the buttons and the times
    if (v.get('media.duration') && x >= track.x0 - track.h && x <= track.x1 + track.h && Math.abs(y - track.y) <= track.h) return 'timeline';
    return null;
  };
  const setHovered = (b) => { if (b !== hovered) { hovered = b; panel.redraw(); ctx.invalidate(); } };
  return {
    object3d: panel.mesh,
    pickables: [panel.mesh],   // the timeline can always be clicked (D75)
    channels: CH,
    onHover: (on) => { if (!on) setHovered(null); },
    onHoverAt: (hit) => setHovered(partAt(hit)),
    /** The wheel anywhere over the display sets Spotify's volume, 2 % a notch (D77; as the audio dial's, D74). */
    onWheel: (delta) => {
      if (!hasVolume || volume() == null || dragging) return false;
      const notches = Math.abs(delta) >= 60 ? Math.round(delta / 120) || Math.sign(delta) : Math.sign(delta);
      setVolume(Math.round(volume() / 2) * 2 + notches * 2);
      setTimeout(() => { panel.redraw(); ctx.invalidate(); }, 1520);   // then Spotify's own level shows
      return true;
    },
    /** A drag that starts on the slider sets the volume as it moves; one on the timeline seeks when let go (InputRouter). */
    dragStartAt: (hit) => {
      const part = partAt(hit);
      if (part === 'timeline') {
        seeking = true;
        seekAt(canvasXY(hit)[0]);
        return {
          dragMove: (ray) => { const x = canvasXOnPlane(ray); if (x != null) seekAt(x); },
          dragEnd: () => { seeking = false; sendSeek(); panel.redraw(); ctx.invalidate(); },
        };
      }
      if (part !== 'volume') return null;
      dragging = true;
      setVolumeAt(canvasXY(hit)[0]);
      return {
        dragMove: (ray) => { const x = canvasXOnPlane(ray); if (x != null) setVolumeAt(x); },
        dragEnd: () => {
          dragging = false; heldUntil = performance.now() + 1500; sendVolume();
          panel.redraw(); ctx.invalidate();
          setTimeout(() => { panel.redraw(); ctx.invalidate(); }, 1520);   // then Spotify's own level shows
        },
      };
    },
    /** Returns the action id to run, if the click was on a button; a click on the slider sets the volume there. */
    onActivateAt: (hit) => {
      const b = partAt(hit);
      if (b === 'volume') {
        setVolumeAt(canvasXY(hit)[0]);
        setTimeout(() => { panel.redraw(); ctx.invalidate(); }, 1520);
        return null;
      }
      if (b === 'timeline') { seekAt(canvasXY(hit)[0]); sendSeek(); return null; }
      if (!b) return null;
      pressed = b; pressedUntil = performance.now() + 250;
      // show the new state at once; the media source confirms it within about a second
      if (b.kind === 'playPause') { assumed = isPlaying() ? 0 : 1; assumedUntil = performance.now() + 2500; }
      panel.redraw(); ctx.invalidate();
      setTimeout(() => { panel.redraw(); ctx.invalidate(); }, 260);
      setTimeout(() => { panel.redraw(); ctx.invalidate(); }, 2520);
      return b.id;
    },
    onActionResult: (r) => {
      if (r.ok) return;
      assumed = null; panel.redraw(); ctx.invalidate();
      bridge.log('warn', `now playing: ${r.message}`);
    },
    setData(channel, value) {
      if (channel === 'media.playing') assumed = null;   // Spotify's own state wins
      // Spotify's level has caught up with the slider: show it from now on
      if (channel === 'media.volume' && !dragging && held != null && value != null && Math.round(value) === Math.round(held)) held = null;
      // ... and Spotify's position has caught up with a seek (it counts on from there, so near it is enough)
      if (channel === 'media.position' && !seeking && seekHeld != null && value != null && Math.abs(value - seekHeld) <= 2) seekHeld = null;
      if (channel === 'media.title' && v.get(channel) !== value) { seeking = false; seekHeld = null; }   // a new track: any held position is stale
      if (v.get(channel) === value) { if (channel === 'media.playing') { panel.redraw(); ctx.invalidate(); } return; }
      v.set(channel, value);
      panel.redraw();
      ctx.invalidate();
    },
    dispose: () => panel.dispose(),
  };
});