// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.project

import com.intellij.openapi.project.Project
import com.intellij.openapi.startup.ProjectActivity
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.VmacNotifications
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.util.concurrent.atomic.AtomicBoolean

/**
 * As a project opens: finds its projects of the Mac and vMac-M's command line, off the UI
 * thread. A folder with a project of the Mac and no vMac-M gets a notification with the way to
 * set it up. On a system other than Windows the plugin says once that it does nothing there.
 */
class VmacStartup : ProjectActivity {
    override suspend fun execute(project: Project) {
        if (!Vmac.isSupported) {
            if (ToldAboutWindows.compareAndSet(false, true))
                VmacNotifications.info(project, "vMac-M", Vmac.WindowsOnly)
            return
        }
        withContext(Dispatchers.IO) {
            val workspace = MacWorkspace.getInstance(project)
            workspace.refreshNow()
            if (Vmac.getInstance().vmacmctl() == null && workspace.projects.isNotEmpty())
                VmacNotifications.missing(project)
        }
    }

    private companion object {
        val ToldAboutWindows = AtomicBoolean()
    }
}
