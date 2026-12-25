import assert from 'node:assert/strict';
import { test } from 'node:test';
import { prepareSceneFade } from '../src/ILINTEA/wwwroot/scenes.js';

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
