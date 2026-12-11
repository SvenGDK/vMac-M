// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.run

import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.application.ModalityState
import com.intellij.openapi.fileChooser.FileChooserDescriptorFactory
import com.intellij.openapi.options.SettingsEditor
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.ComboBox
import com.intellij.openapi.ui.TextFieldWithBrowseButton
import com.intellij.ui.RawCommandLineEditor
import com.intellij.ui.components.JBCheckBox
import com.intellij.ui.components.fields.ExpandableTextField
import com.intellij.ui.dsl.builder.AlignX
import com.intellij.ui.dsl.builder.panel
import com.svengdk.vmacm.VmacMissingException
import com.svengdk.vmacm.core.Destinations
import com.svengdk.vmacm.core.Texts
import com.svengdk.vmacm.project.MacWorkspace
import javax.swing.DefaultComboBoxModel
import javax.swing.JComponent

/**
 * The settings of a vMac-M run configuration. Each choice can stay empty, which takes what the
 * vMac-M menu shows for the project; the lists offer what is known of the project and of vMac-M.
 */
class VmacRunEditor(private val project: Project, private val isTests: Boolean) : SettingsEditor<VmacRunConfiguration>() {
    private val macProject = combo()
    private val scheme = combo()
    private val configuration = combo().also { setItems(it, listOf("", "Debug", "Release")) }
    internal val destination = combo()
    internal val vm = combo()
    private val arguments = RawCommandLineEditor()
    private val environment = ExpandableTextField({ Texts.environment(it).map { e -> "${e.key}=${e.value}" } }, { it.joinToString("; ") })
    private val workingFolder = TextFieldWithBrowseButton()
    private val buildFirst = JBCheckBox("Build first")
    private val tests = ExpandableTextField({ Texts.tests(it) }, { Texts.tests(it) })

    private fun combo(): ComboBox<String> = ComboBox<String>().also { it.isEditable = true }

    /** Puts [items] into a list and keeps what the field holds. */
    private fun setItems(box: ComboBox<String>, items: List<String>) {
        val text = text(box)
        box.model = DefaultComboBoxModel(items.distinct().toTypedArray())
        box.editor.item = text
    }

    private fun text(box: ComboBox<String>): String = (box.editor.item as? String ?: box.selectedItem as? String).orEmpty().trim()

    private fun setText(box: ComboBox<String>, value: String) {
        box.selectedItem = value
        box.editor.item = value
    }

    override fun createEditor(): JComponent {
        workingFolder.addBrowseFolderListener(project, FileChooserDescriptorFactory.createSingleFolderDescriptor().withTitle("Working Folder"))
        val workspace = MacWorkspace.getInstance(project)
        setItems(macProject, listOf("") + workspace.projects.map { workspace.key(it) })
        macProject.addActionListener { fillSchemes() }
        fillLists()
        return panel {
            row("Project of the Mac:") {
                cell(macProject).align(AlignX.FILL)
                    .comment("An Xcode project, an Xcode workspace or a Swift package of this folder. Empty: the active project of the vMac-M menu.")
            }
            row("Scheme:") {
                cell(scheme).align(AlignX.FILL).comment("Empty: the scheme the vMac-M menu shows for the project, or the project's first one.")
            }
            row("Configuration:") {
                cell(configuration).comment("Empty: the configuration of the vMac-M menu, Debug at first.")
            }
            row("Destination:") {
                cell(destination).align(AlignX.FILL).comment("mac, simulator:NAME, device:ID or generic:PLATFORM. Empty: the destination of the vMac-M menu.")
            }
            row("VM:") {
                cell(vm).comment("Empty: the VM of the vMac-M menu, or the default VM.")
            }
            if (isTests) {
                row("Tests:") {
                    cell(tests).align(AlignX.FILL).comment("Only these tests, as Target/Suite/test, separated by semicolons. Empty: every test.")
                }
            } else {
                row("Arguments:") {
                    cell(arguments).align(AlignX.FILL)
                }
                row("Environment:") {
                    cell(environment).align(AlignX.FILL).comment("NAME=VALUE, separated by semicolons: what the program gets in macOS.")
                }
                row("Working folder:") {
                    cell(workingFolder).align(AlignX.FILL).comment("The folder of Windows a Mac program runs in. Empty: the project's folder.")
                }
                row {
                    cell(buildFirst).comment("Off starts what the last build made.")
                }
            }
        }
    }

    /** The schemes known of the project the field names. */
    private fun fillSchemes() {
        val workspace = MacWorkspace.getInstance(project)
        val p = workspace.resolve(text(macProject))
        setItems(scheme, listOf("") + (p?.let { workspace.knownSchemes(it) } ?: emptyList()))
    }

    /** The destinations and VMs come from vmacmctl, off the UI thread; the fields work before they arrive. */
    private fun fillLists() {
        fillSchemes()
        setItems(destination, listOf("") + Destinations.Always.map { it.value })
        val workspace = MacWorkspace.getInstance(project)
        val chosenVm = workspace.vm(workspace.resolve(text(macProject)))
        ApplicationManager.getApplication().executeOnPooledThread {
            // A page that was closed meanwhile asks vmacmctl for nothing more.
            if (closed)
                return@executeOnPooledThread
            val vms = try {
                workspace.vms(null).filter { !it.isTemplate }.map { it.name }
            } catch (_: VmacMissingException) {
                emptyList()
            }
            if (closed)
                return@executeOnPooledThread
            val destinations = workspace.destinations(chosenVm, null).map { it.value }
            ApplicationManager.getApplication().invokeLater({
                if (!closed) {
                    setItems(vm, listOf("") + vms)
                    setItems(destination, listOf("") + destinations)
                }
            }, ModalityState.any())
        }
    }

    @Volatile
    private var closed = false

    override fun disposeEditor() {
        closed = true
    }

    override fun resetEditorFrom(s: VmacRunConfiguration) {
        setText(macProject, s.macProject)
        fillSchemes()
        setText(scheme, s.scheme)
        setText(configuration, s.configuration)
        setText(destination, s.destination)
        setText(vm, s.vm)
        arguments.text = s.arguments
        environment.text = Texts.environment(s.environment)
        workingFolder.text = s.workingFolder
        buildFirst.isSelected = s.buildFirst
        tests.text = Texts.tests(s.tests)
    }

    override fun applyEditorTo(s: VmacRunConfiguration) {
        s.macProject = text(macProject)
        s.scheme = text(scheme)
        s.configuration = text(configuration)
        s.destination = text(destination)
        s.vm = text(vm)
        if (isTests) {
            s.tests = Texts.tests(tests.text)
        } else {
            s.arguments = arguments.text.trim()
            s.environment = Texts.environment(environment.text)
            s.workingFolder = workingFolder.text.trim()
            s.buildFirst = buildFirst.isSelected
        }
    }
}
