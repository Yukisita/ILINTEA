import { initializeI18n, changeLanguage, t, locale, hasTranslation, withLanguage } from '/i18n.js?v=font-weight-1';
import { createScenes, prepareSceneFade } from '/scenes.js?v=fade-input-1';
import { createEditSync } from '/edit-sync.js?v=20261014-await-edits';
import { bindFilePicker } from '/file-picker.js?v=20261013';
import { canDecodeImage } from '/image-validation.js?v=20261029';
import { connectBoardEvents } from '/board-connection.js?v=20261028-websocket';
import { getAlarmState } from '/alarm-state.js?v=server-display-1';
import { displayIsWaiting as isWaiting, elementIsVisible as isVisible } from '/display-state.js?v=server-display-1';
import { preventSamePageNavigation } from '/navigation.js?v=20261026';
import { createClockFormatter } from '/clock-format.js?v=20261109-auto-fit';
import { createAutoFitter } from '/auto-fit.js?v=font-weight-1';
import { parseWeightRange, supportsWeight, weightOptions } from '/font-weight.js?v=font-weight-1';
import { createRaffleDisplay } from '/raffle.js?v=raffle-admin-2';
import { createRaffleSettings } from '/raffle-settings.js?v=raffle-admin-2';

await initializeI18n();
preventSamePageNavigation(document.querySelectorAll('.brand, .mode-tabs a'));

const $ = (id) => document.getElementById(id);
const viewer = location.pathname.startsWith('/view');
document.body.classList.toggle('viewer', viewer);
if (viewer) document.querySelector('.preview-monitor').setAttribute('aria-label', t('monitor.viewerLabel'));
$(viewer ? 'view-tab' : 'edit-tab').classList.add('active');
$(viewer ? 'view-tab' : 'edit-tab').setAttribute('aria-current', 'page');
document.title = t('page.title', { mode: t(viewer ? 'navigation.view' : 'navigation.edit') });

let state = { revision: -1, elements: [] };
let selectedId = null;
let selectedRaffleButton = false;
let connected = false;
let serverOffset = 0;
let stageScale = 1;
let gesture = null;
let noticeTimer;
let alarmSaving = false;
let alarmFormDirty = false;
let shownAlarmId = null;
let scriptBusy = false;
let scriptLoadingId = null;
let imageBusy = false;
let displayBusy = false;
let visibilityPendingId = null;
let canvasSaving = false;
let renderedRatio;
let orderBusy = false;
let addBusy = false;
let settingsBusy = false;
let highlightBusy = false;
const minWidth = Number($('width').min);
const minHeight = Number($('height').min);
const canvasWidth = () => state.canvas.width;
const canvasHeight = () => state.canvas.height;
const editSync = createEditSync({
    sendPatch: (id, patch) => requestJson(`/api/elements/${id}`, 'PATCH', patch),
    isConnected: () => connected,
    onChange: () => render(),
    onError: error => notify(error.message)
});
const nodes = new Map();
const programNodes = new Map();
const scriptLimits = new Map();
const programScriptLimits = new Map();
const autoFitter = createAutoFitter();
const raffleDisplays = new WeakMap();
const raffleNames = new Map();
const raffleSettings = viewer ? null : createRaffleSettings({ $, request, acceptState, t, bindFilePicker,
    send: (elementId, id, action) => sendRaffleAction(elementId, id, action, true),
    elementIsVisible, confirm: message => window.confirm(message) });
const kinds = { text: 'kind.text', clock: 'kind.clock', image: 'kind.image', script: 'kind.script',
    alarm: 'kind.alarm', raffle: 'kind.raffle' };
const scenes = viewer ? null : createScenes({
    t, notify, redraw: render, now: () => Date.now() + serverOffset,
    send: async command => {
        if (!await flushEdits()) throw new Error(t('errors.request'));
        const snapshot = await requestJson('/api/scenes', 'POST', command);
        acceptState(snapshot);
        return snapshot.scenes;
    }
});
const autoFitKinds = ['text', 'clock', 'alarm', 'raffle'];
const raffleButtonFields = { x: 'raffleButtonX', y: 'raffleButtonY', width: 'raffleButtonWidth', height: 'raffleButtonHeight' };
const maxFileBytes = 1024 ** 3;
const fields = { text: 'text', 'countdown-text': 'countdownText', 'font-id': 'fontId', 'font-size': 'fontSize', 'auto-fit': 'autoFit', color: 'color', align: 'align', x: 'x', y: 'y', width: 'width', height: 'height', 'clock-hour-format': 'clockHourFormat', 'clock-show-seconds': 'clockShowSeconds' };
for (const [key, field] of Object.entries(raffleButtonFields)) fields[`raffle-button-${key}`] = field;
let flipX = false;
let flipY = false;
try {
    flipX = localStorage.getItem('prompter.flipX') === 'true';
    flipY = localStorage.getItem('prompter.flipY') === 'true';
} catch { /* Display still works when browser storage is disabled. */ }

if (!viewer) {
    for (const group of document.querySelectorAll('.property-editor details')) {
        const key = `prompter.settings.${group.id}.open`;
        try {
            const saved = localStorage.getItem(key);
            if (saved !== null) group.open = saved === 'true';
        } catch { /* 保存できない環境では初期状態を使用する。 */ }
        group.addEventListener('toggle', () => {
            try {
                localStorage.setItem(key, String(group.open));
            } catch { /* 保存できなくても開閉は可能。 */ }
        });
    }
}

function notify(message) {
    clearTimeout(noticeTimer);
    $('notice').textContent = message;
    $('notice').hidden = false;
    noticeTimer = setTimeout(() => { $('notice').hidden = true; }, 6500);
}

async function request(path, options = {}) {
    const response = await requestResponse(path, options);
    return response.status === 204 ? null : response.json();
}

