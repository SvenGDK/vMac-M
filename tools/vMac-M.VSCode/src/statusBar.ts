// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

import * as vscode from 'vscode';
import { kindOf, labelOf, shortLabelOf } from './core/destinations';
import { kindText } from './core/projects';
import { DestinationList } from './destinationList';
import { MacWorkspace } from './workspace';

/**
 * The active project, its scheme, configuration and destination, and the VM, in the status bar.
 * A click on one opens the list to choose from. They show while the workspace has a project of
 * the Mac.
 */
export class StatusBar implements vscode.Disposable {
    private readonly project = make('project', 'vMac-M: Project', 'vmac-m.selectProject', 105);
    private readonly scheme = make('scheme', 'vMac-M: Scheme', 'vmac-m.selectScheme', 104);
    private readonly configuration = make('configuration', 'vMac-M: Configuration', 'vmac-m.selectConfiguration', 103);
    private readonly destination = make('destination', 'vMac-M: Destination', 'vmac-m.selectDestination', 102);
    private readonly vm = make('vm', 'vMac-M: VM', 'vmac-m.selectVm', 101);
    private readonly subscriptions: vscode.Disposable[];

    constructor(private readonly workspace: MacWorkspace, private readonly destinations: DestinationList) {
        this.subscriptions = [
            this.project, this.scheme, this.configuration, this.destination, this.vm,
            workspace.onDidChange(() => this.update()),
            destinations.onDidChange(() => this.update()),
        ];
        this.update();
    }

    dispose(): void {
        for (const s of this.subscriptions)
            s.dispose();
    }

    private update(): void {
        const all = [this.project, this.scheme, this.configuration, this.destination, this.vm];
        const project = this.workspace.active;
        if (!project) {
            for (const item of all)
                item.hide();
            return;
        }
        this.project.text = `$(file-code) ${project.name}`;
        this.project.tooltip = `The active project of the Mac: ${kindText(project.kind)} ${project.path}`;

        const scheme = this.workspace.scheme(project);
        this.scheme.text = `$(symbol-misc) ${scheme !== undefined && scheme.length > 0 ? scheme : 'First Scheme'}`;
        this.scheme.tooltip = `The scheme ${project.name} builds with`;

        this.configuration.text = `$(gear) ${this.workspace.configuration(project)}`;
        this.configuration.tooltip = `The configuration ${project.name} builds with`;

        const destination = this.workspace.destination(project);
        const kind = kindOf(destination);
        const icon = kind === 'mac' ? 'device-desktop' : kind === 'generic' ? 'tools' : 'device-mobile';
        this.destination.text = `$(${icon}) ${shortLabelOf(destination, this.destinations.entries)}`;
        this.destination.tooltip = `Where ${project.name} builds and runs: ${labelOf(destination, this.destinations.entries)}`;

        const vm = this.workspace.vm(project);
        this.vm.text = `$(vm) ${vm ?? 'Automatic'}`;
        this.vm.tooltip = vm !== undefined
            ? `The VM whose Xcode builds: ${vm}`
            : 'The VM whose Xcode builds: vmacmctl chooses the only VM, the only running one, or the one named macos';
        for (const item of all)
            item.show();
    }
}

function make(id: string, name: string, command: string, priority: number): vscode.StatusBarItem {
    const item = vscode.window.createStatusBarItem('vmac-m.' + id, vscode.StatusBarAlignment.Left, priority);
    item.name = name;
    item.command = command;
    return item;
}
