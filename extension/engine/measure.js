// The raw measurements of one beatmap: everything that can be said from where its objects are and when
// they are hit. The same measurements, step for step, as the C# engine's PatternMeasurement.cs, which says
// why each is what it is. Positions and distances are single-precision numbers there, and here too.

import { roundHalfEven } from './numbers.js';
import { contextOf, angleClasses } from './reference.js';

const f = Math.fround;

// Notes at most this far apart in time count as "quick": 1/4 notes at 115 BPM or faster.
const quickIntervalMs = 130;

// Movements shorter than this are not aimed movements (stacks, sliders ending under the next object).
const minimumAimedDistance = 0.4;

// Two intervals within this share of each other are the same rhythm.
const sameRhythmTolerance = 0.12;

// A stream: at least this many notes in a row, each at most this long after the one before.
const streamIntervalMs = 110;
const streamMinimumNotes = 8;

// From this distance on the notes of a stream are "spaced", and a stream turns by no more than this.
const spacedStreamDistance = 0.8;
const streamLongestTurn = 60;

const sum = values => {
    let total = 0;

    for (const value of values)
        total += value;

    return total;
};

function quantile(values, fraction) {
    const sorted = Float64Array.from(values).sort();
    return sorted.length === 0 ? 0 : sorted[roundHalfEven((sorted.length - 1) * fraction)];
}

/** For each object, the sum of the weights of all objects in the second leading up to it. */
function perSecond(times, weights) {
    const result = new Array(times.length);
    let total = 0;
    let lower = 0;

    for (let i = 0; i < times.length; i++) {
        total += weights[i];

        while (times[lower] <= times[i] - 1000)
            total -= weights[lower++];

        result[i] = total;
    }

    return result;
}

/** The level reached or exceeded during the busiest twentieth of the map. */
const busiest = perSecondValues => quantile(perSecondValues, 0.95);

const degrees = cosine => Math.acos(cosine) * 180 / Math.PI;
const clampUnit = value => value < -1 ? -1 : value > 1 ? 1 : value;

/**
 * @param beatmap what readBeatmap gives: the radius and the objects as played
 * @param clockRate playback rate; all durations are divided by it
 * @returns null if the map has too few objects to say anything about; otherwise the indicator values
 * (all but UnusualAngles, which needs reference data), the turns for that one, and the object count
 */
