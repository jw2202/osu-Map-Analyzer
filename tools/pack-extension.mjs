// Packs the browser extension into the ZIP file that is uploaded to an extension store.
//
//   node tools/pack-extension.mjs [output folder]
//
// The file is written as osu-map-analyzer-<version>.zip, by default into artifacts/extension. Only what
// the extension runs is packed (no tests, no drawing sources), with the licence texts. The same files
// always give the same ZIP, byte for byte: entries are sorted and carry no time of their own.

import { existsSync, mkdirSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { zip } from './zip.mjs';

const repository = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const extension = path.join(repository, 'extension');
const outputFolder = path.resolve(process.argv[2] ?? path.join(repository, 'artifacts', 'extension'));

// What goes in: these files, and from these folders the files of these kinds.
const files = ['manifest.json', 'background.js', 'content.js', 'THIRD-PARTY-NOTICES.md'];
const folders = { engine: ['.js'], reference: ['.tsv'], icons: ['.png'] };

// From outside the extension's folder: the project's licence.
const added = { LICENSE: path.join(repository, 'LICENSE') };

function fail(message) {
    console.error(message);
    process.exit(1);
}

const entries = new Map();

for (const name of files)
    entries.set(name, path.join(extension, name));

for (const [folder, kinds] of Object.entries(folders)) {
    for (const name of readdirSync(path.join(extension, folder)).sort()) {
        if (kinds.includes(path.extname(name)))
            entries.set(`${folder}/${name}`, path.join(extension, folder, name));
    }
}

for (const [name, source] of Object.entries(added))
    entries.set(name, source);

for (const [name, source] of entries) {
    if (!existsSync(source))
        fail(`${name} is missing (${source}).`);
}

// Everything the manifest and the scripts refer to has to be in the package.
const manifest = JSON.parse(readFileSync(path.join(extension, 'manifest.json'), 'utf8'));

const referred = [
    ...Object.values(manifest.icons ?? {}),
    manifest.background?.service_worker,
    ...(manifest.content_scripts ?? []).flatMap(script => [...(script.js ?? []), ...(script.css ?? [])]),
].filter(Boolean);

const referredFolders = [];

for (const [name, source] of entries) {
    if (!name.endsWith('.js'))
        continue;

    const text = readFileSync(source, 'utf8');

    for (const match of text.matchAll(/^\s*(?:import|export)\s[^'"]*?from\s+['"](\.[^'"]+)['"]/gm))
        referred.push(path.posix.join(path.posix.dirname(name), match[1]));

    for (const match of text.matchAll(/getURL\(\s*['"]([^'"]+)['"]\s*\)/g))
        referred.push(match[1]);

    // A file named by its folder and a name put in later, as in getURL(`reference/${name}`).
    for (const match of text.matchAll(/getURL\(\s*`([^`$]+\/)\$\{/g))
        referredFolders.push(match[1]);
}

for (const name of referred) {
    if (!entries.has(path.posix.normalize(name)))
        fail(`${name} is used by the extension but would not be packed.`);
}

for (const folder of referredFolders) {
    if (![...entries.keys()].some(name => name.startsWith(folder)))
        fail(`Files in ${folder} are used by the extension but none would be packed.`);
}

if (!/^\d+(\.\d+){0,3}$/.test(manifest.version ?? ''))
    fail(`The manifest's version "${manifest.version}" is not one to four numbers separated by dots.`);

if ((manifest.description ?? '').length > 132)
    fail(`The manifest's description is ${manifest.description.length} characters; stores take at most 132.`);

const packed = zip(
    new Map([...entries].map(([name, source]) => [name, readFileSync(source)])),
    (name, content) => console.log(`${String(content.length).padStart(9)}  ${name}`));

const outputPath = path.join(outputFolder, `osu-map-analyzer-${manifest.version}.zip`);

mkdirSync(outputFolder, { recursive: true });
writeFileSync(outputPath, packed);

console.log(`\n${entries.size} files, ${packed.length} bytes, SHA-256 ${createHash('sha256').update(packed).digest('hex')}`);
console.log(outputPath);
