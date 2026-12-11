// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.test

import com.intellij.execution.DefaultExecutionResult
import com.intellij.execution.ExecutionException
import com.intellij.execution.ExecutionResult
import com.intellij.execution.Executor
import com.intellij.execution.Location
import com.intellij.execution.ProgramRunnerUtil
import com.intellij.execution.PsiLocation
import com.intellij.execution.RunManager
import com.intellij.execution.configurations.GeneralCommandLine
import com.intellij.execution.configurations.RunProfileState
import com.intellij.execution.executors.DefaultRunExecutor
import com.intellij.execution.process.ProcessOutputTypes
import com.intellij.execution.process.ProcessTerminatedListener
import com.intellij.execution.runners.ExecutionEnvironment
import com.intellij.execution.runners.ProgramRunner
import com.intellij.execution.testframework.AbstractTestProxy
import com.intellij.execution.testframework.actions.AbstractRerunFailedTestsAction
import com.intellij.execution.testframework.sm.SMTestRunnerConnectionUtil
import com.intellij.execution.testframework.sm.runner.SMTRunnerConsoleProperties
import com.intellij.execution.testframework.sm.runner.SMTestLocator
import com.intellij.execution.ui.ConsoleView
import com.intellij.openapi.fileEditor.FileDocumentManager
import com.intellij.openapi.project.Project
import com.intellij.openapi.vfs.LocalFileSystem
import com.intellij.psi.PsiManager
import com.intellij.psi.search.GlobalSearchScope
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.VmacNotifications
import com.svengdk.vmacm.core.MacProject
import com.svengdk.vmacm.core.TestLines
import com.svengdk.vmacm.core.TestMessages
import com.svengdk.vmacm.core.TestRun
import com.svengdk.vmacm.core.VmacCommands
import com.svengdk.vmacm.project.MacWorkspace
import com.svengdk.vmacm.run.MacMessageFilter
import com.svengdk.vmacm.run.PreparedState
import com.svengdk.vmacm.run.VmacConfigurationType
import com.svengdk.vmacm.run.VmacProcessHandler
import com.svengdk.vmacm.run.VmacRunConfiguration
import com.svengdk.vmacm.run.VmacRunState
import java.io.IOException
import java.nio.file.Files
import java.nio.file.Path

/**
 * A test run: "vmacmctl xcode-test PROJECT --results FILE", with what it prints in the console
 * and, at its end, each test's result from FILE in the test tree.
 */
class VmacTestState(
    private val environment: ExecutionEnvironment,
    private val configuration: VmacRunConfiguration,
    /** Tests to run instead of the configuration's: the failed ones of the run before. */
    private val only: List<String>? = null,
) : RunProfileState, PreparedState {

    /** Reads where the project's tests are, so that the tree can go to each test's source. No VM takes part. */
    override fun prepare() {
        val p = configuration.resolveProject() ?: return
        val index = MacTestIndex.getInstance(configuration.project)
        if (index.isStale(p))
            index.load(p)
    }

    override fun execute(executor: Executor, runner: ProgramRunner<*>): ExecutionResult {
        val project = configuration.project
        val target = configuration.target() ?: throw ExecutionException(VmacRunState.noProject(configuration))
        val results = try {
            Files.createTempFile("vmac-tests-", ".json")
        } catch (e: IOException) {
            throw ExecutionException("The file for the tests' results could not be made: ${e.message}", e)
        }
        val handler = VmacTestProcessHandler(Vmac.getInstance().commandLine(VmacCommands.test(target, only ?: configuration.tests, results.toString())), results, project)
        val properties = VmacTestConsoleProperties(configuration, executor)
        val console = SMTestRunnerConnectionUtil.createAndAttachConsole(Framework, handler, properties)
        console.addMessageFilter(MacMessageFilter())
        ProcessTerminatedListener.attach(handler)
        // The console brings "Rerun Failed Tests" to the Run window itself, from createRerunFailedTestsAction below.
        return DefaultExecutionResult(console, handler)
    }

    companion object {
        const val Framework = "vMac-M"
    }
}

/** vmacmctl running tests: once it ended, the results file becomes the messages the test tree reads. */
class VmacTestProcessHandler(commandLine: GeneralCommandLine, private val results: Path, private val project: Project) : VmacProcessHandler(commandLine) {
    override fun onOSProcessTerminated(exitCode: Int) {
        try {
            val run = try {
                if (Files.isRegularFile(results) && Files.size(results) > 0) TestRun.parse(Files.readString(results)) else null
            } catch (_: IOException) {
                null
            }
            if (run != null) {
                for (line in TestMessages.of(run))
                    notifyTextAvailable(line + "\n", ProcessOutputTypes.STDOUT)
            } else if (exitCode != 0 && saysDeveloperToolsOff) {
                VmacNotifications.developerToolsOff(project)
            }
        } finally {
            try {
                Files.deleteIfExists(results)
            } catch (_: IOException) {
            }
            super.onOSProcessTerminated(exitCode)
        }
    }
}

