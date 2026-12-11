// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

import * as fs from 'fs';
import * as path from 'path';
import * as vscode from 'vscode';
import { appArgs, listVmsArgs, newProjectArgs, openArgs, schemesArgs, showArgs, syncArgs } from './core/args';
import { ARCHIVE_METHODS, CONFIGURATIONS, TEMPLATES, projectNameProblem } from './core/catalog';
import { DestinationEntry, GROUP_TITLES, findEntry, withCurrent } from './core/destinations';
import { MacProject, kindText } from './core/projects';
import { list, parseJsonOutput, text } from './core/tool';
import { Vm, describeVm, parseVms } from './core/vms';
import { MacDebugger } from './debug';
import { DestinationList } from './destinationList';
import { DestinationNode } from './destinationView';
import { LanguageService } from './language';
import { Simulator } from './simulator';
import { MacTasks, archiveFolder, runTaskToEnd } from './tasks';
import { MacTests } from './testing';
import { Vmacmctl } from './vmacmctl';
import { VirtualMacsView } from './vmView';
import { MacWorkspace } from './workspace';

/** What the commands work with. */
export interface Services {
    context: vscode.ExtensionContext;
    tool: Vmacmctl;
    workspace: MacWorkspace;
    destinations: DestinationList;
    tasks: MacTasks;
    debug: MacDebugger;
    tests: MacTests;
    language: LanguageService;
    vms: VirtualMacsView;
    simulator: Simulator;
}

const NO_PROJECT = 'This workspace has no project of the Mac: an Xcode project, an Xcode workspace or a Package.swift. vMac-M: New Project makes one.';

