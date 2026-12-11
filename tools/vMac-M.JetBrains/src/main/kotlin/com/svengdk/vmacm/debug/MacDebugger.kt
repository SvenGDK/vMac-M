// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.debug

import com.google.gson.JsonObject
import com.intellij.execution.ExecutionException
import com.intellij.execution.process.ProcessEvent
import com.intellij.execution.process.ProcessListener
import com.intellij.execution.process.ProcessOutputTypes
import com.intellij.openapi.util.Key
import com.intellij.util.concurrency.AppExecutorUtil
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.core.DapBreakpoint
import com.svengdk.vmacm.core.DapClient
import com.svengdk.vmacm.core.DapException
import com.svengdk.vmacm.core.DapFrame
import com.svengdk.vmacm.core.DapMessages
import com.svengdk.vmacm.core.DapScope
import com.svengdk.vmacm.core.DapThread
import com.svengdk.vmacm.core.DapVariable
import com.svengdk.vmacm.core.MacProjectFinder
import com.svengdk.vmacm.core.MacTarget
import com.svengdk.vmacm.core.VmacCommands
import com.svengdk.vmacm.core.bool
import com.svengdk.vmacm.core.field
import com.svengdk.vmacm.core.int
import com.svengdk.vmacm.core.list
import com.svengdk.vmacm.core.obj
import com.svengdk.vmacm.core.str
import com.svengdk.vmacm.core.text
import com.svengdk.vmacm.run.VmacProcessHandler
import java.io.IOException
import java.nio.file.InvalidPathException
import java.nio.file.Path
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.ExecutionException as FutureFailed
import java.util.concurrent.ExecutorService
import java.util.concurrent.RejectedExecutionException
import java.util.concurrent.TimeUnit
import java.util.concurrent.TimeoutException
import java.util.concurrent.atomic.AtomicBoolean

/** What a debug session starts: a project of the Mac with the program's arguments, environment and folder. */
class DebugLaunch(
    val name: String,
    val target: MacTarget,
    val arguments: List<String>,
    val environment: Map<String, String>,
    /** The folder of Windows the program runs in; empty for the project's. */
    val folder: String,
    /** Build before the debugger starts: it debugs what the last build made. */
    val build: Boolean,
    /** Where every message of the debugger goes; empty for no log. */
    val log: String = "",
)

/**
 * A debug session with Xcode's debugger, LLDB, in macOS: "vmacmctl xcode-build" first where asked
 * for, then "vmacmctl xcode-dap", which speaks the Debug Adapter Protocol on its input and
 * output. This class knows the protocol; what it learns goes to its [Listener], which shows it
 * in the IDE.
 */
class MacDebugger(private val launch: DebugLaunch, private val listener: Listener) : DapClient.Handler {
    enum class Output { Program, ProgramError, Debugger, Error }

    /** The program stopped: where, why, and at which of the IDE's breakpoints where it was one. */
    class Stop(
        /** breakpoint, step, pause, exception, entry and what else the debugger names. */
        val reason: String,
        val description: String,
        val threads: List<DapThread>,
        val threadId: Int,
        /** The stopped thread's frames from the top; at least the first one, where the thread has any. */
        val frames: List<DapFrame>,
        /** The file and the 1-based line of the breakpoint that was hit, as the IDE set it. */
        val breakpoint: Pair<String, Int>?,
    )

    interface Listener {
        fun output(text: String, kind: Output)
        fun stopped(stop: Stop)
        fun resumed()

        /** Whether the debugger took a breakpoint ([line] is 1-based), with its reason where it did not. */
        fun breakpoint(path: String, line: Int, verified: Boolean, message: String)

        /** The session is over: the program ended, the debugger went away, or [stop] ended it. */
        fun ended(exitCode: Int)
    }

    /** One thread does the session's work in order, and may wait for the debugger's answers. */
    private val worker: ExecutorService = AppExecutorUtil.createBoundedApplicationPoolExecutor("Xcode Debugger of vMac-M", 1)

    /** The IDE's breakpoints by file, as the key of [MacProjectFinder.key] names files. */
    private val breakpoints = ConcurrentHashMap<String, Pair<String, List<DapBreakpoint>>>()

    /** The debugger's number of each breakpoint it took: file and line. */
    private val ids = ConcurrentHashMap<Int, Pair<String, Int>>()

    private val ending = AtomicBoolean()
    private val ended = AtomicBoolean()

