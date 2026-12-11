// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.test

import com.intellij.codeInsight.daemon.DaemonCodeAnalyzer
import com.intellij.codeInsight.daemon.GutterIconNavigationHandler
import com.intellij.codeInsight.daemon.LineMarkerInfo
import com.intellij.codeInsight.daemon.LineMarkerProvider
import com.intellij.icons.AllIcons
import com.intellij.openapi.application.ApplicationManager
import com.intellij.openapi.application.ReadAction
import com.intellij.openapi.editor.markup.GutterIconRenderer
import com.intellij.openapi.util.TextRange
import com.intellij.psi.PsiDocumentManager
import com.intellij.psi.PsiElement
import com.intellij.psi.PsiFile
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.core.MacProject
import com.svengdk.vmacm.core.TestCase
import com.svengdk.vmacm.core.TestLines
import com.svengdk.vmacm.project.MacWorkspace

/**
 * A run marker beside each test of a project of the Mac. The tests and their lines come from
 * "vmacmctl xcode-tests", which reads the sources on Windows; a click runs the one test in macOS.
 */
class MacTestLineMarkerProvider : LineMarkerProvider {
    override fun getLineMarkerInfo(element: PsiElement): LineMarkerInfo<*>? = null

    override fun collectSlowLineMarkers(elements: List<PsiElement>, result: MutableCollection<in LineMarkerInfo<*>>) {
        if (!Vmac.isSupported || elements.isEmpty())
            return
        val file = elements.first().containingFile ?: return
        val virtualFile = file.viewProvider.virtualFile
        if (virtualFile.extension?.lowercase() !in MacTestIndex.TestSources)
            return
        val project = file.project
        val p = MacWorkspace.getInstance(project).projectOf(virtualFile) ?: return
        val index = MacTestIndex.getInstance(project)
        if (index.isStale(p))
            index.loadLater(p) { restart(file) }
        val tests = index.testsIn(p, virtualFile)
        if (tests.isEmpty())
            return
        val document = PsiDocumentManager.getInstance(project).getDocument(file) ?: return
        val text = document.charsSequence
        // Each test's line in the text as it is now, by the place its line starts at.
        val starts = HashMap<Int, TestCase>()
        for (t in tests) {
            val line = TestLines.find(text, t)
            if (line in 0 until document.lineCount)
                starts.putIfAbsent(document.getLineStartOffset(line), t)
        }
        // A marker belongs to an element without parts. A file the IDE has no parser for is one such
        // element, which then carries every marker; a parsed file has one at the start of each line.
        for (element in elements) {
            if (element.firstChild != null)
                continue
            val range = element.textRange ?: continue
            for ((offset, test) in starts.entries.toList()) {
                val lineEnd = document.getLineEndOffset(document.getLineNumber(offset))
                if (range.startOffset > lineEnd || range.endOffset <= offset)
                    continue
                val at = maxOf(offset, range.startOffset)
                starts.remove(offset)
                result.add(marker(element, TextRange(at, minOf(at + 1, range.endOffset)), p, test))
            }
        }
    }

    private fun marker(element: PsiElement, range: TextRange, p: MacProject, test: TestCase): LineMarkerInfo<PsiElement> {
        val name = TestLines.functionName(test)
        return LineMarkerInfo(
            element, range, AllIcons.RunConfigurations.TestState.Run,
            { "Run $name in macOS" },
            GutterIconNavigationHandler { _, e -> MacTests.run(e.project, p, listOf(test.id), name) },
            GutterIconRenderer.Alignment.LEFT,
            { "Run $name" },
        )
    }

    private fun restart(file: PsiFile) {
        ApplicationManager.getApplication().invokeLater {
            ReadAction.runBlocking<RuntimeException> {
                if (file.isValid)
                    DaemonCodeAnalyzer.getInstance(file.project).restart(file, "vMac-M listed the tests")
            }
        }
    }
}
