// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

// The projects of the Mac in a folder of Windows: Xcode projects, Xcode workspaces and Swift
// packages, and what a project of Visual Studio (.macproj) beside them says of them.

import * as fs from 'fs';
import * as path from 'path';

export type ProjectKind = 'workspace' | 'project' | 'package';

/** What a .macproj and its .user file say of a project: the choices Visual Studio builds it with. */
export interface MacProjSettings {
    scheme?: string;
    configuration?: string;
    destination?: string;
    vm?: string;
    xcode?: string;
    /** The folder copied to macOS, as a full path, where it is not the project's own. */
    syncRoot?: string;
    syncExclude: string[];
}

export interface MacProject {
    kind: ProjectKind;
    /** What vmacmctl takes as PROJECT: the .xcodeproj or .xcworkspace folder, or the Package.swift. */
    path: string;
    /** The folder that holds it. */
    folder: string;
    name: string;
    /** The project of Visual Studio that names it, where there is one. */
    macproj?: string;
    settings: MacProjSettings;
}

/** How deep below a workspace folder projects count: the folder itself and three levels of folders. */
export const MAX_DEPTH = 3;

/** Folders that hold what tools made or fetched, not the person's projects. */
const SKIPPED = new Set(['node_modules', 'deriveddata', 'pods', 'carthage', 'build', 'bin', 'obj']);

/** Folders macOS shows as one file: nothing in them is a project to choose. */
const BUNDLES = /\.(xcodeproj|xcworkspace|xcassets|app|framework|xcframework|bundle|lproj|playground|xcarchive|docc)$/i;

export function kindText(kind: ProjectKind): string {
    switch (kind) {
        case 'workspace': return 'Xcode workspace';
        case 'project': return 'Xcode project';
        default: return 'Swift package';
    }
}

/** A path with its drive letter as Windows shows it: Visual Studio Code writes c:\, Windows and vmacmctl C:\. */
export function withDriveLetter(file: string): string {
    return /^[a-z]:/.test(file) ? file[0].toUpperCase() + file.slice(1) : file;
}

/** Two paths of Windows that name the same file. */
export function samePath(a: string, b: string): boolean {
    return path.resolve(a).toLowerCase() === path.resolve(b).toLowerCase();
}

/** Whether a file or folder is in a folder, or is the folder. */
export function isWithin(file: string, folder: string): boolean {
    const f = path.resolve(file).toLowerCase();
    const d = path.resolve(folder).toLowerCase();
    return f === d || f.startsWith(d.endsWith(path.sep) ? d : d + path.sep);
}

function describe(kind: ProjectKind, projectPath: string): MacProject {
    const folder = path.dirname(projectPath);
    return {
        kind,
        path: projectPath,
        folder,
        name: kind === 'package' ? path.basename(folder) : path.basename(projectPath, path.extname(projectPath)),
        settings: { syncExclude: [] },
    };
}

/**
 * The projects in one folder, as its entries tell: each workspace; each Xcode project, unless the
 * folder has a workspace, which then is the one to build (CocoaPods makes one so); the package.
 */
export function projectsOf(folder: string, entries: readonly fs.Dirent[]): MacProject[] {
    const found: MacProject[] = [];
    const dirs = entries.filter(e => e.isDirectory()).map(e => e.name).sort((a, b) => a.localeCompare(b));
    const workspaces = dirs.filter(n => /\.xcworkspace$/i.test(n));
    for (const name of workspaces)
        found.push(describe('workspace', path.join(folder, name)));
    if (workspaces.length === 0) {
        for (const name of dirs.filter(n => /\.xcodeproj$/i.test(n)))
            found.push(describe('project', path.join(folder, name)));
    }
    const pkg = entries.find(e => e.isFile() && e.name.toLowerCase() === 'package.swift');
    if (pkg)
        found.push(describe('package', path.join(folder, pkg.name)));
    return found;
}

/** A property of a project file of MSBuild: its last value that no condition guards and that names no other property. */
export function msbuildProperty(xml: string, name: string): string | undefined {
    const pattern = new RegExp(`<${name}(\\s[^>]*)?>([\\s\\S]*?)</${name}>`, 'g');
    let value: string | undefined;
    for (let m = pattern.exec(xml); m; m = pattern.exec(xml)) {
        if (/\bCondition\s*=/.test(m[1] ?? ''))
            continue;
        const raw = m[2].trim();
        if (raw.includes('$('))
            continue;
        value = raw.replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"').replace(/&apos;/g, "'").replace(/&amp;/g, '&');
    }
    return value;
}

function readText(file: string): string | undefined {
    try {
        return fs.readFileSync(file, 'utf8');
    } catch {
        return undefined;
    }
}

