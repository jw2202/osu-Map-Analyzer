// Reads a .osu file into the objects a player meets: where each one is, with stacking applied, when it is
// hit, and for a slider how long and how fast it is.
//
// This follows osu!lazer's own code step by step (decoder, slider paths, stacking; the version the C#
// engine uses, 2026.1204.0), because the numbers measured from the objects have to come out the same as
// there. lazer does much of this in single-precision numbers and the results depend on it, so every such
// step is rounded to single precision here too: that is what all the Math.fround calls are. Where lazer
// gives up on a line of the file (a number that will not parse), that line is skipped here as well.

const f = Math.fround;

const firstLazerVersion = 128;
const latestVersion = 14;
const largestCoordinate = 131072;
const largestNumber = 2147483647;

/** A beatmap file that cannot be read at all. The message is the one lazer would give, more or less. */
export class BeatmapError extends Error {
}

// ---- numbers, parsed as .NET parses them ----

// Anything else in the place of a number makes lazer skip the line it is on.
class LineError extends Error {
}

function parseDouble(text, limit = largestNumber, allowNaN = false) {
    const trimmed = text.trim();
    let value;

    if (/^[+-]?(?:\d[\d,]*\.?\d*|\.\d+)(?:[eE][+-]?\d+)?$/.test(trimmed))
        value = Number(trimmed.replace(/,/g, ''));
    else if (/^[+-]?infinity$/i.test(trimmed))
        value = trimmed[0] === '-' ? -Infinity : Infinity;
    else if (/^[+-]?nan$/i.test(trimmed))
        value = NaN;
    else
        throw new LineError(`not a number: ${text}`);

    if (value < -limit || value > limit)
        throw new LineError(`out of range: ${text}`);

    if (!allowNaN && Number.isNaN(value))
        throw new LineError('not a number');

    return value;
}

function parseSingle(text, limit = 2147483648) {
    const value = f(parseDouble(text, Infinity, true));

    if (value < -limit || value > limit)
        throw new LineError(`out of range: ${text}`);

    if (Number.isNaN(value))
        throw new LineError('not a number');

    return value;
}

function parseInteger(text) {
    const trimmed = text.trim();

    if (!/^[+-]?\d+$/.test(trimmed))
        throw new LineError(`not a whole number: ${text}`);

    const value = Number(trimmed);

    if (value < -largestNumber || value > largestNumber)
        throw new LineError(`out of range: ${text}`);

    return value;
}

/** A character of a string that has to be there; lazer fails on the line otherwise. */
function characterAt(text, index) {
    if (text === undefined || index >= text.length)
        throw new LineError('missing');

    return text[index];
}

function field(fields, index) {
    if (index >= fields.length)
        throw new LineError('missing');

    return fields[index];
}

const clamp = (value, low, high) => value < low ? low : value > high ? high : value;

// ---- vectors of single-precision numbers, as [x, y] ----

const add = (a, b) => [f(a[0] + b[0]), f(a[1] + b[1])];
const subtract = (a, b) => [f(a[0] - b[0]), f(a[1] - b[1])];
const scaled = (a, factor) => [f(a[0] * factor), f(a[1] * factor)];
const divided = (a, divisor) => [f(a[0] / divisor), f(a[1] / divisor)];
const same = (a, b) => a[0] === b[0] && a[1] === b[1];
const lengthSquared = a => f(f(a[0] * a[0]) + f(a[1] * a[1]));
const length = a => f(Math.sqrt(lengthSquared(a)));
const dot = (a, b) => f(f(a[0] * b[0]) + f(a[1] * b[1]));

function distance(a, b) {
    const x = f(b[0] - a[0]);
    const y = f(b[1] - a[1]);

    return f(Math.sqrt(f(f(x * x) + f(y * y))));
}

const almostZeroSingle = value => Math.abs(f(0 - value)) <= f(1e-3);
const almostEqual = (a, b) => Math.abs(a - b) <= 1e-7;

// ---- slider paths ----

const catmull = 'catmull';
const bSpline = 'b-spline';
const linear = 'linear';
const perfectCurve = 'perfect curve';

const bezierTolerance = f(0.25);
const circularArcTolerance = f(0.1);
const catmullDetail = 50;

/** Whether the three points lie on one line, as far as osu!stable could tell. */
function isLinear(p0, p1, p2) {
    return almostZeroSingle(f(f(f(p1[1] - p0[1]) * f(p2[0] - p0[0])) - f(f(p1[0] - p0[0]) * f(p2[1] - p0[1]))));
}

