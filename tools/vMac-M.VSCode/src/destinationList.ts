// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

import * as vscode from 'vscode';
import { destinationsArgs } from './core/args';
import { DestinationEntry, destinationEntries, offlineEntries, parseDestinations } from './core/destinations';
import { Cancelled, ToolError } from './core/tool';
import { messageOfError } from './core/util';
import { Vmacmctl, setContext } from './vmacmctl';
import { MacWorkspace } from './workspace';

/**
 * How the last look went: listed: macOS answered; off: the VM is off, so the list has what needs
 * no Mac to know; developerToolsOff and missing: vMac-M is not set up; failed: the message says why.
 */
export type ListState = 'unknown' | 'listed' | 'off' | 'developerToolsOff' | 'missing' | 'failed';

/**
 * The destinations of the VM the workspace builds in: this Mac, the devices connected to it and
 * the simulated devices of Xcode. The Destinations view, the status bar and the list to choose
 * from share them.
 */
export class DestinationList implements vscode.Disposable {
    entries: DestinationEntry[] = offlineEntries();
    state: ListState = 'unknown';
    /** What went wrong, or why the list is short. */
    message: string | undefined;
    private readonly changed = new vscode.EventEmitter<void>();
    readonly onDidChange = this.changed.event;
    private running: Promise<void> | undefined;

    constructor(private readonly tool: Vmacmctl, private readonly workspace: MacWorkspace) { }

    dispose(): void {
        this.changed.dispose();
    }

    /**
     * Asks macOS again. Without @start, a VM that is off stays off: the views ask every few
     * seconds, and none of them is a reason to start a VM. One look runs at a time.
     */
    refresh(start = false, token?: vscode.CancellationToken): Promise<void> {
        if (start)
            return (this.running ?? Promise.resolve()).then(() => this.look(true, token));
        this.running ??= this.look(false, token).finally(() => this.running = undefined);
        return this.running;
    }

    private async look(start: boolean, token?: vscode.CancellationToken): Promise<void> {
        const before = JSON.stringify([this.entries, this.state, this.message]);
        const vm = this.workspace.vm(this.workspace.active);
        try {
            const args = destinationsArgs({ vm, start, window: this.workspace.buildSettings.window });
            this.entries = destinationEntries(parseDestinations(await this.tool.json(args, { quiet: !start, token })));
            this.state = 'listed';
            this.message = undefined;
        } catch (e) {
            if (e instanceof Cancelled)
                return;
            const kind = e instanceof ToolError ? e.kind : 'failed';
            if (kind === 'vmOff') {
                this.entries = offlineEntries();
                this.state = 'off';
                this.message = 'The VM is off. Its simulated devices and the devices connected to it show here once it runs.';
            } else if (kind === 'developerToolsOff' || kind === 'missing') {
                this.entries = [];
                this.state = kind;
                this.message = undefined;
            } else {
                this.entries = offlineEntries();
                this.state = 'failed';
                this.message = 'vMac-M did not list the destinations: ' + messageOfError(e);
            }
            if (start)
                throw e;
        } finally {
            setContext('vmac-m.destinationList', this.state);
            if (before !== JSON.stringify([this.entries, this.state, this.message]))
                this.changed.fire();
        }
    }
}
