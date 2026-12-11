// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.run

import com.intellij.execution.ExecutionException
import com.intellij.execution.ExecutionManager
import com.intellij.execution.Executor
import com.intellij.execution.configurations.CommandLineState
import com.intellij.execution.configurations.RunProfile
import com.intellij.execution.configurations.RunProfileState
import com.intellij.execution.configurations.RunnerSettings
import com.intellij.execution.executors.DefaultRunExecutor
import com.intellij.execution.process.ProcessEvent
import com.intellij.execution.process.ProcessHandler
import com.intellij.execution.process.ProcessListener
import com.intellij.execution.process.ProcessTerminatedListener
import com.intellij.execution.runners.AsyncProgramRunner
import com.intellij.execution.runners.ExecutionEnvironment
import com.intellij.execution.runners.ExecutionEnvironmentBuilder
import com.intellij.execution.runners.executeState
import com.intellij.execution.ui.RunContentDescriptor
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.fileEditor.FileDocumentManager
import com.intellij.openapi.project.Project
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.VmacIcons
import com.svengdk.vmacm.VmacMissingException
import com.svengdk.vmacm.VmacNotifications
import com.svengdk.vmacm.core.VmacCommands
import com.svengdk.vmacm.project.MacWorkspace
import org.jetbrains.concurrency.AsyncPromise
import org.jetbrains.concurrency.Promise
import java.nio.file.InvalidPathException
import java.nio.file.Path
import javax.swing.Icon

/** A state that has work to do off the UI thread before its process starts. */
interface PreparedState {
    fun prepare()
}

/** A run of vmacmctl in a console of the Run window, with the places it names as links. */
abstract class VmacCommandState(environment: ExecutionEnvironment) : CommandLineState(environment) {
    init {
        addConsoleFilters(MacMessageFilter())
    }

    /** vmacmctl's arguments; it throws where the configuration names nothing to work on. */
    @Throws(ExecutionException::class)
    protected abstract fun arguments(): List<String>

    /** What to do when vmacmctl ended, on a background thread. */
    protected open fun finished(handler: VmacProcessHandler, exitCode: Int) {
    }

    override fun startProcess(): ProcessHandler {
        val project = environment.project
        val handler = VmacProcessHandler(Vmac.getInstance().commandLine(arguments()))
        ProcessTerminatedListener.attach(handler)
        handler.addProcessListener(object : ProcessListener {
            override fun processTerminated(event: ProcessEvent) {
                if (event.exitCode != 0 && handler.saysDeveloperToolsOff)
                    VmacNotifications.developerToolsOff(project)
                finished(handler, event.exitCode)
            }
        })
        return handler
    }
}

/** Run: "vmacmctl xcode-run", which builds the project and starts what it built, with its input and output in the console. */
class VmacRunState(environment: ExecutionEnvironment, private val configuration: VmacRunConfiguration) : VmacCommandState(environment) {
    override fun arguments(): List<String> {
        val target = configuration.target() ?: throw ExecutionException(noProject(configuration))
        return VmacCommands.run(target, configuration.buildFirst, configuration.environment, workingFolder(configuration), configuration.argumentList)
    }

    companion object {
        fun noProject(configuration: VmacRunConfiguration): String =
            if (configuration.macProject.isBlank()) "This folder has no project of the Mac to run: an Xcode project, an Xcode workspace or a Swift package."
            else "There is no Xcode project, workspace or Swift package at ${configuration.macProject}."

        /** The folder of Windows the program runs in, as a whole path; a relative one counts from the IDE's folder. */
        fun workingFolder(configuration: VmacRunConfiguration): String {
            val folder = configuration.workingFolder.trim()
            if (folder.isEmpty())
                return ""
            return try {
                val path = Path.of(folder)
                if (path.isAbsolute) path.toString()
                else MacWorkspace.getInstance(configuration.project).root?.resolve(path)?.normalize()?.toString() ?: folder
            } catch (_: InvalidPathException) {
                folder
            }
        }
    }
}

/**
 * A command of the vMac-M menu that runs in a console of the Run window, such as Build, Clean and
 * Archive: no run configuration of its own, but the same console, links and Stop button.
 */
class VmacTaskProfile(
    private val title: String,
    val arguments: List<String>,
    /** What to do when vmacmctl ended, with what it printed and its exit code; on a background thread. */
    val finished: ((output: String, exitCode: Int) -> Unit)? = null,
) : RunProfile {
    override fun getState(executor: Executor, environment: ExecutionEnvironment): RunProfileState = object : VmacCommandState(environment) {
        override fun arguments(): List<String> = this@VmacTaskProfile.arguments

        override fun finished(handler: VmacProcessHandler, exitCode: Int) {
            this@VmacTaskProfile.finished?.invoke(handler.output, exitCode)
        }
    }

    override fun getName(): String = title

    override fun getIcon(): Icon = VmacIcons.Logo
}

object VmacTasks {
    /** Runs vmacmctl with [arguments] in a console of the Run window named [title]. */
    fun run(project: Project, title: String, arguments: List<String>, finished: ((output: String, exitCode: Int) -> Unit)? = null) {
        val profile = VmacTaskProfile(title, arguments, finished)
        val builder = ExecutionEnvironmentBuilder.createOrNull(project, DefaultRunExecutor.getRunExecutorInstance(), profile) ?: return
        ExecutionManager.getInstance(project).restartRunProfile(builder.build())
    }
}

/** Runs the configurations and commands of vMac-M: what is unsaved goes to the disk first, where vmacmctl reads it. */
class VmacRunner : AsyncProgramRunner<RunnerSettings>() {
    override fun getRunnerId(): String = "VMacMRunner"

    override fun canRun(executorId: String, profile: RunProfile): Boolean =
        executorId == DefaultRunExecutor.EXECUTOR_ID && (profile is VmacRunConfiguration || profile is VmacTaskProfile)

    override fun execute(environment: ExecutionEnvironment, state: RunProfileState): Promise<RunContentDescriptor?> =
        start(environment, state) { executeState(state, environment, this) }

    companion object {
        /**
         * Saves the files, then finds vmacmctl and does the state's own preparation off the UI
         * thread (finding it asks Windows' registry), then starts the session on the UI thread.
         */
        fun start(environment: ExecutionEnvironment, state: RunProfileState, begin: () -> RunContentDescriptor?): Promise<RunContentDescriptor?> {
            FileDocumentManager.getInstance().saveAllDocuments()
            val result = AsyncPromise<RunContentDescriptor?>()
            val project = environment.project
            ApplicationManager.getApplication().executeOnPooledThread {
                try {
                    if (Vmac.getInstance().vmacmctl() == null)
                        throw VmacMissingException()
                    (state as? PreparedState)?.prepare()
                } catch (e: ExecutionException) {
                    if (e is VmacMissingException)
                        VmacNotifications.missing(project)
                    result.setError(e)
                    return@executeOnPooledThread
                }
                ApplicationManager.getApplication().invokeLater({
                    try {
                        result.setResult(begin())
                    } catch (e: ExecutionException) {
                        result.setError(e)
                    }
                }, project.disposed)
            }
            return result
        }
    }
}