/** The circle through three points: null if they are too nearly on one line to have one. */
function circularArc(points) {
    const [a, b, c] = points;

    if (almostZeroSingle(f(f(f(b[1] - a[1]) * f(c[0] - a[0])) - f(f(b[0] - a[0]) * f(c[1] - a[1])))))
        return null;

    const d = f(2 * f(f(f(a[0] * subtract(b, c)[1]) + f(b[0] * subtract(c, a)[1])) + f(c[0] * subtract(a, b)[1])));
    const aSquared = lengthSquared(a);
    const bSquared = lengthSquared(b);
    const cSquared = lengthSquared(c);

    const centre = divided([
        f(f(f(aSquared * subtract(b, c)[1]) + f(bSquared * subtract(c, a)[1])) + f(cSquared * subtract(a, b)[1])),
        f(f(f(aSquared * subtract(c, b)[0]) + f(bSquared * subtract(a, c)[0])) + f(cSquared * subtract(b, a)[0])),
    ], d);

    const fromA = subtract(a, centre);
    const fromC = subtract(c, centre);
    const radius = length(fromA);
    const thetaStart = Math.atan2(fromA[1], fromA[0]);
    let thetaEnd = Math.atan2(fromC[1], fromC[0]);

    while (thetaEnd < thetaStart)
        thetaEnd += 2 * Math.PI;

    let direction = 1;
    let thetaRange = thetaEnd - thetaStart;

    // Which way round the circle the arc goes depends on which side of the line from a to c b lies.
    const across = subtract(c, a);

    if (dot([across[1], -across[0]], subtract(b, a)) < 0) {
        direction = -direction;
        thetaRange = 2 * Math.PI - thetaRange;
    }

    return { centre, radius, thetaStart, thetaRange, direction };
}

function arcPointCount(arc) {
    if (f(2 * arc.radius) <= circularArcTolerance)
        return 2;

    return Math.max(2, Math.ceil(arc.thetaRange / (2 * Math.acos(f(1 - f(circularArcTolerance / arc.radius))))));
}

function circularArcToPoints(points) {
    const arc = circularArc(points);

    if (arc === null)
        return bSplineToPoints(points, Math.max(1, points.length - 1));

    const count = arcPointCount(arc);
    const output = [];

    for (let i = 0; i < count; i++) {
        const fraction = i / (count - 1);
        const theta = arc.thetaStart + arc.direction * fraction * arc.thetaRange;

        output.push(add(arc.centre, scaled([f(Math.cos(theta)), f(Math.sin(theta))], arc.radius)));
    }

    return output;
}

function catmullPoint(v1, v2, v3, v4, t) {
    const t2 = f(t * t);
    const t3 = f(t * t2);

    const along = axis => {
        const a = f(2 * v2[axis]);
        const b = f(f(-v1[axis] + v3[axis]) * t);
        const c = f(f(f(f(f(2 * v1[axis]) - f(5 * v2[axis])) + f(4 * v3[axis])) - v4[axis]) * t2);
        const d = f(f(f(f(-v1[axis] + f(3 * v2[axis])) - f(3 * v3[axis])) + v4[axis]) * t3);

        return f(0.5 * f(f(f(a + b) + c) + d));
    };

    return [along(0), along(1)];
}

function catmullToPoints(points) {
    const output = [];

    for (let i = 0; i < points.length - 1; i++) {
        const v1 = i > 0 ? points[i - 1] : points[i];
        const v2 = points[i];
        const v3 = points[i + 1];
        const v4 = i < points.length - 2 ? points[i + 2] : subtract(add(v3, v3), v2);

        for (let c = 0; c < catmullDetail; c++) {
            output.push(catmullPoint(v1, v2, v3, v4, f(c / catmullDetail)));
            output.push(catmullPoint(v1, v2, v3, v4, f((c + 1) / catmullDetail)));
        }
    }

    return output;
}

/** Cuts a B-spline into the bezier curves it is made of, in order. A degree as high as it goes is one bezier. */
function bSplineToBeziers(controlPoints, degree) {
    const pointCount = controlPoints.length - 1;
    const points = controlPoints.map(point => point.slice());

    if (degree === pointCount)
        return [points];

    const beziers = [];

    for (let i = 0; i < pointCount - degree; i++) {
        const bezier = new Array(degree + 1);

        bezier[0] = points[i];

        // The knot is inserted degree - 1 times, changing the points that follow as it goes.
        for (let j = 0; j < degree - 1; j++) {
            bezier[j + 1] = points[i + 1];

            for (let k = 1; k < degree - j; k++) {
                const l = Math.min(k, pointCount - degree - i);

                points[i + k] = divided(add(scaled(points[i + k], l), points[i + k + 1]), l + 1);
            }
        }

        bezier[degree] = points[i + 1];
        beziers.push(bezier);
    }

    beziers.push(points.slice(pointCount - degree));
    return beziers;
}

function bezierIsFlatEnough(points) {
    for (let i = 1; i < points.length - 1; i++) {
        if (lengthSquared(add(subtract(points[i - 1], scaled(points[i], 2)), points[i + 1])) > f(f(bezierTolerance * bezierTolerance) * 4))
            return false;
    }

    return true;
}

// Splits a bezier in two. When the buffer for the midpoints is also the one for the right half, as it is
// where this is used to approximate, the right half is left in it: lazer relies on that, so it is kept.
function bezierSubdivide(points, left, right, midpoints, count) {
    for (let i = 0; i < count; i++)
        midpoints[i] = points[i];

    for (let i = 0; i < count; i++) {
        left[i] = midpoints[0];
        right[count - i - 1] = midpoints[count - i - 1];

        for (let j = 0; j < count - i - 1; j++)
            midpoints[j] = divided(add(midpoints[j], midpoints[j + 1]), 2);
    }
}

