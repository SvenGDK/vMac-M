// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.actions

import com.intellij.execution.ExecutionException
import com.intellij.ide.actions.RevealFileAction
import com.intellij.notification.NotificationAction
import com.intellij.openapi.actionSystem.AnActionEvent
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.fileChooser.FileChooserFactory
import com.intellij.openapi.fileChooser.FileSaverDescriptor
import com.intellij.openapi.fileEditor.OpenFileDescriptor
import com.intellij.openapi.progress.ProgressIndicator
import com.intellij.openapi.progress.ProgressManager
import com.intellij.openapi.progress.Task
import com.intellij.openapi.project.Project
import com.intellij.openapi.ui.DialogWrapper
import com.intellij.openapi.ui.InputValidator
import com.intellij.openapi.ui.Messages
import com.intellij.openapi.ui.ValidationInfo
import com.intellij.openapi.ui.popup.JBPopupFactory
import com.intellij.openapi.vfs.LocalFileSystem
import com.svengdk.vmacm.ui.textRenderer
import com.intellij.ui.components.JBScrollPane
import com.intellij.ui.components.JBTextArea
import com.intellij.ui.components.JBTextField
import com.intellij.ui.dsl.builder.Align
import com.intellij.ui.dsl.builder.AlignX
import com.intellij.ui.dsl.builder.panel
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.VmacNotifications
import com.svengdk.vmacm.VmacResult
import com.svengdk.vmacm.core.Json
import com.svengdk.vmacm.core.SimulatorInfo
import com.svengdk.vmacm.core.VmacCommands
import com.svengdk.vmacm.project.MacWorkspace
import com.svengdk.vmacm.run.VmacTasks
import com.svengdk.vmacm.ui.MacJobs
import java.io.IOException
import java.nio.file.Files
import java.nio.file.InvalidPathException
import java.nio.file.Path
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter
import javax.swing.JComponent

/**
 * An action on a simulated device of Xcode's Simulator, through "vmacmctl xcode-simulator". It
 * lists the VM's simulated devices first, with the active destination's device picked, and works
 * on the one chosen.
 */
abstract class SimulatorAction : VmacAction() {
    final override fun actionPerformed(e: AnActionEvent) {
        val project = e.project ?: return
        val workspace = MacWorkspace.getInstance(project)
        val active = workspace.activeProject
        val vm = workspace.vm(active)
        val destination = active?.let { workspace.destination(it) }.orEmpty()
        ProgressManager.getInstance().run(object : Task.Backgroundable(project, "Listing the simulated devices", true) {
            private var result: VmacResult? = null
            private var failure: ExecutionException? = null

            override fun run(indicator: ProgressIndicator) {
                indicator.isIndeterminate = true
                try {
                    result = Vmac.getInstance().run(VmacCommands.simulators(vm), indicator)
                } catch (ex: ExecutionException) {
                    failure = ex
                }
            }

            override fun onFinished() {
                failure?.let { return VmacNotifications.failed(project, title, it) }
                val r = result ?: return
                if (!r.ok)
                    return VmacNotifications.failed(project, title, r)
                val devices = SimulatorInfo.parseList(r.output)
                if (devices.isEmpty())
                    return VmacNotifications.info(project, "No simulated devices", "Xcode's Simulator has no device in this VM. Xcode's Settings > Components installs the systems for them.")
                choose(project, devices, destination) { perform(project, it, vm) }
            }
        })
    }

    private fun choose(project: Project, devices: List<SimulatorInfo>, destination: String, then: (SimulatorInfo) -> Unit) {
        // The destination names a simulator by its ID, or by its name where only one has it.
        val wanted = destination.substringAfter("simulator:", "")
        val picked = devices.firstOrNull { wanted.isNotEmpty() && (it.id.equals(wanted, ignoreCase = true) || it.name == wanted) }
        JBPopupFactory.getInstance().createPopupChooserBuilder(devices)
            .setTitle(templatePresentation.text.removeSuffix("..."))
            .setRenderer(textRenderer { it.label })
            .setNamerForFiltering { it.label }
            .setSelectedValue(picked, true)
            .setItemChosenCallback(then)
            .createPopup()
            .showCenteredInCurrentWindow(project)
    }

    protected abstract fun perform(project: Project, device: SimulatorInfo, vm: String)
}

class SimulatorBootAction : SimulatorAction() {
    override fun perform(project: Project, device: SimulatorInfo, vm: String) =
        MacJobs.run(project, "Starting the simulated ${device.name}", VmacCommands.simulator("boot", device.id, vm))
}

class SimulatorShutdownAction : SimulatorAction() {
    override fun perform(project: Project, device: SimulatorInfo, vm: String) =
        MacJobs.run(project, "Shutting down the simulated ${device.name}", VmacCommands.simulator("shutdown", device.id, vm))
}

class SimulatorEraseAction : SimulatorAction() {
    override fun perform(project: Project, device: SimulatorInfo, vm: String) {
        val answer = Messages.showOkCancelDialog(project,
            "Erase the simulated ${device.name}? Its apps and everything they keep are gone, as on a device set up anew.",
            "vMac-M", "Erase", Messages.getCancelButton(), Messages.getWarningIcon())
        if (answer == Messages.OK)
            MacJobs.run(project, "Erasing the simulated ${device.name}", VmacCommands.simulator("erase", device.id, vm))
    }
}

class SimulatorScreenshotAction : SimulatorAction() {
    override fun perform(project: Project, device: SimulatorInfo, vm: String) {
        MacJobs.run(project, "Taking a picture of the simulated ${device.name}", VmacCommands.simulatorScreenshot(device.id, "", vm)) { r ->
            if (!r.ok)
                return@run
            // The command prints the file it wrote.
            val file = r.output.lines().map { it.trim() }.lastOrNull { it.endsWith(".png", ignoreCase = true) } ?: return@run
            VmacNotifications.info(project, "Picture of the simulated ${device.name}", file,
                NotificationAction.createSimple("Open") { open(project, file) },
                NotificationAction.createSimple("Show in Explorer") { reveal(file) })
        }
    }

