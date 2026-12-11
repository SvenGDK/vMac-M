// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

import * as path from 'path';
import * as vscode from 'vscode';
import { BuildSettings, Target } from './core/args';
import { MacProject, discoverProjects, projectAt, projectFor, samePath, withDriveLetter } from './core/projects';
import { Debouncer } from './core/util';
import { setContext } from './vmacmctl';

/** What the person chose for a project. */
interface Choices {
    scheme?: string;
    configuration?: string;
    destination?: string;
}

/** What changed: the projects of the workspace, or a choice (the active project, a scheme, a destination, the VM). */
export type Change = 'projects' | 'choice';

/**
 * The projects of the Mac in the workspace, and what the person chose: the active project, each
 * project's scheme, configuration and destination, and the VM. The choices are kept with the
 * workspace. Where the person chose nothing, a project's .macproj says what Visual Studio builds
 * it with, and the setting vmac-m.defaultVm names the VM.
 */
export class MacWorkspace implements vscode.Disposable {
    projects: MacProject[] = [];
    private activePath: string | undefined;
    private readonly changed = new vscode.EventEmitter<Change>();
    readonly onDidChange = this.changed.event;
    private readonly subscriptions: vscode.Disposable[] = [];
    private readonly rediscover = new Debouncer(500, () => void this.refresh());
    private refreshing: Promise<void> | undefined;

    constructor(private readonly state: vscode.Memento) {
        this.activePath = state.get<string>('activeProject');
        const watcher = vscode.workspace.createFileSystemWatcher('**/{*.xcodeproj,*.xcworkspace,Package.swift,*.macproj,*.macproj.user}');
        this.subscriptions.push(
            this.changed, this.rediscover, watcher,
            watcher.onDidCreate(() => this.rediscover.trigger()),
            watcher.onDidDelete(() => this.rediscover.trigger()),
            watcher.onDidChange(uri => {
                // A project file of Visual Studio changed: its choices may have.
                if (/\.macproj(\.user)?$/i.test(uri.fsPath))
                    this.rediscover.trigger();
            }),
            vscode.workspace.onDidChangeWorkspaceFolders(() => this.rediscover.trigger()),
            vscode.workspace.onDidChangeConfiguration(e => {
                if (e.affectsConfiguration('vmac-m.defaultVm'))
                    this.changed.fire('choice');
            }),
        );
    }

    dispose(): void {
        for (const s of this.subscriptions)
            s.dispose();
    }

    /** Looks for the workspace's projects again. Calls that come while it looks wait for the same answer. */
    refresh(): Promise<void> {
        this.refreshing ??= this.discover().finally(() => this.refreshing = undefined);
        return this.refreshing;
    }

    private async discover(): Promise<void> {
        const found: MacProject[] = [];
        for (const folder of vscode.workspace.workspaceFolders ?? []) {
            // Folders of this PC alone: macOS gets its copy of a project from a drive of Windows.
            if (folder.uri.scheme !== 'file')
                continue;
            for (const p of await discoverProjects(withDriveLetter(folder.uri.fsPath))) {
                if (!found.some(o => samePath(o.path, p.path)))
                    found.push(p);
            }
        }
        const before = JSON.stringify(this.projects);
        this.projects = found;
        setContext('vmac-m.hasProjects', found.length > 0);
        if (before !== JSON.stringify(found))
            this.changed.fire('projects');
    }

    /** The project commands work on: the one the person chose, else the first one. */
    get active(): MacProject | undefined {
        return this.projects.find(p => this.activePath !== undefined && samePath(p.path, this.activePath)) ?? this.projects[0];
    }

    async setActive(project: MacProject): Promise<void> {
        if (this.activePath !== undefined && samePath(this.activePath, project.path))
            return;
        this.activePath = project.path;
        await this.state.update('activeProject', project.path);
        this.changed.fire('choice');
    }

    /** The project of the workspace that a file or folder names or is in. */
    find(target: string): MacProject | undefined {
        return projectFor(target, this.projects);
    }

