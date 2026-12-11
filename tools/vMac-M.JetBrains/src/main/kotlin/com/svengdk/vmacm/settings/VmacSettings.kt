// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.settings

import com.intellij.openapi.application.PathManager
import com.intellij.openapi.components.PersistentStateComponent
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.State
import com.intellij.openapi.components.Storage
import com.intellij.openapi.components.service
import com.intellij.util.messages.Topic
import com.intellij.util.xmlb.XmlSerializerUtil
import java.nio.file.Path

/** Tells who works with the settings that they changed. */
fun interface VmacSettingsListener {
    fun settingsChanged()

    companion object {
        val TOPIC: Topic<VmacSettingsListener> = Topic.create("vMac-M settings", VmacSettingsListener::class.java)
    }
}

/** What Settings > Tools > vMac-M keeps, for every project of this IDE. */
@Service(Service.Level.APP)
@State(name = "VMacMSettings", storages = [Storage("vMac-M.xml")])
class VmacSettings : PersistentStateComponent<VmacSettings.State> {
    class State {
        /** Another vMac-M's vmacmctl.exe. Empty: the one vMac-M registered for this Windows user, else the one on the PATH. */
        @JvmField
        var vmacmctlPath: String = ""

        /** The VM of projects that name none. Empty: vmacmctl picks it (the only VM, the only running one, or macos). */
        @JvmField
        var defaultVm: String = ""

        /** A build or debug session starts a VM that is off with its window instead of without one. */
        @JvmField
        var startWithWindow: Boolean = false

        /** Xcode's language server gives code completion in Swift and Objective-C files. */
        @JvmField
        var languageServer: Boolean = true

        /** Every message of code completion goes into [languageServerLogFile]. */
        @JvmField
        var languageServerLog: Boolean = false

        /** Every message of the debugger goes into [debugAdapterLogFile]. */
        @JvmField
        var debugAdapterLog: Boolean = false
    }

    private var current = State()

    override fun getState(): State = current

    override fun loadState(state: State) {
        XmlSerializerUtil.copyBean(state, current)
    }

    companion object {
        fun getInstance(): VmacSettings = service()

        /** The logs are in the IDE's own log folder (Help > Show Log in Explorer), not in a project: vMac-M would copy them to macOS. */
        val languageServerLogFile: Path get() = Path.of(PathManager.getLogPath(), "vmac-lsp.log")

        val debugAdapterLogFile: Path get() = Path.of(PathManager.getLogPath(), "vmac-dap.log")
    }
}
