// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import * as vscode from 'vscode';
import { SimulatorAction, logArgs, simulatorArgs, simulatorListArgs } from './core/args';
import { SAMPLE_PUSH } from './core/catalog';
import { findEntry, kindOf, labelOf, targetOf } from './core/destinations';
import { list, quoteForDisplay, terminalInvocation, text } from './core/tool';
import { fileStamp } from './core/util';
import { DestinationList } from './destinationList';
import { DestinationNode } from './destinationView';
import { Vmacmctl } from './vmacmctl';
import { MacWorkspace } from './workspace';

/** A simulated device a command works on. */
interface Device {
    /** What vmacmctl xcode-simulator takes: the device's identifier, or its name. */
    device: string;
    name: string;
}

/**
 * The commands for Xcode's Simulator and for logs, through vmacmctl xcode-simulator and
 * xcode-log. Each works on the device of the Destinations view's menu, else on the active
 * destination where that is a simulated device, else on one the person picks.
 */
export class Simulator {
    constructor(private readonly tool: Vmacmctl, private readonly workspace: MacWorkspace, private readonly destinations: DestinationList,
        private readonly state: vscode.Memento) { }

    private get vm(): string | undefined {
        return this.workspace.vm(this.workspace.active);
    }

    private async device(node: DestinationNode | undefined, what: string): Promise<Device | undefined> {
        if (node !== undefined && node.kind === 'entry' && node.entry.group === 'simulator')
            return { device: node.entry.id ?? targetOf(node.entry.value), name: node.entry.name };
        const active = this.workspace.destination(this.workspace.active);
        if (node === undefined && kindOf(active) === 'simulator') {
            const entry = findEntry(active, this.destinations.entries);
            return { device: entry?.id ?? targetOf(active), name: entry?.name ?? targetOf(active) };
        }
        // The Simulator's own list: every device, also where the destinations are not listed yet.
        const devices = await vscode.window.withProgress({ location: vscode.ProgressLocation.Notification, title: 'Listing the simulated devices', cancellable: true },
            (_progress, token) => this.tool.json(simulatorListArgs(this.vm), { token }));
        const items = list(devices).map(d => ({
            label: text(d, 'name'),
            description: `${text(d, 'platform')} ${text(d, 'os')}`.trim(),
            detail: text(d, 'state'),
            id: text(d, 'id'),
        })).filter(d => d.id.length > 0);
        if (items.length === 0) {
            void vscode.window.showInformationMessage('Xcode\'s Simulator has no device. Add one in Xcode: Window > Devices and Simulators.');
            return undefined;
        }
        const choice = await vscode.window.showQuickPick(items, { placeHolder: `The simulated device to ${what}`, matchOnDescription: true });
        return choice ? { device: choice.id, name: choice.label } : undefined;
    }

    private async guard(what: string, run: () => Promise<void>): Promise<void> {
        try {
            await run();
        } catch (e) {
            this.tool.report(e, what);
        }
    }

    private async simple(action: SimulatorAction, node: DestinationNode | undefined, what: string, title: (name: string) => string): Promise<void> {
        await this.guard(what, async () => {
            const device = await this.device(node, what);
            if (!device)
                return;
            await this.tool.job(title(device.name), simulatorArgs(action, device.device, [], this.vm));
            void this.destinations.refresh();
        });
    }

    boot(node?: DestinationNode): Promise<void> {
        return this.simple('boot', node, 'boot', name => `Starting the simulated ${name}`);
    }

    shutDown(node?: DestinationNode): Promise<void> {
        return this.simple('shutdown', node, 'shut down', name => `Shutting down the simulated ${name}`);
    }

    erase(node?: DestinationNode): Promise<void> {
        return this.guard('Erasing the simulated device', async () => {
            const device = await this.device(node, 'erase');
            if (!device)
                return;
            const yes = 'Erase';
            if (await vscode.window.showWarningMessage(`Erase the simulated ${device.name}? Its apps, their data and its settings are gone.`, { modal: true }, yes) !== yes)
                return;
            await this.tool.job(`Erasing the simulated ${device.name}`, simulatorArgs('erase', device.device, [], this.vm));
            void this.destinations.refresh();
        });
    }

