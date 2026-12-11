// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

// vMac-M's command line tool, vmacmctl.exe: where it is, how to start it, and what its answers mean.
// The extension does all its work in macOS through it, so it works with whatever vMac-M is installed.

import * as cp from 'child_process';
import * as fs from 'fs';
import * as path from 'path';
import { StringDecoder } from 'string_decoder';

/** What a run of vmacmctl printed, and how it ended. */
export interface ToolResult {
    exitCode: number;
    stdout: string;
    stderr: string;
}

/**
 * Why a run did not work:
 * missing: there is no vmacmctl.exe; developerToolsOff: vMac-M's developer tools are off;
 * oldTool: this vMac-M does not know the command yet; vmOff: the VM is off and was not to start;
 * failed: anything else, which the message says.
 */
export type FailureKind = 'missing' | 'developerToolsOff' | 'oldTool' | 'vmOff' | 'failed';

export class ToolError extends Error {
    constructor(message: string, readonly kind: FailureKind, readonly exitCode?: number) {
        super(message);
        this.name = 'ToolError';
    }
}

/** A run the person stopped. */
export class Cancelled extends Error {
    constructor() {
        super('Stopped.');
        this.name = 'Cancelled';
    }
}

export const NOT_FOUND = "vMac-M's vmacmctl.exe was not found. Turn on vMac-M's developer tools: Settings > Developer tools in the " +
    'Control Center, or run "vmacmsrvctl set --developer-tools on".';

export const NOT_WINDOWS = 'vMac-M runs on Windows, and so does this extension.';

/** What vmacmctl said went wrong: its error output, else its output, without the prefix --msbuild gives it. */
export function messageOf(result: ToolResult): string {
    const text = (result.stderr.trim().length > 0 ? result.stderr : result.stdout).trim();
    return text.replace(/^vmacmctl : error : /, '');
}

/** What kind of failure a message of vmacmctl tells of. */
export function classify(message: string): FailureKind {
    if (/developer tools, which are off/i.test(message))
        return 'developerToolsOff';
    if (/there is no command /i.test(message))
        return 'oldTool';
    if (/ is not running\./i.test(message))
        return 'vmOff';
    return 'failed';
}

/** The failure of a run as an error, with a hint where an older vMac-M lacks the command. */
export function failure(result: ToolResult): ToolError {
    const message = messageOf(result) || `vmacmctl ended with exit code ${result.exitCode}.`;
    const kind = classify(message);
    if (kind === 'oldTool')
        return new ToolError('The vMac-M on this PC is older than this extension and lacks the command. Install the current vMac-M. ' +
            `(${firstLine(message)})`, kind, result.exitCode);
    return new ToolError(message, kind, result.exitCode);
}

function firstLine(text: string): string {
    return text.split(/\r?\n/)[0];
}

// ------------------------------------------------------------------ where vmacmctl is

export interface ToolLocation {
    path: string;
    /** Which of the three places had it. */
    source: 'setting' | 'registry' | 'path';
}

/**
 * The data of a value in what "reg.exe query KEY /v NAME" printed. Its lines are
 * "    NAME    REG_SZ    DATA"; the words reg.exe says around them depend on Windows' language.
 */
export function parseRegQuery(output: string, value: string, env: NodeJS.ProcessEnv = process.env): string | undefined {
    for (const line of output.split(/\r?\n/)) {
        const m = /^ {4}(.+?) {4}(REG_[A-Z_]+) {4}(.*)$/.exec(line);
        if (!m || m[1].toLowerCase() !== value.toLowerCase())
            continue;
        if (m[2] === 'REG_SZ')
            return m[3];
        if (m[2] === 'REG_EXPAND_SZ')
            return expandEnvironment(m[3], env);
        return undefined;
    }
    return undefined;
}

/** %NAME% in a text, as Windows expands it; a name the environment lacks stays. */
export function expandEnvironment(text: string, env: NodeJS.ProcessEnv): string {
    return text.replace(/%([^%]+)%/g, (all: string, name: string) => {
        const key = Object.keys(env).find(k => k.toLowerCase() === name.toLowerCase());
        return key !== undefined ? env[key] ?? all : all;
    });
}

function systemTool(name: string): string {
    return path.join(process.env.SystemRoot ?? 'C:\\Windows', 'System32', name);
}

function comspec(): string {
    return process.env.ComSpec ?? systemTool('cmd.exe');
}

/**
 * A value of the registry, read with Windows' own reg.exe. reg.exe writes in the code page of its
 * console, so the console is set to UTF-8 first: a folder's name may have letters beyond ASCII.
 * The console is one of its own, which windowsHide gives it.
 */
export function queryRegistry(key: string, value: string): Promise<string | undefined> {
    return new Promise(resolve => {
        const line = `chcp 65001>nul & "${systemTool('reg.exe')}" query "${key}" /v "${value}"`;
        cp.execFile(comspec(), ['/d', '/s', '/c', `"${line}"`], { windowsHide: true, windowsVerbatimArguments: true, encoding: 'utf8' },
            (error, stdout) => resolve(error ? undefined : parseRegQuery(stdout, value)));
    });
}

