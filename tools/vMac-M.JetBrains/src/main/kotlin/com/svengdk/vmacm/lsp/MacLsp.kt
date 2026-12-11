// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.lsp

import com.intellij.execution.configurations.GeneralCommandLine
import com.intellij.execution.process.BaseProcessHandler
import com.intellij.execution.process.ProcessEvent
import com.intellij.execution.process.ProcessListener
import com.intellij.execution.process.ProcessOutputTypes
import com.intellij.notification.Notification
import com.intellij.notification.NotificationType
import com.intellij.openapi.actionSystem.ActionUpdateThread
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.fileEditor.FileEditorManager
import com.intellij.openapi.fileTypes.LanguageFileType
import com.intellij.openapi.project.DumbAwareAction
import com.intellij.openapi.project.Project
import com.intellij.openapi.project.ProjectManager
import com.intellij.openapi.util.Key
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.platform.lsp.api.LspServerListener
import com.intellij.platform.lsp.api.LspClientManager
import com.intellij.platform.lsp.api.LspIntegrationProvider
import com.intellij.platform.lsp.api.ProjectWideLspClientDescriptor
import com.intellij.util.Alarm
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.VmacNotifications
import com.svengdk.vmacm.core.MacProject
import com.svengdk.vmacm.core.VmacCommands
import com.svengdk.vmacm.project.MacWorkspace
import com.svengdk.vmacm.project.MacWorkspaceListener
import com.svengdk.vmacm.settings.VmacSettings
import com.svengdk.vmacm.settings.VmacSettingsListener

/**
 * Xcode's language server, sourcekit-lsp, for the Swift, Objective-C and C files of the projects
 * of the Mac: "vmacmctl xcode-lsp" runs it in macOS and speaks the Language Server Protocol on
 * its input and output, with the files' paths as Windows has them. The IDE's own support of the
 * protocol gives completion, documentation, navigation, usages, rename and the errors as you type.
 */
object MacLsp {
    /** What the server is told each file is. */
    fun languageId(file: VirtualFile): String = when (file.extension?.lowercase()) {
        "swift" -> "swift"
        "m", "h" -> "objective-c"
        "mm" -> "objective-cpp"
        "c" -> "c"
        else -> "cpp"
    }

    /**
     * Whether Xcode's language server works on a file: Swift and Objective-C files and headers in
     * the folder of a project of the Mac, and C and C++ files there only where the IDE has no
     * support of its own for them (Rider and Android Studio have).
     */
    fun supports(project: Project, file: VirtualFile): Boolean {
        if (!file.isInLocalFileSystem || file.isDirectory)
            return false
        val ext = file.extension?.lowercase() ?: return false
        val mine = when (ext) {
            "swift", "m", "mm", "h" -> true
            "c", "cc", "cpp", "cxx", "hpp", "hh", "hxx" -> ideHasNoSupportFor(file)
            else -> false
        }
        return mine && MacWorkspace.getInstance(project).projectOf(file) != null
    }

    /** A file the IDE shows as plain text or colors with a TextMate grammar alone has no code insight of the IDE's own. */
    private fun ideHasNoSupportFor(file: VirtualFile): Boolean {
        val type = file.fileType as? LanguageFileType ?: return true
        val language = type.language.id
        return language == "TEXT" || language == "textmate"
    }

    /**
     * The projects one server works on: the active project first, whose folder is the server's
     * root, and every other project of the same VM, each with its own scheme and destination.
     */
    fun projects(project: Project): Pair<String, List<VmacCommands.LanguageProject>> {
        val workspace = MacWorkspace.getInstance(project)
        val first: MacProject = workspace.activeProject ?: return "" to emptyList()
        val vm = workspace.vm(first)
        val all = listOf(first) + workspace.projects.filter { it != first && workspace.vm(it).equals(vm, ignoreCase = true) }
        return vm to all.map { VmacCommands.LanguageProject(it.argument, workspace.scheme(it), workspace.destination(it)) }
    }

    /** The server's command line as the settings and choices are now. */
    fun arguments(project: Project): List<String> {
        val settings = VmacSettings.getInstance().state
        val (vm, projects) = projects(project)
        val log = if (settings.languageServerLog) VmacSettings.languageServerLogFile.toString() else ""
        return VmacCommands.lsp(projects, vm, settings.startWithWindow, log)
    }

    fun restart(project: Project) {
        LspClientManager.getInstance(project).stopAndRestartClientsIfNeeded(MacLspProvider::class.java)
    }
}

class MacLspProvider : LspIntegrationProvider {
    override fun fileOpened(project: Project, file: VirtualFile, clientStarter: LspIntegrationProvider.LspClientStarter) {
        if (!Vmac.isSupported || !VmacSettings.getInstance().state.languageServer || !MacLsp.supports(project, file))
            return
        clientStarter.ensureClientStarted(MacLspDescriptor(project))
    }
}