/** Registers the commands of package.json. What a command fails with reaches the person as a message. */
export function registerCommands(s: Services): vscode.Disposable[] {
    const command = <A extends unknown[]>(id: string, what: string, run: (...args: A) => unknown): vscode.Disposable =>
        vscode.commands.registerCommand(id, async (...args: unknown[]) => {
            try {
                return await run(...args as A);
            } catch (e) {
                s.tool.report(e, what);
                return undefined;
            }
        });

    /** The project a command is for: the one a file of the explorer or of the editor names or is in, else the active one. */
    const projectOf = (arg: unknown): MacProject | undefined => {
        const project = (arg instanceof vscode.Uri ? s.workspace.find(arg.fsPath) : undefined) ?? s.workspace.active;
        if (!project)
            void vscode.window.showInformationMessage(NO_PROJECT);
        return project;
    };

    const runTask = async (action: 'build' | 'clean', arg: unknown): Promise<void> => {
        const project = projectOf(arg);
        if (project)
            await vscode.tasks.executeTask(await s.tasks.create(action, project));
    };

    return [
        command('vmac-m.build', 'Building', (arg: unknown) => runTask('build', arg)),
        command('vmac-m.clean', 'Cleaning', (arg: unknown) => runTask('clean', arg)),
        command('vmac-m.test', 'Testing', async (arg: unknown) => {
            const project = projectOf(arg);
            if (project) {
                await s.tool.require();
                await s.tests.runAll(project);
            }
        }),
        command('vmac-m.run', 'Running the program', async (arg: unknown) => {
            const project = projectOf(arg);
            if (project)
                await s.debug.run(project);
        }),
        command('vmac-m.debug', 'Starting the debugger', async (arg: unknown) => {
            const project = projectOf(arg);
            if (project)
                await s.debug.start(project);
        }),
        command('vmac-m.archive', 'Archiving', (arg: unknown) => archive(s, projectOf(arg))),
        command('vmac-m.openInXcode', 'Opening the project in Xcode', async (arg: unknown) => {
            const project = projectOf(arg);
            if (project)
                await s.tool.job(`Opening ${project.name} in Xcode`, openArgs(s.workspace.target(project)));
        }),
        command('vmac-m.sync', 'Copying the project to macOS', async (arg: unknown) => {
            const project = projectOf(arg);
            if (project)
                await s.tool.job(`Copying ${project.name} to macOS`, syncArgs(s.workspace.target(project)));
        }),
        command('vmac-m.selectProject', 'Choosing the project', (arg: unknown) => selectProject(s, arg)),
        command('vmac-m.useProject', 'Choosing the project', async (arg: unknown) => {
            const project = projectOf(arg);
            if (project)
                await s.workspace.setActive(project);
        }),
        command('vmac-m.selectScheme', 'Choosing the scheme', (arg: unknown) => selectScheme(s, arg)),
        command('vmac-m.selectDestination', 'Choosing the destination', (arg: unknown) => selectDestination(s, arg)),
        command('vmac-m.selectConfiguration', 'Choosing the configuration', (arg: unknown) => selectConfiguration(s, arg)),
        command('vmac-m.selectVm', 'Choosing the VM', (arg: unknown) => selectVm(s, arg)),
        command('vmac-m.newProject', 'Making the project', () => newProject(s)),
        command('vmac-m.showMac', 'Showing macOS', async () => {
            await s.tool.job('Showing macOS', showArgs(s.workspace.vm(s.workspace.active)));
            void s.vms.refresh();
        }),
        command('vmac-m.openControlCenter', 'Opening the Control Center', () => s.tool.startApp(appArgs.controlCenter())),
        command('vmac-m.newVm', 'Opening the New VM window', () => s.tool.startApp(appArgs.newVm())),
        command('vmac-m.restartLanguageServer', 'Restarting the language server', async () => {
            if (!vscode.workspace.getConfiguration('vmac-m').get<boolean>('languageServer.enabled', true)) {
                void vscode.window.showInformationMessage('Xcode\'s language server is off: the setting vmac-m.languageServer.enabled turns it on.');
                return;
            }
            if (s.workspace.projects.length === 0) {
                void vscode.window.showInformationMessage(NO_PROJECT);
                return;
            }
            await s.tool.require();
            await s.language.restart(true, true);
        }),
        command('vmac-m.showDeviceLog', 'Showing the log', (node?: DestinationNode) => s.simulator.showLog(node)),
        command('vmac-m.showGuide', 'Showing the guide', () => s.tool.showGuide()),

        command('vmac-m.simulator.boot', 'Starting the simulated device', (node?: DestinationNode) => s.simulator.boot(node)),
        command('vmac-m.simulator.shutdown', 'Shutting down the simulated device', (node?: DestinationNode) => s.simulator.shutDown(node)),
        command('vmac-m.simulator.erase', 'Erasing the simulated device', (node?: DestinationNode) => s.simulator.erase(node)),
        command('vmac-m.simulator.screenshot', 'Taking a screenshot', (node?: DestinationNode) => s.simulator.screenshot(node)),
        command('vmac-m.simulator.record', 'Recording a video', (node?: DestinationNode) => s.simulator.record(node)),
        command('vmac-m.simulator.openUrl', 'Opening the URL', (node?: DestinationNode) => s.simulator.openUrl(node)),
        command('vmac-m.simulator.push', 'Sending the push notification', (node?: DestinationNode) => s.simulator.push(node)),

        command('vmac-m.vms.refresh', 'Listing the VMs', async () => {
            await s.tool.find(true);
            await s.vms.refresh();
        }),
        command('vmac-m.vm.start', 'Starting the VM', (vm?: Vm) => s.vms.start(vm)),
        command('vmac-m.vm.startWindow', 'Starting the VM', (vm?: Vm) => s.vms.start(vm, 'window')),
        command('vmac-m.vm.startCoherence', 'Starting the VM', (vm?: Vm) => s.vms.start(vm, 'coherence')),
        command('vmac-m.vm.startHeadless', 'Starting the VM', (vm?: Vm) => s.vms.start(vm, 'headless')),
        command('vmac-m.vm.showWindow', 'Showing the VM', (vm?: Vm) => s.vms.show(vm, false)),
        command('vmac-m.vm.coherence', 'Showing the VM', (vm?: Vm) => s.vms.show(vm, true)),
        command('vmac-m.vm.pause', 'Pausing the VM', (vm?: Vm) => s.vms.pause(vm)),
        command('vmac-m.vm.resume', 'Resuming the VM', (vm?: Vm) => s.vms.resume(vm)),
        command('vmac-m.vm.restart', 'Restarting the VM', (vm?: Vm) => s.vms.restart(vm)),
        command('vmac-m.vm.shutDown', 'Shutting down the VM', (vm?: Vm) => s.vms.shutDown(vm)),
        command('vmac-m.vm.turnOff', 'Turning off the VM', (vm?: Vm) => s.vms.turnOff(vm)),
        command('vmac-m.vm.reset', 'Resetting the VM', (vm?: Vm) => s.vms.reset(vm)),
        command('vmac-m.vm.snapshot', 'Taking a snapshot', (vm?: Vm) => s.vms.snapshot(vm)),
        command('vmac-m.vm.snapshotSwitch', 'Going back to a snapshot', (vm?: Vm) => s.vms.snapshotSwitch(vm)),
        command('vmac-m.vm.snapshotDelete', 'Deleting a snapshot', (vm?: Vm) => s.vms.snapshotDelete(vm)),
        command('vmac-m.vm.settings', "Opening the VM's settings", (vm?: Vm) => s.vms.settings(vm)),
        command('vmac-m.vm.installTools', "Installing vMac-M's tools", (vm?: Vm) => s.vms.installTools(vm)),
        command('vmac-m.vm.backup', 'Backing up the VM', (vm?: Vm) => s.vms.backup(vm)),

        command('vmac-m.destinations.refresh', 'Listing the destinations', async () => {
            await s.tool.find(true);
            await Promise.all([s.vms.refresh(), s.destinations.refresh()]);
        }),
        command('vmac-m.destination.use', 'Choosing the destination', async (node?: DestinationNode) => {
            const project = projectOf(undefined);
            if (project && node !== undefined && node.kind === 'entry')
                await s.workspace.setDestination(project, node.entry.value);
        }),
    ];
}