/**
 * What a .macproj says: the project it builds (MacProject, relative to it; "." is its folder) and
 * the choices beside it. A value of its .user file, which Visual Studio keeps each person's
 * destination in, counts before the project's own, as in MSBuild.
 */
export function readMacProj(file: string): { project?: string; settings: MacProjSettings } {
    const dir = path.dirname(file);
    const own = readText(file) ?? '';
    const user = readText(file + '.user') ?? '';
    const value = (name: string): string | undefined => {
        const v = msbuildProperty(user, name) ?? msbuildProperty(own, name);
        return v !== undefined && v.length > 0 ? v : undefined;
    };
    const project = value('MacProject');
    const syncRoot = value('MacSyncRoot');
    return {
        project: project === undefined ? undefined : path.resolve(dir, project),
        settings: {
            scheme: value('MacScheme'),
            configuration: value('MacConfiguration'),
            destination: value('MacDestination'),
            vm: value('MacVm'),
            xcode: value('MacXcode'),
            syncRoot: syncRoot === undefined ? undefined : path.resolve(dir, syncRoot),
            syncExclude: (value('MacSyncExclude') ?? '').split(';').map(x => x.trim()).filter(x => x.length > 0),
        },
    };
}

/**
 * The project a path names, as vmacmctl finds it: an .xcworkspace or .xcodeproj folder, a
 * Package.swift, or a folder with one of them, a workspace before a project before a package.
 */
export function projectAt(target: string): MacProject | undefined {
    let stat: fs.Stats;
    try {
        stat = fs.statSync(target);
    } catch {
        return undefined;
    }
    if (stat.isFile())
        return path.basename(target).toLowerCase() === 'package.swift' ? describe('package', target) : undefined;
    if (/\.xcworkspace$/i.test(target))
        return describe('workspace', target);
    if (/\.xcodeproj$/i.test(target))
        return describe('project', target);
    let entries: fs.Dirent[];
    try {
        entries = fs.readdirSync(target, { withFileTypes: true });
    } catch {
        return undefined;
    }
    const inside = projectsOf(target, entries);
    return inside.find(p => p.kind === 'workspace') ?? inside.find(p => p.kind === 'project') ?? inside.find(p => p.kind === 'package');
}

/**
 * The projects of the Mac in a folder and up to three levels of folders below it, the ones nearest
 * the top first. A .macproj adds the project it names, wherever that is, and its choices.
 */
export async function discoverProjects(root: string, maxDepth: number = MAX_DEPTH): Promise<MacProject[]> {
    const found: MacProject[] = [];
    const macprojs: string[] = [];
    const walk = async (folder: string, depth: number): Promise<void> => {
        let entries: fs.Dirent[];
        try {
            entries = await fs.promises.readdir(folder, { withFileTypes: true });
        } catch {
            return;
        }
        found.push(...projectsOf(folder, entries));
        for (const e of entries) {
            if (e.isFile() && /\.macproj$/i.test(e.name))
                macprojs.push(path.join(folder, e.name));
        }
        if (depth >= maxDepth)
            return;
        for (const e of entries) {
            if (!e.isDirectory() || e.name.startsWith('.') || SKIPPED.has(e.name.toLowerCase()) || BUNDLES.test(e.name))
                continue;
            await walk(path.join(folder, e.name), depth + 1);
        }
    };
    await walk(root, 0);
    for (const file of macprojs.sort((a, b) => a.localeCompare(b))) {
        const read = readMacProj(file);
        if (read.project === undefined)
            continue;
        const named = projectAt(read.project);
        if (!named)
            continue;
        let project = found.find(p => samePath(p.path, named.path));
        if (!project) {
            project = named;
            found.push(project);
        }
        // Two project files of Visual Studio for one Xcode project: the first one's choices count.
        if (project.macproj === undefined) {
            project.macproj = file;
            project.settings = read.settings;
        }
    }
    const depthOf = (p: MacProject): number => path.relative(root, p.folder).split(path.sep).filter(s => s.length > 0).length;
    return found.sort((a, b) => depthOf(a) - depthOf(b) || a.path.localeCompare(b.path));
}

/** The project a file or folder of the explorer stands for: itself, the one a .macproj names, or the one that holds it. */
export function projectFor(target: string, projects: readonly MacProject[]): MacProject | undefined {
    const direct = projects.find(p => samePath(p.path, target) || (p.macproj !== undefined && samePath(p.macproj, target)));
    if (direct)
        return direct;
    // The nearest project above a file: the one whose folder is the longest
    return projects.filter(p => isWithin(target, p.folder)).sort((a, b) => b.folder.length - a.folder.length)[0];
}

/** The folder whose copy macOS builds from: the project's own, or the one its .macproj names. */
export function rootOf(project: MacProject): string {
    return project.settings.syncRoot ?? project.folder;
}