    @Volatile
    private var client: DapClient? = null

    @Volatile
    private var tool: Process? = null

    @Volatile
    private var build: VmacProcessHandler? = null

    @Volatile
    private var capabilities = JsonObject()

    /** The debugger said it is ready for breakpoints, and got the ones known then. */
    @Volatile
    private var configured = false

    @Volatile
    private var exitCode = 0

    /** The breakpoint "Run to Cursor" set for one stop: file key and line. */
    @Volatile
    private var runTo: Pair<String, Int>? = null

    val canSetVariable: Boolean get() = capabilities.bool("supportsSetVariable")

    /** Does [work] on the session's thread, after what is already waiting there; nothing once the session is over. */
    private fun post(work: () -> Unit) {
        try {
            worker.execute(work)
        } catch (_: RejectedExecutionException) {
        }
    }

    /** Builds where asked for, then starts the debugger. It returns at once. */
    fun start() {
        post {
            try {
                if (launch.build && !build())
                    return@post finish(1)
                if (ending.get())
                    return@post finish(0)
                connect()
            } catch (e: ExecutionException) {
                listener.output((e.message ?: e.toString()) + "\n", Output.Error)
                finish(1)
            }
        }
    }

    /** "vmacmctl xcode-build" with its messages in the debugger's console; false where it failed or was stopped. */
    private fun build(): Boolean {
        val handler = VmacProcessHandler(Vmac.getInstance().commandLine(VmacCommands.build(launch.target)))
        handler.addProcessListener(object : ProcessListener {
            override fun onTextAvailable(event: ProcessEvent, outputType: Key<*>) {
                if (outputType != ProcessOutputTypes.SYSTEM)
                    listener.output(event.text, if (outputType == ProcessOutputTypes.STDERR) Output.ProgramError else Output.Debugger)
            }
        })
        build = handler
        handler.startNotify()
        handler.waitFor()
        build = null
        val code = handler.exitCode ?: 1
        if (code != 0 && !ending.get())
            listener.output("The build failed, so there is nothing new to debug.\n", Output.Error)
        return code == 0 && !ending.get()
    }

    /** Starts "vmacmctl xcode-dap" and the conversation with it. */
    private fun connect() {
        val process = try {
            Vmac.getInstance().commandLine(VmacCommands.dap(launch.target.vm, launch.target.window, launch.log)).createProcess()
        } catch (e: ExecutionException) {
            throw ExecutionException("Xcode's debugger did not start: ${e.message}", e)
        }
        tool = process
        // What vmacmctl says beside the protocol: the VM starts, Xcode waits for its license, the developer tools are off.
        val errors = Thread({
            try {
                process.errorStream.bufferedReader(Charsets.UTF_8).forEachLine { listener.output(it + "\n", Output.Error) }
            } catch (_: IOException) {
            }
        }, "vMac-M debugger errors")
        errors.isDaemon = true
        errors.start()
        val dap = DapClient(process.inputStream, process.outputStream, this)
        client = dap
        dap.start()
        dap.request("initialize", DapMessages.initialize()).whenComplete { body, error ->
            if (error != null)
                return@whenComplete fail(error)
            capabilities = body
            val name = launch.name
            dap.request("launch", DapMessages.launch(name, launch.target, launch.arguments, launch.environment, launch.folder)).whenComplete { _, failed ->
                if (failed != null)
                    fail(failed)
            }
        }
    }

    /** A request the session cannot go on without failed: says why, and ends. */
    private fun fail(error: Throwable) {
        if (ending.get())
            return
        val cause = if (error is FutureFailed || error is java.util.concurrent.CompletionException) error.cause ?: error else error
        listener.output((cause.message ?: cause.toString()) + "\n", Output.Error)
        post { finish(1) }
    }

    // ------------------------------------------------------------------ the debugger's events

    override fun event(event: String, body: JsonObject) {
        when (event) {
            "initialized" -> post { configure() }
            "stopped" -> post { stopped(body) }
            "continued" -> listener.resumed()
            "output" -> output(body)
            "exited" -> exitCode = body.int("exitCode")
            "terminated" -> post { finish(exitCode) }
            "breakpoint" -> body.obj("breakpoint")?.let { changed(it) }
        }
    }

    override fun closed() {
        post { finish(exitCode) }
    }

