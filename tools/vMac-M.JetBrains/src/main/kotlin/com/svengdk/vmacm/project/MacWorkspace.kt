// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.project

import com.intellij.openapi.Disposable
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.components.PersistentStateComponent
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.State
import com.intellij.openapi.components.Storage
import com.intellij.openapi.components.StoragePathMacros
import com.intellij.openapi.components.service
import com.intellij.openapi.progress.ProgressIndicator
import com.intellij.openapi.project.Project
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.openapi.vfs.VirtualFileManager
import com.intellij.openapi.vfs.newvfs.BulkFileListener
import com.intellij.openapi.vfs.newvfs.events.VFileEvent
import com.intellij.util.Alarm
import com.intellij.util.messages.Topic
import com.intellij.util.xmlb.annotations.Attribute
import com.intellij.util.xmlb.annotations.Tag
import com.intellij.util.xmlb.annotations.XCollection
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.VmacResult
import com.svengdk.vmacm.core.DestinationEntry
import com.svengdk.vmacm.core.Destinations
import com.svengdk.vmacm.core.Json
import com.svengdk.vmacm.core.MacProject
import com.svengdk.vmacm.core.MacProjectFinder
import com.svengdk.vmacm.core.MacTarget
import com.svengdk.vmacm.core.SchemeFiles
import com.svengdk.vmacm.core.VmInfo
import com.svengdk.vmacm.core.VmacCommands
import com.svengdk.vmacm.settings.VmacSettings
import java.nio.file.InvalidPathException
import java.nio.file.Path
import java.util.concurrent.ConcurrentHashMap

/** Tells the status bar, the toolbar and the language server that the projects of the Mac or the choices for them changed. */
fun interface MacWorkspaceListener {
    fun macProjectsChanged()

    companion object {
        @Topic.ProjectLevel
        val TOPIC: Topic<MacWorkspaceListener> = Topic.create("vMac-M projects of the Mac", MacWorkspaceListener::class.java)
    }
}

/**
 * The projects of the Mac in the folder the IDE has open, the active one, and what the person
 * chose for each: scheme, configuration, destination and VM. The choices are the person's own
 * and stay in the workspace file, which no version control takes.
 */
@Service(Service.Level.PROJECT)
@State(name = "VMacMProjects", storages = [Storage(StoragePathMacros.WORKSPACE_FILE)])
class MacWorkspace(private val project: Project) : PersistentStateComponent<MacWorkspace.State>, Disposable {
    /** What the person chose for one project. An empty value is the project's own default. */
    @Tag("project")
    class Choice {
        /** The project, relative to the IDE's folder where it is inside. */
        @Attribute
        @JvmField
        var path: String = ""

        @Attribute
        @JvmField
        var scheme: String = ""

        @Attribute
        @JvmField
        var configuration: String = ""

        @Attribute
        @JvmField
        var destination: String = ""

        @Attribute
        @JvmField
        var vm: String = ""
    }

    class State {
        /** The active project, as [Choice.path] names projects. */
        @Attribute
        @JvmField
        var active: String = ""

        @XCollection(style = XCollection.Style.v2)
        @JvmField
        var projects: MutableList<Choice> = ArrayList()
    }

    private var state = State()

    @Volatile
    private var found: List<MacProject> = emptyList()

    @Volatile
    private var looked = false

    private val alarm = Alarm(Alarm.ThreadToUse.POOLED_THREAD, this)

    /** What Xcode answered about each project's schemes, until the IDE closes the project. */
    private val askedSchemes = ConcurrentHashMap<String, List<String>>()

    /** Each VM's destinations as last listed, with the time. */
    private val listedDestinations = ConcurrentHashMap<String, Pair<Long, List<DestinationEntry>>>()

    init {
        project.messageBus.connect(this).subscribe(VirtualFileManager.VFS_CHANGES, object : BulkFileListener {
            override fun after(events: List<VFileEvent>) {
                if (events.any { concerns(it.path) })
                    refresh()
            }
        })
    }

    override fun getState(): State = state

    override fun loadState(state: State) {
        this.state = state
    }

    override fun dispose() {
    }

    // ------------------------------------------------------------------ the projects

    /** The projects of the Mac the last look found. */
    val projects: List<MacProject> get() = found

    /** Whether the folder was looked through at least once. */
    val isLoaded: Boolean get() = looked

