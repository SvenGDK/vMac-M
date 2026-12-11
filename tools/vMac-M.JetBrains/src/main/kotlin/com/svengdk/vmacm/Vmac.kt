// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm

import com.intellij.execution.ExecutionException
import com.intellij.execution.configurations.GeneralCommandLine
import com.intellij.execution.process.CapturingProcessHandler
import com.intellij.execution.process.ProcessEvent
import com.intellij.execution.process.ProcessListener
import com.intellij.execution.process.ProcessOutputTypes
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.service
import com.intellij.openapi.progress.ProgressIndicator
import com.intellij.openapi.util.Key
import com.intellij.openapi.util.SystemInfo
import com.svengdk.vmacm.core.ToolLocation
import com.svengdk.vmacm.settings.VmacSettings
import java.io.File
import java.io.IOException
import java.nio.file.Files
import java.nio.file.Path

/** What a run of vmacmctl printed, and how it ended. */
class VmacResult(val exitCode: Int, val output: String, val errors: String, val cancelled: Boolean = false) {
    val ok: Boolean get() = exitCode == 0 && !cancelled

    /** What went wrong, as vmacmctl said it. */
    val message: String get() = errors.trim().ifEmpty { output.trim() }

    /** The xcode commands refuse to work while vMac-M's developer tools are off, and say so. */
    val developerToolsOff: Boolean get() = !ok && Vmac.saysDeveloperToolsOff(message)

    /** The last line of what it printed: what a command says of its success. */
    val lastLine: String get() = output.lines().lastOrNull { it.isNotBlank() }?.trim().orEmpty()
}

/** vmacmctl.exe is not there: vMac-M is not installed, or the settings name a file that is gone. */
class VmacMissingException : ExecutionException(Vmac.NotInstalled)

/**
 * vMac-M's command line, vmacmctl.exe: the plugin does all its work in macOS through it, and
 * opens vMac-M's own windows through vMac-M.exe beside it, so it works with whatever vMac-M is
 * installed.
 */
@Service(Service.Level.APP)
class Vmac {
    companion object {
        const val NotInstalled =
            "The IDE did not find vmacmctl.exe. Run Install.cmd -DeveloperTools of vMac-M, or turn on the developer tools in the Control Center under " +
                "Settings > Developer tools. Another vmacmctl.exe goes into Settings > Tools > vMac-M."

        const val WindowsOnly = "vMac-M runs macOS in a VM on Windows. On this system the plugin does nothing."

        fun getInstance(): Vmac = service()

        /** Whether the plugin can work here at all. */
        val isSupported: Boolean get() = SystemInfo.isWindows

        fun saysDeveloperToolsOff(text: String): Boolean = text.contains("developer tools, which are off")

        /** How long a found vmacmctl.exe counts before Windows is asked again. */
        private const val FreshMillis = 30_000L
    }

    @Volatile
    private var found: Path? = null

    @Volatile
    private var foundAt = 0L

    /** The IDE's own tests name vmacmctl themselves: they never ask this PC where its vMac-M is. */
    private val inTests = ApplicationManager.getApplication()?.isUnitTestMode == true

    /** Asks Windows' registry for a value of vMac-M's key and gives what reg.exe printed. */
    @Volatile
    var registry: (String) -> String? = { if (inTests) null else queryRegistry(it) }

    /** The folders Windows looks for programs in. */
    @Volatile
    var searchPath: () -> String? = { if (inTests) null else System.getenv("PATH") }

    /**
     * vmacmctl.exe, or null where vMac-M is not installed: the file of the settings, else the one in
     * the folder vMac-M registered for this Windows user, else the first on the PATH. It asks the
     * registry through reg.exe, so call it off the UI thread; [cached] is for the UI thread.
     */
    fun vmacmctl(): Path? {
        if (!isSupported)
            return null
        configured()?.let { return it }
        val known = found?.takeIf { Files.isRegularFile(it) }
        if (known != null && System.currentTimeMillis() - foundAt < FreshMillis)
            return known
        // The UI thread never waits for reg.exe: it gets what the last lookup found.
        if (ApplicationManager.getApplication()?.isDispatchThread == true)
            return known
        val bin = ToolLocation.registryValue(registry("Bin"), "Bin")
        val path = ToolLocation.find(null, bin, searchPath())
        found = path
        foundAt = System.currentTimeMillis()
        return path
    }

    /** vmacmctl.exe as the last lookup found it, without asking Windows again. */
    fun cached(): Path? = if (isSupported) configured() ?: found else null

