// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

import * as path from 'path';
import * as vscode from 'vscode';
import { Target, archiveArgs, buildArgs, runArgs, testArgs } from './core/args';
import { MacProject, kindText } from './core/projects';
import { hostInvocation } from './core/tool';
import { Vmacmctl } from './vmacmctl';
import { MacWorkspace } from './workspace';

export const TASK_TYPE = 'vmac-m';

/** The problem matchers of package.json: Xcode's messages about a place in a file, and about a whole file. */
export const PROBLEM_MATCHERS = ['$vmac-m', '$vmac-m-file'];

export type TaskAction = 'build' | 'clean' | 'test' | 'run' | 'archive';

const ACTIONS: readonly TaskAction[] = ['build', 'clean', 'test', 'run', 'archive'];

const VERBS: Record<TaskAction, string> = { build: 'Build', clean: 'Clean', test: 'Test', run: 'Run', archive: 'Archive' };

/** Where an archive's files go: build\archive in the project's folder, which is also where vmacmctl puts them by itself. */
export function archiveFolder(project: MacProject): string {
    return path.join(project.folder, 'build', 'archive');
}

/** A task of tasks.json: what Xcode does, with which project, and choices that replace the active ones. */
export interface MacTaskDefinition extends vscode.TaskDefinition {
    action: TaskAction;
    project?: string;
    scheme?: string;
    configuration?: string;
    destination?: string;
    vm?: string;
    method?: string;
    args?: string[];
}

/**
 * Builds as tasks of Visual Studio Code: build, clean, test, run and archive for each project of
 * the Mac. Each runs vmacmctl in a terminal with --msbuild, so that Xcode's errors and warnings
 * reach the Problems list through the matcher $vmac-m. The build tasks are in the build group,
 * which Ctrl+Shift+B runs and Terminal > Configure Default Build Task chooses from.
 */
export class MacTasks implements vscode.TaskProvider {
    constructor(private readonly tool: Vmacmctl, private readonly workspace: MacWorkspace) { }

    async provideTasks(): Promise<vscode.Task[]> {
        const tool = await this.tool.find(true);
        if (tool === undefined)
            return [];
        const active = this.workspace.active;
        // The active project's tasks first: they are the ones a list is opened for.
        const projects = [...this.workspace.projects].sort((a, b) => Number(b === active) - Number(a === active));
        const tasks: vscode.Task[] = [];
        for (const project of projects) {
            for (const action of ACTIONS)
                tasks.push(this.make(tool, project, { type: TASK_TYPE, action, project: this.workspace.relativePath(project) }));
        }
        return tasks;
    }

    async resolveTask(task: vscode.Task): Promise<vscode.Task | undefined> {
        const definition = task.definition as MacTaskDefinition;
        if (!ACTIONS.includes(definition.action))
            return undefined;
        const tool = await this.tool.find(true);
        if (tool === undefined)
            return undefined;
        const folder = typeof task.scope === 'object' ? task.scope : undefined;
        const project = definition.project === undefined
            ? this.workspace.active
            : this.workspace.resolve(path.resolve(folder?.uri.fsPath ?? '', definition.project));
        return project ? this.make(tool, project, definition, task.scope) : undefined;
    }

    /** The task of an action for a project, as the active choices stand now. */
    async create(action: TaskAction, project: MacProject, given: Partial<MacTaskDefinition> = {}): Promise<vscode.Task> {
        const tool = await this.tool.require();
        return this.make(tool, project, { ...given, type: TASK_TYPE, action, project: this.workspace.relativePath(project) });
    }

    /** The build of exactly this target, for a debug session that starts what it made. */
    async createBuild(project: MacProject, target: Target): Promise<vscode.Task> {
        const tool = await this.tool.require();
        const definition: MacTaskDefinition = {
            type: TASK_TYPE, action: 'build', project: this.workspace.relativePath(project),
            scheme: target.scheme, configuration: target.configuration, destination: target.destination, vm: target.vm,
        };
        return this.task(tool, project, definition, buildArgs('build', target, this.workspace.buildSettings));
    }

    private make(tool: string, project: MacProject, definition: MacTaskDefinition, where?: vscode.Task['scope']): vscode.Task {
        const settings = this.workspace.buildSettings;
        const given = { scheme: definition.scheme, configuration: definition.configuration, destination: definition.destination, vm: definition.vm };
        const target = this.workspace.target(project, given);
        let args: string[];
        switch (definition.action) {
            case 'build':
            case 'clean':
                args = buildArgs(definition.action, target, settings);
                break;
            case 'test':
                args = testArgs(target, settings);
                break;
            case 'run':
                args = runArgs(target, settings, { msbuild: true, args: definition.args });
                break;
            default:
                // An archive is Release unless the task names another configuration: the active one is for builds.
                args = archiveArgs({ ...target, configuration: definition.configuration }, settings, { method: definition.method, out: archiveFolder(project) });
                break;
        }
        return this.task(tool, project, definition, args, where);
    }

    private task(tool: string, project: MacProject, definition: MacTaskDefinition, args: string[], where?: vscode.Task['scope']): vscode.Task {
        const host = hostInvocation(tool, args);
        const execution = new vscode.ProcessExecution(host.command, host.args, { cwd: project.folder });
        const task = new vscode.Task(definition, where ?? this.workspace.folderOf(project) ?? vscode.TaskScope.Workspace,
            `${VERBS[definition.action]} ${project.name}`, 'vMac-M', execution, PROBLEM_MATCHERS);
        task.detail = `${kindText(project.kind)} ${this.workspace.relativePath(project)}`;
        task.presentationOptions = { reveal: vscode.TaskRevealKind.Always, clear: true };
        if (definition.action === 'build')
            task.group = vscode.TaskGroup.Build;
        else if (definition.action === 'clean')
            task.group = vscode.TaskGroup.Clean;
        else if (definition.action === 'test')
            task.group = vscode.TaskGroup.Test;
        return task;
    }
}

/**
 * Runs a task and waits for its end. Gives the exit code of its program; nothing where the task
 * ended without one, as a stopped one does.
 */
export async function runTaskToEnd(task: vscode.Task, token?: vscode.CancellationToken): Promise<number | undefined> {
    const execution = await vscode.tasks.executeTask(task);
    return new Promise(resolve => {
        const subscriptions: vscode.Disposable[] = [];
        const done = (exitCode: number | undefined): void => {
            for (const s of subscriptions)
                s.dispose();
            resolve(exitCode);
        };
        subscriptions.push(
            vscode.tasks.onDidEndTaskProcess(e => {
                if (e.execution === execution)
                    done(e.exitCode);
            }),
            // The end of the task follows the end of its program, where it had one.
            vscode.tasks.onDidEndTask(e => {
                if (e.execution === execution)
                    setTimeout(() => done(undefined), 200);
            }),
        );
        if (token) {
            subscriptions.push(token.onCancellationRequested(() => execution.terminate()));
            if (token.isCancellationRequested)
                execution.terminate();
        }
    });
}
