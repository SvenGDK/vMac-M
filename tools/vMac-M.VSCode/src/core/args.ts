// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

// The command lines of vmacmctl that the extension runs. Each command gets only the options it
// knows: one it does not know ends it with "there is no option".

/** What a command works on: a project, and the choices it builds with. */
export interface Target {
    /** What vmacmctl takes as PROJECT: an .xcodeproj, an .xcworkspace or a Package.swift. */
    project: string;
    scheme?: string;
    configuration?: string;
    destination?: string;
    vm?: string;
    /** The Xcode in macOS, by its path or version. */
    xcode?: string;
    /** The folder whose copy macOS builds from, where it is not the project's own. */
    syncRoot?: string;
    syncExclude?: readonly string[];
}

/** What the settings add to builds. */
export interface BuildSettings {
    /** vmac-m.startVmWithWindow: a VM that is off starts with its window. */
    window?: boolean;
    /** vmac-m.build.verbose: every line the tools print. */
    verbose?: boolean;
}

function option(name: string, value: string | undefined): string[] {
    return value !== undefined && value.trim().length > 0 ? [name, value] : [];
}

function flag(name: string, on: boolean | undefined): string[] {
    return on ? [name] : [];
}

function sync(t: Target): string[] {
    return [...option('--sync-root', t.syncRoot), ...(t.syncExclude ?? []).flatMap(x => option('--sync-exclude', x))];
}

/** The options xcode-build, xcode-test, xcode-clean and xcode-run share. */
function buildOptions(t: Target, s: BuildSettings): string[] {
    return [
        ...option('--scheme', t.scheme),
        ...option('--configuration', t.configuration),
        ...option('--destination', t.destination),
        ...option('--vm', t.vm),
        ...option('--xcode', t.xcode),
        ...sync(t),
        ...flag('--window', s.window),
    ];
}

/** vmacmctl xcode-build or xcode-clean, with messages in MSBuild's form for the Problems list. */
export function buildArgs(action: 'build' | 'clean', t: Target, s: BuildSettings = {}): string[] {
    return ['xcode-' + action, t.project, ...buildOptions(t, s), '--msbuild', ...flag('-v', s.verbose)];
}

export interface TestOptions {
    /** The tests to run, by their identifiers; none: every test. */
    only?: readonly string[];
    /** The file that gets each test's result as JSON. */
    results?: string;
}

export function testArgs(t: Target, s: BuildSettings = {}, o: TestOptions = {}): string[] {
    return [
        'xcode-test', t.project, ...buildOptions(t, s),
        ...(o.only ?? []).flatMap(id => ['--only', id]),
        ...option('--results', o.results),
        '--msbuild', ...flag('-v', s.verbose),
    ];
}

export interface RunOptions {
    /** Starts what the last build made. */
    noBuild?: boolean;
    env?: Readonly<Record<string, string>>;
    /** The folder of Windows a Mac program runs in. */
    cwd?: string;
    /** Waits for a key at the end: for a terminal that closes with the program. */
    pause?: boolean;
    /** Messages in MSBuild's form, for a task with a problem matcher. */
    msbuild?: boolean;
    /** The program's arguments. */
    args?: readonly string[];
}

export function runArgs(t: Target, s: BuildSettings = {}, o: RunOptions = {}): string[] {
    const args = o.args ?? [];
    return [
        'xcode-run', t.project, ...buildOptions(t, s),
        ...flag('--msbuild', o.msbuild), ...flag('-v', s.verbose), ...flag('--no-build', o.noBuild),
        ...Object.entries(o.env ?? {}).flatMap(([name, value]) => ['--env', `${name}=${value}`]),
        ...option('--cd', o.cwd), ...flag('--pause', o.pause),
        ...(args.length > 0 ? ['--', ...args] : []),
    ];
}

export interface ArchiveOptions {
    /** How Xcode exports the archive; none: debugging. */
    method?: string;
    /** The folder of Windows the files go to; none: PROJECTFOLDER\build\archive. */
    out?: string;
    /** One line of JSON at the end, with the files. */
    json?: boolean;
}

/** vmacmctl xcode-archive. It takes Release where no configuration is given, and no destination. */
export function archiveArgs(t: Target, s: BuildSettings = {}, o: ArchiveOptions = {}): string[] {
    return [
        'xcode-archive', t.project,
        ...option('--scheme', t.scheme), ...option('--configuration', t.configuration), ...option('--vm', t.vm), ...option('--xcode', t.xcode),
        ...sync(t),
        ...option('--method', o.method), ...option('--out', o.out),
        '--msbuild', ...flag('-v', s.verbose), ...flag('-j', o.json),
    ];
}

export function schemesArgs(t: Target): string[] {
    return ['xcode-schemes', t.project, ...option('--vm', t.vm), ...sync(t), '-j'];
}

/** vmacmctl xcode-destinations. Without start, a VM that is off stays off and the command fails. */
export function destinationsArgs(o: { vm?: string; start?: boolean; window?: boolean } = {}): string[] {
    return ['xcode-destinations', ...flag('--no-start', !o.start), ...flag('--window', o.start && o.window), ...option('--vm', o.vm), '-j'];
}

