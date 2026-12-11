// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.core

import com.google.gson.JsonArray
import com.google.gson.JsonObject
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.util.concurrent.CompletableFuture
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicInteger

/** What the debugger said of a request that failed, in its own words. */
class DapException(message: String) : Exception(message)

/**
 * The Debug Adapter Protocol with "vmacmctl xcode-dap", Xcode's debugger: requests with their
 * answers, and the debugger's events. Messages are JSON, each after a line that gives its length
 * in bytes (Content-Length: N) and an empty line.
 *
 * The IDEs bring a library for the protocol, but not all in a place a plugin may count on: Rider
 * 2026.3 keeps it in a module of its own, Android Studio 2026.2 beside the platform's classes. The
 * protocol is small enough to speak directly, which works in both.
 */
class DapClient(input: InputStream, private val output: OutputStream, private val handler: Handler, private val trace: ((String) -> Unit)? = null) {
    interface Handler {
        /** An event of the debugger: stopped, continued, output, terminated and the others, with its body. */
        fun event(event: String, body: JsonObject)

        /** The debugger closed the connection, or went away. */
        fun closed()
    }

    private val input = BufferedInputStream(input, 64 * 1024)
    private val seq = AtomicInteger()
    private val pending = ConcurrentHashMap<Int, CompletableFuture<JsonObject>>()
    private val writing = Any()

    @Volatile
    private var over = false

    /** Starts reading what the debugger sends. */
    fun start() {
        val reader = Thread({ read() }, "vMac-M debugger messages")
        reader.isDaemon = true
        reader.start()
    }

    /** Sends a request; the result completes with the body of the answer, or fails with a [DapException]. */
    fun request(command: String, arguments: JsonObject? = null): CompletableFuture<JsonObject> {
        val result = CompletableFuture<JsonObject>()
        val id = seq.incrementAndGet()
        val message = JsonObject()
        message.addProperty("seq", id)
        message.addProperty("type", "request")
        message.addProperty("command", command)
        if (arguments != null)
            message.add("arguments", arguments)
        pending[id] = result
        if (over || !write(message)) {
            pending.remove(id)
            result.completeExceptionally(DapException("The debugger has ended."))
        }
        return result
    }

    /**
     * Fails the requests that still wait for an answer, and keeps the connection. What waits for a
     * debugger that answers no more goes on at once, and a last request can still ask it to end.
     */
    fun abandon() {
        for (id in pending.keys.toList())
            pending.remove(id)?.completeExceptionally(DapException("The debugger did not answer."))
    }

    /** Ends the connection from this side; requests still waiting fail. */
    fun close() {
        finish()
        try {
            output.close()
        } catch (_: IOException) {
        }
    }

    private fun write(message: JsonObject): Boolean {
        val text = message.toString()
        trace?.invoke("-> $text")
        val body = text.toByteArray(Charsets.UTF_8)
        return try {
            synchronized(writing) {
                output.write("Content-Length: ${body.size}\r\n\r\n".toByteArray(Charsets.US_ASCII))
                output.write(body)
                output.flush()
            }
            true
        } catch (_: IOException) {
            false
        }
    }

    private fun read() {
        try {
            while (!over) {
                val text = readMessage() ?: break
                trace?.invoke("<- $text")
                val message = Json.parse(text) as? JsonObject ?: continue
                when (message.str("type")) {
                    "response" -> answer(message)
                    "event" -> handler.event(message.str("event").orEmpty(), message.obj("body") ?: JsonObject())
                    "request" -> refuse(message)
                }
            }
        } catch (_: IOException) {
        } finally {
            if (finish())
                handler.closed()
        }
    }

    /** The next message's JSON, or null at the end of the stream. */
    private fun readMessage(): String? {
        var length = -1
        while (true) {
            val line = readLine() ?: return null
            if (line.isEmpty()) {
                if (length >= 0)
                    break
                continue
            }
            val colon = line.indexOf(':')
            if (colon > 0 && line.substring(0, colon).trim().equals("Content-Length", ignoreCase = true))
                length = line.substring(colon + 1).trim().toIntOrNull() ?: -1
        }
        val body = ByteArray(length)
        var done = 0
        while (done < length) {
            val n = input.read(body, done, length - done)
            if (n < 0)
                return null
            done += n
        }
        return String(body, Charsets.UTF_8)
    }

    private fun readLine(): String? {
        val bytes = ByteArrayOutputStream(64)
        while (true) {
            val b = input.read()
            if (b < 0)
                return if (bytes.size() == 0) null else bytes.toString(Charsets.US_ASCII)
            if (b == '\n'.code)
                return bytes.toString(Charsets.US_ASCII).trimEnd('\r')
            bytes.write(b)
        }
    }

