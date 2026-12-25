export function displayIsWaiting(element, now) {
    return element.visible && (element.displaySchedule?.pending ?? (Date.parse(element.displaySchedule?.at) > now));
}

export function elementIsVisible(element, now) {
    return element.visible && !displayIsWaiting(element, now);
}
