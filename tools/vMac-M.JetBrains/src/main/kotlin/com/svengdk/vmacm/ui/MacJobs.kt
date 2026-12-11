// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.ui

import com.intellij.execution.ExecutionException
import com.intellij.openapi.progress.ProgressIndicator
import com.intellij.openapi.progress.ProgressManager
import com.intellij.openapi.progress.Task
import com.intellij.openapi.project.Project
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.VmacNotifications
import com.svengdk.vmacm.VmacResult
import com.svengdk.vmacm.core.VmacCommands

/**
 * A run of vmacmctl in the background: the IDE's progress bar shows its last line and can cancel
 * it, and a failure becomes a notification in vmacmctl's own words.
 */
object MacJobs {
    /** Runs vmacmctl with [arguments]; [done] gets the result on the UI thread where it did not fail to start. */
    fun run(project: Project?, title: String, arguments: List<String>, done: ((VmacResult) -> Unit)? = null) {
        ProgressManager.getInstance().run(object : Task.Backgroundable(project, title, true) {
            private var result: VmacResult? = null
            private var failure: ExecutionException? = null

            override fun run(indicator: ProgressIndicator) {
                indicator.isIndeterminate = true
                try {
                    result = Vmac.getInstance().run(arguments, indicator) { line -> indicator.text2 = line }
                } catch (e: ExecutionException) {
                    failure = e
                }
            }

            override fun onFinished() {
                failure?.let { return VmacNotifications.failed(project, title, it) }
                val r = result ?: return
                if (!r.ok)
                    VmacNotifications.failed(project, title, r)
                done?.invoke(r)
            }
        })
    }

    /** Shows the VM the xcode commands work with: starts it where it is off, with its window, or brings its window up. */
    fun showMac(project: Project?, vm: String) = run(project, "Showing macOS", VmacCommands.show(vm))
}
