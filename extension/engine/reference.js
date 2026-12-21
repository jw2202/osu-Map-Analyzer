// What a beatmap is compared with: how often each turning angle occurs in the reference maps, and the
// reference maps' own indicator values. The same comparisons as the C# engine's AngleFrequency.cs and
// ReferenceMaps.cs, on the same two data files (reference/angle-frequency.tsv, reference/reference-maps.tsv).

import { roundHalfEven } from './numbers.js';

export const angleClasses = 6;

const spacingClasses = 7;
const contexts = 8 * spacingClasses;

// An angle class counts as unusual when fewer than 15% of comparable turns use it; with six classes an
// evenly used one would hold 17%.
const rareBelow = 0.15;

// With fewer observations than this, nothing can be said about what is usual in a context.
const minimumObservations = 300;

function bin(value, edges) {
    let index = 0;

    while (index < edges.length && value >= edges[index])
        index++;

    return index;
}

/** Classifies a movement by the time since the previous object (ms) and its length in osu! pixels. */
export function contextOf(intervalMs, distancePixels) {
    return bin(intervalMs, [70, 90, 110, 140, 180, 250, 400]) * spacingClasses + bin(distancePixels, [22, 51, 88, 146, 219, 329]);
}

/** How often each turning angle occurs in reference maps, for every combination of tempo and spacing. */
export class AngleFrequency {
    constructor(text) {
        this.counts = [];

        const lines = text.split(/\r\n|\n|\r/);

        for (let c = 0; c < contexts; c++) {
            const cells = c < lines.length ? lines[c].split('\t') : [];
            const row = new Array(angleClasses).fill(0);

            for (let a = 0; a < Math.min(angleClasses, cells.length); a++)
                row[a] = cells[a] === '' ? 0 : Number(cells[a]);

            this.counts.push(row);
        }
    }

    isRare(turn) {
        let total = 0;

        for (let a = 0; a < angleClasses; a++)
            total += this.counts[turn.context][a];

        return total >= minimumObservations && this.counts[turn.context][turn.angleClass] / total < rareBelow;
    }

    /** The share of a map's turns that use an angle that is rare for their tempo and spacing. */
    rareShare(turns) {
        return turns.length < 30 ? 0 : turns.filter(turn => this.isRare(turn)).length / turns.length;
    }
}

// How close in star rating a reference map has to be to count as "similar".
const starRatingBandwidth = 0.6;

// With fewer similar maps than this (weighted), a percentile would be too coarse.
const minimumSimilarMaps = 25;

// The level scale gives every star level between these two the same say.
const lowestLevelStars = 4;
const highestLevelStars = 9.5;

// How finely "the same star level" is resolved when the reference maps are levelled out.
const levelBandwidth = 0.3;

/**
 * The indexes of the values, by rising value. Equal values keep their order, so that whatever is summed
 * in this order comes out the same as in the C# engine.
 */
function orderOf(values) {
    return Array.from(values.keys()).sort((a, b) => values[a] - values[b] || a - b);
}

/**
 * The level scale of one indicator: for each value a reference map has, the level of a map with exactly
 * that value (the weighted share of reference maps below it, plus half of those level with it), and the
 * weight of all reference maps up to and including it. A map's level is looked up here rather than
 * summed afresh, so that two maps with the same value get the very same level, to the last digit: the
 * axes that stand for several indicators rank maps by their levels.
 */
class LevelScale {
    constructor(reference, ascending, weights, totalWeight) {
        this.totalWeight = totalWeight;
        this.values = [];
        this.levels = [];
        this.through = [];

        let below = 0;

        for (let from = 0; from < ascending.length;) {
            let to = from;
            let tied = 0;

            while (to < ascending.length && reference[ascending[to]] === reference[ascending[from]])
                tied += weights[ascending[to++]];

            this.values.push(reference[ascending[from]]);
            this.levels.push((below + tied / 2) / totalWeight);

            below += tied;
            this.through.push(below);
            from = to;
        }
    }

    levelOf(value) {
        let low = 0;
        let high = this.values.length - 1;

        while (low <= high) {
            const middle = low + ((high - low) >> 1);

            if (this.values[middle] === value)
                return this.levels[middle];

            if (this.values[middle] < value)
                low = middle + 1;
            else
                high = middle - 1;
        }

        // Between two reference values, or beyond them all: everything smaller is below.
        return low === 0 ? 0 : this.through[low - 1] / this.totalWeight;
    }
}

/** The weighted share of reference values below the value. Equal values count half. */
function shareBelow(reference, weights, totalWeight, value) {
    let below = 0;

    for (let i = 0; i < reference.length; i++) {
        if (reference[i] < value)
            below += weights[i];
        else if (reference[i] === value)
            below += weights[i] / 2;
    }

    return below / totalWeight;
}

/** The weighted median of the reference values, which are visited in rising order. */
function median(reference, ascending, weights, totalWeight) {
    let passed = 0;

    for (const i of ascending) {
        passed += weights[i];

        if (passed >= totalWeight / 2)
            return reference[i];
    }

    return reference[ascending[ascending.length - 1]];
}

/**
 * A weight for every reference map such that each star level carries the same total weight. Without it
 * the level scale would be decided by whichever star ratings happen to be most common among the
 * reference maps, and nearly every hard map would sit at its very top.
 */
