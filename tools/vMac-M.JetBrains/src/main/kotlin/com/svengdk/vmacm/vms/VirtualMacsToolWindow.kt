// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.vms

import com.intellij.execution.ExecutionException
import com.intellij.icons.AllIcons
import com.intellij.openapi.Disposable
import com.intellij.openapi.actionSystem.ActionManager
import com.intellij.openapi.actionSystem.ActionUpdateThread
import com.intellij.openapi.actionSystem.AnAction
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.actionSystem.DefaultActionGroup
import com.intellij.openapi.actionSystem.Separator
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.progress.ProgressIndicator
import com.intellij.openapi.progress.ProgressManager
import com.intellij.openapi.progress.Task
import com.intellij.openapi.project.DumbAware
import com.intellij.openapi.project.DumbAwareAction
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.Messages
import com.intellij.openapi.ui.SimpleToolWindowPanel
import com.intellij.openapi.ui.popup.JBPopupFactory
import com.intellij.openapi.wm.ToolWindow
import com.intellij.openapi.wm.ToolWindowFactory
import com.intellij.openapi.wm.ToolWindowManager
import com.intellij.openapi.wm.ex.ToolWindowManagerListener
import com.intellij.ui.DoubleClickListener
import com.intellij.ui.PopupHandler
import com.intellij.ui.ScrollPaneFactory
import com.svengdk.vmacm.ui.textRenderer
import com.intellij.ui.components.JBLabel
import com.intellij.ui.content.ContentFactory
import com.intellij.ui.table.JBTable
import com.intellij.util.Alarm
import com.intellij.util.ui.JBUI
import com.intellij.util.ui.UIUtil
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.VmacNotifications
import com.svengdk.vmacm.VmacResult
import com.svengdk.vmacm.core.SnapshotInfo
import com.svengdk.vmacm.core.VmInfo
import com.svengdk.vmacm.core.VmacCommands
import java.awt.BorderLayout
import java.awt.event.KeyAdapter
import java.awt.event.KeyEvent
import java.awt.event.MouseEvent
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter
import javax.swing.Icon
import javax.swing.JPanel
import javax.swing.ListSelectionModel
import javax.swing.table.AbstractTableModel

/** The tool window "Virtual Macs": vMac-M's VMs with their state, and what to do with each. */
class VirtualMacsToolWindowFactory : ToolWindowFactory, DumbAware {
    override fun shouldBeAvailable(project: Project): Boolean = Vmac.isSupported

    override fun createToolWindowContent(project: Project, toolWindow: ToolWindow) {
        val panel = VirtualMacsPanel(project, toolWindow)
        val content = ContentFactory.getInstance().createContent(panel, "", false)
        content.setDisposer(panel)
        toolWindow.contentManager.addContent(content)
    }

    companion object {
        const val Id = "Virtual Macs"
    }
}

class VirtualMacsPanel(private val project: Project, private val toolWindow: ToolWindow) : SimpleToolWindowPanel(true, true), Disposable {
    private val model = VirtualMacsModel()
    private val rows = Rows()
    private val table = JBTable(rows)
    private val status = JBLabel(" ")
    private val alarm = Alarm(Alarm.ThreadToUse.POOLED_THREAD, this)

    @Volatile
    private var disposed = false

    override fun dispose() {
        disposed = true
    }

    // ------------------------------------------------------------------ the list

    /** Asks vMac-M for the VMs off the UI thread, now and every five seconds while the window shows. */
    private fun refreshSoon(delayMillis: Int) {
        if (disposed)
            return
        alarm.cancelAllRequests()
        alarm.addRequest({
            if (toolWindow.isVisible || ApplicationManager.getApplication().isUnitTestMode) {
                model.refresh()
                ApplicationManager.getApplication().invokeLater({ showVms() }, project.disposed)
            }
            refreshSoon(RefreshMillis)
        }, delayMillis)
    }

    private fun showVms() {
        val name = selected()?.name
        rows.set(model.vms)
        table.emptyText.text = model.problem
        val again = model.vms.indexOfFirst { it.name == name }
        val row = if (again >= 0) again else if (model.vms.isNotEmpty()) 0 else -1
        if (row >= 0)
            table.selectionModel.setSelectionInterval(row, row)
    }

    private fun selected(): VmInfo? = table.selectedRow.takeIf { it >= 0 }?.let { rows.at(table.convertRowIndexToModel(it)) }

