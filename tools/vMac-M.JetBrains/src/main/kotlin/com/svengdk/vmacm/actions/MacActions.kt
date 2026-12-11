// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.actions

import com.intellij.execution.ProgramRunnerUtil
import com.intellij.execution.RunManager
import com.intellij.execution.executors.DefaultDebugExecutor
import com.intellij.execution.executors.DefaultRunExecutor
import com.intellij.ide.actions.RevealFileAction
import com.intellij.notification.NotificationAction
import com.intellij.openapi.actionSystem.ActionPlaces
import com.intellij.openapi.actionSystem.ActionUpdateThread
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.actionSystem.CommonDataKeys
import com.intellij.openapi.options.ShowSettingsUtil
import com.intellij.openapi.project.DumbAwareAction
import com.intellij.openapi.project.Project
import com.intellij.openapi.wm.ToolWindowManager
import com.svengdk.vmacm.Guide
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.VmacNotifications
import com.svengdk.vmacm.core.ArchiveResult
import com.svengdk.vmacm.core.Destinations
import com.svengdk.vmacm.core.MacProject
import com.svengdk.vmacm.core.VmacCommands
import com.svengdk.vmacm.project.MacWorkspace
import com.svengdk.vmacm.run.VmacConfigurationType
import com.svengdk.vmacm.run.VmacRunConfiguration
import com.svengdk.vmacm.run.VmacTasks
import com.svengdk.vmacm.settings.VmacConfigurable
import com.svengdk.vmacm.test.MacTests
import com.svengdk.vmacm.ui.MacChoosers
import com.svengdk.vmacm.ui.MacJobs
import com.svengdk.vmacm.vms.VirtualMacsToolWindowFactory
import java.nio.file.Path

/** An action of the vMac-M menu: there on Windows, in a project. */
abstract class VmacAction : DumbAwareAction() {
    override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.BGT

    final override fun update(e: AnActionEvent) {
        val project = e.project
        if (!Vmac.isSupported || project == null) {
            e.presentation.isEnabledAndVisible = false
            return
        }
        e.presentation.isEnabledAndVisible = true
        update(e, project)
    }

    protected open fun update(e: AnActionEvent, project: Project) {
    }
}

/**
 * An action for a project of the Mac. In the menu of a file or folder it is for the project that
 * holds the file, and hides where none does; everywhere else it is for the active project.
 */
abstract class MacProjectAction : VmacAction() {
    protected fun macProject(e: AnActionEvent, project: Project): MacProject? {
        val workspace = MacWorkspace.getInstance(project)
        if (e.place in ContextPlaces)
            return e.getData(CommonDataKeys.VIRTUAL_FILE)?.let { workspace.projectOf(it) }
        return workspace.activeProject
    }

    override fun update(e: AnActionEvent, project: Project) {
        val p = macProject(e, project)
        if (e.place in ContextPlaces) e.presentation.isEnabledAndVisible = p != null else e.presentation.isEnabled = p != null
        if (p != null)
            update(e, project, p)
    }

    protected open fun update(e: AnActionEvent, project: Project, p: MacProject) {
    }

    final override fun actionPerformed(e: AnActionEvent) {
        val project = e.project ?: return
        val p = macProject(e, project) ?: return
        perform(project, p)
    }

    protected abstract fun perform(project: Project, p: MacProject)

    companion object {
        val ContextPlaces = setOf(ActionPlaces.PROJECT_VIEW_POPUP, ActionPlaces.EDITOR_POPUP, ActionPlaces.EDITOR_TAB_POPUP)
    }
}

// ------------------------------------------------------------------ the choices

class ChooseProjectAction : VmacAction() {
    override fun update(e: AnActionEvent, project: Project) {
        val workspace = MacWorkspace.getInstance(project)
        e.presentation.text = "Project: ${workspace.activeProject?.name ?: "None in This Folder"}"
    }

    override fun actionPerformed(e: AnActionEvent) {
        MacChoosers.project(e.project ?: return)
    }
}

class ChooseSchemeAction : MacProjectAction() {
    override fun update(e: AnActionEvent, project: Project, p: MacProject) {
        e.presentation.text = "Scheme: ${MacWorkspace.getInstance(project).scheme(p).ifEmpty { "The First" }}"
    }

    override fun perform(project: Project, p: MacProject) = MacChoosers.scheme(project, p)
}

class ChooseConfigurationAction : MacProjectAction() {
    override fun update(e: AnActionEvent, project: Project, p: MacProject) {
        e.presentation.text = "Configuration: ${MacWorkspace.getInstance(project).configuration(p)}"
    }

    override fun perform(project: Project, p: MacProject) = MacChoosers.configuration(project, p)
}

class ChooseDestinationAction : MacProjectAction() {
    override fun update(e: AnActionEvent, project: Project, p: MacProject) {
        e.presentation.text = "Destination: ${Destinations.text(MacWorkspace.getInstance(project).destination(p))}"
    }

    override fun perform(project: Project, p: MacProject) = MacChoosers.destination(project, p)
}

class ChooseVmAction : MacProjectAction() {
    override fun update(e: AnActionEvent, project: Project, p: MacProject) {
        e.presentation.text = "VM: ${MacWorkspace.getInstance(project).vm(p).ifEmpty { "The Default" }}"
    }

    override fun perform(project: Project, p: MacProject) = MacChoosers.vm(project, p)
}

