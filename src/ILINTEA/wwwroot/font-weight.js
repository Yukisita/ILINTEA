export function parseWeightRange(descriptor) {
    const values = typeof descriptor === 'string' ? descriptor.split(' ').map(Number) : null;
    return values?.length === 2 && values[0] >= 1 && values[0] < values[1] && values[1] <= 1000
        ? values : null;
}

export function supportsWeight(range, weight) {
    return !!range && Number.isFinite(weight) && weight >= range[0] && weight <= range[1];
}

export function weightOptions(range, selected) {
    if (!range) return [];
    const weights = new Set(range);
    for (let weight = 100; weight <= 1000; weight += 100)
        if (supportsWeight(range, weight)) weights.add(weight);
    if (supportsWeight(range, selected)) weights.add(selected);
    return [...weights].sort((a, b) => a - b);
}
