// The sky event generator (D85): run with  node --test app/tests/renderer/tde-generator.test.mjs
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { generate, skyView, hostOptions, stageAt, afterglowFrom, interferenceSchedule, LEAD } from '../../src/NexusDesktop.Host/renderer/js/scene/sky/events/tde-generator.js';

// the room's sky frame for the shipped blackhole-settings.txt (size 32, height 6, tilt 12, roll -4), as BlackHoleSky
// sets uToLocal (column-major elements) and uCamLocal (read from the sky in the Phase 2 prototype)
const TO_LOCAL = [0.9975640502598243, -0.06823212742846689, 0.014503186401625727, 0.06937434048221469, 0.9486868506819622, -0.3085133063998998, 0.007291537003443837, 0.3087679324828376, 0.9511094560345835];
const CAM_LOCAL = [0, 8.700890803214872, 40.93447285208885];

test('the same seed gives the same event', () => {
  const v = skyView(TO_LOCAL, CAM_LOCAL);
  for (const seed of [1, 31676, 1001, 123456789]) {
    const a = generate(seed, v, hostOptions({})), b = generate(seed, skyView(TO_LOCAL, CAM_LOCAL), hostOptions({}));
    assert.deepEqual({ ...a, particles: null }, { ...b, particles: null });
    assert.deepEqual(Array.from(a.particles), Array.from(b.particles));
  }
});

test('about one event in five has jets, every event ends in 5-40 minutes', () => {
  const v = skyView(TO_LOCAL, CAM_LOCAL);
  let jets = 0;
  for (let s = 1; s <= 150; s++) {
    const p = generate(s * 104729, v, hostOptions({}));
    if (p.jet) jets++;
    assert.ok(p.end > 300 && p.end < 2400, `seed ${s}: end ${p.end}`);
    const from = afterglowFrom(p);
    assert.ok(from > p.tauP && from < p.end, `seed ${s}: afterglow from ${from}`);
    assert.equal(stageAt(p, 0), 'A');
    assert.equal(stageAt(p, p.end), 'F');
  }
  assert.ok(jets >= 18 && jets <= 45, `${jets} of 150 with jets`);
});

test('showcase options are honoured', () => {
  const v = skyView(TO_LOCAL, CAM_LOCAL);
  for (const jets of ['tilted', 'aligned', 'facing']) assert.equal(generate(77, v, hostOptions({ jets })).jet.mode, jets);
  assert.equal(generate(77, v, hostOptions({ jets: 'off' })).jet, null);
  assert.equal(generate(78, v, hostOptions({ encounter: 'partial' })).partial, true);
  assert.equal(generate(79, v, hostOptions({ encounter: 'full' })).partial, false);
  assert.equal(generate(80, v, hostOptions({ encounter: 'giant' })).star.giant, true);
});

test('interference: only in the lead-in and stages A-B, short, the same for the same seed', () => {
  const v = skyView(TO_LOCAL, CAM_LOCAL);
  for (let s = 1; s <= 60; s++) {
    const p = generate(s * 104729, v, hostOptions({}));
    const a = interferenceSchedule(p), b = interferenceSchedule(p);
    assert.deepEqual(a, b);
    assert.equal(a.stopAt, p.tauP - 15);
    let last = -Infinity;
    for (const g of a.glitches) {
      assert.ok(g.at >= -LEAD && g.at + g.dur < a.stopAt, `seed ${s}: glitch at ${g.at}`);
      assert.ok(['lead', 'A', 'B'].includes(stageAt(p, g.at)));
      assert.ok(g.dur >= 0.06 && g.dur <= 0.25 && g.at > last);
      assert.ok(g.area[0] >= 0 && g.area[2] <= 1 && g.area[1] >= 0 && g.area[3] <= 1);
      last = g.at + g.dur;
    }
  }
});
