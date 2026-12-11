// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

// Bundles the extension and its one library, vscode-languageclient, into dist/extension.js:
// the package then needs no node_modules. The libraries in the bundle keep their licenses,
// which go into dist/THIRD-PARTY.txt beside it.
import { build } from 'esbuild';
import { existsSync, mkdirSync, readFileSync, readdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

mkdirSync('out', { recursive: true });
const result = await build({
    entryPoints: ['src/extension.ts'],
    outfile: 'dist/extension.js',
    bundle: true,
    platform: 'node',
    format: 'cjs',
    // The Node of Visual Studio Code 1.90, the oldest the extension runs in
    target: 'node20',
    // Visual Studio Code gives the extension this module itself.
    external: ['vscode'],
    minify: true,
    legalComments: 'none',
    metafile: true,
    logLevel: 'info',
});

// Every package a file of the bundle came from, by its folder in node_modules
const folders = new Set();
for (const input of Object.keys(result.metafile.inputs)) {
    const at = input.lastIndexOf('node_modules/');
    if (at < 0)
        continue;
    const parts = input.slice(at + 'node_modules/'.length).split('/');
    const name = parts[0].startsWith('@') ? parts[0] + '/' + parts[1] : parts[0];
    folders.add(input.slice(0, at) + 'node_modules/' + name);
}
const notices = [
    'vMac-M for Visual Studio Code holds these libraries. Each is under its own license, which follows its name.',
    '',
];
for (const folder of [...folders].sort()) {
    const pkg = JSON.parse(readFileSync(join(folder, 'package.json'), 'utf8'));
    const file = readdirSync(folder).find(f => /^licen[cs]e(\.(md|txt))?$/i.test(f));
    if (!file || !existsSync(join(folder, file)))
        throw new Error(`${pkg.name} has no license file: the package can't carry it without one.`);
    notices.push('='.repeat(78), `${pkg.name} ${pkg.version} (${pkg.license})`, '='.repeat(78), '',
        readFileSync(join(folder, file), 'utf8').replace(/\r\n/g, '\n').trim(), '');
}
writeFileSync('dist/THIRD-PARTY.txt', notices.join('\n'));
console.log(`  dist/THIRD-PARTY.txt: the licenses of ${folders.size} libraries`);