    private fun say(text: String, error: Boolean = false) {
        status.text = text.ifBlank { " " }
        status.foreground = if (error) UIUtil.getErrorForeground() else UIUtil.getLabelForeground()
    }

    private class Rows : AbstractTableModel() {
        private var vms: List<VmInfo> = emptyList()

        fun set(list: List<VmInfo>) {
            if (list == vms)
                return
            vms = list
            fireTableDataChanged()
        }

        fun at(row: Int): VmInfo? = vms.getOrNull(row)

        override fun getRowCount(): Int = vms.size

        override fun getColumnCount(): Int = Columns.size

        override fun getColumnName(column: Int): String = Columns[column]

        override fun getValueAt(row: Int, column: Int): Any {
            val vm = vms[row]
            return when (column) {
                0 -> if (vm.display == vm.name) vm.name else "${vm.display} (${vm.name})"
                1 -> vm.statusText
                2 -> vm.cpus
                else -> vm.memory
            }
        }

        companion object {
            val Columns = listOf("VM", "State", "Processors", "Memory")
        }
    }

    // ------------------------------------------------------------------ what the actions do

    /** Runs vmacmctl for a VM in the background; the VM's other actions wait for it, and the window says how it ended. */
    private fun act(vm: VmInfo, doing: String, arguments: List<String>) {
        say("${vm.display}: $doing")
        ProgressManager.getInstance().run(object : Task.Backgroundable(project, "${vm.display}: $doing", true) {
            private var result: VmacResult? = null
            private var failure: ExecutionException? = null

            override fun run(indicator: ProgressIndicator) {
                indicator.isIndeterminate = true
                try {
                    result = model.act(vm, arguments, indicator)
                } catch (e: ExecutionException) {
                    failure = e
                }
            }

            override fun onFinished() {
                val e = failure
                val r = result
                when {
                    e != null -> {
                        say("${vm.display}: ${e.message}", true)
                        VmacNotifications.failed(project, title, e)
                    }
                    r == null || r.cancelled -> say("")
                    !r.ok -> say("${vm.display}: ${r.message.lines().lastOrNull { it.isNotBlank() }.orEmpty()}", true)
                    else -> say(r.lastLine)
                }
                refreshSoon(0)
            }
        })
    }

    private fun start(vm: VmInfo, view: String) = act(vm, "starting", VmacCommands.start(vm.name, view))

    /** Shows a running VM in its window or in Coherence; a paused one stands still and shows nothing new. */
    private fun view(vm: VmInfo, coherence: Boolean) =
        act(vm, if (coherence) "switching to Coherence" else "showing its window", VmacCommands.vmCommand(if (coherence) "coherence" else "window", vm.name))

    /** What a double click or Enter does: starts a VM that is off, lets a paused one run on, shows one that runs. */
    private fun activate() {
        val vm = selected() ?: return
        if (model.isBusy(vm))
            return
        when {
            vm.isOff -> start(vm, "")
            vm.isPaused -> act(vm, "running on", VmacCommands.vmCommand("resume", vm.name))
            vm.isRunning -> view(vm, false)
        }
    }

    private fun confirm(text: String, yes: String): Boolean =
        Messages.showOkCancelDialog(project, text, "vMac-M", yes, Messages.getCancelButton(), Messages.getWarningIcon()) == Messages.OK

    private fun app(vararg arguments: String) = VmacNotifications.startApp(project, *arguments)

    /** Lists a VM's snapshots off the UI thread, then lets the person pick one for [then]. */
    private fun pickSnapshot(vm: VmInfo, title: String, then: (SnapshotInfo) -> Unit) {
        ApplicationManager.getApplication().executeOnPooledThread {
            val snapshots = model.snapshots(vm)
            ApplicationManager.getApplication().invokeLater({
                if (snapshots.isEmpty()) {
                    say("${vm.display} has no snapshot.")
                    return@invokeLater
                }
                JBPopupFactory.getInstance().createPopupChooserBuilder(snapshots)
                    .setTitle(title)
                    .setRenderer(textRenderer { it.label })
                    .setNamerForFiltering { it.label }
                    .setItemChosenCallback(then)
                    .createPopup()
                    .showInCenterOf(table)
            }, project.disposed)
        }
    }

    // ------------------------------------------------------------------ the actions

