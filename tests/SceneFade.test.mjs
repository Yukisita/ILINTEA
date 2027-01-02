import assert from 'node:assert/strict';
import { test } from 'node:test';
import { fadeStepMinimum, prepareSceneFade } from '../src/ILINTEA/wwwroot/scenes.js';

test('Every supported fade duration aligns with the native 100ms step', () => {
    for (let ms = 1; ms <= 5000; ms++) {
        const minimum = Math.round(fadeStepMinimum(ms / 1000) * 1000);
        assert.ok(minimum >= 1 && minimum <= 100);
        assert.ok(ms >= minimum);
        assert.equal((ms - minimum) % 100, 0);
    }
    assert.equal(fadeStepMinimum(0.15), 0.05);
    assert.equal(fadeStepMinimum(0.25), 0.05);
    assert.equal(fadeStepMinimum(0.3), 0.1);
});

test('Out-of-range and fractional millisecond inputs do not become step bases', () => {
    for (const value of [NaN, Infinity, -0.1, 0, 0.0001, 0.1505, 5.001])
        assert.equal(fadeStepMinimum(value), 0.001);
});

for (const backgroundOnly of [false, true]) {
    test(`Joining a fade never reconstructs old output from edited elements (background=${backgroundOnly})`, () => {
        let removed = false;
        const stage = { querySelector: () => ({ remove() { removed = true; } }) };
        const snapshot = {
            serverTime: 1000,
            scenes: { backgroundOnly, fadeMs: 5000, fadeUntil: 4000, fading: ['old'] }
        };
        const output = new Map([['old', { hidden: true, textContent: 'unpublished edit' }]]);
        assert.equal(prepareSceneFade(null, snapshot, stage, output), undefined);
        assert.equal(removed, true);
    });
}
