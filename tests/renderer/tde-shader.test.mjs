// The sky event's shader variant (D87): run with  node --test app/tests/renderer/tde-shader.test.mjs
// It is built from the room's sky shader by patches; a change to that shader that moves a patch's target makes the
// variant fail to build (the event is then skipped in the room). This test catches it before that.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { eventFragmentShader } from '../../src/NexusDesktop.Host/renderer/js/scene/sky/events/tde-shader.js';
import { SKY_FRAGMENT_TEMPLATE, finishSkyShader } from '../../src/NexusDesktop.Host/renderer/js/scene/sky/BlackHoleSky.js';

test('every patch finds its place in the room\'s sky shader', () => {
  const src = eventFragmentShader();
  for (const name of ['uniform float uEvT;', 'bool starHit(', 'vec3 jetSeg(', 'void straightPart(', 'col /= 1.0 + uCapK * (1.0 - 0.85 * gStarCov) * lum;'])
    assert.ok(src.includes(name), name);
  assert.ok(!/R_(IN|OUT|MARCH)/.test(src), 'radii filled in');
});

test('the room\'s own shader has no event code', () => {
  const base = finishSkyShader(SKY_FRAGMENT_TEMPLATE);
  assert.ok(!base.includes('uEvT') && !base.includes('jetSeg'));
});

test('the debris stream is gone with the endings that had one (Phase 6, D89)', () => {
  const src = eventFragmentShader();
  assert.ok(!/uDeb|uOrb(N|E1|E2)\b|uMap|debris\(/.test(src));
});