function bezierApproximate(points, output, buffer1, buffer2, count) {
    const left = buffer2;
    const right = buffer1;

    bezierSubdivide(points, left, right, buffer1, count);

    for (let i = 0; i < count - 1; i++)
        left[count + i] = right[i + 1];

    output.push(points[0]);

    for (let i = 1; i < count - 1; i++) {
        const index = 2 * i;

        output.push(scaled(add(add(left[index - 1], scaled(left[index], 2)), left[index + 1]), 0.25));
    }
}

function bSplineToPoints(controlPoints, degree) {
    if (controlPoints.length < 2)
        return controlPoints.length === 0 ? [] : [controlPoints[0]];

    degree = Math.min(degree, controlPoints.length - 1);

    const output = [];
    const pointCount = controlPoints.length - 1;

    // The curves not yet flat enough, the next one to look at last. A stack rather than recursion.
    const toFlatten = bSplineToBeziers(controlPoints, degree).reverse();
    const freeBuffers = [];

    const buffer1 = new Array(degree + 1);
    const buffer2 = new Array(degree * 2 + 1);
    const leftChild = buffer2;

    while (toFlatten.length > 0) {
        const parent = toFlatten.pop();

        if (bezierIsFlatEnough(parent)) {
            bezierApproximate(parent, output, buffer1, buffer2, degree + 1);
            freeBuffers.push(parent);
            continue;
        }

        const rightChild = freeBuffers.length > 0 ? freeBuffers.pop() : new Array(degree + 1);

        bezierSubdivide(parent, leftChild, rightChild, buffer1, degree + 1);

        for (let i = 0; i < degree + 1; i++)
            parent[i] = leftChild[i];

        toFlatten.push(rightChild);
        toFlatten.push(parent);
    }

    output.push(controlPoints[pointCount]);
    return output;
}

function compareNumbers(a, b) {
    if (a < b)
        return -1;

    if (a > b)
        return 1;

    if (a === b)
        return 0;

    return Number.isNaN(a) ? (Number.isNaN(b) ? 0 : -1) : 1;
}

/** Where a value is in a rising list, or the complement of where it would go: as .NET's lists search. */
function binarySearch(list, value) {
    let low = 0;
    let high = list.length - 1;

    while (low <= high) {
        const middle = low + ((high - low) >> 1);
        const order = compareNumbers(list[middle], value);

        if (order === 0)
            return middle;

        if (order < 0)
            low = middle + 1;
        else
            high = middle - 1;
    }

    return ~low;
}

/**
 * A slider's path: its control points turned into a line of short straight pieces, cut or stretched to
 * the length the file gives for it.
 */
class SliderPath {
    /**
     * @param controlPoints positions relative to the slider's start; one with a type begins a new segment
     * @param expectedDistance the length the file gives, or null
     * @param optimiseCatmull whether catmull segments are thinned the way osu!stable draws them
     */
    constructor(controlPoints, expectedDistance, optimiseCatmull) {
        this.points = [];
        this.cumulativeLength = [];
        this.optimisedLength = 0;

        this.calculatePath(controlPoints, optimiseCatmull);
        this.calculateLength(expectedDistance);
    }

    get distance() {
        return this.cumulativeLength.length === 0 ? 0 : this.cumulativeLength[this.cumulativeLength.length - 1];
    }

    calculatePath(controlPoints, optimiseCatmull) {
        const count = controlPoints.length;

        if (count === 0)
            return;

        const vertices = controlPoints.map(point => point.position);
        let start = 0;

        for (let i = 0; i < count; i++) {
            if (controlPoints[i].type === null && i < count - 1)
                continue;

            // The current vertex ends the segment.
            const segment = vertices.slice(start, i + 1);
            const type = controlPoints[start].type ?? { kind: linear, degree: null };

            if (segment.length === 1)
                this.points.push(segment[0]);
            else if (segment.length > 1) {
                const subPath = this.calculateSubPath(segment, type, optimiseCatmull);

                // The first vertex is left out if it is where the segment before ended.
                const skipFirst = this.points.length > 0 && subPath.length > 0 && same(this.points[this.points.length - 1], subPath[0]);

                for (let j = skipFirst ? 1 : 0; j < subPath.length; j++)
                    this.points.push(subPath[j]);
            }

            start = i;
        }
    }

