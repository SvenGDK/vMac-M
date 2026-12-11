// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.ui

import com.intellij.ide.ActivityTracker
import com.intellij.openapi.actionSystem.ActionGroup
import com.intellij.openapi.actionSystem.ActionManager
import com.intellij.openapi.actionSystem.ActionUpdateThread
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.actionSystem.DefaultActionGroup
import com.intellij.openapi.actionSystem.ex.ActionUtil
import com.intellij.openapi.actionSystem.impl.SimpleDataContext
import com.intellij.openapi.components.service
import com.intellij.openapi.project.DumbAware
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.popup.JBPopup
import com.intellij.openapi.ui.popup.JBPopupFactory
import com.intellij.openapi.wm.StatusBar
import com.intellij.openapi.wm.StatusBarWidget
import com.intellij.openapi.wm.StatusBarWidgetFactory
import com.intellij.openapi.wm.impl.status.widget.StatusBarWidgetsManager
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.VmacIcons
import com.svengdk.vmacm.core.Destinations
import com.svengdk.vmacm.project.MacWorkspace
import com.svengdk.vmacm.project.MacWorkspaceListener
import javax.swing.Icon

/** What the status bar and the toolbar show of the active project of the Mac. */
object MacSelection {
    const val MenuId = "VMacM.Menu"

    /** The active project and where it runs: "MyApp | iPhone 17 (Simulator)". */
    fun text(project: Project): String {
        val workspace = MacWorkspace.getInstance(project)
        val p = workspace.activeProject ?: return "vMac-M"
        return "${p.name} | ${Destinations.text(workspace.destination(p))}"
    }

    fun tooltip(project: Project): String {
        val workspace = MacWorkspace.getInstance(project)
        val p = workspace.activeProject ?: return "vMac-M: this folder has no project of the Mac"
        return "vMac-M: ${p.name}, scheme ${workspace.scheme(p).ifEmpty { "the first" }}, ${workspace.configuration(p)}, " +
            "${Destinations.text(workspace.destination(p))}, VM ${workspace.vm(p).ifEmpty { "the default" }}"
    }

    /** The vMac-M menu: the choices, and the commands for the active project. */
    fun menu(): ActionGroup? = ActionManager.getInstance().getAction(MenuId) as? ActionGroup
}

/** The vMac-M menu in the main toolbar, under the active project's name and destination. It shows where the folder has a project of the Mac. */
class MacToolbarGroup : DefaultActionGroup(), DumbAware {
    init {
        templatePresentation.isPopupGroup = true
        templatePresentation.putClientProperty(ActionUtil.SHOW_TEXT_IN_TOOLBAR, true)
    }

    override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.BGT

    override fun update(e: AnActionEvent) {
        val project = e.project
        if (!Vmac.isSupported || project == null || MacWorkspace.getInstance(project).projects.isEmpty()) {
            e.presentation.isEnabledAndVisible = false
        } else {
            e.presentation.isEnabledAndVisible = true
            e.presentation.text = MacSelection.text(project)
            e.presentation.description = MacSelection.tooltip(project)
            e.presentation.icon = VmacIcons.Logo
        }
    }
}

class MacStatusWidgetFactory : StatusBarWidgetFactory {
    override fun getId(): String = MacStatusWidget.Id

    override fun getDisplayName(): String = "vMac-M"

    override fun isAvailable(project: Project): Boolean = Vmac.isSupported && MacWorkspace.getInstance(project).projects.isNotEmpty()

    override fun createWidget(project: Project): StatusBarWidget = MacStatusWidget(project)
}

/** The active project of the Mac in the status bar; a click opens the vMac-M menu. */
class MacStatusWidget(private val project: Project) : StatusBarWidget, StatusBarWidget.MultipleTextValuesPresentation {
    override fun ID(): String = Id

    override fun getPresentation(): StatusBarWidget.WidgetPresentation = this

    override fun install(statusBar: StatusBar) {
        project.messageBus.connect(this).subscribe(MacWorkspaceListener.TOPIC, MacWorkspaceListener { statusBar.updateWidget(Id) })
    }

    override fun dispose() {
    }

    override fun getSelectedValue(): String = MacSelection.text(project)

    override fun getTooltipText(): String = MacSelection.tooltip(project)

    override fun getIcon(): Icon = VmacIcons.Logo

    override fun getPopup(): JBPopup? {
        val menu = MacSelection.menu() ?: return null
        return JBPopupFactory.getInstance().createActionGroupPopup("vMac-M", menu, SimpleDataContext.getProjectContext(project),
            JBPopupFactory.ActionSelectionAid.SPEEDSEARCH, false)
    }

    companion object {
        const val Id = "vMac-M"
    }
}

/** Keeps the status bar and the toolbars in step with the projects of the Mac and the choices for them. */
class MacUiUpdater(private val project: Project) : MacWorkspaceListener {
    override fun macProjectsChanged() {
        if (project.isDisposed)
            return
        project.service<StatusBarWidgetsManager>().updateWidget(MacStatusWidgetFactory::class.java)
        ActivityTracker.getInstance().inc()
    }
}
