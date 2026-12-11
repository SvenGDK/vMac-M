// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.run

import com.intellij.execution.Executor
import com.intellij.execution.configurations.ConfigurationFactory
import com.intellij.execution.configurations.ConfigurationType
import com.intellij.execution.configurations.ConfigurationTypeBase
import com.intellij.execution.configurations.ConfigurationTypeUtil
import com.intellij.execution.configurations.LocatableConfigurationBase
import com.intellij.execution.configurations.LocatableRunConfigurationOptions
import com.intellij.execution.configurations.RunConfiguration
import com.intellij.execution.configurations.RunConfigurationSingletonPolicy
import com.intellij.execution.configurations.RunProfileState
import com.intellij.execution.configurations.RuntimeConfigurationError
import com.intellij.execution.runners.ExecutionEnvironment
import com.intellij.openapi.components.BaseState
import com.intellij.openapi.options.SettingsEditor
import com.intellij.openapi.project.Project
import com.intellij.util.execution.ParametersListUtil
import com.intellij.util.xmlb.annotations.XCollection
import com.intellij.util.xmlb.annotations.XMap
import com.svengdk.vmacm.Vmac
import com.svengdk.vmacm.VmacIcons
import com.svengdk.vmacm.core.MacProject
import com.svengdk.vmacm.core.MacTarget
import com.svengdk.vmacm.project.MacWorkspace
import com.svengdk.vmacm.test.MacTests
import com.svengdk.vmacm.test.VmacTestState

/** The run configurations "vMac-M": one kind that builds and starts a project of the Mac, one that runs its tests. */
class VmacConfigurationType : ConfigurationTypeBase(
    "VMacM", "vMac-M", "Builds, runs, tests and debugs projects of the Mac with Xcode in a vMac-M VM", VmacIcons.Logo
) {
    val run = Factory(this, "vMac-M.Run", "Run", false)
    val tests = Factory(this, "vMac-M.Tests", "Tests", true)

    init {
        addFactory(run)
        // Test results show in the IDE's test tree: where an IDE has none, there is no kind of configuration for tests.
        if (MacTests.available)
            addFactory(tests)
    }

    class Factory(type: ConfigurationType, private val factoryId: String, private val factoryName: String, val isTests: Boolean) : ConfigurationFactory(type) {
        override fun getId(): String = factoryId

        override fun getName(): String = factoryName

        override fun createTemplateConfiguration(project: Project): RunConfiguration = VmacRunConfiguration(project, this, "")

        override fun getOptionsClass(): Class<out BaseState> = VmacRunOptions::class.java

        // A build or a test run of one project while another of it runs makes no sense to Xcode.
        override fun getSingletonPolicy(): RunConfigurationSingletonPolicy = RunConfigurationSingletonPolicy.SINGLE_INSTANCE

        override fun isEditableInDumbMode(): Boolean = true
    }

    companion object {
        fun getInstance(): VmacConfigurationType = ConfigurationTypeUtil.findConfigurationType(VmacConfigurationType::class.java)
    }
}

/** What a run configuration keeps. An empty choice is the one the vMac-M menu shows for the project. */
class VmacRunOptions : LocatableRunConfigurationOptions() {
    /** The project of the Mac, relative to the IDE's folder or as a whole path. Empty: the active project. */
    var macProject by string("")
    var scheme by string("")
    var configuration by string("")
    var destination by string("")
    var vm by string("")

    /** The program's arguments, in one line. */
    var arguments by string("")

    /** The program's environment in macOS. */
    @get:XMap(propertyElementName = "environment", entryTagName = "variable", keyAttributeName = "name", valueAttributeName = "value")
    var environment by linkedMap<String, String>()

    /** The folder of Windows a Mac program runs in. Empty: the project's folder. */
    var workingFolder by string("")

    /** Build before the program starts; off starts what the last build made. */
    var buildFirst by property(true)

    /** For tests: only these, by their IDs (Target/Suite/test). None: every test. */
    @get:XCollection(propertyElementName = "tests", elementName = "test", valueAttributeName = "id")
    var tests by list<String>()
}

class VmacRunConfiguration(project: Project, factory: ConfigurationFactory, name: String) :
    LocatableConfigurationBase<VmacRunOptions>(project, factory, name) {

    val isTests: Boolean get() = (factory as? VmacConfigurationType.Factory)?.isTests == true

    public override fun getOptions(): VmacRunOptions = super.getOptions() as VmacRunOptions

    var macProject: String
        get() = options.macProject.orEmpty()
        set(value) {
            options.macProject = value
        }

    var scheme: String
        get() = options.scheme.orEmpty()
        set(value) {
            options.scheme = value
        }

    var configuration: String
        get() = options.configuration.orEmpty()
        set(value) {
            options.configuration = value
        }

    var destination: String
        get() = options.destination.orEmpty()
        set(value) {
            options.destination = value
        }

    var vm: String
        get() = options.vm.orEmpty()
        set(value) {
            options.vm = value
        }

    var arguments: String
        get() = options.arguments.orEmpty()
        set(value) {
            options.arguments = value
        }

    var environment: Map<String, String>
        get() = LinkedHashMap(options.environment)
        set(value) {
            options.environment = LinkedHashMap(value)
        }

    var workingFolder: String
        get() = options.workingFolder.orEmpty()
        set(value) {
            options.workingFolder = value
        }

    var buildFirst: Boolean
        get() = options.buildFirst
        set(value) {
            options.buildFirst = value
        }

    var tests: List<String>
        get() = options.tests.toList()
        set(value) {
            options.tests = value.toMutableList()
        }

    /** The program's arguments, split as the IDE splits the arguments of every run configuration. */
    val argumentList: List<String> get() = ParametersListUtil.parse(arguments)

    /** The project of the Mac this configuration is for, or null where it names none that is there. */
    fun resolveProject(): MacProject? = MacWorkspace.getInstance(project).resolve(macProject)

    /** What vmacmctl works on: the project with this configuration's choices, and the project's own where it has none. */
    fun target(): MacTarget? {
        val p = resolveProject() ?: return null
        return MacWorkspace.getInstance(project).target(p, scheme, configuration, destination, vm)
    }

    override fun getConfigurationEditor(): SettingsEditor<out RunConfiguration> = VmacRunEditor(project, isTests)

    override fun checkConfiguration() {
        if (!Vmac.isSupported)
            throw RuntimeConfigurationError(Vmac.WindowsOnly)
        val workspace = MacWorkspace.getInstance(project)
        if (resolveProject() == null) {
            throw RuntimeConfigurationError(
                if (macProject.isBlank()) {
                    if (workspace.isLoaded) "This folder has no project of the Mac: an Xcode project, an Xcode workspace or a Swift package." else "Looking for the projects of the Mac."
                } else "There is no Xcode project, workspace or Swift package at $macProject."
            )
        }
    }

    override fun getState(executor: Executor, environment: ExecutionEnvironment): RunProfileState =
        if (isTests) VmacTestState(environment, this) else VmacRunState(environment, this)

    override fun suggestedName(): String? {
        val p = resolveProject() ?: return null
        return if (isTests) "${p.name} tests" else p.name
    }
}