    private fun answer(message: JsonObject) {
        val result = pending.remove(message.int("request_seq", -1)) ?: return
        if (message.bool("success", true)) {
            result.complete(message.obj("body") ?: JsonObject())
            return
        }
        result.completeExceptionally(DapException(DapMessages.errorText(message)))
    }

    /** The debugger asks the editor for something, such as a terminal: programs run in macOS, so there is none to give. */
    private fun refuse(request: JsonObject) {
        val response = JsonObject()
        response.addProperty("seq", seq.incrementAndGet())
        response.addProperty("type", "response")
        response.addProperty("request_seq", request.int("seq"))
        response.addProperty("command", request.str("command").orEmpty())
        response.addProperty("success", false)
        response.addProperty("message", "notSupported")
        write(response)
    }

    /** Marks the end once; says whether this call did it. */
    private fun finish(): Boolean {
        synchronized(writing) {
            if (over)
                return false
            over = true
        }
        val waiting = pending.values.toList()
        pending.clear()
        for (w in waiting)
            w.completeExceptionally(DapException("The debugger has ended."))
        return true
    }
}

/** A line breakpoint as the debugger takes it. */
data class DapBreakpoint(
    /** 1-based. */
    val line: Int,
    /** An expression in the program's language; the debugger stops where it is true. Empty: always. */
    val condition: String = "",
    /** A text to print instead of stopping; {expression} in it is evaluated. Empty: stop. */
    val logMessage: String = "",
)

data class DapThread(val id: Int, val name: String)

data class DapFrame(
    val id: Int,
    val name: String,
    /** The source file of Windows; empty where the frame has none (code of the system). */
    val path: String,
    /** 1-based; 0 where the frame has no source. */
    val line: Int,
    val column: Int,
    /** normal, label or subtle: subtle is code the person did not write. */
    val hint: String,
)

data class DapScope(val name: String, val variablesReference: Int, val expensive: Boolean)

data class DapVariable(
    val name: String,
    val value: String,
    val type: String,
    /** Above 0: the variable has parts, which a variables request with this number lists. */
    val variablesReference: Int,
    /** The expression that names it, for a watch; empty where the debugger gives none. */
    val evaluateName: String,
)

/** The requests of the protocol the plugin sends, and what it reads from the answers. */
object DapMessages {
    fun initialize(): JsonObject {
        val a = JsonObject()
        a.addProperty("clientID", "vmac-m-jetbrains")
        a.addProperty("clientName", "vMac-M for JetBrains IDEs")
        a.addProperty("adapterID", "vmac-m")
        a.addProperty("locale", "en-US")
        a.addProperty("pathFormat", "path")
        a.addProperty("linesStartAt1", true)
        a.addProperty("columnsStartAt1", true)
        a.addProperty("supportsVariableType", true)
        a.addProperty("supportsVariablePaging", false)
        a.addProperty("supportsRunInTerminalRequest", false)
        a.addProperty("supportsStartDebuggingRequest", false)
        a.addProperty("supportsMemoryReferences", false)
        a.addProperty("supportsProgressReporting", false)
        a.addProperty("supportsInvalidatedEvent", false)
        return a
    }

    /**
     * The launch request with vMac-M's own fields, as its debug adapter reads them
     * (tools\VMacM.Core\Xcode\DebugAdapter.cs): the project of Windows and what the build was for,
     * and the program's arguments, environment and folder.
     */
    fun launch(name: String, target: MacTarget, arguments: List<String>, environment: Map<String, String>, folder: String): JsonObject {
        val a = JsonObject()
        a.addProperty("type", "vmac-m")
        a.addProperty("request", "launch")
        a.addProperty("name", name)
        a.addProperty("project", target.project)
        if (target.scheme.isNotBlank())
            a.addProperty("scheme", target.scheme.trim())
        a.addProperty("configuration", target.configuration.trim().ifEmpty { "Debug" })
        a.addProperty("destination", target.destination.trim().ifEmpty { Destinations.Mac })
        val args = JsonArray()
        arguments.forEach { args.add(it) }
        a.add("args", args)
        val env = JsonObject()
        environment.forEach { (k, v) -> env.addProperty(k, v) }
        a.add("env", env)
        if (folder.isNotBlank())
            a.addProperty("cwd", folder.trim())
        a.addProperty("stopOnEntry", false)
        return a
    }

