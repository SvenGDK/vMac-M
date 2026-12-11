// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.run

import com.intellij.execution.actions.ConfigurationContext
import com.intellij.execution.actions.LazyRunConfigurationProducer
import com.intellij.execution.configurations.ConfigurationFactory
import com.intellij.openapi.actionSystem.CommonDataKeys
import com.intellij.openapi.util.Ref
import com.intellij.openapi.vfs.VirtualFile
import com.intellij.psi.PsiElement
import com.intellij.psi.PsiManager
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.core.MacProject
import com.svengdk.vmacm.project.MacWorkspace

/**
 * Offers "Run" and "Debug" for a folder or a source file of a project of the Mac: the project
 * view's and the editor's menus then start that project.
 */
class VmacRunProducer : LazyRunConfigurationProducer<VmacRunConfiguration>() {
    override fun getConfigurationFactory(): ConfigurationFactory = VmacConfigurationType.getInstance().run

    override fun setupConfigurationFromContext(configuration: VmacRunConfiguration, context: ConfigurationContext, sourceElement: Ref<PsiElement>): Boolean {
        val p = projectOf(context) ?: return false
        // The IDE wants the element the configuration comes from: the file or folder itself.
        if (sourceElement.isNull) {
            val file = file(context) ?: return false
            val manager = PsiManager.getInstance(context.project)
            sourceElement.set((if (file.isDirectory) manager.findDirectory(file) else manager.findFile(file)) ?: return false)
        }
        configuration.macProject = MacWorkspace.getInstance(context.project).key(p)
        configuration.name = p.name
        return true
    }

    override fun isConfigurationFromContext(configuration: VmacRunConfiguration, context: ConfigurationContext): Boolean {
        if (configuration.isTests)
            return false
        val p = projectOf(context) ?: return false
        val named = configuration.resolveProject() ?: return false
        return named.path == p.path && named.kind == p.kind
    }

    private fun projectOf(context: ConfigurationContext): MacProject? {
        if (!Vmac.isSupported)
            return null
        val file = file(context) ?: return null
        if (!file.isDirectory && !isOfTheMac(file))
            return null
        return MacWorkspace.getInstance(context.project).projectOf(file)
    }

    private fun file(context: ConfigurationContext): VirtualFile? =
        CommonDataKeys.VIRTUAL_FILE.getData(context.dataContext) ?: context.location?.virtualFile

    /** Sources, the project's own files and what Xcode builds into apps: other files of the folder belong to other tools. */
    private fun isOfTheMac(file: VirtualFile): Boolean {
        val ext = file.extension?.lowercase().orEmpty()
        return ext in MacWorkspace.SourceExtensions || ext in ProjectFiles || file.name.equals("Package.swift", ignoreCase = true) ||
            file.path.contains(".xcodeproj/") || file.path.contains(".xcworkspace/")
    }

    companion object {
        private val ProjectFiles = setOf("macproj", "plist", "storyboard", "xib", "metal", "xcconfig", "entitlements", "xcstrings", "strings")
    }
}
