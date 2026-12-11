// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.debug

import com.intellij.execution.ExecutionException
import com.intellij.execution.configurations.RunProfile
import com.intellij.execution.configurations.RunProfileState
import com.intellij.execution.configurations.RunnerSettings
import com.intellij.execution.executors.DefaultDebugExecutor
import com.intellij.execution.filters.TextConsoleBuilderFactory
import com.intellij.execution.process.ProcessHandler
import com.intellij.execution.process.ProcessOutputTypes
import com.intellij.execution.runners.AsyncProgramRunner
import com.intellij.execution.runners.ExecutionEnvironment
import com.intellij.execution.ui.ExecutionConsole
import com.intellij.execution.ui.RunContentDescriptor
import com.intellij.icons.AllIcons
import com.intellij.openapi.editor.Document
import com.intellij.openapi.editor.EditorFactory
import com.intellij.openapi.fileTypes.FileType
import com.intellij.openapi.fileTypes.PlainTextFileType
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.MessageType
import com.intellij.openapi.util.TextRange
import com.intellij.openapi.vfs.LocalFileSystem
import com.intellij.openapi.vfs.VfsUtilCore
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.psi.PsiDocumentManager
import com.intellij.psi.PsiFileFactory
import com.intellij.ui.ColoredTextContainer
import com.intellij.ui.SimpleTextAttributes
import com.intellij.util.LocalTimeCounter
import com.intellij.util.concurrency.AppExecutorUtil
import com.intellij.xdebugger.XDebugProcess
import com.intellij.xdebugger.XDebugProcessStarter
import com.intellij.xdebugger.XDebugSession
import com.intellij.xdebugger.XDebuggerManager
import com.intellij.xdebugger.XDebuggerUtil
import com.intellij.xdebugger.XExpression
import com.intellij.xdebugger.XSourcePosition
import com.intellij.xdebugger.breakpoints.XBreakpointHandler
import com.intellij.xdebugger.breakpoints.XBreakpointProperties
import com.intellij.xdebugger.breakpoints.XLineBreakpoint
import com.intellij.xdebugger.breakpoints.XLineBreakpointType
import com.intellij.xdebugger.evaluation.EvaluationMode
import com.intellij.xdebugger.evaluation.ExpressionInfo
import com.intellij.xdebugger.evaluation.XDebuggerEditorsProvider
import com.intellij.xdebugger.evaluation.XDebuggerEvaluator
import com.intellij.xdebugger.frame.XCompositeNode
import com.intellij.xdebugger.frame.XExecutionStack
import com.intellij.xdebugger.frame.XNamedValue
import com.intellij.xdebugger.frame.XStackFrame
import com.intellij.xdebugger.frame.XSuspendContext
import com.intellij.xdebugger.frame.XValueChildrenList
import com.intellij.xdebugger.frame.XValueGroup
import com.intellij.xdebugger.frame.XValueModifier
import com.intellij.xdebugger.frame.XValueNode
import com.intellij.xdebugger.frame.XValuePlace
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.core.DapBreakpoint
import com.svengdk.vmacm.core.DapFrame
import com.svengdk.vmacm.core.DapScope
import com.svengdk.vmacm.core.DapThread
import com.svengdk.vmacm.core.DapVariable
import com.svengdk.vmacm.core.Expressions
import com.svengdk.vmacm.project.MacWorkspace
import com.svengdk.vmacm.run.MacMessageFilter
import com.svengdk.vmacm.run.VmacRunConfiguration
import com.svengdk.vmacm.run.VmacRunState
import com.svengdk.vmacm.run.VmacRunner
import com.svengdk.vmacm.settings.VmacSettings
import org.jetbrains.concurrency.Promise
import java.io.OutputStream
import java.util.concurrent.CompletableFuture
import java.util.concurrent.TimeUnit

/** Debug: builds the project of a vMac-M run configuration and starts it under Xcode's debugger in macOS. */
class VmacDebugRunner : AsyncProgramRunner<RunnerSettings>() {
    override fun getRunnerId(): String = "VMacMDebugRunner"

    override fun canRun(executorId: String, profile: RunProfile): Boolean =
        executorId == DefaultDebugExecutor.EXECUTOR_ID && profile is VmacRunConfiguration && !profile.isTests && Vmac.isSupported

