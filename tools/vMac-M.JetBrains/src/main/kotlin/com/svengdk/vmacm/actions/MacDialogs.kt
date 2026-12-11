// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.actions

import com.intellij.ide.impl.ProjectUtil
import com.intellij.ide.util.PropertiesComponent
import com.intellij.notification.NotificationAction
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.fileChooser.FileChooserDescriptorFactory
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.ComboBox
import com.intellij.openapi.ui.DialogWrapper
import com.intellij.openapi.ui.ValidationInfo
import com.intellij.openapi.vfs.LocalFileSystem
import com.svengdk.vmacm.ui.textRenderer
import com.intellij.ui.components.JBCheckBox
import com.intellij.ui.components.JBTextField
import com.intellij.ui.dsl.builder.AlignX
import com.intellij.ui.dsl.builder.panel
import com.svengdk.vmacm.VmacNotifications
import com.svengdk.vmacm.core.DestinationEntry
import com.svengdk.vmacm.core.Destinations
import com.svengdk.vmacm.core.MacProject
import com.svengdk.vmacm.core.MacProjectFinder
import com.svengdk.vmacm.core.NewProject
import com.svengdk.vmacm.core.VmacCommands
import com.svengdk.vmacm.project.MacWorkspace
import com.svengdk.vmacm.run.VmacTasks
import com.svengdk.vmacm.ui.MacJobs
import java.nio.file.InvalidPathException
import java.nio.file.Path
import javax.swing.DefaultComboBoxModel
import javax.swing.JComponent

/** How Archive exports, and where to. */
class ArchiveDialog(project: Project, private val p: MacProject) : DialogWrapper(project) {
    private val methods = ComboBox(DefaultComboBoxModel(VmacCommands.ArchiveMethods.toTypedArray()))
    private val out = com.intellij.openapi.ui.TextFieldWithBrowseButton()

    val method: String get() = methods.selectedItem as? String ?: ""
    val folder: String get() = out.text.trim()

    init {
        title = "Archive ${p.name}"
        setOKButtonText("Archive")
        methods.renderer = textRenderer { describe(it) }
        out.addBrowseFolderListener(project, FileChooserDescriptorFactory.createSingleFolderDescriptor().withTitle("Folder for the Archive's Files"))
        init()
    }

    private fun describe(method: String): String = when (method) {
        "debugging" -> "Debugging: for your own devices"
        "release-testing" -> "Release testing: for the devices of your team"
        "app-store-connect" -> "App Store Connect: for TestFlight and the App Store"
        "enterprise" -> "Enterprise: for the devices of your organization"
        "developer-id" -> "Developer ID: a Mac app to hand out yourself"
        "mac-application" -> "Mac application: the app as it is"
        else -> method
    }

    override fun createCenterPanel(): JComponent = panel {
        row("Export for:") { cell(methods).align(AlignX.FILL) }
        row("Folder:") {
            cell(out).align(AlignX.FILL).comment("Where the .ipa, the app or the package goes on Windows. Empty: ${p.folder.resolve("build").resolve("archive")}")
        }
    }
}

/** Tools > vMac-M > New Project of the Mac: one of xcode-new's templates, in a new folder. */
class NewMacProjectAction : VmacAction() {
    override fun actionPerformed(e: AnActionEvent) {
        val project = e.project ?: return
        val dialog = NewMacProjectDialog(project)
        if (!dialog.showAndGet())
            return
        val name = dialog.projectName
        val template = dialog.template
        PropertiesComponent.getInstance().setValue(OrganizationKey, dialog.organization, DefaultOrganization)
        MacJobs.run(project, "Making $name", VmacCommands.newProject(name, template, dialog.folder, dialog.organization, dialog.macproj)) { r ->
            val made = if (r.ok) NewProject.parse(r.output) else null
            if (made != null)
                finish(project, made, template)
        }
    }

    /** Shows the new project to the IDE and makes it the active one, where it is in the IDE's folder. */
    private fun finish(project: Project, made: NewProject, template: String) {
        val folder = try {
            Path.of(made.folder)
        } catch (_: InvalidPathException) {
            return
        }
        val workspace = MacWorkspace.getInstance(project)
        // Off the UI thread: the IDE reads the new folder from the disk, and looks for the projects again.
        com.intellij.openapi.application.ApplicationManager.getApplication().executeOnPooledThread {
            LocalFileSystem.getInstance().refreshAndFindFileByNioFile(folder)?.refresh(true, true)
            val root = workspace.root
            if (root == null || !MacProjectFinder.isInside(folder, root)) {
                VmacNotifications.info(project, "Made ${folder.fileName}", made.folder,
                    NotificationAction.createSimple("Open") { ProjectUtil.openOrImport(folder, null, true) })
                return@executeOnPooledThread
            }
            workspace.refreshNow()
            val p = workspace.projects.firstOrNull { MacProjectFinder.isInside(it.path, folder) }
            if (p == null) {
                // More than three folders below the IDE's: the project is there, but the vMac-M menu does not list it.
                VmacNotifications.info(project, "Made ${folder.fileName}", "${made.folder} is more than ${MacProjectFinder.MaxDepth} folders below this one, " +
                    "so the vMac-M menu does not list it. Open its folder to work on it.",
                    NotificationAction.createSimple("Open") { ProjectUtil.openOrImport(folder, null, true) })
                return@executeOnPooledThread
            }
            if (made.scheme.isNotEmpty() && p.defaultScheme.isEmpty())
                workspace.chooseScheme(p, made.scheme)
            // An iOS app runs in a simulated iPhone, as the project xcode-new makes for Visual Studio says too.
            if (template.startsWith("ios") && p.defaultDestination.isEmpty())
                workspace.chooseDestination(p, "simulator:iPhone 17")
            workspace.activate(p)
            VmacNotifications.info(project, "Made ${p.name}", "${made.folder} is the active project of the vMac-M menu.")
        }
    }