    /** The debugger is ready for the breakpoints: it gets every file's, then goes on to start the program. */
    private fun configure() {
        for ((path, list) in breakpoints.values.toList())
            send(path, list)
        configured = true
        try {
            request("setExceptionBreakpoints", DapMessages.setExceptionBreakpoints(emptyList())).get(Patience, TimeUnit.SECONDS)
        } catch (_: Exception) {
            // A debugger without exception breakpoints refuses the request, which changes nothing.
        }
        if (capabilities.bool("supportsConfigurationDoneRequest"))
            request("configurationDone", null).whenComplete { _, error ->
                if (error != null)
                    fail(error)
            }
    }

    private fun output(body: JsonObject) {
        val text = body.str("output") ?: return
        when (body.str("category") ?: "console") {
            "stdout" -> listener.output(text, Output.Program)
            "stderr" -> listener.output(text, Output.ProgramError)
            "telemetry" -> return
            else -> listener.output(text, Output.Debugger)
        }
    }

    private fun stopped(body: JsonObject) {
        if (ending.get())
            return
        try {
            val threads = DapMessages.threads(request("threads", null).get(Patience, TimeUnit.SECONDS))
            val threadId = body.field("threadId")?.let { body.int("threadId") } ?: threads.firstOrNull()?.id ?: 0
            val frames = DapMessages.frames(request("stackTrace", DapMessages.stackTrace(threadId, 0, 1)).get(Patience, TimeUnit.SECONDS))
            val hit = body.list("hitBreakpointIds").mapNotNull { it.text()?.toIntOrNull() }.firstNotNullOfOrNull { ids[it] }
                ?: frames.firstOrNull()?.takeIf { body.str("reason") == "breakpoint" && it.path.isNotEmpty() }?.let { top ->
                    breakpoints[fileKey(top.path)]?.takeIf { (_, list) -> list.any { it.line == top.line } }?.let { it.first to top.line }
                }
            // "Run to Cursor" is over with the first stop, wherever it is.
            val cursor = runTo
            if (cursor != null) {
                runTo = null
                breakpoints[cursor.first]?.let { send(it.first, it.second) } ?: send(cursor.first, emptyList())
            }
            val atCursor = cursor != null && frames.firstOrNull()?.let { fileKey(it.path) == cursor.first && it.line == cursor.second } == true
            listener.stopped(Stop(body.str("reason") ?: "pause", body.str("description") ?: body.str("text").orEmpty(), threads, threadId, frames, if (atCursor) null else hit))
        } catch (e: Exception) {
            if (!ending.get())
                listener.output("The debugger stopped the program but did not say where: ${reason(e)}\n", Output.Error)
        }
    }

    /** The debugger changed its mind about a breakpoint: it found the code for it as a library loaded, or lost it. */
    private fun changed(breakpoint: JsonObject) {
        val place = ids[breakpoint.int("id", -1)] ?: return
        listener.breakpoint(place.first, place.second, breakpoint.bool("verified"), breakpoint.str("message").orEmpty())
    }

    // ------------------------------------------------------------------ what the IDE asks for

    /** Sets the line breakpoints of a file, in place of the ones before; none takes them away. */
    fun setBreakpoints(path: String, list: List<DapBreakpoint>) {
        val key = fileKey(path)
        if (list.isEmpty()) breakpoints.remove(key) else breakpoints[key] = path to list
        if (configured)
            post { send(path, list) }
    }

    private fun send(path: String, list: List<DapBreakpoint>) {
        val dap = client ?: return
        val cursor = runTo?.takeIf { it.first == fileKey(path) }
        val all = if (cursor != null && list.none { it.line == cursor.second }) list + DapBreakpoint(cursor.second) else list
        try {
            val body = dap.request("setBreakpoints", DapMessages.setBreakpoints(path, all)).get(Patience, TimeUnit.SECONDS)
            ids.entries.removeIf { fileKey(it.value.first) == fileKey(path) }
            val states = DapMessages.breakpointStates(body)
            val answered = body.list("breakpoints")
            for ((i, b) in list.withIndex()) {
                val state = states.getOrNull(i) ?: continue
                (answered.getOrNull(i) as? JsonObject)?.field("id")?.text()?.toIntOrNull()?.let { ids[it] = path to b.line }
                listener.breakpoint(path, b.line, state.first, state.second)
            }
        } catch (e: Exception) {
            if (!ending.get())
                for (b in list)
                    listener.breakpoint(path, b.line, false, reason(e))
        }
    }

    fun resume(threadId: Int) = command("continue", threadId)