// ------------------------------------------------------------------ build, run, test

class MacBuildAction : MacProjectAction() {
    override fun perform(project: Project, p: MacProject) =
        VmacTasks.run(project, "Build ${p.name}", VmacCommands.build(MacWorkspace.getInstance(project).target(p)))
}

class MacCleanAction : MacProjectAction() {
    override fun perform(project: Project, p: MacProject) =
        VmacTasks.run(project, "Clean ${p.name}", VmacCommands.clean(MacWorkspace.getInstance(project).target(p)))
}

/** Runs every test of the project, with the results in the IDE's test tree. */
class MacTestAction : MacProjectAction() {
    override fun update(e: AnActionEvent, project: Project) {
        if (MacTests.available) super.update(e, project) else e.presentation.isEnabledAndVisible = false
    }

    override fun perform(project: Project, p: MacProject) = MacTests.run(project, p, emptyList())
}

/** Archives the scheme and brings what Xcode exports of it to Windows: an .ipa for iOS, an app or package for the Mac. */
class MacArchiveAction : MacProjectAction() {
    override fun perform(project: Project, p: MacProject) {
        val dialog = ArchiveDialog(project, p)
        if (!dialog.showAndGet())
            return
        val target = MacWorkspace.getInstance(project).target(p)
        VmacTasks.run(project, "Archive ${p.name}", VmacCommands.archive(target, dialog.method, dialog.folder)) { output, exitCode ->
            if (exitCode != 0)
                return@run
            val made = ArchiveResult.parse(output)
            val files = made?.files.orEmpty()
            val first = files.firstOrNull()
            if (first == null) {
                VmacNotifications.info(project, "Archived ${p.name}", "The archive is in macOS: ${made?.archive.orEmpty()}")
            } else {
                VmacNotifications.info(project, "Archived ${p.name}", files.joinToString("\n"),
                    NotificationAction.createSimple("Show in Explorer") { RevealFileAction.openFile(Path.of(first)) })
            }
        }
    }
}

/** Run and Debug of the vMac-M menu: the project's run configuration, made where there is none yet. */
class MacRunAction : MacProjectAction() {
    override fun perform(project: Project, p: MacProject) = start(project, p, false)

    companion object {
        fun start(project: Project, p: MacProject, debug: Boolean) {
            val manager = RunManager.getInstance(project)
            val type = VmacConfigurationType.getInstance()
            val key = MacWorkspace.getInstance(project).key(p)
            val settings = manager.getConfigurationSettingsList(type).firstOrNull {
                val c = it.configuration as? VmacRunConfiguration
                c != null && !c.isTests && c.resolveProject()?.path == p.path
            } ?: manager.createConfiguration(p.name, type.run).also {
                (it.configuration as VmacRunConfiguration).macProject = key
                manager.setTemporaryConfiguration(it)
            }
            manager.selectedConfiguration = settings
            val executor = if (debug) DefaultDebugExecutor.getDebugExecutorInstance() else DefaultRunExecutor.getRunExecutorInstance()
            ProgramRunnerUtil.executeConfiguration(settings, executor)
        }
    }
}

class MacDebugAction : MacProjectAction() {
    override fun perform(project: Project, p: MacProject) = MacRunAction.start(project, p, true)
}

// ------------------------------------------------------------------ macOS and Xcode

class OpenInXcodeAction : MacProjectAction() {
    override fun perform(project: Project, p: MacProject) =
        MacJobs.run(project, "Opening ${p.name} in Xcode", VmacCommands.open(p.argument, MacWorkspace.getInstance(project).vm(p)))
}

class CopyToMacAction : MacProjectAction() {
    override fun perform(project: Project, p: MacProject) {
        com.intellij.openapi.fileEditor.FileDocumentManager.getInstance().saveAllDocuments()
        MacJobs.run(project, "Copying ${p.name} to macOS", VmacCommands.sync(p.argument, MacWorkspace.getInstance(project).vm(p))) { r ->
            if (r.ok)
                VmacNotifications.info(project, "Copied ${p.name} to macOS", r.lastLine)
        }
    }
}

class ShowMacAction : VmacAction() {
    override fun actionPerformed(e: AnActionEvent) {
        val project = e.project ?: return
        val workspace = MacWorkspace.getInstance(project)
        MacJobs.showMac(project, workspace.vm(workspace.activeProject))
    }
}

// ------------------------------------------------------------------ vMac-M itself

class VirtualMacsAction : VmacAction() {
    override fun actionPerformed(e: AnActionEvent) {
        ToolWindowManager.getInstance(e.project ?: return).getToolWindow(VirtualMacsToolWindowFactory.Id)?.activate(null)
    }
}

class ControlCenterAction : VmacAction() {
    override fun actionPerformed(e: AnActionEvent) = VmacNotifications.startApp(e.project)
}

class NewVmAction : VmacAction() {
    override fun actionPerformed(e: AnActionEvent) = VmacNotifications.startApp(e.project, "new")
}

class VmacSettingsAction : VmacAction() {
    override fun actionPerformed(e: AnActionEvent) = ShowSettingsUtil.getInstance().showSettingsDialog(e.project, VmacConfigurable::class.java)
}

class VmacGuideAction : VmacAction() {
    override fun actionPerformed(e: AnActionEvent) = Guide.open(e.project)
}