    screenshot(node?: DestinationNode): Promise<void> {
        return this.guard('Taking a screenshot', async () => {
            const device = await this.device(node, 'take a screenshot of');
            if (!device)
                return;
            const result = await this.tool.job(`Taking a screenshot of the simulated ${device.name}`, simulatorArgs('screenshot', device.device, [], this.vm));
            if (!result)
                return;
            // The command prints the file it wrote.
            const file = result.stdout.split(/\r?\n/).map(l => l.trim()).reverse().find(l => l.length > 0 && fs.existsSync(l));
            if (file === undefined) {
                void vscode.window.showInformationMessage(`The screenshot of ${device.name} is in Pictures\\vMac-M.`);
                return;
            }
            offer(file, `The screenshot of ${device.name} is ${file}.`);
        });
    }

    record(node?: DestinationNode): Promise<void> {
        return this.guard('Recording a video', async () => {
            const device = await this.device(node, 'record');
            if (!device)
                return;
            const tool = await this.tool.require();
            const target = await vscode.window.showSaveDialog({
                title: `A video of the simulated ${device.name}`,
                defaultUri: vscode.Uri.file(path.join(os.homedir(), 'Videos', `${device.name} ${fileStamp(new Date())}.mp4`)),
                filters: { 'MPEG-4 video': ['mp4'] },
            });
            if (!target)
                return;
            const seconds = await vscode.window.showInputBox({
                title: `A video of the simulated ${device.name}`,
                prompt: 'How many seconds to record. Empty: until you press Ctrl+C in the terminal.',
                validateInput: value => value.trim().length === 0 || /^[1-9]\d{0,4}$/.test(value.trim()) ? undefined : 'A whole number of seconds, or nothing.',
            });
            if (seconds === undefined)
                return;
            const rest = ['--out', target.fsPath, ...(seconds.trim().length > 0 ? ['--seconds', seconds.trim()] : [])];
            const args = simulatorArgs('record', device.device, rest, this.vm);
            this.tool.output.appendLine('> vmacmctl ' + quoteForDisplay(args));
            // In a terminal: Ctrl+C there ends the recording as Xcode's own tool expects it, and the video is whole.
            const terminal = vscode.window.createTerminal({
                name: `Record ${device.name}`,
                ...terminalInvocation(tool, args),
                iconPath: new vscode.ThemeIcon('record'),
                isTransient: true,
            });
            terminal.show();
            const closed = vscode.window.onDidCloseTerminal(t => {
                if (t !== terminal)
                    return;
                closed.dispose();
                if (fs.existsSync(target.fsPath))
                    offer(target.fsPath, `The video of ${device.name} is ${target.fsPath}.`);
            });
        });
    }

    openUrl(node?: DestinationNode): Promise<void> {
        return this.guard('Opening the URL', async () => {
            const device = await this.device(node, 'open a URL in');
            if (!device)
                return;
            const url = await vscode.window.showInputBox({
                title: `Open a URL in the simulated ${device.name}`,
                prompt: 'A web address, or a URL one of its apps opens',
                value: this.state.get<string>('simulator.url', 'https://'),
                validateInput: value => /^[a-z][a-z0-9+.-]*:\S+$/i.test(value.trim()) ? undefined : 'A URL starts with its scheme, as https://example.com does.',
            });
            if (url === undefined)
                return;
            await this.state.update('simulator.url', url.trim());
            await this.tool.job(`Opening ${url.trim()} in the simulated ${device.name}`, simulatorArgs('open-url', device.device, [url.trim()], this.vm));
        });
    }

