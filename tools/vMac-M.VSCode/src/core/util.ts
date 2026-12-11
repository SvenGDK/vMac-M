// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

/** Runs something once a pause follows the last call for it: many changes in a row lead to one run. */
export class Debouncer {
    private timer: NodeJS.Timeout | undefined;

    constructor(private readonly milliseconds: number, private readonly run: () => void) { }

    trigger(): void {
        this.cancel();
        this.timer = setTimeout(() => {
            this.timer = undefined;
            this.run();
        }, this.milliseconds);
    }

    get pending(): boolean {
        return this.timer !== undefined;
    }

    cancel(): void {
        if (this.timer !== undefined) {
            clearTimeout(this.timer);
            this.timer = undefined;
        }
    }

    dispose(): void {
        this.cancel();
    }
}

/**
 * A folder of Windows as the start of a glob pattern of Visual Studio Code: with forward slashes,
 * and with the characters a pattern reads as its own ([ ] { } * ?) taken as text.
 */
export function globOf(folder: string): string {
    return folder.replace(/\\/g, '/').replace(/\/+$/, '').replace(/[[\]{}*?]/g, c => `[${c}]`);
}

/** A time for a file's name: "2026-12-10 14.30.05". */
export function fileStamp(now: Date): string {
    const two = (n: number): string => String(n).padStart(2, '0');
    return `${now.getFullYear()}-${two(now.getMonth() + 1)}-${two(now.getDate())} ${two(now.getHours())}.${two(now.getMinutes())}.${two(now.getSeconds())}`;
}

/** The message of whatever was thrown. */
export function messageOfError(e: unknown): string {
    return e instanceof Error ? e.message : String(e);
}