/** The folder vMac-M registered for its tools as its developer tools came on. */
export function registeredBin(): Promise<string | undefined> {
    return queryRegistry('HKCU\\Software\\vMac-M', 'Bin');
}

/** The first folder of a PATH that holds the file. */
export function findOnPath(file: string, envPath: string | undefined, exists: (f: string) => boolean = fs.existsSync): string | undefined {
    for (const raw of (envPath ?? '').split(';')) {
        const dir = raw.trim().replace(/^"(.*)"$/, '$1');
        if (dir.length === 0)
            continue;
        const candidate = path.join(dir, file);
        if (exists(candidate))
            return candidate;
    }
    return undefined;
}

export interface LocateOptions {
    /** The setting vmac-m.vmacmctlPath. */
    setting?: string;
    /** Reads the registry value Bin of HKCU\Software\vMac-M. */
    registryBin: () => Promise<string | undefined>;
    envPath?: string;
    exists?: (file: string) => boolean;
}

/** vmacmctl.exe: the one the setting names, else the one vMac-M registered, else the one on the PATH. */
export async function locateVmacmctl(options: LocateOptions): Promise<ToolLocation | undefined> {
    const exists = options.exists ?? fs.existsSync;
    const setting = options.setting?.trim();
    if (setting && exists(setting))
        return { path: setting, source: 'setting' };
    const bin = (await options.registryBin())?.trim();
    if (bin && exists(path.join(bin, 'vmacmctl.exe')))
        return { path: path.join(bin, 'vmacmctl.exe'), source: 'registry' };
    const onPath = findOnPath('vmacmctl.exe', options.envPath, exists);
    return onPath ? { path: onPath, source: 'path' } : undefined;
}

/** vMac-M's app (the Control Center), beside vmacmctl.exe. */
export function appBeside(tool: string): string {
    return path.join(path.dirname(tool), 'vMac-M.exe');
}

// ------------------------------------------------------------------ starting it

/** Whether the tool is a batch file, which only cmd.exe runs: a wrapper around vmacmctl, as the tests use one. */
export function isScript(tool: string): boolean {
    return /\.(cmd|bat)$/i.test(tool);
}

/**
 * An argument on a command line that cmd.exe reads before the program does. Always in quotes, so
 * that cmd.exe takes | & < > ( ) ^ in it as text; a quote in it is doubled, which keeps cmd.exe
 * inside the quotes and which the program reads as one quote.
 */
