import assert from 'node:assert/strict';
import { test } from 'node:test';
import { fittedFontSize, alarmFitSample, createAutoFitter } from '../src/ILINTEA/wwwroot/auto-fit.js';

test('auto-fit finds the largest fitting integer, including above the manual limit', () => {
    for (const [maximum, limit, expected] of [[720, 351, 351], [200, 400, 200], [72, 18, 18], [120, 2, 18]]) {
        let measurements = 0;
        assert.equal(fittedFontSize(maximum, size => { measurements++; return size <= limit; }), expected);
        assert.ok(measurements <= Math.ceil(Math.log2(Math.max(1, maximum - 17))));
    }
});

test('tiny or empty measuring areas still have a finite minimum size', () => {
    for (const maximum of [0, 1, 17, 18]) {
        assert.equal(fittedFontSize(maximum, () => false), 18);
    }
});

test('alarm samples reserve the original hour digits across ticks and for late viewers', () => {
    const start = Date.parse('2026-11-09T00:00:00Z');
    const element = { alarmSchedule: { createdAt: new Date(start).toISOString(), at: new Date(start + 100 * 3600_000).toISOString() } };
    for (const remaining of ['100:00:00', '99:59:59', '00:00:01']) {
        assert.equal(alarmFitSample(element, { phase: 'counting', remaining }), '000:00:00');
    }
    assert.equal(alarmFitSample(element, { phase: 'inactive', remaining: '00:00:00' }), '000:00:00');
    assert.equal(alarmFitSample(element, { phase: 'finished', remaining: '00:00:00' }), '00:00:00');
});

test('alarm fitting handles missing schedules and does not truncate extended hour counters', () => {
    assert.equal(alarmFitSample({}, { phase: 'inactive', remaining: '00:00:00' }), '00:00:00');
    assert.equal(alarmFitSample({}, { phase: 'counting', remaining: '12345:00:00' }), '00000:00:00');
});

test('full-name shuffle measurements use each candidate row at most once', t => {
    const originalDocument = globalThis.document;
    const originalGetComputedStyle = globalThis.getComputedStyle;
    t.after(() => {
        globalThis.document = originalDocument;
        globalThis.getComputedStyle = originalGetComputedStyle;
    });
    const text = {};
    const content = { style: {}, firstElementChild: text, scrollWidth: 500, clientWidth: 500,
        getBoundingClientRect: () => ({ width: 500, height: 20 }) };
    globalThis.getComputedStyle = () => ({ fontFamily: 'sans-serif' });
    globalThis.document = {
        createElement: tag => tag === 'canvas'
            ? { getContext: () => ({ measureText: name => ({ width: name.length }) }) }
            : { style: { setProperty() {} }, setAttribute() {}, append() {}, remove() {} },
        body: { append() {} },
        createRange: () => ({ selectNodeContents() {}, getBoundingClientRect: () => ({ width: 500 }) })
    };
    const node = { style: { getPropertyValue: () => '' }, classList: { toggle() {} }, firstElementChild: { cloneNode: () => content } };
    const fitter = createAutoFitter();
    const element = { kind: 'raffle', width: 500, height: 500, autoFit: true };
    const longName = 'A'.repeat(100_000);
    const samples = [longName, ...Array(10_000).fill('B')];
    const raffle = { samples, rosterId: 'roster', fullShuffle: true };

    fitter.fit(node, element, { raffle: { ...raffle, winnerCount: samples.length } });
    assert.equal(text.textContent, samples.join('\n'));

    fitter.fit(node, element, { raffle: { ...raffle, winnerCount: samples.length - 1 } });
    assert.equal(text.textContent, samples.slice(0, -1).join('\n'));
});

test('changing font weight invalidates fitting and uses matching raffle metrics', async t => {
    // Isolate the module's cached canvas context from the previous DOM fixture.
    const { createAutoFitter } = await import('../src/ILINTEA/wwwroot/auto-fit.js?weight-test');
    const originalDocument = globalThis.document;
    const originalGetComputedStyle = globalThis.getComputedStyle;
    t.after(() => {
        globalThis.document = originalDocument;
        globalThis.getComputedStyle = originalGetComputedStyle;
    });
    let weight = '100', measured = 0, probeWeight;
    const text = {};
    const canvasContext = { measureText(name) { return { width: name === 'A' && this.font.startsWith('100 ') ? 2 : name.length }; } };
    const content = { style: {}, firstElementChild: text, scrollWidth: 500, clientWidth: 500,
        getBoundingClientRect: () => ({ width: 500, height: 20 }) };
    globalThis.getComputedStyle = () => ({ fontFamily: 'sans-serif', fontWeight: weight });
    globalThis.document = {
        createElement: tag => tag === 'canvas' ? { getContext: () => canvasContext } : {
            style: { setProperty(name, value) { assert.equal(name, '--element-font-weight'); probeWeight = value; } },
            setAttribute() {}, append() {}, remove() {}
        },
        body: { append() { measured++; } },
        createRange: () => ({ selectNodeContents() {}, getBoundingClientRect: () => ({ width: 500 }) })
    };
    const node = { style: { getPropertyValue: () => weight }, classList: { toggle() {} }, firstElementChild: { cloneNode: () => content } };
    const fitter = createAutoFitter();
    const element = { kind: 'raffle', width: 500, height: 500, autoFit: true };
    const raffle = { samples: ['A', 'BB'], rosterId: 'roster', fullShuffle: true, winnerCount: 1 };
    fitter.fit(node, element, { raffle });
    assert.equal(measured, 1);
    assert.equal(probeWeight, '100');
    assert.equal(canvasContext.font, '100 100px sans-serif');
    assert.equal(text.textContent, 'A');
    fitter.fit(node, element, { raffle });
    assert.equal(measured, 1);
    weight = '900';
    fitter.fit(node, element, { raffle });
    assert.equal(measured, 2);
    assert.equal(probeWeight, '900');
    assert.equal(canvasContext.font, '900 100px sans-serif');
    assert.equal(text.textContent, 'BB');
});