    calculateSubPath(points, type, optimiseCatmull) {
        switch (type.kind) {
            case linear:
                return points.slice();

            case perfectCurve: {
                if (points.length !== 3)
                    break;

                const arc = circularArc(points);

                if (arc === null)
                    break;

                // An arc that would take a thousand pieces or more is drawn as a bezier instead.
                if (arcPointCount(arc) >= 1000)
                    break;

                const subPath = circularArcToPoints(points);

                if (subPath.length === 0)
                    break;

                return subPath;
            }

            case catmull: {
                const subPath = catmullToPoints(points);

                if (!optimiseCatmull)
                    return subPath;

                // osu!stable only keeps pieces that are 6 pixels apart when it draws a path. It matters
                // for catmull paths, which bulge around repeated points; the length taken out is kept
                // so that the path is not stretched again to make up for it.
                const optimised = [];
                let lastStart = null;
                let removedSinceStart = 0;

                for (let i = 0; i < subPath.length; i++) {
                    if (lastStart === null) {
                        optimised.push(subPath[i]);
                        lastStart = subPath[i];
                        continue;
                    }

                    const fromStart = distance(lastStart, subPath[i]);

                    removedSinceStart += distance(subPath[i - 1], subPath[i]);

                    if (fromStart > 6 || (i + 1) % (catmullDetail * 2) === 0 || i === subPath.length - 1) {
                        optimised.push(subPath[i]);
                        this.optimisedLength += removedSinceStart - fromStart;

                        lastStart = null;
                        removedSinceStart = 0;
                    }
                }

                return optimised;
            }
        }

        return bSplineToPoints(points, type.degree ?? points.length);
    }

    calculateLength(expectedDistance) {
        const points = this.points;
        const cumulative = this.cumulativeLength;
        let calculated = this.optimisedLength;

        cumulative.push(0);

        for (let i = 0; i < points.length - 1; i++) {
            calculated += length(subtract(points[i + 1], points[i]));
            cumulative.push(calculated);
        }

        if (expectedDistance === null || calculated === expectedDistance)
            return;

        // In osu!stable a path whose last two points are the same is not stretched.
        if (points.length >= 2 && same(points[points.length - 1], points[points.length - 2]) && expectedDistance > calculated) {
            cumulative.push(calculated);
            return;
        }

        // The last length is always wrong.
        cumulative.pop();

        let endIndex = points.length - 1;

        if (calculated > expectedDistance) {
            // The path is shortened: the lengths past the wanted one go, and their pieces with them.
            while (cumulative.length > 0 && cumulative[cumulative.length - 1] >= expectedDistance) {
                cumulative.pop();
                points.splice(endIndex--, 1);
            }
        }

        if (endIndex <= 0) {
            // The wanted length is zero or less.
            cumulative.push(0);
            return;
        }

        // The last piece is shortened or lengthened along its own direction.
        const piece = subtract(points[endIndex], points[endIndex - 1]);
        const direction = scaled(piece, f(1 / length(piece)));

        points[endIndex] = add(points[endIndex - 1], scaled(direction, f(expectedDistance - cumulative[cumulative.length - 1])));
        cumulative.push(expectedDistance);
    }

    /** The point a share (0 to 1) of the way along the path. */
    positionAt(progress) {
        const d = clamp(progress, 0, 1) * this.distance;
        let i = binarySearch(this.cumulativeLength, d);

        if (i < 0)
            i = ~i;

        const points = this.points;

        if (points.length === 0)
            return [0, 0];

        if (i <= 0)
            return points[0];

        if (i >= points.length)
            return points[points.length - 1];

        const p0 = points[i - 1];
        const p1 = points[i];
        const d0 = this.cumulativeLength[i - 1];
        const d1 = this.cumulativeLength[i];

        // Two points almost on top of each other: nothing to divide by.
        if (almostEqual(d0, d1))
            return p0;

        return add(p0, scaled(subtract(p1, p0), f((d - d0) / (d1 - d0))));
    }
}

function pathTypeOf(text) {
    switch (text[0]) {
        case 'B': {
            const degree = text.length > 1 && /^\s*[+-]?\d+\s*$/.test(text.slice(1)) ? Number(text.slice(1)) : 0;

            return { kind: bSpline, degree: degree > 0 && degree <= largestNumber ? degree : null };
        }

        case 'L':
            return { kind: linear, degree: null };

        case 'P':
            return { kind: perfectCurve, degree: null };

        default:
            return { kind: catmull, degree: null };
    }
}

const sameType = (a, b) => a.kind === b.kind && a.degree === b.degree;

/**
 * One stretch of a slider's point list, all of one type, as control points. Two points in a row at the
 * same place start a new segment of that type, which is how the format writes a corner.
 */
function convertPoints(type, points, endPoint, version) {
    const vertices = points.map(position => ({ position, type: null }));

    // The rules for perfect curves that are not really ones, to match osu!stable.
    if (type.kind === perfectCurve) {
        const endPointLength = endPoint === null ? 0 : 1;

        if (version < firstLazerVersion) {
            if (vertices.length + endPointLength !== 3)
                type = { kind: bSpline, degree: null };
            else if (isLinear(points[0], points[1], endPoint ?? points[2]))
                type = { kind: linear, degree: null };
        } else if (vertices.length + endPointLength > 3)
            type = { kind: bSpline, degree: null };
    }

    vertices[0].type = type;

    const segments = [];
    let startIndex = 0;
    let endIndex = 0;

    while (++endIndex < vertices.length) {
        if (!same(vertices[endIndex].position, vertices[endIndex - 1].position))
            continue;

        // Old catmull sliders have no segments; only a doubled first point is taken as one.
        if (type.kind === catmull && endIndex > 1 && version < firstLazerVersion)
            continue;

        // The last point of a stretch cannot start a new segment.
        if (endIndex === vertices.length - 1)
            continue;

        vertices[endIndex - 1].type = type;
        segments.push(vertices.slice(startIndex, endIndex));

        // The doubled point itself is left out: it is where the segment just closed ended.
        startIndex = endIndex + 1;
    }

    if (startIndex < endIndex)
        segments.push(vertices.slice(startIndex, endIndex));

    return segments;
}