    /** An action on the selected VM, on while the VM is free and in a state the action works in. */
    private inner class VmAction(text: String, description: String, icon: Icon?, private val works: (VmInfo) -> Boolean, private val run: (VmInfo) -> Unit) :
        DumbAwareAction(text, description, icon) {
        override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.EDT

        override fun update(e: AnActionEvent) {
            val vm = selected()
            e.presentation.isEnabled = vm != null && !model.isBusy(vm) && works(vm)
        }

        override fun actionPerformed(e: AnActionEvent) {
            val vm = selected() ?: return
            if (!model.isBusy(vm) && works(vm))
                run(vm)
        }
    }

    private inner class WindowAction(text: String, description: String, icon: Icon?, private val run: () -> Unit) : DumbAwareAction(text, description, icon) {
        override fun getActionUpdateThread(): ActionUpdateThread = ActionUpdateThread.EDT

        override fun actionPerformed(e: AnActionEvent) = run()
    }

    private val startWindow = VmAction("Start in Its Window", "Starts the VM with its window", AllIcons.Actions.Execute, VirtualMacsModel::canStart) { start(it, "window") }
    private val startCoherence = VmAction("Start in Coherence", "Starts the VM with macOS's windows on the Windows desktop, each on its own", null, VirtualMacsModel::canStart) {
        start(it, "coherence")
    }
    private val startHeadless = VmAction("Start with No Window", "Starts the VM without a window", null, VirtualMacsModel::canStart) { start(it, "headless") }
    private val showWindow = VmAction("Show Its Window", "Brings the VM's window up", AllIcons.Actions.MoveToWindow, VirtualMacsModel::canShow) { view(it, false) }
    private val showCoherence = VmAction("Switch to Coherence", "Shows macOS's windows on the Windows desktop, each on its own", AllIcons.Actions.SplitVertically,
        VirtualMacsModel::canShow) { view(it, true) }
    private val pause = VmAction("Pause", "macOS stands still and its processors rest", AllIcons.Actions.Pause, VirtualMacsModel::canPause) {
        act(it, "pausing", VmacCommands.vmCommand("pause", it.name))
    }
    private val resume = VmAction("Resume", "Lets a paused VM run on", AllIcons.Actions.Resume, VirtualMacsModel::canResume) {
        act(it, "running on", VmacCommands.vmCommand("resume", it.name))
    }
    private val restart = VmAction("Restart", "Restarts macOS as its menu does", AllIcons.Actions.Restart, VirtualMacsModel::canRestart) {
        act(it, "restarting", VmacCommands.vmCommand("restart", it.name))
    }
    private val shutDown = VmAction("Shut Down", "Shuts macOS down as its menu does", AllIcons.Actions.Suspend, VirtualMacsModel::canShutDown) {
        act(it, "shutting down", VmacCommands.stop(it.name, false))
    }
    private val turnOff = VmAction("Turn Off...", "Turns the VM off at once, as a power cut does", null, VirtualMacsModel::canShutDown) {
        if (confirm("Turn ${it.display} off at once, as a power cut does? What macOS has not saved is lost.", "Turn Off"))
            act(it, "turning off", VmacCommands.stop(it.name, true))
    }
    private val reset = VmAction("Reset...", "Resets the VM as the reset button of a PC does", null, VirtualMacsModel::canReset) {
        if (confirm("Reset ${it.display}, as the reset button of a PC does? What macOS has not saved is lost.", "Reset"))
            act(it, "resetting", VmacCommands.vmCommand("reset", it.name))
    }
    private val takeSnapshot = VmAction("Take a Snapshot", "Keeps the state of a VM that is off, to go back to later", AllIcons.Actions.Dump, VirtualMacsModel::needsOff) {
        val name = "Snapshot " + LocalDateTime.now().format(DateTimeFormatter.ofPattern("yyyy-MM-dd HH.mm"))
        act(it, "taking a snapshot", VmacCommands.snapshot(it.name, name))
    }
    private val goBack = VmAction("Go Back to a Snapshot...", "Takes a VM that is off back to a snapshot", AllIcons.Actions.Rollback, VirtualMacsModel::needsOff) { vm ->
        pickSnapshot(vm, "Go Back to a Snapshot of ${vm.display}") { s ->
            if (confirm("Take ${vm.display} back to ${s.label}? What changed since is gone.", "Go Back"))
                act(vm, "going back to the snapshot", VmacCommands.snapshotSwitch(vm.name, s.id))
        }
    }
    private val deleteSnapshot = VmAction("Delete a Snapshot...", "Deletes a snapshot of a VM that is off", null, VirtualMacsModel::needsOff) { vm ->
        pickSnapshot(vm, "Delete a Snapshot of ${vm.display}") { s ->
            if (confirm("Delete the snapshot ${s.label} of ${vm.display}? It cannot be undone.", "Delete"))
                act(vm, "deleting the snapshot", VmacCommands.snapshotDelete(vm.name, s.id))
        }
    }
    private val settings = VmAction("Settings...", "Opens the VM's settings in vMac-M", AllIcons.General.Settings, { true }) { app("settings", it.name) }
    private val installTools = VmAction("Install vMac-M's Tools Again", "Puts vMac-M's tools into the running macOS again", null, VirtualMacsModel::canInstallTools) {
        act(it, "installing vMac-M's tools", VmacCommands.vmCommand("installtools", it.name))
    }
    private val backUp = VmAction("Back Up Now", "Brings the VM's copy in the backup folder up to date", null, VirtualMacsModel::needsOff) {
        act(it, "backing up", VmacCommands.vmCommand("backup", it.name))
    }
    private val controlCenter = WindowAction("Control Center", "Opens vMac-M's Control Center", AllIcons.Actions.Show) { app() }
    private val newVm = WindowAction("New VM...", "Makes a new VM in vMac-M", AllIcons.General.Add) { app("new") }
    private val refresh = WindowAction("Refresh", "Asks vMac-M for its VMs again", AllIcons.Actions.Refresh) { refreshSoon(0) }

