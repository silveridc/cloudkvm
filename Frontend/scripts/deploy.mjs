import { cp, mkdir, readdir, readFile, rm, writeFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import path from 'node:path';

const source = fileURLToPath(new URL('../dist/', import.meta.url));
const target = fileURLToPath(new URL('../../Control/wwwroot/ui/', import.meta.url));
const marker = '.kvmcontrol-ui';
const generatedFiles = await readdir(source);
if (!generatedFiles.includes('index.html')) throw new Error('Build the frontend before deployment.');
let previous;
let current;
try {
    current = await readdir(target);
} catch (error) {
    if (error.code !== 'ENOENT') throw new Error('Unable to inspect the UI deployment directory.', { cause: error });
}
if (current?.length) {
    try {
        previous = JSON.parse(await readFile(path.join(target, marker), 'utf8'));
    } catch (error) {
        throw new Error('The UI directory contains unmarked files. Inspect it before deploying.', { cause: error });
    }
    if (!Array.isArray(previous) || !previous.every(entry => typeof entry === 'string' && entry !== '.' && entry !== '..' && path.basename(entry) === entry && !entry.includes('\\'))) {
        throw new Error('The deployment manifest is invalid.');
    }
}
await mkdir(target, { recursive: true });
if (previous) {
    const currentFiles = await readdir(target);
    const unknown = currentFiles.filter(entry => entry !== marker && !previous.includes(entry));
    if (unknown.length) throw new Error(`Unexpected files in UI output: ${unknown.join(', ')}`);
    for (const entry of previous) await rm(path.join(target, entry), { recursive: true, force: true });
}
for (const entry of generatedFiles) await cp(path.join(source, entry), path.join(target, entry), { recursive: true, errorOnExist: true, force: false });
await writeFile(path.join(target, marker), JSON.stringify(generatedFiles), 'utf8');
console.log('Management UI deployed to Control/wwwroot/ui. Open /ui/ on the HTTPS Control service.');
