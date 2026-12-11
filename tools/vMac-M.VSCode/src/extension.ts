// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

// vMac-M in Visual Studio Code: Swift and Objective-C apps for macOS and iOS, written on Windows
// and built, run, tested and debugged by Xcode in a vMac-M VM. Everything goes through vMac-M's
// command line tool, vmacmctl.exe, and its app, vMac-M.exe, for windows of its own.

import * as vscode from 'vscode';
import { claimedLanguages, debugKeysApply, hasDefaultBuildTask, hasLaunchConfigurations } from './core/keys';
import { Services, registerCommands } from './commands';
import { DEBUG_TYPE, MacDebugger } from './debug';
import { DestinationList } from './destinationList';
import { DestinationView } from './destinationView';
import { LanguageService } from './language';
import { Simulator } from './simulator';
import { StatusBar } from './statusBar';
import { MacTasks, TASK_TYPE } from './tasks';
import { MacTests } from './testing';
import { Vmacmctl, setContext } from './vmacmctl';
import { VirtualMacsView } from './vmView';
import { MacWorkspace } from './workspace';

/** What activate gives: the parts of the extension, for its own tests. */
export interface Api {
    /** Done once the workspace's projects, tests and destinations are listed for the first time. */
    ready: Promise<void>;
    tool: Vmacmctl;
    workspace: MacWorkspace;
    vms: VirtualMacsView;
    destinations: DestinationList;
    destinationView: DestinationView;
    tests: MacTests;
    language: LanguageService;
}

/** The extension's identifier: its publisher and name. */
const OWN_ID = 'svengdk.vmac-m';

let languageService: LanguageService | undefined;

export function activate(context: vscode.ExtensionContext): Api {
    const tool = new Vmacmctl(context);
    const workspace = new MacWorkspace(context.workspaceState);
    const destinations = new DestinationList(tool, workspace);
    const tasks = new MacTasks(tool, workspace);
    const debug = new MacDebugger(tool, workspace, tasks, destinations);
    const tests = new MacTests(tool, workspace);
    const language = new LanguageService(tool, workspace);
    const vms = new VirtualMacsView(tool);
    const destinationView = new DestinationView(destinations, workspace);
    const simulator = new Simulator(tool, workspace, destinations, context.workspaceState);
    const services: Services = { context, tool, workspace, destinations, tasks, debug, tests, language, vms, simulator };
    languageService = language;

    // The destinations are those of one VM: they are asked for again as that VM starts or stops, and as another is chosen.
    let vm = workspace.vm(workspace.active);
    context.subscriptions.push(
        tool, workspace, destinations, tests, language, vms, destinationView,
        new StatusBar(workspace, destinations),
        new KeyContexts(workspace),
        vscode.tasks.registerTaskProvider(TASK_TYPE, tasks),
        vscode.debug.registerDebugConfigurationProvider(DEBUG_TYPE, debug),
        // The Run and Debug view's list of configurations that need no launch.json: one for each project
        vscode.debug.registerDebugConfigurationProvider(DEBUG_TYPE, { provideDebugConfigurations: folder => debug.provideDebugConfigurations(folder) },
            vscode.DebugConfigurationProviderTriggerKind.Dynamic),
        vscode.debug.registerDebugAdapterDescriptorFactory(DEBUG_TYPE, debug),
        ...registerCommands(services),
        vms.onDidList(() => void destinations.refresh()),
        workspace.onDidChange(() => {
            const now = workspace.vm(workspace.active);
            if (now !== vm) {
                vm = now;
                void destinations.refresh();
            }
        }),
    );

    const ready = (async (): Promise<void> => {
        await tool.find(true);
        await workspace.refresh();
        await Promise.all([tests.refresh(), destinations.refresh(), vms.refresh()]);
        // A file of a project may be open already, as after a restart of Visual Studio Code.
        void language.restart(false, false);
    })();
    ready.catch(e => tool.output.appendLine(String(e)));
    return { ready, tool, workspace, vms, destinations, destinationView, tests, language };
}

export function deactivate(): Promise<void> | undefined {
    return languageService?.stop();
}

/**
 * Tells the keybindings of package.json when Ctrl+Shift+B, F5 and Ctrl+F5 act on the active
 * project of the Mac. A workspace that has a default build task or a launch configuration keeps
 * its own: the keys then do what they do in any workspace.
 */
class KeyContexts implements vscode.Disposable {
    private readonly subscriptions: vscode.Disposable[];
    /** The languages other extensions' debuggers answer for: read once, and again as extensions come and go. */
    private claimed = claimedLanguages(vscode.extensions.all, OWN_ID);

    constructor(private readonly workspace: MacWorkspace) {
        this.subscriptions = [
            workspace.onDidChange(() => this.update()),
            vscode.window.onDidChangeActiveTextEditor(() => this.update()),
            vscode.workspace.onDidChangeWorkspaceFolders(() => this.update()),
            vscode.extensions.onDidChange(() => {
                this.claimed = claimedLanguages(vscode.extensions.all, OWN_ID);
                this.update();
            }),
            vscode.workspace.onDidChangeConfiguration(e => {
                if (e.affectsConfiguration('launch') || e.affectsConfiguration('tasks'))
                    this.update();
            }),
        ];
        this.update();
    }

    dispose(): void {
        for (const s of this.subscriptions)
            s.dispose();
    }

    /** A value of launch.json or tasks.json: the one that holds outside any folder, and the one of each folder of the workspace. */
    private static values(section: string, key: string): unknown[] {
        const folders = vscode.workspace.workspaceFolders ?? [];
        return [vscode.workspace.getConfiguration(section, null).get(key), ...folders.map(f => vscode.workspace.getConfiguration(section, f.uri).get(key))];
    }

    private update(): void {
        const hasProjects = this.workspace.projects.length > 0;
        setContext('vmac-m.buildKey', hasProjects && !hasDefaultBuildTask(KeyContexts.values('tasks', 'tasks')));
        setContext('vmac-m.debugKeys', debugKeysApply({
            hasProjects,
            launchConfigured: hasLaunchConfigurations(KeyContexts.values('launch', 'configurations')),
            language: vscode.window.activeTextEditor?.document.languageId,
            claimed: this.claimed,
        }));
    }
}
