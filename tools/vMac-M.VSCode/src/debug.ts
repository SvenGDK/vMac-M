// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

import * as path from 'path';
import * as vscode from 'vscode';
import { Target, dapArgs, runArgs } from './core/args';
import { kindOf, labelOf } from './core/destinations';
import { MacProject } from './core/projects';
import { hostInvocation, quoteForDisplay, terminalInvocation } from './core/tool';
import { DestinationList } from './destinationList';
import { MacTasks, runTaskToEnd } from './tasks';
import { Vmacmctl } from './vmacmctl';
import { MacWorkspace } from './workspace';

export const DEBUG_TYPE = 'vmac-m';

/** What a program gets as it starts. */
export interface ProgramStart {
    args?: string[];
    env?: Record<string, string>;
    cwd?: string;
    noBuild?: boolean;
}

/**
 * Debugging with Xcode's debugger, LLDB, in macOS: vmacmctl xcode-dap is the debug adapter. A
 * launch configuration names the project, scheme, configuration and destination, or leaves them
 * to the active ones. The adapter starts what the last build made, so the project is built
 * first, as a task, unless the configuration says noBuild or names a preLaunchTask of its own.
 */
export class MacDebugger implements vscode.DebugConfigurationProvider, vscode.DebugAdapterDescriptorFactory {
    private starting = false;

    constructor(private readonly tool: Vmacmctl, private readonly workspace: MacWorkspace, private readonly tasks: MacTasks,
        private readonly destinations: DestinationList) { }

    /** The configurations a new launch.json starts with: one for each project of the folder. */
    provideDebugConfigurations(folder: vscode.WorkspaceFolder | undefined): vscode.DebugConfiguration[] {
        const projects = this.workspace.projects.filter(p => folder === undefined || this.workspace.folderOf(p) === folder);
        if (projects.length <= 1)
            return [{ type: DEBUG_TYPE, request: 'launch', name: 'Debug in macOS' }];
        return projects.map(p => {
            // A project outside the folder, as a .macproj may name one, goes by its whole path.
            const relative = this.workspace.relativePath(p);
            return {
                type: DEBUG_TYPE,
                request: 'launch',
                name: `Debug ${p.name}`,
                project: path.isAbsolute(relative) || relative.startsWith('..') ? p.path : '${workspaceFolder}/' + relative,
            };
        });
    }

    /** F5 with no launch.json gives an empty configuration: it becomes a launch of the active project. */
    resolveDebugConfiguration(_folder: vscode.WorkspaceFolder | undefined, config: vscode.DebugConfiguration): vscode.DebugConfiguration | undefined {
        if (!config.type && !config.request && !config.name) {
            const project = this.workspace.active;
            if (!project) {
                void vscode.window.showErrorMessage('This workspace has no project of the Mac: an Xcode project, an Xcode workspace or a Package.swift.');
                return undefined;
            }
            config.type = DEBUG_TYPE;
            config.request = 'launch';
            config.name = `Debug ${project.name}`;
        }
        return config;
    }

    /**
     * Fills what the configuration leaves out from the active project and its choices, builds,
     * and gives the adapter exactly the fields it reads. Run Without Debugging starts the program
     * in a terminal instead.
     */
    async resolveDebugConfigurationWithSubstitutedVariables(folder: vscode.WorkspaceFolder | undefined, config: vscode.DebugConfiguration,
        token?: vscode.CancellationToken): Promise<vscode.DebugConfiguration | undefined> {
        try {
            await this.tool.require();
            if (config.request === 'attach') {
                config.destination ??= this.workspace.destination(this.workspace.active);
                config.vm ??= this.workspace.vm(this.workspace.active);
                return this.checkDestination(config, 'attaches to a program') ? config : undefined;
            }
            const base = folder?.uri.fsPath ?? '';
            const project = typeof config.project === 'string' && config.project.length > 0
                ? this.workspace.resolve(path.resolve(base, config.project))
                : this.workspace.active;
            if (!project) {
                void vscode.window.showErrorMessage(typeof config.project === 'string' && config.project.length > 0
                    ? `There is no Xcode project, workspace or Swift package at ${path.resolve(base, config.project)}.`
                    : 'This workspace has no project of the Mac: an Xcode project, an Xcode workspace or a Package.swift.');
                return undefined;
            }
            const target = this.workspace.target(project, {
                scheme: text(config.scheme), configuration: text(config.configuration), destination: text(config.destination),
                vm: text(config.vm), xcode: text(config.xcode),
                syncRoot: text(config.syncRoot) === undefined ? undefined : path.resolve(base, config.syncRoot),
                syncExclude: Array.isArray(config.syncExclude) ? config.syncExclude : undefined,
            });
            apply(config, target);
            if (typeof config.cwd === 'string' && config.cwd.length > 0)
                config.cwd = path.resolve(base, config.cwd);
            if (!this.checkDestination(config, 'runs a program'))
                return undefined;
            const start: ProgramStart = { args: config.args, env: config.env, cwd: config.cwd, noBuild: config.noBuild === true };
            if (config.noDebug === true) {
                this.runInTerminal(project, target, start);
                return undefined;
            }
            // A configuration with a task of its own to run first builds with that one, which Visual Studio Code runs next.
            if (config.noBuild !== true && config.preLaunchTask === undefined) {
                const exitCode = await runTaskToEnd(await this.tasks.createBuild(project, target), token);
                if (token?.isCancellationRequested)
                    return undefined;
                if (exitCode !== 0) {
                    void vscode.window.showErrorMessage(exitCode === undefined
                        ? `The build of ${project.name} was stopped, so the debugger did not start.`
                        : `The build of ${project.name} failed, so the debugger did not start. The Problems list and the terminal say why.`);
                    return undefined;
                }
            }
            return config;
        } catch (e) {
            this.tool.report(e, 'Starting the debugger');
            return undefined;
        }
    }

