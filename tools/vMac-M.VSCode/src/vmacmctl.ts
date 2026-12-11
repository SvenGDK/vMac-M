// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

import * as cp from 'child_process';
import * as fs from 'fs';
import * as path from 'path';
import * as vscode from 'vscode';
import {
    Cancelled, NOT_FOUND, NOT_WINDOWS, ToolError, ToolLocation, ToolResult, appBeside, failure, locateVmacmctl, parseJsonOutput,
    quoteForDisplay, registeredBin, runTool,
} from './core/tool';
import { messageOfError } from './core/util';

export function setContext(key: string, value: unknown): void {
    void vscode.commands.executeCommand('setContext', key, value);
}

export interface RunRequest {
    token?: vscode.CancellationToken;
    onLine?: (line: string) => void;
    /** Nothing of this run goes to the vMac-M output: the lists the views ask for every few seconds. */
    quiet?: boolean;
}

/**
 * vmacmctl.exe for the extension: finds it (the setting, then vMac-M's registration, then the
 * PATH), runs it, writes what it does to the vMac-M output, and tells the person what went wrong.
 */
export class Vmacmctl implements vscode.Disposable {
    readonly output = vscode.window.createOutputChannel('vMac-M');
    private location: ToolLocation | undefined;
    private searchedAt = 0;
    private searching: Promise<ToolLocation | undefined> | undefined;
    private saidSetting: string | undefined;
    private readonly subscriptions: vscode.Disposable[] = [];
    private readonly changed = new vscode.EventEmitter<void>();
    /** vmacmctl.exe was found, or is gone. */
    readonly onDidChange = this.changed.event;

    constructor(private readonly context: vscode.ExtensionContext) {
        this.subscriptions.push(this.output, this.changed, vscode.workspace.onDidChangeConfiguration(e => {
            if (e.affectsConfiguration('vmac-m.vmacmctlPath')) {
                this.location = undefined;
                this.searchedAt = 0;
                void this.find();
            }
        }));
    }

    dispose(): void {
        for (const s of this.subscriptions)
            s.dispose();
    }

    /** vmacmctl.exe, or nothing where this PC has none. */
    async find(now = false): Promise<string | undefined> {
        if (process.platform !== 'win32') {
            setContext('vmac-m.tool', 'unsupported');
            return undefined;
        }
        if (this.location && fs.existsSync(this.location.path))
            return this.location.path;
        // The views ask every few seconds: reg.exe need not start for each of them.
        if (!now && Date.now() - this.searchedAt < 3000)
            return undefined;
        this.searching ??= this.search().finally(() => this.searching = undefined);
        return (await this.searching)?.path;
    }

    private async search(): Promise<ToolLocation | undefined> {
        const before = this.location?.path;
        const setting = vscode.workspace.getConfiguration('vmac-m').get<string>('vmacmctlPath', '').trim();
        const location = await locateVmacmctl({ setting, registryBin: registeredBin, envPath: process.env.PATH });
        this.searchedAt = Date.now();
        this.location = location;
        if (setting.length > 0 && location?.source !== 'setting' && this.saidSetting !== setting) {
            this.saidSetting = setting;
            this.output.appendLine(`The setting vmac-m.vmacmctlPath names no file: ${setting}.` + (location ? ` vMac-M uses ${location.path}.` : ''));
        }
        setContext('vmac-m.tool', location ? 'found' : 'missing');
        if (before !== location?.path)
            this.changed.fire();
        return location;
    }

    /** vmacmctl.exe; fails with what to do where this PC has none. */
    async require(): Promise<string> {
        const tool = await this.find(true);
        if (tool === undefined)
            throw new ToolError(process.platform === 'win32' ? NOT_FOUND : NOT_WINDOWS, 'missing');
        return tool;
    }

    /** Runs vmacmctl to its end, whatever its exit code. */
    async run(args: readonly string[], request: RunRequest = {}): Promise<ToolResult> {
        const tool = await this.require();
        if (!request.quiet)
            this.output.appendLine('> vmacmctl ' + quoteForDisplay(args));
        const abort = new AbortController();
        const subscription = request.token?.onCancellationRequested(() => abort.abort());
        if (request.token?.isCancellationRequested)
            abort.abort();
        try {
            return await runTool(tool, args, {
                signal: abort.signal,
                onLine: line => {
                    if (!request.quiet)
                        this.output.appendLine(line);
                    request.onLine?.(line);
                },
            });
        } finally {
            subscription?.dispose();
        }
    }

    /** Runs vmacmctl and fails with what it said where it did not work. */
    async checked(args: readonly string[], request: RunRequest = {}): Promise<ToolResult> {
        const result = await this.run(args, request);
        if (result.exitCode !== 0)
            throw failure(result);
        return result;
    }

    /** Runs vmacmctl with -j among its arguments and reads its JSON. */
    async json(args: readonly string[], request: RunRequest = {}): Promise<unknown> {
        return parseJsonOutput((await this.checked(args, request)).stdout);
    }

    /** Starts vMac-M's app with a request: nothing for the Control Center, "settings VM", "new". */
    async startApp(args: readonly string[]): Promise<void> {
        const app = appBeside(await this.require());
        if (!fs.existsSync(app))
            throw new ToolError(`vMac-M's app is not where vmacmctl.exe is: ${app}. Install vMac-M again.`, 'failed');
        // On its own: the app runs on after Visual Studio Code ends, and holds none of its pipes.
        cp.spawn(app, [...args], { cwd: path.dirname(app), detached: true, stdio: 'ignore' }).unref();
    }

    /** The folder of the extension's logs, made where it is not there yet. */
    logFile(name: string): string {
        const folder = this.context.logUri.fsPath;
        fs.mkdirSync(folder, { recursive: true });
        return path.join(folder, name);
    }

    showGuide(): void {
        void vscode.commands.executeCommand('markdown.showPreview', vscode.Uri.joinPath(this.context.extensionUri, 'README.md'));
    }

    /**
     * Tells the person what went wrong with @what, and what to do: the guide where vmacmctl.exe is
     * missing or vMac-M's developer tools are off, the output for anything else. A run the person
     * stopped needs no message.
     */
    report(e: unknown, what: string): void {
        if (e instanceof Cancelled)
            return;
        const message = messageOfError(e);
        this.output.appendLine(`${what}: ${message}`);
        if (e instanceof ToolError && (e.kind === 'missing' || e.kind === 'developerToolsOff')) {
            if (process.platform !== 'win32') {
                void vscode.window.showErrorMessage(message);
                return;
            }
            void vscode.window.showErrorMessage(message, 'Show Guide').then(choice => {
                if (choice === 'Show Guide')
                    this.showGuide();
            });
            return;
        }
        void vscode.window.showErrorMessage(`${what} did not work: ${message}`, 'Show Output').then(choice => {
            if (choice === 'Show Output')
                this.output.show(true);
        });
    }

    /**
     * Runs vmacmctl with a notification that shows its last line and can stop it. Gives its result,
     * or nothing where it failed, which the person is told, or was stopped.
     */
    async job(title: string, args: readonly string[]): Promise<ToolResult | undefined> {
        try {
            return await vscode.window.withProgress({ location: vscode.ProgressLocation.Notification, title, cancellable: true },
                (progress, token) => this.checked(args, { token, onLine: line => progress.report({ message: line }) }));
        } catch (e) {
            this.report(e, title);
            return undefined;
        }
    }
}