class VmacTestConsoleProperties(private val configuration: VmacRunConfiguration, executor: Executor) :
    SMTRunnerConsoleProperties(configuration, VmacTestState.Framework, executor) {

    init {
        // The tree shows each suite and test once, by its name: the results come as a whole at the end.
        isIdBasedTestTree = false
        // A failed test opens at the line its message names (C:\path\File.swift(31): ...), not at its first line.
        addStackTraceFilter(MacMessageFilter())
    }

    override fun getTestLocator(): SMTestLocator = VmacTestLocator

    override fun createRerunFailedTestsAction(consoleView: ConsoleView): AbstractRerunFailedTestsAction {
        val action = RerunFailed(consoleView)
        action.init(this)
        return action
    }

    /** "Rerun Failed Tests": the same configuration with only the tests that failed. */
    private inner class RerunFailed(consoleView: ConsoleView) : AbstractRerunFailedTestsAction(consoleView) {
        override fun getRunProfile(environment: ExecutionEnvironment): MyRunProfile {
            val failed = getFailedTests(configuration.project).filter { it.isLeaf }.mapNotNull { TestMessages.idOf(it.locationUrl) }.distinct()
            return object : MyRunProfile(configuration) {
                override fun getState(executor: Executor, environment: ExecutionEnvironment): RunProfileState =
                    VmacTestState(environment, configuration, failed)
            }
        }
    }
}

/** Finds a test's source from its place in the tree (vmacm://ID): the file and line "vmacmctl xcode-tests" gave. */
object VmacTestLocator : SMTestLocator {
    override fun getLocation(protocol: String, path: String, project: Project, scope: GlobalSearchScope): List<Location<*>> {
        if (protocol != TestMessages.Protocol)
            return emptyList()
        val test = MacTestIndex.getInstance(project).find(path) ?: return emptyList()
        if (test.file.isEmpty())
            return emptyList()
        val file = LocalFileSystem.getInstance().findFileByPath(test.file.replace('\\', '/')) ?: return emptyList()
        val psi = PsiManager.getInstance(project).findFile(file) ?: return emptyList()
        val document = FileDocumentManager.getInstance().getDocument(file) ?: return listOf(PsiLocation.fromPsiElement(project, psi))
        val line = TestLines.find(document.charsSequence, test).let { if (it >= 0) it else test.line - 1 }
        if (line !in 0 until document.lineCount)
            return listOf(PsiLocation.fromPsiElement(project, psi))
        val element = psi.findElementAt(document.getLineStartOffset(line)) ?: psi
        return listOf(LineLocation(project, element, document.getLineStartOffset(line)))
    }

    /** A place in a file whose element may span many lines, as the one element of a file without a parser does. */
    private class LineLocation(project: Project, element: com.intellij.psi.PsiElement, private val offset: Int) :
        PsiLocation<com.intellij.psi.PsiElement>(project, element) {
        override fun getOpenFileDescriptor(): com.intellij.openapi.fileEditor.OpenFileDescriptor? {
            val file = psiElement.containingFile?.virtualFile ?: return super.getOpenFileDescriptor()
            return com.intellij.openapi.fileEditor.OpenFileDescriptor(project, file, offset)
        }

        override fun getNavigatable(): com.intellij.pom.Navigatable? = openFileDescriptor
    }
}

object MacTests {
    /** Whether the IDE has the test tree this plugin shows results in. */
    val available: Boolean by lazy {
        try {
            Class.forName("com.intellij.execution.testframework.sm.runner.SMTRunnerConsoleProperties", false, MacTests::class.java.classLoader)
            true
        } catch (_: ClassNotFoundException) {
            false
        } catch (_: LinkageError) {
            false
        }
    }

    /**
     * Runs tests of a project in the test tree: all of them, or [only] by their IDs. The run
     * configuration it makes stays in the list as a temporary one, to run again.
     */
    fun run(project: Project, p: MacProject, only: List<String>, title: String? = null) {
        val workspace = MacWorkspace.getInstance(project)
        val manager = RunManager.getInstance(project)
        val name = title ?: "${p.name} tests"
        val type = VmacConfigurationType.getInstance()
        val key = workspace.key(p)
        // A configuration that already says exactly this is used again, so the list does not fill up.
        val existing = manager.getConfigurationSettingsList(type).firstOrNull {
            val c = it.configuration as? VmacRunConfiguration
            c != null && c.isTests && c.macProject == key && c.tests == only && c.scheme.isEmpty() && c.configuration.isEmpty() &&
                c.destination.isEmpty() && c.vm.isEmpty()
        }
        val settings = existing ?: manager.createConfiguration(name, type.tests).also {
            val c = it.configuration as VmacRunConfiguration
            c.macProject = key
            c.tests = only
            manager.setTemporaryConfiguration(it)
        }
        manager.selectedConfiguration = settings
        ProgramRunnerUtil.executeConfiguration(settings, DefaultRunExecutor.getRunExecutorInstance())
    }
}