/** A slider's point text ("B|100:120|140:80|...") as control points relative to its start. */
function convertPathString(text, start, version) {
    const points = [];
    const explicitSegments = [];

    for (const part of text.split('|')) {
        if (/\p{L}/u.test(characterAt(part, 0))) {
            // A letter starts a segment of that type.
            explicitSegments.push({ type: pathTypeOf(part), startIndex: points.length });

            // The first segment begins at the slider's own position.
            if (points.length === 0)
                points.push([0, 0]);
        } else {
            const coordinates = part.split(':');
            const x = parseSingle(field(coordinates, 0), largestCoordinate);
            const y = parseSingle(field(coordinates, 1), largestCoordinate);

            points.push(subtract(version >= firstLazerVersion ? [x, y] : [Math.trunc(x), Math.trunc(y)], start));
        }
    }

    const controlPoints = [];

    for (let i = 0; i < explicitSegments.length; i++) {
        const from = explicitSegments[i].startIndex;
        const last = i === explicitSegments.length - 1;
        const to = last ? points.length : explicitSegments[i + 1].startIndex;

        for (const segment of convertPoints(explicitSegments[i].type, points.slice(from, to), last ? null : (points[to] ?? null), version))
            controlPoints.push(...segment);
    }

    return controlPoints;
}

// ---- timing points and slider speed points ----

const defaultBeatLength = 1000;
const defaultSpeedPoint = { sliderVelocity: 1, generateTicks: true };

/** The latest entry of a list ordered by time that is not after the given time, or -1. */
function indexAt(list, time) {
    let low = 0;
    let high = list.length - 1;

    while (low <= high) {
        const middle = low + ((high - low) >> 1);

        if (list[middle].time <= time)
            low = middle + 1;
        else
            high = middle - 1;
    }

    return low - 1;
}

function place(list, entry) {
    const index = indexAt(list, entry.time);

    if (index >= 0 && list[index].time === entry.time)
        list[index] = entry;
    else
        list.splice(index + 1, 0, entry);
}

class ControlPoints {
    constructor() {
        this.timing = [];
        this.speed = [];
    }

    addTiming(time, beatLength) {
        place(this.timing, { time, beatLength });
    }

    // A point that changes nothing where it is put is not kept, which matters when a later line of the
    // file puts another point before it.
    addSpeed(time, point) {
        const existing = this.speedAt(time);

        if (existing.sliderVelocity === point.sliderVelocity && existing.generateTicks === point.generateTicks)
            return;

        place(this.speed, { time, ...point });
    }

    /** The beat length in force at a time. Before the first timing point it is that point's. */
    beatLengthAt(time) {
        const index = indexAt(this.timing, time);

        if (index >= 0)
            return this.timing[index].beatLength;

        return this.timing.length > 0 ? this.timing[0].beatLength : defaultBeatLength;
    }

    speedAt(time) {
        const index = indexAt(this.speed, time);
        return index >= 0 ? this.speed[index] : defaultSpeedPoint;
    }
}

// ---- the file ----

const sections = ['General', 'Editor', 'Metadata', 'Difficulty', 'Events', 'TimingPoints', 'Colours', 'HitObjects', 'Variables', 'Fonts', 'CatchTheBeat', 'Mania'];

function sectionOf(name) {
    const index = sections.indexOf(name);

    if (index >= 0)
        return name;

    // A number is taken as the section in that place; anything else falls back to the first.
    if (/^\s*[+-]?\d+\s*$/.test(name) && Number(name) >= 0 && Number(name) < sections.length)
        return sections[Number(name)];

    return sections[0];
}

function keyAndValue(line) {
    const colon = line.indexOf(':');

    return colon < 0 ? [line.trim(), ''] : [line.slice(0, colon).trim(), line.slice(colon + 1).trim()];
}

/** The sample part of an object's line holds nothing that is needed, but a bad number in it loses the object. */
function checkSampleBanks(text, banksOnly = false) {
    if (text === undefined || text.length === 0)
        return;

    const parts = text.split(':');

    parseInteger(field(parts, 0));
    parseInteger(field(parts, 1));

    if (banksOnly)
        return;

    if (parts.length > 2)
        parseInteger(parts[2]);

    if (parts.length > 3)
        parseInteger(parts[3]);
}

const circleKind = 'circle';
const sliderKind = 'slider';
const spinnerKind = 'spinner';

