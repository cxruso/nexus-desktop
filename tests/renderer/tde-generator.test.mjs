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
  // Phase 6 choices (D91): every star type, the flare, the afterglow's length, the blast, the side
  for (const star of ['M', 'K', 'G', 'F/A', 'B', 'O', 'WR', 'giant']) assert.equal(generate(81, v, hostOptions({ star })).star.type, star);
  assert.equal(generate(82, v, hostOptions({ star: 'M', flare: 'bright' })).partial, false);
  assert.equal(generate(82, v, hostOptions({ star: 'O', flare: 'faint' })).partial, true);
  assert.ok(generate(83, v, hostOptions({ afterglow: 'short' })).afterglow <= 600);
  assert.ok(generate(83, v, hostOptions({ afterglow: 'long' })).afterglow >= 1200);
  assert.equal(generate(84, v, hostOptions({ blast: 'big' })).blastMode, 'big');
  for (const from of ['left', 'right']) assert.equal(generate(85, v, hostOptions({ from })).orbit.from, from);
  // changing one choice keeps the rest of the seed's event
  const a = generate(86, v, hostOptions({})), b = generate(86, v, hostOptions({ from: a.orbit.from === 'left' ? 'right' : 'left' }));
  assert.notEqual(a.orbit.from, b.orbit.from);
  assert.equal(a.star.m, b.star.m); assert.equal(a.afterglow, b.afterglow); assert.deepEqual(a.jet?.mode, b.jet?.mode);
  const c = generate(86, v, hostOptions({ afterglow: 'long' }));
  assert.equal(c.star.m, a.star.m); assert.deepEqual(c.orbit.n, a.orbit.n);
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

test('the star stays in the window through its last 40 s (generator 6)', async () => {
  // before generator 6, 175 of 400 events had the star out of the window for 10 s or more of its last 40 s; now 11
  const { prepare, apply } = await import('../../src/NexusDesktop.Host/renderer/js/scene/sky/events/tde-timeline.js');
  const { eventUniforms } = await import('../../src/NexusDesktop.Host/renderer/js/scene/sky/events/tde-shader.js');
  const v = skyView(TO_LOCAL, CAM_LOCAL), u = eventUniforms();
  u.uCamLocal = { value: { toArray: () => CAM_LOCAL } };
  let long = 0;
  for (let s = 1; s <= 60; s++) {
    const p = prepare(generate(s * 7919, v, hostOptions({}))), T = p.spag.tGone;
    let run = 0, worst = 0;
    for (let tau = T - 40; tau < T - 0.25; tau += 0.5) {
      apply(u, p, tau, 0.00097, 1);
      const P = u.uStarPos.value;
      run = v.angles([P.x, P.y, P.z]).inWindow ? 0 : run + 0.5;
      worst = Math.max(worst, run);
    }
    if (worst >= 10) long++;
  }
  assert.ok(long <= 5, `${long} of 60 events have the star out of the window for 10 s or more of its last 40 s`);
});

test('the host keeps the same generator version and lead-in (SkyEventEngine.cs)', async () => {
  const { readFileSync } = await import('node:fs');
  const cs = readFileSync(new URL('../../src/NexusDesktop.Core/SkyEvents/SkyEventEngine.cs', import.meta.url), 'utf8');
  const { GENERATOR_VERSION } = await import('../../src/NexusDesktop.Host/renderer/js/scene/sky/events/tde-generator.js');
  assert.equal(Number(/GeneratorVersion = (\d+);/.exec(cs)[1]), GENERATOR_VERSION);
  assert.equal(Number(/LeadIn = (\d+);/.exec(cs)[1]), LEAD);
});
