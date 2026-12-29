const $ = id => document.getElementById('scene-' + id);
const pad = n => String(n).padStart(2, '0');
const time = n => [Math.floor(n / 3600), Math.floor(n / 60) % 60, n % 60].map(pad).join(':');

// 現在の値に合わせて step の基準を調整し、1ms単位の入力と100ms刻みの操作を両立する。
export function fadeStepMinimum(seconds) {
    const ms = Math.round(seconds * 1000);
    return seconds === ms / 1000 && ms >= 1 && ms <= 5000
        ? (ms % 100 || 100) / 1000 : 0.001;
}

// Firefox では OS の自動非表示設定に左右されないスライダーを使う。
function bindSceneScrollbar() {
    if (!CSS.supports('selector(input::-moz-range-thumb)')) return;
    const list = $('list');
    const slider = $('scroll');
    const sync = () => { slider.value = list.scrollLeft; };
    slider.oninput = () => { list.scrollLeft = slider.valueAsNumber; };
    list.addEventListener('scroll', sync);
    const resize = new ResizeObserver(() => {
        const width = list.clientWidth;
        if (!width) return;
        const max = list.scrollWidth - width;
        slider.disabled = max === 0;
        slider.max = Math.max(1, max);
        slider.style.setProperty('--thumb-width', Math.max(44, width * width / list.scrollWidth) + 'px');
        sync();
    });
    resize.observe(list);
    resize.observe($('track'));
    resize.observe($('actions'));
}

function appendSceneElements(stage, ids, nodes) {
    for (const id of ids) {
        const original = nodes.get(id);
        if (!original) continue;
        const copy = original.cloneNode(true);
        copy.hidden = false;
        copy.classList.remove('selected', 'off-air');
        copy.querySelectorAll('.resize-handle').forEach(handle => handle.remove());
        stage.append(copy);
    }
}

// 背景を含む切替前の画面を一枚のレイヤーとして合成し、要素の重なり順に依存せずフェードする。
export function prepareSceneFade(previous, snapshot, stage, output) {
    const next = snapshot.scenes;
    if (previous && next && previous.backgroundOnly === next.backgroundOnly
        && (next.backgroundOnly || previous.items[previous.current].id === next.items[next.current].id)
        && previous.fadeUntil === next.fadeUntil) return;

    const old = stage.querySelector('.scene-fade');
    const remaining = next?.fadeUntil - snapshot.serverTime;
    // 初回表示・再接続時は切替前の映像がないため、編集中の要素から復元しない。
    if (!previous || !next?.fadeMs || !(remaining > 0)) {
        old?.remove();
        return;
    }

    const layer = document.createElement('div');
    layer.className = 'scene-fade';
    layer.inert = true;
    for (const node of output.values()) {
        if (!node.hidden) layer.append(node.cloneNode(true));
    }
    // 連続切替でも先行するフェードは元の終了時刻に取り除く。
    if (old) layer.append(old);
    return () => {
        stage.append(layer);
        const animation = layer.animate([{ opacity: Math.min(1, remaining / next.fadeMs) }, { opacity: 0 }],
            { duration: remaining, fill: 'forwards' });
        animation.onfinish = () => layer.remove();
    };
}