function parseHitObject(line, version, offset) {
    const fields = line.split(',');

    const x = clamp(parseSingle(field(fields, 0), largestCoordinate), 0, 512);
    const y = clamp(parseSingle(field(fields, 1), largestCoordinate), 0, 512);
    const position = version >= firstLazerVersion ? [x, y] : [Math.trunc(x), Math.trunc(y)];
    const startTime = parseDouble(field(fields, 2)) + offset;

    // Without the bits that say "new combo" and how many colours to skip.
    const type = parseInteger(field(fields, 3)) & ~0x70 & ~4;

    parseInteger(field(fields, 4));

    if (type & 1) {
        if (fields.length > 5)
            checkSampleBanks(fields[5]);

        return { kind: circleKind, position, startTime };
    }

    if (type & 2) {
        let repeatCount = parseInteger(field(fields, 6));

        if (repeatCount > 9000)
            throw new LineError('too many repeats');

        // The file counts the first pass along the slider as a repeat.
        repeatCount = Math.max(0, repeatCount - 1);

        let expectedDistance = null;

        if (fields.length > 7) {
            expectedDistance = Math.max(0, parseDouble(fields[7], largestCoordinate));

            if (expectedDistance === 0)
                expectedDistance = null;
        }

        if (fields.length > 10)
            checkSampleBanks(fields[10], true);

        if (fields.length > 9 && fields[9].length > 0) {
            const sets = fields[9].split('|');

            for (let i = 0; i < repeatCount + 2 && i < sets.length; i++)
                checkSampleBanks(sets[i]);
        }

        const controlPoints = convertPathString(field(fields, 5), position, version);

        // A slider of no length cannot have repeats, whatever the file says.
        if (almostEqual(new SliderPath(controlPoints, expectedDistance, false).distance, 0))
            repeatCount = 0;

        return { kind: sliderKind, position, startTime, controlPoints, expectedDistance, repeatCount };
    }

    if (type & 8) {
        const duration = Math.max(0, parseDouble(field(fields, 5)) + offset - startTime);

        if (fields.length > 6)
            checkSampleBanks(fields[6]);

        return { kind: spinnerKind, position: [256, 192], startTime, endTime: startTime + duration };
    }

    if (type & 128) {
        // A held note of another game mode: in osu! it stands in for a spinner.
        let endTime = Math.max(startTime, parseDouble(fields[2]));

        if (fields.length > 5 && fields[5].length > 0) {
            const parts = fields[5].split(':');

            endTime = Math.max(startTime, parseDouble(parts[0]));
            checkSampleBanks(parts.slice(1).join(':'));
        }

        return { kind: spinnerKind, position, startTime, endTime: startTime + (endTime + offset - startTime) };
    }

    throw new LineError('unknown kind of object');
}

