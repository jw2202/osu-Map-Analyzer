// Packs the overlay into the ZIP file people download: everything it needs to run, so that nothing has
// to be built or installed to use it.
//
//   node tools/pack-overlay.mjs [output folder]
//
// The file is written as osu-map-analyzer-overlay-<version>-win-x64.zip, by default into artifacts/release,
// next to the folder it was packed from. It holds:
//
//   Start overlay.cmd, README.txt   from tools/release
//   LICENSE, THIRD-PARTY-NOTICES.md
//   app/            the overlay published with its own .NET runtime, without the parts of osu! it never loads
//   app/ingame/     the helper that draws inside the game, with the Node.js that runs this script
//   app/licences/   whose packages are in app/, under which terms, with the licence texts
//
// Before it is packed, the published overlay is run once (on a beatmap written here, with the helper only
// pretending) to see that it still works with what was left out.
//
// Needs the .NET SDK, and "npm ci" to have been run in src/OsuMapAnalyzer.Overlay/ingame.

import { spawnSync } from 'node:child_process';
import { copyFileSync, existsSync, mkdirSync, readdirSync, readFileSync, rmSync, statSync, writeFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { zip } from './zip.mjs';

const repository = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const project = path.join(repository, 'src', 'OsuMapAnalyzer.Overlay');
const outputFolder = path.resolve(process.argv[2] ?? path.join(repository, 'artifacts', 'release'));
const staging = path.join(outputFolder, 'overlay');
const app = path.join(staging, 'app');

// What osu! brings along that the overlay never loads. The engine only reads beatmap files and applies
// mods to them; it starts no game, plays no sound and draws nothing with the game's own means. Checked
// by running the engine over 8,396 beatmaps with these files gone: every result came out the same.
// Leaving them out makes the download a good deal smaller and keeps out of it what is under terms of its
// own: the game's artwork and sounds (CC BY-NC 4.0), FFmpeg (LGPL) and BASS (free for non-commercial use).
const unused = [
    [/^osu\.Game\.Resources\.dll$/, "the game's textures, sounds and fonts"],
    [/^(avcodec|avformat|avutil|swscale|swresample)-\d+\.dll$/, 'video decoding (FFmpeg)'],
    [/^bass(_fx|mix|wasapi)?\.dll$/, 'audio (BASS)'],
    [/^libveldrid-spirv\.dll$/, 'shader compilation'],
    [/^realm-wrappers\.dll$/, "the game's database (Realm)"],
    [/^SDL[23]\.dll$/, 'windows and input (SDL)'],
    [/^e_sqlite3\.dll$/, 'SQLite'],
    [/^stbi\.(dll|lib)$/, 'image decoding'],
];

function fail(message) {
    console.error(message);
    process.exit(1);
}

function run(command, args, options = {}) {
    const result = spawnSync(command, args, { encoding: 'utf8', maxBuffer: 64 * 1024 * 1024, ...options });

    if (result.error)
        fail(`${command} could not be started: ${result.error.message}`);

    return result;
}

function megabytes(bytes) {
    return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

/** Every file under a folder, as paths relative to it with "/" between folders. */
function filesIn(folder, prefix = '') {
    return readdirSync(path.join(folder, prefix), { withFileTypes: true }).flatMap(entry =>
        entry.isDirectory() ? filesIn(folder, `${prefix}${entry.name}/`) : [`${prefix}${entry.name}`]);
}

// ---- the version: one number for the overlay and the extension ----

const version = /<Version>([^<]+)<\/Version>/.exec(readFileSync(path.join(repository, 'Directory.Build.props'), 'utf8'))?.[1];

if (!version)
    fail('Directory.Build.props has no <Version>.');

const extensionVersion = JSON.parse(readFileSync(path.join(repository, 'extension', 'manifest.json'), 'utf8')).version;

if (extensionVersion !== version)
    fail(`Directory.Build.props says version ${version}, extension/manifest.json says ${extensionVersion}: they are released together and have to agree.`);

if (!existsSync(path.join(project, 'ingame', 'node_modules', '@asdf-overlay', 'core')))
    fail('The library for drawing inside the game is missing: run "npm ci" in src/OsuMapAnalyzer.Overlay/ingame first.');

// ---- publish ----

rmSync(staging, { recursive: true, force: true });
mkdirSync(app, { recursive: true });

console.log(`publishing the overlay ${version} with its own .NET runtime ...`);

const publish = run('dotnet', [
    'publish', project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    '-p:SatelliteResourceLanguages=en', '-p:DebugType=none', '-p:DebugSymbols=false', '-o', app,
]);

if (publish.status !== 0)
    fail(`dotnet publish failed:\n${publish.stdout}\n${publish.stderr}`);

// ---- leave out what is never loaded ----

const manifestPath = path.join(app, 'lazer-overlay.deps.json');
const manifest = JSON.parse(readFileSync(manifestPath, 'utf8'));
const published = readdirSync(app);
let removedBytes = 0;

for (const [pattern, what] of unused) {
    const matching = published.filter(name => pattern.test(name));

    // A pattern that matches nothing means osu! changed what it brings along: time to look again.
    if (matching.length === 0)
        fail(`Nothing in the published overlay matches ${pattern} (${what}). The list of unused files in this script needs another look.`);

    for (const name of matching) {
        removedBytes += statSync(path.join(app, name)).size;
        rmSync(path.join(app, name));
    }
}

// The list of what the program consists of should not name what is no longer there. While going through
// it: any other native library that came with a package (not with .NET itself) is one nobody has decided
// about yet.
const undecided = [];

for (const targets of Object.values(manifest.targets)) {
    for (const [library, assets] of Object.entries(targets)) {
        for (const kind of ['runtime', 'native']) {
            for (const file of Object.keys(assets[kind] ?? {})) {
                const name = path.posix.basename(file);

                if (unused.some(([pattern]) => pattern.test(name)))
                    delete assets[kind][file];
                else if (kind === 'native' && !library.startsWith('runtimepack.'))
                    undecided.push(`${name} (from ${library})`);
            }
        }
    }
}

if (undecided.length > 0)
    fail(`These native libraries are new in the published overlay:\n  ${undecided.join('\n  ')}\nAdd them to the unused files in this script if the overlay does not load them, or to what is expected here if it does.`);

writeFileSync(manifestPath, JSON.stringify(manifest, null, 2));

console.log(`left out ${megabytes(removedBytes)} of osu! that the overlay never loads`);

// ---- whose work is in the package, and under which terms ----

const licences = path.join(app, 'licences');
const packageFolders = Object.keys(JSON.parse(readFileSync(path.join(project, 'obj', 'project.assets.json'), 'utf8')).packageFolders ?? {});
const shipped = new Map();

for (const targets of Object.values(manifest.targets)) {
    for (const [library, assets] of Object.entries(targets)) {
        const kind = manifest.libraries[library]?.type;
        const files = Object.keys(assets.runtime ?? {}).length + Object.keys(assets.native ?? {}).length;

        if (files > 0 && (kind === 'package' || kind === 'runtimepack'))
            shipped.set(library.replace(/^runtimepack\./, ''), null);
    }
}

const field = (text, pattern) => pattern.exec(text)?.[1]?.replace(/\s+/g, ' ').trim();
const licenceIds = new Set();
const lines = [
    'What is in this folder besides the overlay itself comes from the packages below, each under its own',
    'terms. Where a package brought its licence or notices along, they are in a folder with its name;',
    'the licences that are only named are in the folder "texts".',
    '',
    'osu! depends on more than is listed here. Parts of it that the overlay never loads were left out of',
    "this download: the game's own artwork and sounds, and the libraries for video, audio, windows, input",
    'and its database.',
    '',
];

for (const library of [...shipped.keys()].sort((a, b) => a.localeCompare(b, 'en', { sensitivity: 'base' }))) {
    const [id, packageVersion] = library.split('/');
    const folder = packageFolders.map(root => path.join(root, id.toLowerCase(), packageVersion)).find(existsSync);

    if (!folder)
        fail(`The package ${library} is in the published overlay but not in ${packageFolders.join(' or ')}.`);

    const nuspec = readFileSync(path.join(folder, `${id.toLowerCase()}.nuspec`), 'utf8');
    const expression = field(nuspec, /<license type="expression"[^>]*>([^<]+)<\/license>/);
    const own = readdirSync(folder).filter(name => /^(licen[sc]e|notices?|third.?party.?notices?|copying)/i.test(name) && statSync(path.join(folder, name)).isFile());

    for (const name of own) {
        mkdirSync(path.join(licences, id), { recursive: true });
        copyFileSync(path.join(folder, name), path.join(licences, id, name));
    }

    for (const licenceId of (expression ?? '').split(/\s+(?:OR|AND|WITH)\s+|[()\s]+/).filter(Boolean))
        licenceIds.add(licenceId);

    const terms = expression
        ?? (own.length > 0 ? `see the folder ${id}` : field(nuspec, /<licenseUrl>([^<]+)<\/licenseUrl>/))
        ?? 'not stated in the package; see its project';

    lines.push(`${id} ${packageVersion}`);
    lines.push(`    licence: ${terms}`);

    const by = [field(nuspec, /<authors>([^<]+)<\/authors>/), field(nuspec, /<copyright>([^<]+)<\/copyright>/)].filter(Boolean).join('; ');

    if (by)
        lines.push(`    by:      ${by}`);

    const home = field(nuspec, /<projectUrl>([^<]+)<\/projectUrl>/) ?? field(nuspec, /<repository[^>]*\surl="([^"]+)"/);

    if (home)
        lines.push(`    project: ${home}`);

    lines.push('');
}

// The LGPL adds to the GPL's text, so that one belongs with it.
if ([...licenceIds].some(id => id.startsWith('LGPL-3.0')))
    licenceIds.add('GPL-3.0-or-later');

mkdirSync(path.join(licences, 'texts'), { recursive: true });

for (const id of [...licenceIds].sort()) {
    const address = `https://raw.githubusercontent.com/spdx/license-list-data/main/text/${id}.txt`;
    const text = await fetch(address).catch(error => fail(`Could not fetch the text of ${id} from ${address}: ${error.message}`));

    if (!text.ok)
        fail(`Could not fetch the text of ${id} from ${address}: HTTP ${text.status}`);

    writeFileSync(path.join(licences, 'texts', `${id}.txt`), (await text.text()).replace(/\r?\n/g, '\r\n'));
}

writeFileSync(path.join(licences, 'PACKAGES.txt'), lines.join('\r\n'));

console.log(`listed ${shipped.size} packages with their licences (${[...licenceIds].sort().join(', ')})`);

// ---- the helper's own Node.js ----

if (process.platform !== 'win32' || process.arch !== 'x64' || process.release.name !== 'node')
    fail('The Node.js running this script goes into the package, so it has to be Node.js for 64-bit Windows.');

copyFileSync(process.execPath, path.join(app, 'ingame', 'node.exe'));

const licenceAddress = `https://raw.githubusercontent.com/nodejs/node/${process.version}/LICENSE`;
const licence = await fetch(licenceAddress).catch(error => fail(`Could not fetch Node.js's licence from ${licenceAddress}: ${error.message}`));

if (!licence.ok)
    fail(`Could not fetch Node.js's licence from ${licenceAddress}: HTTP ${licence.status}`);

writeFileSync(path.join(app, 'ingame', 'NODE-LICENSE.txt'),
    `Node.js ${process.version} (node.exe in this folder), from https://nodejs.org\r\n\r\n${(await licence.text()).replace(/\r?\n/g, '\r\n')}`);

// ---- what a person sees first: start files, a short guide, the licences ----

const releaseFiles = path.join(repository, 'tools', 'release');

for (const name of readdirSync(releaseFiles)) {
    // Windows' own line endings: these are opened in Notepad and run by cmd.exe.
    const text = readFileSync(path.join(releaseFiles, name), 'utf8').replaceAll('{version}', version).replace(/\r?\n/g, '\r\n');
    writeFileSync(path.join(staging, name), text);
}

copyFileSync(path.join(repository, 'LICENSE'), path.join(staging, 'LICENSE'));
copyFileSync(path.join(repository, 'THIRD-PARTY-NOTICES.md'), path.join(staging, 'THIRD-PARTY-NOTICES.md'));

// ---- does it still work? ----

const check = path.join(outputFolder, 'check');
rmSync(check, { recursive: true, force: true });
mkdirSync(check, { recursive: true });

const beatmap = path.join(check, 'check.osu');

writeFileSync(beatmap, [
    'osu file format v14', '',
    '[General]', 'Mode: 0', '',
    '[Metadata]', 'Title:check', 'Artist:check', 'Creator:check', 'Version:check', '',
    '[Difficulty]', 'HPDrainRate:5', 'CircleSize:4', 'OverallDifficulty:8', 'ApproachRate:9', 'SliderMultiplier:1.6', 'SliderTickRate:1', '',
    '[TimingPoints]', '0,300,4,2,0,100,1,0', '',
    '[HitObjects]',
    ...Array.from({ length: 48 }, (_, i) => i % 6 === 5
        ? `${64 + (i * 53) % 384},${64 + (i * 97) % 256},${1000 + i * 150},2,0,L|${96 + (i * 53) % 384}:${160 + (i * 97) % 192},1,80`
        : `${64 + (i * 131) % 384},${64 + (i * 71) % 256},${1000 + i * 150},1,0`),
    '',
].join('\r\n'));

console.log('running the published overlay once, with no Node.js to be found but its own ...');

// With a PATH that holds only Windows itself, the helper can only be run by the Node.js packed above.
const trial = run(path.join(app, 'lazer-overlay.exe'), ['--render-preview', check, '--file', beatmap, '--mods', 'HardRock,DoubleTime'], {
    env: { ...process.env, PATH: path.join(process.env.SystemRoot ?? 'C:\\Windows', 'System32'), Path: undefined, OSU_MAP_ANALYZER_INGAME_ARGS: '--dry-run' },
});

const said = `${trial.stdout}\n${trial.stderr}`;

if (trial.status !== 0 || said.includes('rendering an empty panel') || !existsSync(path.join(check, 'ingame-expanded.png')))
    fail(`The published overlay did not analyse and draw the check beatmap:\n${said}`);

if (!said.includes('[dry run] setPosition'))
    fail(`The helper for drawing inside the game did not run with the packed Node.js:\n${said}`);

rmSync(check, { recursive: true, force: true });

// ---- the ZIP file ----

const names = filesIn(staging);
const total = names.reduce((sum, name) => sum + statSync(path.join(staging, name)).size, 0);

console.log(`packing ${names.length} files, ${megabytes(total)} ...`);

const packed = zip(new Map(names.map(name => [name, readFileSync(path.join(staging, name))])));
const outputPath = path.join(outputFolder, `osu-map-analyzer-overlay-${version}-win-x64.zip`);

writeFileSync(outputPath, packed);

console.log(`${megabytes(packed.length)}, SHA-256 ${createHash('sha256').update(packed).digest('hex')}`);
console.log(outputPath);
