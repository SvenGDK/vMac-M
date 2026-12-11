// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

// The tests of a project, as "vmacmctl xcode-tests" lists them, and the results of a run, as
// "vmacmctl xcode-test --results" writes them: the tree of the Test Explorer, and what each test
// gets of a run.

import * as path from 'path';
import { field, list, text } from './tool';

/** A test as its sources declare it. */
export interface FoundTest {
    /** What --only takes: Target/Suite/test for Xcode projects, Module.Suite/test for packages. */
    id: string;
    target: string;
    suite: string;
    name: string;
    /** The source file on Windows; "" where the tool does not know it. */
    file: string;
    /** The line of the test, from 1; 0 where the tool does not know it. */
    line: number;
}

export function parseTestList(json: unknown): FoundTest[] {
    return list(json).map(t => ({
        id: text(t, 'id'),
        target: text(t, 'target'),
        suite: text(t, 'suite'),
        name: text(t, 'name'),
        file: text(t, 'file'),
        line: Number(field(t, 'line')) || 0,
    })).filter(t => t.id.length > 0);
}

/** A node of the Test Explorer: a target, a suite in it, or a test. */
export interface TestNode {
    kind: 'target' | 'suite' | 'test';
    /** Names the node among its siblings. */
    key: string;
    label: string;
    file?: string;
    line?: number;
    /** A test's identifier. */
    id?: string;
    children: TestNode[];
}

function testNode(t: FoundTest): TestNode {
    return {
        kind: 'test',
        key: 'test:' + t.id,
        label: t.name || t.id,
        file: t.file || undefined,
        line: t.line > 0 ? t.line : undefined,
        id: t.id,
        children: [],
    };
}

/** The tests as a tree: target, suite, test. A test outside any suite hangs on its target. */
export function buildTestTree(tests: readonly FoundTest[]): TestNode[] {
    const targets: TestNode[] = [];
    for (const t of tests) {
        const targetKey = 'target:' + t.target;
        let target = targets.find(n => n.key === targetKey);
        if (!target) {
            target = { kind: 'target', key: targetKey, label: t.target || 'Tests', children: [] };
            targets.push(target);
        }
        if (t.suite.length === 0) {
            target.children.push(testNode(t));
            continue;
        }
        const suiteKey = 'suite:' + t.suite;
        let suite = target.children.find(n => n.key === suiteKey);
        if (!suite) {
            suite = { kind: 'suite', key: suiteKey, label: t.suite, children: [] };
            target.children.push(suite);
        }
        suite.children.push(testNode(t));
    }
    // A suite whose tests are all in one file opens that file.
    for (const target of targets) {
        for (const suite of target.children.filter(n => n.kind === 'suite')) {
            const files = new Set(suite.children.map(c => c.file?.toLowerCase()));
            if (files.size === 1 && suite.children[0].file !== undefined)
                suite.file = suite.children[0].file;
        }
    }
    return targets;
}

/** A test's result, as xcode-test --results writes it. */
export interface TestResult {
    id: string;
    name: string;
    suite: string;
    target: string;
    /** passed, failed, skipped or expected-failure. */
    outcome: string;
    seconds: number;
    messages: string[];
}

export function parseResults(json: unknown): TestResult[] {
    return list(field(json, 'Results')).map(r => ({
        id: text(r, 'Id'),
        name: text(r, 'Name'),
        suite: text(r, 'Suite'),
        target: text(r, 'Target'),
        outcome: text(r, 'Outcome').toLowerCase(),
        seconds: Number(field(r, 'Seconds')) || 0,
        messages: list(field(r, 'Messages')).map(m => String(m ?? '')),
    })).filter(r => r.id.length > 0);
}

/**
 * What matches a listed test to its result: Swift Testing's tests carry "()" in one list and not
 * in the other, and letters may differ in case.
 */
export function testKey(id: string): string {
    return id.trim().replace(/\(\)$|\(\)(?=\/)/g, '').toLowerCase();
}

/** The results of a run by the key of their test. */
export function resultsByKey(results: readonly TestResult[]): Map<string, TestResult> {
    const map = new Map<string, TestResult>();
    for (const r of results)
        map.set(testKey(r.id), r);
    return map;
}

/** A message of a failed test, with the place it names. */
export interface FailureMessage {
    text: string;
    file?: string;
    /** From 1. */
    line?: number;
    column?: number;
}

/**
 * Reads the place a message starts with: "C:\path\File.swift(12): text", as the tool writes it
 * where it knows the file of Windows, or "File.swift:12: text", as Xcode's results have it, which
 * names the test's own file where that has this name.
 */
export function parseMessage(message: string, testFile?: string): FailureMessage {
    const full = /^((?:[A-Za-z]:[\\/]|\\\\)[^\r\n]*?)\((\d+)(?:,(\d+))?\):[ \t]*([\s\S]*)$/.exec(message);
    if (full)
        return { text: full[4] || message, file: full[1], line: Number(full[2]), column: full[3] ? Number(full[3]) : undefined };
    const bare = /^([^:\\/\r\n]+\.(?:swift|mm?|c|cc|cpp|h)):(\d+)(?::(\d+))?:[ \t]*([\s\S]*)$/i.exec(message);
    if (bare && testFile !== undefined && path.basename(testFile).toLowerCase() === bare[1].toLowerCase())
        return { text: bare[4] || message, file: testFile, line: Number(bare[2]), column: bare[3] ? Number(bare[3]) : undefined };
    return { text: message };
}

/** What a test gets of a run. */
export interface Verdict {
    outcome: 'passed' | 'failed' | 'skipped' | 'errored';
    durationMs?: number;
    messages: FailureMessage[];
}

/** How a run ended, for the tests it has no result of. */
export interface RunEnd {
    exitCode: number;
    cancelled: boolean;
    /** The last lines the run printed. */
    tail: string;
}

/**
 * The verdict for a test: from its result, or from how the run ended where it has none. A stopped
 * run says nothing of the tests it did not reach.
 */
export function verdictOf(result: TestResult | undefined, end: RunEnd, testFile?: string): Verdict | undefined {
    if (!result) {
        if (end.cancelled)
            return undefined;
        if (end.exitCode === 0)
            return { outcome: 'skipped', messages: [] };
        return {
            outcome: 'errored',
            messages: [{ text: `The test run failed before this test (exit code ${end.exitCode}):\n${end.tail}`.trim() }],
        };
    }
    const durationMs = Math.round(result.seconds * 1000);
    switch (result.outcome) {
        case 'passed':
        case 'expected-failure':
            return { outcome: 'passed', durationMs, messages: [] };
        case 'failed': {
            const messages = result.messages.filter(m => m.trim().length > 0).map(m => parseMessage(m, testFile));
            return { outcome: 'failed', durationMs, messages: messages.length > 0 ? messages : [{ text: 'The test failed.' }] };
        }
        case 'skipped':
            return { outcome: 'skipped', durationMs, messages: [] };
        default:
            return { outcome: 'errored', durationMs, messages: [{ text: `Xcode reported "${result.outcome}" for this test.` }] };
    }
}

/** The last lines of a text. */
export function tail(text: string, lines: number): string {
    const all = text.replace(/\r\n/g, '\n').replace(/\n+$/, '').split('\n');
    return all.slice(Math.max(0, all.length - lines)).join('\n');
}
