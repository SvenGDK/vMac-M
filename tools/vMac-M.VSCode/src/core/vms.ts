// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

// vMac-M's VMs and their snapshots, as "vmacmctl list" and "vmacmctl snapshot-list" print them.

import { list, text } from './tool';

export interface Vm {
    /** The name of its folder, which commands take. */
    name: string;
    /** running, paused, stopped or template. */
    status: string;
    /** What Windows shows of it. */
    display: string;
    cpus: string;
    /** "16384 MB" */
    memory: string;
    disk: string;
    tools: string;
}

export function parseVms(json: unknown): Vm[] {
    return list(json).map(v => {
        const name = text(v, 'name');
        return {
            name,
            status: text(v, 'status'),
            display: text(v, 'display') || name,
            cpus: text(v, 'cpus'),
            memory: text(v, 'memory'),
            disk: text(v, 'disk'),
            tools: text(v, 'tools'),
        };
    }).filter(v => v.name.length > 0).sort((a, b) => a.display.localeCompare(b.display, undefined, { sensitivity: 'base' }));
}

export function stateText(status: string): string {
    switch (status) {
        case 'running': return 'Running';
        case 'paused': return 'Paused';
        case 'stopped': return 'Off';
        case 'template': return 'Template';
        default: return status.length === 0 ? '' : status[0].toUpperCase() + status.slice(1);
    }
}

/** "16384 MB" as "16 GB"; an amount that is no whole number of GB stays in MB. */
export function memoryText(memory: string): string {
    const m = /^(\d+)\s*MB$/i.exec(memory.trim());
    if (!m)
        return memory;
    const mb = Number(m[1]);
    return mb >= 1024 && mb % 1024 === 0 ? `${mb / 1024} GB` : `${mb} MB`;
}

/** What the Virtual Macs view shows beside a VM's name: its state, processors and memory. */
export function describeVm(vm: Vm): string {
    const parts = [stateText(vm.status)];
    if (vm.cpus.length > 0)
        parts.push(`${vm.cpus} ${vm.cpus === '1' ? 'processor' : 'processors'}`);
    if (vm.memory.length > 0)
        parts.push(memoryText(vm.memory));
    return parts.filter(p => p.length > 0).join(', ');
}

/** What tells the menus which actions fit a VM. An action that runs on it leaves it with none. */
export function contextOf(vm: Vm, busy: boolean): string {
    if (busy)
        return 'vm.busy';
    switch (vm.status) {
        case 'running':
        case 'paused':
        case 'stopped':
        case 'template':
            return 'vm.' + vm.status;
        default:
            return 'vm.other';
    }
}

export interface Snapshot {
    id: string;
    name: string;
    created: string;
}

export function parseSnapshots(json: unknown): Snapshot[] {
    return list(json).map(s => ({ id: text(s, 'id'), name: text(s, 'name'), created: text(s, 'created') })).filter(s => s.id.length > 0);
}

export function snapshotLabel(s: Snapshot): string {
    const when = s.created.replace('T', ' ');
    return when.length > 0 ? `${s.name || s.id} (${when})` : s.name || s.id;
}

/** The name a new snapshot gets where the person gives none: "Snapshot 2026-12-10 14.30". */
export function defaultSnapshotName(now: Date): string {
    const two = (n: number): string => String(n).padStart(2, '0');
    return `Snapshot ${now.getFullYear()}-${two(now.getMonth() + 1)}-${two(now.getDate())} ${two(now.getHours())}.${two(now.getMinutes())}`;
}

/** The last line a command printed: what it says it did. */
export function lastLine(output: string): string {
    const lines = output.split(/\r?\n/).map(l => l.trim()).filter(l => l.length > 0);
    return lines.length > 0 ? lines[lines.length - 1] : '';
}
