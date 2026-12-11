// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.core

/**
 * A line of vmacmctl that names a place in a file of Windows, as --msbuild writes the compilers'
 * messages and the test results write the place of a failure:
 *
 *     C:\Projects\App\App\ContentView.swift(12,5): error : value of type 'User' has no member 'nam'
 *     C:\Projects\App\AppTests\AppTests.swift(31): XCTAssertEqual failed: ("1") is not equal to ("2")
 *     xcodebuild : error : Building App failed with exit code 65.
 */
data class BuildMessage(
    /** The file of Windows; empty where the tool itself speaks (xcodebuild : error : ...). */
    val file: String,
    /** 1-based; 0 where the line has none. */
    val line: Int,
    /** 1-based; 0 where the line has none. */
    val column: Int,
    /** error or warning; empty for a place without one, as in a test's failure. */
    val severity: String,
    val message: String,
    /** Where the file and its position stand in the line, for a link: from [linkStart] to before [linkEnd]. */
    val linkStart: Int,
    val linkEnd: Int,
) {
    val isError: Boolean get() = severity == "error"
    val isWarning: Boolean get() = severity == "warning"
}

object BuildMessages {
    // A drive path or a network path, then (LINE) or (LINE,COLUMN), then a colon. The path may hold
    // brackets of its own (C:\Program Files (x86)\...), so it ends where the first position follows.
    private val Place = Regex("""^(\s*)((?:[A-Za-z]:[\\/]|\\\\[^\\/:*?"<>|\r\n]+[\\/])[^:*?"<>|\r\n]*?)\((\d+)(?:,(\d+))?\)\s*:\s?(.*)$""")

    // A file without a position: C:\Projects\App\App.xcodeproj: warning : ...
    private val FileOnly = Regex("""^(\s*)((?:[A-Za-z]:[\\/]|\\\\[^\\/:*?"<>|\r\n]+[\\/])[^:*?"<>|\r\n]*?)\s*:\s(error|warning)\s:\s(.*)$""")

    // The tool itself: xcodebuild : error : ...
    private val Tool = Regex("""^\s*[A-Za-z][\w.-]*\s:\s(error|warning)\s:\s(.*)$""")

    private val Severity = Regex("""^(error|warning)\s:\s(.*)$""")

    /** The message of a line, or null where the line is none. */
    fun parse(line: String): BuildMessage? {
        val text = line.trimEnd('\r', '\n')
        Place.matchEntire(text)?.let { m ->
            val start = m.groupValues[1].length
            val file = m.groupValues[2].trimEnd()
            val row = m.groupValues[3].toIntOrNull() ?: return null
            val column = m.groupValues[4].toIntOrNull() ?: 0
            val rest = m.groupValues[5]
            val severity = Severity.matchEntire(rest)
            // The link covers the file and its position, up to the closing bracket.
            val end = text.indexOf(')', start + m.groupValues[2].length) + 1
            return BuildMessage(file, row, column, severity?.groupValues?.get(1).orEmpty(), severity?.groupValues?.get(2) ?: rest, start, end)
        }
        FileOnly.matchEntire(text)?.let { m ->
            val start = m.groupValues[1].length
            val file = m.groupValues[2].trimEnd()
            return BuildMessage(file, 0, 0, m.groupValues[3], m.groupValues[4], start, start + file.length)
        }
        Tool.matchEntire(text)?.let { m ->
            return BuildMessage("", 0, 0, m.groupValues[1], m.groupValues[2], 0, 0)
        }
        return null
    }

    /** How many errors and warnings a tool's output names. */
    fun count(lines: Iterable<String>): Pair<Int, Int> {
        var errors = 0
        var warnings = 0
        for (line in lines) {
            val m = parse(line) ?: continue
            if (m.isError) errors++ else if (m.isWarning) warnings++
        }
        return errors to warnings
    }
}
