// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.core

import org.w3c.dom.Element
import org.xml.sax.InputSource
import org.xml.sax.SAXException
import java.io.IOException
import java.io.StringReader
import java.nio.file.Files
import java.nio.file.InvalidPathException
import java.nio.file.Path
import javax.xml.XMLConstants
import javax.xml.parsers.DocumentBuilderFactory
import javax.xml.parsers.ParserConfigurationException
import kotlin.io.path.extension
import kotlin.io.path.isDirectory
import kotlin.io.path.isRegularFile
import kotlin.io.path.name
import kotlin.io.path.nameWithoutExtension

enum class MacProjectKind { Workspace, XcodeProject, Package }

/**
 * A project of the Mac in the folder the IDE has open: an Xcode workspace, an Xcode project or a
 * Swift package, as vmacmctl's xcode commands take them.
 */
data class MacProject(
    /** The .xcworkspace or .xcodeproj folder, or the package's folder. */
    val path: Path,
    val kind: MacProjectKind,
    /** The .macproj that names it, where there is one: Visual Studio's project file, whose choices the plugin starts from. */
    val macproj: Path? = null,
    val defaultScheme: String = "",
    val defaultConfiguration: String = "",
    val defaultDestination: String = "",
    val defaultVm: String = "",
) {
    val name: String
        get() = if (kind == MacProjectKind.Package) path.name else path.nameWithoutExtension

    /** The folder that holds it: what vMac-M copies to macOS, and where its sources are. */
    val folder: Path
        get() = if (kind == MacProjectKind.Package) path else path.parent ?: path

    /**
     * What vmacmctl gets as PROJECT. A package goes by its Package.swift, so that a workspace in
     * the same folder is not taken for it.
     */
    val argument: String
        get() = if (kind == MacProjectKind.Package) path.resolve("Package.swift").toString() else path.toString()

    /** Whether [file] is in this project's folder. */
    fun holds(file: Path): Boolean = MacProjectFinder.isInside(file, folder)
}

/** What a .macproj says of its Xcode project: the properties Visual Studio's project system reads. */
data class MacProjFile(
    val project: String = "",
    val scheme: String = "",
    val configuration: String = "",
    val destination: String = "",
    val vm: String = "",
) {
    companion object {
        /** Reads the properties of a .macproj; those of [user], its .user file, win where both have one. */
        fun parse(xml: String, user: String? = null): MacProjFile {
            val values = HashMap<String, String>()
            read(xml, values)
            if (user != null)
                read(user, values)
            return MacProjFile(
                project = values["MacProject"].orEmpty(),
                scheme = values["MacScheme"].orEmpty(),
                configuration = values["MacConfiguration"].orEmpty(),
                destination = values["MacDestination"].orEmpty(),
                vm = values["MacVm"].orEmpty(),
            )
        }

        private val Names = setOf("MacProject", "MacScheme", "MacConfiguration", "MacDestination", "MacVm")

        private fun read(xml: String, into: MutableMap<String, String>) {
            val factory = DocumentBuilderFactory.newInstance()
            try {
                // A project file is plain XML: no document types, no files from elsewhere.
                factory.setFeature(XMLConstants.FEATURE_SECURE_PROCESSING, true)
                factory.setFeature("http://apache.org/xml/features/disallow-doctype-decl", true)
                factory.isNamespaceAware = true
                factory.isXIncludeAware = false
                factory.isExpandEntityReferences = false
                val builder = factory.newDocumentBuilder()
                builder.setErrorHandler(null)
                val document = builder.parse(InputSource(StringReader(xml.trimStart('﻿'))))
                val all = document.getElementsByTagNameNS("*", "*")
                // MSBuild takes the last value of a property, and so does this.
                for (i in 0 until all.length) {
                    val e = all.item(i) as? Element ?: continue
                    val name = e.localName ?: e.tagName
                    if (name in Names && (e.parentNode as? Element)?.let { it.localName ?: it.tagName } == "PropertyGroup")
                        into[name] = e.textContent.trim()
                }
            } catch (_: SAXException) {
            } catch (_: IOException) {
            } catch (_: ParserConfigurationException) {
            }
        }
    }
}

/**
 * The schemes a project keeps as files (.xcscheme): the shared ones, and those of each user of the
 * project. Xcode also makes schemes it keeps nowhere, which only "vmacmctl xcode-schemes" lists;
 * these are what is known without a running Mac.
 */
object SchemeFiles {
    fun find(project: MacProject): List<String> {
        val names = LinkedHashSet<String>()
        when (project.kind) {
            MacProjectKind.XcodeProject -> collect(project.path, names)
            MacProjectKind.Workspace -> {
                collect(project.path, names)
                // A workspace shows the schemes of the projects it holds, which are most often the ones beside it.
                for (p in list(project.folder).filter { it.extension.equals("xcodeproj", ignoreCase = true) && it.isDirectory() })
                    collect(p, names)
            }
            MacProjectKind.Package -> collect(project.path.resolve(".swiftpm").resolve("xcode"), names)
        }
        return names.toList()
    }

    private fun collect(container: Path, into: MutableSet<String>) {
        schemes(container.resolve("xcshareddata").resolve("xcschemes"), into)
        for (user in list(container.resolve("xcuserdata")).filter { it.isDirectory() })
            schemes(user.resolve("xcschemes"), into)
    }

