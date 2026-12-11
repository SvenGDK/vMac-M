// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.core

import com.google.gson.JsonObject

/** A test's result, as "vmacmctl xcode-test --results FILE" writes it. */
data class TestResult(
    /** What --only takes: Target/Suite/test (Xcode) or Module.Suite/test (packages). */
    val id: String,
    val name: String,
    val suite: String,
    val target: String,
    /** passed, failed, skipped or expected-failure. */
    val outcome: String,
    val seconds: Double,
    /** Why it failed; a message starts with "C:\path\File.swift(LINE): " where the tools know the place. */
    val messages: List<String>,
) {
    val failed: Boolean get() = outcome == "failed"
    val skipped: Boolean get() = outcome == "skipped"
}

data class TestRun(val results: List<TestResult>, val summary: String) {
    val passed: Int get() = results.count { !it.failed && !it.skipped }
    val failed: Int get() = results.count { it.failed }
    val skipped: Int get() = results.count { it.skipped }

    companion object {
        /** Reads a results file; null where it is none. */
        fun parse(json: String?): TestRun? {
            val root = Json.parse(json) as? JsonObject ?: return null
            val results = root.list("Results").filterIsInstance<JsonObject>().map { r ->
                TestResult(
                    id = r.str("Id").orEmpty(),
                    name = r.str("Name").orEmpty(),
                    suite = r.str("Suite").orEmpty(),
                    target = r.str("Target").orEmpty(),
                    outcome = r.str("Outcome").orEmpty().lowercase(),
                    seconds = r.double("Seconds"),
                    messages = r.list("Messages").mapNotNull { it.text() },
                )
            }
            return TestRun(results, root.str("Summary").orEmpty())
        }
    }
}

/** A test of a project with its place in the sources, as "vmacmctl xcode-tests PROJECT -j" lists it. */
data class TestCase(
    val id: String,
    val target: String,
    val suite: String,
    val name: String,
    /** The source file of Windows; empty where the tools don't know it. */
    val file: String,
    /** 1-based; 0 where the tools don't know it. */
    val line: Int,
) {
    companion object {
        fun parseList(json: String?): List<TestCase> = Json.objects(json).mapNotNull { t ->
            val id = t.str("id") ?: return@mapNotNull null
            TestCase(id, t.str("target").orEmpty(), t.str("suite").orEmpty(), t.str("name").orEmpty(), t.str("file").orEmpty(), t.int("line"))
        }
    }
}

/** Where a test stands in the text an editor shows, which may have moved since the tools read the file. */
object TestLines {
    /** The name of the test's function: "example" of "example()", "testX" of "testX". */
    fun functionName(test: TestCase): String = test.name.substringBefore('(').trim()

    /**
     * The line of [test] in [text], 0-based: the one the tools named where it still declares the
     * test, else the nearest line that does; -1 where the text has no such line.
     */
    fun find(text: CharSequence, test: TestCase): Int {
        val name = functionName(test)
        if (name.isEmpty())
            return -1
        val declares = Regex("""(?:\bfunc\s+|[-+]\s*\([^)]*\)\s*)${Regex.escape(name)}\b""")
        val lines = text.split('\n')
        val named = test.line - 1
        if (named in lines.indices && declares.containsMatchIn(lines[named]))
            return named
        var best = -1
        for (i in lines.indices) {
            if (!declares.containsMatchIn(lines[i]))
                continue
            if (best < 0 || kotlin.math.abs(i - named) < kotlin.math.abs(best - named))
                best = i
        }
        return best
    }
}

/**
 * A test run as the messages the IDE's test tree reads (TeamCity's service messages): a suite for
 * each target, suites below it as the tests name them, and each test with its time and the
 * messages of its failure.
 */
object TestMessages {
    /** The scheme of a test's location in the tree: vmacm://ID. */
    const val Protocol = "vmacm"

    fun location(id: String): String = "$Protocol://$id"

    /** The ID in a location of the tree, or null for another's. */
    fun idOf(location: String?): String? = location?.takeIf { it.startsWith("$Protocol://") }?.substring(Protocol.length + 3)

