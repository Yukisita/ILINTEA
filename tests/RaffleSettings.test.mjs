import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createRaffleSettings } from '../src/ILINTEA/wwwroot/raffle-settings.js';

function setup(t, request) {
    const nodes = new Map();
    const makeNode = () => ({
        children: [],
        append(child) { this.children.push(...(child.fragment ? child.children : [child])); },
        replaceChildren() { this.children = []; },
        addEventListener(type, listener) { this[type] = listener; }
    });
    const originalDocument = globalThis.document;
    globalThis.document = {
        createElement: makeNode,
        createDocumentFragment: () => ({ ...makeNode(), fragment: true })
    };
    t.after(() => { globalThis.document = originalDocument; });

    const $ = id => {
        if (!nodes.has(id)) nodes.set(id, makeNode());
        return nodes.get(id);
    };
    const settings = createRaffleSettings({
        $, request, t: (key, values) => `${key} ${JSON.stringify(values)}`,
        bindFilePicker() {},
        acceptState: element => settings.render(element, true, [element])
    });
    return { $, settings };
}

function select(settings, rosterId) {
    const element = {
        id: 'raffle', kind: 'raffle',
        raffle: { rosterId, phase: 'ready', candidateCount: 3, winnerCount: 1 }
    };
    settings.render(element, true, [element]);
}

test('restores candidate order and duplicate indicators in a fresh settings view', async t => {
    const { $, settings } = setup(t, async url => {
        assert.equal(url, '/api/raffle/raffle/roster-file');
        return { rosterId: 'roster', fileName: 'entries.csv', names: ['Ada', 'Mei', 'Ada'] };
    });

    select(settings, 'roster');
    await Promise.resolve();

    const rows = $('raffle-candidates').children;
    assert.deepEqual(rows.map(row => row.children[0].textContent), ['Ada', 'Mei', 'Ada']);
    assert.deepEqual(rows.map(row => row.className), ['raffle-duplicate', undefined, 'raffle-duplicate']);
    assert.equal($('raffle-review').hidden, false);
    assert.equal($('raffle-duplicate-count').textContent, 'raffle.duplicates {"count":1}');
});

test('ignores a candidate response for a replaced roster', async t => {
    const replies = [];
    const { $, settings } = setup(t, () => new Promise(resolve => replies.push(resolve)));

    select(settings, 'old-roster');
    select(settings, 'new-roster');
    replies[1]({ rosterId: 'new-roster', fileName: 'current.csv', names: ['Current entry'] });
    replies[0]({ rosterId: 'old-roster', fileName: 'previous.csv', names: ['Old entry'] });
    await Promise.resolve();

    assert.match($('raffle-roster-summary').textContent, /current\.csv/);
    assert.equal($('raffle-review').hidden, false);
    assert.deepEqual($('raffle-candidates').children.map(row => row.children[0].textContent), ['Current entry']);
});

test('allows setting a shared duration and switching presentation before a CSV is loaded', async t => {
    const element = { id: 'raffle', kind: 'raffle' };
    let requests = 0;
    const { $, settings } = setup(t, async (url, options) => {
        requests++;
        assert.equal(options.method, 'PUT');
        if (requests === 1) {
            assert.equal(url, '/api/raffle/raffle/duration?seconds=15');
            return { ...element, raffleDurationSeconds: 15 };
        }
        assert.equal(url, '/api/raffle/raffle/presentation?presentation=countdown');
        return { ...element, rafflePresentation: 'countdown', raffleDurationSeconds: 15 };
    });

    settings.render(element, true, [element]);
    const presentation = $('raffle-presentation');
    const duration = $('raffle-duration');
    assert.equal(presentation.value, 'shuffle');
    assert.equal(presentation.disabled, false);
    assert.equal(duration.value, '3');
    assert.equal(duration.disabled, false);
    duration.value = '15';
    duration.change();
    await Promise.resolve();
    await Promise.resolve();
    assert.equal(duration.value, '15');
    assert.equal(duration.disabled, false);

    presentation.value = 'countdown';
    presentation.change();
    await Promise.resolve();
    await Promise.resolve();
    assert.equal(presentation.value, 'countdown');
    assert.equal(presentation.disabled, false);
    assert.equal(duration.value, '15');

    const drawing = { ...element, rafflePresentation: 'countdown', raffleDurationSeconds: 15, raffle: { phase: 'shuffling' } };
    settings.render(drawing, true, [drawing]);
    assert.equal(presentation.disabled, true);
    assert.equal(duration.disabled, true);
    assert.equal(requests, 2);
});