    private fun starts(): DefaultActionGroup = DefaultActionGroup("Start", listOf<AnAction>(startWindow, startCoherence, startHeadless)).also {
        it.templatePresentation.icon = AllIcons.Actions.Execute
        it.templatePresentation.description = "Starts the VM: in its window, in Coherence, or with no window"
        it.isPopup = true
    }

    private fun toolbarActions(): DefaultActionGroup = DefaultActionGroup(
        starts(), showWindow, showCoherence, pause, resume, restart, shutDown, Separator.getInstance(),
        takeSnapshot, goBack, Separator.getInstance(), settings, Separator.getInstance(), newVm, controlCenter, refresh,
    )

    private fun menuActions(): DefaultActionGroup = DefaultActionGroup(
        startWindow, startCoherence, startHeadless, resume, pause, Separator.getInstance(),
        showWindow, showCoherence, Separator.getInstance(),
        shutDown, restart, turnOff, reset, Separator.getInstance(),
        takeSnapshot, goBack, deleteSnapshot, Separator.getInstance(),
        installTools, backUp, Separator.getInstance(),
        settings, Separator.getInstance(), newVm, controlCenter, refresh,
    )

    // The window is put together last: the actions above are there by then.
    init {
        table.setShowGrid(false)
        table.selectionModel.selectionMode = ListSelectionModel.SINGLE_SELECTION
        table.emptyText.text = "Asking vMac-M for its VMs"
        status.border = JBUI.Borders.empty(4, 8)
        val center = JPanel(BorderLayout())
        center.add(ScrollPaneFactory.createScrollPane(table, true), BorderLayout.CENTER)
        center.add(status, BorderLayout.SOUTH)
        setContent(center)

        val toolbar = ActionManager.getInstance().createActionToolbar("VirtualMacsToolbar", toolbarActions(), true)
        toolbar.targetComponent = table
        setToolbar(toolbar.component)
        PopupHandler.installPopupMenu(table, menuActions(), "VirtualMacsPopup")

        object : DoubleClickListener() {
            override fun onDoubleClick(event: MouseEvent): Boolean {
                // A double click on a VM, not on the empty space below the list
                if (table.rowAtPoint(event.point) < 0)
                    return false
                activate()
                return true
            }
        }.installOn(table)
        table.addKeyListener(object : KeyAdapter() {
            override fun keyPressed(e: KeyEvent) {
                if (e.keyCode == KeyEvent.VK_ENTER && selected() != null) {
                    activate()
                    e.consume()
                }
            }
        })

        project.messageBus.connect(this).subscribe(ToolWindowManagerListener.TOPIC, object : ToolWindowManagerListener {
            override fun toolWindowShown(shown: ToolWindow) {
                if (shown.id == toolWindow.id)
                    refreshSoon(0)
            }
        })
        refreshSoon(0)
    }

    companion object {
        const val RefreshMillis = 5000

        /** Shows the window. */
        fun activate(project: Project) = ToolWindowManager.getInstance(project).getToolWindow(VirtualMacsToolWindowFactory.Id)?.activate(null)
    }
}