    /** The lines to feed the test tree, in order. */
    fun of(run: TestRun): List<String> {
        val lines = ArrayList<String>()
        var open: List<String> = emptyList()
        // Tests of one suite stand together, in the order the first of each suite came.
        val order = LinkedHashMap<List<String>, MutableList<TestResult>>()
        for (r in run.results)
            order.getOrPut(suitePath(r)) { ArrayList() }.add(r)
        // A suite's place is that of its first test, and what is inside a suite follows it: each suite opens once.
        val firstSeen = HashMap<List<String>, Int>()
        order.keys.forEachIndexed { index, path ->
            for (i in 1..path.size)
                firstSeen.putIfAbsent(path.take(i), index)
        }
        val ranks = order.keys.associateWith { path -> (1..path.size).map { firstSeen.getValue(path.take(it)) } }
        val byPlace = Comparator<Map.Entry<List<String>, MutableList<TestResult>>> { a, b ->
            val x = ranks.getValue(a.key)
            val y = ranks.getValue(b.key)
            for (i in 0 until minOf(x.size, y.size))
                if (x[i] != y[i])
                    return@Comparator x[i].compareTo(y[i])
            x.size.compareTo(y.size)
        }
        for ((path, tests) in order.entries.sortedWith(byPlace)) {
            val common = open.zip(path).takeWhile { (a, b) -> a == b }.size
            for (i in open.size - 1 downTo common)
                lines += message("testSuiteFinished", "name" to open[i])
            for (i in common until path.size)
                lines += message("testSuiteStarted", "name" to path[i], "locationHint" to location(path.take(i + 1).joinToString("/")))
            open = path
            for (t in tests)
                lines += test(t)
        }
        for (i in open.size - 1 downTo 0)
            lines += message("testSuiteFinished", "name" to open[i])
        return lines
    }

    /** The suites a test stands under: its target, then its suite, which may be several deep (Outer/Inner). */
    private fun suitePath(r: TestResult): List<String> {
        val path = ArrayList<String>()
        if (r.target.isNotEmpty())
            path += r.target
        path += r.suite.split('/').filter { it.isNotEmpty() }
        return path
    }

    private fun test(t: TestResult): List<String> {
        val name = t.name.ifEmpty { t.id }
        val lines = ArrayList<String>()
        lines += message("testStarted", "name" to name, "locationHint" to location(t.id), "captureStandardOutput" to "false")
        when {
            t.failed -> {
                val first = t.messages.firstOrNull().orEmpty()
                // The tree shows the first message without its place; the test's output below has every message with it, as links.
                val short = BuildMessages.parse(first)?.takeIf { it.file.isNotEmpty() }?.message ?: first
                lines += message("testFailed", "name" to name, "message" to short.ifEmpty { "The test failed." }, "details" to t.messages.joinToString("\n"))
            }
            t.skipped -> lines += message("testIgnored", "name" to name, "message" to t.messages.joinToString("\n").ifEmpty { "Skipped." })
            t.outcome == "expected-failure" ->
                lines += message("testStdOut", "name" to name, "out" to (listOf("Failed as expected.") + t.messages).joinToString("\n") + "\n")
        }
        lines += message("testFinished", "name" to name, "duration" to Math.round(t.seconds * 1000).toString())
        return lines
    }

    fun message(name: String, vararg attributes: Pair<String, String>): String {
        val sb = StringBuilder("##teamcity[").append(name)
        for ((key, value) in attributes)
            sb.append(' ').append(key).append("='").append(escape(value)).append('\'')
        return sb.append(']').toString()
    }

    /** A value as a service message carries it: | before each of ' [ ] | and the line ends, other characters beyond ASCII by their number. */
    fun escape(value: String): String {
        val sb = StringBuilder(value.length + 16)
        for (c in value) {
            when (c) {
                '\n' -> sb.append("|n")
                '\r' -> sb.append("|r")
                '\'' -> sb.append("|'")
                '|' -> sb.append("||")
                '[' -> sb.append("|[")
                ']' -> sb.append("|]")
                '\u0085' -> sb.append("|x")
                '\u2028' -> sb.append("|l")
                '\u2029' -> sb.append("|p")
                else -> if (c.code > 127) sb.append("|0x").append(String.format("%04x", c.code)) else sb.append(c)
            }
        }
        return sb.toString()
    }
}