    /** A program runs on this Mac, in a simulated device or on a device: a build-only destination names none of them. */
    private checkDestination(config: vscode.DebugConfiguration, what: string): boolean {
        if (kindOf(config.destination) !== 'generic')
            return true;
        void vscode.window.showErrorMessage(`${labelOf(config.destination, this.destinations.entries)} builds only. Choose My Mac, a simulated device or ` +
            `a connected device as the destination: the debugger ${what} there.`, 'Select Destination').then(choice => {
            if (choice === 'Select Destination')
                void vscode.commands.executeCommand('vmac-m.selectDestination');
        });
        return false;
    }

    /** vmacmctl xcode-dap for the session's VM and Xcode: Visual Studio Code talks to it on its input and output. */
    async createDebugAdapterDescriptor(session: vscode.DebugSession): Promise<vscode.DebugAdapterDescriptor> {
        const tool = await this.tool.require();
        const settings = vscode.workspace.getConfiguration('vmac-m');
        // The setting's log, else VMACM_DAP_LOG: a file for every message between the editor and the debugger
        const log = settings.get<boolean>('debugAdapter.log', false) ? this.tool.logFile('vmac-dap.log') : process.env.VMACM_DAP_LOG;
        const args = dapArgs({
            vm: text(session.configuration.vm) ?? this.workspace.vm(this.workspace.active),
            xcode: text(session.configuration.xcode),
            window: settings.get<boolean>('startVmWithWindow', false),
            log: log !== undefined && log.length > 0 ? log : undefined,
        });
        this.tool.output.appendLine('> vmacmctl ' + quoteForDisplay(args));
        const host = hostInvocation(tool, args);
        return new vscode.DebugAdapterExecutable(host.command, host.args, { cwd: path.dirname(tool) });
    }

    /** Starts the debugger for a project with its active choices, as F5 does. A start that builds still takes no second one. */
    async start(project: MacProject): Promise<void> {
        if (this.starting)
            return;
        this.starting = true;
        try {
            await vscode.debug.startDebugging(this.workspace.folderOf(project),
                { type: DEBUG_TYPE, request: 'launch', name: `Debug ${project.name}`, project: project.path });
        } finally {
            this.starting = false;
        }
    }

    /** Builds a project and runs what it made in a terminal, with its input and output, as Ctrl+F5 does. */
    async run(project: MacProject): Promise<void> {
        await this.tool.require();
        const target = this.workspace.target(project);
        if (kindOf(target.destination) === 'generic') {
            this.checkDestination({ type: DEBUG_TYPE, request: 'launch', name: '', destination: target.destination }, 'runs a program');
            return;
        }
        this.runInTerminal(project, target, {});
    }

    /**
     * vmacmctl xcode-run in a terminal of its own: a command line program reads and writes there, an
     * app runs on macOS's screen or in the device. --pause keeps the terminal until a key is pressed.
     */
    private runInTerminal(project: MacProject, target: Target, start: ProgramStart): void {
        void this.tool.require().then(tool => {
            const args = runArgs(target, this.workspace.buildSettings, { ...start, pause: true });
            this.tool.output.appendLine('> vmacmctl ' + quoteForDisplay(args));
            const terminal = vscode.window.createTerminal({
                name: `Run ${project.name}`,
                ...terminalInvocation(tool, args),
                cwd: project.folder,
                iconPath: new vscode.ThemeIcon('play'),
                isTransient: true,
            });
            terminal.show();
        }, e => this.tool.report(e, `Running ${project.name}`));
    }
}

function text(value: unknown): string | undefined {
    return typeof value === 'string' && value.length > 0 ? value : undefined;
}

/** Writes the target into a launch configuration, in the fields the adapter reads. */
function apply(config: vscode.DebugConfiguration, target: Target): void {
    config.project = target.project;
    config.configuration = target.configuration;
    config.destination = target.destination;
    if (target.scheme !== undefined)
        config.scheme = target.scheme;
    if (target.vm !== undefined)
        config.vm = target.vm;
    if (target.xcode !== undefined)
        config.xcode = target.xcode;
    if (target.syncRoot !== undefined)
        config.syncRoot = target.syncRoot;
    if (target.syncExclude !== undefined && target.syncExclude.length > 0)
        config.syncExclude = [...target.syncExclude];
}
