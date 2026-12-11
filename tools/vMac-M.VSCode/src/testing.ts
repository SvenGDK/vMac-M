// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

import * as crypto from 'crypto';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import * as vscode from 'vscode';
import { listTestsArgs, splitForCommandLine, testArgs } from './core/args';
import { MacProject, isWithin, kindText, rootOf, samePath } from './core/projects';
import {
    FailureMessage, RunEnd, TestNode, TestResult, Verdict, buildTestTree, parseResults, parseTestList, resultsByKey, tail, testKey, verdictOf,
} from './core/tests';
import { Cancelled, ToolError, classify, failure, isScript, quoteForDisplay } from './core/tool';
import { Debouncer, messageOfError } from './core/util';
import { Vmacmctl } from './vmacmctl';
import { MacWorkspace } from './workspace';

/** What the extension knows of an item of the Test Explorer. */
interface ItemData {
    kind: 'project' | 'target' | 'suite' | 'test';
    /** The project's path, which finds the project as the workspace has it now. */
    project: string;
    /** A test's identifier, which --only takes. */
    id?: string;
    file?: string;
}

/** What a test got of the last run. The extension's own tests read it. */
export interface RecordedResult {
    id: string;
    outcome: Verdict['outcome'];
    durationMs?: number;
    messages: FailureMessage[];
}

/**
 * The Test Explorer for projects of the Mac. The tests come from "vmacmctl xcode-tests", which
 * reads them from the sources on Windows: no VM, no build. They hang on their target and suite;
 * with more than one project in the workspace, each project's targets hang on the project. A run
 * is "vmacmctl xcode-test --only ID... --results FILE --msbuild" for each project; what it prints
 * goes into the run, and each test gets the result with its identifier.
 */
export class MacTests implements vscode.Disposable {
    readonly controller = vscode.tests.createTestController('vmac-m', 'vMac-M');
    /** The results of the last run, in the order they came. */
    lastRun: RecordedResult[] = [];
    private readonly data = new WeakMap<vscode.TestItem, ItemData>();
    private readonly profile: vscode.TestRunProfile;
    private readonly later = new Debouncer(800, () => void this.refresh());
    private readonly subscriptions: vscode.Disposable[] = [];
    private layout: 'flat' | 'projects' | undefined;
    /** What the output already says of lists that failed. */
    private readonly said = new Set<string>();
    private refreshing: Promise<void> | undefined;

    constructor(private readonly tool: Vmacmctl, private readonly workspace: MacWorkspace) {
        this.profile = this.controller.createRunProfile('Run in macOS', vscode.TestRunProfileKind.Run, (request, token) => this.run(request, token), true);
        this.controller.refreshHandler = token => this.refresh(token);
        this.subscriptions.push(
            this.controller, this.later,
            workspace.onDidChange(change => {
                if (change === 'projects')
                    void this.refresh();
            }),
            tool.onDidChange(() => void this.refresh()),
            // A saved source file may have new tests, or tests on other lines.
            vscode.workspace.onDidSaveTextDocument(document => {
                const file = document.uri.fsPath;
                if (document.uri.scheme === 'file' && /\.(swift|mm?|h|pbxproj)$/i.test(file) && workspace.projects.some(p => isWithin(file, rootOf(p))))
                    this.later.trigger();
            }),
        );
    }

    dispose(): void {
        for (const s of this.subscriptions)
            s.dispose();
    }

    // ------------------------------------------------------------------ the list

    /** Lists the tests of every project again. Calls that come while it lists wait for the same answer. */
    refresh(token?: vscode.CancellationToken): Promise<void> {
        this.later.cancel();
        this.refreshing ??= this.discoverAll(token).finally(() => this.refreshing = undefined);
        return this.refreshing;
    }

    private async discoverAll(token?: vscode.CancellationToken): Promise<void> {
        const projects = this.workspace.projects;
        const layout = projects.length > 1 ? 'projects' : 'flat';
        if (layout !== this.layout || projects.length === 0) {
            this.controller.items.replace([]);
            this.layout = layout;
        }
        if (layout === 'projects') {
            const ids = new Set(projects.map(projectItemId));
            const gone: string[] = [];
            this.controller.items.forEach(item => {
                if (!ids.has(item.id))
                    gone.push(item.id);
            });
            for (const id of gone)
                this.controller.items.delete(id);
        }
        await Promise.all(projects.map(p => this.discover(p, token)));
    }

    private async discover(project: MacProject, token?: vscode.CancellationToken): Promise<void> {
        let nodes: TestNode[];
        try {
            nodes = buildTestTree(parseTestList(await this.tool.json(listTestsArgs(project.path), { quiet: true, token })));
        } catch (e) {
            if (e instanceof Cancelled || (e instanceof ToolError && e.kind === 'missing'))
                return;
            const why = e instanceof ToolError && e.kind === 'oldTool'
                ? 'The vMac-M on this PC cannot list tests yet (vmacmctl xcode-tests). The Test Explorer shows them after an update of vMac-M; ' +
                    'the command vMac-M: Test runs them all meanwhile.'
                : `Listing the tests of ${project.name}: ${messageOfError(e)}`;
            // Said once: the list is asked for after every save.
            if (!this.said.has(why)) {
                this.said.add(why);
                this.tool.output.appendLine(why);
            }
            return;
        }
        this.said.clear();
        if (this.layout === 'projects' && nodes.length === 0) {
            // A project without tests, such as a command line tool without a test target, stays out of the list.
            this.controller.items.delete(projectItemId(project));
            return;
        }
        this.sync(this.collectionOf(project), nodes, project);
    }