    private fun schemes(folder: Path, into: MutableSet<String>) {
        for (file in list(folder))
            if (file.extension.equals("xcscheme", ignoreCase = true) && file.isRegularFile())
                into += file.nameWithoutExtension
    }

    private fun list(folder: Path): List<Path> = try {
        if (folder.isDirectory()) Files.newDirectoryStream(folder).use { it.sortedBy { e -> e.name.lowercase() } } else emptyList()
    } catch (_: IOException) {
        emptyList()
    }
}

/**
 * Finds the projects of the Mac in a folder and up to three folders below it: an Xcode workspace
 * before the Xcode projects of its folder (CocoaPods makes one beside the project), each Swift
 * package (Package.swift), and what a .macproj names.
 */
object MacProjectFinder {
    /** How many folders below the root are looked at. */
    const val MaxDepth = 3

    /** Folders that hold what tools made, not projects to build. */
    private val Skipped = setOf("bin", "obj", "build", "deriveddata", "pods", "carthage", "node_modules")

    /** Folders that look like files to the Mac: an Xcode project, an asset catalog, an app. */
    private val Bundles = setOf("xcodeproj", "xcworkspace", "xcassets", "app", "framework", "xcframework", "bundle", "lproj", "playground")

    fun find(root: Path): List<MacProject> {
        val found = LinkedHashMap<String, MacProject>()
        visit(root, 0, found)
        return found.values.toList()
    }

    /** The project at [path], where it names one: an .xcworkspace or .xcodeproj folder, a Package.swift, or a package's folder. */
    fun at(path: Path): MacProject? {
        val ext = path.extension.lowercase()
        return when {
            ext == "xcworkspace" && path.isDirectory() -> MacProject(path, MacProjectKind.Workspace)
            ext == "xcodeproj" && path.isDirectory() -> MacProject(path, MacProjectKind.XcodeProject)
            path.name.equals("Package.swift", ignoreCase = true) && path.isRegularFile() ->
                path.parent?.let { MacProject(it, MacProjectKind.Package) }
            path.isDirectory() && path.resolve("Package.swift").isRegularFile() -> MacProject(path, MacProjectKind.Package)
            else -> null
        }
    }

    /** Whether [file] is [folder] or in it; Windows' file names know no case. */
    fun isInside(file: Path, folder: Path): Boolean {
        val f = key(file)
        val d = key(folder)
        return f == d || f.startsWith(d + "\\") || f.startsWith(d + "/")
    }

    /** A path to compare by: absolute, without "..", in one case. */
    fun key(path: Path): String = path.toAbsolutePath().normalize().toString().trimEnd('\\', '/').lowercase()

    private fun visit(folder: Path, depth: Int, found: MutableMap<String, MacProject>) {
        val entries = try {
            Files.newDirectoryStream(folder).use { it.sortedBy { e -> e.name.lowercase() } }
        } catch (_: IOException) {
            return
        } catch (_: SecurityException) {
            return
        }
        // What a .macproj names comes first: it carries the choices Visual Studio keeps for the project.
        for (file in entries.filter { it.extension.equals("macproj", ignoreCase = true) && it.isRegularFile() }) {
            val project = fromMacproj(file) ?: continue
            found.putIfAbsent(key(project.path), project)
        }
        val workspaces = entries.filter { it.extension.equals("xcworkspace", ignoreCase = true) && it.isDirectory() }
        val projects = entries.filter { it.extension.equals("xcodeproj", ignoreCase = true) && it.isDirectory() }
        for (p in workspaces.ifEmpty { projects }) {
            val kind = if (workspaces.isNotEmpty()) MacProjectKind.Workspace else MacProjectKind.XcodeProject
            found.putIfAbsent(key(p), MacProject(p, kind))
        }
        if (entries.any { it.name.equals("Package.swift", ignoreCase = true) && it.isRegularFile() })
            found.putIfAbsent(key(folder), MacProject(folder, MacProjectKind.Package))
        if (depth >= MaxDepth)
            return
        for (sub in entries) {
            val name = sub.name
            if (name.startsWith(".") || name.lowercase() in Skipped || sub.extension.lowercase() in Bundles || !sub.isDirectory())
                continue
            visit(sub, depth + 1, found)
        }
    }

    private fun fromMacproj(file: Path): MacProject? {
        val text = readText(file) ?: return null
        val user = readText(file.resolveSibling(file.name + ".user"))
        val props = MacProjFile.parse(text, user)
        val folder = file.parent ?: return null
        val named = props.project.trim()
        val target = try {
            if (named.isEmpty() || named == ".") folder else folder.resolve(named).normalize()
        } catch (_: InvalidPathException) {
            return null
        }
        val project = at(target) ?: return null
        return project.copy(
            macproj = file,
            defaultScheme = props.scheme,
            defaultConfiguration = props.configuration,
            defaultDestination = props.destination,
            defaultVm = props.vm,
        )
    }

    private fun readText(file: Path): String? = try {
        if (file.isRegularFile()) Files.readString(file) else null
    } catch (_: IOException) {
        null
    }
}
