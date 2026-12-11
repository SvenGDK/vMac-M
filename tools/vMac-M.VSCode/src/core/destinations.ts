// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

// Where a project builds and runs: this Mac, a device connected to it, any device of a platform
// (build only), or a simulated device. The list is the one of Visual Studio's Mac destination box.

import { field, list, text } from './tool';

/** A destination as "vmacmctl xcode-destinations -j" lists it. */
export interface Destination {
    /** mac, simulator:ID or device:ID. */
    destination: string;
    id: string;
    name: string;
    platform: string;
    os: string;
    state: string;
    simulator: boolean;
}

export type DestinationGroup = 'mac' | 'device' | 'buildOnly' | 'simulator';

/** A destination to choose. */
export interface DestinationEntry {
    /** What --destination takes. */
    value: string;
    /** The whole text: "iPhone 17 (iOS 27.2 Simulator)". */
    label: string;
    /** The name alone, for where room is short. */
    name: string;
    /** The system: "iOS 27.2". */
    system: string;
    group: DestinationGroup;
    id?: string;
    state?: string;
}

export const GROUP_TITLES: Record<DestinationGroup, string> = {
    mac: 'This Mac',
    device: 'Connected devices',
    buildOnly: 'Build only',
    simulator: 'Simulated devices',
};

const MY_MAC: DestinationEntry = { value: 'mac', label: 'My Mac', name: 'My Mac', system: 'macOS', group: 'mac' };

const BUILD_ONLY: readonly DestinationEntry[] = [
    { value: 'generic:iOS', label: 'Any iOS Device (build only)', name: 'Any iOS Device', system: 'iOS', group: 'buildOnly' },
    { value: 'generic:iOS Simulator', label: 'Any iOS Simulator Device (build only)', name: 'Any iOS Simulator Device', system: 'iOS', group: 'buildOnly' },
];

export function parseDestinations(json: unknown): Destination[] {
    return list(json).map(d => ({
        destination: text(d, 'destination'),
        id: text(d, 'id'),
        name: text(d, 'name'),
        platform: text(d, 'platform'),
        os: text(d, 'os'),
        state: text(d, 'state'),
        simulator: String(field(d, 'simulator')).toLowerCase() === 'true',
    }));
}

/** Compares versions such as 27.2 and 27.10 by their numbers. */
export function compareVersions(a: string, b: string): number {
    const x = a.split('.').map(n => parseInt(n, 10) || 0);
    const y = b.split('.').map(n => parseInt(n, 10) || 0);
    for (let i = 0; i < Math.max(x.length, y.length); i++) {
        const d = (x[i] ?? 0) - (y[i] ?? 0);
        if (d !== 0)
            return d;
    }
    return 0;
}

/** The destinations that need no Mac to know: this Mac, and the build-only ones. */
export function offlineEntries(): DestinationEntry[] {
    return [MY_MAC, ...BUILD_ONLY];
}

/**
 * The destinations to choose from, in their order: My Mac, the connected devices, the build-only
 * entries, the simulated devices by platform and name, the newest system first. A simulated
 * device goes by its name where no other has it, else by its identifier.
 */
export function destinationEntries(all: readonly Destination[]): DestinationEntry[] {
    const mac = all.find(d => d.destination === 'mac');
    const entries: DestinationEntry[] = [mac && mac.os ? { ...MY_MAC, system: 'macOS ' + mac.os } : MY_MAC];
    for (const d of all.filter(d => !d.simulator && d.destination !== 'mac')) {
        const note = d.state === 'connected' || d.state === '' ? '' : ', ' + d.state;
        entries.push({
            value: 'device:' + d.id,
            label: `${d.name} (${d.platform} ${d.os}${note})`,
            name: d.name,
            system: `${d.platform} ${d.os}`.trim(),
            group: 'device',
            id: d.id,
            state: d.state,
        });
    }
    entries.push(...BUILD_ONLY);
    const simulators = all.filter(d => d.simulator)
        .sort((a, b) => a.platform.localeCompare(b.platform) || a.name.localeCompare(b.name) || compareVersions(b.os, a.os));
    for (const d of simulators) {
        const unique = simulators.filter(o => o.name === d.name).length === 1;
        entries.push({
            value: 'simulator:' + (unique ? d.name : d.id),
            label: `${d.name} (${d.platform} ${d.os} Simulator)`,
            name: d.name,
            system: `${d.platform} ${d.os}`.trim(),
            group: 'simulator',
            id: d.id,
            state: d.state,
        });
    }
    return entries;
}