    /** The folder the IDE has open: a solution's folder in Rider. */
    val root: Path?
        get() = try {
            project.basePath?.let { Path.of(it) }
        } catch (_: InvalidPathException) {
            null
        }

    /** Looks for the projects again, soon and off the UI thread. */
    fun refresh() {
        if (project.isDisposed || !Vmac.isSupported)
            return
        alarm.cancelAllRequests()
        alarm.addRequest({ refreshNow() }, 300)
    }

    /** Looks for the projects now, on the caller's thread. */
    fun refreshNow() {
        val before = found
        val now = root?.let { MacProjectFinder.find(it) } ?: emptyList()
        found = now
        val first = !looked
        looked = true
        if (first || before != now)
            fireChanged()
    }

    private fun fireChanged() {
        ApplicationManager.getApplication().invokeLater({
            project.messageBus.syncPublisher(MacWorkspaceListener.TOPIC).macProjectsChanged()
        }, project.disposed)
    }

    /** Whether a change to this file can change the list of projects or their schemes. */
    private fun concerns(path: String): Boolean {
        val name = path.substringAfterLast('/').substringAfterLast('\\').lowercase()
        return name == "package.swift" || name.endsWith(".macproj") || name.endsWith(".macproj.user") || name.endsWith(".xcodeproj") ||
            name.endsWith(".xcworkspace") || name.endsWith(".xcscheme")
    }

    /** How the choices name a project: relative to the IDE's folder with forward slashes, else its whole path. */
    fun key(p: MacProject): String = relative(p.path)

    private fun relative(path: Path): String {
        val base = root
        if (base != null && MacProjectFinder.isInside(path, base)) {
            val rel = base.toAbsolutePath().normalize().relativize(path.toAbsolutePath().normalize()).toString().replace('\\', '/')
            return rel.ifEmpty { "." }
        }
        return path.toString()
    }

    /** The project the toolbar, the status bar and the vMac-M menu work on: the chosen one, else the first. */
    val activeProject: MacProject?
        get() {
            val all = found
            return all.firstOrNull { key(it) == state.active } ?: all.firstOrNull()
        }

    fun activate(p: MacProject) {
        if (state.active == key(p))
            return
        state.active = key(p)
        fireChanged()
    }

    /** The project whose folder holds [file]: the one deepest in, where projects are inside each other. */
    fun projectOf(file: VirtualFile?): MacProject? {
        if (file == null || !file.isInLocalFileSystem)
            return null
        val path = try {
            Path.of(file.path)
        } catch (_: InvalidPathException) {
            return null
        }
        // The project itself, where the file is its .xcodeproj, .xcworkspace or Package.swift
        found.firstOrNull { MacProjectFinder.key(it.path) == MacProjectFinder.key(path) || MacProjectFinder.isInside(path, it.path) && it.path != it.folder }
            ?.let { return it }
        return found.filter { it.holds(path) }.maxByOrNull { MacProjectFinder.key(it.folder).length }
    }

    /**
     * The project a run configuration names: a path relative to the IDE's folder or a whole one, of
     * an .xcworkspace, an .xcodeproj, a Package.swift or a package's folder. Empty: the active project.
     */
    fun resolve(named: String): MacProject? {
        if (named.isBlank())
            return activeProject
        val path = try {
            val p = Path.of(named.trim())
            if (p.isAbsolute) p else root?.resolve(p)?.normalize()
        } catch (_: InvalidPathException) {
            null
        } ?: return null
        val wanted = MacProjectFinder.at(path) ?: return null
        return found.firstOrNull { MacProjectFinder.key(it.path) == MacProjectFinder.key(wanted.path) && it.kind == wanted.kind } ?: wanted
    }

    // ------------------------------------------------------------------ the choices

    private fun choice(p: MacProject, create: Boolean): Choice? {
        val key = key(p)
        state.projects.firstOrNull { it.path == key }?.let { return it }
        if (!create)
            return null
        return Choice().also {
            it.path = key
            state.projects.add(it)
        }
    }

    /** The scheme: the chosen one, else the .macproj's; empty for Xcode's first scheme. */
    fun scheme(p: MacProject): String = choice(p, false)?.scheme?.ifEmpty { null } ?: p.defaultScheme