export function measure(beatmap, clockRate = 1) {
    const objects = beatmap.objects;
    const n = objects.length;

    if (n < 30)
        return null;

    // Lengths are in circle diameters from here on, times in real milliseconds.
    const diameter = f(beatmap.radius * 2);

    const start = objects.map(o => o.start / clockRate);
    const end = objects.map(o => o.end / clockRate);
    const head = objects.map(o => [f(o.x / diameter), f(o.y / diameter)]);
    const tail = objects.map(o => [f(o.endX / diameter), f(o.endY / diameter)]);

    const lengthOf = vector => f(Math.sqrt(f(f(vector[0] * vector[0]) + f(vector[1] * vector[1]))));
    const dot = (a, b) => f(f(a[0] * b[0]) + f(a[1] * b[1]));

    // Movement i takes the cursor from the end of object i-1 to the start of object i.
    const movement = new Array(n).fill(null).map(() => [0, 0]);
    const distance = new Array(n).fill(0);
    const interval = new Array(n).fill(0);
    const travelTime = new Array(n).fill(0);

    // No movement leads to the first object; an interval this long keeps it out of every rhythm test.
    interval[0] = Number.MAX_VALUE;

    for (let i = 1; i < n; i++) {
        movement[i] = [f(head[i][0] - tail[i - 1][0]), f(head[i][1] - tail[i - 1][1])];
        distance[i] = lengthOf(movement[i]);
        interval[i] = Math.max(1, start[i] - start[i - 1]);
        travelTime[i] = Math.max(1, start[i] - end[i - 1]);
    }

    // The turn at object i lies between arriving (movement i) and leaving (movement i+1).
    // interior: 0 = doubling straight back, 180 = carrying straight on.
    const interior = new Array(n).fill(0);
    const turns = new Array(n).fill(false);

    for (let i = 1; i < n - 1; i++) {
        if (distance[i] < minimumAimedDistance || distance[i + 1] < minimumAimedDistance || interval[i] > 500 || interval[i + 1] > 500)
            continue;

        const back = [-movement[i][0], -movement[i][1]];
        const onward = movement[i + 1];

        interior[i] = degrees(clampUnit(f(dot(back, onward) / f(lengthOf(back) * lengthOf(onward)))));
        turns[i] = true;
    }

    const isSlider = objects.map(o => o.kind === 'slider');
    const sliderLength = objects.map((o, i) => isSlider[i] ? o.distance * (o.repeats + 1) / diameter : 0);
    const sliderSpeed = objects.map((o, i) => isSlider[i] ? o.velocity * 1000 * clockRate / diameter : 0);

    const lengthSeconds = Math.max(1, (end[n - 1] - start[0]) / 1000);
    const values = {};

    // ---- aim ----

    let narrow = 0;

    for (let i = 2; i < n; i++) {
        if (turns[i - 1] && interior[i - 1] <= 120 && distance[i] >= 0.5 && distance[i] <= 2 && travelTime[i] <= quickIntervalMs)
            narrow++;
    }

    values.NarrowFastJumps = narrow / n;
    values.SpacedStreams = spacedStreamNotes(n, interval, distance, movement, dot) / n;
    values.SpacingChanges = spacingVariation(n, interval, distance);
    values.AngleChanges = angleChanges(n, interval, interior, turns);
    values.CursorSpeed = busiest(perSecond(start, distance.map((d, i) => d + sliderLength[i])));

    // ---- tapping and stamina ----

    const quickRhythmChange = new Array(n).fill(0);

    for (let i = 2; i < n; i++) {
        const shorter = Math.min(interval[i], interval[i - 1]);
        const longer = Math.max(interval[i], interval[i - 1]);

        // A change of rhythm in which at least one of the two notes follows quickly.
        if (shorter <= quickIntervalMs && longer <= 400 && Math.abs(interval[i] / interval[i - 1] - 1) > 0.15)
            quickRhythmChange[i] = 1;
    }

    values.RhythmChanges = busiest(perSecond(start, quickRhythmChange));
    values.LongestRun = longestRunSeconds(n, start, interval);
    values.TapRate = busiest(perSecond(start, new Array(n).fill(1)));
    values.ObjectCount = n;

    // ---- sliders ----

    const speeds = sliderSpeed.filter((_, i) => isSlider[i]);
    let speedChanges = 0;

    for (let k = 1; k < speeds.length; k++) {
        if (speeds[k] > 0 && speeds[k - 1] > 0 && Math.abs(Math.log(speeds[k] / speeds[k - 1])) > Math.log(1.25))
            speedChanges++;
    }

    values.SliderSpeed = speeds.length > 0 ? quantile(speeds, 0.9) : 0;
    values.SliderTravel = sum(sliderLength.filter(length => length >= 3)) / lengthSeconds;
    values.SliderSpeedChanges = speeds.length >= 10 ? speedChanges / (speeds.length - 1) : 0;
    values.KickSliders = objects.filter((_, i) => isSlider[i] && sliderLength[i] < 1).length / n;

    // ---- reading ----

    // A run of quick, closely spaced notes reads as one shape; unit[i] numbers the shapes.
    const unit = new Array(n).fill(0);

    for (let i = 1; i < n; i++)
        unit[i] = unit[i - 1] + (interval[i] <= quickIntervalMs && distance[i] < 0.7 ? 0 : 1);

    let unitsOnScreen = 0;
    let covered = 0;
    let upper = 0;

    for (let i = 0; i < n; i++) {
        // An object is on screen from its approach time; both sides of this comparison are in map time.
        while (upper < n && objects[upper].start - objects[upper].preempt <= objects[i].start)
            upper++;

        unitsOnScreen += unit[upper - 1] - unit[i];

        // Does the next target already have a later object sitting on the same spot? (Not its direct
        // successor, and late enough that it is not simply the next note of a stack being tapped.)
        for (let j = i + 3; j < upper; j++) {
            if (start[j] - start[i + 1] >= 200 && lengthOf([f(head[j][0] - head[i + 1][0]), f(head[j][1] - head[i + 1][1])]) <= 0.15) {
                covered++;
                break;
            }
        }
    }

    values.OnScreen = unitsOnScreen / n;
    values.Overlaps = covered / n;

    // ---- turns, classified by tempo and spacing, for the comparison of their angles ----
    // (the spacing goes back to pixels here: which angles a hand is used to depends on how far it travels)

    const turnKinds = [];

    for (let i = 1; i < n - 1; i++) {
        if (turns[i])
            turnKinds.push({ context: contextOf(interval[i + 1], distance[i + 1] * diameter), angleClass: Math.min(angleClasses - 1, Math.trunc(interior[i] / 30)) });
    }

    return { values, turns: turnKinds, objectCount: n, lengthSeconds };
}