    /** All line breakpoints of one source file: the debugger replaces what it had for the file. */
    fun setBreakpoints(path: String, breakpoints: List<DapBreakpoint>): JsonObject {
        val a = JsonObject()
        val source = JsonObject()
        source.addProperty("name", path.substringAfterLast('\\').substringAfterLast('/'))
        source.addProperty("path", path)
        a.add("source", source)
        val list = JsonArray()
        val lines = JsonArray()
        for (b in breakpoints) {
            val o = JsonObject()
            o.addProperty("line", b.line)
            if (b.condition.isNotBlank())
                o.addProperty("condition", b.condition)
            if (b.logMessage.isNotBlank())
                o.addProperty("logMessage", b.logMessage)
            list.add(o)
            lines.add(b.line)
        }
        a.add("breakpoints", list)
        a.add("lines", lines)
        a.addProperty("sourceModified", false)
        return a
    }

    fun setExceptionBreakpoints(filters: List<String>): JsonObject {
        val a = JsonObject()
        val list = JsonArray()
        filters.forEach { list.add(it) }
        a.add("filters", list)
        return a
    }

    fun thread(threadId: Int): JsonObject = JsonObject().apply { addProperty("threadId", threadId) }

    fun stackTrace(threadId: Int, start: Int, levels: Int): JsonObject = JsonObject().apply {
        addProperty("threadId", threadId)
        addProperty("startFrame", start)
        addProperty("levels", levels)
    }

    fun scopes(frameId: Int): JsonObject = JsonObject().apply { addProperty("frameId", frameId) }

    fun variables(reference: Int): JsonObject = JsonObject().apply { addProperty("variablesReference", reference) }

    /** [context] is watch, hover or repl, which tells the debugger how to take the expression. */
    fun evaluate(expression: String, frameId: Int?, context: String): JsonObject = JsonObject().apply {
        addProperty("expression", expression)
        if (frameId != null)
            addProperty("frameId", frameId)
        addProperty("context", context)
    }

    fun setVariable(container: Int, name: String, value: String): JsonObject = JsonObject().apply {
        addProperty("variablesReference", container)
        addProperty("name", name)
        addProperty("value", value)
    }

    fun disconnect(terminate: Boolean): JsonObject = JsonObject().apply { addProperty("terminateDebuggee", terminate) }

    fun threads(body: JsonObject): List<DapThread> = body.list("threads").filterIsInstance<JsonObject>().map {
        DapThread(it.int("id"), it.str("name").orEmpty())
    }

    fun frames(body: JsonObject): List<DapFrame> = body.list("stackFrames").filterIsInstance<JsonObject>().map {
        val source = it.obj("source")
        DapFrame(it.int("id"), it.str("name").orEmpty(), source?.str("path").orEmpty(), it.int("line"), it.int("column"), it.str("presentationHint") ?: "normal")
    }

    /** How many frames the thread has, where the debugger says it; else -1. */
    fun totalFrames(body: JsonObject): Int = body.int("totalFrames", -1)

    fun scopes(body: JsonObject): List<DapScope> = body.list("scopes").filterIsInstance<JsonObject>().map {
        DapScope(it.str("name").orEmpty(), it.int("variablesReference"), it.bool("expensive"))
    }

    fun variables(body: JsonObject): List<DapVariable> = body.list("variables").filterIsInstance<JsonObject>().map(::variable)

    fun variable(o: JsonObject): DapVariable =
        DapVariable(o.str("name").orEmpty(), o.str("value").orEmpty(), o.str("type").orEmpty(), o.int("variablesReference"), o.str("evaluateName").orEmpty())

    /** The answer of an evaluate request as a variable named [name]. */
    fun evaluated(name: String, body: JsonObject): DapVariable =
        DapVariable(name, body.str("result").orEmpty(), body.str("type").orEmpty(), body.int("variablesReference"), name)

    /** The breakpoints of a setBreakpoints answer, in the order they were sent: verified or not, with the debugger's reason. */
    fun breakpointStates(body: JsonObject): List<Pair<Boolean, String>> = body.list("breakpoints").filterIsInstance<JsonObject>().map {
        it.bool("verified") to it.str("message").orEmpty()
    }

    /** Why a request failed: the debugger's message for the person, with its {variables} filled in. */
    fun errorText(response: JsonObject): String {
        val error = response.obj("body")?.obj("error")
        var text = error?.str("format")
        if (text != null) {
            val variables = error?.obj("variables")
            if (variables != null)
                for ((key, value) in variables.entrySet())
                    text = text!!.replace("{$key}", value.text().orEmpty())
        }
        return text?.ifBlank { null } ?: response.str("message")?.ifBlank { null } ?: "The debugger refused ${response.str("command") ?: "a request"}."
    }
}
