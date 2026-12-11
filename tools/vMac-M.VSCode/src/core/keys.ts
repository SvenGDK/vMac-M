// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

// When Ctrl+Shift+B, F5 and Ctrl+F5 act on the active project of the Mac: only where the
// workspace says nothing else of its own, in tasks.json or launch.json, and where no other
// extension's debugger answers for the file in the editor.

import { field, list } from './tool';

/** Whether a launch.json holds a configuration: each value is the "configurations" of one folder or of the workspace. */
export function hasLaunchConfigurations(configurations: readonly unknown[]): boolean {
    return configurations.some(c => list(c).length > 0);
}

/** Whether a tasks.json names a default build task: each value is the "tasks" of one folder or of the workspace. */
export function hasDefaultBuildTask(taskLists: readonly unknown[]): boolean {
    return taskLists.some(tasks => list(tasks).some(task => {
        const group = field(task, 'group');
        return typeof group === 'object' && group !== null && field(group, 'kind') === 'build' && Boolean(field(group, 'isDefault'));
    }));
}

/** An extension, as Visual Studio Code lists it. */
export interface ExtensionInfo {
    id: string;
    packageJSON: unknown;
}

/** The languages that debuggers of other extensions answer for. */
export function claimedLanguages(extensions: readonly ExtensionInfo[], own: string): Set<string> {
    const languages = new Set<string>();
    for (const e of extensions) {
        if (e.id.toLowerCase() === own.toLowerCase())
            continue;
        for (const debuggerOf of list(field(field(e.packageJSON, 'contributes'), 'debuggers'))) {
            for (const language of list(field(debuggerOf, 'languages'))) {
                if (typeof language === 'string')
                    languages.add(language);
            }
        }
    }
    return languages;
}

/**
 * Whether F5 and Ctrl+F5 start the active project: the workspace has projects of the Mac and no
 * launch configuration, and the file in the editor, if any, is none another debugger answers for.
 */
export function debugKeysApply(o: { hasProjects: boolean; launchConfigured: boolean; language: string | undefined; claimed: ReadonlySet<string> }): boolean {
    return o.hasProjects && !o.launchConfigured && (o.language === undefined || !o.claimed.has(o.language));
}
