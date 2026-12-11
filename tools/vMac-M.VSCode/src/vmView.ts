// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

import * as vscode from 'vscode';
import { VmView, appArgs, listVmsArgs, vmArgs } from './core/args';
import { ToolError } from './core/tool';
import { messageOfError } from './core/util';
import { Vm, contextOf, defaultSnapshotName, describeVm, lastLine, memoryText, parseSnapshots, parseVms, snapshotLabel, stateText } from './core/vms';
import { Vmacmctl, setContext } from './vmacmctl';

export const VMS_VIEW = 'vmac-m.vms';

/** How often the views look again while they show. */
export const REFRESH_MILLISECONDS = 5000;

/**
 * The Virtual Macs view: vMac-M's VMs with their state, processors and memory, and the actions
 * the Control Center has for them. It looks again every 5 seconds while it shows. An action
 * leaves its VM without buttons until it ends, and says in the status bar how it ended.
 */
export class VirtualMacsView implements vscode.TreeDataProvider<Vm>, vscode.Disposable {
    vms: Vm[] = [];
    private readonly busy = new Set<string>();
    private readonly changed = new vscode.EventEmitter<void>();
    readonly onDidChangeTreeData = this.changed.event;
    /** The list of VMs changed: a VM came, went, started or stopped. */
    private readonly listed = new vscode.EventEmitter<void>();
    readonly onDidList = this.listed.event;
    private readonly view: vscode.TreeView<Vm>;
    private timer: NodeJS.Timeout | undefined;
    private refreshing: Promise<void> | undefined;
    private readonly subscriptions: vscode.Disposable[] = [];

    constructor(private readonly tool: Vmacmctl) {
        this.view = vscode.window.createTreeView(VMS_VIEW, { treeDataProvider: this, showCollapseAll: false });
        this.subscriptions.push(this.view, this.changed, this.listed,
            this.view.onDidChangeVisibility(e => this.watch(e.visible)),
            tool.onDidChange(() => void this.refresh()));
        this.watch(this.view.visible);
    }

    dispose(): void {
        this.watch(false);
        for (const s of this.subscriptions)
            s.dispose();
    }

    /** Looks every 5 seconds while the view shows, and at once as it comes up. */
    private watch(visible: boolean): void {
        if (this.timer !== undefined) {
            clearInterval(this.timer);
            this.timer = undefined;
        }
        if (visible) {
            void this.refresh();
            this.timer = setInterval(() => void this.refresh(), REFRESH_MILLISECONDS);
        }
    }

    getTreeItem(vm: Vm): vscode.TreeItem {
        const busy = this.busy.has(vm.name.toLowerCase());
        const item = new vscode.TreeItem(vm.display, vscode.TreeItemCollapsibleState.None);
        item.id = vm.name;
        item.description = describeVm(vm);
        item.contextValue = contextOf(vm, busy);
        item.iconPath = busy ? new vscode.ThemeIcon('loading~spin') : iconOf(vm.status);
        const tip = new vscode.MarkdownString();
        tip.appendMarkdown(`**${escapeMarkdown(vm.display)}**\n\n`);
        tip.appendMarkdown(`| | |\n|---|---|\n| Name | ${escapeMarkdown(vm.name)} |\n| State | ${stateText(vm.status)} |\n`);
        tip.appendMarkdown(`| Processors | ${escapeMarkdown(vm.cpus)} |\n| Memory | ${escapeMarkdown(memoryText(vm.memory))} |\n`);
        tip.appendMarkdown(`| Disk | ${escapeMarkdown(vm.disk)} |\n| vMac-M's tools | ${escapeMarkdown(vm.tools || 'none')} |\n`);
        item.tooltip = tip;
        return item;
    }

    getChildren(vm?: Vm): Vm[] {
        return vm ? [] : this.vms;
    }

    /** Asks vmacmctl for the VMs again. Calls that come while it asks wait for the same answer. */
    refresh(): Promise<void> {
        this.refreshing ??= this.list().finally(() => this.refreshing = undefined);
        return this.refreshing;
    }

    private async list(): Promise<void> {
        const before = JSON.stringify(this.vms);
        try {
            if (await this.tool.find() === undefined) {
                // The view's welcome text says what to do.
                this.vms = [];
                this.view.message = undefined;
                setContext('vmac-m.vmList', 'none');
            } else {
                this.vms = parseVms(await this.tool.json(listVmsArgs(), { quiet: true }));
                this.view.message = undefined;
                setContext('vmac-m.vmList', this.vms.length > 0 ? 'some' : 'none');
            }
        } catch (e) {
            if (e instanceof ToolError && e.kind === 'missing') {
                this.vms = [];
                this.view.message = undefined;
                setContext('vmac-m.vmList', 'none');
            } else {
                this.view.message = 'vMac-M did not list its VMs: ' + messageOfError(e);
                setContext('vmac-m.vmList', 'failed');
            }
        }
        // The view is drawn anew only where something changed: it looks every few seconds, and a menu or a selection stays as it is.
        if (before !== JSON.stringify(this.vms)) {
            this.changed.fire();
            this.listed.fire();
        }
    }

