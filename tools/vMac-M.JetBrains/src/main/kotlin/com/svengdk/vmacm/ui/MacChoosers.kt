// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.ui

import com.intellij.execution.ExecutionException
import com.intellij.openapi.progress.ProgressIndicator
import com.intellij.openapi.progress.ProgressManager
import com.intellij.openapi.progress.Task
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.popup.JBPopupFactory
import com.svengdk.vmacm.VmacNotifications
import com.svengdk.vmacm.VmacResult
import com.svengdk.vmacm.core.DestinationEntry
import com.svengdk.vmacm.core.Destinations
import com.svengdk.vmacm.core.MacProject
import com.svengdk.vmacm.core.VmInfo
import com.svengdk.vmacm.project.MacWorkspace

/**
 * The lists that change the active project and the choices for it: scheme, configuration,
 * destination and VM. The status bar's and the toolbar's vMac-M menu open them.
 */
object MacChoosers {
    /** A line of a list: what it shows, and what choosing it does. */
    class Item(val text: String, val current: Boolean = false, val choose: () -> Unit)

    private fun show(project: Project, title: String, items: List<Item>) {
        if (project.isDisposed)
            return
        val popup = JBPopupFactory.getInstance().createPopupChooserBuilder(items)
            .setTitle(title)
            .setRenderer(textRenderer { it.text })
            .setNamerForFiltering { it.text }
            .setItemChosenCallback { it.choose() }
            .setSelectedValue(items.firstOrNull { it.current }, true)
            .setMovable(true)
            .createPopup()
        popup.showCenteredInCurrentWindow(project)
    }

    /** Does [load] off the UI thread under a progress the person can cancel, then [done] with its result on the UI thread. */
    private fun <T> load(project: Project, title: String, load: (ProgressIndicator) -> T, done: (T) -> Unit) {
        ProgressManager.getInstance().run(object : Task.Backgroundable(project, title, true) {
            private var result: T? = null
            private var failure: ExecutionException? = null

            override fun run(indicator: ProgressIndicator) {
                indicator.isIndeterminate = true
                try {
                    result = load(indicator)
                } catch (e: ExecutionException) {
                    failure = e
                }
            }

            override fun onSuccess() {
                val e = failure
                if (e != null) {
                    VmacNotifications.failed(project, title, e)
                    return
                }
                @Suppress("UNCHECKED_CAST")
                done(result as T)
            }
        })
    }

    fun project(project: Project) {
        val workspace = MacWorkspace.getInstance(project)
        val active = workspace.activeProject
        val items = workspace.projects.map { p ->
            Item("${p.name}   ${workspace.key(p)}", p == active) { workspace.activate(p) }
        } + Item("Look for Projects Again") {
            workspace.forgetLists()
            workspace.refresh()
        }
        show(project, "Project of the Mac", items)
    }

    fun scheme(project: Project, p: MacProject) {
        val workspace = MacWorkspace.getInstance(project)
        val current = workspace.scheme(p)
        val known = workspace.knownSchemes(p)
        val names = if (current.isNotEmpty() && current !in known) listOf(current) + known else known
        val items = ArrayList<Item>()
        items += Item("The First Scheme", current.isEmpty()) { workspace.chooseScheme(p, "") }
        names.mapTo(items) { name -> Item(name, name == current) { workspace.chooseScheme(p, name) } }
        // Xcode makes schemes it keeps in no file: only Xcode lists them all, which takes a running VM.
        items += Item("Ask Xcode for the Schemes") {
            load(project, "Asking Xcode for the schemes of ${p.name}", { workspace.askSchemes(p, it) }) { r: VmacResult ->
                if (r.ok) scheme(project, p) else VmacNotifications.failed(project, "Listing the schemes of ${p.name}", r)
            }
        }
        show(project, "Scheme of ${p.name}", items)
    }

    fun configuration(project: Project, p: MacProject) {
        val workspace = MacWorkspace.getInstance(project)
        val current = workspace.configuration(p)
        val names = listOf("Debug", "Release").let { if (current in it) it else it + current }
        show(project, "Configuration of ${p.name}", names.map { name -> Item(name, name == current) { workspace.chooseConfiguration(p, name) } })
    }

    fun destination(project: Project, p: MacProject) {
        val workspace = MacWorkspace.getInstance(project)
        val vm = workspace.vm(p)
        load(project, "Listing where ${p.name} can run", { workspace.destinations(vm, it) }) { list: List<DestinationEntry> ->
            val current = workspace.destination(p)
            val entries = if (list.any { it.value.equals(current, ignoreCase = true) }) list else list + DestinationEntry(current, Destinations.text(current, list))
            val items = entries.map { d -> Item(d.text, d.value.equals(current, ignoreCase = true)) { workspace.chooseDestination(p, d.value) } }.toMutableList()
            // The simulated and connected devices come from the running VM.
            if (!workspace.hasDeviceList(vm))
                items += Item("Show macOS, for Its Simulated and Connected Devices") { MacJobs.showMac(project, vm) }
            show(project, "Destination of ${p.name}", items)
        }
    }

    fun vm(project: Project, p: MacProject) {
        val workspace = MacWorkspace.getInstance(project)
        load(project, "Listing the VMs", { workspace.vms(it) }) { list: List<VmInfo> ->
            val current = workspace.vm(p)
            val items = ArrayList<Item>()
            items += Item("The Default VM", current.isEmpty()) { workspace.chooseVm(p, "") }
            list.filter { !it.isTemplate }.mapTo(items) { v ->
                Item(if (v.display == v.name) "${v.name}   ${v.statusText}" else "${v.display} (${v.name})   ${v.statusText}", v.name.equals(current, ignoreCase = true)) {
                    workspace.chooseVm(p, v.name)
                }
            }
            show(project, "VM of ${p.name}", items)
        }
    }
}