function requestJson(path, method, body) {
    return request(path, { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
}

async function requestResponse(path, options = {}) {
    const response = await fetch(path, options);
    if (!response.ok) {
        let message = t('errors.request');
        try {
            const problem = await response.json();
            message = problem.errorKey && hasTranslation(problem.errorKey)
                ? t(problem.errorKey, { line: problem.line ?? '?' }) : problem.error || message;
        } catch { /* Non-JSON server error. */ }
        throw Object.assign(new Error(message), { status: response.status });
    }
    return response;
}

const defaultFont = 'noto-sans-jp';
const fonts = new Map();
let fontRequest = 0;

function updateFontOptions() {
    if (viewer) return;
    const select = $('font-id');
    const fallback = new Option('⚠ ' + (fonts.get(defaultFont)?.label ?? 'system-ui'), '');
    fallback.disabled = true;
    fallback.hidden = true;
    select.replaceChildren(fallback, ...Array.from(fonts, ([id, face]) => new Option(face.label, id)));
    select.disabled = !fonts.size;
}

function elementWeightRange(element) {
    return fonts.get(element.fontId ?? defaultFont)?.weightRange;
}

function elementWeight(element) {
    return supportsWeight(elementWeightRange(element), element.fontWeight) ? element.fontWeight : 0;
}

function renderFontWeightOptions(element) {
    const select = $('font-weight');
    const range = elementWeightRange(element);
    const weights = weightOptions(range, element.fontWeight);
    const key = [locale, ...weights].join(',');
    if (select.dataset.options !== key) {
        select.replaceChildren(new Option(t('properties.fontWeightDefault'), '0'),
            ...weights.map(weight => new Option(String(weight), String(weight))));
        select.dataset.options = key;
    }
    select.disabled = !range;
    select.value = String(elementWeight(element));
}

function missingFont() {
    return state.elements.some(item => item.kind !== 'image' && !fonts.has(item.fontId ?? defaultFont));
}

async function loadFonts() {
    const generation = ++fontRequest;
    let catalog;
    try {
        catalog = await request('/api/fonts');
    } catch {
        if (!viewer) notify(t('properties.missingFont'));
        return;
    }
    if (generation !== fontRequest) return;
    for (const face of fonts.values()) document.fonts.delete(face);
    fonts.clear();
    for (const { id, name, weight } of catalog) {
        const face = new FontFace('ilintea-' + id, 'url("/api/fonts/' + id + '")',
            weight ? { weight } : {});
        face.label = name;
        face.weightRange = parseWeightRange(weight);
        fonts.set(id, face);
        document.fonts.add(face);
        face.loaded.catch(() => {
            if (fonts.get(id) !== face) return;
            document.fonts.delete(face);
            fonts.delete(id);
            updateFontOptions();
            if (!viewer) notify(t('properties.missingFont'));
            autoFitter.clear();
            render();
        });
    }
    updateFontOptions();
    if (!viewer && (!fonts.has(defaultFont) || missingFont())) notify(t('properties.missingFont'));
    // Start loading the default even before a text element is visible.
    fonts.get(defaultFont)?.load().catch(() => {});
}

function elementFont(id) {
    const primary = fonts.get(id);
    const fallback = fonts.get(defaultFont);
    return [primary !== fallback && primary?.family, fallback?.family, 'system-ui', 'sans-serif']
        .filter(Boolean).join(', ');
}

function clampLayout(layout) {
    layout.width = Math.max(minWidth, Math.min(canvasWidth(), layout.width));
    layout.height = Math.max(minHeight, Math.min(canvasHeight(), layout.height));
    layout.x = Math.max(0, Math.min(canvasWidth() - layout.width, layout.x));
    layout.y = Math.max(0, Math.min(canvasHeight() - layout.height, layout.y));
    return layout;
}

function effectiveElement(element) {
    const patch = editSync.patchFor(element.id);
    const result = { ...element, ...patch };
    if (patch.visible !== undefined) result.displaySchedule = null;
    if (patch.visible === false) result.alarmSchedule = null;
    if (element.raffleButton) {
        const button = element.raffleButton;
        const position = Object.fromEntries(Object.entries(raffleButtonFields)
            .map(([key, field]) => [key, patch[field] ?? button[key]]));
        result.raffleButton = clampLayout({ ...position,
            backgroundColor: patch.raffleButtonBackgroundColor ?? button.backgroundColor,
            padding: patch.raffleButtonPadding ?? button.padding,
            border: patch.raffleButtonBorder ?? button.border });
    }
    return clampLayout(result);
}

function selectedElement() {
    const element = state.elements.find((item) => item.id === selectedId);
    return element ? effectiveElement(element) : null;
}

function elementActionBusy(id) {
    return !connected || settingsBusy || canvasSaving || scriptBusy || gesture?.id === id;
}

function displayActionBusy(id) {
    return displayBusy || elementActionBusy(id);
}

function canvasActionBusy() {
    return !connected || !state.canvas || settingsBusy || canvasSaving || !!gesture;
}

async function flushEdits() {
    return await editSync.flush() && connected;
}

function orderActionBusy() {
    return !connected || settingsBusy || orderBusy || !!gesture || canvasSaving;
}

function queuePatch(id, patch) {
    if (!connected || settingsBusy || canvasSaving || scriptLoadingId === id || !state.elements.some((element) => element.id === id)) return;
    editSync.queue(id, patch);
}

function select(id, button = false) {
    if (id !== selectedId) {
        alarmFormDirty = false;
        shownAlarmId = null;
        document.querySelector('.property-editor').scrollTop = 0;
    }
    if (id !== selectedId && $('property-fields').contains(document.activeElement)) document.activeElement.blur();
    selectedId = id;
    selectedRaffleButton = button;
    render();
}

function createElementNode(element, editable) {
    const node = document.createElement('div');
    node.className = `element element-${element.kind}`;
    node.dataset.id = element.id;
    const content = document.createElement('div');
    content.className = 'element-content';
    node.append(content);
    let raffleButtonBox;
    if (element.kind === 'text') {
        const text = document.createElement('div');
        text.className = 'text-body';
        content.append(text);
    }
    if (element.kind === 'raffle') {
        raffleButtonBox = document.createElement('div');
        raffleButtonBox.className = 'raffle-button-box';
        node.append(raffleButtonBox);
        raffleDisplays.set(node, createRaffleDisplay(content, raffleButtonBox, {
            interactive: viewer, editable, t, notify, onPresentationChange: render,
            serverNow: () => Date.now() + serverOffset,
            send: (id, action) => sendRaffleAction(element.id, id, action)
        }));
    }
    if (element.kind === 'script') {
        const script = document.createElement('div');
        script.className = 'script-text';
        content.append(script);
    }
    if (element.kind === 'alarm') {
        const timer = document.createElement('div');
        timer.className = 'alarm-remaining';
        timer.setAttribute('role', 'timer');
        const message = document.createElement('div');
        message.className = 'alarm-message';
        content.append(timer, message);
    }
    if (element.kind === 'image') {
        const image = document.createElement('img');
        image.src = element.imageUrl;
        image.alt = t('image.alt');
        image.setAttribute('data-i18n-alt', 'image.alt');
        content.append(image);
    }
    if (editable) {
        const handle = document.createElement('button');
        handle.className = 'resize-handle';
        handle.title = t('resize.title');
        handle.setAttribute('data-i18n-title', 'resize.title');
        handle.setAttribute('aria-label', t('resize.label'));
        handle.setAttribute('data-i18n-aria-label', 'resize.label');
        if (raffleButtonBox) raffleButtonBox.append(handle.cloneNode(true));
        node.append(handle);
        node.addEventListener('pointerdown', startGesture);
        node.addEventListener('pointermove', moveGesture);
        node.addEventListener('pointerup', endGesture);
        node.addEventListener('pointercancel', endGesture);
        node.addEventListener('lostpointercapture', endGesture);
    }
    return node;
}

// 既存の余白と透明な枠を残し、追加分が外形サイズを超えないようにする。
function applyPadding(node, layout, baseX = 0, baseY = 0, border = 0) {
    const { top = 0, bottom = 0, left = 0, right = 0 } = layout.padding ?? {};
    const width = layout.width - 2 * (baseX + border);
    const height = layout.height - 2 * (baseY + border);
    const x = Math.min(left, width);
    const y = Math.min(top, height);
    node.style.padding = [
        baseY + y, baseX + Math.min(right, width - x),
        baseY + Math.min(bottom, height - y), baseX + x
    ].map(value => `${value}px`).join(' ');
    return { width: Math.max(0, width - left - right), height: Math.max(0, height - top - bottom) };
}

function applyBorder(node, border) {
    node.style.setProperty('--frame-width', border?.enabled ? `${border.width}px` : '0px');
    node.style.setProperty('--frame-color', border?.color ?? 'transparent');
}

function scriptScrollLimit(node) {
    const viewport = node.firstElementChild;
    return Math.max(0, viewport.firstElementChild.scrollHeight - viewport.clientHeight);
}

function renderElement(node, element, editable, limits, layer) {
    const visible = elementIsVisible(element);
    const preview = editable ? scenes.includes(element) : null;
    node.hidden = editable ? preview === false : !visible;
    node.classList.toggle('off-air', editable && !previewVisible(element));
    node.dataset.previewState = displayIsWaiting(element) ? t('state.scheduled') : t('state.hidden');
    node.style.left = `${element.x}px`;
    node.style.top = `${element.y}px`;
    node.style.zIndex = layer;
    node.style.width = `${element.width}px`;
    node.style.height = `${element.height}px`;
    node.style.color = element.color;
    if (element.kind !== 'image') {
        node.style.fontFamily = elementFont(element.fontId);
        const weight = elementWeight(element);
        node.style.setProperty('--element-font-weight', weight ? String(weight) : '');
    }
    node.style.setProperty('--element-background-color', element.backgroundColor ?? 'transparent');
    applyBorder(node, element.border);
    if (element.kind === 'alarm') applyPadding(node, element, 27, 0, 6);
    else applyPadding(node, element);
    node.style.textAlign = element.align;
    const selected = editable && element.id === selectedId;
    const buttonSelected = selected && element.kind === 'raffle' && selectedRaffleButton;
    node.classList.toggle('selected', selected && !buttonSelected);
    if (element.raffleButton) {
        const box = node.querySelector('.raffle-button-box');
        const button = element.raffleButton;
        applyBorder(box, button.border);
        const inner = applyPadding(box.querySelector('.raffle-button'), button, 6, 6, 2);
        // 従来のボタン文字サイズ計算では、標準の余白と枠を含める。
        const fontSize = Math.max(18, Math.min((inner.width + 16) / 5.5, (inner.height + 16) * .46, 180));
        box.style.left = `${button.x - element.x}px`;
        box.style.top = `${button.y - element.y}px`;
        box.style.width = `${button.width}px`;
        box.style.height = `${button.height}px`;
        box.style.setProperty('--raffle-button-background', button.backgroundColor ?? 'transparent');
        box.style.setProperty('--raffle-button-font-size', `${Math.min(fontSize, inner.width, inner.height / 1.15)}px`);
        box.classList.toggle('raffle-button-selected', buttonSelected);
        if (editable) box.lastElementChild.hidden = !buttonSelected;
    }
    if (element.kind === 'text') node.firstElementChild.firstElementChild.textContent = element.text;
    if (element.kind === 'image') {
        const image = node.firstElementChild.firstElementChild;
        if (image.getAttribute('src') !== element.imageUrl) image.src = element.imageUrl;
    }
    if (element.kind === 'alarm') renderAlarmElement(node, element, editable);
    else if (element.kind === 'raffle') renderRaffleElement(node, element);
    else autoFitter.fit(node, element, { locale });
    if (element.kind === 'script') {
        const script = node.firstElementChild.firstElementChild;
        if (script.textContent !== element.text) script.textContent = element.text;
        if (!node.hidden) limits.set(element.id, scriptScrollLimit(node));
    }
    if (editable) node.lastElementChild.hidden = !selected || buttonSelected;
}

function render() {
    scenes?.render(state, connected && !settingsBusy && !visibilityPendingId);
    renderConnectionStatus();
    raffleSettings?.render(selectedElement(), connected, state.elements);
    resizeStage();
    if (!viewer) renderSettingsControls();
    if (!viewer) renderCanvasControls();
    const liveIds = new Set(state.elements.map((element) => element.id));
    for (const id of raffleNames.keys()) {
        if (!liveIds.has(id)) raffleNames.delete(id);
    }
    if (selectedId && (!liveIds.has(selectedId) || !scenes.includes({ id: selectedId }))) {
        selectedId = null;
        selectedRaffleButton = false;
        alarmFormDirty = false;
        shownAlarmId = null;
    }
    for (const collection of [nodes, programNodes]) {
        for (const [id, node] of collection) {
            if (!liveIds.has(id)) {
                node.remove();
                collection.delete(id);
                scriptLimits.delete(id);
                programScriptLimits.delete(id);
                editSync.discard(id);
            }
        }
    }
    for (const [index, original] of state.elements.entries()) {
        const layer = String(state.elements.length - index);
        const element = effectiveElement(original);
        if (!nodes.has(element.id)) {
            const node = createElementNode(element, !viewer);
            nodes.set(element.id, node);
            $('stage').append(node);
        }
        renderElement(nodes.get(element.id), element, !viewer, scriptLimits, layer);
        if (!viewer) {
            if (!programNodes.has(original.id)) {
                const node = createElementNode(original, false);
                programNodes.set(original.id, node);
                $('program-stage').append(node);
            }
            // Program uses the shared state, just like the viewer, rather than unsent edits.
            renderElement(programNodes.get(original.id), original, false, programScriptLimits, layer);
        }
    }
    updateClocks();
    scenes?.thumbnails(state.canvas, nodes);
    if (!viewer) {
        renderList();
        renderProperties();
    }
}

function renderList() {
    const members = state.elements.filter(scenes.includes);
    $('element-count').textContent = t('scene.count', { n: members.length });
    $('element-count').title = t('scene.total', { n: state.elements.length });
    const fragment = document.createDocumentFragment();
    for (const [index, original] of members.entries()) {
        const element = effectiveElement(original);
        const row = document.createElement('div');
        row.className = `element-row${element.id === selectedId ? ' active' : ''}`;
        const button = document.createElement('button');
        button.className = 'element-select';
        button.type = 'button';
        button.setAttribute('aria-pressed', String(element.id === selectedId));
        const label = document.createElement('span');
        label.textContent = ['text', 'script', 'alarm'].includes(element.kind)
            ? t('elements.rowWithText', { kind: t(kinds[element.kind]), text: element.text.split('\n')[0] || t('elements.emptyText') }) : t(kinds[element.kind]);
        const visibility = document.createElement('small');
        const alarmPhase = element.kind === 'alarm' ? getAlarmState(element, Date.now() + serverOffset).phase : null;
        visibility.textContent = !scenes.isLive() ? t(element.kind === 'alarm' ? 'scene.alarm' : element.showOnEntry ? 'state.visible' : 'state.hidden')
            : t(alarmPhase === 'counting' ? 'state.countdown' : alarmPhase === 'finished' ? 'state.finished'
            : displayIsWaiting(element) ? 'state.scheduled' : elementIsVisible(element) ? 'state.visible' : 'state.hidden');
        button.append(label, visibility);
        button.addEventListener('click', () => select(element.id));
        row.append(button);
        const order = document.createElement('div');
        order.className = 'layer-controls';
        for (const [offset, symbol, key] of [[-1, '↑', 'elements.moveUp'], [1, '↓', 'elements.moveDown']]) {
            const move = document.createElement('button');
            move.type = 'button';
            move.textContent = symbol;
            move.title = t(key);
            move.setAttribute('aria-label', t(key));
            move.disabled = orderActionBusy()
                || (offset < 0 ? index === 0 : index === members.length - 1);
            move.addEventListener('click', () => moveElement(element.id, offset));
            order.append(move);
        }
        row.append(order);
        fragment.append(row);
    }
    $('element-list').replaceChildren(fragment);
}

async function moveElement(id, offset) {
    if (orderActionBusy()) return;
    orderBusy = true;
    renderList();
    try {
        const snapshot = await requestJson(`/api/elements/${id}/order`, 'POST', { offset });
        acceptState(snapshot);
    } catch (error) { notify(error.message); }
    finally { orderBusy = false; renderList(); }
}

function renderPositionLimits(layout, prefix = '') {
    $(`${prefix}x`).max = canvasWidth() - layout.width;
    $(`${prefix}y`).max = canvasHeight() - layout.height;
    $(`${prefix}width`).max = canvasWidth();
    $(`${prefix}height`).max = canvasHeight();
}

function raffleButtonPatch(layout) {
    return Object.fromEntries(Object.entries(raffleButtonFields)
        .filter(([key]) => Object.hasOwn(layout, key))
        .map(([key, field]) => [field, layout[key]]));
}

function renderBackgroundColor(prefix, value = 'transparent') {
    const input = $(`${prefix}-background-color`);
    const transparent = value === 'transparent';
    $(`${prefix}-background-mode`).value = transparent ? 'transparent' : 'custom';
    input.hidden = transparent;
    if (document.activeElement !== input) input.value = transparent ? input.defaultValue : value;
}

function bindBackgroundColor(prefix, property) {
    const input = $(`${prefix}-background-color`);
    $(`${prefix}-background-mode`).addEventListener('change', (event) => {
        if (!selectedId) return;
        queuePatch(selectedId, { [property]: event.target.value === 'transparent' ? 'transparent' : input.value });
    });
    input.addEventListener('input', () => {
        if (selectedId) queuePatch(selectedId, { [property]: input.value });
    });
    input.addEventListener('blur', () => setTimeout(renderProperties, 0));
}

const paddingSides = ['top', 'bottom', 'left', 'right'];

function renderPadding(prefix, padding) {
    for (const side of paddingSides) {
        const input = $(`${prefix}-padding-${side}`);
        if (document.activeElement !== input) input.value = padding?.[side] ?? 0;
    }
}

function bindPadding(prefix, property) {
    for (const side of paddingSides) {
        const input = $(`${prefix}-padding-${side}`);
        input.addEventListener('change', () => {
            const element = selectedElement();
            const target = prefix === 'element' ? element : element?.raffleButton;
            if (!target || !input.reportValidity()) return;
            queuePatch(element.id, { [property]: { ...target.padding, [side]: input.valueAsNumber } });
        });
        input.addEventListener('blur', () => setTimeout(renderProperties, 0));
    }
}

function renderBorder(prefix, border) {
    const color = $(`${prefix}-border-color`);
    const width = $(`${prefix}-border-width`);
    $(`${prefix}-border-mode`).value = border.enabled ? 'custom' : 'none';
    color.hidden = width.parentElement.hidden = !border.enabled;
    if (document.activeElement !== color) color.value = border.color;
    if (document.activeElement !== width) width.value = border.width;
}

function bindBorder(prefix, property) {
    const mode = $(`${prefix}-border-mode`);
    const color = $(`${prefix}-border-color`);
    const width = $(`${prefix}-border-width`);
    function update(change) {
        const element = selectedElement();
        const border = prefix === 'element' ? element?.border : element?.raffleButton?.border;
        if (border) queuePatch(element.id, { [property]: { ...border, ...change } });
    }
    mode.addEventListener('change', () => update({ enabled: mode.value === 'custom' }));
    color.addEventListener('input', () => update({ color: color.value }));
    width.addEventListener('change', () => {
        if (width.reportValidity()) update({ width: width.valueAsNumber });
    });
    for (const input of [color, width]) input.addEventListener('blur', () => setTimeout(renderProperties, 0));
}

function renderProperties() {
    const element = selectedElement();
    $('property-fields').hidden = !element;
    $('property-fields').disabled = !connected || settingsBusy || canvasSaving || element?.id === scriptLoadingId;
    $('selection-empty').hidden = !!element;
    $('property-title').textContent = element ? t('properties.kindTitle', { kind: t(kinds[element.kind]) }) : t('properties.title');
    if (!element) return;
    const button = element.raffleButton;
    $('raffle-result-title').hidden = !button;
    $('raffle-button-settings').hidden = !button;
    renderPositionLimits(element);
    if (button) renderPositionLimits(button, 'raffle-button-');
    const values = button ? { ...element, ...raffleButtonPatch(button) } : element;
    $('text-fields').hidden = !['text', 'script', 'alarm'].includes(element.kind);
    $('alarm-message-fields').hidden = element.kind !== 'alarm';
    $('text-label').textContent = element.kind === 'alarm' ? t('alarm.finishedMessage') : t('properties.text');
    if (element.kind === 'script') $('text').removeAttribute('maxlength');
    else $('text').maxLength = 4000;
    $('script-fields').hidden = element.kind !== 'script';
    $('script-file-fields').hidden = element.kind !== 'script';
    $('image-fields').hidden = element.kind !== 'image';
    $('raffle-fields').hidden = element.kind !== 'raffle';
    $('clock-settings').hidden = element.kind !== 'clock';
    $('replace-image').disabled = !connected || settingsBusy || imageBusy;
    $('type-fields').hidden = element.kind === 'image';
    renderBackgroundColor('element', element.backgroundColor);
    renderPadding('element', element.padding);
    renderBorder('element', element.border);
    if (button) {
        renderBackgroundColor('raffle-button', button.backgroundColor);
        renderPadding('raffle-button', button.padding);
        renderBorder('raffle-button', button.border);
    }
    $('auto-fit-field').hidden = !autoFitKinds.includes(element.kind);
    $('font-size').disabled = element.autoFit === true && autoFitKinds.includes(element.kind);
    renderFontWeightOptions(element);
    for (const [id, property] of Object.entries(fields)) {
        const input = $(id);
        if (document.activeElement === input) continue;
        if (input.type === 'checkbox') input.checked = element[property] === true;
        else if (property === 'fontId') {
            const id = element.fontId ?? defaultFont;
            input.value = fonts.has(id) ? id : '';
        }
        else input.value = values[property] ?? '';
    }
    renderScriptControls();
    renderDisplayControls();
}

function displayIsWaiting(element) {
    return isWaiting(element, Date.now() + serverOffset);
}

function elementIsVisible(element) {
    return isVisible(element, Date.now() + serverOffset);
}

function renderAlarmElement(node, element, editable) {
    const alarm = getAlarmState(element, Date.now() + serverOffset);
    const content = node.firstElementChild;
    if (content.firstElementChild.textContent !== alarm.remaining) content.firstElementChild.textContent = alarm.remaining;
    const message = content.lastElementChild;
    if (message.textContent !== alarm.message) message.textContent = alarm.message;
    if (!editable) {
        if (alarm.phase === 'finished') message.setAttribute('role', 'alert');
        else message.removeAttribute('role');
    }
    node.dataset.alarmPhase = alarm.phase;
    autoFitter.fit(node, element, { locale, alarm });
}

function getRaffleNames(element) {
    const { id, raffle, rafflePresentation } = element;
    if (!raffle?.rosterId) return;
    const shufflingNames = (raffle.phase === 'ready' && rafflePresentation !== 'countdown') ||
        (raffle.phase === 'shuffling' && !raffle.isCountdown);
    if (!shufflingNames) return;

    const cached = raffleNames.get(id);
    if (cached?.rosterId === raffle.rosterId) return cached.names;
    if (!connected) return;

    const entry = { rosterId: raffle.rosterId };
    raffleNames.set(id, entry);
    void request(`/api/raffle/${id}/roster-file`).then(review => {
        if (raffleNames.get(id) !== entry) return;
        if (review.rosterId !== entry.rosterId) {
            raffleNames.delete(id);
            return;
        }
        entry.names = review.names;
        render();
    }).catch(() => {
        setTimeout(() => {
            if (raffleNames.get(id) !== entry) return;
            raffleNames.delete(id);
            render();
        }, 2000);
    });
}

function renderRaffleElement(node, element) {
    const raffle = raffleDisplays.get(node)(element.raffle, connected, !node.hidden, element.rafflePresentation,
        getRaffleNames(element));
    node.classList.toggle('raffle-result-visible', !!raffle.text);
    autoFitter.fit(node, { ...element, text: raffle.text }, { locale, raffle });
    if (viewer) {
        const content = node.firstElementChild;
        if (node.classList.contains('raffle-result-scroll')) content.tabIndex = 0;
        else content.removeAttribute('tabindex');
    }
    raffle.animateReveal?.();
}

function updateScheduledVisibility() {
    scenes?.tick();
    let changed = false;
    for (const original of state.elements) {
        const element = effectiveElement(original);
        const node = nodes.get(element.id);
        if (!node) continue;
        if (element.kind === 'alarm') {
            const previousPhase = node.dataset.alarmPhase;
            renderAlarmElement(node, element, !viewer);
            if (previousPhase !== node.dataset.alarmPhase) changed = true;
            if (!viewer && programNodes.has(element.id)) renderAlarmElement(programNodes.get(element.id), original, false);
        }
        const preview = scenes?.includes(element);
        const offAir = !viewer && !previewVisible(element);
        if (!viewer) {
            node.hidden = preview === false;
            if (node.classList.contains('off-air') !== offAir) changed = true;
            node.classList.toggle('off-air', offAir);
            node.dataset.previewState = displayIsWaiting(element) ? t('state.scheduled') : t('state.hidden');
        }
        const output = viewer ? node : programNodes.get(element.id);
        const hidden = !elementIsVisible(viewer ? element : original);
        if (!output || output.hidden === hidden) continue;
        output.hidden = hidden;
        if (element.kind === 'raffle') renderRaffleElement(output, viewer ? element : original);
        if (!hidden && element.kind === 'script')
            (viewer ? scriptLimits : programScriptLimits).set(element.id, scriptScrollLimit(output));
        changed = true;
    }
    if (changed && !viewer) { renderList(); renderProperties(); }
}

function previewVisible(element) {
    return scenes.isLive() ? elementIsVisible(element) : element.showOnEntry;
}

function renderDisplayControls() {
    const element = selectedElement();
    if (viewer || !element) return;
    const waiting = displayIsWaiting(element);
    const onProgram = elementIsVisible(element);
    const alarm = element.kind === 'alarm';
    const live = scenes.isLive();
    const shown = previewVisible(element);
    const busy = displayActionBusy(element.id) || !live;
    $('alarm-settings').hidden = !alarm;
    $('alarm-at').disabled = busy;
    $('schedule-alarm').disabled = busy;
    $('schedule-alarm').hidden = !element.visible;
    if (alarm) {
        const alarmKey = `${element.id}/${element.alarmSchedule?.id ?? ''}`;
        if (shownAlarmId !== alarmKey && !alarmFormDirty) {
            shownAlarmId = alarmKey;
            $('alarm-at').value = localDateTimeValue(element.alarmSchedule
                ? new Date(element.alarmSchedule.at) : new Date(Date.now() + serverOffset + 5 * 60_000));
        }
    }
    $('display-schedule-fields').hidden = onProgram || !scenes.isLive();
    for (const id of ['display-delay', 'display-unit', 'schedule-display']) $(id).disabled = busy || onProgram;
    $('toggle-visibility').disabled = displayActionBusy(element.id) || (!live && alarm);
    $('toggle-visibility').setAttribute('aria-pressed', String(shown));
    $('cancel-display').disabled = busy;
    $('delete-element').disabled = displayActionBusy(element.id);
    $('cancel-display').hidden = !waiting;
    const visibilityLabel = !live ? (alarm ? 'scene.alarm' : 'scene.future')
        : waiting ? 'display.showCancelSchedule' : alarm && !onProgram ? 'alarm.start' : 'display.element';
    const pending = visibilityPendingId === element.id;
    $('toggle-visibility').setAttribute('aria-busy', String(pending));
    $('visibility-label').textContent = t(pending ? 'display.pending' : visibilityLabel);
    $('toggle-visibility').title = t(visibilityLabel === 'display.element'
        ? (onProgram ? 'display.hide' : 'display.show') : visibilityLabel);
    $('schedule-display').textContent = waiting ? t('display.changeSchedule') : t('display.schedule');
    const phase = alarm ? getAlarmState(element, Date.now() + serverOffset).phase : null;
    const status = t(alarm && phase !== 'inactive' ? phase === 'counting' ? 'state.countdown' : 'state.finished'
        : waiting ? 'state.scheduled' : shown ? 'state.visible' : 'state.hidden');
    if ($('display-state').textContent !== status) $('display-state').textContent = status;
    $('display-state').className = `display-state ${waiting ? 'waiting' : shown ? 'visible' : ''}`;
    $('display-status').textContent = waiting
        ? t('display.waiting', { seconds: Math.max(0, Math.ceil((Date.parse(element.displaySchedule.at) - Date.now() - serverOffset) / 1000)) })
        : onProgram ? t('display.hideBeforeSchedule') : t('display.hiddenUntilSchedule');
}

async function toggleElementVisibility() {
    const element = selectedElement();
    if (!element || displayActionBusy(element.id)) return;
    const live = scenes.isLive();
    if (element.kind === 'alarm' && !live) return;
    if (element.kind === 'alarm' && !element.visible) return scheduleAlarm();

    const version = state.scenes.version;
    const patch = live ? { visible: !elementIsVisible(element) } : { showOnEntry: !element.showOnEntry };
    visibilityPendingId = element.id;
    displayBusy = true;
    render();
    try {
        if (!await flushEdits()) return;
        await requestJson(`/api/elements/${element.id}?sceneVersion=${version}`, 'PATCH', patch);
        await refreshBoard();
    } catch (error) {
        notify(error.message);
        if (error.status === 409 || error.status === 404)
            await refreshBoard().catch(failure => notify(failure.message));
    } finally {
        visibilityPendingId = null;
        displayBusy = false;
        render();
    }
}

async function scheduleDisplay(cancel = false) {
    const element = selectedElement();
    if (!element || displayActionBusy(element.id)) return;
    if (!cancel && elementIsVisible(element)) return;
    const seconds = Number($('display-delay').value) * Number($('display-unit').value);
    if (!cancel && (!Number.isInteger(seconds) || seconds < 1 || seconds > 86400 || !$('display-delay').checkValidity())) {
        notify(t('errors.displayDelay'));
        return;
    }
    if (cancel && !element.displaySchedule) return;
    const alarmAt = !cancel && element.kind === 'alarm' ? readAlarmDate() : null;
    if (!cancel && element.kind === 'alarm' && !alarmAt) return;
    displayBusy = true;
    renderDisplayControls();
    try {
        if (!await flushEdits()) return;
        const path = `/api/elements/${element.id}/display-schedule`;
        if (cancel) await request(`${path}/${element.displaySchedule.id}`, { method: 'DELETE' });
        else {
            await requestJson(path, 'POST', { delaySeconds: seconds, alarmAt: alarmAt?.toISOString() });
            if (alarmAt) alarmFormDirty = false;
        }
        await refreshBoard();
    } catch (error) { notify(error.message); }
    finally { displayBusy = false; renderDisplayControls(); }
}

function readAlarmDate() {
    const date = new Date($('alarm-at').value);
    if (!Number.isFinite(date.getTime()) || date.getTime() <= Date.now() + serverOffset) {
        notify(t('errors.alarmFuture'));
        return null;
    }
    return date;
}

async function scheduleAlarm() {
    const element = selectedElement();
    if (element?.kind !== 'alarm' || displayActionBusy(element.id)) return;
    const date = readAlarmDate();
    if (!date) return;
    displayBusy = true;
    renderDisplayControls();
    try {
        if (!await flushEdits()) return;
        await requestJson(`/api/elements/${element.id}/alarm`, 'PUT', { at: date.toISOString() });
        alarmFormDirty = false;
        await refreshBoard();
    } catch (error) { notify(error.message); }
    finally { displayBusy = false; renderDisplayControls(); }
}

function scriptPosition(element) {
    const playback = element.playback;
    return playback.offset + (playback.startedAt
        ? Math.max(0, (Date.now() + serverOffset - Date.parse(playback.startedAt)) / 1000) * playback.speed : 0);
}

function renderScriptControls() {
    const element = selectedElement();
    if (viewer || element?.kind !== 'script') return;
    const limit = scriptLimits.get(element.id) ?? 0;
    const waiting = displayIsWaiting(element);
    const ended = !waiting && scriptPosition(element) >= limit;
    const busy = elementActionBusy(element.id);
    const running = !!element.playback.startedAt;
    $('replace-script').disabled = busy;
    $('script-play').disabled = busy || !element.visible || running || ended;
    $('script-pause').disabled = busy || !running;
    $('script-reset').disabled = busy;
    $('script-speed').disabled = busy;
    if (document.activeElement !== $('script-speed')) {
        $('script-speed').value = element.playback.speed;
        $('script-speed-value').textContent = t('script.speedValue', { speed: element.playback.speed });
    }
    const status = waiting ? (running ? t('script.waitingPlaying') : t('script.waitingStopped'))
        : limit === 0 ? t('script.fits')
        : ended ? t('script.ended')
        : running ? t('script.playing') : t('script.stopped');
    if ($('script-status').textContent !== status) $('script-status').textContent = status;
}

function animateScripts() {
    for (const element of state.elements) {
        if (element.kind !== 'script' || !nodes.has(element.id)) continue;
        const offset = Math.min(scriptLimits.get(element.id) ?? 0, scriptPosition(element));
        nodes.get(element.id).firstElementChild.firstElementChild.style.transform = `translateY(-${offset.toFixed(2)}px)`;
        const output = programNodes.get(element.id);
        if (output) {
            const programOffset = Math.min(programScriptLimits.get(element.id) ?? 0, scriptPosition(element));
            output.firstElementChild.firstElementChild.style.transform = `translateY(-${programOffset.toFixed(2)}px)`;
        }
    }
    requestAnimationFrame(animateScripts);
}

async function controlScript(action, speed) {
    const element = selectedElement();
    if (element?.kind !== 'script' || elementActionBusy(element.id)) return;
    scriptBusy = true;
    renderScriptControls();
    try {
        if (!await flushEdits()) return;
        await requestJson(`/api/elements/${element.id}/playback`, 'POST', { action, speed });
        await refreshBoard();
    } catch (error) { notify(error.message); }
    finally { scriptBusy = false; renderScriptControls(); }
}

function startGesture(event) {
    if (!connected || settingsBusy || canvasSaving || event.button !== 0 || gesture) return;
    const node = event.currentTarget;
    const element = state.elements.find((item) => item.id === node.dataset.id);
    if (!element) return;
    event.preventDefault();
    const button = element.raffleButton && !!event.target.closest('.raffle-button-box');
    select(element.id, button);
    const effective = effectiveElement(element);
    gesture = {
        id: element.id, pointerId: event.pointerId, startX: event.clientX, startY: event.clientY,
        element: button ? effective.raffleButton : effective, button,
        resize: event.target.classList.contains('resize-handle')
    };
    node.setPointerCapture(event.pointerId);
    renderList();
    renderProperties();
    renderCanvasControls();
}

function moveGesture(event) {
    if (!gesture || gesture.pointerId !== event.pointerId) return;
    const dx = (event.clientX - gesture.startX) / stageScale;
    const dy = (event.clientY - gesture.startY) / stageScale;
    const { element, id, resize } = gesture;
    const clamp = (value, min, max) => Math.round(Math.max(min, Math.min(max, value)));
    const patch = resize ? {
        width: clamp(element.width + dx, minWidth, canvasWidth() - element.x),
        height: clamp(element.height + dy, minHeight, canvasHeight() - element.y)
    } : {
        x: clamp(element.x + dx, 0, canvasWidth() - element.width),
        y: clamp(element.y + dy, 0, canvasHeight() - element.height)
    };
    queuePatch(id, gesture.button ? raffleButtonPatch(patch) : patch);
    // Limit live drag updates to about ten per second without waiting for the drag to finish.
    if (!editSync.sending && performance.now() - (gesture.lastSent || 0) > 100) {
        gesture.lastSent = performance.now();
        void editSync.flush();
    }
}

function endGesture(event) {
    if (!gesture || gesture.pointerId !== event.pointerId) return;
    gesture = null;
    if (event.currentTarget.hasPointerCapture(event.pointerId)) event.currentTarget.releasePointerCapture(event.pointerId);
    void editSync.flush();
    renderList();
    renderProperties();
    renderCanvasControls();
}

function fitStage(hostId, viewportId, stageId, output = false) {
    const host = $(hostId);
    const style = getComputedStyle(host);
    const availableWidth = host.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
    const availableHeight = host.clientHeight - parseFloat(style.paddingTop) - parseFloat(style.paddingBottom);
    const fitHeight = viewer || document.fullscreenElement || style.getPropertyValue('--fit-stage-height').trim() === '1';
    const width = canvasWidth(), height = canvasHeight();
    const scale = Math.max(.01, Math.min(availableWidth / width, fitHeight ? availableHeight / height : Infinity));
    $(viewportId).style.width = `${width * scale}px`;
    $(viewportId).style.height = `${height * scale}px`;
    $(stageId).style.width = `${width}px`;
    $(stageId).style.height = `${height}px`;
    $(stageId).style.backgroundColor = state.canvas?.backgroundColor ?? '#000000';
    $(viewportId).style.backgroundColor = state.canvas?.backgroundColor ?? '#000000';
    $(stageId).style.transform = `scale(${scale})`;
    $(viewportId).style.transform = viewer ? `scale(${flipX ? -1 : 1}, ${flipY ? -1 : 1})` : '';
    if (!output) stageScale = scale;
}

function resizeStage() {
    if (!state.canvas) return;
    fitStage('stage-host', 'stage-viewport', 'stage');
    if (!viewer) fitStage('program-host', 'program-viewport', 'program-stage', true);
}

let formatClock = createClockFormatter(locale);
function updateClocks() {
    const time = new Date(Date.now() + serverOffset);
    for (const element of state.elements) {
        if (element.kind === 'clock') {
            nodes.get(element.id).firstElementChild.textContent = formatClock(viewer ? element : effectiveElement(element), time);
            if (!viewer) programNodes.get(element.id).firstElementChild.textContent = formatClock(element, time);
        }
    }
    renderAlarm();
    renderHighlight();
    updateScheduledVisibility();
    renderScriptControls();
    renderDisplayControls();
    if (!viewer) renderSettingsControls();
}

function localDateTimeValue(date) {
    const pad = (value) => String(value).padStart(2, '0');
    return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(date.getHours())}:${pad(date.getMinutes())}:${pad(date.getSeconds())}`;
}

function renderAlarm() {
    const alarms = state.elements.filter((element) => element.kind === 'alarm');
    const now = Date.now() + serverOffset;
    const active = alarms.filter(element => getAlarmState(element, now).phase === 'finished');
    const waiting = alarms.filter(element => getAlarmState(element, now).phase === 'counting');
    $('viewer-alarm-status').textContent = active.length ? t('viewer.alarmActive', { count: active.length })
        : waiting.length ? t('viewer.alarmWaiting', { count: waiting.length }) : '';
    $('stop-alarm').hidden = active.length === 0;
    $('stop-alarm').textContent = active.length > 1 ? t('viewer.stopAllAlarms') : t('viewer.stopAlarm');
    $('stop-alarm').disabled = !connected || alarmSaving;
}

function renderHighlight() {
    const active = !!state.highlight && Date.parse(state.highlight.until) > Date.now() + serverOffset;
    $('viewer-highlight').hidden = !viewer || !active;
    $('program-highlight').hidden = viewer || !active;
    if (viewer) return;
    const button = $('highlight-screen');
    button.disabled = !connected || settingsBusy || highlightBusy;
    button.setAttribute('aria-pressed', String(active));
    button.title = t(active ? 'highlight.stop' : 'highlight.description');
}

async function highlightScreen() {
    if (!connected || settingsBusy || highlightBusy) return;
    const active = state.highlight && Date.parse(state.highlight.until) > Date.now() + serverOffset;
    const path = active ? `/api/highlight/${state.highlight.id}` : '/api/highlight';
    highlightBusy = true;
    renderHighlight();
    try {
        acceptState(await request(path, { method: active ? 'DELETE' : 'POST' }));
    } catch (error) { notify(error.message); }
    finally { highlightBusy = false; renderHighlight(); }
}

async function clearAlarm() {
    if (!connected || alarmSaving) return;
    const now = Date.now() + serverOffset;
    const alarms = state.elements.filter(element => element.kind === 'alarm' && getAlarmState(element, now).phase === 'finished');
    if (!alarms.length) return;
    alarmSaving = true;
    renderAlarm();
    try {
        for (const element of alarms) {
            // The schedule ID prevents an old stop action from cancelling a newer reservation.
            await request(`/api/elements/${element.id}/alarm/${element.alarmSchedule.id}`, { method: 'DELETE' });
        }
        await refreshBoard();
    } catch (error) { notify(error.message); }
    finally { alarmSaving = false; renderAlarm(); }
}

async function addElement(kind) {
    if (!connected || settingsBusy || addBusy) return;
    addBusy = true;
    renderSettingsControls();
    try {
        const element = await requestJson('/api/elements', 'POST', { kind, sceneId: scenes.id() });
        // The next event supplies the shared state; fetch also covers a delayed event connection.
        await refreshBoard();
        select(element.id);
    } catch (error) { notify(error.message); }
    finally { addBusy = false; renderSettingsControls(); }
}

function acceptState(snapshot) {
    if (snapshot.revision < state.revision) return;
    const fade = prepareSceneFade(state.revision < 0 ? null : state.scenes, snapshot,
        $(viewer ? 'stage' : 'program-stage'), viewer ? nodes : programNodes);
    const wasMissing = !viewer && missingFont();
    state = snapshot;
    if (!viewer && !wasMissing && missingFont()) notify(t('properties.missingFont'));
    serverOffset = snapshot.serverTime - Date.now();
    render();
    fade?.();
}

async function refreshBoard() { acceptState(await request('/api/board')); }

async function sendRaffleAction(elementId, id, action, admin = false) {
    try {
        acceptState(await request(`/api/raffle/${elementId}/${admin ? 'admin/' : ''}${id}/${action}`, { method: 'POST' }));
    } catch (error) {
        if (error.status !== 409) throw error;
        await refreshBoard();
        const current = state.elements.find(element => element.id === elementId);
        if (current?.raffle?.id === id) throw error;
    }
}

function settingsActionBusy() {
    return canvasActionBusy() || addBusy || displayBusy || scriptBusy || imageBusy || alarmSaving || orderBusy || highlightBusy;
}

function renderSettingsControls() {
    const busy = settingsActionBusy();
    $('download-settings').disabled = busy;
    $('upload-settings').disabled = busy;
    for (const id of ['add-clock', 'add-text', 'add-alarm', 'add-raffle']) $(id).disabled = !connected || settingsBusy || addBusy;
    $('add-image').disabled = !connected || settingsBusy || imageBusy;
    $('add-script').disabled = !connected || settingsBusy || scriptBusy;
}

async function downloadSettings() {
    if (settingsActionBusy()) return;
    settingsBusy = true;
    render();
    try {
        if (!await flushEdits()) return;
        const response = await requestResponse('/api/settings/download');
        const url = URL.createObjectURL(await response.blob());
        const link = document.createElement('a');
        link.href = url;
        link.download = 'ILINTEA-settings.zip';
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 60_000);
    } catch (error) { notify(error.message); }
    finally { settingsBusy = false; render(); }
}

async function uploadSettings(file) {
    if (!file || settingsActionBusy()) return;
    if (!window.confirm(t('settings.restoreConfirm', { file: file.name }))) return;
    if (settingsActionBusy()) return;
    settingsBusy = true;
    render();
    try {
        if (!await flushEdits()) return;
        const snapshot = await request('/api/settings/upload', {
            method: 'POST', headers: { 'Content-Type': 'application/zip' }, body: file
        });
        selectedId = null;
        alarmFormDirty = false;
        shownAlarmId = null;
        acceptState(snapshot);
        notify(t('settings.restored') + (missingFont() ? ' ' + t('properties.missingFont') : ''));
    } catch (error) { notify(error.message); }
    finally { settingsBusy = false; render(); }
}

function renderCanvasControls() {
    const ratio = state.canvas?.aspectRatio ?? '16:9';
    // 他の設定が同期されても未適用の入力は保持する。
    if (ratio !== renderedRatio) {
        renderedRatio = ratio;
        const preset = ratio === '16:9' || ratio === '4:3';
        $('aspect-ratio').value = preset ? ratio : 'custom';
        $('custom-ratio').hidden = preset;
        [$('ratio-x').value, $('ratio-y').value] = ratio.split(':');
    }
    $('background-color').value = state.canvas?.backgroundColor ?? '#000000';
    for (const id of ['aspect-ratio', 'background-color', 'ratio-x', 'ratio-y', 'apply-ratio'])
        $(id).disabled = canvasActionBusy();
}

async function updateCanvas(patch) {
    if (canvasActionBusy()) return;
    canvasSaving = true;
    render();
    try {
        if (!await flushEdits()) return;
        await requestJson('/api/canvas', 'PATCH', patch);
        await refreshBoard();
    } catch (error) { notify(error.message); }
    finally { canvasSaving = false; render(); }
}

function renderConnectionStatus() {
    $('connection').textContent = connected ? t('connection.connected') : t('connection.reconnecting');
    $('connection').className = `connection ${connected ? 'connected' : 'disconnected'}`;
}

function setConnection(value) {
    const changed = connected !== value;
    connected = value;
    scenes?.render(state, connected && !settingsBusy && !visibilityPendingId);
    renderConnectionStatus();
    if (changed) {
        raffleSettings?.render(selectedElement(), connected, state.elements);
        if (viewer) {
            for (const element of state.elements) {
                if (element.kind === 'raffle' && nodes.has(element.id)) renderRaffleElement(nodes.get(element.id), element);
            }
        }
    }
    if (!viewer) {
        renderSettingsControls();
        renderCanvasControls();
        renderProperties();
        if (changed) renderList();
    }
    renderAlarm();
    renderHighlight();
}

let firstConnection = true;
await loadFonts();
connectBoardEvents({
    onOpen: () => {
        state = { ...state, revision: -1 };
        if (!firstConnection) loadFonts().then(refitFonts);
        firstConnection = false;
    },
    onMessage: event => {
        acceptState(JSON.parse(event.data));
        setConnection(true);
    },
    onDisconnect: () => {
        setConnection(false);
        if (editSync.hasPending) {
            editSync.clearPending();
            notify(t('connection.lostChanges'));
            render();
        }
    }
});

async function uploadImage(file, id = null) {
    if (!file || !connected || settingsBusy || imageBusy) return;
    const sceneId = scenes.id();
    imageBusy = true;
    $('add-image').disabled = true;
    renderProperties();
    try {
        if (file.size <= 0 || file.size > maxFileBytes) throw new Error(t('errors.imageSize'));
        if (!await canDecodeImage(file)) throw new Error(t('errors.imageFormat'));
        const form = new FormData();
        form.append('file', file);
        const element = await request(id ? `/api/images/${id}` : `/api/images?sceneId=${sceneId}`, {
            method: id ? 'PUT' : 'POST', body: form
        });
        await refreshBoard();
        if (!id) select(element.id);
    } catch (error) { notify(error.message); }
    finally {
        imageBusy = false;
        $('add-image').disabled = !connected || settingsBusy;
        renderProperties();
    }
}

async function loadScriptFile(file, id = null) {
    if (!file || !connected || settingsBusy || scriptBusy || (id && elementActionBusy(id))) return;
    scriptBusy = true;
    scriptLoadingId = id;
    const sceneId = scenes.id();
    $('add-script').disabled = true;
    renderProperties();
    try {
        if (!/\.txt$/i.test(file.name) || file.size > maxFileBytes) throw new Error(t('errors.scriptFile'));
        let text;
        try { text = new TextDecoder('utf-8', { fatal: true }).decode(await file.arrayBuffer()); }
        catch { throw new Error(t('errors.scriptEncoding')); }
        text = text.replace(/\r\n?/g, '\n');
        if (!text.trim()) throw new Error(t('errors.scriptEmpty'));
        if (id && !await flushEdits()) return;
        const element = await requestJson(id ? `/api/elements/${id}` : '/api/elements',
            id ? 'PATCH' : 'POST', id ? { text } : { kind: 'script', text, sceneId });
        await refreshBoard();
        if (!id) select(element.id);
    } catch (error) { notify(error.message); }
    finally {
        scriptBusy = false;
        scriptLoadingId = null;
        $('add-script').disabled = !connected || settingsBusy;
        renderProperties();
    }
}

if (!viewer) {
    $('highlight-screen').addEventListener('click', highlightScreen);
    $('download-settings').addEventListener('click', downloadSettings);
    bindFilePicker($('upload-settings'), $('settings-file'), uploadSettings, { canOpen: () => !settingsActionBusy() });
    $('aspect-ratio').addEventListener('change', () => {
        const ratio = $('aspect-ratio').value;
        if (ratio === 'custom') {
            $('custom-ratio').hidden = false;
            $('ratio-x').focus();
        } else {
            renderedRatio = undefined;
            if (ratio === state.canvas.aspectRatio) renderCanvasControls();
            else updateCanvas({ aspectRatio: ratio });
        }
    });
    $('custom-ratio').addEventListener('submit', event => {
        event.preventDefault();
        const x = $('ratio-x').valueAsNumber, y = $('ratio-y').valueAsNumber;
        const longEdge = Math.max(canvasWidth(), canvasHeight());
        if (!$('custom-ratio').checkValidity() || longEdge * x < minWidth * y || longEdge * y < minHeight * x) {
            notify(t('canvas.invalidRatio'));
            return;
        }
        const aspectRatio = `${x}:${y}`;
        if (aspectRatio === state.canvas.aspectRatio) {
            renderedRatio = undefined;
            renderCanvasControls();
        } else updateCanvas({ aspectRatio });
    });
    $('background-color').addEventListener('change', () => updateCanvas({ backgroundColor: $('background-color').value }));
    $('toggle-visibility').addEventListener('click', toggleElementVisibility);
    $('schedule-display').addEventListener('click', () => scheduleDisplay());
    $('cancel-display').addEventListener('click', () => scheduleDisplay(true));
    $('display-unit').addEventListener('change', () => { $('display-delay').max = 86400 / Number($('display-unit').value); });
    bindFilePicker($('add-script'), $('script-file'), loadScriptFile);
    bindFilePicker($('replace-script'), $('replacement-script-file'), loadScriptFile, {
        getTarget: () => selectedElement()?.kind === 'script' ? selectedId : null,
        canOpen: id => id !== null && !elementActionBusy(id)
    });
    $('script-play').addEventListener('click', () => controlScript('play'));
    $('script-pause').addEventListener('click', () => controlScript('pause'));
    $('script-reset').addEventListener('click', () => controlScript('reset'));
    $('script-speed').addEventListener('input', () => { $('script-speed-value').textContent = t('script.speedValue', { speed: $('script-speed').value }); });
    $('script-speed').addEventListener('change', () => controlScript('speed', Number($('script-speed').value)));
    $('alarm-at').addEventListener('input', () => { alarmFormDirty = true; });
    $('schedule-alarm').addEventListener('click', scheduleAlarm);
    $('add-clock').addEventListener('click', () => addElement('clock'));
    $('add-text').addEventListener('click', () => addElement('text'));
    $('add-alarm').addEventListener('click', () => addElement('alarm'));
    $('add-raffle').addEventListener('click', () => addElement('raffle'));
    bindBackgroundColor('element', 'backgroundColor');
    bindBackgroundColor('raffle-button', 'raffleButtonBackgroundColor');
    bindPadding('element', 'padding');
    bindPadding('raffle-button', 'raffleButtonPadding');
    bindBorder('element', 'border');
    bindBorder('raffle-button', 'raffleButtonBorder');
    bindFilePicker($('add-image'), $('image-file'), uploadImage);
    bindFilePicker($('replace-image'), $('replacement-image-file'), uploadImage, {
        getTarget: () => selectedElement()?.kind === 'image' ? selectedId : null,
        canOpen: id => id !== null && connected && !settingsBusy && !imageBusy
    });
    for (const [id, property] of Object.entries(fields)) {
        const input = $(id);
        const update = (event) => {
            if (!selectedId || event.isComposing) return;
            let value = input.value;
            if (input.type === 'number' || property === 'clockHourFormat') {
                if (input.value === '' || !input.checkValidity()) { input.reportValidity(); return; }
                value = Number(value);
            }
            if (property === 'clockShowSeconds') value = value === 'true';
            if (input.type === 'checkbox') value = input.checked;
            if (property === 'fontId') {
                if (fonts.has(value) && value !== selectedElement()?.fontId)
                    queuePatch(selectedId, { fontId: value, fontWeight: 0 });
            } else queuePatch(selectedId, { [property]: value });
        };
        input.addEventListener(input.tagName === 'TEXTAREA' || input.type === 'color' ? 'input' : 'change', update);
        if (input.tagName === 'TEXTAREA') input.addEventListener('compositionend', update);
        input.addEventListener('blur', () => setTimeout(renderProperties, 0));
    }
    $('font-weight').addEventListener('change', () => {
        const element = selectedElement();
        const select = $('font-weight');
        const weight = Number(select.value);
        if (element && !select.disabled && select.value !== '' &&
            (weight === 0 || supportsWeight(elementWeightRange(element), weight)))
            queuePatch(element.id, { fontWeight: weight });
    });
    $('delete-element').addEventListener('click', async () => {
        // Match Program visibility, which excludes unsent preview edits and future schedules.
        const element = state.elements.find((item) => item.id === selectedId);
        if (!element || displayActionBusy(element.id)) return;
        let confirmedVersion = null;
        if (elementIsVisible(element)) {
            confirmedVersion = state.scenes.version;
            if (!window.confirm(t('delete.confirmation'))) return;
        }
        if (displayActionBusy(element.id)) return;
        const id = element.id;
        displayBusy = true;
        renderDisplayControls();
        editSync.discard(id);
        try {
            if (!await flushEdits()) return;
            // A schedule or another editor may have shown it while earlier edits were finishing.
            const current = state.elements.find((item) => item.id === id);
            if (confirmedVersion === null && current && elementIsVisible(current)) {
                confirmedVersion = state.scenes.version;
                if (!window.confirm(t('delete.confirmation'))) return;
            }
            const query = confirmedVersion === null ? '' : `?confirmedSceneVersion=${confirmedVersion}`;
            await request(`/api/elements/${id}${query}`, { method: 'DELETE' });
            await refreshBoard();
        } catch (error) {
            notify(error.message);
            if (error.status === 409) await refreshBoard().catch(failure => notify(failure.message));
        }
        finally { displayBusy = false; renderDisplayControls(); }
    });
    $('stage').addEventListener('pointerdown', (event) => {
        if (event.target === $('stage')) select(null);
    });
    $('copy-link').addEventListener('click', async () => {
        $('copy-link').disabled = true;
        try {
            const { url: viewerUrl } = await request('/api/viewer-url');
            const url = withLanguage(viewerUrl);
            try {
                await navigator.clipboard.writeText(url);
                notify(t('viewer.urlCopied'));
            } catch { window.prompt(t('viewer.copyPrompt'), url); }
        } catch (error) { notify(error.message); }
        finally { $('copy-link').disabled = false; }
    });
    window.addEventListener('beforeunload', (event) => {
        if (editSync.hasPending || editSync.sending || settingsBusy) { event.preventDefault(); event.returnValue = ''; }
    });
}

const settingsDialog = $('settings-dialog');
$('open-settings').addEventListener('click', () => {
    $('settings-notice-slot').append($('notice'));
    settingsDialog.showModal();
});
settingsDialog.addEventListener('close', () => {
    document.querySelector('.mode-bar').after($('notice'));
    renderedRatio = undefined;
    if (!viewer) renderCanvasControls();
});
settingsDialog.addEventListener('pointerdown', event => {
    if (event.target !== settingsDialog) return;
    const bounds = settingsDialog.getBoundingClientRect();
    if (event.clientX < bounds.left || event.clientX > bounds.right || event.clientY < bounds.top || event.clientY > bounds.bottom)
        settingsDialog.close();
});

$('open-about').addEventListener('click', async () => {
    const versionLine = $('about-version');
    versionLine.textContent = '';
    $('about-licenses').href = withLanguage('/licenses.html');
    $('about-dialog').showModal();
    try {
        const { version } = await request('/api/app-info', { cache: 'no-store' });
        versionLine.textContent = t('about.version', { version });
    } catch {
        versionLine.textContent = t('about.versionUnavailable');
    }
});

$('language').value = locale;
$('language').addEventListener('change', async (event) => {
    const select = event.currentTarget;
    select.disabled = true;
    try {
        await changeLanguage(select.value);
        document.title = t('page.title', { mode: t(viewer ? 'navigation.view' : 'navigation.edit') });
        if (viewer) document.querySelector('.preview-monitor').setAttribute('aria-label', t('monitor.viewerLabel'));
        formatClock = createClockFormatter(locale);
        render();
    } catch { notify(t('errors.language')); }
    finally { select.value = locale; select.disabled = false; }
});

$('stop-alarm').addEventListener('click', clearAlarm);

function updateMirror() {
    $('flip-x').setAttribute('aria-pressed', String(flipX));
    $('flip-y').setAttribute('aria-pressed', String(flipY));
    try {
        localStorage.setItem('prompter.flipX', String(flipX));
        localStorage.setItem('prompter.flipY', String(flipY));
    } catch { /* Browser-local preference is optional. */ }
    resizeStage();
}
$('flip-x').addEventListener('click', () => { flipX = !flipX; updateMirror(); });
$('flip-y').addEventListener('click', () => { flipY = !flipY; updateMirror(); });
$('fullscreen').addEventListener('click', async () => {
    try { await $('stage-host').requestFullscreen(); }
    catch { notify(t('errors.fullscreen')); }
});
$('exit-fullscreen').addEventListener('click', () => document.exitFullscreen());
document.addEventListener('fullscreenchange', resizeStage);
new ResizeObserver(resizeStage).observe($('stage-host'));
if (!viewer) new ResizeObserver(resizeStage).observe($('program-host'));
// Loaded fallback fonts can change line breaks and numeric widths.
const refitFonts = () => { autoFitter.clear(); render(); };
document.fonts.ready.then(refitFonts);
document.fonts.addEventListener('loadingdone', refitFonts);
setInterval(updateClocks, 250);
requestAnimationFrame(animateScripts);
updateMirror();
