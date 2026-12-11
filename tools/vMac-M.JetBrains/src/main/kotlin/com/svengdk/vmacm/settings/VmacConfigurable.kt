// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.settings

import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.application.ModalityState
import com.intellij.openapi.fileChooser.FileChooserDescriptorFactory
import com.intellij.openapi.options.BoundConfigurable
import com.intellij.openapi.ui.DialogPanel
import com.intellij.openapi.ui.TextFieldWithBrowseButton
import com.intellij.openapi.ui.popup.JBPopupFactory
import com.intellij.ui.awt.RelativePoint
import com.intellij.ui.components.JBTextField
import com.intellij.ui.dsl.builder.AlignX
import com.intellij.ui.dsl.builder.bindSelected
import com.intellij.ui.dsl.builder.bindText
import com.intellij.ui.dsl.builder.columns
import com.intellij.ui.dsl.builder.panel
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.VmacMissingException
import com.svengdk.vmacm.core.VmInfo
import com.svengdk.vmacm.core.VmacCommands
import javax.swing.JLabel

/** Settings > Tools > vMac-M. */
class VmacConfigurable : BoundConfigurable("vMac-M") {
    private val foundLabel = JLabel(" ")
    private lateinit var vmField: JBTextField

    override fun createPanel(): DialogPanel {
        val s = VmacSettings.getInstance().state
        val result = panel {
            if (!Vmac.isSupported) {
                row { label(Vmac.WindowsOnly) }
            }
            row("vmacmctl.exe:") {
                val field = TextFieldWithBrowseButton()
                field.addBrowseFolderListener(null, FileChooserDescriptorFactory.createSingleFileDescriptor("exe").withTitle("vmacmctl.exe of vMac-M"))
                cell(field).bindText(s::vmacmctlPath).align(AlignX.FILL)
                    .comment("Another vMac-M's vmacmctl.exe. Empty: the one vMac-M registered for this Windows user as its developer tools came on, else the one on the PATH.")
            }
            row("") { cell(foundLabel) }
            row("Default VM:") {
                vmField = textField().bindText(s::defaultVm).columns(24)
                    .comment("The VM of projects that name none. Empty: the default VM of Visual Studio's options where you set one, else the only VM, " +
                        "the only running one, or the one named macos.").component
                button("Choose...") { chooseVm(it.source as? java.awt.Component) }
            }
            row {
                checkBox("Start VMs with a window").bindSelected(s::startWithWindow)
                    .comment("A build, a code completion session or a debug session starts a VM that is off with its window instead of without one.")
            }
            group("Code Completion") {
                row {
                    checkBox("Xcode's language server for Swift and Objective-C files").bindSelected(s::languageServer)
                        .comment("Completion, documentation, navigation, rename and errors as you type, from Xcode in the VM.")
                }
                row {
                    checkBox("Language server log").bindSelected(s::languageServerLog)
                        .comment("Writes every message of code completion to ${VmacSettings.languageServerLogFile}")
                }
            }
            group("Debugging") {
                row {
                    checkBox("Debug adapter log").bindSelected(s::debugAdapterLog)
                        .comment("Writes every message of the debugger to ${VmacSettings.debugAdapterLogFile}")
                }
            }
        }
        showFound()
        return result
    }

    override fun apply() {
        super.apply()
        Vmac.getInstance().forget()
        showFound()
        ApplicationManager.getApplication().messageBus.syncPublisher(VmacSettingsListener.TOPIC).settingsChanged()
    }

    /** Says which vmacmctl.exe the IDE uses with the settings as they are saved. */
    private fun showFound() {
        if (!Vmac.isSupported)
            return
        val modality = ModalityState.any()
        ApplicationManager.getApplication().executeOnPooledThread {
            val tool = Vmac.getInstance().vmacmctl()
            ApplicationManager.getApplication().invokeLater({
                foundLabel.text = if (tool != null) "The IDE uses $tool" else "The IDE finds no vmacmctl.exe: turn on vMac-M's developer tools, or name the file here."
            }, modality)
        }
    }

    /** Lists the VMs of vMac-M to pick the default from. */
    private fun chooseVm(anchor: java.awt.Component?) {
        if (anchor == null)
            return
        val modality = ModalityState.stateForComponent(anchor)
        ApplicationManager.getApplication().executeOnPooledThread {
            val names = try {
                val r = Vmac.getInstance().run(VmacCommands.listVms(), null, 60_000)
                if (r.ok) VmInfo.parseList(r.output).filter { !it.isTemplate } else emptyList()
            } catch (_: VmacMissingException) {
                emptyList()
            }
            ApplicationManager.getApplication().invokeLater({
                if (!anchor.isShowing)
                    return@invokeLater
                if (names.isEmpty()) {
                    foundLabel.text = "vMac-M listed no VM."
                    return@invokeLater
                }
                JBPopupFactory.getInstance().createPopupChooserBuilder(names.map { it.name })
                    .setTitle("Default VM")
                    .setItemChosenCallback { vmField.text = it }
                    .createPopup()
                    .show(RelativePoint.getSouthWestOf(anchor as javax.swing.JComponent))
            }, modality)
        }
    }
}
