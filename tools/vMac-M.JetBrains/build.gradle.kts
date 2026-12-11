// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

import org.jetbrains.intellij.platform.gradle.IntelliJPlatformType
import org.jetbrains.intellij.platform.gradle.TestFrameworkType
import org.jetbrains.intellij.platform.gradle.tasks.VerifyPluginTask.FailureLevel

plugins {
    id("org.jetbrains.kotlin.jvm") version "2.4.21"
    id("org.jetbrains.intellij.platform") version "2.20.1"
}

group = "com.svengdk.vmacm"
version = providers.gradleProperty("pluginVersion").get()

repositories {
    mavenCentral()
    intellijPlatform {
        defaultRepositories()
    }
}

// The plugin compiles against Rider from JetBrains' repository. Two properties name another IDE:
//   -Pvmacm.ide=FOLDER  an IDE of this PC, which saves the download
//   -Pvmacm.sdk=idea    IntelliJ IDEA from the repository, a third of Rider's download. The plugin is the same,
//                       as it uses the platform alone.
val localIde = providers.gradleProperty("vmacm.ide")
val ideaSdk = providers.gradleProperty("vmacm.sdk").map { it.equals("idea", ignoreCase = true) }.getOrElse(false)

dependencies {
    intellijPlatform {
        when {
            localIde.isPresent -> local(localIde.get())
            ideaSdk -> intellijIdea(providers.gradleProperty("ideaVersion"))
            else -> rider(providers.gradleProperty("riderVersion"))
        }
        // The test tree (SMTRunner) is a plugin of its own since 2026.2.
        bundledPlugin("com.intellij.platform.testRunner")
        testFramework(TestFrameworkType.Platform)
        pluginVerifier()
    }
    testImplementation("junit:junit:4.13.2")
    testImplementation("org.opentest4j:opentest4j:1.3.0")
}

kotlin {
    // The IDEs of 2026.2 and later run on Java 25, and their classes are compiled for it.
    jvmToolchain(25)
    compilerOptions {
        // The plugin's classes take the default methods of the IDE's interfaces as they are. Without this, Kotlin
        // writes a copy of each into the class that calls the interface's, which ties the plugin to methods it never
        // names: deprecated ones that go away, and experimental ones that change.
        freeCompilerArgs.add("-jvm-default=no-compatibility")
    }
}

intellijPlatform {
    // The sandbox of the tests is build output like the rest.
    sandboxContainer = layout.buildDirectory.dir("idea-sandbox")
    // The plugin has one settings page, which the IDE finds without a search index made by starting an IDE.
    buildSearchableOptions = false

    pluginConfiguration {
        ideaVersion {
            // Android Studio 2026.2 and Rider 2026.3 are the oldest IDEs it is made for; no newest one.
            sinceBuild = "262"
            untilBuild = provider { null }
        }
    }

    pluginVerification {
        ides {
            // The IDE the plugin is compiled against: Rider, where no property names another
            current()
            // IntelliJ IDEA: the platform without what is Rider's own
            if (!ideaSdk)
                create(IntelliJPlatformType.IntellijIdea, providers.gradleProperty("ideaVersion"))
            // -Pvmacm.verify=FOLDER[;FOLDER...] adds IDEs of this PC, such as Android Studio. The verifier only reads them.
            providers.gradleProperty("vmacm.verify").orNull?.split(';')?.map { it.trim() }?.filter { it.isNotEmpty() }?.forEach { local(it) }
        }
        // What stops the build: the plugin does not load or run in an IDE, or uses what the platform keeps to itself.
        failureLevel = listOf(
            FailureLevel.INVALID_PLUGIN,
            FailureLevel.MISSING_DEPENDENCIES,
            FailureLevel.COMPATIBILITY_PROBLEMS,
            FailureLevel.INTERNAL_API_USAGES,
            FailureLevel.OVERRIDE_ONLY_API_USAGES,
            FailureLevel.NON_EXTENDABLE_API_USAGES,
            FailureLevel.SCHEDULED_FOR_REMOVAL_API_USAGES,
        )
    }
}

// The tests' stand-in for vmacmctl.exe: a small C# program, built with the compiler the .NET Framework of every Windows brings.
val fakeExe = layout.buildDirectory.file("fake/vmacmctl.exe")

