// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

import * as vscode from 'vscode';
import { DestinationEntry, DestinationGroup, GROUP_TITLES, findEntry, withCurrent } from './core/destinations';
import { DestinationList } from './destinationList';
import { REFRESH_MILLISECONDS } from './vmView';
import { MacWorkspace } from './workspace';

export const DESTINATIONS_VIEW = 'vmac-m.destinations';

/** A line of the Destinations view: a destination, or the heading of a group of them. */
export type DestinationNode = { kind: 'entry'; entry: DestinationEntry } | { kind: 'group'; group: DestinationGroup; entries: DestinationEntry[] };

/**
 * The Destinations view: where the active project can build and run, as the running VM lists
 * it. A click makes a destination the active project's. It looks again every 5 seconds while it
 * shows, and never starts a VM for that. macOS lists its devices with Xcode's tools, which take
 * their time in a VM: after a look that took long, the next one waits twice as long as it took,
 * so that the view never keeps macOS busy more than a third of the time.
 */
export class DestinationView implements vscode.TreeDataProvider<DestinationNode>, vscode.Disposable {
    private readonly changed = new vscode.EventEmitter<void>();
    readonly onDidChangeTreeData = this.changed.event;
    private readonly view: vscode.TreeView<DestinationNode>;
    private timer: NodeJS.Timeout | undefined;
    /** Counts the times the view came up or went away: a look of an earlier time plans no next one. */
    private shown = 0;
    private readonly subscriptions: vscode.Disposable[] = [];

    constructor(private readonly list: DestinationList, private readonly workspace: MacWorkspace) {
        this.view = vscode.window.createTreeView(DESTINATIONS_VIEW, { treeDataProvider: this, showCollapseAll: false });
        this.subscriptions.push(this.view, this.changed,
            this.view.onDidChangeVisibility(e => this.watch(e.visible)),
            list.onDidChange(() => this.show()),
            workspace.onDidChange(() => this.show()));
        this.watch(this.view.visible);
    }

    dispose(): void {
        this.watch(false);
        for (const s of this.subscriptions)
            s.dispose();
    }

    private watch(visible: boolean): void {
        const shown = ++this.shown;
        if (this.timer !== undefined) {
            clearTimeout(this.timer);
            this.timer = undefined;
        }
        if (visible)
            void this.look(shown);
    }

    private async look(shown: number): Promise<void> {
        const started = Date.now();
        await this.list.refresh();
        if (shown === this.shown)
            this.timer = setTimeout(() => void this.look(shown), Math.max(REFRESH_MILLISECONDS, 2 * (Date.now() - started)));
    }

    private show(): void {
        this.view.message = this.list.message;
        this.changed.fire();
    }

    /** The destinations to show: the list, with the active project's destination in it also where macOS does not list it now. */
    private entries(): DestinationEntry[] {
        if (this.list.entries.length === 0)
            return [];
        return withCurrent(this.list.entries, this.workspace.destination(this.workspace.active));
    }

    getChildren(node?: DestinationNode): DestinationNode[] {
        if (node)
            return node.kind === 'group' ? node.entries.map(entry => ({ kind: 'entry', entry })) : [];
        const entries = this.entries();
        const nodes: DestinationNode[] = entries.filter(e => e.group === 'mac').map(entry => ({ kind: 'entry', entry }));
        for (const group of ['device', 'buildOnly', 'simulator'] as const) {
            const members = entries.filter(e => e.group === group);
            if (members.length > 0)
                nodes.push({ kind: 'group', group, entries: members });
        }
        return nodes;
    }

    getTreeItem(node: DestinationNode): vscode.TreeItem {
        if (node.kind === 'group') {
            const heading = new vscode.TreeItem(GROUP_TITLES[node.group], vscode.TreeItemCollapsibleState.Expanded);
            heading.id = 'group:' + node.group;
            heading.contextValue = 'group';
            return heading;
        }
        const entry = node.entry;
        const active = findEntry(this.workspace.destination(this.workspace.active), this.entries())?.value === entry.value;
        const item = new vscode.TreeItem(entry.name, vscode.TreeItemCollapsibleState.None);
        item.id = 'entry:' + entry.value;
        const state = entry.state !== undefined && entry.state.length > 0 && entry.state !== 'connected' && entry.state !== 'ready' ? entry.state : '';
        item.description = [entry.system, state, active ? 'active' : ''].filter(p => p.length > 0).join(', ');
        item.tooltip = `${entry.label}\n${entry.value}`;
        item.iconPath = active ? new vscode.ThemeIcon('check') : iconOf(entry.group);
        item.contextValue = contextOf(entry);
        item.command = { command: 'vmac-m.destination.use', title: 'Use as Destination', arguments: [node] };
        return item;
    }
}

function iconOf(group: DestinationGroup): vscode.ThemeIcon {
    switch (group) {
        case 'mac': return new vscode.ThemeIcon('device-desktop');
        case 'buildOnly': return new vscode.ThemeIcon('tools');
        default: return new vscode.ThemeIcon('device-mobile');
    }
}

/** What tells the menus which commands fit a destination. */
function contextOf(entry: DestinationEntry): string {
    switch (entry.group) {
        case 'mac': return 'destination.mac';
        case 'device': return 'destination.device';
        case 'buildOnly': return 'destination.buildOnly';
        default: return entry.state?.toLowerCase() === 'booted' ? 'destination.simulator.booted' : 'destination.simulator.off';
    }
}