    override fun execute(environment: ExecutionEnvironment, state: RunProfileState): Promise<RunContentDescriptor?> {
        val configuration = environment.runProfile as VmacRunConfiguration
        return VmacRunner.start(environment, state) {
            val target = configuration.target() ?: throw ExecutionException(VmacRunState.noProject(configuration))
            val log = if (VmacSettings.getInstance().state.debugAdapterLog) VmacSettings.debugAdapterLogFile.toString() else ""
            val launch = DebugLaunch(configuration.name, target, configuration.argumentList, configuration.environment, VmacRunState.workingFolder(configuration),
                configuration.buildFirst, log)
            XDebuggerManager.getInstance(environment.project).newSessionBuilder(object : XDebugProcessStarter() {
                override fun start(session: XDebugSession): XDebugProcess = VmacDebugProcess(session, launch)
            }).environment(environment).startSession().runContentDescriptor
        }
    }
}

/**
 * Line breakpoints in Swift, Objective-C, C and C++ files for Xcode's debugger. Swift files take
 * them anywhere; the C family only in the folder of a project of the Mac, so that the IDE's own
 * C and C++ debugger keeps its breakpoints everywhere else.
 */
class MacLineBreakpointType : XLineBreakpointType<XBreakpointProperties<*>>("vmacm-line", "Swift and Objective-C Line Breakpoints") {
    override fun createBreakpointProperties(file: VirtualFile, line: Int): XBreakpointProperties<*>? = null

    override fun canPutAt(file: VirtualFile, line: Int, project: Project): Boolean {
        if (!Vmac.isSupported || !file.isInLocalFileSystem)
            return false
        val ext = file.extension?.lowercase() ?: return false
        if (ext == "swift")
            return true
        return ext in MacWorkspace.SourceExtensions && MacWorkspace.getInstance(project).projectOf(file) != null
    }

    /** In a project of the Mac, these breakpoints come before those of the IDE's own C and C++ debugger. */
    override fun getPriority(): Int = 100

    override fun getEditorsProvider(breakpoint: XLineBreakpoint<XBreakpointProperties<*>>, project: Project): XDebuggerEditorsProvider = MacEditorsProvider
}

/** Conditions, watches and the Evaluate dialog take plain text: Xcode's debugger reads it in the language of the frame. */
object MacEditorsProvider : XDebuggerEditorsProvider() {
    override fun getFileType(): FileType = PlainTextFileType.INSTANCE

    override fun createDocument(project: Project, expression: XExpression, sourcePosition: XSourcePosition?, mode: EvaluationMode): Document {
        val file = PsiFileFactory.getInstance(project)
            .createFileFromText("expression.txt", PlainTextFileType.INSTANCE, expression.expression, LocalTimeCounter.currentTime(), true)
        return PsiDocumentManager.getInstance(project).getDocument(file) ?: EditorFactory.getInstance().createDocument(expression.expression)
    }
}

/**
 * Xcode's debugger in the IDE's Debug window: the session [MacDebugger] runs, shown with the
 * IDE's own frames, variables, watches and breakpoints.
 */
class VmacDebugProcess(session: XDebugSession, launch: DebugLaunch) : XDebugProcess(session), MacDebugger.Listener {
    val debugger = MacDebugger(launch, this)
    private val handler = SessionHandler()
    private val breakpointHandler = Breakpoints()

    /** The IDE's breakpoints of each file. */
    private val known = HashMap<String, MutableList<XLineBreakpoint<XBreakpointProperties<*>>>>()

    @Volatile
    private var stoppedThread = 0

    override fun getBreakpointHandlers(): Array<XBreakpointHandler<*>> = arrayOf(breakpointHandler)

    override fun getEditorsProvider(): XDebuggerEditorsProvider = MacEditorsProvider

    override fun doGetProcessHandler(): ProcessHandler = handler

    override fun createConsole(): ExecutionConsole {
        val builder = TextConsoleBuilderFactory.getInstance().createBuilder(session.project)
        builder.addFilter(MacMessageFilter())
        val console = builder.console
        console.attachToProcess(handler)
        return console
    }

    override fun sessionInitialized() = debugger.start()

    override fun checkCanInitBreakpoints(): Boolean = true