val fakeVmacmctl = tasks.register<Exec>("fakeVmacmctl") {
    description = "Builds the tests' stand-in for vmacmctl.exe."
    val source = layout.projectDirectory.file("src/test/fake/FakeVmacmctl.cs")
    val compiler = providers.environmentVariable("WINDIR").orElse("C:\\Windows").map { "$it\\Microsoft.NET\\Framework64\\v4.0.30319\\csc.exe" }.get()
    inputs.file(source)
    outputs.file(fakeExe)
    executable = compiler
    args("/nologo", "/optimize+", "/target:exe", "/r:System.Web.Extensions.dll", "/out:${fakeExe.get().asFile.path}", source.asFile.path)
    // Elsewhere than on Windows there is nothing to stand in for: the tests that need it skip themselves. A checkout
    // without the tests (src\test) has no stand-in to build either.
    val sourceFile = source.asFile
    onlyIf { File(compiler).isFile && sourceFile.isFile }
}

// The tests that need an IDE (the package "ide") run in IntelliJ IDEA: Rider opens no project without the .NET side of
// its own test framework, and the plugin uses nothing of Rider's own.
val ideTests = intellijPlatformTesting.testIde.register("ideTests") {
    type = IntelliJPlatformType.IntellijIdea
    version = providers.gradleProperty("ideaVersion")
    testFrameworks(TestFrameworkType.Platform)
    task {
        description = "Runs the plugin's tests that need an IDE, in IntelliJ IDEA."
        dependsOn(fakeVmacmctl)
        systemProperty("vmacm.fake", fakeExe.get().asFile.path)
        // The tests' temporary files are build output too.
        val temp = layout.buildDirectory.dir("tmp/ideTests").get().asFile
        systemProperty("java.io.tmpdir", temp.path)
        // An IDE keeps what all JetBrains IDEs of a Windows user share in the user's AppData folders and, as Java's
        // preferences, in the user's registry: IDs of the PC, consents, the account that is signed in. The IDE of the
        // tests gets folders and preferences of its own, and so reads and writes nothing of the person who runs the build.
        val appData = layout.buildDirectory.dir("tmp/ideTests-appdata").get().asFile
        environment("APPDATA", File(appData, "Roaming").path)
        environment("LOCALAPPDATA", File(appData, "Local").path)
        systemProperty("java.util.prefs.PreferencesFactory", "com.svengdk.vmacm.ide.MemoryPreferencesFactory")
        doFirst {
            temp.mkdirs()
            File(appData, "Roaming").mkdirs()
            File(appData, "Local").mkdirs()
        }
        include("com/svengdk/vmacm/ide/**")
        testLogging {
            events("failed")
            exceptionFormat = org.gradle.api.tasks.testing.logging.TestExceptionFormat.FULL
        }
    }
}

tasks {
    test {
        // The tests that need no IDE; the others follow in their own task, so that "gradlew test" runs them all.
        exclude("com/svengdk/vmacm/ide/**")
        // They start no IDE. Should one ever do, it finds none of the user's JetBrains folders either.
        val appData = layout.buildDirectory.dir("tmp/test-appdata").get().asFile
        environment("APPDATA", File(appData, "Roaming").path)
        environment("LOCALAPPDATA", File(appData, "Local").path)
        finalizedBy(ideTests)
        testLogging {
            events("failed")
            exceptionFormat = org.gradle.api.tasks.testing.logging.TestExceptionFormat.FULL
        }
    }

    verifyPlugin {
        // The verifier keeps what it downloads beside Gradle's own downloads, not in the user's folder.
        systemProperty("plugin.verifier.home.dir", gradle.gradleUserHomeDir.resolve("pluginVerifier").path)
    }

    processResources {
        // The license goes with the plugin, as with everything of vMac-M.
        from(rootProject.layout.projectDirectory.file("../../LICENSE")) {
            into("META-INF")
            rename { "LICENSE.txt" }
        }
        // The guide the plugin shows is docs\JETBRAINS.md of vMac-M where the checkout has it; the copy in this
        // folder (src\main\resources\guide) stands in where it does not.
        val guide = rootProject.layout.projectDirectory.file("../../docs/JETBRAINS.md").asFile
        if (guide.isFile) {
            eachFile {
                if (path == "guide/JETBRAINS.md" && file != guide)
                    exclude()
            }
            from(guide) {
                into("guide")
            }
        }
    }
}