    companion object {
        const val OrganizationKey = "vMac-M.organization"
        const val DefaultOrganization = "com.example"
    }
}

class NewMacProjectDialog(private val project: Project) : DialogWrapper(project) {
    internal val nameField = JBTextField()
    private val templates = ComboBox(DefaultComboBoxModel(VmacCommands.Templates.map { it.first }.toTypedArray()))
    internal val folderField = com.intellij.openapi.ui.TextFieldWithBrowseButton()
    private val organizationField = JBTextField(PropertiesComponent.getInstance().getValue(NewMacProjectAction.OrganizationKey, NewMacProjectAction.DefaultOrganization))
    private val macprojBox = JBCheckBox("Add a project file for Visual Studio (.macproj)")

    val projectName: String get() = nameField.text.trim()
    val template: String get() = templates.selectedItem as? String ?: VmacCommands.Templates.first().first
    val folder: String get() = folderField.text.trim()
    val organization: String get() = organizationField.text.trim().ifEmpty { NewMacProjectAction.DefaultOrganization }
    val macproj: Boolean get() = macprojBox.isSelected

    init {
        title = "New Project of the Mac"
        setOKButtonText("Make")
        templates.renderer = textRenderer { id -> VmacCommands.Templates.firstOrNull { it.first == id }?.second ?: id }
        folderField.text = MacWorkspace.getInstance(project).root?.toString().orEmpty()
        folderField.addBrowseFolderListener(project, FileChooserDescriptorFactory.createSingleFolderDescriptor().withTitle("Folder for the New Project"))
        init()
    }

    override fun getPreferredFocusedComponent(): JComponent = nameField

    override fun createCenterPanel(): JComponent = panel {
        row("Name:") { cell(nameField).align(AlignX.FILL).focused() }
        row("Template:") { cell(templates).align(AlignX.FILL) }
        row("In folder:") {
            cell(folderField).align(AlignX.FILL).comment("The project gets a folder of its name there.")
        }
        row("Organization:") {
            cell(organizationField).align(AlignX.FILL).comment("The start of its bundle identifiers, such as com.example.")
        }
        row { cell(macprojBox) }
    }

    override fun doValidate(): ValidationInfo? = problem()

    /** What keeps the project from being made, with the field to change. */
    internal fun problem(): ValidationInfo? {
        val name = projectName
        if (name.isEmpty())
            return ValidationInfo("Give the project a name.", nameField)
        if (name.any { it in "\\/:*?\"<>|" })
            return ValidationInfo("A project's name is a folder's name: without \\ / : * ? \" < > |", nameField)
        val parent = try {
            Path.of(folder)
        } catch (_: InvalidPathException) {
            null
        }
        if (folder.isEmpty() || parent == null || !parent.isAbsolute)
            return ValidationInfo("Name the folder the project goes into, with its whole path.", folderField)
        if (java.nio.file.Files.exists(parent.resolve(name)) && (java.nio.file.Files.list(parent.resolve(name)).use { it.findAny().isPresent }))
            return ValidationInfo("${parent.resolve(name)} is there already and not empty.", nameField)
        return null
    }
}

/** Tools > vMac-M > Show Device Log: the log of the Mac or a simulated device, in a console until it is stopped. */
class DeviceLogAction : VmacAction() {
    override fun actionPerformed(e: AnActionEvent) {
        val project = e.project ?: return
        val workspace = MacWorkspace.getInstance(project)
        val p = workspace.activeProject
        val vm = workspace.vm(p)
        val current = p?.let { workspace.destination(it) } ?: Destinations.Mac
        com.intellij.openapi.application.ApplicationManager.getApplication().executeOnPooledThread {
            // "vmacmctl xcode-log" reads the log of this Mac and of a simulated device: macOS has no command for a connected device's.
            val places = workspace.destinations(vm, null).filter { !it.isBuildOnly && !it.isDevice }
            com.intellij.openapi.application.ApplicationManager.getApplication().invokeLater({
                val dialog = DeviceLogDialog(project, places, current)
                if (!dialog.showAndGet())
                    return@invokeLater
                val destination = dialog.destination
                VmacTasks.run(project, "Log of ${Destinations.text(destination, places)}", VmacCommands.log(vm, destination, dialog.process, dialog.level))
            }, project.disposed)
        }
    }
}

class DeviceLogDialog(project: Project, private val places: List<DestinationEntry>, current: String) : DialogWrapper(project) {
    private val destinations = ComboBox(DefaultComboBoxModel(places.map { it.value }.toTypedArray()))
    private val processField = JBTextField()
    private val levels = ComboBox(DefaultComboBoxModel(VmacCommands.LogLevels.toTypedArray()))

    val destination: String get() = destinations.selectedItem as? String ?: Destinations.Mac
    val process: String get() = processField.text.trim()
    val level: String get() = levels.selectedItem as? String ?: "default"

    init {
        title = "Show Device Log"
        setOKButtonText("Show")
        destinations.renderer = textRenderer { value -> Destinations.text(value, places) }
        destinations.selectedItem = places.firstOrNull { it.value.equals(current, ignoreCase = true) }?.value ?: Destinations.Mac
        init()
    }

    override fun createCenterPanel(): JComponent = panel {
        row("Log of:") { cell(destinations).align(AlignX.FILL) }
        row("Process:") {
            cell(processField).align(AlignX.FILL).comment("Only this program's lines, by its name. Empty: every program.")
        }
        row("Level:") {
            cell(levels).comment("info adds what programs note for themselves, debug what they write for their developers.")
        }
    }
}
