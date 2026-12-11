// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.core

import java.nio.file.Files
import java.nio.file.InvalidPathException
import java.nio.file.Path

/**
 * Where vMac-M's command line is. vMac-M registers its folder for the Windows user while its
 * developer tools are on (HKEY_CURRENT_USER\Software\vMac-M, value Bin); Install.cmd also puts
 * vmacmctl on the PATH.
 */
object ToolLocation {
    const val RegistryKey = """HKCU\Software\vMac-M"""
    const val Tool = "vmacmctl.exe"
    const val App = "vMac-M.exe"

    /** The arguments of reg.exe that print a value of vMac-M's key. */
    fun regQuery(value: String): List<String> = listOf("query", RegistryKey, "/v", value)

    /**
     * The data of [value] in what "reg query KEY /v VALUE" printed, or null where the output has none:
     *
     *     HKEY_CURRENT_USER\Software\vMac-M
     *         Bin    REG_SZ    C:\vMac-M\data\bin
     */
    fun registryValue(output: String?, value: String): String? {
        if (output == null)
            return null
        for (line in output.lines()) {
            val m = ValueLine.matchEntire(line.trimEnd('\r')) ?: continue
            if (m.groupValues[1].equals(value, ignoreCase = true))
                return m.groupValues[2].trim().ifEmpty { null }
        }
        return null
    }

    // reg.exe writes four spaces, the name, four spaces, the type, four spaces, the data. A name may hold single spaces.
    private val ValueLine = Regex("""^\s+(\S(?:.*?\S)?)\s{2,}REG_(?:EXPAND_)?SZ\s{2,}(.*)$""")

    /**
     * vmacmctl.exe: the one the settings name, else the one in the registered folder, else the first on the PATH.
     * [exists] says whether a file is there, so that a test needs no files.
     */
    fun find(configured: String?, registeredBin: String?, pathVariable: String?, exists: (Path) -> Boolean = { Files.isRegularFile(it) }): Path? {
        path(configured?.trim()?.trim('"'))?.let { if (exists(it)) return it }
        path(registeredBin?.trim())?.resolve(Tool)?.let { if (exists(it)) return it }
        for (dir in (pathVariable ?: "").split(';')) {
            val candidate = path(dir.trim().trim('"'))?.resolve(Tool) ?: continue
            if (exists(candidate))
                return candidate
        }
        return null
    }

    private fun path(text: String?): Path? {
        if (text.isNullOrEmpty())
            return null
        return try {
            Path.of(text)
        } catch (_: InvalidPathException) {
            null
        }
    }
}
