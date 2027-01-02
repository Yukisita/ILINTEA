import assert from 'node:assert/strict';
import { test } from 'node:test';
import { parseWeightRange, supportsWeight, weightOptions } from '../src/ILINTEA/wwwroot/font-weight.js';

test('weight options stay within the selected variable font range', () => {
    const range = parseWeightRange('100 900');
    assert.deepEqual(weightOptions(range), [100, 200, 300, 400, 500, 600, 700, 800, 900]);
    assert.equal(supportsWeight(range, 100), true);
    assert.equal(supportsWeight(range, 900), true);
    for (const weight of [0, 99, 901, NaN, Infinity, '400'])
        assert.equal(supportsWeight(range, weight), false);
});

test('nonstandard ranges include exact endpoints and preserve a valid saved weight', () => {
    const range = parseWeightRange('200.5 775.25');
    assert.deepEqual(weightOptions(range, 452.5), [200.5, 300, 400, 452.5, 500, 600, 700, 775.25]);
    assert.deepEqual(weightOptions(range, 900), [200.5, 300, 400, 500, 600, 700, 775.25]);
    assert.deepEqual(weightOptions(parseWeightRange('401.25 401.5')), [401.25, 401.5]);
});

test('static or unavailable fonts offer no weight selections', () => {
    for (const descriptor of [undefined, null, 'normal', '400', '400 400', '900 100', '0 900', '100 1001', '100 Infinity']) {
        const range = parseWeightRange(descriptor);
        assert.equal(range, null);
        assert.deepEqual(weightOptions(range, 700), []);
        assert.equal(supportsWeight(range, 700), false);
    }
});
