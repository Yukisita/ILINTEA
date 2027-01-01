import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createRaffleSettings } from '../src/ILINTEA/wwwroot/raffle-settings.js';

function setup(t, request, send) {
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
        $, request, send, t: (key, values) => `${key} ${JSON.stringify(values)}`,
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

test('admin action follows the hidden raffle phase and ignores repeated clicks and stale selections', async t => {
    t.mock.timers.enable({ apis: ['setTimeout'] });
    const calls = [];
    let complete;
    const { $, settings } = setup(t, async () => {}, (...args) => {
        calls.push(args);
        return new Promise(resolve => { complete = resolve; });
    });
    const element = { id: 'raffle', kind: 'raffle', visible: false };
    const snapshot = (phase, id, drawId = 'draw') => ({
        ...element, raffle: { id, phase, drawId, candidateCount: 2, winnerCount: 1 }
    });
    const action = $('raffle-admin-action');
    settings.render(element, true, [element]);
    assert.equal(action.disabled, true);
    const ready = snapshot('ready', 'ready', null);
    settings.render(ready, false, [ready]);
    assert.equal(action.disabled, true);
    settings.render(ready, true, [ready]);
    assert.equal(action.disabled, false);
    assert.match(action.textContent, /^raffle.start /);
    const starting = action.click();
    action.click();
    settings.render(null, true, [ready]);
    settings.render(ready, true, [ready]);
    assert.equal(action.disabled, true);
    action.click();
    assert.deepEqual(calls, [['raffle', 'ready', 'start']]);
    const drawing = snapshot('shuffling', 'draw');
    settings.render(drawing, true, [drawing]);
    complete();
    await starting;
    assert.equal(action.disabled, true);
    assert.match(action.textContent, /^raffle.phase.shuffling /);
    const stopped = snapshot('stopped', 'stopped');
    settings.render(stopped, true, [stopped]);
    assert.equal(action.disabled, false);
    assert.match(action.textContent, /^raffle.reveal /);
    assert.equal($('raffle-pick-file').disabled, true);
    const revealing = action.click();
    const revealed = snapshot('revealed', 'revealed');
    settings.render(revealed, true, [revealed]);
    complete();
    await revealing;
    assert.match(action.textContent, /^raffle.next /);
    assert.equal(action.disabled, true);
    action.click();
    settings.render(null, true, [revealed]);
    settings.render(revealed, true, [revealed]);
    assert.equal(action.disabled, true);
    assert.deepEqual(calls, [['raffle', 'ready', 'start'], ['raffle', 'stopped', 'reveal']]);
    t.mock.timers.tick(1020);
    assert.equal(action.disabled, false);
    const resetting = action.click();
    const newReady = snapshot('ready', 'new-ready', null);
    settings.render(newReady, true, [newReady]);
    complete();
    await resetting;
    assert.deepEqual(calls.at(-1), ['raffle', 'revealed', 'next']);
    assert.match(action.textContent, /^raffle.start /);
    assert.equal(action.disabled, true);
    t.mock.timers.tick(50);
    action.click();
    assert.deepEqual(calls.at(-1), ['raffle', 'revealed', 'next']);
    // Selecting another element or receiving a new ready ID must not unlock the button early.
    const edited = snapshot('ready', 'edited-ready', null);
    settings.render(null, true, [newReady]);
    settings.render(edited, true, [edited]);
    assert.equal(action.disabled, true);
    t.mock.timers.tick(969);
    action.click();
    assert.deepEqual(calls.at(-1), ['raffle', 'revealed', 'next']);
    assert.equal(action.disabled, true);
    t.mock.timers.tick(1);
    assert.equal(action.disabled, false);
    const nextDraw = action.click();
    assert.deepEqual(calls.at(-1), ['raffle', 'edited-ready', 'start']);
    complete();
    await nextDraw;
});

test('automatic full-name reveal is protected even when another element is selected', async t => {
    const { $, settings } = setup(t, async () => {}, async () => {
        assert.fail('A second draw was started too soon');
    });
    const drawing = { id: 'raffle', kind: 'raffle', visible: false,
        raffle: { id: 'draw', drawId: 'draw', phase: 'shuffling' } };
    const revealed = { ...drawing, raffle: { ...drawing.raffle, id: 'result', phase: 'revealed' } };
    settings.render(null, true, [drawing]);
    settings.render(null, true, [revealed]);
    settings.render(revealed, true, [revealed]);
    const action = $('raffle-admin-action');
    assert.equal(action.disabled, true);
    assert.match(action.textContent, /^raffle.next /);
    action.click();
    settings.render(null, true, []);
});

test('admin action errors leave the current raffle available for retry', async t => {
    const { $, settings } = setup(t, async () => {}, async () => { throw new Error('request failed'); });
    const element = { id: 'raffle', kind: 'raffle', visible: false,
        raffle: { id: 'ready', phase: 'ready' } };
    settings.render(element, true, [element]);
    const action = $('raffle-admin-action');
    await action.click();
    assert.equal(action.disabled, false);
    assert.equal($('raffle-config-error').textContent, 'request failed');
});
