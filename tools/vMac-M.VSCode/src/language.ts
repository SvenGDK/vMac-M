// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

import { ChildProcess } from 'child_process';
import * as path from 'path';
import * as vscode from 'vscode';
import { CloseAction, DocumentSelector, ErrorAction, LanguageClient, RevealOutputChannelOn, State } from 'vscode-languageclient/node';
import { Target, lspArgs } from './core/args';
import { MacProject, isWithin, rootOf } from './core/projects';
import { classify, killTree, quoteForDisplay, spawnTool } from './core/tool';
import { Debouncer, globOf, messageOfError } from './core/util';
import { Vmacmctl } from './vmacmctl';
import { MacWorkspace } from './workspace';

/**
 * A file's address as the language server gets it. Visual Studio Code writes a drive's colon as
 * %3A (file:///c%3A/Projects/App.swift), which vmacmctl does not take for a drive: the colon goes
 * out as it is, as Visual Studio sends it.
 */
export function fileUri(uri: vscode.Uri): string {
    return uri.toString().replace(/^file:\/\/\/([A-Za-z])%3A/i, 'file:///$1:');
}

/** The languages Xcode's language server knows. */
export const LANGUAGES: readonly string[] = ['swift', 'objective-c', 'objective-cpp', 'c', 'cpp'];

/** What a server is started with. */
interface Plan {
    tool: string;
    args: string[];
    /** The folders whose files it serves. */
    roots: string[];
    log: string | undefined;
}

/**
 * Xcode's language server (sourcekit-lsp) in macOS, through vmacmctl xcode-lsp, for the Swift,
 * Objective-C, C and C++ files in the folders of the workspace's projects of the Mac: completion,
 * hover, go to definition, references, rename, code actions and errors as you type. One server
 * serves all projects, each with its own scheme and destination. It starts with the first such
 * file that opens, and again, a moment after the last change, where the projects, a scheme, a
 * destination or the VM changed what it is started with.
 */
export class LanguageService implements vscode.Disposable {
    readonly channel = vscode.window.createOutputChannel('vMac-M Language Server');
    private client: LanguageClient | undefined;
    private server: ChildProcess | undefined;
    /** What the running server was started with, to tell whether a change is one for it. */
    private running: string | undefined;
    /** What the server last wrote on its error output: why it ended, where it did. */
    private lastWords = '';
    private readonly again = new Debouncer(1500, () => void this.restart(false, false));
    /** One start or stop at a time. */
    private queue: Promise<void> = Promise.resolve();
    /**
     * The server ended by itself, as it does where its VM shuts down. It then stays off until a
     * file opens or the person starts it: another scheme or destination is no reason to start a VM.
     */
    private endedByItself = false;
    private readonly subscriptions: vscode.Disposable[] = [];
    /** How often the server was started: the extension's tests wait for a restart by it. */
    starts = 0;

    constructor(private readonly tool: Vmacmctl, private readonly workspace: MacWorkspace) {
        this.subscriptions.push(
            this.channel, this.again,
            vscode.workspace.onDidOpenTextDocument(document => {
                if (this.client === undefined && this.serves(document)) {
                    this.endedByItself = false;
                    void this.restart(false, false);
                }
            }),
            workspace.onDidChange(() => {
                if (this.client !== undefined || (this.wanted() && !this.endedByItself))
                    this.again.trigger();
            }),
            vscode.workspace.onDidChangeConfiguration(e => {
                if (e.affectsConfiguration('vmac-m.languageServer') || e.affectsConfiguration('vmac-m.startVmWithWindow') ||
                    e.affectsConfiguration('vmac-m.vmacmctlPath'))
                    this.again.trigger();
            }),
        );
    }

    dispose(): void {
        void this.stop();
        for (const s of this.subscriptions)
            s.dispose();
    }

    get state(): 'stopped' | 'starting' | 'running' {
        switch (this.client?.state) {
            case State.Running: return 'running';
            case State.Starting: return 'starting';
            default: return 'stopped';
        }
    }

    private get enabled(): boolean {
        return vscode.workspace.getConfiguration('vmac-m').get<boolean>('languageServer.enabled', true);
    }

    /** The folders whose files the server knows: each project's folder, or the folder its copy in macOS starts at. */
    private roots(): string[] {
        const all = this.workspace.projects.map(rootOf);
        // A folder inside another of them is served with that one.
        return all.filter((r, i) => !all.some((o, j) => i !== j && isWithin(r, o) && (o.length < r.length || j < i)));
    }

    private serves(document: vscode.TextDocument): boolean {
        return document.uri.scheme === 'file' && LANGUAGES.includes(document.languageId) &&
            this.roots().some(r => isWithin(document.uri.fsPath, r));
    }

    /** Whether there is a reason to run the server: it is on, and a file it serves is open. */
    private wanted(): boolean {
        return this.enabled && this.workspace.projects.length > 0 && vscode.workspace.textDocuments.some(d => this.serves(d));
    }

    /** The projects of one server: the active one first, and those that build in the same VM. */
    private targets(): Target[] {
        const active = this.workspace.active;
        if (!active)
            return [];
        const vm = this.workspace.vm(active);
        const projects: MacProject[] = [active, ...this.workspace.projects.filter(p => p !== active && this.workspace.vm(p) === vm)];
        return projects.map(p => this.workspace.target(p));
    }

