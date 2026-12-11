// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm

import com.intellij.openapi.util.IconLoader
import javax.swing.Icon

object VmacIcons {
    /** vMac-M's mark, for its menu, its run configurations and its notifications. */
    @JvmField
    val Logo: Icon = IconLoader.getIcon("/icons/vmacm.svg", VmacIcons::class.java)

    /** The Virtual Macs window's button. */
    @JvmField
    val ToolWindow: Icon = IconLoader.getIcon("/icons/vmacmToolWindow.svg", VmacIcons::class.java)
}