function decode(text) {
    const lines = text.replace(/^\uFEFF/, '').split(/\r\n|\n|\r/);
    let first = 0;

    while (first < lines.length && lines[first].trim().length === 0)
        first++;

    if (first >= lines.length)
        throw new BeatmapError('Unknown file format (no content)');

    let version = latestVersion;
    const header = lines[first].trim();

    if (header.startsWith('osu file format v')) {
        try {
            version = parseInteger(header.split('v').pop());
        } catch (error) {
            throw new BeatmapError(`Unknown file format (${header})`);
        }
    }

    // Files of the oldest versions have all their times 24 ms early.
    const offset = version < 5 ? 24 : 0;

    const beatmap = {
        version,
        stackLeniency: f(0.7),
        circleSize: f(5),
        approachRate: f(5),
        overallDifficulty: f(5),
        sliderMultiplier: 1.4,
        controlPoints: new ControlPoints(),
        objects: [],
    };

    let hasApproachRate = false;

    // Lines that set something for one moment are collected until the moment changes: a line that only
    // changes the speed outranks a timing line of the same moment, whichever comes first in the file.
    let pendingTime = 0;
    let pendingTiming = [];
    let pendingSpeed = [];

    const flush = () => {
        if (pendingTiming.length > 0)
            beatmap.controlPoints.addTiming(pendingTime, pendingTiming[pendingTiming.length - 1]);

        if (pendingSpeed.length > 0)
            beatmap.controlPoints.addSpeed(pendingTime, pendingSpeed[pendingSpeed.length - 1]);

        pendingTiming = [];
        pendingSpeed = [];
    };

    const collect = (time, list, point, timingChange) => {
        if (timingChange)
            list.unshift(point);
        else
            list.push(point);

        pendingTime = time;
    };

    const handlers = {
        General(line) {
            const [key, value] = keyAndValue(line);

            if (key === 'StackLeniency')
                beatmap.stackLeniency = parseSingle(value);
        },

        Difficulty(line) {
            const [key, value] = keyAndValue(line);

            switch (key) {
                case 'CircleSize':
                    beatmap.circleSize = parseSingle(value);
                    break;

                case 'OverallDifficulty':
                    beatmap.overallDifficulty = parseSingle(value);

                    // Files from before approach rate existed use this for it.
                    if (!hasApproachRate)
                        beatmap.approachRate = beatmap.overallDifficulty;

                    break;

                case 'ApproachRate':
                    beatmap.approachRate = parseSingle(value);
                    hasApproachRate = true;
                    break;

                case 'SliderMultiplier':
                    beatmap.sliderMultiplier = parseDouble(value);
                    break;

                case 'HPDrainRate':
                    parseSingle(value);
                    break;

                case 'SliderTickRate':
                    parseDouble(value);
                    break;
            }
        },

        TimingPoints(line) {
            const fields = line.split(',');
            const time = parseDouble(field(fields, 0).trim()) + offset;

            // Not a number is allowed here: some beatmaps use it to switch slider ticks off.
            const beatLength = parseDouble(field(fields, 1).trim(), largestNumber, true);
            const speedMultiplier = beatLength < 0 ? 100 / -beatLength : 1;

            if (fields.length >= 3 && characterAt(fields[2], 0) !== '0' && parseInteger(fields[2]) < 1)
                throw new LineError('no such time signature');

            for (let i = 3; i <= 5; i++) {
                if (fields.length > i)
                    parseInteger(fields[i]);
            }

            const timingChange = fields.length >= 7 ? characterAt(fields[6], 0) === '1' : true;

            if (fields.length >= 8)
                parseInteger(fields[7]);

            if (timingChange && Number.isNaN(beatLength))
                throw new LineError('a timing point needs a beat length');

            if (time !== pendingTime)
                flush();

            if (timingChange)
                collect(time, pendingTiming, clamp(beatLength, 6, 60000), true);

            collect(time, pendingSpeed, { sliderVelocity: clamp(speedMultiplier, 0.1, 10), generateTicks: !Number.isNaN(beatLength) }, timingChange);
        },

        HitObjects(line) {
            beatmap.objects.push(parseHitObject(line, version, offset));
        },
    };

    let section = sections[0];

    for (let i = first; i < lines.length; i++) {
        let line = lines[i];

        if (line.trim().length === 0 || line.trimStart().startsWith('//'))
            continue;

        // Not in the metadata, where a song's title may well have "//" in it.
        if (section !== 'Metadata') {
            const comment = line.indexOf('//');

            if (comment > 0)
                line = line.slice(0, comment);
        }

        line = line.trimEnd();

        if (line.startsWith('[') && line.endsWith(']')) {
            section = sectionOf(line.slice(1, -1));
            continue;
        }

        const handler = handlers[section];

        if (!handler)
            continue;

        try {
            handler(line);
        } catch (error) {
            if (!(error instanceof LineError))
                throw error;
        }
    }

    beatmap.circleSize = clamp(beatmap.circleSize, 0, 10);
    beatmap.overallDifficulty = clamp(beatmap.overallDifficulty, 0, 10);
    beatmap.approachRate = clamp(beatmap.approachRate, 0, 10);
    beatmap.sliderMultiplier = clamp(beatmap.sliderMultiplier, 0.4, 3.6);

    flush();

    // Out of order only where someone edited the file by hand; objects of the same time keep their order.
    beatmap.objects.sort((a, b) => compareNumbers(a.startTime, b.startTime));

    return beatmap;
}

// ---- from the file to what is played ----

/** A value of 0 to 10 mapped onto a range given by its values at 0, 5 and 10. */
function difficultyRange(difficulty, atZero, atFive, atTen) {
    if (difficulty > 5)
        return atFive + (atTen - atFive) * ((difficulty - 5) / 5);

    if (difficulty < 5)
        return atFive + (atFive - atZero) * ((difficulty - 5) / 5);

    return atFive;
}

const objectRadius = 64;
const stackDistance = 3;

/** How big objects are for a circle size, including the tiny allowance osu! has always added. */
function scaleOf(circleSize) {
    return f(f(f(1 - f(0.7) * ((circleSize - 5) / 5)) / 2) * f(1.00041));
}