// ------------------------------------------------------------------ what to build, and where

/** Makes a project the active one: the one a file of the explorer names, one given by its path, or one the person picks. */
async function selectProject(s: Services, arg: unknown): Promise<void> {
    if (arg instanceof vscode.Uri || typeof arg === 'string') {
        const project = s.workspace.find(arg instanceof vscode.Uri ? arg.fsPath : arg);
        if (project)
            await s.workspace.setActive(project);
        else
            void vscode.window.showInformationMessage(`${arg instanceof vscode.Uri ? arg.fsPath : arg} is no project of the Mac of this workspace.`);
        return;
    }
    if (s.workspace.projects.length === 0) {
        void vscode.window.showInformationMessage(NO_PROJECT);
        return;
    }
    const active = s.workspace.active;
    const choice = await vscode.window.showQuickPick(s.workspace.projects.map(p => ({
        label: p.name,
        description: kindText(p.kind) + (p === active ? ', active' : ''),
        detail: s.workspace.relativePath(p),
        project: p,
    })), { placeHolder: 'The project that builds, runs and tests', matchOnDescription: true, matchOnDetail: true });
    if (choice)
        await s.workspace.setActive(choice.project);
}

async function selectScheme(s: Services, arg: unknown): Promise<void> {
    const project = s.workspace.active;
    if (!project) {
        void vscode.window.showInformationMessage(NO_PROJECT);
        return;
    }
    if (typeof arg === 'string') {
        await s.workspace.setScheme(project, arg);
        return;
    }
    // Xcode lists the schemes: the VM starts for it where it is off, and the project's copy in macOS comes up to date.
    const schemes = await vscode.window.withProgress({ location: vscode.ProgressLocation.Notification, title: `Listing the schemes of ${project.name}`, cancellable: true },
        (progress, token) => s.tool.json(schemesArgs(s.workspace.target(project)), { token, onLine: line => progress.report({ message: line }) }));
    const current = s.workspace.scheme(project) ?? '';
    const items = [
        { label: 'First Scheme', description: current === '' ? 'active' : '', detail: 'The scheme Xcode lists first', value: '' },
        ...list(schemes).map(x => String(x)).map(x => ({ label: x, description: x === current ? 'active' : '', detail: '', value: x })),
    ];
    const choice = await vscode.window.showQuickPick(items, { placeHolder: `The scheme of ${project.name}` });
    if (choice)
        await s.workspace.setScheme(project, choice.value);
}

