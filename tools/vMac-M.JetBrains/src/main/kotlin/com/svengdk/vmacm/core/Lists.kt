// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.core

/** A VM, as "vmacmctl list -a -j" shows it. */
data class VmInfo(
    /** The name of its folder, which the commands take. */
    val name: String,
    /** What Windows shows of it. */
    val display: String,
    /** running, paused, stopped or template. */
    val status: String,
    val cpus: String,
    val memory: String,
) {
    val isRunning: Boolean get() = status == "running"
    val isPaused: Boolean get() = status == "paused"
    val isOff: Boolean get() = status == "stopped"
    val isTemplate: Boolean get() = status == "template"
    val isOn: Boolean get() = !isOff && !isTemplate

    val statusText: String
        get() = when (status) {
            "running" -> "Running"
            "paused" -> "Paused"
            "stopped" -> "Off"
            "template" -> "Template"
            else -> status.replaceFirstChar { it.uppercase() }
        }

    companion object {
        /** The VMs of a list, by what Windows shows of each. */
        fun parseList(json: String?): List<VmInfo> = Json.objects(json).mapNotNull { v ->
            val name = v.str("name") ?: return@mapNotNull null
            VmInfo(name, v.str("display")?.ifEmpty { null } ?: name, v.str("status").orEmpty(), v.str("cpus").orEmpty(), v.str("memory").orEmpty())
        }.sortedBy { it.display.lowercase() }
    }
}

/** A snapshot of a VM, as "vmacmctl snapshot-list VM -j" shows it. */
data class SnapshotInfo(val id: String, val name: String, val created: String) {
    val label: String get() = if (created.isEmpty()) name else "$name (${created.replace('T', ' ')})"

    companion object {
        fun parseList(json: String?): List<SnapshotInfo> = Json.objects(json).mapNotNull { s ->
            val id = s.str("id") ?: return@mapNotNull null
            SnapshotInfo(id, s.str("name")?.ifEmpty { null } ?: id, s.str("created").orEmpty())
        }
    }
}

/** Where a project builds and runs: what --destination takes, and what a list shows for it. */
data class DestinationEntry(val value: String, val text: String) {
    val isSimulator: Boolean get() = value.startsWith("simulator:", ignoreCase = true)
    val isBuildOnly: Boolean get() = value.startsWith("generic:", ignoreCase = true)
    val isDevice: Boolean get() = value.startsWith("device:", ignoreCase = true)
}

object Destinations {
    const val Mac = "mac"

    /** What needs no running Mac to know: this Mac, and the destinations that only build. */
    val Always = listOf(
        DestinationEntry(Mac, "My Mac"),
        DestinationEntry("generic:iOS", "Any iOS Device (build only)"),
        DestinationEntry("generic:iOS Simulator", "Any iOS Simulator Device (build only)"),
    )

    /**
     * The destinations of "vmacmctl xcode-destinations -j": this Mac, the connected devices, the
     * build-only ones, then the simulated devices by platform and name. A simulator goes by its
     * name where no other has it, else by its ID.
     */
    fun parse(json: String?): List<DestinationEntry> {
        val all = Json.objects(json)
        val list = Always.toMutableList()
        val simulators = all.filter { it.bool("simulator") }
        var at = 1
        for (d in all) {
            if (d in simulators || d.str("destination") == Mac)
                continue
            val id = d.str("id") ?: continue
            val state = d.str("state").orEmpty()
            val note = if (state.isEmpty() || state == "connected") "" else ", $state"
            list.add(at++, DestinationEntry("device:$id", "${d.str("name").orEmpty()} (${system(d)}$note)"))
        }
        val sorted = simulators.sortedWith(
            compareBy<com.google.gson.JsonObject> { it.str("platform").orEmpty() }
                .thenBy { it.str("name").orEmpty() }
                .thenByDescending { version(it.str("os")) })
        for (d in sorted) {
            val name = d.str("name").orEmpty()
            val unique = simulators.count { it.str("name") == name } == 1
            val key = if (unique && name.isNotEmpty()) name else d.str("id") ?: continue
            list.add(DestinationEntry("simulator:$key", "$name (${system(d)} Simulator)"))
        }
        return list
    }

    private fun system(d: com.google.gson.JsonObject): String = listOf(d.str("platform").orEmpty(), d.str("os").orEmpty()).filter { it.isNotEmpty() }.joinToString(" ")

    /** A system version to sort by, so that 27.0 comes after 9.0. */
    private fun version(text: String?): Long {
        val parts = (text ?: "").split('.').map { it.trim().toLongOrNull() ?: 0 }
        return (parts.getOrElse(0) { 0 } * 1_000_000) + (parts.getOrElse(1) { 0 } * 1_000) + parts.getOrElse(2) { 0 }
    }

    /** What a list shows for a destination that is not in it: one chosen earlier, whose device is not there now. */
    fun text(value: String, known: List<DestinationEntry> = Always): String {
        val v = value.ifBlank { Mac }
        known.firstOrNull { it.value.equals(v, ignoreCase = true) }?.let { return it.text }
        return when {
            v.startsWith("simulator:", ignoreCase = true) -> v.substring("simulator:".length) + " (Simulator)"
            v.startsWith("device:", ignoreCase = true) -> v.substring("device:".length) + " (device)"
            v.startsWith("generic:", ignoreCase = true) -> "Any ${v.substring("generic:".length)} Device (build only)"
            else -> v
        }
    }
}

/** A simulated device, as "vmacmctl xcode-simulator list -j" shows it. */
data class SimulatorInfo(val id: String, val name: String, val platform: String, val os: String, val state: String, val destination: String) {
    val isBooted: Boolean get() = state.equals("Booted", ignoreCase = true)
    val label: String get() = "$name (${listOf(platform, os).filter { it.isNotEmpty() }.joinToString(" ")})" + if (isBooted) ", on" else ""

    companion object {
        fun parseList(json: String?): List<SimulatorInfo> = Json.objects(json).mapNotNull { d ->
            val id = d.str("id") ?: return@mapNotNull null
            SimulatorInfo(id, d.str("name")?.ifEmpty { null } ?: id, d.str("platform").orEmpty(), d.str("os").orEmpty(), d.str("state").orEmpty(),
                d.str("destination") ?: "simulator:$id")
        }.sortedWith(compareByDescending<SimulatorInfo> { it.isBooted }.thenBy { it.platform }.thenBy { it.name })
    }
}

/** What "vmacmctl xcode-new ... -j" made. */
data class NewProject(val folder: String, val project: String, val scheme: String, val macproj: String, val files: List<String>) {
    companion object {
        fun parse(output: String?): NewProject? {
            val o = Json.lastObject(output) ?: return null
            val folder = o.str("Folder") ?: return null
            return NewProject(folder, o.str("Project") ?: folder, o.str("Scheme").orEmpty(), o.str("MacProj").orEmpty(), o.list("Files").mapNotNull { it.text() })
        }
    }
}

/** What "vmacmctl xcode-archive ... -j" made: its last line. */
data class ArchiveResult(val archive: String, val files: List<String>) {
    companion object {
        fun parse(output: String?): ArchiveResult? {
            val o = Json.lastObject(output) ?: return null
            if (o.field("archive") == null && o.field("files") == null)
                return null
            return ArchiveResult(o.str("archive").orEmpty(), o.list("files").mapNotNull { it.text() })
        }
    }
}