    /** Where a project's targets hang: on the Test Explorer itself, or on the project's item where the workspace has several. */
    private collectionOf(project: MacProject): vscode.TestItemCollection {
        if (this.layout !== 'projects')
            return this.controller.items;
        const id = projectItemId(project);
        let item = this.controller.items.get(id);
        if (!item) {
            item = this.controller.createTestItem(id, project.name, vscode.Uri.file(project.path));
            item.description = kindText(project.kind);
            this.controller.items.add(item);
        }
        this.data.set(item, { kind: 'project', project: project.path });
        return item.children;
    }

    /** Makes a collection hold exactly these nodes. An item that stays keeps its place and its last result. */
    private sync(collection: vscode.TestItemCollection, nodes: readonly TestNode[], project: MacProject): void {
        const wanted = new Set(nodes.map(n => n.key));
        const gone: string[] = [];
        collection.forEach(item => {
            if (!wanted.has(item.id))
                gone.push(item.id);
        });
        for (const id of gone)
            collection.delete(id);
        for (const node of nodes) {
            const uri = node.file !== undefined ? vscode.Uri.file(node.file) : undefined;
            let item = collection.get(node.key);
            // An item's file is fixed: a test that moved to another file is a new item.
            if (!item || item.uri?.toString() !== uri?.toString()) {
                item = this.controller.createTestItem(node.key, node.label, uri);
                collection.add(item);
            }
            item.label = node.label;
            item.range = node.line !== undefined ? new vscode.Range(node.line - 1, 0, node.line - 1, 0) : undefined;
            this.data.set(item, { kind: node.kind, project: project.path, id: node.id, file: node.file });
            this.sync(item.children, node.children, project);
        }
    }

    /** The item of a test that a run reported and the list did not have: under its target and suite. */
    private itemFor(project: MacProject, result: TestResult): vscode.TestItem {
        const child = (collection: vscode.TestItemCollection, key: string, label: string, data: ItemData): vscode.TestItem => {
            let item = collection.get(key);
            if (!item) {
                item = this.controller.createTestItem(key, label);
                collection.add(item);
                this.data.set(item, data);
            }
            return item;
        };
        let parent = child(this.collectionOf(project), 'target:' + result.target, result.target || 'Tests', { kind: 'target', project: project.path });
        if (result.suite.length > 0)
            parent = child(parent.children, 'suite:' + result.suite, result.suite, { kind: 'suite', project: project.path });
        return child(parent.children, 'test:' + result.id, result.name || result.id, { kind: 'test', project: project.path, id: result.id });
    }

    /** The tests of a project that the Test Explorer lists. */
    private testsOf(project: MacProject): vscode.TestItem[] {
        const tests: vscode.TestItem[] = [];
        const visit = (item: vscode.TestItem): void => {
            const data = this.data.get(item);
            if (data?.kind === 'test' && samePath(data.project, project.path))
                tests.push(item);
            item.children.forEach(visit);
        };
        this.controller.items.forEach(visit);
        return tests;
    }

    // ------------------------------------------------------------------ runs

    /** Runs every test of a project, as the command Test does: also where the list has none of them yet. */
    async runAll(project: MacProject): Promise<void> {
        const tests = this.testsOf(project);
        const source = new vscode.CancellationTokenSource();
        try {
            await this.run(new vscode.TestRunRequest(tests.length > 0 ? tests : undefined, undefined, this.profile), source.token, project);
        } finally {
            source.dispose();
        }
    }

    /** Runs the tests a request names; @whole is a project whose tests all run, listed or not. */
    async run(request: vscode.TestRunRequest, token: vscode.CancellationToken, whole?: MacProject): Promise<void> {
        const excluded = new Set(request.exclude ?? []);
        const chosen = new Map<string, vscode.TestItem[]>();
        const visit = (item: vscode.TestItem): void => {
            if (excluded.has(item))
                return;
            const data = this.data.get(item);
            if (data?.kind === 'test' && (whole === undefined || samePath(data.project, whole.path))) {
                const key = data.project.toLowerCase();
                chosen.set(key, [...(chosen.get(key) ?? []), item]);
            }
            item.children.forEach(visit);
        };
        if (request.include)
            request.include.forEach(visit);
        else
            this.controller.items.forEach(visit);
        if (whole !== undefined && !chosen.has(whole.path.toLowerCase()))
            chosen.set(whole.path.toLowerCase(), []);

        const run = this.controller.createTestRun(request);
        // The Test Explorer's stop button, and the one who asked for the run
        const cancel = new vscode.CancellationTokenSource();
        const subscriptions = [token.onCancellationRequested(() => cancel.cancel()), run.token.onCancellationRequested(() => cancel.cancel())];
        this.lastRun = [];
        try {
            for (const tests of chosen.values()) {
                for (const t of tests)
                    run.enqueued(t);
            }
            for (const [key, tests] of chosen) {
                if (cancel.token.isCancellationRequested)
                    break;
                const project = this.workspace.projects.find(p => p.path.toLowerCase() === key);
                if (!project)
                    continue;
                const all = (whole !== undefined && samePath(whole.path, project.path)) || tests.length === this.testsOf(project).length;
                await this.runProject(run, project, tests, all, cancel.token);
            }
        } catch (e) {
            run.appendOutput(messageOfError(e).replace(/\r?\n/g, '\r\n') + '\r\n');
            this.tool.report(e, 'Testing');
        } finally {
            for (const s of subscriptions)
                s.dispose();
            cancel.dispose();
            run.end();
        }
    }

