import { actionForPhase, nextDrawDelayMs } from './raffle.js?v=raffle-admin-1';

export function createRaffleSettings({ $, request, acceptState, t, bindFilePicker, elementIsVisible, confirm, send }) {
    const count = $('raffle-winner-count');
    const presentation = $('raffle-presentation');
    const duration = $('raffle-duration');
    const action = $('raffle-admin-action');
    const previews = new Map();
    const pending = new Set();
    const drawStates = new Map();
    let displayedPreview;
    let selection = null;
    let connected = false;

    function showMessage(id, message = '') {
        const target = $(id);
        if (target.textContent !== message) target.textContent = message;
        target.hidden = !message;
    }

    function isLocked(current) {
        const phase = current?.element.raffle?.phase;
        return phase === 'shuffling' || phase === 'stopped';
    }

    function canEdit(current) {
        return !!current && connected && !pending.has(current.element.id) && !isLocked(current);
    }

    function canOperate(current) {
        const raffle = current?.element.raffle;
        return connected && !!raffle?.id && !!actionForPhase[raffle.phase] &&
            !pending.has(current.element.id) && drawStates.get(current.element.id)?.timer === undefined;
    }

    function trackDrawStates(elements) {
        const active = new Set();
        for (const { id, raffle } of elements) {
            if (!raffle) continue;
            active.add(id);
            const previous = drawStates.get(id);
            if (previous?.raffle.id === raffle.id) continue;
            clearTimeout(previous?.timer);
            const current = { raffle };
            drawStates.set(id, current);
            if (raffle.phase === 'revealed' && raffle.drawId && previous?.raffle.drawId === raffle.drawId &&
                (previous.raffle.phase === 'stopped' || previous.raffle.phase === 'shuffling')) {
                // Keep the same double-click protection as the presenter button.
                current.timer = setTimeout(() => {
                    current.timer = undefined;
                    renderControls();
                }, nextDrawDelayMs);
            }
        }
        for (const [id, current] of drawStates) {
            if (active.has(id)) continue;
            clearTimeout(current.timer);
            drawStates.delete(id);
        }
    }

    function currentPreview(element) {
        const preview = previews.get(element.id);
        return preview?.rosterId === element.raffle?.rosterId ? preview : undefined;
    }

    function renderCandidates(preview) {
        if (preview !== displayedPreview) {
            displayedPreview = preview;
            const list = $('raffle-candidates');
            list.replaceChildren();
            list.scrollTop = 0;
            if (preview) {
                const items = document.createDocumentFragment();
                for (const name of preview.names) {
                    const item = document.createElement('li');
                    const label = document.createElement('span');
                    label.textContent = name;
                    label.title = name;
                    if (preview.counts.get(name) > 1) item.className = 'raffle-duplicate';
                    item.append(label);
                    items.append(item);
                }
                list.append(items);
            }
        }
        $('raffle-review').hidden = !preview;
        if (!preview) return;
        showMessage('raffle-duplicate-count', preview.duplicates ? t('raffle.duplicates', { count: preview.duplicates }) : '');
    }

    function renderControls() {
        if (!selection) return;
        const { element, error } = selection;
        const { raffle } = element;
        const preview = currentPreview(element);
        const name = preview?.fileName;
        const editable = canEdit(selection);
        $('raffle-pick-file').disabled = !editable;
        count.disabled = !editable || !raffle;
        presentation.disabled = !editable;
        duration.disabled = !editable;
        action.disabled = !canOperate(selection);
        action.textContent = t(raffle?.phase === 'shuffling' ? 'raffle.phase.shuffling'
            : `raffle.${actionForPhase[raffle?.phase] ?? 'start'}`);
        if (!selection.busy) {
            presentation.value = element.rafflePresentation ?? 'shuffle';
            duration.value = String(element.raffleDurationSeconds ?? 3);
        }
        showMessage('raffle-config-status', isLocked(selection)
            ? t(raffle.isFullShuffle ? 'raffle.configLockedFull' : 'raffle.configLocked') : '');
        showMessage('raffle-roster-summary', name && raffle
            ? t('raffle.rosterSummary', { name, count: raffle.candidateCount }) : '');
        showMessage('raffle-count-warning', raffle && raffle.winnerCount > raffle.candidateCount
            ? t('raffle.countExceedsCandidates', { count: raffle.effectiveWinnerCount }) : '');
        showMessage('raffle-config-error', error);
        renderCandidates(preview);
    }

    function resetCount(current) {
        count.value = current.element.raffle?.winnerCount ?? 1;
    }

    async function run(current, action) {
        const id = current.element.id;
        pending.add(id);
        current.busy = true;
        current.error = '';
        renderControls();
        try { await action(); }
        catch (error) { current.error = error.message; }
        finally {
            pending.delete(id);
            current.busy = false;
            if (selection === current) {
                resetCount(current);
            }
            renderControls();
        }
    }

    function storePreview(id, rosterId, fileName, names) {
        const counts = new Map();
        for (const name of names) counts.set(name, (counts.get(name) ?? 0) + 1);
        const duplicates = [...counts.values()].filter(occurrences => occurrences > 1).length;
        previews.set(id, { rosterId, fileName, names, counts, duplicates });
    }

    async function loadRosterReview(current, rosterId) {
        current.fileRequestId = rosterId;
        const { id } = current.element;
        try {
            const review = await request(`/api/raffle/${id}/roster-file`);
            if (selection !== current || current.element.raffle?.rosterId !== rosterId ||
                review.rosterId !== rosterId) return;
            if (!currentPreview(current.element))
                storePreview(id, rosterId, review.fileName, review.names);
            renderControls();
        } catch {
            if (current.fileRequestId === rosterId) current.fileRequestId = null;
        }
    }

    bindFilePicker($('raffle-pick-file'), $('raffle-file'), (file, current) => {
        if (selection !== current || !canEdit(current)) return;
        return run(current, async () => {
            const { id, raffle } = current.element;
            const query = raffle ? `?expectedId=${raffle.id}` : '';
            const body = new FormData();
            body.append('file', file);
            const { snapshot, names, fileName } = await request(`/api/raffle/${id}/roster${query}`, {
                method: 'PUT', body
            });
            const rosterId = snapshot.elements.find(element => element.id === id).raffle.rosterId;
            storePreview(id, rosterId, fileName, names);
            acceptState(snapshot);
        });
    }, {
        getTarget: () => selection,
        canOpen: canEdit
    });

    function changeCount() {
        const current = selection;
        if (!canEdit(current) || !current.element.raffle) return;
        const { id, raffle } = current.element;
        const winnerCount = count.valueAsNumber;
        if (winnerCount === raffle.winnerCount) return;
        if (!count.validity.valid) {
            current.error = t('raffle.invalidWinnerCount');
            resetCount(current);
            renderControls();
            return;
        }

        const visible = elementIsVisible(current.element);
        if (visible && !confirm(t('raffle.confirmWinnerCount', { count: winnerCount }))) {
            resetCount(current);
            return;
        }
        void run(current, async () => {
            const query = new URLSearchParams({ winnerCount, expectedId: raffle.id, confirmVisible: visible });
            acceptState(await request(`/api/raffle/${id}/winner-count?${query}`, { method: 'PUT' }));
        });
    }

    count.addEventListener('change', changeCount);
    action.addEventListener('click', () => {
        const current = selection;
        if (!canOperate(current)) return;
        const { id, raffle } = current.element;
        return run(current, () => send(id, raffle.id, actionForPhase[raffle.phase]));
    });
    presentation.addEventListener('change', () => {
        const current = selection;
        if (!current) return;
        const { id, raffle, rafflePresentation } = current.element;
        const value = presentation.value;
        if (!canEdit(current)) {
            renderControls();
            return;
        }
        if (value === (rafflePresentation ?? 'shuffle')) return;
        void run(current, async () => {
            const query = new URLSearchParams({ presentation: value });
            if (raffle) query.set('expectedId', raffle.id);
            acceptState(await request(`/api/raffle/${id}/presentation?${query}`, { method: 'PUT' }));
        });
    });
    duration.addEventListener('change', () => {
        const current = selection;
        if (!canEdit(current)) {
            renderControls();
            return;
        }
        const { id, raffle } = current.element;
        const seconds = duration.value;
        if (seconds === String(current.element.raffleDurationSeconds ?? 3)) return;
        void run(current, async () => {
            const query = new URLSearchParams({ seconds });
            if (raffle) query.set('expectedId', raffle.id);
            acceptState(await request(`/api/raffle/${id}/duration?${query}`, { method: 'PUT' }));
        });
    });
    $('raffle-form').addEventListener('submit', event => {
        event.preventDefault();
        changeCount();
    });

    return {
        render(element, isConnected, elements) {
            connected = isConnected;
            trackDrawStates(elements);
            for (const id of previews.keys()) {
                if (!elements.some(item => item.id === id)) previews.delete(id);
            }
            if (element?.kind !== 'raffle') {
                selection = null;
                renderCandidates(undefined);
                return;
            }
            if (selection?.element.id !== element.id) {
                selection = { element };
                resetCount(selection);
            } else {
                selection.element = element;
                if (!selection.busy && document.activeElement !== count) resetCount(selection);
            }
            const rosterId = element.raffle?.rosterId;
            if (connected && rosterId && selection.fileRequestId !== rosterId && !currentPreview(element))
                void loadRosterReview(selection, rosterId);
            renderControls();
        }
    };
}
