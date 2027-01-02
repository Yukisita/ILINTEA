import { clockFitSamples } from './clock-format.js?v=20261109-auto-fit';

export const minimumFontSize = 18;
const minimumRaffleResultFontSize = 12;
const preferredAlarmGap = 18;
let textMetricsContext;

// Search integer CSS pixels; the manual font-size limit does not apply here.
export function fittedFontSize(maximum, fits, minimum = minimumFontSize) {
    let low = minimum;
    let high = Math.max(low, Math.ceil(maximum));
    while (low < high) {
        const middle = Math.ceil((low + high) / 2);
        if (fits(middle)) low = middle;
        else high = middle - 1;
    }
    return low;
}

export function alarmFitSample(element, alarm) {
    if (alarm.phase === 'finished') return '00:00:00';
    // Use the shared creation time so later viewers reserve the same hour digits.
    const duration = Date.parse(element.alarmSchedule?.at) - Date.parse(element.alarmSchedule?.createdAt);
    const hours = Number.isFinite(duration) ? Math.floor(Math.max(0, Math.ceil(duration / 1000)) / 3600) : 0;
    const digits = Math.max(2, String(hours).length, alarm.remaining.split(':')[0].length);
    return `${'0'.repeat(digits)}:00:00`;
}

export function createAutoFitter() {
    let cache = new WeakMap();
    return {
        clear() { cache = new WeakMap(); },
        fit(node, element, { locale, alarm, raffle } = {}) {
            const supported = ['text', 'clock', 'alarm', 'raffle'].includes(element.kind);
            const enabled = element.autoFit === true && supported;
            node.classList.toggle('auto-fit', enabled);
            if (!supported) {
                node.style.fontSize = `${element.fontSize}px`;
                cache.delete(node);
                return;
            }
            const timer = alarm ? alarmFitSample(element, alarm) : '';
            const key = JSON.stringify([element.kind, element.width, element.height, element.padding, element.align, locale, enabled, node.style.fontFamily,
                node.style.getPropertyValue('--element-font-weight'),
                enabled ? null : element.fontSize,
                element.kind === 'text' || raffle ? element.text : null,
                element.clockHourFormat, element.clockShowSeconds, alarm?.phase, alarm?.message, timer,
                raffle?.samples?.length ? raffle.rosterId : null, raffle?.samples?.length, raffle?.winnerCount, raffle?.fullShuffle,
                raffle?.hintRanges, raffle?.revealed]);
            let result = cache.get(node);
            if (result?.key !== key) {
                result = { key, ...(enabled || element.kind === 'text'
                    ? measureLayout(node, element, locale, alarm, timer, enabled, raffle)
                    : { size: element.fontSize, offset: 0 }) };
                cache.set(node, result);
            }
            node.style.fontSize = `${result.size}px`;
            node.classList.toggle('raffle-result-scroll', result.scroll === true);
            if (element.kind === 'text') node.firstElementChild.firstElementChild.style.transform = `translateY(${result.offset}px)`;
        }
    };
}