function applyStacking(beatmap, objects, timePreempt) {
    const threshold = f(Math.trunc(timePreempt) * beatmap.stackLeniency);
    const isSpinner = object => object.kind === spinnerKind;
    const isSlider = object => object.kind === sliderKind;

    for (const object of objects)
        object.stackHeight = 0;

    if (beatmap.version < 6) {
        for (let i = 0; i < objects.length; i++) {
            const current = objects[i];

            if (current.stackHeight !== 0 && !isSlider(current))
                continue;

            let startTime = current.endTime;
            let sliderStack = 0;

            for (let j = i + 1; j < objects.length; j++) {
                if (objects[j].startTime - threshold > startTime)
                    break;

                // Where the object is, or for a slider where its path ends.
                const end = isSlider(current) ? add(current.position, current.path.positionAt(1)) : current.position;

                if (distance(objects[j].position, current.position) < stackDistance) {
                    current.stackHeight++;
                    startTime = objects[j].startTime;
                } else if (distance(objects[j].position, end) < stackDistance) {
                    // Under the end of a slider notes go down and right instead of up and left.
                    sliderStack++;
                    objects[j].stackHeight -= sliderStack;
                    startTime = objects[j].startTime;
                }
            }
        }

        return;
    }

    // From the last object back: each one not yet in a stack looks for what lies under it.
    for (let i = objects.length - 1; i > 0; i--) {
        let n = i;
        let objectI = objects[i];

        if (objectI.stackHeight !== 0 || isSpinner(objectI))
            continue;

        if (objectI.kind === circleKind) {
            while (--n >= 0) {
                const objectN = objects[n];

                if (isSpinner(objectN))
                    continue;

                // Whole milliseconds, as osu!stable has them.
                if (Math.trunc(objectI.startTime) - Math.trunc(objectN.endTime) > threshold)
                    break;

                // Circles under the end of a slider go down and right: the slider stays where it is.
                if (isSlider(objectN) && distance(objectN.endPosition, objectI.position) < stackDistance) {
                    const offset = objectI.stackHeight - objectN.stackHeight + 1;

                    for (let j = n + 1; j <= i; j++) {
                        if (distance(objectN.endPosition, objects[j].position) < stackDistance)
                            objects[j].stackHeight -= offset;
                    }

                    // The slider is taken up again as the base of its own stack further on.
                    break;
                }

                if (distance(objectN.position, objectI.position) < stackDistance) {
                    objectN.stackHeight = objectI.stackHeight + 1;
                    objectI = objectN;
                }
            }
        } else if (isSlider(objectI)) {
            // From the first slider of a stack on, everything stacks up and left.
            while (--n >= 0) {
                const objectN = objects[n];

                if (isSpinner(objectN))
                    continue;

                if (objectI.startTime - objectN.startTime > threshold)
                    break;

                if (distance(objectN.endPosition, objectI.position) < stackDistance) {
                    objectN.stackHeight = objectI.stackHeight + 1;
                    objectI = objectN;
                }
            }
        }
    }
}

/**
 * The first "Mode" of the file's [General] section: 0 osu!, 1 taiko, 2 catch, 3 mania. Files from before
 * other modes existed have none and are osu!.
 */
export function readMode(text) {
    let inGeneral = false;

    for (const raw of text.replace(/^\uFEFF/, '').split(/\r\n|\n|\r/)) {
        const line = raw.trim();

        if (line.length > 0 && line[0] === '[') {
            if (inGeneral)
                break;

            inGeneral = line === '[General]';
            continue;
        }

        if (inGeneral && line.startsWith('Mode')) {
            const colon = line.indexOf(':');
            const value = colon > 0 ? line.slice(colon + 1).trim() : '';

            if (/^[+-]?\d+$/.test(value) && Math.abs(Number(value)) <= largestNumber)
                return Number(value);
        }
    }

    return 0;
}

/**
 * The beatmap as it is played without mods.
 *
 * @returns {{ radius: number, objects: object[] }} the circles' radius in osu! pixels and every circle
 * and slider in order (spinners are left out): start and end in milliseconds; x, y, endX, endY with
 * stacking applied; preempt, the time it is on screen before it is hit; and for a slider its path's
 * length in pixels, its repeats and its speed in pixels per millisecond
 */
export function readBeatmap(text) {
    const beatmap = decode(text);
    const scale = scaleOf(beatmap.circleSize);
    const timePreempt = Math.trunc(difficultyRange(beatmap.approachRate, 1800, 1200, 450));

    for (const object of beatmap.objects) {
        if (object.kind !== sliderKind) {
            object.endTime ??= object.startTime;
            object.endPosition = object.position;
            continue;
        }

        const speedMultiplier = beatmap.controlPoints.speedAt(object.startTime).sliderVelocity;

        // osu!stable's arithmetic, single precision in one place, which shows in the result.
        const speedAsBeatLength = -100 / speedMultiplier;
        const beatLengthFactor = speedAsBeatLength < 0 ? clamp(f(-speedAsBeatLength), 10, 1000) / 100 : 1;

        object.path = new SliderPath(object.controlPoints, object.expectedDistance, true);
        object.velocity = 100 * beatmap.sliderMultiplier / (beatmap.controlPoints.beatLengthAt(object.startTime) * beatLengthFactor);
        object.endTime = object.startTime + (object.repeatCount + 1) * object.path.distance / object.velocity;

        // After an odd number of passes the slider ends at the far end of its path, else where it began.
        object.endPosition = add(object.position, object.path.positionAt((object.repeatCount + 1) % 2 === 1 ? 1 : 0));
    }

    applyStacking(beatmap, beatmap.objects, timePreempt);

    const radius = f(objectRadius * scale);

    return {
        radius,
        objects: beatmap.objects.filter(object => object.kind !== spinnerKind).map(object => {
            const stackOffset = f(f(object.stackHeight * scale) * f(-6.4));

            return {
                kind: object.kind,
                start: object.startTime,
                end: object.endTime,
                x: f(object.position[0] + stackOffset),
                y: f(object.position[1] + stackOffset),
                endX: f(object.endPosition[0] + stackOffset),
                endY: f(object.endPosition[1] + stackOffset),
                preempt: timePreempt,
                stack: object.stackHeight,
                distance: object.kind === sliderKind ? object.path.distance : 0,
                repeats: object.kind === sliderKind ? object.repeatCount : 0,
                velocity: object.kind === sliderKind ? object.velocity : 0,
            };
        }),
    };
}