    private fun threadOf(context: XSuspendContext?): Int = (context?.activeExecutionStack as? MacExecutionStack)?.thread?.id ?: stoppedThread

    override fun startPausing() = debugger.pause(0)

    override fun startStepOver(context: XSuspendContext?) = debugger.stepOver(threadOf(context))

    override fun startStepInto(context: XSuspendContext?) = debugger.stepInto(threadOf(context))

    override fun startStepOut(context: XSuspendContext?) = debugger.stepOut(threadOf(context))

    override fun resume(context: XSuspendContext?) = debugger.resume(threadOf(context))

    override fun runToPosition(position: XSourcePosition, context: XSuspendContext?) =
        debugger.runTo(windowsPath(position.file.path), position.line + 1, threadOf(context))

    override fun stop() = debugger.stop()

    // ------------------------------------------------------------------ what the debugger says

    override fun output(text: String, kind: MacDebugger.Output) {
        handler.notifyTextAvailable(text, when (kind) {
            MacDebugger.Output.Program -> ProcessOutputTypes.STDOUT
            MacDebugger.Output.Debugger -> ProcessOutputTypes.SYSTEM
            MacDebugger.Output.ProgramError, MacDebugger.Output.Error -> ProcessOutputTypes.STDERR
        })
    }

    override fun stopped(stop: MacDebugger.Stop) {
        stoppedThread = stop.threadId
        val context = MacSuspendContext(this, stop)
        val hit = stop.breakpoint?.let { (path, line) -> find(path, line) }
        if (hit == null) {
            session.positionReached(context)
            if (stop.reason == "exception" && stop.description.isNotBlank())
                session.reportMessage(stop.description, MessageType.WARNING)
            return
        }
        // A breakpoint that logs an expression: the debugger evaluates it here, the IDE prints it.
        val logged = hit.logExpressionObject?.expression?.takeIf { it.isNotBlank() }?.let { expression ->
            try {
                debugger.evaluate(expression, stop.frames.firstOrNull()?.id).get(30, TimeUnit.SECONDS).value
            } catch (e: Exception) {
                MacDebugger.reason(e)
            }
        }
        // The IDE says whether this breakpoint stops the program: one that only logs lets it run on.
        if (!session.breakpointReached(hit, logged, context))
            debugger.resume(stop.threadId)
    }

    override fun resumed() = session.sessionResumed()

    override fun breakpoint(path: String, line: Int, verified: Boolean, message: String) {
        val b = find(path, line) ?: return
        if (verified) session.setBreakpointVerified(b)
        else session.setBreakpointInvalid(b, message.ifBlank { "Xcode's debugger has no code for this line yet." })
    }

    override fun ended(exitCode: Int) = handler.ended(exitCode)

    // ------------------------------------------------------------------ breakpoints

    private fun find(path: String, line: Int): XLineBreakpoint<XBreakpointProperties<*>>? = synchronized(known) {
        known[MacDebugger.fileKey(path)]?.firstOrNull { it.line + 1 == line }
    }

    private fun update(b: XLineBreakpoint<XBreakpointProperties<*>>, add: Boolean) {
        val path = windowsPath(VfsUtilCore.urlToPath(b.fileUrl))
        val list = synchronized(known) {
            val list = known.getOrPut(MacDebugger.fileKey(path)) { ArrayList() }
            list.remove(b)
            if (add)
                list.add(b)
            list.toList()
        }
        debugger.setBreakpoints(path, list.map { DapBreakpoint(it.line + 1, it.conditionExpression?.expression.orEmpty()) })
    }

    private inner class Breakpoints : XBreakpointHandler<XLineBreakpoint<XBreakpointProperties<*>>>(MacLineBreakpointType::class.java) {
        override fun registerBreakpoint(breakpoint: XLineBreakpoint<XBreakpointProperties<*>>) = update(breakpoint, true)

        override fun unregisterBreakpoint(breakpoint: XLineBreakpoint<XBreakpointProperties<*>>, temporary: Boolean) = update(breakpoint, false)
    }

    /** The session as a process of the IDE: its console shows the program's output, and Stop ends the session. */
    private inner class SessionHandler : ProcessHandler() {
        override fun destroyProcessImpl() = debugger.stop()

        override fun detachProcessImpl() = debugger.stop()

        override fun detachIsDefault(): Boolean = false

        override fun getProcessInput(): OutputStream? = null

        fun ended(exitCode: Int) = notifyProcessTerminated(exitCode)
    }

