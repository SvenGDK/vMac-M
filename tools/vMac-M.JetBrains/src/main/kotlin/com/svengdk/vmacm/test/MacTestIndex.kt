// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.test

import com.intellij.openapi.Disposable
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.components.Service
import com.intellij.openapi.components.service
import com.intellij.openapi.project.Project
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.openapi.vfs.VirtualFileManager
import com.intellij.openapi.vfs.newvfs.BulkFileListener
import com.intellij.openapi.vfs.newvfs.events.VFileEvent
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.VmacMissingException
import com.svengdk.vmacm.core.MacProject
import com.svengdk.vmacm.core.MacProjectFinder
import com.svengdk.vmacm.core.TestCase
import com.svengdk.vmacm.core.VmacCommands
import com.svengdk.vmacm.project.MacWorkspace
import com.svengdk.vmacm.settings.VmacSettingsListener
import java.nio.file.InvalidPathException
import java.nio.file.Path
import java.util.concurrent.ConcurrentHashMap

/**
 * The tests of each project of the Mac with the file and line of each, as "vmacmctl xcode-tests"
 * reads them from the sources on Windows: no VM, no build. The test tree goes to a test's source
 * through it, and the editor shows a run marker at each test.
 */
@Service(Service.Level.PROJECT)
class MacTestIndex(private val project: Project) : Disposable {
    private val lists = ConcurrentHashMap<String, List<TestCase>>()
    private val stale: MutableSet<String> = ConcurrentHashMap.newKeySet()
    private val loading: MutableSet<String> = ConcurrentHashMap.newKeySet()

    /** A vmacmctl from before the command existed: it is not asked again until the settings change. */
    @Volatile
    private var unavailable = false

    init {
        project.messageBus.connect(this).subscribe(VirtualFileManager.VFS_CHANGES, object : BulkFileListener {
            override fun after(events: List<VFileEvent>) {
                val workspace = MacWorkspace.getInstance(project)
                for (e in events) {
                    val ext = e.path.substringAfterLast('.', "").lowercase()
                    if (ext !in TestSources)
                        continue
                    val path = try {
                        Path.of(e.path)
                    } catch (_: InvalidPathException) {
                        continue
                    }
                    workspace.projects.filter { it.holds(path) }.forEach { stale += workspace.key(it) }
                }
            }
        })
        // Another vmacmctl may list the tests where the one before did not, or list them otherwise.
        ApplicationManager.getApplication().messageBus.connect(this).subscribe(VmacSettingsListener.TOPIC, VmacSettingsListener { forget() })
    }

    override fun dispose() {
    }

    private fun key(p: MacProject): String = MacWorkspace.getInstance(project).key(p)

    /** Forgets every list, so that the next look reads the tests again. */
    fun forget() {
        unavailable = false
        lists.clear()
        stale.clear()
    }

    /** The tests of a project as last read, or null where they were not read yet. */
    fun known(p: MacProject): List<TestCase>? = lists[key(p)]

    /** Whether the sources changed since the tests were read. */
    fun isStale(p: MacProject): Boolean = key(p) in stale || !lists.containsKey(key(p))

    /** Reads the tests of a project now. Off the UI thread. */
    fun load(p: MacProject): List<TestCase> {
        val key = key(p)
        if (unavailable)
            return lists[key] ?: emptyList()
        val r = try {
            Vmac.getInstance().run(VmacCommands.tests(p.argument), null, 120_000)
        } catch (_: VmacMissingException) {
            return lists[key] ?: emptyList()
        }
        if (!r.ok) {
            // Exit code 2 is a wrong command line: this vmacmctl knows no xcode-tests.
            if (r.exitCode == 2)
                unavailable = true
            return lists[key] ?: emptyList()
        }
        val tests = TestCase.parseList(r.output)
        stale -= key
        lists[key] = tests
        return tests
    }

    /** Reads the tests of a project in the background, once at a time for each project; [then] runs where the list changed. */
    fun loadLater(p: MacProject, then: () -> Unit) {
        val key = key(p)
        if (unavailable || !loading.add(key))
            return
        ApplicationManager.getApplication().executeOnPooledThread {
            try {
                val before = lists[key]
                val now = load(p)
                if (before != now)
                    then()
            } finally {
                loading -= key
            }
        }
    }

    /** The test with this ID in the lists read so far. */
    fun find(id: String): TestCase? = lists.values.firstNotNullOfOrNull { list -> list.firstOrNull { it.id == id } }

    /** The tests the lists read so far place in [file]. */
    fun testsIn(p: MacProject, file: VirtualFile): List<TestCase> {
        val wanted = try {
            MacProjectFinder.key(Path.of(file.path))
        } catch (_: InvalidPathException) {
            return emptyList()
        }
        return known(p).orEmpty().filter { t ->
            t.file.isNotEmpty() && try {
                MacProjectFinder.key(Path.of(t.file)) == wanted
            } catch (_: InvalidPathException) {
                false
            }
        }
    }

    companion object {
        fun getInstance(project: Project): MacTestIndex = project.service()

        /** The files tests are written in. */
        val TestSources = setOf("swift", "m", "mm")
    }
}