    push(node?: DestinationNode): Promise<void> {
        return this.guard('Sending the push notification', async () => {
            const device = await this.device(node, 'send a push notification to');
            if (!device)
                return;
            const bundle = await vscode.window.showInputBox({
                title: `A push notification for the simulated ${device.name}`,
                prompt: 'The bundle identifier of the app that gets it',
                value: this.state.get<string>('simulator.bundle', ''),
                placeHolder: 'com.example.MyApp',
                validateInput: value => /^[A-Za-z0-9.-]+$/.test(value.trim()) ? undefined : 'A bundle identifier has letters, digits, dots and hyphens.',
            });
            if (bundle === undefined)
                return;
            await this.state.update('simulator.bundle', bundle.trim());
            const sample = 'Send a Sample Notification';
            const choose = 'Choose a Payload File...';
            const choice = await vscode.window.showQuickPick([
                { label: sample, detail: 'A title, a text and the default sound' },
                { label: choose, detail: 'A JSON file with the notification, as Apple\'s push service takes it' },
            ], { placeHolder: 'What the notification says' });
            if (!choice)
                return;
            let payload: string;
            let temporary = false;
            if (choice.label === sample) {
                payload = path.join(os.tmpdir(), `vmac-push-${Date.now()}.json`);
                fs.writeFileSync(payload, SAMPLE_PUSH);
                temporary = true;
            } else {
                const files = await vscode.window.showOpenDialog({ title: 'The payload of the push notification', filters: { JSON: ['json', 'apns'] }, canSelectMany: false });
                if (!files || files.length === 0)
                    return;
                payload = files[0].fsPath;
            }
            try {
                await this.tool.job(`Sending a push notification to ${bundle.trim()} in the simulated ${device.name}`,
                    simulatorArgs('push', device.device, [bundle.trim(), payload], this.vm));
            } finally {
                if (temporary)
                    fs.rm(payload, { force: true }, () => undefined);
            }
        });
    }

    /** The log of a destination in a terminal, until Ctrl+C: this Mac's or a simulated device's. */
    showLog(node?: DestinationNode): Promise<void> {
        return this.guard('Showing the log', async () => {
            const destination = node !== undefined && node.kind === 'entry' ? node.entry.value : this.workspace.destination(this.workspace.active);
            const name = labelOf(destination, this.destinations.entries);
            const kind = kindOf(destination);
            if (kind === 'generic') {
                void vscode.window.showInformationMessage(`${name} builds only and has no log. Choose My Mac or a simulated device.`);
                return;
            }
            if (kind === 'device') {
                // vmacmctl xcode-log reads the Mac's log and a simulated device's; macOS has no command for a connected device's.
                void vscode.window.showInformationMessage(`vMac-M shows the log of My Mac and of simulated devices. For ${name}, open Xcode's Devices and Simulators window; what your app prints shows in the terminal that runs it.`);
                return;
            }
            const tool = await this.tool.require();
            // A simulated device by its identifier where the list has it: a name may stand for several.
            const entry = findEntry(destination, this.destinations.entries);
            const value = entry?.group === 'simulator' && entry.id !== undefined ? 'simulator:' + entry.id : destination;
            const args = logArgs({ vm: this.vm, destination: value });
            this.tool.output.appendLine('> vmacmctl ' + quoteForDisplay(args));
            vscode.window.createTerminal({
                name: `Log: ${entry?.name ?? name}`,
                ...terminalInvocation(tool, args),
                iconPath: new vscode.ThemeIcon('output'),
                isTransient: true,
            }).show();
        });
    }
}

/** Says where a file is, and offers to open it or to show it in Explorer. */
export function offer(file: string, message: string): void {
    void vscode.window.showInformationMessage(message, 'Open', 'Show in Explorer').then(choice => {
        if (choice === 'Open')
            void vscode.env.openExternal(vscode.Uri.file(file));
        else if (choice === 'Show in Explorer')
            void vscode.commands.executeCommand('revealFileInOS', vscode.Uri.file(file));
    });
}
