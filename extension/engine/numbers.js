// Numbers the way .NET handles them, where JavaScript's own way gives another result. The C# engine's
// results are what this one has to reproduce, down to which way a half is rounded.

/** Rounds to a whole number the way .NET does by default: a half goes to the even neighbour. */
export function roundHalfEven(value) {
    const floor = Math.floor(value);
    const rest = value - floor;

    if (rest < 0.5)
        return floor;

    if (rest > 0.5)
        return floor + 1;

    return floor % 2 === 0 ? floor : floor + 1;
}

/**
 * Writes a number with a fixed count of decimals the way .NET does: the number is first taken to
 * fifteen significant digits, and a half is then rounded away from zero. (1.005 is "1.01" there and
 * "1.00" to JavaScript's own toFixed, which goes by the binary value underneath.)
 *
 * @param optionalDecimals leave the decimals out when they are all zero
 */
export function fixed(value, decimals, optionalDecimals = false) {
    if (!Number.isFinite(value))
        return String(value);

    const negative = value < 0;
    const [mantissa, exponent] = Math.abs(value).toExponential(14).split('e');

    // The value is digits * 10^shift.
    const digits = BigInt(mantissa.replace('.', ''));
    const shift = Number(exponent) - 14 + decimals;

    let whole;

    if (shift >= 0)
        whole = digits * 10n ** BigInt(shift);
    else {
        const divisor = 10n ** BigInt(-shift);
        whole = (digits + divisor / 2n) / divisor;
    }

    let text = whole.toString().padStart(decimals + 1, '0');

    if (decimals > 0) {
        const fraction = text.slice(-decimals);

        text = text.slice(0, -decimals) + (optionalDecimals && /^0+$/.test(fraction) ? '' : '.' + fraction);
    }

    return negative && whole !== 0n ? '-' + text : text;
}

/** The text of a beatmap file from its bytes: UTF-8 unless a byte order mark says UTF-16, as lazer reads it. */
export function decodeFile(bytes) {
    const view = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);

    if (view.length >= 2 && view[0] === 0xFF && view[1] === 0xFE)
        return new TextDecoder('utf-16le').decode(view);

    if (view.length >= 2 && view[0] === 0xFE && view[1] === 0xFF)
        return new TextDecoder('utf-16be').decode(view);

    return new TextDecoder('utf-8').decode(view);
}