async function selectConfiguration(s: Services, arg: unknown): Promise<void> {
    const project = s.workspace.active;
    if (!project) {
        void vscode.window.showInformationMessage(NO_PROJECT);
        return;
    }
    if (typeof arg === 'string') {
        await s.workspace.setConfiguration(project, arg);
        return;
    }
    const current = s.workspace.configuration(project);
    const choice = await vscode.window.showQuickPick(CONFIGURATIONS.map(c => ({ label: c, description: c === current ? 'active' : '' })),
        { placeHolder: `The configuration of ${project.name}` });
    if (choice)
        await s.workspace.setConfiguration(project, choice.label);
}

interface DestinationItem extends vscode.QuickPickItem {
    entry?: DestinationEntry;
    start?: boolean;
}

/**
 * The destination of the active project: My Mac, the connected devices, the build-only entries
 * and the simulated devices. The list comes from the running VM; where it is off, the list has
 * what needs no Mac to know, and offers to start the VM for the rest.
 */
async function selectDestination(s: Services, arg: unknown): Promise<void> {
    const project = s.workspace.active;
    if (!project) {
        void vscode.window.showInformationMessage(NO_PROJECT);
        return;
    }
    if (typeof arg === 'string') {
        await s.workspace.setDestination(project, arg);
        return;
    }
    await s.tool.require();
    try {
        await s.destinations.refresh();
    } catch {
        // The list says what it could not get.
    }
    for (; ;) {
        const current = s.workspace.destination(project);
        const entries = withCurrent(s.destinations.entries.length > 0 ? s.destinations.entries : [], current);
        const active = findEntry(current, entries);
        const items: DestinationItem[] = [];
        let group: string | undefined;
        for (const entry of entries) {
            if (entry.group !== group) {
                group = entry.group;
                items.push({ label: GROUP_TITLES[entry.group], kind: vscode.QuickPickItemKind.Separator });
            }
            items.push({ label: entry.label, description: entry === active ? 'active' : '', entry });
        }
        if (s.destinations.state === 'off') {
            items.push({ label: 'The VM is off', kind: vscode.QuickPickItemKind.Separator });
            items.push({ label: '$(play) Start the VM and List Its Devices', detail: 'The simulated devices and the connected devices come from the running VM.', start: true });
        }
        const choice = await vscode.window.showQuickPick(items, { placeHolder: `Where ${project.name} builds and runs`, matchOnDescription: true });
        if (!choice)
            return;
        if (choice.entry) {
            await s.workspace.setDestination(project, choice.entry.value);
            return;
        }
        if (choice.start) {
            await vscode.window.withProgress({ location: vscode.ProgressLocation.Notification, title: 'Starting the VM and listing its devices', cancellable: true },
                (_progress, token) => s.destinations.refresh(true, token));
            void s.vms.refresh();
        }
    }
}

async function selectVm(s: Services, arg: unknown): Promise<void> {
    if (typeof arg === 'string') {
        await s.workspace.setVm(arg.length > 0 ? arg : undefined);
        return;
    }
    const vms = parseVms(await s.tool.json(listVmsArgs(), { quiet: true })).filter(v => v.status !== 'template');
    const chosen = s.workspace.chosenVm;
    const items = [
        { label: 'Automatic', description: chosen === undefined ? 'active' : '', detail: 'vmacmctl chooses: the default VM, the only VM, the only running one, or the one named macos', name: '' },
        ...vms.map(v => ({ label: v.display, description: v.name + (v.name === chosen ? ', active' : ''), detail: describeVm(v), name: v.name })),
    ];
    const choice = await vscode.window.showQuickPick(items, { placeHolder: 'The VM whose Xcode builds, runs and tests', matchOnDescription: true });
    if (choice)
        await s.workspace.setVm(choice.name.length > 0 ? choice.name : undefined);
}

// ------------------------------------------------------------------ archive