    private async runProject(run: vscode.TestRun, project: MacProject, tests: readonly vscode.TestItem[], all: boolean,
        token: vscode.CancellationToken): Promise<void> {
        const tool = await this.tool.require();
        const target = this.workspace.target(project);
        const idOf = (item: vscode.TestItem): string => this.data.get(item)?.id ?? '';
        // Windows takes 32,767 characters on a program's command line, and 8,191 on a batch file's.
        const groups: (readonly string[])[] = all ? [[]] : splitForCommandLine(tests.map(idOf), isScript(tool) ? 6000 : 30000);
        for (const group of groups) {
            const ids = new Set(group);
            const members = all ? tests : tests.filter(t => ids.has(idOf(t)));
            for (const t of members)
                run.started(t);
            const file = path.join(os.tmpdir(), `vmac-results-${crypto.randomUUID()}.json`);
            const args = testArgs(target, this.workspace.buildSettings, { only: group, results: file });
            run.appendOutput(`> vmacmctl ${quoteForDisplay(args)}\r\n`);
            let output = '';
            let end: RunEnd;
            try {
                const result = await this.tool.run(args, {
                    token,
                    quiet: true,
                    onLine: line => {
                        output += line + '\n';
                        run.appendOutput(line + '\r\n');
                    },
                });
                end = { exitCode: result.exitCode, cancelled: false, tail: tail(output, 40) };
            } catch (e) {
                if (!(e instanceof Cancelled))
                    throw e;
                end = { exitCode: -1, cancelled: true, tail: '' };
                run.appendOutput('The run was stopped.\r\n');
            }
            const results = readResults(file);
            const byKey = resultsByKey(results);
            const reported = new Set<string>();
            for (const t of members) {
                const key = testKey(idOf(t));
                reported.add(key);
                this.record(run, t, verdictOf(byKey.get(key), end, this.data.get(t)?.file));
            }
            // A run of everything may report tests the sources did not show, such as generated ones.
            if (all) {
                for (const r of results) {
                    if (!reported.has(testKey(r.id)))
                        this.record(run, this.itemFor(project, r), verdictOf(r, end));
                }
            }
            if (end.cancelled)
                return;
            // A run that ended before any test says why in its output; vMac-M's own reasons get their message.
            if (end.exitCode !== 0 && results.length === 0) {
                const kind = classify(output);
                if (kind === 'developerToolsOff' || kind === 'oldTool')
                    throw failure({ exitCode: end.exitCode, stdout: '', stderr: tail(output, 3) });
            }
        }
    }

    /** Gives a test its verdict in the run. A run that was stopped says nothing of the tests it did not reach. */
    private record(run: vscode.TestRun, item: vscode.TestItem, verdict: Verdict | undefined): void {
        if (!verdict)
            return;
        const messages = verdict.messages.map(m => {
            const message = new vscode.TestMessage(m.text);
            if (m.file !== undefined && m.line !== undefined)
                message.location = new vscode.Location(vscode.Uri.file(m.file), new vscode.Position(Math.max(0, m.line - 1), Math.max(0, (m.column ?? 1) - 1)));
            return message;
        });
        switch (verdict.outcome) {
            case 'passed':
                run.passed(item, verdict.durationMs);
                break;
            case 'failed':
                run.failed(item, messages, verdict.durationMs);
                break;
            case 'skipped':
                run.skipped(item);
                break;
            default:
                run.errored(item, messages, verdict.durationMs);
                break;
        }
        this.lastRun.push({ id: this.data.get(item)?.id ?? item.id, outcome: verdict.outcome, durationMs: verdict.durationMs, messages: verdict.messages });
    }
}

function projectItemId(project: MacProject): string {
    return 'project:' + project.path.toLowerCase();
}

/** Reads the results a run wrote, and removes the file. A run that ended early wrote none. */
function readResults(file: string): TestResult[] {
    try {
        // Without the mark some programs put at the start of a UTF-8 file
        return parseResults(JSON.parse(fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, '')));
    } catch {
        return [];
    } finally {
        try {
            fs.rmSync(file, { force: true });
        } catch {
            // A file that stays in the temporary folder harms nothing.
        }
    }
}