    /** What a server would be started with now; nothing where vmacmctl.exe or a project is missing. */
    private async plan(): Promise<Plan | undefined> {
        const tool = await this.tool.find(true);
        if (tool === undefined) {
            this.channel.appendLine("vMac-M's vmacmctl.exe was not found, so Xcode's language server does not start. The vMac-M view says what to do.");
            return undefined;
        }
        const targets = this.targets();
        if (targets.length === 0)
            return undefined;
        const settings = vscode.workspace.getConfiguration('vmac-m');
        const log = settings.get<boolean>('languageServer.log', false) ? this.tool.logFile('vmac-lsp.log') : undefined;
        return { tool, args: lspArgs(targets, { window: settings.get<boolean>('startVmWithWindow', false), log }), roots: this.roots(), log };
    }

    /**
     * Starts the server with the projects as they are now, in place of the one that runs. @always
     * starts it also where no file it serves is open, and @anew also where nothing changed for
     * it: the command Restart Language Server asks for both. Else a server that runs with what it
     * would be started with stays: a change of the configuration, say, is none for it.
     */
    restart(always: boolean, anew: boolean): Promise<void> {
        this.again.cancel();
        if (always)
            this.endedByItself = false;
        this.queue = this.queue.then(async () => {
            const plan = this.enabled && this.workspace.projects.length > 0 && (always || this.wanted()) ? await this.plan() : undefined;
            if (!anew && plan !== undefined && this.client !== undefined && this.running === JSON.stringify(plan))
                return;
            await this.stopNow();
            if (plan !== undefined)
                this.startNow(plan);
        }).catch(e => this.channel.appendLine(messageOfError(e)));
        return this.queue;
    }

    stop(): Promise<void> {
        this.again.cancel();
        this.queue = this.queue.then(() => this.stopNow()).catch(e => this.channel.appendLine(messageOfError(e)));
        return this.queue;
    }

    private async stopNow(): Promise<void> {
        const client = this.client;
        const server = this.server;
        this.client = undefined;
        this.server = undefined;
        this.running = undefined;
        // A client can stop only once it runs: it then asks the server to end. A server that still starts is ended below.
        if (client !== undefined && client.state === State.Running) {
            try {
                await client.stop(2000);
            } catch (e) {
                this.channel.appendLine('Stopping the language server: ' + messageOfError(e));
            }
        }
        // The client ends a server it started itself; this one the extension started.
        if (server !== undefined)
            killTree(server);
        if (client !== undefined) {
            try {
                await client.dispose();
            } catch {
                // A client that never ran has nothing to let go of.
            }
        }
    }

    private startNow(plan: Plan): void {
        const selector: DocumentSelector = plan.roots.flatMap(root => {
            // As Visual Studio Code writes a file's path: the pattern is compared with it letter by letter.
            const pattern = globOf(vscode.Uri.file(root).fsPath) + '/**';
            return LANGUAGES.map(language => ({ scheme: 'file', language, pattern }));
        });
        const client = new LanguageClient('vmac-m', 'vMac-M Language Server', () => {
            this.channel.appendLine('> vmacmctl ' + quoteForDisplay(plan.args));
            if (plan.log !== undefined)
                this.channel.appendLine('Every message goes to ' + plan.log);
            this.lastWords = '';
            const server = spawnTool(plan.tool, plan.args, { cwd: path.dirname(plan.tool), stdio: 'pipe' });
            server.stderr?.on('data', (chunk: Buffer) => this.lastWords = (this.lastWords + chunk.toString('utf8')).slice(-4000));
            this.server = server;
            this.starts++;
            return Promise.resolve(server);
        }, {
            documentSelector: selector,
            outputChannel: this.channel,
            uriConverters: {
                code2Protocol: fileUri,
                protocol2Code: value => vscode.Uri.parse(value),
            },
            revealOutputChannelOn: RevealOutputChannelOn.Never,
            // A server that ended says why in the output; starting it again by itself would start the VM and copy the projects each time.
            errorHandler: {
                error: () => ({ action: ErrorAction.Continue, handled: true }),
                closed: () => {
                    this.ended(client);
                    return { action: CloseAction.DoNotRestart, handled: true };
                },
            },
            initializationFailedHandler: e => {
                this.channel.appendLine("Xcode's language server did not start: " + messageOfError(e));
                return false;
            },
        });
        this.client = client;
        this.running = JSON.stringify(plan);
        // The start may take minutes, where the VM starts first and the projects are copied: a change of the choices meanwhile need not wait for it.
        client.start().catch(e => {
            // A client that was replaced meanwhile was ended on purpose.
            if (this.client !== client)
                return;
            this.channel.appendLine("Xcode's language server did not start: " + messageOfError(e));
            this.ended(client);
        });
    }

    /** The server ended by itself: says so once, with what it said and how to start it again. */
    private ended(client: LanguageClient): void {
        if (this.client !== client)
            return;
        this.client = undefined;
        this.running = undefined;
        this.endedByItself = true;
        const server = this.server;
        this.server = undefined;
        if (server !== undefined)
            killTree(server);
        // Later: the client calls this from its own handling of the closed connection.
        setTimeout(() => void client.dispose().catch(() => undefined), 0);
        const words = this.lastWords.trim();
        if (classify(words) === 'developerToolsOff') {
            void vscode.window.showWarningMessage("Xcode's language server needs vMac-M's developer tools, which are off. Turn them on: Settings > " +
                'Developer tools in the Control Center, or run "vmacmsrvctl set --developer-tools on".', 'Show Guide').then(choice => {
                if (choice === 'Show Guide')
                    this.tool.showGuide();
            });
            return;
        }
        void vscode.window.showWarningMessage("Xcode's language server stopped. The vMac-M Language Server output says why.", 'Show Output', 'Restart')
            .then(choice => {
                if (choice === 'Show Output')
                    this.channel.show(true);
                else if (choice === 'Restart')
                    void this.restart(true, true);
            });
    }
}
