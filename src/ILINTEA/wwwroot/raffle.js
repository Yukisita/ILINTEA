const actionForPhase = { ready: 'start', stopped: 'reveal', revealed: 'next' };
const initialIntervalMs = 125;
const finalIntervalMs = 445;
const revealMoveMs = 420;
const revealFadeMs = 600;

export function isFullShuffle(snapshot, presentation) {
    return !snapshot || snapshot.phase === 'ready' ? presentation === 'shuffle-full' : snapshot.isFullShuffle === true;
}

export function createRaffleDisplay(content, buttonBox, {
    interactive, editable, t, send, notify, onPresentationChange, now = () => performance.now(),
    serverNow = Date.now
}) {
    const text = document.createElement('div');
    text.className = 'text-body';
    const action = document.createElement('button');
    action.type = 'button';
    action.className = 'raffle-button';
    content.append(text);
    buttonBox.append(action);

    let snapshot;
    let connection = false;
    let busy = false;
    let timer;
    let nextDrawTimer;
    let shuffleStartedAt;
    let lastCharacterAt;
    let pendingStop;
    let visible = false;
    let countdownMode = false;
    let fullShuffleMode = false;
    let shuffleNames;
    let nextName = 0;
    let textSample = '';

    function updateButton() {
        const phase = snapshot?.phase;
        action.hidden = !snapshot && !editable;
        action.disabled = !interactive || !connection || busy || !snapshot || phase === 'shuffling' ||
            nextDrawTimer !== undefined;
        action.textContent = t(phase === 'shuffling' ? 'raffle.phase.shuffling'
            : `raffle.${actionForPhase[phase] ?? 'start'}`);
    }

    function animate() {
        timer = undefined;
        const samples = fullShuffleMode ? shuffleNames : snapshot?.characters;
        if (!content.isConnected || !visible || !samples?.length) return;
        const { phase, startsAt, stopsAt, effectiveWinnerCount } = snapshot;
        const time = now();
        let progress = 0;
        if (phase === 'shuffling') {
            const duration = stopsAt - startsAt;
            const elapsed = time - shuffleStartedAt;
            if (duration - elapsed < finalIntervalMs) return;
            progress = elapsed / duration;
        }
        const lines = Array.from({ length: effectiveWinnerCount }, (_, index) => fullShuffleMode
            ? samples[(nextName + index) % samples.length]
            : samples[Math.floor(Math.random() * samples.length)]);
        if (fullShuffleMode) nextName = (nextName + 1) % samples.length;
        text.textContent = lines.join('\n');
        lastCharacterAt = time;
        const interval = initialIntervalMs + (finalIntervalMs - initialIntervalMs) * progress ** 2;
        timer = setTimeout(animate, interval);
    }

    function renderCountdown() {
        clearTimeout(timer);
        timer = undefined;
        const remaining = Math.min(snapshot.stopsAt - snapshot.startsAt, snapshot.stopsAt - serverNow());
        textSample = remaining > 0 ? String(Math.ceil(remaining / 1000)) : t('raffle.reveal');
        if (text.textContent !== textSample) text.textContent = textSample;
        text.hidden = false;
        text.setAttribute('aria-hidden', 'false');
        if (visible && remaining > 0) {
            timer = setTimeout(() => {
                timer = undefined;
                if (content.isConnected) onPresentationChange();
            }, remaining % 1000 || 1000);
        }
    }

    function createSpan(value, className) {
        const span = document.createElement('span');
        span.className = className;
        span.textContent = value;
        return span;
    }

    function showStoppedCharacters(labels) {
        const fragment = document.createDocumentFragment();
        for (const [index, label] of labels.entries()) {
            if (index > 0) fragment.append('\n');
            fragment.append(createSpan(label, 'raffle-stopped-character'));
        }
        text.replaceChildren(fragment);
    }

    function showRevealedNames(names, ranges) {
        const origins = Array.from(text.children, character => ({
            x: character.offsetLeft, y: character.offsetTop, size: character.offsetHeight
        }));
        const hints = [];
        const fragment = document.createDocumentFragment();
        for (const [index, name] of names.entries()) {
            if (index > 0) fragment.append('\n');
            const { start, length } = ranges[index];
            const end = start + length;
            const hint = createSpan(name.slice(start, end), 'raffle-reveal-hint');
            hints.push(hint);
            fragment.append(
                createSpan(name.slice(0, start), 'raffle-reveal-rest'),
                hint,
                createSpan(name.slice(end), 'raffle-reveal-rest'));
        }
        text.replaceChildren(fragment);
        if (origins.length !== hints.length) return;
        return () => {
            text.style.setProperty('--raffle-reveal-delay', `${revealMoveMs}ms`);
            text.style.setProperty('--raffle-reveal-fade', `${revealFadeMs}ms`);
            // The caller fits the full names before we measure their destinations.
            for (const [index, hint] of hints.entries()) {
                const origin = origins[index];
                const x = origin.x - hint.offsetLeft;
                const y = origin.y - hint.offsetTop;
                const scale = origin.size && hint.offsetHeight ? origin.size / hint.offsetHeight : 1;
                hint.animate([
                    { transform: `translate(${x}px, ${y}px) scale(${scale})` },
                    { transform: 'none' }
                ], { duration: revealMoveMs, easing: 'ease-in-out', fill: 'backwards' });
            }
        };
    }

    action.addEventListener('click', async () => {
        if (action.disabled || !visible) return;
        busy = true;
        updateButton();
        try { await send(snapshot.id, actionForPhase[snapshot.phase]); }
        catch (error) { notify(error.message); }
        finally { busy = false; updateButton(); }
    });

    function present(next, show, reducedMotion, countdown, fullShuffle, names) {
        const stateChanged = next?.id !== snapshot?.id;
        const shuffleChanged = fullShuffle !== fullShuffleMode || names !== shuffleNames;
        const changed = stateChanged || show !== visible || countdown !== countdownMode || shuffleChanged;
        const revealing = visible && show && snapshot?.phase === 'stopped' && next?.phase === 'revealed' &&
            snapshot.drawId === next.drawId;
        const continuing = !countdown && visible && show && !reducedMotion && timer !== undefined &&
            snapshot?.phase === 'ready' && next?.phase === 'shuffling' &&
            snapshot.rosterId === next.rosterId && snapshot.effectiveWinnerCount === next.effectiveWinnerCount &&
            !shuffleChanged;
        if (next?.phase === 'shuffling' && next.id !== snapshot?.id)
            shuffleStartedAt = now() - Math.max(0, serverNow() - next.startsAt);
        if (stateChanged) {
            clearTimeout(nextDrawTimer);
            nextDrawTimer = undefined;
            // A second click on the same button must not clear the just-revealed result.
            if (interactive && next?.phase === 'revealed' && snapshot?.drawId === next.drawId &&
                (snapshot?.phase === 'stopped' || snapshot?.phase === 'shuffling')) {
                nextDrawTimer = setTimeout(() => {
                    nextDrawTimer = undefined;
                    updateButton();
                }, revealMoveMs + revealFadeMs);
            }
        }
        snapshot = next;
        visible = show;
        countdownMode = countdown;
        fullShuffleMode = fullShuffle;
        shuffleNames = names;
        if (shuffleChanged) nextName = 0;
        updateButton();
        let animateReveal;
        if (changed && !continuing) {
            clearTimeout(timer);
            timer = undefined;
            lastCharacterAt = undefined;
            text.style.removeProperty('--raffle-reveal-delay');
            text.style.removeProperty('--raffle-reveal-fade');
            textSample = snapshot?.labels?.join('\n') ?? '';
            if (countdown && snapshot?.phase === 'stopped') textSample = t('raffle.reveal');
            if (!countdown && snapshot && !snapshot.labels)
                textSample = Array(snapshot.effectiveWinnerCount).fill('…').join('\n');
            if (revealing && !reducedMotion && snapshot.hintRanges?.length === snapshot.labels?.length &&
                snapshot.hintRanges?.length > 0) {
                animateReveal = showRevealedNames(snapshot.labels, snapshot.hintRanges);
            } else if (!reducedMotion && snapshot?.phase === 'stopped' && snapshot.labels) {
                showStoppedCharacters(snapshot.labels);
            } else {
                text.textContent = textSample;
            }
            text.hidden = !textSample;
            text.setAttribute('aria-hidden', String(!textSample || (!countdown && !snapshot?.labels)));
            if (show && !countdown && !reducedMotion) animate();
        }
        if (countdown && snapshot?.phase === 'shuffling') renderCountdown();
        return animateReveal;
    }

    return (next, connected, show, presentation, names) => {
        connection = connected;
        const reducedMotion = matchMedia('(prefers-reduced-motion: reduce)').matches;
        const ready = !next || next.phase === 'ready';
        const countdown = ready ? presentation === 'countdown' : next.isCountdown === true;
        const fullShuffle = isFullShuffle(next, presentation);
        const sameDrawStop = !countdown && visible && show && !reducedMotion && snapshot?.phase === 'shuffling' &&
            next?.phase === 'stopped' && snapshot.drawId === next.drawId;
        const hold = sameDrawStop && lastCharacterAt !== undefined ? lastCharacterAt + finalIntervalMs - now() : 0;
        let animateReveal;
        if (hold > 0) {
            if (pendingStop !== next.id) {
                clearTimeout(timer);
                pendingStop = next.id;
                timer = setTimeout(() => {
                    timer = undefined;
                    pendingStop = undefined;
                    if (!content.isConnected) return;
                    present(next, show, reducedMotion, countdown, fullShuffle, names);
                    onPresentationChange();
                }, hold);
            }
            updateButton();
        } else {
            if (pendingStop !== undefined) {
                clearTimeout(timer);
                timer = undefined;
                pendingStop = undefined;
            }
            animateReveal = present(next, show, reducedMotion, countdown, fullShuffle, names);
        }
        return {
            text: textSample,
            hintRanges: text.firstElementChild ? snapshot?.hintRanges : null,
            samples: reducedMotion || countdown ? null : fullShuffle ? names : snapshot?.characters,
            fullShuffle,
            rosterId: snapshot?.rosterId,
            winnerCount: snapshot?.effectiveWinnerCount,
            revealed: snapshot?.phase === 'revealed',
            animateReveal
        };
    };
}