    // ------------------------------------------------------------------ actions

    /**
     * The VM an action is for: the one of the view's menu, else one the person picks from those
     * the action fits, as the Command Palette has no VM to go by.
     */
    private async pick(vm: Vm | undefined, fits: (vm: Vm) => boolean, what: string): Promise<Vm | undefined> {
        // The view's menu gives the VM; a key or the Command Palette gives none.
        if (typeof vm === 'object' && vm !== null && typeof vm.name === 'string')
            return this.vms.find(v => v.name === vm.name) ?? vm;
        await this.tool.require();
        await this.refresh();
        const candidates = this.vms.filter(v => fits(v) && !this.busy.has(v.name.toLowerCase()));
        if (candidates.length === 0) {
            void vscode.window.showInformationMessage(this.vms.length === 0 ? 'There is no VM yet.' : `No VM is in a state to ${what}.`);
            return undefined;
        }
        const choice = await vscode.window.showQuickPick(candidates.map(v => ({ label: v.display, description: describeVm(v), vm: v })),
            { placeHolder: `The VM to ${what}` });
        return choice?.vm;
    }

    /** Runs vmacmctl for a VM. The view shows that it works on the VM, and the status bar how it ended. */
    private async act(vm: Vm, doing: string, args: string[]): Promise<void> {
        const key = vm.name.toLowerCase();
        if (this.busy.has(key))
            return;
        this.busy.add(key);
        this.changed.fire();
        try {
            const result = await vscode.window.withProgress({ location: { viewId: VMS_VIEW } }, () => this.tool.checked(args));
            vscode.window.setStatusBarMessage(lastLine(result.stdout) || `${vm.display}: done.`, 8000);
        } catch (e) {
            this.tool.report(e, `${doing} ${vm.display}`);
        } finally {
            this.busy.delete(key);
            this.changed.fire();
            await this.refresh();
        }
    }

    private async guard(what: string, run: () => Promise<void>): Promise<void> {
        try {
            await run();
        } catch (e) {
            this.tool.report(e, what);
        }
    }

    /** Asks before an action that loses what macOS has not saved, or that cannot be undone. */
    private async confirm(text: string, yes: string): Promise<boolean> {
        return await vscode.window.showWarningMessage(text, { modal: true }, yes) === yes;
    }

    start(item: Vm | undefined, view?: VmView): Promise<void> {
        return this.guard('Starting the VM', async () => {
            const vm = await this.pick(item, v => v.status === 'stopped', 'start');
            if (vm)
                await this.act(vm, 'Starting', vmArgs.start(vm.name, view));
        });
    }

    resume(item: Vm | undefined): Promise<void> {
        return this.guard('Resuming the VM', async () => {
            const vm = await this.pick(item, v => v.status === 'paused', 'resume');
            if (vm)
                await this.act(vm, 'Resuming', vmArgs.resume(vm.name));
        });
    }

    pause(item: Vm | undefined): Promise<void> {
        return this.guard('Pausing the VM', async () => {
            const vm = await this.pick(item, v => v.status === 'running', 'pause');
            if (vm)
                await this.act(vm, 'Pausing', vmArgs.pause(vm.name));
        });
    }

    show(item: Vm | undefined, coherence: boolean): Promise<void> {
        return this.guard('Showing the VM', async () => {
            const vm = await this.pick(item, v => v.status === 'running', coherence ? 'show in Coherence' : 'show in its window');
            if (vm)
                await this.act(vm, coherence ? 'Switching to Coherence' : 'Showing', coherence ? vmArgs.coherence(vm.name) : vmArgs.showWindow(vm.name));
        });
    }

    restart(item: Vm | undefined): Promise<void> {
        return this.guard('Restarting the VM', async () => {
            const vm = await this.pick(item, v => v.status === 'running', 'restart');
            if (vm)
                await this.act(vm, 'Restarting', vmArgs.restart(vm.name));
        });
    }

    shutDown(item: Vm | undefined): Promise<void> {
        return this.guard('Shutting down the VM', async () => {
            const vm = await this.pick(item, isOn, 'shut down');
            if (vm)
                await this.act(vm, 'Shutting down', vmArgs.shutDown(vm.name));
        });
    }

    turnOff(item: Vm | undefined): Promise<void> {
        return this.guard('Turning off the VM', async () => {
            const vm = await this.pick(item, isOn, 'turn off');
            if (vm && await this.confirm(`Turn ${vm.display} off at once, as a power cut does? What macOS has not saved is lost.`, 'Turn Off'))
                await this.act(vm, 'Turning off', vmArgs.turnOff(vm.name));
        });
    }

