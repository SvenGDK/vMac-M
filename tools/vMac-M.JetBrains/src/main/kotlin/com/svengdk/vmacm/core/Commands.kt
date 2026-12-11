// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.core

/** What a build, run, test or debug session works on: a project of the Mac and the choices made for it. */
data class MacTarget(
    /** vmacmctl's PROJECT: an .xcworkspace, an .xcodeproj or a Package.swift of Windows. */
    val project: String,
    /** Empty: the first scheme, as vmacmctl picks it. */
    val scheme: String = "",
    /** Empty: Debug. */
    val configuration: String = "",
    /** Empty: this Mac. */
    val destination: String = "",
    /** Empty: the VM vmacmctl picks (the default VM, the only one, the only running one, or macos). */
    val vm: String = "",
    /** A VM that is off starts with its window instead of without one. */
    val window: Boolean = false,
)

/**
 * The command lines of vmacmctl the plugin uses, each as the list of its arguments. Everything
 * the plugin does in macOS goes through one of them, as docs\CLI.md describes them.
 */
object VmacCommands {
    private fun vm(vm: String): List<String> = if (vm.isBlank()) emptyList() else listOf("--vm", vm.trim())

    /** PROJECT and the options the build commands share. */
    private fun target(command: String, t: MacTarget, destination: Boolean = true, window: Boolean = true): MutableList<String> {
        val args = mutableListOf(command, t.project)
        if (t.scheme.isNotBlank())
            args += listOf("--scheme", t.scheme.trim())
        if (t.configuration.isNotBlank())
            args += listOf("--configuration", t.configuration.trim())
        if (destination && t.destination.isNotBlank())
            args += listOf("--destination", t.destination.trim())
        args += vm(t.vm)
        if (window && t.window)
            args += "--window"
        return args
    }

    // ------------------------------------------------------------------ projects of the Mac

    fun build(t: MacTarget): List<String> = target("xcode-build", t) + "--msbuild"

    fun clean(t: MacTarget): List<String> = target("xcode-clean", t) + "--msbuild"

    /** Tests: all of them, or [only] by their IDs; each test's result goes into [results]. */
    fun test(t: MacTarget, only: List<String>, results: String): List<String> {
        val args = target("xcode-test", t)
        for (id in only.map { it.trim() }.filter { it.isNotEmpty() })
            args += listOf("--only", id)
        args += listOf("--results", results, "--msbuild")
        return args
    }

    /** Builds and starts the program, with [arguments] after "--" for it. */
    fun run(t: MacTarget, build: Boolean, environment: Map<String, String>, folder: String, arguments: List<String>): List<String> {
        val args = target("xcode-run", t)
        args += "--msbuild"
        if (!build)
            args += "--no-build"
        for ((name, value) in environment)
            args += listOf("--env", "$name=$value")
        if (folder.isNotBlank())
            args += listOf("--cd", folder.trim())
        // Always there: an argument of the program that begins with "-" is then never taken for an option of vmacmctl.
        args += "--"
        args += arguments
        return args
    }

    /** The ways xcode-archive exports what it archived. */
    val ArchiveMethods = listOf("debugging", "release-testing", "app-store-connect", "enterprise", "developer-id", "mac-application")

    /**
     * Archives the scheme and exports it into [out] (empty: build\archive in the project's folder).
     * The configuration is Xcode's for archives, Release, unless the target names another.
     */
    fun archive(t: MacTarget, method: String, out: String): List<String> {
        val args = target("xcode-archive", t.copy(configuration = if (t.configuration.equals("Debug", ignoreCase = true)) "" else t.configuration),
            destination = false, window = false)
        if (method.isNotBlank())
            args += listOf("--method", method.trim())
        if (out.isNotBlank())
            args += listOf("--out", out.trim())
        args += listOf("--msbuild", "-j")
        return args
    }

    fun schemes(project: String, vm: String): List<String> = listOf("xcode-schemes", project) + vm(vm) + "-j"

    /** Where projects can run. It fails where the VM is off instead of starting it: a list is no reason to start a VM. */
    fun destinations(vm: String): List<String> = listOf("xcode-destinations", "--no-start") + vm(vm) + "-j"

    /** The tests of a project with the file and line of each, read from its sources on Windows. */
    fun tests(project: String): List<String> = listOf("xcode-tests", project, "-j")

    fun open(project: String, vm: String): List<String> = listOf("xcode-open", project) + vm(vm)

    /** Brings the project's copy in macOS up to date, and back what builds wrote into it. */
    fun sync(project: String, vm: String): List<String> = listOf("xcode-sync", project, "--back") + vm(vm)

    fun show(vm: String): List<String> = listOf("xcode-show") + vm(vm)

    /** xcode-new's templates and what each makes, as docs\VISUAL-STUDIO.md lists them. */
    val Templates = listOf(
        "ios-app" to "iOS App (SwiftUI)",
        "macos-app" to "macOS App (SwiftUI)",
        "multiplatform-app" to "iOS and macOS App (SwiftUI)",
        "ios-app-objc" to "iOS App (Objective-C)",
        "macos-tool" to "Command Line Tool (Swift)",
        "macos-tool-objc" to "Command Line Tool (Objective-C)",
        "swift-package" to "Swift Package (Library)",
        "swift-executable" to "Swift Package (Executable)",
    )

