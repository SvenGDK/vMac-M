// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.run

import com.intellij.execution.configurations.GeneralCommandLine
import com.intellij.execution.filters.Filter
import com.intellij.execution.filters.HyperlinkInfo
import com.intellij.execution.process.KillableColoredProcessHandler
import com.intellij.execution.process.ProcessEvent
import com.intellij.execution.process.ProcessListener
import com.intellij.execution.process.ProcessOutputTypes
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.fileEditor.OpenFileDescriptor
import com.intellij.openapi.project.Project
import com.intellij.openapi.util.Key
import com.intellij.openapi.vfs.LocalFileSystem
import com.intellij.util.concurrency.AppExecutorUtil
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.core.BuildMessages
import java.util.concurrent.TimeUnit

/**
 * A run of vmacmctl in a console of the IDE. Stop sends it Ctrl+C first, which ends the build or
 * the program in macOS as well; a vmacmctl that has not ended a few seconds later is ended with
 * every program it started.
 */
open class VmacProcessHandler(commandLine: GeneralCommandLine) : KillableColoredProcessHandler(commandLine) {
    /** What the tool wrote, for whoever reads its result at the end (an archive's files, the developer tools' state). */
    private val text = StringBuilder()

    init {
        addProcessListener(object : ProcessListener {
            override fun onTextAvailable(event: ProcessEvent, outputType: Key<*>) {
                if (outputType != ProcessOutputTypes.SYSTEM)
                    synchronized(text) {
                        // The end is what matters; a long build's log does not stay in memory.
                        if (text.length > MaxKept)
                            text.delete(0, text.length - MaxKept / 2)
                        text.append(event.text)
                    }
            }
        })
    }

    val output: String get() = synchronized(text) { text.toString() }

    /** Whether vmacmctl refused because vMac-M's developer tools are off. */
    val saysDeveloperToolsOff: Boolean get() = Vmac.saysDeveloperToolsOff(output)

    override fun destroyProcessImpl() {
        super.destroyProcessImpl()
        AppExecutorUtil.getAppScheduledExecutorService().schedule({
            if (!isProcessTerminated)
                killProcess()
        }, GraceSeconds, TimeUnit.SECONDS)
    }

    companion object {
        /** How long vmacmctl has to end by itself after Ctrl+C: it stops the build in macOS and brings files back first. */
        const val GraceSeconds = 8L
        private const val MaxKept = 400_000
    }
}

/**
 * Turns the places vmacmctl names into links: "C:\path\File.swift(12,5): error : text" of a build
 * with --msbuild, and "C:\path\File.swift(31): text" of a test's failure.
 */
class MacMessageFilter : Filter {
    override fun applyFilter(line: String, entireLength: Int): Filter.Result? {
        val message = BuildMessages.parse(line) ?: return null
        if (message.file.isEmpty() || message.linkEnd <= message.linkStart)
            return null
        val start = entireLength - line.length
        return Filter.Result(start + message.linkStart, start + message.linkEnd, PlaceLink(message.file, message.line, message.column))
    }

    /** Opens the file at its line when the link is clicked; the file need not be known to the IDE before. */
    private class PlaceLink(private val path: String, private val line: Int, private val column: Int) : HyperlinkInfo {
        override fun navigate(project: Project) {
            // Looked up off the UI thread: the IDE may read the file's folder from the disk for the first time.
            ApplicationManager.getApplication().executeOnPooledThread {
                val file = LocalFileSystem.getInstance().refreshAndFindFileByPath(path.replace('\\', '/')) ?: return@executeOnPooledThread
                ApplicationManager.getApplication().invokeLater({
                    OpenFileDescriptor(project, file, maxOf(line - 1, 0), maxOf(column - 1, 0)).navigate(true)
                }, project.disposed)
            }
        }
    }
}