function measureLayout(node, element, locale, alarm, timer, automatic, raffle) {
    if (element.kind === 'text' && element.text === '') return { size: automatic ? minimumFontSize : element.fontSize, offset: 0 };
    // Measure outside the scaled stage, including when the real element is hidden.
    const probe = document.createElement('div');
    probe.className = `element element-${element.kind} auto-fit auto-fit-measure`;
    probe.style.width = `${element.width}px`;
    probe.style.height = `${element.height}px`;
    probe.style.padding = node.style.padding;
    probe.style.textAlign = element.align;
    const nodeStyle = getComputedStyle(node);
    probe.style.fontFamily = nodeStyle.fontFamily;
    probe.style.setProperty('--element-font-weight', node.style.getPropertyValue('--element-font-weight'));
    probe.setAttribute('aria-hidden', 'true');
    probe.inert = true;
    const content = node.firstElementChild.cloneNode(true);
    content.style.height = 'auto';
    // Measure all lines before the visible viewport clips or centers them.
    content.style.maxHeight = 'none';
    content.style.overflow = 'visible';
    const textBody = element.kind === 'text' ? content.firstElementChild : null;
    if (textBody) textBody.style.transform = 'none';
    // Reserve space for the widest entries while shuffling; otherwise measure the actual markup.
    if (raffle?.samples?.length) {
        content.firstElementChild.textContent = raffleFitText(raffle, probe.style.fontFamily, nodeStyle.fontWeight);
    }
    probe.append(content);
    if (alarm) {
        content.firstElementChild.textContent = timer;
        // Flex shrinking would conceal overflow and incorrectly accept large text.
        content.lastElementChild.style.flex = 'none';
        content.lastElementChild.style.overflow = 'visible';
    }
    if (element.kind === 'clock') {
        content.replaceChildren(...clockFitSamples(element, locale).map(text => {
            const sample = document.createElement('div');
            sample.style.width = 'max-content';
            sample.textContent = text;
            return sample;
        }));
    }
    document.body.append(probe);
    try {
        const style = getComputedStyle(probe);
        const number = property => parseFloat(style[property]) || 0;
        const height = element.height - number('paddingTop') - number('paddingBottom')
            - number('borderTopWidth') - number('borderBottomWidth');
        // Leave room for even gaps when choosing the alarm font size. At the
        // minimum font size, the layout can use whatever space is left over.
        const alarmSpacing = alarm ? preferredAlarmGap * (alarm.message ? 3 : 2) : 0;
        const width = content.getBoundingClientRect().width;
        const fits = size => {
            probe.style.fontSize = `${size}px`;
            if (element.kind === 'clock') {
                return [...content.children].every(sample => {
                    const bounds = sample.getBoundingClientRect();
                    return bounds.width <= width && bounds.height <= height;
                });
            }
            if (content.getBoundingClientRect().height + alarmSpacing > height || content.scrollWidth > content.clientWidth) return false;
            // Check text itself too: scrollWidth/clientWidth round to whole pixels.
            const targets = alarm ? [...content.children] : [textBody ?? content];
            return targets.every(target => {
                const range = document.createRange();
                range.selectNodeContents(target);
                return range.getBoundingClientRect().width <= width;
            });
        };
        // Every nonempty line has a line-height of at least 1 in these element styles.
        const minimum = raffle?.revealed ? minimumRaffleResultFontSize : raffle ? 1 : minimumFontSize;
        if (automatic && raffle?.revealed && !fits(minimum)) {
            return { size: minimum, offset: 0, scroll: true };
        }
        const size = automatic ? fittedFontSize(element.height, fits, minimum) : element.fontSize;
        probe.style.fontSize = `${size}px`;
        const offset = textBody && textBody.getBoundingClientRect().height <= height ? glyphCenterOffset(textBody) : 0;
        return { size, offset };
    } finally {
        probe.remove();
    }
}

function raffleFitText({ samples, fullShuffle, winnerCount }, fontFamily, fontWeight) {
    // A full-name frame uses each roster row at most once, so the measuring text can stay within roster size.
    if (fullShuffle && winnerCount >= samples.length) return samples.join('\n');

    const context = textMetricsContext ??= document.createElement('canvas').getContext('2d');
    if (context) context.font = `${fontWeight || '400'} 100px ${fontFamily}`;
    const widthOf = sample => context ? context.measureText(sample).width : sample.length;
    if (fullShuffle) {
        return samples.map(name => ({ name, width: widthOf(name) }))
            .sort((a, b) => b.width - a.width)
            .slice(0, winnerCount)
            .map(({ name }) => name)
            .join('\n');
    }

    let widest = samples[0], maximum = 0;
    for (const sample of samples) {
        const width = widthOf(sample);
        if (width > maximum) {
            widest = sample;
            maximum = width;
        }
    }
    return Array(winnerCount).fill(widest).join('\n');
}

function glyphCenterOffset(body) {
    const textNode = body.firstChild;
    const text = textNode?.textContent;
    if (!text || !text.trim()) return 0;
    const style = getComputedStyle(body);
    const context = textMetricsContext ??= document.createElement('canvas').getContext('2d');
    if (!context) return 0;
    context.font = `${style.fontStyle} ${style.fontWeight} ${style.fontSize} ${style.fontFamily}`;
    context.fontKerning = style.fontKerning;
    const range = document.createRange();
    const bounds = body.getBoundingClientRect();
    const lineTopAt = index => {
        range.setStart(textNode, index);
        range.setEnd(textNode, index + 1);
        return range.getBoundingClientRect().top;
    };
    let top = Infinity, bottom = -Infinity;
    // Find actual wrapped lines without modifying the text or breaking ligatures.
    for (let start = 0; start < text.length;) {
        const lineTop = lineTopAt(start);
        let low = start + 1, high = text.length;
        while (low < high) {
            const middle = Math.floor((low + high) / 2);
            if (lineTopAt(middle) <= lineTop + .1) low = middle + 1;
            else high = middle;
        }
        const line = text.slice(start, low).replace(/[\r\n]/g, '');
        if (line.trim()) {
            const metrics = context.measureText(line);
            if (!Number.isFinite(metrics.fontBoundingBoxAscent)) return 0;
            // Range bounds describe the font cell; canvas provides the ink extents
            // relative to its alphabetic baseline, including accents and descenders.
            const baseline = lineTop - bounds.top + metrics.fontBoundingBoxAscent;
            top = Math.min(top, baseline - metrics.actualBoundingBoxAscent);
            bottom = Math.max(bottom, baseline + metrics.actualBoundingBoxDescent);
        }
        start = low;
    }
    return Number.isFinite(top) && Number.isFinite(bottom) ? (bounds.height - top - bottom) / 2 : 0;
}