    fun newProject(name: String, template: String, folder: String, organization: String, macproj: Boolean): List<String> {
        val args = mutableListOf("xcode-new", name, "--template", template, "--folder", folder)
        if (organization.isNotBlank())
            args += listOf("--organization", organization.trim())
        if (!macproj)
            args += "--no-macproj"
        args += "-j"
        return args
    }

    val LogLevels = listOf("default", "info", "debug")

    /** The log of the Mac, a simulated device or a connected one, until it is stopped. */
    fun log(vm: String, destination: String, process: String, level: String): List<String> {
        val args = mutableListOf("xcode-log")
        args += vm(vm)
        if (destination.isNotBlank())
            args += listOf("--destination", destination.trim())
        if (process.isNotBlank())
            args += listOf("--process", process.trim())
        if (level.isNotBlank() && level != "default")
            args += listOf("--level", level)
        return args
    }

    // ------------------------------------------------------------------ Xcode's Simulator

    fun simulators(vm: String): List<String> = listOf("xcode-simulator", "list") + vm(vm) + "-j"

    /** boot, shutdown or erase a simulated device, by its name or ID. */
    fun simulator(action: String, device: String, vm: String): List<String> = listOf("xcode-simulator", action, device) + vm(vm)

    /** A picture of the device's screen; without [out] it goes to Pictures\vMac-M, and the command prints the file. */
    fun simulatorScreenshot(device: String, out: String, vm: String): List<String> {
        val args = mutableListOf("xcode-simulator", "screenshot", device)
        if (out.isNotBlank())
            args += listOf("--out", out)
        return args + vm(vm)
    }

    /** A video of the device's screen into [out], until it is stopped or for [seconds]. */
    fun simulatorRecord(device: String, out: String, seconds: Int, vm: String): List<String> {
        val args = mutableListOf("xcode-simulator", "record", device, "--out", out)
        if (seconds > 0)
            args += listOf("--seconds", seconds.toString())
        return args + vm(vm)
    }

    fun simulatorOpenUrl(device: String, url: String, vm: String): List<String> = listOf("xcode-simulator", "open-url", device, url) + vm(vm)

    /** A test push notification for the app [bundleId], from the JSON file [payload]. */
    fun simulatorPush(device: String, bundleId: String, payload: String, vm: String): List<String> =
        listOf("xcode-simulator", "push", device, bundleId, payload) + vm(vm)

    // ------------------------------------------------------------------ the editor's servers

    /** One project of the language server: PROJECT|SCHEME|DESTINATION ("|" is in no path of Windows). */
    data class LanguageProject(val project: String, val scheme: String = "", val destination: String = "")

    /** Xcode's language server on the process's input and output. */
    fun lsp(projects: List<LanguageProject>, vm: String, window: Boolean, log: String): List<String> {
        val args = mutableListOf("xcode-lsp")
        for (p in projects)
            args += listOf("--project", "${p.project}|${p.scheme.trim()}|${p.destination.trim()}")
        args += vm(vm)
        if (window)
            args += "--window"
        if (log.isNotBlank())
            args += listOf("--log", log)
        return args
    }

    /** Xcode's debugger on the process's input and output. */
    fun dap(vm: String, window: Boolean, log: String): List<String> {
        val args = mutableListOf("xcode-dap")
        args += vm(vm)
        if (window)
            args += "--window"
        if (log.isNotBlank())
            args += listOf("--log", log)
        return args
    }

    // ------------------------------------------------------------------ VMs

    /** Every VM with what the Virtual Macs window shows of it. */
    fun listVms(): List<String> = listOf("list", "-a", "-j", "-o", "name,status,display,cpus,memory")

    /** Starts a VM: in its window, in coherence, headless (no window), or as its settings say for an empty [view]. */
    fun start(vm: String, view: String): List<String> = if (view.isBlank()) listOf("start", vm) else listOf("start", vm, "--view", view)

    /** Shuts macOS down as its menu does; [kill] turns the VM off at once, as a power cut does. */
    fun stop(vm: String, kill: Boolean): List<String> = if (kill) listOf("stop", vm, "--kill") else listOf("stop", vm)

    /** restart, reset, pause, resume, window, coherence, installtools or backup: a command that takes the VM alone. */
    fun vmCommand(command: String, vm: String): List<String> = listOf(command, vm)

    fun snapshot(vm: String, name: String): List<String> = listOf("snapshot", vm, "-n", name)

    fun snapshotList(vm: String): List<String> = listOf("snapshot-list", vm, "-j")

    fun snapshotSwitch(vm: String, id: String): List<String> = listOf("snapshot-switch", vm, "-i", id)

    fun snapshotDelete(vm: String, id: String): List<String> = listOf("snapshot-delete", vm, "-i", id)
}
