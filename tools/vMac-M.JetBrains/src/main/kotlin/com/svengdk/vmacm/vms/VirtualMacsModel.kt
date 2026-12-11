// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.vms

import com.intellij.openapi.progress.ProgressIndicator
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.VmacMissingException
import com.svengdk.vmacm.VmacResult
import com.svengdk.vmacm.core.SnapshotInfo
import com.svengdk.vmacm.core.VmInfo
import com.svengdk.vmacm.core.VmacCommands
import java.util.concurrent.ConcurrentHashMap

/**
 * vMac-M's VMs as the Virtual Macs window shows them: the list "vmacmctl list -a" gives, which
 * VMs a command is working on, and what each command needs of a VM's state. It knows nothing of
 * the window, and every call that runs vmacmctl belongs off the UI thread.
 */
class VirtualMacsModel {
    @Volatile
    var vms: List<VmInfo> = emptyList()
        private set

    /** Why the list is empty, for the window to say; empty where it has VMs. */
    @Volatile
    var problem: String = ""
        private set

    private val busy: MutableSet<String> = ConcurrentHashMap.newKeySet()

    /** Asks vmacmctl for the VMs; says whether the list or its problem changed. */
    fun refresh(): Boolean {
        val beforeVms = vms
        val beforeProblem = problem
        val r = try {
            Vmac.getInstance().run(VmacCommands.listVms(), null, ListTimeoutMillis)
        } catch (_: VmacMissingException) {
            vms = emptyList()
            problem = Vmac.NotInstalled
            return beforeVms != vms || beforeProblem != problem
        }
        if (!r.ok) {
            vms = emptyList()
            problem = "vMac-M did not list its VMs: ${r.message}"
        } else {
            vms = VmInfo.parseList(r.output)
            problem = if (vms.isEmpty()) "There is no VM yet. New VM makes one." else ""
        }
        return beforeVms != vms || beforeProblem != problem
    }

    fun find(name: String): VmInfo? = vms.firstOrNull { it.name.equals(name, ignoreCase = true) }

    /** Whether a command is working on the VM now: its other commands wait for it. */
    fun isBusy(vm: VmInfo): Boolean = vm.name.lowercase() in busy

    /** Runs a command of vmacmctl for a VM, which is busy meanwhile. */
    @Throws(VmacMissingException::class)
    fun act(vm: VmInfo, arguments: List<String>, indicator: ProgressIndicator?): VmacResult {
        busy += vm.name.lowercase()
        try {
            return Vmac.getInstance().run(arguments, indicator) { line -> indicator?.text2 = line }
        } finally {
            busy -= vm.name.lowercase()
        }
    }

    /** A VM's snapshots; none where vmacmctl lists none or fails. */
    fun snapshots(vm: VmInfo): List<SnapshotInfo> {
        val r = try {
            Vmac.getInstance().run(VmacCommands.snapshotList(vm.name), null, ListTimeoutMillis)
        } catch (_: VmacMissingException) {
            return emptyList()
        }
        return if (r.ok) SnapshotInfo.parseList(r.output) else emptyList()
    }

    companion object {
        const val ListTimeoutMillis = 60_000

        fun canStart(vm: VmInfo): Boolean = vm.isOff
        fun canResume(vm: VmInfo): Boolean = vm.isPaused
        fun canPause(vm: VmInfo): Boolean = vm.isRunning
        fun canShow(vm: VmInfo): Boolean = vm.isRunning
        fun canRestart(vm: VmInfo): Boolean = vm.isRunning
        fun canShutDown(vm: VmInfo): Boolean = vm.isOn
        fun canReset(vm: VmInfo): Boolean = vm.isRunning

        /** Snapshots and backups work on a VM's disk, which must be at rest. */
        fun needsOff(vm: VmInfo): Boolean = vm.isOff

        /** vMac-M's tools go into a macOS that runs. */
        fun canInstallTools(vm: VmInfo): Boolean = vm.isRunning
    }
}