    /** The project at a path, also where it is none of the workspace's: a task or a launch configuration may name any. */
    resolve(target: string): MacProject | undefined {
        const named = projectAt(withDriveLetter(target));
        if (!named)
            return this.projects.find(p => p.macproj !== undefined && samePath(p.macproj, target));
        return this.projects.find(p => samePath(p.path, named.path)) ?? named;
    }

    folderOf(project: MacProject): vscode.WorkspaceFolder | undefined {
        return vscode.workspace.getWorkspaceFolder(vscode.Uri.file(project.path));
    }

    /** The project's path as tasks.json names it: relative to its workspace folder, with forward slashes. */
    relativePath(project: MacProject): string {
        const folder = this.folderOf(project);
        return folder ? path.relative(folder.uri.fsPath, project.path).replace(/\\/g, '/') : project.path;
    }

    private choices(project: MacProject): Choices {
        return this.state.get<Record<string, Choices>>('choices', {})[project.path.toLowerCase()] ?? {};
    }

    private async choose(project: MacProject, change: Choices): Promise<void> {
        const all = { ...this.state.get<Record<string, Choices>>('choices', {}) };
        all[project.path.toLowerCase()] = { ...this.choices(project), ...change };
        await this.state.update('choices', all);
        this.changed.fire('choice');
    }

    /** The scheme of a project: the chosen one, else its .macproj's; none stands for the first scheme. */
    scheme(project: MacProject): string | undefined {
        return this.choices(project).scheme ?? project.settings.scheme;
    }

    /** Sets the scheme; "" stands for the project's first scheme, also where its .macproj names another. */
    setScheme(project: MacProject, scheme: string): Promise<void> {
        return this.choose(project, { scheme });
    }

    configuration(project: MacProject): string {
        return this.choices(project).configuration ?? project.settings.configuration ?? 'Debug';
    }

    setConfiguration(project: MacProject, configuration: string): Promise<void> {
        return this.choose(project, { configuration });
    }

    destination(project: MacProject | undefined): string {
        return (project ? this.choices(project).destination ?? project.settings.destination : undefined) ?? 'mac';
    }

    setDestination(project: MacProject, destination: string): Promise<void> {
        return this.choose(project, { destination });
    }

    /** The VM the person chose for this workspace; none: vmacmctl chooses. */
    get chosenVm(): string | undefined {
        return this.state.get<string>('vm') || undefined;
    }

    async setVm(vm: string | undefined): Promise<void> {
        await this.state.update('vm', vm);
        this.changed.fire('choice');
    }

    /** The VM of a project: the chosen one, else its .macproj's, else the default VM of the settings; none: vmacmctl chooses. */
    vm(project?: MacProject): string | undefined {
        const fallback = vscode.workspace.getConfiguration('vmac-m').get<string>('defaultVm', '').trim();
        return this.chosenVm ?? project?.settings.vm ?? (fallback.length > 0 ? fallback : undefined);
    }

    /** What a command for a project gets: the project and its choices, or the values given in their place. */
    target(project: MacProject, given: Partial<Target> = {}): Target {
        const scheme = given.scheme ?? this.scheme(project);
        return {
            project: project.path,
            scheme: scheme !== undefined && scheme.length > 0 ? scheme : undefined,
            configuration: given.configuration ?? this.configuration(project),
            destination: given.destination ?? this.destination(project),
            vm: given.vm ?? this.vm(project),
            xcode: given.xcode ?? project.settings.xcode,
            syncRoot: given.syncRoot ?? project.settings.syncRoot,
            syncExclude: given.syncExclude ?? project.settings.syncExclude,
        };
    }

    /** What the settings add to builds. */
    get buildSettings(): BuildSettings {
        const settings = vscode.workspace.getConfiguration('vmac-m');
        return { window: settings.get<boolean>('startVmWithWindow', false), verbose: settings.get<boolean>('build.verbose', false) };
    }
}