    /** Forgets what was found, after the settings changed or vMac-M was installed. */
    fun forget() {
        found = null
        foundAt = 0
    }

    private fun configured(): Path? = ToolLocation.find(VmacSettings.getInstance().state.vmacmctlPath, null, null)

    /** vMac-M's app (the Control Center), beside vmacmctl.exe. */
    fun app(): Path? = vmacmctl()?.resolveSibling(ToolLocation.App)?.takeIf { Files.isRegularFile(it) }

    private fun queryRegistry(value: String): String? {
        val reg = Path.of(System.getenv("SystemRoot") ?: """C:\Windows""", "System32", "reg.exe")
        if (!Files.isRegularFile(reg))
            return null
        return try {
            val line = GeneralCommandLine(reg.toString()).withParameters(ToolLocation.regQuery(value))
            val out = CapturingProcessHandler(line).runProcess(10_000)
            if (out.exitCode == 0) out.stdout else null
        } catch (_: ExecutionException) {
            null
        }
    }

    /** The command line of vmacmctl with [args]; it writes UTF-8 where its output is not a console. */
    @Throws(VmacMissingException::class)
    fun commandLine(args: List<String>): GeneralCommandLine {
        val tool = vmacmctl() ?: throw VmacMissingException()
        return GeneralCommandLine(tool.toString())
            .withParameters(args)
            .withCharset(Charsets.UTF_8)
            .withWorkDirectory(tool.parent?.toString())
    }

    /**
     * Runs vmacmctl to its end and gives what it printed; each line goes to [onLine] as it comes.
     * Call it off the UI thread. A cancelled [indicator] ends vmacmctl with the programs it started.
     */
    @Throws(VmacMissingException::class)
    fun run(args: List<String>, indicator: ProgressIndicator? = null, timeoutMillis: Int = 0, onLine: ((String) -> Unit)? = null): VmacResult {
        val handler = try {
            CapturingProcessHandler(commandLine(args))
        } catch (e: VmacMissingException) {
            throw e
        } catch (e: ExecutionException) {
            return VmacResult(1, "", e.message ?: "vmacmctl did not start.")
        }
        if (onLine != null)
            handler.addProcessListener(LineListener(onLine))
        val out = when {
            indicator != null && timeoutMillis > 0 -> handler.runProcessWithProgressIndicator(indicator, timeoutMillis)
            indicator != null -> handler.runProcessWithProgressIndicator(indicator)
            timeoutMillis > 0 -> handler.runProcess(timeoutMillis)
            else -> handler.runProcess()
        }
        if (out.isTimeout)
            return VmacResult(1, out.stdout, "vmacmctl ${args.firstOrNull().orEmpty()} did not answer in ${timeoutMillis / 1000} seconds.")
        return VmacResult(out.exitCode, out.stdout, out.stderr, out.isCancelled)
    }

    /** Starts vMac-M's app with a request: nothing for the Control Center, "settings VM", "new". */
    @Throws(ExecutionException::class)
    fun startApp(vararg args: String) {
        val app = app() ?: throw VmacMissingException()
        // The app lives on after the IDE: it gets none of the IDE's pipes, and nothing waits for it.
        val builder = ProcessBuilder(listOf(app.toString()) + args)
        builder.directory(app.parent?.toFile())
        builder.redirectInput(ProcessBuilder.Redirect.from(File("NUL")))
        builder.redirectOutput(ProcessBuilder.Redirect.DISCARD)
        builder.redirectError(ProcessBuilder.Redirect.DISCARD)
        try {
            builder.start()
        } catch (e: IOException) {
            throw ExecutionException("vMac-M did not start: ${e.message}", e)
        }
    }

    /** Cuts a process's output into lines, whatever pieces it arrives in. */
    private class LineListener(private val onLine: (String) -> Unit) : ProcessListener {
        private val pending = StringBuilder()

        override fun onTextAvailable(event: ProcessEvent, outputType: Key<*>) {
            if (outputType == ProcessOutputTypes.SYSTEM)
                return
            val lines = ArrayList<String>()
            synchronized(pending) {
                pending.append(event.text)
                while (true) {
                    val end = pending.indexOf("\n")
                    if (end < 0)
                        break
                    lines += pending.substring(0, end).trimEnd('\r')
                    pending.delete(0, end + 1)
                }
            }
            lines.filter { it.isNotBlank() }.forEach(onLine)
        }

        override fun processTerminated(event: ProcessEvent) {
            val rest = synchronized(pending) { pending.toString().also { pending.setLength(0) } }
            if (rest.isNotBlank())
                onLine(rest.trimEnd('\r'))
        }
    }
}
