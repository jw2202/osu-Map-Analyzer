// The analysis of one beatmap from its .osu file: read it, measure it, compare it with the reference
// maps, and say what the panel shows. The C# engine (src/OsuMapAnalyzer.Engine) does the same for the
// overlay; the two are kept to the same numbers by the check in extension/tests.

import { BeatmapError, readBeatmap, readMode } from './beatmap.js';
import { axes, format, groups, indicators, writeStarRating } from './indicators.js';
import { measure } from './measure.js';
import { roundHalfEven } from './numbers.js';
import { AngleFrequency, ReferenceMaps } from './reference.js';

// From this percentile (among maps of similar star rating) on a row is emphasised: the map has far more
// of it than its star rating suggests.
const standoutPercentile = 0.9;

const modeNames = { 1: 'osu!taiko', 2: 'osu!catch', 3: 'osu!mania' };

/** A beatmap that cannot be analysed; the message is fit to show. */
export class AnalysisError extends Error {
}

const clampShare = share => Math.min(1, Math.max(0, share));
const roundShare = share => roundHalfEven(clampShare(share) * 10000) / 10000;

/**
 * @param referenceText the contents of reference/reference-maps.tsv
 * @param angleText the contents of reference/angle-frequency.tsv
 */
export function createAnalyzer(referenceText, angleText) {
    const reference = new ReferenceMaps(referenceText, indicators.map(indicator => indicator.key), axes);
    const angles = new AngleFrequency(angleText);

    /**
     * Everything about a beatmap, unrounded.
     *
     * @param osuText the .osu file
     * @param starRating the game's star rating: a label, and what picks the maps to compare with
     */
    function analyze(osuText, starRating) {
        const mode = readMode(osuText);

        if (mode !== 0)
            throw new AnalysisError(`Not an osu! standard map (${modeNames[mode] ?? `mode ${mode}`})`);

        let measured;

        try {
            measured = measure(readBeatmap(osuText));
        } catch (error) {
            if (error instanceof BeatmapError)
                throw new AnalysisError(`Could not read the beatmap: ${error.message}`);

            throw error;
        }

        if (measured === null)
            throw new AnalysisError('Too few objects to analyse');

        const values = { ...measured.values, UnusualAngles: angles.rareShare(measured.turns) };

        return { starRating, values, objectCount: measured.objectCount, lengthSeconds: measured.lengthSeconds, ...reference.compare(starRating, values) };
    }

    /** What the panel shows for a beatmap, ready to be drawn: every text and every length worked out. */
    function describe(osuText, starRating) {
        const result = analyze(osuText, starRating);

        return {
            ok: true,
            stars: writeStarRating(starRating),
            referenceMaps: reference.count,
            axes: axes.map(axis => ({
                name: axis.name,
                level: roundShare(result.axes[axis.name].level),
                typical: roundShare(result.axes[axis.name].typical),
            })),
            groups: groups.map(group => ({
                key: group.key,
                name: group.name,
                colour: group.colour,
                indicators: indicators.filter(indicator => indicator.group === group.key).map(indicator => ({
                    key: indicator.key,
                    name: indicator.name,
                    value: format(indicator, result.values[indicator.key]),
                    level: roundShare(result.levels[indicator.key]),
                    typical: roundShare(result.typical[indicator.key]),
                    percentile: roundHalfEven(clampShare(result.percentiles[indicator.key]) * 100),
                    standsOut: result.percentiles[indicator.key] >= standoutPercentile,
                })),
            })),
        };
    }

    return { analyze, describe, referenceCount: reference.count };
}
