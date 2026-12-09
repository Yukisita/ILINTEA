import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createRaffleDisplay } from '../src/ILINTEA/wwwroot/raffle.js';

test('raffle presentation handles early results and later actions from another screen', t => {
    const createNode = () => ({
        isConnected: true,
        style: { removeProperty() {} },
        append() {},
        replaceChildren(fragment) { this.textContent = fragment.textContent; },
        addEventListener() {},
        setAttribute() {}
    });
    globalThis.document = {
        createElement: createNode,
        createDocumentFragment: () => ({
            textContent: '',
            append(node) { this.textContent += typeof node === 'string' ? node : node.textContent; }
        })
    };
    globalThis.matchMedia = () => ({ matches: false });
    t.after(() => {
        delete globalThis.document;
        delete globalThis.matchMedia;
    });

    let time = 0;
    let nextTimer = 0;
    const timers = new Map();
    t.mock.method(globalThis, 'setTimeout', (callback, delay) => {
        timers.set(++nextTimer, { callback, at: time + delay });
        return nextTimer;
    });
    t.mock.method(globalThis, 'clearTimeout', id => timers.delete(id));
    function advance(to) {
        while (timers.size) {
            const [id, timer] = [...timers].sort(([, a], [, b]) => a.at - b.at)[0];
            if (timer.at > to) break;
            time = timer.at;
            timers.delete(id);
            timer.callback();
        }
        time = to;
    }

    function createScreen() {
        let text, button, changes = 0;
        const display = createRaffleDisplay({ isConnected: true, append: node => { text = node; } },
            { append: node => { button = node; } }, {
                interactive: true, t: key => key, now: () => time,
                onPresentationChange: () => { changes++; }
            });
        return { display, text, button, changes: () => changes };
    }

    const base = { rosterId: 'roster', effectiveWinnerCount: 1 };
    const ready = { ...base, id: 'ready', phase: 'ready', characters: ['A'] };
    const drawing = { ...ready, id: 'round', drawId: 'round', phase: 'shuffling', startsAt: 10_000, stopsAt: 13_000 };
    const stopped = { ...base, id: 'stopped', drawId: 'round', phase: 'stopped', labels: ['B'] };
    const revealed = { ...stopped, id: 'revealed', phase: 'revealed', labels: ['Bravo'] };
    const first = createScreen();
    const second = createScreen();
    first.display(ready, true, true);
    second.display(ready, true, true);

    advance(30);
    first.display(drawing, true, true);
    advance(124);
    assert.equal(first.text.textContent, 'A');
    assert.equal(timers.get(1).at, 125);
    advance(125);
    second.display(drawing, true, true);
    advance(130);
    first.display(stopped, true, true);
    second.display(stopped, true, true);
    assert.equal(first.button.disabled, true);
    assert.equal(second.button.disabled, true);

    advance(300);
    first.display({ ...stopped }, true, true);
    advance(569);
    assert.equal(first.text.textContent, 'A');
    advance(570);
    assert.equal(first.text.textContent, 'B');
    assert.equal(first.button.textContent, 'raffle.reveal');
    assert.equal(first.changes(), 1);
    assert.equal(second.changes(), 1);

    const late = createScreen();
    late.display(drawing, true, true);
    advance(575);
    late.display(stopped, true, true);
    assert.equal(late.button.disabled, true);
    late.display(revealed, true, true);
    assert.equal(late.text.textContent, 'Bravo');
    assert.equal(late.button.textContent, 'raffle.next');
    advance(1200);
    assert.equal(late.text.textContent, 'Bravo');
    assert.equal(late.changes(), 0);

    first.display(ready, true, true);
    first.display(drawing, true, true);
    advance(4900);
    assert.equal(first.text.textContent, 'A');
    assert.equal(first.button.disabled, true);
    first.display(stopped, true, true);
    assert.equal(first.text.textContent, 'B');
    assert.equal(first.button.disabled, false);
});