function levelWeightsOf(starRatings) {
    const step = 0.05;
    const steps = roundHalfEven((highestLevelStars - lowestLevelStars) / step) + 1;
    const stepOf = stars => roundHalfEven((Math.min(highestLevelStars, Math.max(lowestLevelStars, stars)) - lowestLevelStars) / step);

    const count = new Array(steps).fill(0);

    for (const stars of starRatings)
        count[stepOf(stars)]++;

    // How many reference maps there are around each star level.
    const crowd = new Array(steps).fill(0);

    for (let a = 0; a < steps; a++) {
        for (let b = 0; b < steps; b++) {
            const difference = (a - b) * step / levelBandwidth;
            crowd[a] += count[b] * Math.exp(-0.5 * difference * difference);
        }
    }

    return starRatings.map(stars => 1 / crowd[stepOf(stars)]);
}

/**
 * The maps a beatmap is compared with: tournament mappool maps and ranked maps. The star rating is used
 * for two things only: to pick out maps of similar rating, so that a percentile answers "how much more
 * of this does the map have than its star rating would suggest", and to give every star level the same
 * say in the level scale.
 */
export class ReferenceMaps {
    /**
     * @param text the reference table: a header line naming the columns, then one line per map
     * @param indicators the indicators' names, in their order
     * @param axes the radar's axes: { name, indicators: [names] }
     */
    constructor(text, indicators, axes) {
        this.indicators = indicators;
        this.axes = axes;

        const lines = text.split(/\r\n|\n|\r/);
        const columns = lines[0].split('\t');
        const stars = [];
        const values = indicators.map(() => []);

        // Columns are matched by name so the file survives indicators being added or reordered.
        for (const line of lines.slice(1)) {
            if (line.length === 0)
                continue;

            const cells = line.split('\t');
            const row = new Array(indicators.length).fill(0);
            let starRating = 0;

            for (let c = 0; c < Math.min(columns.length, cells.length); c++) {
                const value = Number(cells[c]);

                if (columns[c] === 'StarRating')
                    starRating = value;
                else if (indicators.includes(columns[c]))
                    row[indicators.indexOf(columns[c])] = value;
            }

            stars.push(starRating);
            row.forEach((value, k) => values[k].push(value));
        }

        this.starRatings = stars;
        this.valuesByIndicator = values;
        this.count = stars.length;

        this.levelWeights = levelWeightsOf(stars);
        this.totalLevelWeight = this.levelWeights.reduce((total, weight) => total + weight, 0);
        this.ascending = values.map(orderOf);
        this.levelScales = values.map((reference, k) => new LevelScale(reference, this.ascending[k], this.levelWeights, this.totalLevelWeight));

        // For the axes that stand for several indicators: every reference map's highest level among
        // them, and the maps by that, rising.
        this.sharedAxes = new Map();

        for (const axis of axes) {
            if (axis.indicators.length < 2 || this.count === 0)
                continue;

            const highest = new Array(this.count).fill(0);

            for (const indicator of axis.indicators) {
                const k = indicators.indexOf(indicator);
                const levels = this.levelsOfAll(k);

                for (let i = 0; i < this.count; i++) {
                    if (values[k][i] > 0)
                        highest[i] = Math.max(highest[i], levels[i]);
                }
            }

            this.sharedAxes.set(axis.name, { highest, ascending: orderOf(highest) });
        }
    }

    /** The level of every reference map for one indicator. */
    levelsOfAll(k) {
        return this.valuesByIndicator[k].map(value => this.levelScales[k].levelOf(value));
    }

    /**
     * Compares a map's indicator values with the reference maps. All shares are 0 to 1.
     *
     * @returns percentiles (per indicator, the share of reference maps of similar star rating with a
     * lower value), levels (the share of all reference maps with a lower value, every star level counting
     * equally), typical (the level of a typical map of similar star rating), and per radar axis the level
     * it shows and where a typical map of similar star rating is on it
     */
    compare(starRating, values) {
        const percentiles = {};
        const levels = {};
        const typical = {};
        const axes = {};

        if (this.count === 0)
            return { percentiles, levels, typical, axes };

        const similar = new Array(this.count);
        let totalSimilar = 0;

        // Where reference maps are sparse (the very top and bottom of the scale), "similar" is widened
        // until enough of them count.
        for (let bandwidth = starRatingBandwidth; totalSimilar < minimumSimilarMaps && bandwidth < 20; bandwidth *= 1.5) {
            totalSimilar = 0;

            for (let i = 0; i < this.count; i++) {
                const difference = (this.starRatings[i] - starRating) / bandwidth;

                similar[i] = Math.exp(-0.5 * difference * difference);
                totalSimilar += similar[i];
            }
        }

        this.indicators.forEach((indicator, k) => {
            const reference = this.valuesByIndicator[k];

            typical[indicator] = this.levelScales[k].levelOf(median(reference, this.ascending[k], similar, totalSimilar));
            percentiles[indicator] = shareBelow(reference, similar, totalSimilar, values[indicator]);
            levels[indicator] = this.levelScales[k].levelOf(values[indicator]);
        });

        for (const axis of this.axes) {
            const shared = this.sharedAxes.get(axis.name);

            if (!shared) {
                axes[axis.name] = { level: levels[axis.indicators[0]], typical: typical[axis.indicators[0]] };
                continue;
            }

            // An axis that stands for several indicators shows the highest of their levels, ranked once
            // more among all reference maps, each of which is taken by its own highest. An indicator the
            // map has none of counts as the lowest level there.
            const highest = Math.max(...axis.indicators.map(indicator => values[indicator] > 0 ? levels[indicator] : 0));

            axes[axis.name] = {
                level: shareBelow(shared.highest, this.levelWeights, this.totalLevelWeight, highest),
                typical: shareBelow(shared.highest, this.levelWeights, this.totalLevelWeight, median(shared.highest, shared.ascending, similar, totalSimilar)),
            };
        }

        return { percentiles, levels, typical, axes };
    }
}