    fun stepOver(threadId: Int) = command("next", threadId)

    fun stepInto(threadId: Int) = command("stepIn", threadId)

    fun stepOut(threadId: Int) = command("stepOut", threadId)

    /** Stops the program where it is; [threadId] 0 takes the first thread. */
    fun pause(threadId: Int) {
        post {
            val id = if (threadId != 0) threadId else try {
                DapMessages.threads(request("threads", null).get(Patience, TimeUnit.SECONDS)).firstOrNull()?.id ?: 0
            } catch (_: Exception) {
                0
            }
            command("pause", id)
        }
    }

    /** Lets the program run until it reaches a line (1-based) of a file, or stops for another reason. */
    fun runTo(path: String, line: Int, threadId: Int) {
        post {
            runTo = fileKey(path) to line
            send(path, breakpoints[fileKey(path)]?.second ?: emptyList())
            command("continue", threadId)
        }
    }

    /** Sends a command for a thread after what is already waiting: breakpoints changed a moment ago reach the debugger first. */
    private fun command(name: String, threadId: Int) {
        post {
            request(name, DapMessages.thread(threadId)).whenComplete { _, error ->
                if (error != null && !ending.get())
                    listener.output("${reason(error)}\n", Output.Error)
            }
        }
    }

    fun frames(threadId: Int, start: Int, count: Int): CompletableFuture<List<DapFrame>> =
        request("stackTrace", DapMessages.stackTrace(threadId, start, count)).thenApply(DapMessages::frames)

    fun scopes(frameId: Int): CompletableFuture<List<DapScope>> = request("scopes", DapMessages.scopes(frameId)).thenApply(DapMessages::scopes)

    fun variables(reference: Int): CompletableFuture<List<DapVariable>> =
        request("variables", DapMessages.variables(reference)).thenApply(DapMessages::variables)

    fun evaluate(expression: String, frameId: Int?, context: String = "watch"): CompletableFuture<DapVariable> =
        request("evaluate", DapMessages.evaluate(expression, frameId, context)).thenApply { DapMessages.evaluated(expression, it) }

    /** Gives a variable a new value; the result is the value as the debugger now shows it. */
    fun setVariable(container: Int, name: String, value: String): CompletableFuture<String> =
        request("setVariable", DapMessages.setVariable(container, name, value)).thenApply { it.str("value").orEmpty() }

    private fun request(command: String, arguments: JsonObject?): CompletableFuture<JsonObject> =
        client?.request(command, arguments) ?: CompletableFuture.failedFuture(DapException("The debugger has ended."))

    // ------------------------------------------------------------------ the end

    /** Ends the session: the program in macOS ends with it. */
    fun stop() {
        if (!ending.compareAndSet(false, true))
            return
        build?.destroyProcess()
        // What waits for an answer of the debugger gives up: Stop ends the session now, however long the debugger takes.
        client?.abandon()
        post {
            val dap = client
            if (dap != null) {
                try {
                    dap.request("disconnect", DapMessages.disconnect(true)).get(DisconnectSeconds, TimeUnit.SECONDS)
                } catch (_: Exception) {
                }
                // vmacmctl ends what the session started in a simulator or on a device, then itself.
                try {
                    tool?.waitFor(DisconnectSeconds, TimeUnit.SECONDS)
                } catch (_: InterruptedException) {
                }
            }
            finish(exitCode)
        }
    }

    private fun finish(code: Int) {
        ending.set(true)
        if (!ended.compareAndSet(false, true))
            return
        client?.close()
        tool?.let { process ->
            if (process.isAlive) {
                process.toHandle().descendants().forEach { it.destroyForcibly() }
                process.destroyForcibly()
            }
        }
        listener.ended(code)
        worker.shutdown()
    }

    companion object {
        /** How long the debugger has for an answer, in seconds: it reads symbols from a device the first time. */
        const val Patience = 120L
        const val DisconnectSeconds = 5L

        fun fileKey(path: String): String = try {
            MacProjectFinder.key(Path.of(path))
        } catch (_: InvalidPathException) {
            path.lowercase()
        }

        /** Why a request failed, in the debugger's words. */
        fun reason(e: Throwable): String {
            val cause = if ((e is FutureFailed || e is java.util.concurrent.CompletionException) && e.cause != null) e.cause!! else e
            return when (cause) {
                is TimeoutException -> "The debugger did not answer."
                else -> cause.message ?: cause.toString()
            }
        }
    }
}
