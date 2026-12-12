import * as bridge from '../bridge.js';

// Connects objects that declare telemetry channels to the host's TelemetryHub.
// The host polls only while this monitor is visible and only the channels subscribed here.

export class WidgetManager {
  constructor() {
    this.byChannel = new Map(); // channel -> Set(instance)
    this.last = new Map();      // channel -> last value, so an object re-created later shows it at once
  }

  attach(instances) {
    for (const inst of instances) this.add(inst);
    bridge.subscribe([...this.byChannel.keys()]);
  }

  /** An object was re-created (fitted onto a model's screen): the new one takes over the old one's channels. */
  replace(oldInst, newInst) {
    for (const set of this.byChannel.values()) set.delete(oldInst);
    const fresh = this.add(newInst);
    if (fresh.length) bridge.subscribe(fresh);
    if (newInst.channels && newInst.setData)
      for (const ch of newInst.channels) if (this.last.has(ch)) newInst.setData(ch, this.last.get(ch));
  }

  add(inst) {
    const fresh = [];
    if (!inst.channels || !inst.setData) return fresh;
    for (const ch of inst.channels) {
      if (!this.byChannel.has(ch)) { this.byChannel.set(ch, new Set()); fresh.push(ch); }
      this.byChannel.get(ch).add(inst);
    }
    return fresh;
  }

  detachAll() {
    bridge.unsubscribe([...this.byChannel.keys()]);
    this.byChannel.clear();
    this.last.clear();
  }

  onTelemetry(msg) {
    this.last.set(msg.channel, msg.value);
    const set = this.byChannel.get(msg.channel);
    if (!set) return;
    for (const inst of set) inst.setData(msg.channel, msg.value);
  }

  get channelCount() { return this.byChannel.size; }
}