    reset(item: Vm | undefined): Promise<void> {
        return this.guard('Resetting the VM', async () => {
            const vm = await this.pick(item, v => v.status === 'running', 'reset');
            if (vm && await this.confirm(`Reset ${vm.display}, as the reset button of a PC does? What macOS has not saved is lost.`, 'Reset'))
                await this.act(vm, 'Resetting', vmArgs.reset(vm.name));
        });
    }

    snapshot(item: Vm | undefined): Promise<void> {
        return this.guard('Taking a snapshot', async () => {
            const vm = await this.pick(item, v => v.status === 'stopped', 'take a snapshot of: a snapshot keeps the state of a VM that is off');
            if (!vm)
                return;
            const name = await vscode.window.showInputBox({
                title: `A snapshot of ${vm.display}`,
                prompt: 'The snapshot\'s name',
                value: defaultSnapshotName(new Date()),
                validateInput: value => value.trim().length === 0 ? 'Give the snapshot a name.' : undefined,
            });
            if (name !== undefined)
                await this.act(vm, 'Taking a snapshot of', vmArgs.snapshot(vm.name, name.trim()));
        });
    }

    snapshotSwitch(item: Vm | undefined): Promise<void> {
        return this.guard('Going back to a snapshot', async () => {
            const vm = await this.pick(item, v => v.status === 'stopped', 'take back to a snapshot: only a VM that is off goes back');
            if (!vm)
                return;
            const snapshot = await this.pickSnapshot(vm, 'The snapshot to go back to');
            if (snapshot && await this.confirm(`Take ${vm.display} back to ${snapshot.label}? What changed since is gone.`, 'Go Back'))
                await this.act(vm, 'Going back to the snapshot of', vmArgs.snapshotSwitch(vm.name, snapshot.id));
        });
    }

    snapshotDelete(item: Vm | undefined): Promise<void> {
        return this.guard('Deleting a snapshot', async () => {
            const vm = await this.pick(item, v => v.status === 'stopped', 'delete a snapshot of: only a VM that is off lets go of one');
            if (!vm)
                return;
            const snapshot = await this.pickSnapshot(vm, 'The snapshot to delete');
            if (snapshot && await this.confirm(`Delete the snapshot ${snapshot.label} of ${vm.display}? It cannot be undone.`, 'Delete'))
                await this.act(vm, 'Deleting the snapshot of', vmArgs.snapshotDelete(vm.name, snapshot.id));
        });
    }

    private async pickSnapshot(vm: Vm, placeHolder: string): Promise<{ id: string; label: string } | undefined> {
        const snapshots = parseSnapshots(await this.tool.json(vmArgs.snapshotList(vm.name), { quiet: true }));
        if (snapshots.length === 0) {
            void vscode.window.showInformationMessage(`${vm.display} has no snapshot.`);
            return undefined;
        }
        const choice = await vscode.window.showQuickPick(snapshots.map(s => ({ label: snapshotLabel(s), description: s.id, id: s.id })), { placeHolder });
        return choice ? { id: choice.id, label: choice.label } : undefined;
    }

    installTools(item: Vm | undefined): Promise<void> {
        return this.guard("Installing vMac-M's tools", async () => {
            const vm = await this.pick(item, v => v.status === 'running', "install vMac-M's tools in");
            if (vm)
                await this.act(vm, "Installing vMac-M's tools in", vmArgs.installTools(vm.name));
        });
    }

    backup(item: Vm | undefined): Promise<void> {
        return this.guard('Backing up the VM', async () => {
            const vm = await this.pick(item, v => v.status === 'stopped', 'back up: a backup copies a VM that is off');
            if (vm)
                await this.act(vm, 'Backing up', vmArgs.backup(vm.name));
        });
    }

    settings(item: Vm | undefined): Promise<void> {
        return this.guard("Opening the VM's settings", async () => {
            const vm = await this.pick(item, () => true, 'open the settings of');
            if (vm)
                await this.tool.startApp(appArgs.settings(vm.name));
        });
    }
}

function isOn(vm: Vm): boolean {
    return vm.status === 'running' || vm.status === 'paused';
}

function iconOf(status: string): vscode.ThemeIcon {
    switch (status) {
        case 'running': return new vscode.ThemeIcon('vm-running', new vscode.ThemeColor('testing.iconPassed'));
        case 'paused': return new vscode.ThemeIcon('debug-pause', new vscode.ThemeColor('testing.iconQueued'));
        case 'stopped': return new vscode.ThemeIcon('vm-outline');
        default: return new vscode.ThemeIcon('vm');
    }
}

function escapeMarkdown(text: string): string {
    return text.replace(/[\\`*_{}[\]()#+\-.!|<>]/g, '\\$&');
}