export function quoteForCmd(arg: string): string {
    return '"' + arg.replace(/(\\*)"/g, '$1$1""').replace(/(\\+)$/, '$1$1') + '"';
}

/** A command line to show: arguments with spaces or quotes in quotes, as Windows' programs read them. */
export function quoteForDisplay(args: readonly string[]): string {
    return args.map(a => a.length > 0 && !/[\s"]/.test(a) ? a : '"' + a.replace(/(\\*)"/g, '$1$1\\"').replace(/(\\+)$/, '$1$1') + '"').join(' ');
}

/** The program and arguments that start the tool where this extension starts it itself. */
export interface Invocation {
    command: string;
    args: string[];
    /** The arguments are a finished command line, which Node must not quote again. */
    verbatim: boolean;
}

export function invocation(tool: string, args: readonly string[]): Invocation {
    if (!isScript(tool))
        return { command: tool, args: [...args], verbatim: false };
    return { command: comspec(), args: ['/d', '/s', '/c', '"' + [tool, ...args].map(quoteForCmd).join(' ') + '"'], verbatim: true };
}

/**
 * The program and arguments that start the tool where Visual Studio Code starts it: a task, the
 * debug adapter. It quotes the arguments itself, so a batch file goes through "call", which keeps
 * cmd.exe from taking the quotes of a path with spaces off.
 */
export function hostInvocation(tool: string, args: readonly string[]): { command: string; args: string[] } {
    if (!isScript(tool))
        return { command: tool, args: [...args] };
    return { command: comspec(), args: ['/d', '/c', 'call', tool, ...args] };
}

/** The program and arguments of a terminal that runs the tool; Windows' terminals take a whole command line too. */
export function terminalInvocation(tool: string, args: readonly string[]): { shellPath: string; shellArgs: string[] | string } {
    const i = invocation(tool, args);
    return { shellPath: i.command, shellArgs: i.verbatim ? i.args.join(' ') : i.args };
}

export function spawnTool(tool: string, args: readonly string[], options: cp.SpawnOptions = {}): cp.ChildProcess {
    const i = invocation(tool, args);
    return cp.spawn(i.command, i.args, { ...options, windowsHide: true, windowsVerbatimArguments: i.verbatim });
}

/** Ends a process and every process it started: the tool, and what a batch file around it runs. */
export function killTree(child: cp.ChildProcess): void {
    if (child.pid === undefined || child.exitCode !== null)
        return;
    try {
        cp.spawn(systemTool('taskkill.exe'), ['/pid', String(child.pid), '/T', '/F'], { windowsHide: true, stdio: 'ignore' })
            .on('error', () => child.kill());
    } catch {
        child.kill();
    }
}

/** Gives each line of a stream as it is complete. */
export class LineSplitter {
    private pending = '';
    private readonly decoder = new StringDecoder('utf8');

    constructor(private readonly onLine: (line: string) => void) { }

    add(chunk: Buffer): void {
        this.pending += this.decoder.write(chunk);
        let at: number;
        while ((at = this.pending.indexOf('\n')) >= 0) {
            this.onLine(this.pending.slice(0, at).replace(/\r$/, ''));
            this.pending = this.pending.slice(at + 1);
        }
    }

    end(): void {
        this.pending += this.decoder.end();
        if (this.pending.length > 0)
            this.onLine(this.pending.replace(/\r$/, ''));
        this.pending = '';
    }
}

export interface RunOptions {
    /** Each line the tool prints, on its output or its error output, as it comes. */
    onLine?: (line: string) => void;
    /** Ends the tool where it aborts; the run then fails with Cancelled. */
    signal?: AbortSignal;
    cwd?: string;
    env?: NodeJS.ProcessEnv;
}

/** Runs the tool to its end. Fails only where it did not start, or was stopped. */
export function runTool(tool: string, args: readonly string[], options: RunOptions = {}): Promise<ToolResult> {
    return new Promise((resolve, reject) => {
        if (options.signal?.aborted) {
            reject(new Cancelled());
            return;
        }
        let child: cp.ChildProcess;
        try {
            child = spawnTool(tool, args, { cwd: options.cwd ?? path.dirname(tool), env: options.env, stdio: ['ignore', 'pipe', 'pipe'] });
        } catch (e) {
            reject(new ToolError(`${tool} did not start: ${(e as Error).message}`, 'missing'));
            return;
        }
        let stdout = '';
        let stderr = '';
        const out = new LineSplitter(line => {
            stdout += line + '\n';
            options.onLine?.(line);
        });
        const err = new LineSplitter(line => {
            stderr += line + '\n';
            options.onLine?.(line);
        });
        child.stdout?.on('data', (chunk: Buffer) => out.add(chunk));
        child.stderr?.on('data', (chunk: Buffer) => err.add(chunk));
        const abort = (): void => killTree(child);
        options.signal?.addEventListener('abort', abort, { once: true });
        child.on('error', e => {
            options.signal?.removeEventListener('abort', abort);
            reject(new ToolError(`${tool} did not start: ${e.message}`, 'missing'));
        });
        child.on('close', code => {
            options.signal?.removeEventListener('abort', abort);
            out.end();
            err.end();
            if (options.signal?.aborted)
                reject(new Cancelled());
            else
                resolve({ exitCode: code ?? -1, stdout, stderr });
        });
    });
}

/** Runs the tool and fails with what it said where its exit code is not 0. */
export async function runChecked(tool: string, args: readonly string[], options: RunOptions = {}): Promise<ToolResult> {
    const result = await runTool(tool, args, options);
    if (result.exitCode !== 0)
        throw failure(result);
    return result;
}

/** The JSON in a tool's output: from its first bracket or brace on, as -j prints it. */
export function parseJsonOutput(stdout: string): unknown {
    const start = stdout.search(/[[{]/);
    if (start < 0)
        throw new ToolError('vmacmctl printed no JSON.', 'failed');
    try {
        return JSON.parse(stdout.slice(start));
    } catch (e) {
        throw new ToolError(`vmacmctl's JSON does not read: ${(e as Error).message}`, 'failed');
    }
}

/** Runs the tool with -j among its arguments and reads its JSON. */
export async function runJson(tool: string, args: readonly string[], options: RunOptions = {}): Promise<unknown> {
    return parseJsonOutput((await runChecked(tool, args, options)).stdout);
}

/**
 * A value of an object of the tool's JSON, whatever the case of its name: the tool writes "id" in
 * one list and "Id" in another, as its own classes name them.
 */
export function field(object: unknown, name: string): unknown {
    if (typeof object !== 'object' || object === null)
        return undefined;
    const record = object as Record<string, unknown>;
    if (name in record)
        return record[name];
    const key = Object.keys(record).find(k => k.toLowerCase() === name.toLowerCase());
    return key === undefined ? undefined : record[key];
}

/** A value of the tool's JSON as text; numbers and booleans as they print, nothing as "". */
export function text(object: unknown, name: string): string {
    const v = field(object, name);
    return v === undefined || v === null ? '' : String(v);
}

export function list(value: unknown): unknown[] {
    return Array.isArray(value) ? value : [];
}