    private fun open(project: Project, file: String) {
        // Looked up off the UI thread: the picture is new to the IDE.
        ApplicationManager.getApplication().executeOnPooledThread {
            val found = LocalFileSystem.getInstance().refreshAndFindFileByPath(file.replace('\\', '/')) ?: return@executeOnPooledThread
            ApplicationManager.getApplication().invokeLater({ OpenFileDescriptor(project, found).navigate(true) }, project.disposed)
        }
    }
}

class SimulatorRecordAction : SimulatorAction() {
    override fun perform(project: Project, device: SimulatorInfo, vm: String) {
        val name = "${device.name} ${LocalDateTime.now().format(DateTimeFormatter.ofPattern("yyyy-MM-dd HH.mm.ss"))}.mp4"
        val descriptor = FileSaverDescriptor("Record the Simulated ${device.name}", "The video goes into this file until you stop the recording.", "mp4")
        val videos = Path.of(System.getProperty("user.home"), "Videos").takeIf { Files.isDirectory(it) }
        val target = FileChooserFactory.getInstance().createSaveFileDialog(descriptor, project).save(videos, name) ?: return
        val file = target.file.absolutePath
        VmacTasks.run(project, "Recording ${device.name}", VmacCommands.simulatorRecord(device.id, file, 0, vm)) { _, _ ->
            if (Files.isRegularFile(Path.of(file)))
                VmacNotifications.info(project, "Video of the simulated ${device.name}", file, NotificationAction.createSimple("Show in Explorer") { reveal(file) })
        }
        VmacNotifications.info(project, "Recording the simulated ${device.name}", "Stop in the Run window ends the recording and saves $file")
    }
}

class SimulatorOpenUrlAction : SimulatorAction() {
    override fun perform(project: Project, device: SimulatorInfo, vm: String) {
        val url = Messages.showInputDialog(project, "The address to open in the simulated ${device.name}: a web page, or an app's own link.", "Open URL in the Simulator",
            null, "https://", object : InputValidator {
                override fun checkInput(inputString: String): Boolean = Regex("""^[A-Za-z][A-Za-z0-9+.-]*:.+""").matches(inputString.trim())
                override fun canClose(inputString: String): Boolean = checkInput(inputString)
            })?.trim() ?: return
        MacJobs.run(project, "Opening $url in the simulated ${device.name}", VmacCommands.simulatorOpenUrl(device.id, url, vm))
    }
}

class SimulatorPushAction : SimulatorAction() {
    override fun perform(project: Project, device: SimulatorInfo, vm: String) {
        val dialog = PushDialog(project, device)
        if (!dialog.showAndGet())
            return
        val payload = try {
            Files.createTempFile("vmac-push-", ".json").also { Files.writeString(it, dialog.payload) }
        } catch (e: IOException) {
            return VmacNotifications.error(project, "Sending the push notification did not work", "The file for it could not be written: ${e.message}")
        }
        MacJobs.run(project, "Sending a push notification to ${dialog.bundleId}", VmacCommands.simulatorPush(device.id, dialog.bundleId, payload.toString(), vm)) {
            try {
                Files.deleteIfExists(payload)
            } catch (_: IOException) {
            }
        }
    }
}

/** The app that gets a test push notification, and what the notification says, as Apple's JSON for it. */
class PushDialog(project: Project, private val device: SimulatorInfo) : DialogWrapper(project) {
    internal val bundleField = JBTextField(com.intellij.ide.util.PropertiesComponent.getInstance().getValue(BundleKey, ""))
    internal val payloadArea = JBTextArea(DefaultPayload, 10, 60)

    val bundleId: String get() = bundleField.text.trim()
    val payload: String get() = payloadArea.text

    init {
        title = "Send Push Notification to the Simulated ${device.name}"
        setOKButtonText("Send")
        init()
    }

    override fun getPreferredFocusedComponent(): JComponent = bundleField

    override fun createCenterPanel(): JComponent = panel {
        row("App:") {
            cell(bundleField).align(AlignX.FILL).comment("The app's bundle identifier, such as com.example.MyApp. The app must be installed in the device.")
        }
        row("Notification:") {
            cell(JBScrollPane(payloadArea)).align(Align.FILL)
        }.resizableRow()
    }

    override fun doValidate(): ValidationInfo? = problem()

    /** What keeps the notification from being sent, with the field to change. */
    internal fun problem(): ValidationInfo? {
        if (!Regex("""[A-Za-z0-9][A-Za-z0-9.-]*""").matches(bundleId))
            return ValidationInfo("Name the app by its bundle identifier, such as com.example.MyApp.", bundleField)
        if (Json.parse(payload)?.isJsonObject != true)
            return ValidationInfo("The notification is a JSON object with \"aps\" in it.", payloadArea)
        return null
    }

    override fun doOKAction() {
        com.intellij.ide.util.PropertiesComponent.getInstance().setValue(BundleKey, bundleId)
        super.doOKAction()
    }

    companion object {
        const val BundleKey = "vMac-M.push.bundle"
        const val DefaultPayload = "{\n  \"aps\": {\n    \"alert\": { \"title\": \"Hello\", \"body\": \"A test notification from vMac-M\" },\n    \"sound\": \"default\"\n  }\n}\n"
    }
}

private fun reveal(file: String) {
    try {
        RevealFileAction.openFile(Path.of(file))
    } catch (_: InvalidPathException) {
    }
}
