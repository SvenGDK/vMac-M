// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.core

/** What a run configuration's text fields hold, as lists and maps. */
object Texts {
    /** NAME=VALUE pairs, one per line or separated by semicolons; an entry without "=" or a name is no variable. */
    fun environment(text: String?): Map<String, String> {
        val env = LinkedHashMap<String, String>()
        for (raw in (text ?: "").split('\r', '\n', ';')) {
            val entry = raw.trim()
            val eq = entry.indexOf('=')
            if (eq <= 0)
                continue
            env[entry.substring(0, eq).trim()] = entry.substring(eq + 1)
        }
        return env
    }

    fun environment(env: Map<String, String>): String = env.entries.joinToString("; ") { "${it.key}=${it.value}" }

    /** Tests by their IDs, one per line or separated by semicolons. */
    fun tests(text: String?): List<String> = (text ?: "").split('\r', '\n', ';').map { it.trim() }.filter { it.isNotEmpty() }

    fun tests(ids: List<String>): String = ids.joinToString("; ")
}

/** The expression under the mouse in a Swift or Objective-C source, for the debugger's value tooltips. */
object Expressions {
    private fun isPart(c: Char): Boolean = c.isLetterOrDigit() || c == '_'

    /**
     * The name at [offset] of [text] with what it is a member of: "name" of "user.name" gives
     * "user.name", "user" gives "user". Null where there is no name, or a number.
     */
    fun rangeAt(text: CharSequence, offset: Int): IntRange? {
        if (offset < 0 || offset >= text.length || !isPart(text[offset]))
            return null
        var start = offset
        while (start > 0 && isPart(text[start - 1]))
            start--
        var end = offset
        while (end + 1 < text.length && isPart(text[end + 1]))
            end++
        if (text[start].isDigit())
            return null
        // What stands before a dot belongs to the expression: self.items, a.b.c
        while (start > 1 && text[start - 1] == '.' && isPart(text[start - 2])) {
            var s = start - 2
            while (s > 0 && isPart(text[s - 1]))
                s--
            if (text[s].isDigit())
                break
            start = s
        }
        return start..end
    }
}