    companion object {
        /** A path as the IDE writes it (C:/Projects/App/File.swift) as Windows and vmacmctl write it. */
        fun windowsPath(path: String): String = path.replace('/', '\\')
    }
}

/** Hands a result of the debugger to [action] off the thread that reads the debugger's messages. */
internal fun <T> CompletableFuture<T>.then(action: (T?, Throwable?) -> Unit) {
    whenCompleteAsync({ value, error -> action(value, error) }, AppExecutorUtil.getAppExecutorService())
}

/** The program where it stopped: its threads, the stopped one first in line. */
class MacSuspendContext(process: VmacDebugProcess, stop: MacDebugger.Stop) : XSuspendContext() {
    private val stacks = stop.threads.map { MacExecutionStack(process, it, if (it.id == stop.threadId) stop.frames else emptyList()) }
    private val active = stacks.firstOrNull { it.thread.id == stop.threadId } ?: stacks.firstOrNull()

    override fun getActiveExecutionStack(): XExecutionStack? = active

    override fun getExecutionStacks(): Array<XExecutionStack> = stacks.toTypedArray()
}

/** A thread and its frames, which the debugger lists as the Debug window asks for them. */
class MacExecutionStack(private val process: VmacDebugProcess, val thread: DapThread, first: List<DapFrame>) :
    XExecutionStack(thread.name.ifBlank { "Thread ${thread.id}" }) {

    private val top: MacStackFrame? = first.firstOrNull()?.let { MacStackFrame(process, it) }

    override fun getTopFrame(): XStackFrame? = top

    override fun computeStackFrames(firstFrameIndex: Int, container: XStackFrameContainer) {
        process.debugger.frames(thread.id, firstFrameIndex, MaxFrames).then { frames, error ->
            if (error != null || frames == null) container.errorOccurred(MacDebugger.reason(error ?: IllegalStateException("The debugger listed no frames.")))
            else container.addStackFrames(frames.map { MacStackFrame(process, it) }, true)
        }
    }

    companion object {
        /** A stack deeper than this is a recursion without end, which nobody reads frame by frame. */
        const val MaxFrames = 500
    }
}

/** A frame of the call stack: its place in a source file of Windows, and its variables. */
class MacStackFrame(private val process: VmacDebugProcess, private val frame: DapFrame) : XStackFrame() {
    // The frame is made off the UI thread, where the file may still be unknown to the IDE.
    private val position: XSourcePosition? = frame.path.takeIf { it.isNotEmpty() && frame.line > 0 }?.let { path ->
        LocalFileSystem.getInstance().refreshAndFindFileByPath(path.replace('\\', '/'))?.let {
            XDebuggerUtil.getInstance().createPosition(it, frame.line - 1, maxOf(frame.column - 1, 0))
        }
    }

    override fun getEqualityObject(): Any = frame.name

    override fun getSourcePosition(): XSourcePosition? = position

    override fun getEvaluator(): XDebuggerEvaluator = MacEvaluator(process, frame.id)

    override fun customizePresentation(component: ColoredTextContainer) {
        val file = position?.file
        if (file == null) {
            // Code of the system or of a library, without a source file here
            component.append(frame.name, SimpleTextAttributes.GRAYED_ATTRIBUTES)
            component.setIcon(AllIcons.Debugger.Frame)
            return
        }
        component.append(frame.name, SimpleTextAttributes.REGULAR_ATTRIBUTES)
        component.append(" (${file.name}:${frame.line})", SimpleTextAttributes.GRAYED_ATTRIBUTES)
        component.setIcon(AllIcons.Debugger.Frame)
    }

