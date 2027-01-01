import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createRaffleDisplay } from '../src/ILINTEA/wwwroot/raffle.js';

function setup(t) {
    const createNode = () => ({
        isConnected: true,
        style: { removeProperty() {} },
        append(child) { this.firstElementChild ??= child; },
        get textContent() { return this.firstElementChild?.textContent ?? this.text ?? ''; },
        set textContent(value) { this.firstElementChild = null; this.text = value; },
        replaceChildren(fragment) { this.textContent = fragment.textContent; },
        addEventListener(type, listener) { this[type] = listener; },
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

    function createScreen(send, onChange = () => {}) {
        let text, button, changes = 0;
        const display = createRaffleDisplay({ isConnected: true, append: node => { text = node; } },
            { append: node => { button = node; } }, {
                interactive: true, t: key => key, now: () => time, send,
                serverNow: () => time,
                onPresentationChange: () => { changes++; onChange(); }
            });
        return { display, text, button, changes: () => changes };
    }

    return { advance, createScreen, timers };
}

test('raffle presentation handles delayed results, other screens and repeated clicks', async t => {
    const { advance, createScreen, timers } = setup(t);
    const base = { rosterId: 'roster', effectiveWinnerCount: 1 };
    const ready = { ...base, id: 'ready', phase: 'ready', characters: ['A'] };
    const names = ['A'];
    const drawing = { ...ready, id: 'round', drawId: 'round', phase: 'shuffling', startsAt: 10_000, stopsAt: 13_000 };
    const stopped = { ...base, id: 'stopped', drawId: 'round', phase: 'stopped', labels: ['B'] };
    const revealed = { ...stopped, id: 'revealed', phase: 'revealed', labels: ['Bravo'] };
    const first = createScreen();
    const second = createScreen();
    first.display(ready, true, true, 'shuffle', names);
    second.display(ready, true, true, 'shuffle', names);
    const label = first.button.firstElementChild;
    assert.equal(label.className, 'raffle-button-label');
    assert.equal(label.textContent, 'raffle.start');

    advance(30);
    first.display(drawing, true, true, 'shuffle', names);
    assert.equal(first.button.firstElementChild, label);
    assert.equal(label.textContent, 'raffle.phase.shuffling');
    advance(124);
    assert.equal(first.text.textContent, 'A');
    assert.equal(timers.get(1).at, 125);
    advance(125);
    second.display(drawing, true, true, 'shuffle', names);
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
    late.display(drawing, true, true, 'shuffle', names);
    advance(575);
    late.display(stopped, true, true);
    assert.equal(late.button.disabled, true);
    late.display(revealed, true, true);
    assert.equal(late.text.textContent, 'Bravo');
    assert.equal(late.button.textContent, 'raffle.next');
    advance(1200);
    assert.equal(late.text.textContent, 'Bravo');
    assert.equal(late.changes(), 0);

    first.display(ready, true, true, 'shuffle', names);
    first.display(drawing, true, true, 'shuffle', names);
    advance(4900);
    assert.equal(first.text.textContent, 'A');
    assert.equal(first.button.disabled, true);
    first.display(stopped, true, true);
    assert.equal(first.text.textContent, 'B');
    assert.equal(first.button.disabled, false);

    const actions = [];
    const operator = createScreen(async (_id, action) => {
        actions.push(action);
        if (action === 'reveal') operator.display(revealed, true, true);
    });
    operator.display(stopped, true, true);
    await operator.button.click();
    assert.equal(operator.button.textContent, 'raffle.next');
    assert.equal(operator.button.disabled, true);
    await operator.button.click();
    assert.deepEqual(actions, ['reveal']);

    advance(5919);
    assert.equal(operator.button.disabled, true);
    advance(5920);
    assert.equal(operator.button.disabled, false);
    await operator.button.click();
    assert.deepEqual(actions, ['reveal', 'next']);
});

test('resetting a revealed raffle cannot immediately start another draw on any existing screen', async t => {
    const { advance, createScreen } = setup(t);
    const base = { rosterId: 'roster', effectiveWinnerCount: 1 };
    const revealed = { ...base, id: 'result', drawId: 'draw', phase: 'revealed', labels: ['Ada'] };
    const ready = { ...base, id: 'ready', phase: 'ready', characters: ['A'] };
    const actions = [];
    const first = createScreen(async (id, action) => {
        actions.push([id, action]);
        if (action === 'next') {
            first.display(ready, true, true);
            second.display(ready, true, true);
        }
    });
    const second = createScreen(async (id, action) => { actions.push([id, action]); });
    first.display(revealed, true, true);
    second.display(revealed, true, true);
    await first.button.click();
    assert.equal(first.button.textContent, 'raffle.start');
    assert.equal(second.button.textContent, 'raffle.start');
    assert.equal(first.button.disabled, true);
    assert.equal(second.button.disabled, true);
    advance(50);
    await first.button.click();
    await second.button.click();
    assert.deepEqual(actions, [['result', 'next']]);

    const edited = { ...ready, id: 'edited-ready' };
    first.display(edited, true, true);
    second.display(edited, true, true);
    advance(1019);
    assert.equal(first.button.disabled, true);
    assert.equal(second.button.disabled, true);
    await first.button.click();
    assert.deepEqual(actions, [['result', 'next']]);
    advance(1020);
    assert.equal(first.button.disabled, false);
    assert.equal(second.button.disabled, false);
    await first.button.click();
    assert.deepEqual(actions, [['result', 'next'], ['edited-ready', 'start']]);
});

test('partial shuffle randomly chooses candidates and then one grapheme from each chosen name', t => {
    const { advance, createScreen } = setup(t);
    const screen = createScreen();
    const emoji = '👩🏽‍💻';
    const names = [`A${emoji}`, 'B', 'CCC D'];
    const picks = [0.99, 0, 0.99, 0.99, 0.4, 0.99, 0.5, 0];
    t.mock.method(Math, 'random', () => picks.shift());
    const draw = { id: 'draw', phase: 'shuffling', characters: ['A', 'B', 'C', 'D', emoji], effectiveWinnerCount: 2,
        startsAt: 0, stopsAt: 1000 };
    screen.display(draw, true, true, 'shuffle');
    assert.equal(screen.text.textContent, '…\n…');
    screen.display(draw, true, true, 'shuffle', names);
    assert.equal(screen.text.textContent, `D\n${emoji}`);
    advance(125);
    assert.equal(screen.text.textContent, 'B\nC');
});

test('full shuffle samples intact roster names randomly before displaying the winners', async t => {
    const { advance, createScreen } = setup(t);
    const actions = [];
    const screen = createScreen(async (_id, action) => { actions.push(action); });
    const base = { rosterId: 'roster', effectiveWinnerCount: 2 };
    const ready = { ...base, id: 'ready', phase: 'ready', characters: ['👩🏽‍💻'] };
    screen.display(ready, true, true, 'shuffle-full');
    assert.equal(screen.text.textContent, '…\n…');
    const names = ['Ada Lovelace', '山田 花子', 'Mei 👩🏽‍💻'];
    const picks = [0.99, 0, 0, 0];
    t.mock.method(Math, 'random', () => picks.shift() ?? 0);
    screen.display(ready, true, true, 'shuffle-full', names);
    assert.equal(screen.text.textContent, `${names[2]}\n${names[0]}`);

    const draw = { ...ready, id: 'drawing', drawId: 'draw', phase: 'shuffling', isFullShuffle: true, startsAt: 0, stopsAt: 1000 };
    screen.display(draw, true, true, 'shuffle-full', names);
    assert.equal(screen.button.disabled, true);
    advance(125);
    assert.equal(screen.text.textContent, `${names[0]}\n${names[2]}`);
    advance(1000);
    const result = { ...base, id: 'result', drawId: 'draw', phase: 'revealed', isFullShuffle: true, labels: ['Ada', 'Mei'] };
    screen.display(result, true, true, 'shuffle-full');
    assert.equal(screen.text.textContent, 'Ada\nMei');
    assert.equal(screen.button.textContent, 'raffle.next');
    assert.equal(screen.button.disabled, true);
    advance(2020);
    await screen.button.click();
    assert.deepEqual(actions, ['next']);
});

test('a late screen stops shuffling at the one-second deadline', t => {
    const { advance, createScreen } = setup(t);
    const screen = createScreen();
    const base = { rosterId: 'roster', effectiveWinnerCount: 1, drawId: 'draw' };
    advance(400);
    screen.display({ ...base, id: 'draw', phase: 'shuffling', characters: ['A'], startsAt: 0, stopsAt: 1000 },
        true, true, 'shuffle', ['A']);
    assert.equal(screen.text.textContent, 'A');
    advance(1000);
    screen.display({ ...base, id: 'stopped', phase: 'stopped', labels: ['B'] }, true, true);
    assert.equal(screen.text.textContent, 'B');
    assert.equal(screen.button.disabled, false);
});

test('countdown uses the server deadline and keeps winners hidden until reveal', async t => {
    const { advance, createScreen } = setup(t);
    globalThis.matchMedia = () => ({ matches: true });
    const actions = [];
    const operator = createScreen(async (_id, action) => { actions.push(action); }, () => render());
    const base = { rosterId: 'roster', effectiveWinnerCount: 2 };
    const ready = { ...base, id: 'ready', phase: 'ready', characters: ['A'] };
    const drawing = { ...base, id: 'draw', drawId: 'draw', phase: 'shuffling', isCountdown: true, startsAt: 0, stopsAt: 3000 };
    const stopped = { ...drawing, id: 'stopped', phase: 'stopped' };
    const revealed = { ...stopped, id: 'revealed', phase: 'revealed', labels: ['Ada', 'Mei'] };
    let snapshot = ready;
    const render = () => operator.display(snapshot, true, true, 'countdown');

    render();
    assert.equal(operator.text.hidden, true);
    assert.equal(operator.button.disabled, false);
    await operator.button.click();
    assert.deepEqual(actions, ['start']);

    snapshot = drawing;
    render();
    assert.equal(operator.text.textContent, '3');
    assert.equal(operator.button.disabled, true);
    advance(1000);
    assert.equal(operator.text.textContent, '2');
    advance(2000);
    assert.equal(operator.text.textContent, '1');

    const late = createScreen();
    late.display(drawing, true, true, 'countdown');
    assert.equal(late.text.textContent, '1');
    advance(3000);
    assert.equal(operator.text.textContent, 'raffle.reveal');
    assert.equal(operator.button.disabled, true);

    snapshot = stopped;
    render();
    assert.equal(operator.button.disabled, false);
    await operator.button.click();
    assert.deepEqual(actions, ['start', 'reveal']);

    snapshot = revealed;
    render();
    assert.equal(operator.text.textContent, 'Ada\nMei');
    assert.equal(operator.button.disabled, true);
    operator.display(revealed, true, true, 'shuffle');
    assert.equal(operator.text.textContent, 'Ada\nMei');
    operator.display({ ...ready, id: 'next' }, true, true, 'countdown');
    assert.equal(operator.text.hidden, true);
});