/** vmacmctl xcode-sync, which also brings back what builds wrote into the project's folder. */
export function syncArgs(t: Target): string[] {
    return ['xcode-sync', t.project, '--back', ...option('--vm', t.vm), ...sync(t)];
}

export function openArgs(t: Target): string[] {
    return ['xcode-open', t.project, ...option('--vm', t.vm), ...option('--xcode', t.xcode)];
}

export function showArgs(vm?: string): string[] {
    return ['xcode-show', ...option('--vm', vm)];
}

/** vmacmctl xcode-tests: the tests of a project, read from its sources on Windows. */
export function listTestsArgs(project: string): string[] {
    return ['xcode-tests', project, '-j'];
}

export interface EditorOptions {
    window?: boolean;
    /** The file that gets every message. */
    log?: string;
}

/**
 * vmacmctl xcode-lsp: one language server for these projects, each with its own scheme and
 * destination. The VM, the Xcode and the copy's folder are the first project's.
 */
export function lspArgs(projects: readonly Target[], o: EditorOptions = {}): string[] {
    const first: Target | undefined = projects[0];
    return [
        'xcode-lsp',
        ...projects.flatMap(p => ['--project', `${p.project}|${p.scheme ?? ''}|${p.destination ?? ''}`]),
        ...option('--vm', first?.vm), ...option('--xcode', first?.xcode), ...(first ? sync(first) : []),
        ...flag('--window', o.window), ...option('--log', o.log),
    ];
}

/** vmacmctl xcode-dap: Xcode's debugger for a debug session. */
export function dapArgs(o: EditorOptions & { vm?: string; xcode?: string } = {}): string[] {
    return ['xcode-dap', ...option('--vm', o.vm), ...option('--xcode', o.xcode), ...flag('--window', o.window), ...option('--log', o.log)];
}

export type SimulatorAction = 'boot' | 'shutdown' | 'erase' | 'screenshot' | 'record' | 'open-url' | 'push';

export function simulatorListArgs(vm?: string): string[] {
    return ['xcode-simulator', 'list', ...option('--vm', vm), '-j'];
}

/** vmacmctl xcode-simulator ACTION DEVICE ...: DEVICE is a simulated device's identifier or name. */
export function simulatorArgs(action: SimulatorAction, device: string, rest: readonly string[] = [], vm?: string): string[] {
    return ['xcode-simulator', action, device, ...rest, ...option('--vm', vm)];
}

/** vmacmctl xcode-log: the log of this Mac, a simulated device or a connected device, until Ctrl+C. */
export function logArgs(o: { vm?: string; destination?: string } = {}): string[] {
    return ['xcode-log', ...option('--vm', o.vm), ...option('--destination', o.destination)];
}

export function newProjectArgs(o: { name: string; template: string; folder: string; organization?: string }): string[] {
    return ['xcode-new', o.name, '--template', o.template, '--folder', o.folder, ...option('--organization', o.organization), '-j'];
}

/** vmacmctl list: every VM, with what the Virtual Macs view shows of each. */
export function listVmsArgs(): string[] {
    return ['list', '-a', '-j', '-o', 'name,status,display,cpus,memory,disk,tools'];
}

export type VmView = 'window' | 'coherence' | 'headless';

/** The commands of vmacmctl for a VM. */
export const vmArgs = {
    start: (vm: string, view?: VmView): string[] => ['start', vm, ...option('--view', view)],
    shutDown: (vm: string): string[] => ['stop', vm],
    turnOff: (vm: string): string[] => ['stop', vm, '--kill'],
    restart: (vm: string): string[] => ['restart', vm],
    reset: (vm: string): string[] => ['reset', vm],
    pause: (vm: string): string[] => ['pause', vm],
    resume: (vm: string): string[] => ['resume', vm],
    showWindow: (vm: string): string[] => ['window', vm],
    coherence: (vm: string): string[] => ['coherence', vm],
    snapshot: (vm: string, name: string): string[] => ['snapshot', vm, '-n', name],
    snapshotList: (vm: string): string[] => ['snapshot-list', vm, '-j'],
    snapshotSwitch: (vm: string, id: string): string[] => ['snapshot-switch', vm, '-i', id],
    snapshotDelete: (vm: string, id: string): string[] => ['snapshot-delete', vm, '-i', id],
    installTools: (vm: string): string[] => ['installtools', vm],
    backup: (vm: string): string[] => ['backup', vm],
};

/** The arguments of vMac-M.exe for its own windows. */
export const appArgs = {
    controlCenter: (): string[] => [],
    settings: (vm: string): string[] => ['settings', vm],
    newVm: (): string[] => ['new'],
};

/**
 * Splits test identifiers into groups whose command lines stay within what Windows takes: 32,767
 * characters for a program, 8,191 for a batch file. Each group is one run of xcode-test.
 */
export function splitForCommandLine(ids: readonly string[], budget: number): string[][] {
    const groups: string[][] = [];
    let current: string[] = [];
    let used = 0;
    for (const id of ids) {
        // " --only " and the identifier in quotes
        const cost = id.length + 11;
        if (current.length > 0 && used + cost > budget) {
            groups.push(current);
            current = [];
            used = 0;
        }
        current.push(id);
        used += cost;
    }
    if (current.length > 0)
        groups.push(current);
    return groups;
}
