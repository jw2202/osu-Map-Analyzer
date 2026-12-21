// Checks this engine against the C# engine, which the overlay uses and which is the one that counts:
// every beatmap of a list is analysed here and held against what the C# engine said about it.
//
//   map-analyze --exact <list of .osu paths> [--objects <directory>] > exact.jsonl      (the C# side)
//   node compare.mjs exact.jsonl [--objects <directory>] [--show N]
//
// Without --objects: the sixteen measured values, the texts the panel shows for them, and everything the
// comparison with the reference maps gives (ranks, levels, radar axes). With it: the objects themselves
// as each engine read them from the file, which is where to look when a value differs.
//
// The star rating is taken from the C# result, as the extension takes it from the website.

import { readFileSync, existsSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { AnalysisError, createAnalyzer } from '../engine/analyze.js';
import { readBeatmap } from '../engine/beatmap.js';
import { format, indicators } from '../engine/indicators.js';
import { decodeFile } from '../engine/numbers.js';

const here = path.dirname(fileURLToPath(import.meta.url));
const [exactPath, ...rest] = process.argv.slice(2);

if (!exactPath) {
    console.error('usage: node compare.mjs <exact.jsonl> [--objects <directory>] [--show N]');
    process.exit(2);
}

const option = (name, fallback) => {
    const index = rest.indexOf(name);
    return index >= 0 && index + 1 < rest.length ? rest[index + 1] : fallback;
};

const objectsDirectory = option('--objects', null);
const show = Number(option('--show', '8'));
const sameShare = 1e-9;

// The two engines must be comparing with the same reference maps.
for (const name of ['reference-maps.tsv', 'angle-frequency.tsv']) {
    const mine = readFileSync(path.join(here, '..', 'reference', name));
    const theirs = path.join(here, '..', '..', 'src', 'OsuMapAnalyzer.Engine', 'Reference', name);

    if (existsSync(theirs) && !mine.equals(readFileSync(theirs))) {
        console.error(`extension/reference/${name} is not the file the C# engine embeds: copy it over first.`);
        process.exit(2);
    }
}

const analyzer = createAnalyzer(
    readFileSync(path.join(here, '..', 'reference', 'reference-maps.tsv'), 'utf8'),
    readFileSync(path.join(here, '..', 'reference', 'angle-frequency.tsv'), 'utf8'));

// Read by its byte order mark, because the file is whatever a shell's ">" made of the C# side's output:
// Windows PowerShell writes UTF-16 there.
const expected = decodeFile(readFileSync(exactPath)).split(/\r?\n/).filter(line => line.length > 0).map(line => JSON.parse(line));

if (expected.length === 0) {
    console.error(`${exactPath} holds no results: nothing to compare.`);
    process.exit(2);
}

const counts = { maps: 0, failedAlike: 0, failedDifferently: 0, thrown: 0, valuesSame: 0, shownSame: 0, comparisonSame: 0, objectsSame: 0, objectsCompared: 0 };
const worstValue = Object.fromEntries(indicators.map(indicator => [indicator.key, { difference: 0, file: null }]));
const notes = [];
const note = text => {
    if (notes.length < show)
        notes.push(text);
};

let worstShare = 0;
let jsMilliseconds = 0;

const relative = (a, b) => a === b ? 0 : Math.abs(a - b) / Math.max(Math.abs(a), Math.abs(b), 1e-300);
const short = file => path.basename(file);

expected.forEach((theirs, index) => {
    counts.maps++;

    let text;

    try {
        text = decodeFile(readFileSync(theirs.file));
    } catch (error) {
        note(`${short(theirs.file)}: cannot read the file here (${error.code})`);
        return;
    }

    let mine = null;
    let problem = null;
    const started = performance.now();

    try {
        mine = analyzer.analyze(text, theirs.ok ? theirs.stars : 0);
    } catch (error) {
        if (error instanceof AnalysisError)
            problem = error.message;
        else {
            counts.thrown++;
            note(`${short(theirs.file)}: this engine failed outright: ${error.stack.split('\n').slice(0, 3).join(' | ')}`);
            return;
        }
    }

    jsMilliseconds += performance.now() - started;

    if (!theirs.ok || problem !== null) {
        // The wording of why a file cannot be read is lazer's there; only the kind of failure has to agree.
        const kind = message => message === null ? 'none' : message.replace(/^Could not read the beatmap.*$/, 'Could not read the beatmap');
        const alike = kind(theirs.ok ? null : theirs.problem) === kind(problem);

        counts[alike ? 'failedAlike' : 'failedDifferently']++;

        if (!alike)
            note(`${short(theirs.file)}: C# says "${theirs.ok ? 'fine' : theirs.problem}", this engine says "${problem ?? 'fine'}"`);

        return;
    }

    if (objectsDirectory !== null)
        compareObjects(theirs.file, text, path.join(objectsDirectory, `${index + 1}.tsv`));

    let valuesSame = true;
    let shownSame = true;

    for (const indicator of indicators) {
        const a = theirs.values[indicator.key];
        const b = mine.values[indicator.key];
        const difference = relative(a, b);

        if (difference !== 0) {
            valuesSame = false;

            if (difference > worstValue[indicator.key].difference)
                worstValue[indicator.key] = { difference, file: theirs.file, theirs: a, mine: b };
        }

        if (theirs.shown[indicator.key] !== format(indicator, b)) {
            shownSame = false;
            note(`${short(theirs.file)}: ${indicator.name} shows "${theirs.shown[indicator.key]}" there and "${format(indicator, b)}" here (${a} / ${b})`);
        }
    }

    let largest = 0;

    for (const indicator of indicators) {
        largest = Math.max(largest,
            Math.abs(theirs.percentiles[indicator.key] - mine.percentiles[indicator.key]),
            Math.abs(theirs.levels[indicator.key] - mine.levels[indicator.key]),
            Math.abs(theirs.typical[indicator.key] - mine.typical[indicator.key]));
    }

    for (const [axis, value] of Object.entries(theirs.axes))
        largest = Math.max(largest, Math.abs(value.level - mine.axes[axis].level), Math.abs(value.typical - mine.axes[axis].typical));

    worstShare = Math.max(worstShare, largest);

    if (valuesSame)
        counts.valuesSame++;

    if (shownSame)
        counts.shownSame++;

    // Sums of thousands of weights, with an exponential in each: the two agree to about fifteen digits.
    if (largest < sameShare)
        counts.comparisonSame++;
    else
        note(`${short(theirs.file)}: a rank or level is off by ${largest.toExponential(2)}`);
});

function compareObjects(file, text, dumpPath) {
    if (!existsSync(dumpPath))
        return;

    counts.objectsCompared++;

    const lines = readFileSync(dumpPath, 'utf8').split(/\r?\n/).filter(line => line.length > 0);
    const columns = lines[0].split('\t');
    const beatmap = readBeatmap(text);

    if (beatmap.objects.length !== lines.length - 1) {
        note(`${short(file)}: ${lines.length - 1} objects there, ${beatmap.objects.length} here`);
        return;
    }

    for (let i = 0; i < beatmap.objects.length; i++) {
        const cells = lines[i + 1].split('\t');
        const theirs = Object.fromEntries(columns.map((column, c) => [column, cells[c]]));
        const mine = { ...beatmap.objects[i], radius: beatmap.radius };

        for (const column of columns) {
            if (theirs[column] === '' || theirs[column] === undefined)
                continue;

            const same = column === 'kind' ? theirs.kind === mine.kind : Number(theirs[column]) === mine[column];

            if (!same) {
                note(`${short(file)}: object ${i + 1} of ${beatmap.objects.length} (${mine.kind} at ${mine.start} ms): ${column} is ${theirs[column]} there, ${mine[column]} here`);
                return;
            }
        }
    }

    counts.objectsSame++;
}

const analysed = counts.maps - counts.failedAlike - counts.failedDifferently - counts.thrown;

console.log(`${counts.maps} maps; ${analysed} analysed by both engines, ${counts.failedAlike} refused by both for the same reason, ${counts.failedDifferently} refused by one only, ${counts.thrown} this engine broke on`);

if (objectsDirectory !== null)
    console.log(`objects: the same in ${counts.objectsSame} of ${counts.objectsCompared} maps`);

console.log(`measured values: all sixteen identical in ${counts.valuesSame} of ${analysed} maps`);
console.log(`texts shown:     identical in ${counts.shownSame} of ${analysed} maps`);
console.log(`ranks, levels and radar axes: within ${sameShare} in ${counts.comparisonSame} of ${analysed} maps (largest difference ${worstShare.toExponential(2)})`);
console.log(`this engine took ${(jsMilliseconds / Math.max(1, analysed)).toFixed(1)} ms a map`);

const differing = Object.entries(worstValue).filter(([, worst]) => worst.difference > 0);

if (differing.length > 0) {
    console.log('largest relative difference per value:');

    for (const [key, worst] of differing)
        console.log(`  ${key.padEnd(20)} ${worst.difference.toExponential(2)}  (${worst.theirs} there, ${worst.mine} here; ${short(worst.file)})`);
}

if (notes.length > 0) {
    console.log(`first differences (${notes.length} shown):`);

    for (const text of notes)
        console.log(`  ${text}`);
}

process.exit(counts.failedDifferently + counts.thrown === 0 && counts.shownSame === analysed && counts.comparisonSame === analysed && (objectsDirectory === null || counts.objectsSame === counts.objectsCompared) ? 0 : 1);