export type DestinationKind = 'mac' | 'simulator' | 'device' | 'generic';

/** What kind of destination a value names; an empty one is this Mac. */
export function kindOf(value: string | undefined): DestinationKind {
    const v = (value ?? '').trim().toLowerCase();
    if (v.startsWith('simulator:') || v.startsWith('sim:'))
        return 'simulator';
    if (v.startsWith('device:'))
        return 'device';
    if (v.startsWith('generic:') || v.startsWith('any:') || v === 'generic' || v === 'any')
        return 'generic';
    return 'mac';
}

/** What follows the colon of a value: a simulated device's name or identifier, a device's identifier, a platform. */
export function targetOf(value: string): string {
    const colon = value.indexOf(':');
    return colon < 0 ? '' : value.slice(colon + 1).trim();
}

/** The entry a value names: by the value itself, or a simulated device by its name or identifier. */
export function findEntry(value: string | undefined, entries: readonly DestinationEntry[]): DestinationEntry | undefined {
    const v = (value ?? '').trim() || 'mac';
    const exact = entries.find(e => e.value.toLowerCase() === v.toLowerCase());
    if (exact)
        return exact;
    const kind = kindOf(v);
    if (kind !== 'simulator' && kind !== 'device')
        return undefined;
    const target = targetOf(v).toLowerCase();
    const group: DestinationGroup = kind === 'simulator' ? 'simulator' : 'device';
    return entries.find(e => e.group === group && e.id?.toLowerCase() === target) ??
        entries.find(e => e.group === group && e.name.toLowerCase() === target);
}

/** The text of a destination in a list; one the list lacks, such as a device that is not connected now, by its value. */
export function labelOf(value: string | undefined, entries: readonly DestinationEntry[]): string {
    const entry = findEntry(value, entries);
    if (entry)
        return entry.label;
    const v = (value ?? '').trim();
    switch (kindOf(v)) {
        case 'simulator': return targetOf(v) + ' (Simulator)';
        case 'device': return targetOf(v) + ' (device)';
        case 'generic': return `Any ${targetOf(v) || 'iOS'} Device (build only)`;
        default: return MY_MAC.label;
    }
}

/** The name of a destination for the status bar. */
export function shortLabelOf(value: string | undefined, entries: readonly DestinationEntry[]): string {
    const entry = findEntry(value, entries);
    if (entry)
        return entry.name;
    const v = (value ?? '').trim();
    switch (kindOf(v)) {
        case 'simulator':
        case 'device': return targetOf(v);
        case 'generic': return `Any ${targetOf(v) || 'iOS'} Device`;
        default: return MY_MAC.name;
    }
}

/** The list with the chosen destination in it, also where macOS does not list it now. */
export function withCurrent(entries: readonly DestinationEntry[], current: string | undefined): DestinationEntry[] {
    const all = [...entries];
    const v = (current ?? '').trim();
    if (v.length === 0 || findEntry(v, all))
        return all;
    const kind = kindOf(v);
    all.push({
        value: v,
        label: labelOf(v, all),
        name: shortLabelOf(v, all),
        system: '',
        group: kind === 'simulator' ? 'simulator' : kind === 'device' ? 'device' : kind === 'generic' ? 'buildOnly' : 'mac',
    });
    return all;
}