/** Asks how Xcode exports the archive, archives as a task, and offers to show what it made. */
async function archive(s: Services, project: MacProject | undefined): Promise<void> {
    if (!project)
        return;
    const choice = await vscode.window.showQuickPick(ARCHIVE_METHODS.map(m => ({ label: m.label, detail: m.detail, value: m.value })),
        { placeHolder: `How Xcode exports the archive of ${project.name}` });
    if (!choice)
        return;
    const started = Date.now();
    const exitCode = await runTaskToEnd(await s.tasks.create('archive', project, { method: choice.value }));
    if (exitCode !== 0)
        return;
    const folder = archiveFolder(project);
    const files = newFiles(folder, started);
    const what = files.length === 0 ? `The archive of ${project.name} is in ${folder}.`
        : files.length === 1 ? `The archive of ${project.name} is ${files[0]}.`
            : `The archive of ${project.name} is ${files.length} files in ${folder}.`;
    if (await vscode.window.showInformationMessage(what, 'Show in Explorer') === 'Show in Explorer')
        await vscode.commands.executeCommand('revealFileInOS', vscode.Uri.file(files[0] ?? folder));
}

/** The files and app folders an archive wrote into a folder since a time, the newest first. */
function newFiles(folder: string, since: number): string[] {
    try {
        return fs.readdirSync(folder)
            .map(name => path.join(folder, name))
            .map(file => ({ file, time: fs.statSync(file).mtimeMs }))
            // The clocks of a file system count coarser than the program's.
            .filter(f => f.time >= since - 2000)
            .sort((a, b) => b.time - a.time)
            .map(f => f.file);
    } catch {
        return [];
    }
}

// ------------------------------------------------------------------ new project

/** Makes a project from one of vmacmctl xcode-new's templates in a folder the person picks, and opens it. */
async function newProject(s: Services): Promise<void> {
    await s.tool.require();
    const template = await vscode.window.showQuickPick(TEMPLATES.map(t => ({ label: t.label, detail: t.detail, value: t.value })),
        { placeHolder: 'The kind of project', matchOnDetail: true });
    if (!template)
        return;
    const name = await vscode.window.showInputBox({ title: `New ${template.label}`, prompt: 'The project\'s name', placeHolder: 'MyApp', validateInput: projectNameProblem });
    if (name === undefined)
        return;
    const organization = await vscode.window.showInputBox({
        title: `New ${template.label}`,
        prompt: 'What its bundle identifiers start with',
        value: s.context.globalState.get<string>('organization', 'com.example'),
        validateInput: value => /^[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)*$/.test(value.trim()) ? undefined : 'Letters, digits and hyphens, with dots between its parts: com.example',
    });
    if (organization === undefined)
        return;
    const first = vscode.workspace.workspaceFolders?.find(f => f.uri.scheme === 'file');
    const parents = await vscode.window.showOpenDialog({
        title: `The folder that gets the folder ${name}`,
        openLabel: 'Make the Project Here',
        canSelectFiles: false,
        canSelectFolders: true,
        canSelectMany: false,
        defaultUri: first ? vscode.Uri.file(path.dirname(first.uri.fsPath)) : undefined,
    });
    if (!parents || parents.length === 0)
        return;
    await s.context.globalState.update('organization', organization.trim());
    const result = await s.tool.job(`Making ${name}`, newProjectArgs({ name, template: template.value, folder: parents[0].fsPath, organization: organization.trim() }));
    if (!result)
        return;
    const made = text(parseJsonOutput(result.stdout), 'Folder') || path.join(parents[0].fsPath, name);
    const uri = vscode.Uri.file(made);
    if ((vscode.workspace.workspaceFolders ?? []).length === 0) {
        await vscode.commands.executeCommand('vscode.openFolder', uri);
        return;
    }
    const here = 'Open';
    const other = 'Open in New Window';
    const add = 'Add to Workspace';
    const choice = await vscode.window.showInformationMessage(`${name} is in ${made}.`, here, other, add);
    if (choice === here)
        await vscode.commands.executeCommand('vscode.openFolder', uri);
    else if (choice === other)
        await vscode.commands.executeCommand('vscode.openFolder', uri, { forceNewWindow: true });
    else if (choice === add)
        vscode.workspace.updateWorkspaceFolders(vscode.workspace.workspaceFolders?.length ?? 0, 0, { uri });
}
