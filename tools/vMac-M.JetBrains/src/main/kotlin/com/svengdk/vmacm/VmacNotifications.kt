// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm

import com.intellij.execution.ExecutionException
import com.intellij.notification.Notification
import com.intellij.notification.NotificationAction
import com.intellij.notification.NotificationGroupManager
import com.intellij.notification.NotificationType
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.fileEditor.OpenFileDescriptor
import com.intellij.openapi.options.ShowSettingsUtil
import com.intellij.openapi.project.Project
import com.intellij.openapi.vfs.LocalFileSystem
import com.intellij.testFramework.LightVirtualFile
import com.svengdk.vmacm.settings.VmacConfigurable
import java.lang.ref.WeakReference
import java.nio.file.Files

/** What the plugin tells the person: what happened and what to do, in a notification of the IDE. */
object VmacNotifications {
    const val Group = "vMac-M"

    private var missing = WeakReference<Notification>(null)
    private var toolsOff = WeakReference<Notification>(null)

    fun info(project: Project?, title: String, text: String, vararg actions: NotificationAction) {
        show(project, title, text, NotificationType.INFORMATION, *actions)
    }

    fun warn(project: Project?, title: String, text: String, vararg actions: NotificationAction) {
        show(project, title, text, NotificationType.WARNING, *actions)
    }

    fun error(project: Project?, title: String, text: String, vararg actions: NotificationAction) {
        show(project, title, text, NotificationType.ERROR, *actions)
    }

    /** Shows a notification and gives it back, for whoever takes it away again later. */
    fun show(project: Project?, title: String, text: String, type: NotificationType, vararg actions: NotificationAction): Notification {
        val n = NotificationGroupManager.getInstance().getNotificationGroup(Group).createNotification(title, escape(text), type)
        actions.forEach { n.addAction(it) }
        n.notify(project)
        return n
    }

    /** A notification's text is HTML: what vmacmctl said shows as it said it. */
    private fun escape(text: String): String = text.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;").replace("\n", "<br>")

    /** vmacmctl.exe is not there. One notification at a time says so, with the way to the guide and the settings. */
    fun missing(project: Project?) {
        synchronized(this) {
            missing.get()?.takeIf { !it.isExpired }?.let { return }
            missing = WeakReference(
                show(project, "vMac-M is not set up", Vmac.NotInstalled, NotificationType.WARNING, guideAction(),
                    NotificationAction.createSimple("Settings") { ShowSettingsUtil.getInstance().showSettingsDialog(project, VmacConfigurable::class.java) })
            )
        }
    }

    /** vMac-M's developer tools are off, so its xcode commands refuse to work. */
    fun developerToolsOff(project: Project?) {
        synchronized(this) {
            toolsOff.get()?.takeIf { !it.isExpired }?.let { return }
            toolsOff = WeakReference(
                show(project, "vMac-M's developer tools are off",
                    "Xcode in a VM needs vMac-M's developer tools. Turn them on in the Control Center under Settings > Developer tools, " +
                        "or run: vmacmsrvctl set --developer-tools on",
                    NotificationType.WARNING,
                    NotificationAction.createSimple("Open the Control Center") { startApp(project) },
                    guideAction())
            )
        }
    }

    /** Says that a command of vmacmctl failed, in vmacmctl's own words; the two cases with a known way out get their own notification. */
    fun failed(project: Project?, what: String, result: VmacResult) {
        when {
            result.cancelled -> return
            result.developerToolsOff -> developerToolsOff(project)
            else -> error(project, "$what did not work", result.message.ifEmpty { "vmacmctl ended with exit code ${result.exitCode}." })
        }
    }

    /** Says what went wrong where vmacmctl did not even start. */
    fun failed(project: Project?, what: String, e: ExecutionException) {
        if (e is VmacMissingException) missing(project) else error(project, "$what did not work", e.message ?: e.toString())
    }

    fun guideAction(): NotificationAction = NotificationAction.createSimple("Open the Guide") { Guide.open(null) }

    /** Starts vMac-M's app, off the UI thread: finding it asks Windows' registry. */
    fun startApp(project: Project?, vararg args: String) {
        ApplicationManager.getApplication().executeOnPooledThread {
            try {
                Vmac.getInstance().startApp(*args)
            } catch (e: ExecutionException) {
                failed(project, "Opening vMac-M", e)
            }
        }
    }
}

/**
 * The guide of the plugin: docs\JETBRAINS.md of the vMac-M that is installed, else the copy the
 * plugin carries, in an editor tab of the IDE.
 */
object Guide {
    const val Resource = "/guide/JETBRAINS.md"
    const val Title = "vMac-M in JetBrains IDEs.md"

    /** The guide's text as the plugin carries it. */
    fun bundledText(): String = Guide::class.java.getResourceAsStream(Resource)?.use { it.readBytes().toString(Charsets.UTF_8) }.orEmpty()

    fun open(project: Project?) {
        val target = project ?: com.intellij.openapi.project.ProjectManager.getInstance().openProjects.firstOrNull { !it.isDisposed } ?: return
        ApplicationManager.getApplication().executeOnPooledThread {
            // data\bin\vmacmctl.exe: the docs are two folders up, beside the data folder.
            val installed = Vmac.getInstance().cached()?.parent?.parent?.parent?.resolve("docs")?.resolve("JETBRAINS.md")?.takeIf { Files.isRegularFile(it) }
            val file = installed?.let { LocalFileSystem.getInstance().refreshAndFindFileByNioFile(it) }
            val text = if (file == null) bundledText() else ""
            ApplicationManager.getApplication().invokeLater({
                val shown = file ?: LightVirtualFile(Title, text).also { it.isWritable = false }
                OpenFileDescriptor(target, shown).navigate(true)
            }, target.disposed)
        }
    }
}
