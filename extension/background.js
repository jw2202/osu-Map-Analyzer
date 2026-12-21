// Analyses beatmaps for the page script: fetches a beatmap's .osu file from the osu! website and runs
// the engine in this folder on it. Nothing else is asked of the network, and nothing leaves the browser.
//
// It happens here rather than in the page script because the engine is a set of modules, which a page
// script cannot be, and so that the file is fetched without the page's cookies.

import { AnalysisError, createAnalyzer } from './engine/analyze.js';
import { decodeFile } from './engine/numbers.js';

const fileAddress = 'https://osu.ppy.sh/osu/';

// The website is asked for one file at a time, and not more often than this.
const spacingMilliseconds = 500;
const longestWaitMilliseconds = 20000;

// Results of this session, by beatmap and checksum. (The browser ends this script when it has been idle
// for a while; what was analysed before that is analysed again when asked for.)
const known = new Map();
const mostKept = 200;

let analyzer = null;
let lastFetch = 0;
let queue = Promise.resolve();

chrome.runtime.onMessage.addListener((message, sender, respond) => {
    if (sender.id !== chrome.runtime.id || !message || message.type !== 'analyze')
        return false;

    analyse(message.beatmap, message.checksum, message.stars).then(respond);

    // The answer comes later.
    return true;
});

function loadAnalyzer() {
    const read = name => fetch(chrome.runtime.getURL(`reference/${name}`)).then(response => response.text());

    analyzer ??= Promise.all([read('reference-maps.tsv'), read('angle-frequency.tsv')]).then(([reference, angles]) => createAnalyzer(reference, angles));
    return analyzer;
}

async function analyse(beatmap, checksum, stars) {
    if (!Number.isInteger(beatmap) || beatmap <= 0 || typeof stars !== 'number' || !Number.isFinite(stars))
        return { ok: false, problem: 'Not a beatmap' };

    const key = `${beatmap}:${typeof checksum === 'string' ? checksum : ''}:${stars}`;

    if (known.has(key))
        return known.get(key);

    let answer;

    try {
        const [engine, file] = await Promise.all([loadAnalyzer(), fetchFile(beatmap)]);
        answer = engine.describe(file, stars);
    } catch (error) {
        if (error instanceof AnalysisError)
            answer = { ok: false, problem: error.message };
        else if (error instanceof FetchError)
            return { ok: false, temporary: true, problem: error.message };
        else {
            console.error(`beatmap ${beatmap} could not be analysed`, error);
            return { ok: false, temporary: true, problem: 'Could not analyse the beatmap' };
        }
    }

    if (known.size >= mostKept)
        known.clear();

    known.set(key, answer);
    return answer;
}

/** The network or the website failing: worth another try later. */
class FetchError extends Error {
}

function fetchFile(beatmap) {
    const fetched = queue.then(async () => {
        const wait = lastFetch + spacingMilliseconds - Date.now();

        if (wait > 0)
            await new Promise(resolve => setTimeout(resolve, wait));

        lastFetch = Date.now();

        let response;

        try {
            response = await fetch(fileAddress + beatmap, { credentials: 'omit', signal: AbortSignal.timeout(longestWaitMilliseconds) });
        } catch (error) {
            throw new FetchError('Could not reach the osu! website');
        }

        if (!response.ok)
            throw new FetchError(`The osu! website answered ${response.status} for this beatmap`);

        const bytes = await response.arrayBuffer();

        // The website answers an unknown beatmap with an empty page rather than an error.
        if (bytes.byteLength === 0)
            throw new FetchError('The osu! website has no file for this beatmap');

        return decodeFile(bytes);
    });

    // One file failing must not hold up the ones after it.
    queue = fetched.catch(() => {});
    return fetched;
}