/**
 * How many notes lie inside a stream, at least spacedStreamDistance from the note before, and are
 * reached by carrying on from the step before rather than by turning away from it.
 */
function spacedStreamNotes(n, interval, distance, movement, dot) {
    let spaced = 0;
    let first = -1; // index of the first movement of the current stream, or -1 when not in one

    // Does step k continue in about the direction of the step before it?
    const carriesOn = k => {
        // After a stack, or at the very start, there is no direction to turn away from.
        if (k < 2 || distance[k - 1] < 0.1)
            return true;

        return degrees(clampUnit(dot(movement[k - 1], movement[k]) / (distance[k - 1] * distance[k]))) <= streamLongestTurn;
    };

    for (let i = 1; i <= n; i++) {
        if (i < n && interval[i] <= streamIntervalMs) {
            if (first < 0)
                first = i;

            continue;
        }

        // Movements first .. i-1 join i - first + 1 notes.
        if (first >= 0 && i - first + 1 >= streamMinimumNotes) {
            for (let k = first; k < i; k++) {
                if (distance[k] >= spacedStreamDistance && carriesOn(k))
                    spaced++;
            }
        }

        first = -1;
    }

    return spaced;
}

/**
 * Within stretches of at least six quick movements in one steady rhythm, how much the spacing varies:
 * the standard deviation of the distances relative to their mean, averaged over the stretches by length.
 */
function spacingVariation(n, interval, distance) {
    let weighted = 0;
    let total = 0;
    let run = [];

    for (let i = 1; i <= n; i++) {
        const qualifies = i < n && interval[i] <= 200 && distance[i] >= 0.2;

        if (qualifies && (run.length === 0 || Math.abs(interval[i] / interval[i - 1] - 1) <= sameRhythmTolerance)) {
            run.push(distance[i]);
            continue;
        }

        if (run.length >= 6) {
            const mean = sum(run) / run.length;
            const deviation = Math.sqrt(sum(run.map(d => (d - mean) * (d - mean))) / run.length);

            weighted += deviation / mean * run.length;
            total += run.length;
        }

        run = [];

        if (qualifies)
            run.push(distance[i]);
    }

    return total > 0 ? weighted / total : 0;
}

/**
 * Among turns taken in a steady rhythm, the share whose angle differs from that of the turn before by
 * more than 45 degrees.
 */
function angleChanges(n, interval, interior, turns) {
    let steady = 0;
    let changed = 0;

    for (let i = 2; i < n - 1; i++) {
        if (!turns[i] || !turns[i - 1] || interval[i] > 300
            || Math.abs(interval[i + 1] / interval[i] - 1) > sameRhythmTolerance || Math.abs(interval[i] / interval[i - 1] - 1) > sameRhythmTolerance)
            continue;

        steady++;

        if (Math.abs(interior[i] - interior[i - 1]) > 45)
            changed++;
    }

    // Too few steady turns to speak of consistency at all.
    return steady >= 20 ? changed / steady : 0;
}

/** The longest stretch of objects that follow each other quickly and at an unchanging rate. */
function longestRunSeconds(n, start, interval) {
    let longest = 0;
    let runStart = -1; // index of the first object of the current run, or -1 when not in one

    for (let i = 1; i < n; i++) {
        if (interval[i] > quickIntervalMs) {
            runStart = -1;
            continue;
        }

        // A change of rate ends the run and starts a new one with this pair of objects.
        if (runStart < 0 || Math.abs(interval[i] / interval[i - 1] - 1) > sameRhythmTolerance)
            runStart = i - 1;

        longest = Math.max(longest, (start[i] - start[runStart]) / 1000);
    }

    return longest;
}