    fun configuration(p: MacProject): String = choice(p, false)?.configuration?.ifEmpty { null } ?: p.defaultConfiguration.ifEmpty { "Debug" }

    fun destination(p: MacProject): String = choice(p, false)?.destination?.ifEmpty { null } ?: p.defaultDestination.ifEmpty { Destinations.Mac }

    /** The VM: the chosen one, else the .macproj's, else the default VM of the settings; empty where vmacmctl picks it. */
    fun vm(p: MacProject?): String =
        p?.let { choice(it, false)?.vm?.ifEmpty { null } ?: it.defaultVm.ifEmpty { null } } ?: VmacSettings.getInstance().state.defaultVm.trim()

    fun chooseScheme(p: MacProject, value: String) = change { choice(p, true)!!.scheme = value }

    fun chooseConfiguration(p: MacProject, value: String) = change { choice(p, true)!!.configuration = value }

    fun chooseDestination(p: MacProject, value: String) = change { choice(p, true)!!.destination = value }

    fun chooseVm(p: MacProject, value: String) = change { choice(p, true)!!.vm = value }

    private fun change(set: () -> Unit) {
        set()
        fireChanged()
    }

    /**
     * What a command works on: the project with the choices for it, each of which a run
     * configuration may replace with its own.
     */
    fun target(p: MacProject, scheme: String = "", configuration: String = "", destination: String = "", vm: String = ""): MacTarget = MacTarget(
        project = p.argument,
        scheme = scheme.ifBlank { scheme(p) },
        configuration = configuration.ifBlank { configuration(p) },
        destination = destination.ifBlank { destination(p) },
        vm = vm.ifBlank { vm(p) },
        window = VmacSettings.getInstance().state.startWithWindow,
    )

    // ------------------------------------------------------------------ what macOS knows

    /** The schemes known of a project without asking: Xcode's last answer, else the scheme files of the project. */
    fun knownSchemes(p: MacProject): List<String> = askedSchemes[key(p)] ?: SchemeFiles.find(p)

    /**
     * Asks Xcode for the project's schemes, which starts the VM where it is off and brings the
     * project's copy in macOS up to date first. Off the UI thread.
     */
    fun askSchemes(p: MacProject, indicator: ProgressIndicator?): VmacResult {
        val r = Vmac.getInstance().run(VmacCommands.schemes(p.argument, vm(p)), indicator)
        if (r.ok)
            askedSchemes[key(p)] = Json.strings(r.output)
        return r
    }

    /**
     * Where projects can run in a VM: this Mac and the build-only destinations always, and the
     * simulated and connected devices where the VM runs. A list younger than a minute is not asked
     * for again. Off the UI thread.
     */
    fun destinations(vm: String, indicator: ProgressIndicator?): List<DestinationEntry> {
        val known = listedDestinations[vm]
        if (known != null && System.currentTimeMillis() - known.first < 60_000)
            return known.second
        val r = try {
            Vmac.getInstance().run(VmacCommands.destinations(vm), indicator, 120_000)
        } catch (_: com.svengdk.vmacm.VmacMissingException) {
            return Destinations.Always
        }
        // The VM is off: the list has what needs no Mac to know, and is asked for again next time.
        if (!r.ok)
            return Destinations.Always
        val list = Destinations.parse(r.output)
        listedDestinations[vm] = System.currentTimeMillis() to list
        return list
    }

    /** Forgets what Xcode and the VMs answered, so that the next list asks again. */
    fun forgetLists() {
        askedSchemes.clear()
        listedDestinations.clear()
    }

    /** Whether the last list of a VM's destinations came from its running macOS. */
    fun hasDeviceList(vm: String): Boolean = listedDestinations[vm]?.let { System.currentTimeMillis() - it.first < 60_000 } == true

    /** Every VM of vMac-M. Off the UI thread. */
    fun vms(indicator: ProgressIndicator?): List<VmInfo> {
        val r = Vmac.getInstance().run(VmacCommands.listVms(), indicator, 60_000)
        return if (r.ok) VmInfo.parseList(r.output) else emptyList()
    }

    companion object {
        fun getInstance(project: Project): MacWorkspace = project.service()

        /** The files Xcode's language server and debugger know: Swift, Objective-C, C and C++. */
        val SourceExtensions = setOf("swift", "m", "mm", "h", "c", "cc", "cpp", "cxx", "hpp", "hh", "hxx")
    }
}