    /** The debugger's first list for a frame, its locals, stands in the Variables view itself; its other lists (globals, registers) are groups below. */
    override fun computeChildren(node: XCompositeNode) {
        process.debugger.scopes(frame.id).then { lists, error ->
            if (error != null || lists == null)
                return@then node.setErrorMessage(MacDebugger.reason(error ?: IllegalStateException(NoVariables)))
            val locals = lists.firstOrNull() ?: return@then node.addChildren(XValueChildrenList.EMPTY, true)
            process.debugger.variables(locals.variablesReference).then { variables, failed ->
                if (failed != null || variables == null)
                    return@then node.setErrorMessage(MacDebugger.reason(failed ?: IllegalStateException(NoVariables)))
                val children = XValueChildrenList(variables.size)
                variables.forEach { children.add(MacValue(process, it, locals.variablesReference)) }
                lists.drop(1).forEach { children.addBottomGroup(VariablesGroup(process, it)) }
                node.addChildren(children, true)
            }
        }
    }
}

/** One of the debugger's further lists of variables for a frame, under its name. */
private class VariablesGroup(private val process: VmacDebugProcess, private val list: DapScope) : XValueGroup(list.name) {
    override fun computeChildren(node: XCompositeNode) = MacValue.list(process, node, list.variablesReference)
}

private const val NoVariables = "The debugger listed no variables."

/** A variable or the result of an expression, with its parts where it has some. */
class MacValue(
    private val process: VmacDebugProcess,
    private val variable: DapVariable,
    /** The number of the list the variable is in, which a change of its value names; null for a result. */
    private val container: Int?,
) : XNamedValue(variable.name.ifEmpty { "result" }) {

    override fun computePresentation(node: XValueNode, place: XValuePlace) {
        val composite = variable.variablesReference > 0
        node.setPresentation(if (composite) AllIcons.Debugger.Value else AllIcons.Nodes.Variable, variable.type.ifBlank { null }, variable.value, composite)
    }

    override fun computeChildren(node: XCompositeNode) {
        if (variable.variablesReference > 0) list(process, node, variable.variablesReference)
        else node.addChildren(XValueChildrenList.EMPTY, true)
    }

    override fun getEvaluationExpression(): String? = variable.evaluateName.ifBlank { null }

    override fun getModifier(): XValueModifier? {
        val list = container ?: return null
        if (!process.debugger.canSetVariable)
            return null
        return object : XValueModifier() {
            override fun setValue(expression: XExpression, callback: XModificationCallback) {
                process.debugger.setVariable(list, variable.name, expression.expression).then { _, error ->
                    if (error != null) callback.errorOccurred(MacDebugger.reason(error)) else callback.valueModified()
                }
            }

            override fun getInitialValueEditorText(): String = variable.value
        }
    }

    companion object {
        /** Lists the variables of a list of the debugger under [node], a hundred at a time. */
        fun list(process: VmacDebugProcess, node: XCompositeNode, reference: Int) {
            process.debugger.variables(reference).then { variables, error ->
                if (error != null || variables == null) node.setErrorMessage(MacDebugger.reason(error ?: IllegalStateException(NoVariables)))
                else add(process, node, variables, reference, 0)
            }
        }

        private fun add(process: VmacDebugProcess, node: XCompositeNode, variables: List<DapVariable>, reference: Int, from: Int) {
            val end = minOf(variables.size, from + XCompositeNode.MAX_CHILDREN_TO_SHOW)
            val children = XValueChildrenList(end - from)
            for (i in from until end)
                children.add(MacValue(process, variables[i], reference))
            node.addChildren(children, end == variables.size)
            if (end < variables.size)
                node.tooManyChildren(variables.size - end) { add(process, node, variables, reference, end) }
        }
    }
}

/** Evaluates expressions in a frame: watches, the Evaluate dialog, and the value under the mouse. */
class MacEvaluator(private val process: VmacDebugProcess, private val frameId: Int) : XDebuggerEvaluator() {
    override fun evaluate(expression: String, callback: XEvaluationCallback, expressionPosition: XSourcePosition?) {
        process.debugger.evaluate(expression, frameId).then { value, error ->
            if (error != null || value == null) callback.errorOccurred(MacDebugger.reason(error ?: IllegalStateException("The debugger gave no value.")))
            else callback.evaluated(MacValue(process, value, null))
        }
    }

    override fun getExpressionInfoAtOffset(project: Project, document: Document, offset: Int, sideEffectsAllowed: Boolean): ExpressionInfo? {
        val range = Expressions.rangeAt(document.charsSequence, offset) ?: return null
        return ExpressionInfo(TextRange(range.first, range.last + 1))
    }
}