class MacLspDescriptor(project: Project) : ProjectWideLspClientDescriptor(project, "Xcode (vMac-M)") {
    /** The last lines vmacmctl wrote beside the protocol: why it ended, where it ended by itself. */
    private val said = ArrayDeque<String>()

    override fun isSupportedFile(file: VirtualFile): Boolean = MacLsp.supports(project, file)

    override fun getLanguageId(file: VirtualFile): String = MacLsp.languageId(file)

    override fun createCommandLine(): GeneralCommandLine {
        val arguments = MacLsp.arguments(project)
        MacLspRestarter.started(project, arguments)
        return Vmac.getInstance().commandLine(arguments)
    }

    override fun startServerProcess(): BaseProcessHandler<*> {
        val handler = super.startServerProcess()
        handler.addProcessListener(object : ProcessListener {
            override fun onTextAvailable(event: ProcessEvent, outputType: Key<*>) {
                if (outputType != ProcessOutputTypes.STDERR)
                    return
                synchronized(said) {
                    event.text.lines().filter { it.isNotBlank() }.forEach { said.addLast(it.trim()) }
                    while (said.size > KeptLines)
                        said.removeFirst()
                }
            }
        })
        return handler
    }

    override val lspServerListener: LspServerListener = object : LspServerListener {
        override fun serverStopped(shutdownNormally: Boolean) {
            if (!shutdownNormally)
                MacLspRestarter.stoppedUnexpectedly(project, synchronized(said) { said.joinToString("\n") })
        }
    }

    private companion object {
        const val KeptLines = 6
    }
}

/**
 * Starts the language server again where what it was started with changed: the projects of the
 * Mac, the scheme, destination or VM of one, or the settings.
 */
class MacLspRestarter(private val project: Project) : MacWorkspaceListener {
    override fun macProjectsChanged() = restartIfChanged(project)

    /** The settings changed: every open project looks at its server. */
    class Settings : VmacSettingsListener {
        override fun settingsChanged() {
            for (project in ProjectManager.getInstance().openProjects)
                if (!project.isDisposed)
                    restartIfChanged(project, always = true)
        }
    }

    companion object {
        private val StartedWith = Key.create<List<String>>("vMac-M.lsp.arguments")
        private val Pending = Key.create<Alarm>("vMac-M.lsp.restart")
        private val Stopped = Key.create<Notification>("vMac-M.lsp.stopped")

        fun started(project: Project, arguments: List<String>) = project.putUserData(StartedWith, arguments)

        /** A moment after the last change, so that a row of choices starts the server once. */
        fun restartIfChanged(project: Project, always: Boolean = false) {
            val before = project.getUserData(StartedWith) ?: if (always) emptyList() else return
            if (!always && before == MacLsp.arguments(project))
                return
            val alarm = project.getUserData(Pending) ?: Alarm(Alarm.ThreadToUse.SWING_THREAD, project).also { project.putUserData(Pending, it) }
            alarm.cancelAllRequests()
            alarm.addRequest({
                if (!project.isDisposed && (always || project.getUserData(StartedWith) != MacLsp.arguments(project)))
                    MacLsp.restart(project)
            }, 1500)
        }

        /** The server ended by itself: says why, in vmacmctl's words, and what to do. */
        fun stoppedUnexpectedly(project: Project, said: String) {
            ApplicationManager.getApplication().executeOnPooledThread {
                if (project.isDisposed)
                    return@executeOnPooledThread
                when {
                    Vmac.getInstance().vmacmctl() == null -> VmacNotifications.missing(project)
                    Vmac.saysDeveloperToolsOff(said) -> VmacNotifications.developerToolsOff(project)
                    else -> {
                        synchronized(Stopped) {
                            project.getUserData(Stopped)?.expire()
                            project.putUserData(Stopped, VmacNotifications.show(project, "Xcode's code completion stopped",
                                said.ifBlank { "vmacmctl xcode-lsp ended." } + "\nTools > vMac-M > Restart Code Completion starts it again.", NotificationType.WARNING))
                        }
                    }
                }
            }
        }
    }
}

/** Tools > vMac-M > Restart Code Completion: the language server starts again with the projects as they are now. */
class RestartCodeCompletionAction : DumbAwareAction() {
    override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.BGT

    override fun update(e: AnActionEvent) {
        val project = e.project
        e.presentation.isEnabledAndVisible = Vmac.isSupported && project != null
        if (project != null)
            e.presentation.isEnabled = VmacSettings.getInstance().state.languageServer && MacWorkspace.getInstance(project).projects.isNotEmpty()
    }

    override fun actionPerformed(e: AnActionEvent) {
        val project = e.project ?: return
        // Asked for as a service: FileEditorManager.getInstance is not the same method in every version of the platform.
        val open = project.getService(FileEditorManager::class.java).openFiles.any { MacLsp.supports(project, it) }
        if (!open) {
            VmacNotifications.info(project, "vMac-M", "Code completion starts with the first Swift or Objective-C file of a project of the Mac you open.")
            return
        }
        MacLsp.restart(project)
    }
}