export function createScenes({ t, send, notify, redraw, now }) {
    let progress, selected, connected, busy = false, editing, total;
    let editingNext, editingTransition;
    let lastList, lockedUntil = 0;
    const label = key => t('scene.' + key);
    const live = () => progress.items[progress.current];
    const onAir = item => !progress.backgroundOnly && item.id === live().id;
    const defaultName = item => t('scene.default', { n: progress.items.findIndex(s => s.id === item.id) + 1 });
    const name = item => item.name || defaultName(item);
    const describe = item => item.mode === 'delay' ? t('scene.seconds', { n: item.seconds })
        : item.mode === 'time' ? time(item.seconds) : label('manual');

    bindSceneScrollbar();

    function controls() {
        if (!progress) return;
        const blocked = !connected || busy;
        const locked = blocked || performance.now() < lockedUntil;
        $('add').disabled = blocked || progress.items.length >= 100;
        $('toggle-background').disabled = locked;
        $('toggle-background').setAttribute('aria-pressed', String(progress.backgroundOnly));
        $('go').disabled = locked || (progress.backgroundOnly && progress.current === progress.items.length - 1);
        $('back').disabled = locked || !progress.current;
        $('jump').disabled = locked || selected.id === live().id;
        $('jump').title = label('jump') + ' · ' + name(selected);
        $('track').inert = blocked;
        $('save').disabled = blocked;
        $('delete').disabled = blocked || editing?.id === live().id;
        for (const [button, source] of [[$('copy'), editing], [$('duplicate'), selected], [$('duplicate-last'), progress.items.at(-1)]]) {
            const full = total + (source?.elements.length || 0) > 20;
            button.disabled = $('add').disabled || !source || full;
            button.title = label(full ? 'copyFull' : 'copyHint');
        }
    }

    function tick() {
        if (!progress) return;
        const { dueAt, missed } = progress;
        const remaining = Math.max(0, dueAt - now());
        const status = missed ? label('missed') : dueAt
            ? t('scene.remaining', { value: time(Math.ceil(remaining / 1000)) }) : '';
        if ($('time').textContent !== status) $('time').textContent = status;
        $('time').classList.toggle('missed', missed);
        if (dueAt && live().mode === 'delay')
            $('track').style.setProperty('--elapsed', (100 - remaining / (10 * live().seconds)) + '%');
        if (lockedUntil && performance.now() >= lockedUntil) {
            lockedUntil = 0;
            controls();
        }
    }

    function select(item) {
        selected = item;
        redraw();
    }

    const advanceDialog = $('advance-dialog');
    let pausedVersion;
    function finishAdvance(action) {
        advanceDialog.close();
        if (connected && pausedVersion === progress.version) command(action);
        else notify(label('error'));
    }
    $('stop').onclick = () => finishAdvance('stop');
    $('resume').onclick = () => finishAdvance('resume');
    advanceDialog.oncancel = event => {
        event.preventDefault();
        finishAdvance('stop');
    };

    async function command(action, item = live(), options = {}) {
        if (!connected || busy) return;
        const appending = action === 'add' || action === 'copy';
        const needsConfirmation = appending && progress.current === progress.items.length - 1 && progress.dueAt != null;
        busy = true;
        controls();
        try {
            const result = await send({ action, id: item.id, version: progress.version, ...options });
            $('dialog').close();
            if (appending) {
                const added = progress.items.find(scene => scene.id === result.items.at(-1).id);
                if (added) select(added);
                if (needsConfirmation && connected && progress.version === result.version) {
                    pausedVersion = result.version;
                    advanceDialog.showModal();
                    $('stop').focus();
                }
            }
        } catch (error) {
            $('dialog').close();
            notify(error.status === 409 ? label('error') : error.message);
        } finally {
            busy = false;
            controls();
        }
    }

    function route(item, next) {
        return t('scene.outgoing', { name: name(item) }) + ' → ' + (next ? name(next) : label('background'));
    }

    function edit(item, transition = false) {
        editing = item;
        editingTransition = transition;
        editingNext = transition ? progress.items[progress.items.findIndex(scene => scene.id === item.id) + 1] : null;
        $('name').parentElement.hidden = $('name').disabled = transition;
        $('copy').hidden = $('delete').hidden = transition;
        $('form').querySelector('.scene-fields').hidden = !transition;
        $('route').hidden = !transition;
        $('route').textContent = transition ? route(item, editingNext) : '';
        $('dialog').setAttribute('aria-labelledby', transition ? 'scene-route' : 'scene-label');
        $('name').value = name(item);
        $('mode').value = item.mode;
        $('delay').value = item.mode === 'delay' ? item.seconds : 10;
        $('at').value = item.mode === 'time' ? time(item.seconds) : '19:00:00';
        $('effect').value = item.fadeMs ? 'Fade' : 'Cut';
        $('fade').value = (item.fadeMs || 500) / 1000;
        syncFadeStep();
        fields();
        controls();
        $('dialog').showModal();
        if (transition) $('mode').focus();
        else $('name').select();
    }

    function fields() {
        $('mode').disabled = $('effect').disabled = !editingTransition;
        for (const [key, mode] of [['delay', 'delay'], ['at', 'time']]) {
            $(key).hidden = $('mode').value !== mode;
            $(key).disabled = !editingTransition || $(key).hidden;
        }
        $('duration').hidden = $('effect').value === 'Cut';
        $('fade').disabled = !editingTransition || $('duration').hidden;
    }

    function syncFadeStep() {
        $('fade').min = fadeStepMinimum($('fade').valueAsNumber);
    }

    $('mode').onchange = $('effect').onchange = fields;
    $('fade').oninput = syncFadeStep;
    $('cancel').onclick = () => $('dialog').close();
    $('duplicate').onclick = () => command('copy', selected);
    $('duplicate-last').onclick = () => command('copy', progress.items.at(-1));
    $('add').onclick = () => command('add');
    $('copy').onclick = () => command('copy', editing);
    function remove(item) {
        if (item.id !== live().id && confirm(t('scene.confirm', { name: name(item) })))
            command('remove', item);
    }
    $('delete').onclick = () => remove(editing);
    $('jump').onclick = () => command('jump', selected);
    $('form').onsubmit = event => {
        event.preventDefault();
        if (!editingTransition) {
            const name = $('name').value.trim();
            command('edit', editing, {
                name: name === defaultName(editing) ? '' : name,
                mode: editing.mode, seconds: editing.seconds, fadeMs: editing.fadeMs
            });
            return;
        }
        const mode = $('mode').value;
        command('edit', editing, {
            nextId: editingNext?.id,
            name: editing.name, mode,
            seconds: mode === 'time' ? $('at').valueAsNumber / 1000 : mode === 'delay' ? +$('delay').value : 0,
            fadeMs: $('fade').disabled ? 0 : Math.round(1000 * $('fade').value)
        });
    };
    $('toggle').onclick = () => {
        $('list').hidden = !$('list').hidden;
        $('toggle').setAttribute('aria-expanded', String(!$('list').hidden));
        redraw();
    };
    $('toggle-background').onclick = () => command(progress.backgroundOnly ? 'foreground' : 'background');
    $('go').onclick = () => command('next');
    $('back').onclick = () => command('previous');
    document.addEventListener('keydown', event => {
        if (event.key !== 'Enter' || !event.altKey || event.ctrlKey || event.metaKey || event.shiftKey
            || event.isComposing || document.querySelector('dialog[open]')) return;
        event.preventDefault();
        if (!event.repeat) $('go').click();
    });

    function segment(item, i) {
        const box = document.createElement('div');
        box.className = 'scene-segment';
        box.classList.toggle('on-air', onAir(item));
        box.classList.toggle('resume-target', progress.backgroundOnly && item.id === live().id);
        box.classList.toggle('chosen', selected.id === item.id);
        box.classList.toggle('timed', item.mode === 'delay' && !!progress.dueAt);
        const pick = document.createElement('button');
        pick.className = 'scene-pick';
        pick.setAttribute('aria-pressed', String(selected.id === item.id));
        const title = document.createElement('strong');
        title.textContent = pad(i + 1) + '  ' + name(item);
        title.title = title.textContent;
        const thumbnail = document.createElement('span');
        thumbnail.className = 'scene-thumbnail';
        thumbnail.inert = true;
        thumbnail.setAttribute('aria-hidden', 'true');
        pick.append(title, thumbnail);
        pick.onclick = () => select(item);
        const settings = document.createElement('button');
        settings.className = 'scene-edit';
        settings.textContent = '✎';
        settings.title = label('edit') + ' · ' + name(item);
        settings.setAttribute('aria-label', settings.title);
        settings.onclick = () => edit(item);
        const card = document.createElement('div');
        card.className = 'scene-card';
        const removeButton = document.createElement('button');
        removeButton.className = 'scene-remove';
        removeButton.textContent = '×';
        removeButton.title = label('remove') + ' · ' + name(item);
        removeButton.setAttribute('aria-label', removeButton.title);
        removeButton.disabled = item.id === live().id;
        removeButton.onclick = () => remove(item);
        card.append(pick, settings, removeButton);
        box.append(card);
        const next = progress.items[i + 1];
        const transition = document.createElement('button');
        transition.className = 'scene-transition';
        transition.title = route(item, next);
        const arrow = document.createElement('span');
        arrow.textContent = '⟶';
        const effect = document.createElement('strong');
        effect.textContent = item.fadeMs ? 'Fade ' + item.fadeMs / 1000 + 's' : 'Cut';
        transition.append(describe(item), arrow, effect);
        transition.onclick = () => edit(item, true);
        box.append(transition);
        return box;
    }

    function renderTrack() {
        const key = [progress.version, selected.id, label('title')].join('/');
        if (key !== lastList) {
            lastList = key;
            $('track').replaceChildren(...progress.items.map(segment));
            const list = $('list');
            const chosen = $('track').querySelector('.chosen');
            if (chosen === $('track').lastElementChild) list.scrollLeft = list.scrollWidth;
            else chosen.scrollIntoView({ block: 'nearest', inline: 'nearest' });
        }
    }

    function render(state, enabled) {
        if (!state.scenes) return;
        const before = progress && live();
        const wasBackground = progress?.backgroundOnly;
        progress = state.scenes;
        connected = enabled;
        if (advanceDialog.open && (!connected || pausedVersion !== progress.version)) {
            advanceDialog.close();
            notify(label('error'));
        }
        total = state.elements.length;
        const changed = before && (before.id !== live().id || wasBackground !== progress.backgroundOnly);
        if (changed) lockedUntil = performance.now() + 450;
        // 本番を選択中なら切替に追従し、別シーンを編集中なら選択を維持する。
        const followLive = changed && selected?.id === before.id;
        selected = followLive ? live() : progress.items.find(item => item.id === selected?.id) ?? live();
        if ($('dialog').open && !busy) {
            const latest = progress.items.find(item => item.id === editing.id);
            const next = progress.items[progress.items.indexOf(latest) + 1];
            if (editingTransition && (!latest || next?.id !== editingNext?.id)) {
                $('dialog').close();
                notify(label('routeChanged'));
            } else if (!latest || JSON.stringify(latest) !== JSON.stringify(editing)) {
                $('dialog').close();
                notify(label('error'));
            } else {
                editing = latest;
                if (editingTransition) $('route').textContent = route(latest, next);
            }
        }
        $('toggle').title = label('memory');
        $('toggle').textContent = ($('list').hidden ? '▸ ' : '▾ ') + label('title');
        $('owner').textContent = t('scene.elementsTitle', { name: name(selected) });
        $('owner').title = name(selected);
        $('preview').textContent = name(selected);
        $('program').textContent = progress.backgroundOnly ? label('background') : name(live());
        $('background').style.backgroundColor = state.canvas?.backgroundColor ?? '#000000';
        $('background').classList.toggle('on-air', progress.backgroundOnly);
        renderTrack();
        controls();
        tick();
    }

    // 編集用のハンドルやイベントを含めず、各シーンの配置を縮小表示する。
    function thumbnails(canvas, nodes) {
        if (!progress || !canvas || $('list').hidden) return;
        const scale = Math.min(190 / canvas.width, 138 / canvas.height);
        for (const [index, item] of progress.items.entries()) {
            const host = $('track').children[index].querySelector('.scene-thumbnail');
            const stage = document.createElement('span');
            stage.className = 'stage';
            Object.assign(stage.style, {
                width: canvas.width + 'px', height: canvas.height + 'px',
                backgroundColor: canvas.backgroundColor,
                transform: 'scale(' + scale + ') translate(-50%, -50%)'
            });
            appendSceneElements(stage, item.elements, nodes);
            host.replaceChildren(stage);
        }
    }

    return {
        render, tick, thumbnails,
        id: () => selected?.id,
        isLive: () => !!selected && onAir(selected),
        includes: element => selected?.elements.includes(element.id) ?? true
    };
}
