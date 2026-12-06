// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace VMacM.Xcode
{
    /// <summary>
    /// New projects of the Mac, as Xcode 27 makes them: apps for macOS and iOS in SwiftUI or
    /// Objective-C, command line tools, and Swift packages, each with tests. Their Xcode projects
    /// use folders that Xcode keeps in step with the disk (file system synchronized groups), so a
    /// file added on Windows is part of the target at the next build.
    /// </summary>
    public static class Templates
    {
        public sealed class Made
        {
            public string Folder;
            public string MacProj;
            /// <summary>The Xcode project, or the package's folder.</summary>
            public string Project;
            public string Scheme;
            public List<string> Files = new List<string>();
        }

        public static readonly string[] Names =
        {
            "ios-app", "macos-app", "multiplatform-app", "ios-app-objc", "macos-tool", "macos-tool-objc", "swift-package", "swift-executable",
        };

        public static string Describe(string template)
        {
            switch (template)
            {
                case "ios-app": return "iOS app (SwiftUI)";
                case "macos-app": return "macOS app (SwiftUI)";
                case "multiplatform-app": return "App for iOS and macOS (SwiftUI)";
                case "ios-app-objc": return "iOS app (Objective-C, with Swift)";
                case "macos-tool": return "Command line tool (Swift)";
                case "macos-tool-objc": return "Command line tool (Objective-C)";
                case "swift-package": return "Swift package (library)";
                case "swift-executable": return "Swift package (executable)";
                default: return template;
            }
        }

        /// <summary>Makes a project @name in a new folder of @parent; @macproj adds Visual Studio's project file.</summary>
        public static Made Create(string template, string name, string parent, string organization, bool macproj)
        {
            if (!Names.Contains(template))
                throw new VMacException($"There is no template {template}. These are: {string.Join(", ", Names)}.");
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Trim() != name)
                throw new VMacException($"\"{name}\" can't be a project's name.");
            string folder = Path.Combine(Path.GetFullPath(parent), name);
            if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any(e => !e.EndsWith(".macproj", StringComparison.OrdinalIgnoreCase)))
                throw new VMacException($"{folder} exists and is not empty.");
            var w = new Writer(folder, name, Identifier(name), Organization(organization));
            switch (template)
            {
                case "ios-app": SwiftUIApp(w, Platform.iOS); break;
                case "macos-app": SwiftUIApp(w, Platform.macOS); break;
                case "multiplatform-app": SwiftUIApp(w, Platform.Both); break;
                case "ios-app-objc": ObjCApp(w); break;
                case "macos-tool": Tool(w, false); break;
                case "macos-tool-objc": Tool(w, true); break;
                case "swift-package": Package(w, false); break;
                case "swift-executable": Package(w, true); break;
            }
            if (macproj)
            {
                string file = Path.Combine(folder, name + ".macproj");
                File.WriteAllText(file, MacProj.Content(w.ProjectRelative, w.Scheme, Guid.NewGuid(), Destination(template)), new UTF8Encoding(false));
                w.Made.MacProj = file;
                w.Made.Files.Add(name + ".macproj");
            }
            w.File(".gitignore", "# Xcode's own files of each user, and what vMac-M and Swift Package Manager make\n" +
                                 "xcuserdata/\n*.xcuserstate\n.DS_Store\n.build/\n.swiftpm/\n.vmac-m/\n");
            Log.Info($"made {template} project {folder}");
            return w.Made;
        }

        static string Destination(string template) => template.StartsWith("ios", StringComparison.Ordinal) ? "simulator:iPhone 17" : "mac";

        /// <summary>The name as a Swift and Objective-C identifier: a product module's name.</summary>
        public static string Identifier(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name)
                sb.Append(char.IsLetterOrDigit(c) && c < 0x80 ? c : '_');
            if (sb.Length == 0 || char.IsDigit(sb[0]))
                sb.Insert(0, '_');
            return sb.ToString();
        }

        static string Organization(string org)
        {
            var sb = new StringBuilder();
            foreach (char c in (org ?? "com.example").Trim())
                sb.Append(char.IsLetterOrDigit(c) && c < 0x80 || c == '.' || c == '-' ? c : '-');
            string s = sb.ToString().Trim('.');
            return s.Length == 0 ? "com.example" : s;
        }

        enum Platform { iOS, macOS, Both }

        sealed class Writer
        {
            public readonly string Folder;
            public readonly string Name;
            public readonly string Module;
            public readonly string Org;
            public readonly Made Made;
            public string ProjectRelative;
            public string Scheme;

            public Writer(string folder, string name, string module, string org)
            {
                Folder = folder;
                Name = name;
                Module = module;
                Org = org;
                Made = new Made { Folder = folder };
                Directory.CreateDirectory(folder);
            }

            public string BundleId(string suffix = "") => Org + "." + Module.Replace('_', '-') + suffix;

            public void File(string relative, string content)
            {
                string path = Path.Combine(Folder, relative.Replace('/', '\\'));
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                System.IO.File.WriteAllText(path, content.Replace("\r\n", "\n"), new UTF8Encoding(false));
                Made.Files.Add(relative);
            }
        }

        // ------------------------------------------------------------------ build settings

        static Dictionary<string, object> ProjectSettings(bool debug, Platform platform)
        {
            var s = new Dictionary<string, object>
            {
                ["ALWAYS_SEARCH_USER_PATHS"] = "NO",
                ["ASSETCATALOG_COMPILER_GENERATE_SWIFT_ASSET_SYMBOL_EXTENSIONS"] = "YES",
                ["CLANG_ANALYZER_NONNULL"] = "YES",
                ["CLANG_ANALYZER_NUMBER_OBJECT_CONVERSION"] = "YES_AGGRESSIVE",
                ["CLANG_CXX_LANGUAGE_STANDARD"] = "gnu++20",
                ["CLANG_ENABLE_MODULES"] = "YES",
                ["CLANG_ENABLE_OBJC_ARC"] = "YES",
                ["CLANG_ENABLE_OBJC_WEAK"] = "YES",
                ["CLANG_WARN_BLOCK_CAPTURE_AUTORELEASING"] = "YES",
                ["CLANG_WARN_BOOL_CONVERSION"] = "YES",
                ["CLANG_WARN_COMMA"] = "YES",
                ["CLANG_WARN_CONSTANT_CONVERSION"] = "YES",
                ["CLANG_WARN_DEPRECATED_OBJC_IMPLEMENTATIONS"] = "YES",
                ["CLANG_WARN_DIRECT_OBJC_ISA_USAGE"] = "YES_ERROR",
                ["CLANG_WARN_DOCUMENTATION_COMMENTS"] = "YES",
                ["CLANG_WARN_EMPTY_BODY"] = "YES",
                ["CLANG_WARN_ENUM_CONVERSION"] = "YES",
                ["CLANG_WARN_INFINITE_RECURSION"] = "YES",
                ["CLANG_WARN_INT_CONVERSION"] = "YES",
                ["CLANG_WARN_NON_LITERAL_NULL_CONVERSION"] = "YES",
                ["CLANG_WARN_OBJC_IMPLICIT_RETAIN_SELF"] = "YES",
                ["CLANG_WARN_OBJC_LITERAL_CONVERSION"] = "YES",
                ["CLANG_WARN_OBJC_ROOT_CLASS"] = "YES_ERROR",
                ["CLANG_WARN_QUOTED_INCLUDE_IN_FRAMEWORK_HEADER"] = "YES",
                ["CLANG_WARN_RANGE_LOOP_ANALYSIS"] = "YES",
                ["CLANG_WARN_STRICT_PROTOTYPES"] = "YES",
                ["CLANG_WARN_SUSPICIOUS_MOVE"] = "YES",
                ["CLANG_WARN_UNGUARDED_AVAILABILITY"] = "YES_AGGRESSIVE",
                ["CLANG_WARN_UNREACHABLE_CODE"] = "YES",
                ["CLANG_WARN__DUPLICATE_METHOD_MATCH"] = "YES",
                ["COPY_PHASE_STRIP"] = "NO",
                ["DEBUG_INFORMATION_FORMAT"] = debug ? "dwarf" : "dwarf-with-dsym",
                ["ENABLE_STRICT_OBJC_MSGSEND"] = "YES",
                ["ENABLE_USER_SCRIPT_SANDBOXING"] = "YES",
                ["GCC_C_LANGUAGE_STANDARD"] = "gnu17",
                ["GCC_NO_COMMON_BLOCKS"] = "YES",
                ["GCC_WARN_64_TO_32_BIT_CONVERSION"] = "YES",
                ["GCC_WARN_ABOUT_RETURN_TYPE"] = "YES_ERROR",
                ["GCC_WARN_UNDECLARED_SELECTOR"] = "YES",
                ["GCC_WARN_UNINITIALIZED_AUTOS"] = "YES_AGGRESSIVE",
                ["GCC_WARN_UNUSED_FUNCTION"] = "YES",
                ["GCC_WARN_UNUSED_VARIABLE"] = "YES",
                ["LOCALIZATION_PREFERS_STRING_CATALOGS"] = "YES",
                ["MTL_FAST_MATH"] = "YES",
            };
            if (debug)
            {
                s["ENABLE_TESTABILITY"] = "YES";
                s["GCC_DYNAMIC_NO_PIC"] = "NO";
                s["GCC_OPTIMIZATION_LEVEL"] = "0";
                s["GCC_PREPROCESSOR_DEFINITIONS"] = new[] { "DEBUG=1", "$(inherited)" };
                s["MTL_ENABLE_DEBUG_INFO"] = "INCLUDE_SOURCE";
                s["ONLY_ACTIVE_ARCH"] = "YES";
                s["SWIFT_ACTIVE_COMPILATION_CONDITIONS"] = "DEBUG $(inherited)";
                s["SWIFT_OPTIMIZATION_LEVEL"] = "-Onone";
            }
            else
            {
                s["ENABLE_NS_ASSERTIONS"] = "NO";
                s["MTL_ENABLE_DEBUG_INFO"] = "NO";
                s["SWIFT_COMPILATION_MODE"] = "wholemodule";
            }
            switch (platform)
            {
                case Platform.iOS:
                    s["IPHONEOS_DEPLOYMENT_TARGET"] = "27.0";
                    s["SDKROOT"] = "iphoneos";
                    if (!debug)
                        s["VALIDATE_PRODUCT"] = "YES";
                    break;
                case Platform.macOS:
                    s["MACOSX_DEPLOYMENT_TARGET"] = "27.0";
                    s["SDKROOT"] = "macosx";
                    break;
                default:
                    s["IPHONEOS_DEPLOYMENT_TARGET"] = "27.0";
                    s["MACOSX_DEPLOYMENT_TARGET"] = "27.0";
                    s["SDKROOT"] = "auto";
                    break;
            }
            return s;
        }

        static Dictionary<string, object> SwiftSettings(Dictionary<string, object> s)
        {
            s["SWIFT_APPROACHABLE_CONCURRENCY"] = "YES";
            s["SWIFT_UPCOMING_FEATURE_MEMBER_IMPORT_VISIBILITY"] = "YES";
            s["SWIFT_VERSION"] = "6.0";
            return s;
        }

        // ------------------------------------------------------------------ the project file

        /// <summary>A target: its folder of sources, its product and its settings for Debug and Release.</summary>
        sealed class TargetSpec
        {
            public string Name;
            public string Folder;
            public string ProductType;
            public string ProductFile;
            public string ExplicitFileType;
            public Func<bool, Dictionary<string, object>> Settings;
            public bool Resources;
            public string DependsOn;
            /// <summary>Files of the folder that are no part of the target (an Info.plist the build processes itself).</summary>
            public string[] NotMembers = new string[0];
        }

        static void XcodeProject(Writer w, Platform platform, List<TargetSpec> targets, string runnable, string testTarget)
        {
            var pbx = new Pbxproj(w.Name);
            var products = pbx.Add("group.products", "PBXGroup", "Products");
            var mainGroup = pbx.Add("group.main", "PBXGroup");
            var productRefs = new List<object>();
            var folderRefs = new List<object>();
            var targetObjs = new Dictionary<string, Pbxproj.Obj>();
            var projectObj = pbx.Add("project", "PBXProject", "Project object");
            foreach (TargetSpec t in targets)
            {
                var product = pbx.Add("product." + t.Name, "PBXFileReference", t.ProductFile, true)
                    .Set("explicitFileType", t.ExplicitFileType).Set("includeInIndex", 0).Set("path", t.ProductFile)
                    .Set("sourceTree", "BUILT_PRODUCTS_DIR");
                productRefs.Add(product.Ref);
                var folder = pbx.Add("folder." + t.Name, "PBXFileSystemSynchronizedRootGroup", t.Folder)
                    .Set("path", t.Folder).Set("sourceTree", "<group>");
                folderRefs.Add(folder.Ref);
                var sources = pbx.Add("sources." + t.Name, "PBXSourcesBuildPhase", "Sources")
                    .Set("buildActionMask", 2147483647).Set("files", new object[0]).Set("runOnlyForDeploymentPostprocessing", 0);
                var frameworks = pbx.Add("frameworks." + t.Name, "PBXFrameworksBuildPhase", "Frameworks")
                    .Set("buildActionMask", 2147483647).Set("files", new object[0]).Set("runOnlyForDeploymentPostprocessing", 0);
                var phases = new List<object> { sources.Ref, frameworks.Ref };
                if (t.Resources)
                {
                    var resources = pbx.Add("resources." + t.Name, "PBXResourcesBuildPhase", "Resources")
                        .Set("buildActionMask", 2147483647).Set("files", new object[0]).Set("runOnlyForDeploymentPostprocessing", 0);
                    phases.Add(resources.Ref);
                }
                var debug = pbx.Add("config.debug." + t.Name, "XCBuildConfiguration", "Debug").Set("buildSettings", t.Settings(true)).Set("name", "Debug");
                var release = pbx.Add("config.release." + t.Name, "XCBuildConfiguration", "Release").Set("buildSettings", t.Settings(false)).Set("name", "Release");
                var list = pbx.Add("configs." + t.Name, "XCConfigurationList", $"Build configuration list for PBXNativeTarget \"{t.Name}\"")
                    .Set("buildConfigurations", new object[] { debug.Ref, release.Ref }).Set("defaultConfigurationIsVisible", 0)
                    .Set("defaultConfigurationName", "Release");
                var target = pbx.Add("target." + t.Name, "PBXNativeTarget", t.Name)
                    .Set("buildConfigurationList", list.Ref).Set("buildPhases", phases).Set("buildRules", new object[0])
                    .Set("fileSystemSynchronizedGroups", new object[] { folder.Ref }).Set("name", t.Name)
                    .Set("packageProductDependencies", new object[0]).Set("productName", t.Name).Set("productReference", product.Ref)
                    .Set("productType", t.ProductType);
                targetObjs[t.Name] = target;
                if (t.NotMembers.Length > 0)
                {
                    var exceptions = pbx.Add("exceptions." + t.Name, "PBXFileSystemSynchronizedBuildFileExceptionSet",
                            $"Exceptions for \"{t.Folder}\" folder in \"{t.Name}\" target")
                        .Set("membershipExceptions", t.NotMembers).Set("target", target.Ref);
                    folder.Set("exceptions", new object[] { exceptions.Ref });
                }
            }
            foreach (TargetSpec t in targets.Where(t => t.DependsOn != null))
            {
                var host = targetObjs[t.DependsOn];
                var proxy = pbx.Add("proxy." + t.Name, "PBXContainerItemProxy", "PBXContainerItemProxy")
                    .Set("containerPortal", projectObj.Ref).Set("proxyType", 1).Set("remoteGlobalIDString", host.Id).Set("remoteInfo", t.DependsOn);
                var dependency = pbx.Add("dependency." + t.Name, "PBXTargetDependency", "PBXTargetDependency")
                    .Set("target", host.Ref).Set("targetProxy", proxy.Ref);
                targetObjs[t.Name].Set("dependencies", new object[] { dependency.Ref });
            }
            foreach (var t in targetObjs.Values)
                if (!t.Props.ContainsKey("dependencies"))
                    t.Set("dependencies", new object[0]);
            products.Set("children", productRefs).Set("name", "Products").Set("sourceTree", "<group>");
            mainGroup.Set("children", folderRefs.Concat(new object[] { products.Ref }).ToList()).Set("sourceTree", "<group>");
            var pDebug = pbx.Add("config.debug.project", "XCBuildConfiguration", "Debug").Set("buildSettings", ProjectSettings(true, platform)).Set("name", "Debug");
            var pRelease = pbx.Add("config.release.project", "XCBuildConfiguration", "Release").Set("buildSettings", ProjectSettings(false, platform)).Set("name", "Release");
            var pList = pbx.Add("configs.project", "XCConfigurationList", $"Build configuration list for PBXProject \"{w.Name}\"")
                .Set("buildConfigurations", new object[] { pDebug.Ref, pRelease.Ref }).Set("defaultConfigurationIsVisible", 0)
                .Set("defaultConfigurationName", "Release");
            var targetAttributes = new Dictionary<string, object>();
            foreach (TargetSpec t in targets)
            {
                var attr = new Dictionary<string, object> { ["CreatedOnToolsVersion"] = "27.2" };
                if (t.DependsOn != null)
                    attr["TestTargetID"] = targetObjs[t.DependsOn].Id;
                targetAttributes[targetObjs[t.Name].Id] = attr;
            }
            projectObj.Set("attributes", new Dictionary<string, object>
                {
                    ["BuildIndependentTargetsInParallel"] = "1",
                    ["LastSwiftUpdateCheck"] = "2720",
                    ["LastUpgradeCheck"] = "2720",
                    ["TargetAttributes"] = targetAttributes,
                })
                .Set("buildConfigurationList", pList.Ref).Set("developmentRegion", "en").Set("hasScannedForEncodings", 0)
                .Set("knownRegions", new[] { "en", "Base" }).Set("mainGroup", mainGroup.Ref).Set("minimizedProjectReferenceProxies", 1)
                .Set("preferredProjectObjectVersion", 77).Set("productRefGroup", products.Ref).Set("projectDirPath", "").Set("projectRoot", "")
                .Set("targets", targets.Select(t => (object)targetObjs[t.Name].Ref).ToList());
            w.File($"{w.Name}.xcodeproj/project.pbxproj", pbx.Write(projectObj));
            w.File($"{w.Name}.xcodeproj/project.xcworkspace/contents.xcworkspacedata",
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Workspace\n   version = \"1.0\">\n   <FileRef\n      location = \"self:\">\n   </FileRef>\n</Workspace>\n");
            w.File($"{w.Name}.xcodeproj/xcshareddata/xcschemes/{runnable}.xcscheme",
                Scheme(w.Name, targetObjs[runnable].Id, targets.First(t => t.Name == runnable),
                    testTarget != null ? targetObjs[testTarget].Id : null, testTarget != null ? targets.First(t => t.Name == testTarget) : null));
            w.ProjectRelative = w.Name + ".xcodeproj";
            w.Scheme = runnable;
            w.Made.Project = Path.Combine(w.Folder, w.ProjectRelative);
            w.Made.Scheme = runnable;
        }

        static string Reference(string container, string id, TargetSpec t) =>
            $"            <BuildableReference\n               BuildableIdentifier = \"primary\"\n               BlueprintIdentifier = \"{id}\"\n" +
            $"               BuildableName = \"{Xml(t.ProductFile)}\"\n               BlueprintName = \"{Xml(t.Name)}\"\n" +
            $"               ReferencedContainer = \"container:{Xml(container)}.xcodeproj\">\n            </BuildableReference>\n";

        static string Xml(string s) => s.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;").Replace(">", "&gt;");

        /// <summary>The shared scheme: build and run the product, test with the tests, as Xcode writes one.</summary>
        static string Scheme(string container, string runId, TargetSpec run, string testId, TargetSpec test)
        {
            string runRef = Reference(container, runId, run);
            bool runnable = run.ProductType != "com.apple.product-type.bundle.unit-test";
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Scheme\n   LastUpgradeVersion = \"2720\"\n   version = \"1.7\">\n");
            sb.Append("   <BuildAction\n      parallelizeBuildables = \"YES\"\n      buildImplicitDependencies = \"YES\"\n      buildArchitectures = \"Automatic\">\n");
            sb.Append("      <BuildActionEntries>\n         <BuildActionEntry\n            buildForTesting = \"YES\"\n            buildForRunning = \"YES\"\n");
            sb.Append("            buildForProfiling = \"YES\"\n            buildForArchiving = \"YES\"\n            buildForAnalyzing = \"YES\">\n");
            sb.Append(runRef);
            sb.Append("         </BuildActionEntry>\n      </BuildActionEntries>\n   </BuildAction>\n");
            sb.Append("   <TestAction\n      buildConfiguration = \"Debug\"\n      selectedDebuggerIdentifier = \"Xcode.DebuggerFoundation.Debugger.LLDB\"\n");
            sb.Append("      selectedLauncherIdentifier = \"Xcode.DebuggerFoundation.Launcher.LLDB\"\n      shouldUseLaunchSchemeArgsEnv = \"YES\"\n");
            sb.Append("      shouldAutocreateTestPlan = \"YES\">\n");
            if (test != null)
            {
                sb.Append("      <Testables>\n         <TestableReference\n            skipped = \"NO\"\n            parallelizable = \"YES\">\n");
                sb.Append(Reference(container, testId, test));
                sb.Append("         </TestableReference>\n      </Testables>\n");
            }
            sb.Append("   </TestAction>\n");
            sb.Append("   <LaunchAction\n      buildConfiguration = \"Debug\"\n      selectedDebuggerIdentifier = \"Xcode.DebuggerFoundation.Debugger.LLDB\"\n");
            sb.Append("      selectedLauncherIdentifier = \"Xcode.DebuggerFoundation.Launcher.LLDB\"\n      launchStyle = \"0\"\n      useCustomWorkingDirectory = \"NO\"\n");
            sb.Append("      ignoresPersistentStateOnLaunch = \"NO\"\n      debugDocumentVersioning = \"YES\"\n      debugServiceExtension = \"internal\"\n");
            sb.Append("      allowLocationSimulation = \"YES\">\n");
            if (runnable)
                sb.Append("      <BuildableProductRunnable\n         runnableDebuggingMode = \"0\">\n").Append(runRef).Append("      </BuildableProductRunnable>\n");
            sb.Append("   </LaunchAction>\n");
            sb.Append("   <ProfileAction\n      buildConfiguration = \"Release\"\n      shouldUseLaunchSchemeArgsEnv = \"YES\"\n      savedToolIdentifier = \"\"\n");
            sb.Append("      useCustomWorkingDirectory = \"NO\"\n      debugDocumentVersioning = \"YES\">\n");
            if (runnable)
                sb.Append("      <BuildableProductRunnable\n         runnableDebuggingMode = \"0\">\n").Append(runRef).Append("      </BuildableProductRunnable>\n");
            sb.Append("   </ProfileAction>\n   <AnalyzeAction\n      buildConfiguration = \"Debug\">\n   </AnalyzeAction>\n");
            sb.Append("   <ArchiveAction\n      buildConfiguration = \"Release\"\n      revealArchiveInOrganizer = \"YES\">\n   </ArchiveAction>\n</Scheme>\n");
            return sb.ToString();
        }

        // ------------------------------------------------------------------ the templates

        static void SwiftUIApp(Writer w, Platform platform)
        {
            string n = w.Name, m = w.Module;
            w.File($"{n}/{m}App.swift", $@"import SwiftUI

@main
struct {m}App: App {{
    var body: some Scene {{
        WindowGroup {{
            ContentView()
        }}
    }}
}}
");
            w.File($"{n}/ContentView.swift", $@"import SwiftUI

struct ContentView: View {{
    @State private var count = 0

    var body: some View {{
        VStack(spacing: 16) {{
            Image(systemName: ""globe"")
                .imageScale(.large)
                .foregroundStyle(.tint)
            Text(Greeting.text(for: ""Visual Studio""))
            Button(""Tapped \(count) times"") {{
                count += 1
            }}
            .buttonStyle(.borderedProminent)
        }}
        .padding()
    }}
}}

/// What the app says; the tests check it.
enum Greeting {{
    static func text(for name: String) -> String {{
        ""Hello, \(name)!""
    }}
}}

#Preview {{
    ContentView()
}}
");
            Assets(w, n, platform);
            w.File($"{n}Tests/{m}Tests.swift", $@"import Testing
@testable import {m}

// The app's code runs on the main actor: so do its tests.
@MainActor
struct {m}Tests {{
    @Test func greetingNamesTheVisitor() {{
        #expect(Greeting.text(for: ""Mac"") == ""Hello, Mac!"")
    }}
}}
");
            var app = new TargetSpec
            {
                Name = n,
                Folder = n,
                ProductType = "com.apple.product-type.application",
                ProductFile = n + ".app",
                ExplicitFileType = "wrapper.application",
                Resources = true,
                Settings = debug => AppSettings(w, platform, debug),
            };
            var tests = new TargetSpec
            {
                Name = n + "Tests",
                Folder = n + "Tests",
                ProductType = "com.apple.product-type.bundle.unit-test",
                ProductFile = n + "Tests.xctest",
                ExplicitFileType = "wrapper.cfbundle",
                Resources = true,
                DependsOn = n,
                Settings = debug => TestSettings(w, platform, n),
            };
            XcodeProject(w, platform, new List<TargetSpec> { app, tests }, n, n + "Tests");
        }

        static Dictionary<string, object> AppSettings(Writer w, Platform platform, bool debug)
        {
            var s = SwiftSettings(new Dictionary<string, object>
            {
                ["ASSETCATALOG_COMPILER_APPICON_NAME"] = "AppIcon",
                ["ASSETCATALOG_COMPILER_GLOBAL_ACCENT_COLOR_NAME"] = "AccentColor",
                ["CODE_SIGN_STYLE"] = "Automatic",
                ["CURRENT_PROJECT_VERSION"] = "1",
                ["ENABLE_PREVIEWS"] = "YES",
                ["GENERATE_INFOPLIST_FILE"] = "YES",
                ["MARKETING_VERSION"] = "1.0",
                ["PRODUCT_BUNDLE_IDENTIFIER"] = w.BundleId(),
                ["PRODUCT_NAME"] = "$(TARGET_NAME)",
                ["STRING_CATALOG_GENERATE_SYMBOLS"] = "YES",
                ["SWIFT_DEFAULT_ACTOR_ISOLATION"] = "MainActor",
                ["SWIFT_EMIT_LOC_STRINGS"] = "YES",
            });
            if (platform != Platform.macOS)
            {
                s["INFOPLIST_KEY_UIApplicationSceneManifest_Generation"] = "YES";
                s["INFOPLIST_KEY_UIApplicationSupportsIndirectInputEvents"] = "YES";
                s["INFOPLIST_KEY_UILaunchScreen_Generation"] = "YES";
                s["INFOPLIST_KEY_UISupportedInterfaceOrientations_iPad"] =
                    "UIInterfaceOrientationPortrait UIInterfaceOrientationPortraitUpsideDown UIInterfaceOrientationLandscapeLeft UIInterfaceOrientationLandscapeRight";
                s["INFOPLIST_KEY_UISupportedInterfaceOrientations_iPhone"] =
                    "UIInterfaceOrientationPortrait UIInterfaceOrientationLandscapeLeft UIInterfaceOrientationLandscapeRight";
                s["TARGETED_DEVICE_FAMILY"] = "1,2";
            }
            if (platform != Platform.iOS)
            {
                s["COMBINE_HIDPI_IMAGES"] = "YES";
                s["ENABLE_APP_SANDBOX"] = "YES";
                s["ENABLE_HARDENED_RUNTIME"] = "YES";
                s["ENABLE_USER_SELECTED_FILES"] = "readonly";
                s["INFOPLIST_KEY_NSHumanReadableCopyright"] = "";
                s["REGISTER_APP_GROUPS"] = "YES";
            }
            s["LD_RUNPATH_SEARCH_PATHS"] = platform == Platform.macOS
                ? new[] { "$(inherited)", "@executable_path/../Frameworks" }
                : new[] { "$(inherited)", "@executable_path/Frameworks" };
            if (platform == Platform.Both)
            {
                s["SUPPORTED_PLATFORMS"] = "iphoneos iphonesimulator macosx";
                s["SUPPORTS_MACCATALYST"] = "NO";
                s["LD_RUNPATH_SEARCH_PATHS[sdk=macosx*]"] = new[] { "$(inherited)", "@executable_path/../Frameworks" };
            }
            return s;
        }

        static Dictionary<string, object> TestSettings(Writer w, Platform platform, string host)
        {
            var s = SwiftSettings(new Dictionary<string, object>
            {
                ["BUNDLE_LOADER"] = "$(TEST_HOST)",
                ["CODE_SIGN_STYLE"] = "Automatic",
                ["CURRENT_PROJECT_VERSION"] = "1",
                ["GENERATE_INFOPLIST_FILE"] = "YES",
                ["MARKETING_VERSION"] = "1.0",
                ["PRODUCT_BUNDLE_IDENTIFIER"] = w.BundleId("Tests"),
                ["PRODUCT_NAME"] = "$(TARGET_NAME)",
                ["SWIFT_EMIT_LOC_STRINGS"] = "NO",
                ["TEST_HOST"] = $"$(BUILT_PRODUCTS_DIR)/{host}.app/$(BUNDLE_EXECUTABLE_FOLDER_PATH)/{host}",
            });
            if (platform != Platform.macOS)
                s["TARGETED_DEVICE_FAMILY"] = "1,2";
            if (platform == Platform.Both)
                s["SUPPORTED_PLATFORMS"] = "iphoneos iphonesimulator macosx";
            return s;
        }

        static void Assets(Writer w, string folder, Platform platform)
        {
            w.File($"{folder}/Assets.xcassets/Contents.json", "{\n  \"info\" : {\n    \"author\" : \"xcode\",\n    \"version\" : 1\n  }\n}\n");
            w.File($"{folder}/Assets.xcassets/AccentColor.colorset/Contents.json",
                "{\n  \"colors\" : [\n    {\n      \"idiom\" : \"universal\"\n    }\n  ],\n  \"info\" : {\n    \"author\" : \"xcode\",\n    \"version\" : 1\n  }\n}\n");
            var images = new List<string>();
            if (platform != Platform.macOS)
            {
                images.Add("    {\n      \"idiom\" : \"universal\",\n      \"platform\" : \"ios\",\n      \"size\" : \"1024x1024\"\n    }");
            }
            if (platform != Platform.iOS)
            {
                foreach (string size in new[] { "16x16", "32x32", "128x128", "256x256", "512x512" })
                    foreach (string scale in new[] { "1x", "2x" })
                        images.Add($"    {{\n      \"idiom\" : \"mac\",\n      \"scale\" : \"{scale}\",\n      \"size\" : \"{size}\"\n    }}");
            }
            w.File($"{folder}/Assets.xcassets/AppIcon.appiconset/Contents.json",
                "{\n  \"images\" : [\n" + string.Join(",\n", images) + "\n  ],\n  \"info\" : {\n    \"author\" : \"xcode\",\n    \"version\" : 1\n  }\n}\n");
        }

        /// <summary>An iOS app in Objective-C with UIKit, which calls a class written in Swift, and whose Swift sees its Objective-C.</summary>
        static void ObjCApp(Writer w)
        {
            string n = w.Name, m = w.Module;
            w.File($"{n}/main.m", @"#import <UIKit/UIKit.h>
#import ""AppDelegate.h""

int main(int argc, char *argv[]) {
    NSString *appDelegateClassName;
    @autoreleasepool {
        appDelegateClassName = NSStringFromClass([AppDelegate class]);
    }
    return UIApplicationMain(argc, argv, nil, appDelegateClassName);
}
");
            w.File($"{n}/AppDelegate.h", @"#import <UIKit/UIKit.h>

@interface AppDelegate : UIResponder <UIApplicationDelegate>
@end
");
            w.File($"{n}/AppDelegate.m", @"#import ""AppDelegate.h""

@implementation AppDelegate

- (BOOL)application:(UIApplication *)application didFinishLaunchingWithOptions:(NSDictionary *)launchOptions {
    return YES;
}

- (UISceneConfiguration *)application:(UIApplication *)application configurationForConnectingSceneSession:(UISceneSession *)connectingSceneSession
                              options:(UISceneConnectionOptions *)options {
    return [[UISceneConfiguration alloc] initWithName:@""Default Configuration"" sessionRole:connectingSceneSession.role];
}

@end
");
            w.File($"{n}/SceneDelegate.h", @"#import <UIKit/UIKit.h>

@interface SceneDelegate : UIResponder <UIWindowSceneDelegate>
@property (strong, nonatomic) UIWindow *window;
@end
");
            w.File($"{n}/SceneDelegate.m", @"#import ""SceneDelegate.h""
#import ""ViewController.h""

@implementation SceneDelegate

- (void)scene:(UIScene *)scene willConnectToSession:(UISceneSession *)session options:(UISceneConnectionOptions *)connectionOptions {
    if (![scene isKindOfClass:[UIWindowScene class]]) {
        return;
    }
    self.window = [[UIWindow alloc] initWithWindowScene:(UIWindowScene *)scene];
    self.window.rootViewController = [[ViewController alloc] init];
    [self.window makeKeyAndVisible];
}

@end
");
            w.File($"{n}/ViewController.h", @"#import <UIKit/UIKit.h>

NS_ASSUME_NONNULL_BEGIN

@interface ViewController : UIViewController
/// The text the label shows; Swift reads it too, through the bridging header.
@property (nonatomic, copy, readonly) NSString *greetingText;
@end

NS_ASSUME_NONNULL_END
");
            w.File($"{n}/ViewController.m", $@"#import ""ViewController.h""
// The header the compiler makes of the module's Swift, for Objective-C
#import ""{m}-Swift.h""

@implementation ViewController {{
    UILabel *_label;
}}

- (NSString *)greetingText {{
    return [Greeter greetingFor:@""Visual Studio""];
}}

- (void)viewDidLoad {{
    [super viewDidLoad];
    self.view.backgroundColor = UIColor.systemBackgroundColor;
    _label = [[UILabel alloc] init];
    _label.translatesAutoresizingMaskIntoConstraints = NO;
    _label.text = self.greetingText;
    [self.view addSubview:_label];
    [NSLayoutConstraint activateConstraints:@[
        [_label.centerXAnchor constraintEqualToAnchor:self.view.centerXAnchor],
        [_label.centerYAnchor constraintEqualToAnchor:self.view.centerYAnchor],
    ]];
}}

@end
");
            w.File($"{n}/Greeter.swift", @"import Foundation

/// Written in Swift, called from Objective-C (ViewController.m).
@objc public final class Greeter: NSObject {
    @objc public static func greeting(for name: String) -> String {
        ""Hello, \(name)!""
    }
}
");
            w.File($"{n}/{m}-Bridging-Header.h", @"// What Swift sees of the app's Objective-C
#import ""ViewController.h""
");
            w.File($"{n}/Info.plist", @"<?xml version=""1.0"" encoding=""UTF-8""?>
<!DOCTYPE plist PUBLIC ""-//Apple//DTD PLIST 1.0//EN"" ""http://www.apple.com/DTDs/PropertyList-1.0.dtd"">
<plist version=""1.0"">
<dict>
	<key>UIApplicationSceneManifest</key>
	<dict>
		<key>UIApplicationSupportsMultipleScenes</key>
		<false/>
		<key>UISceneConfigurations</key>
		<dict>
			<key>UIWindowSceneSessionRoleApplication</key>
			<array>
				<dict>
					<key>UISceneConfigurationName</key>
					<string>Default Configuration</string>
					<key>UISceneDelegateClassName</key>
					<string>SceneDelegate</string>
				</dict>
			</array>
		</dict>
	</dict>
</dict>
</plist>
");
            Assets(w, n, Platform.iOS);
            w.File($"{n}Tests/{m}Tests.m", $@"#import <XCTest/XCTest.h>
#import ""{m}-Swift.h""

@interface {m}Tests : XCTestCase
@end

@implementation {m}Tests

- (void)testGreeting {{
    XCTAssertEqualObjects([Greeter greetingFor:@""Mac""], @""Hello, Mac!"");
}}

@end
");
            var app = new TargetSpec
            {
                Name = n,
                Folder = n,
                ProductType = "com.apple.product-type.application",
                ProductFile = n + ".app",
                ExplicitFileType = "wrapper.application",
                Resources = true,
                NotMembers = new[] { "Info.plist" },
                Settings = debug =>
                {
                    var s = AppSettings(w, Platform.iOS, debug);
                    s.Remove("ENABLE_PREVIEWS");
                    s.Remove("SWIFT_DEFAULT_ACTOR_ISOLATION");
                    s["INFOPLIST_FILE"] = $"{n}/Info.plist";
                    s.Remove("INFOPLIST_KEY_UIApplicationSceneManifest_Generation");
                    s["SWIFT_OBJC_BRIDGING_HEADER"] = $"{n}/{m}-Bridging-Header.h";
                    s["DEFINES_MODULE"] = "YES";
                    return s;
                },
            };
            var tests = new TargetSpec
            {
                Name = n + "Tests",
                Folder = n + "Tests",
                ProductType = "com.apple.product-type.bundle.unit-test",
                ProductFile = n + "Tests.xctest",
                ExplicitFileType = "wrapper.cfbundle",
                Resources = true,
                DependsOn = n,
                Settings = debug =>
                {
                    var s = TestSettings(w, Platform.iOS, n);
                    // The app's generated header lies in its own build folder.
                    s["HEADER_SEARCH_PATHS"] = new[] { "$(inherited)", $"$(CONFIGURATION_TEMP_DIR)/{n}.build/DerivedSources" };
                    return s;
                },
            };
            XcodeProject(w, Platform.iOS, new List<TargetSpec> { app, tests }, n, n + "Tests");
        }

        static void Tool(Writer w, bool objc)
        {
            string n = w.Name;
            if (objc)
            {
                w.File($"{n}/main.m", @"#import <Foundation/Foundation.h>

int main(int argc, const char *argv[]) {
    @autoreleasepool {
        NSString *name = argc > 1 ? @(argv[1]) : @""Visual Studio"";
        NSLog(@""Hello, %@!"", name);
        printf(""%s\n"", [[NSString stringWithFormat:@""macOS %@"", NSProcessInfo.processInfo.operatingSystemVersionString] UTF8String]);
    }
    return 0;
}
");
            }
            else
            {
                w.File($"{n}/main.swift", @"import Foundation

let name = CommandLine.arguments.dropFirst().first ?? ""Visual Studio""
print(""Hello, \(name)!"")
print(""macOS \(ProcessInfo.processInfo.operatingSystemVersionString)"")
");
            }
            var tool = new TargetSpec
            {
                Name = n,
                Folder = n,
                ProductType = "com.apple.product-type.tool",
                ProductFile = n,
                ExplicitFileType = "compiled.mach-o.executable",
                Settings = debug =>
                {
                    var s = new Dictionary<string, object>
                    {
                        ["CODE_SIGN_STYLE"] = "Automatic",
                        ["ENABLE_HARDENED_RUNTIME"] = "YES",
                        ["PRODUCT_NAME"] = "$(TARGET_NAME)",
                    };
                    return objc ? s : SwiftSettings(s);
                },
            };
            XcodeProject(w, Platform.macOS, new List<TargetSpec> { tool }, n, null);
        }

        static void Package(Writer w, bool executable)
        {
            string n = w.Name, m = w.Module;
            string product = executable
                ? $"        .executableTarget(\n            name: \"{m}\"\n        ),"
                : $"        .target(\n            name: \"{m}\"\n        ),";
            string products = executable
                ? $"    products: [\n        .executable(name: \"{n}\", targets: [\"{m}\"]),\n    ],\n"
                : $"    products: [\n        .library(name: \"{n}\", targets: [\"{m}\"]),\n    ],\n";
            w.File("Package.swift", $@"// swift-tools-version: 6.2
import PackageDescription

let package = Package(
    name: ""{n}"",
    platforms: [.macOS(.v15), .iOS(.v18)],
{products}    targets: [
{product}
        .testTarget(
            name: ""{m}Tests"",
            dependencies: [""{m}""]
        ),
    ]
)
");
            if (executable)
            {
                w.File($"Sources/{m}/main.swift", $@"/// What the program says; the tests check it.
func greeting(for name: String) -> String {{
    ""Hello, \(name)!""
}}

print(greeting(for: CommandLine.arguments.dropFirst().first ?? ""Visual Studio""))
");
            }
            else
            {
                w.File($"Sources/{m}/{m}.swift", $@"/// A greeting for someone.
public struct Greeting: Sendable {{
    public let name: String

    public init(name: String) {{
        self.name = name
    }}

    public var text: String {{
        ""Hello, \(name)!""
    }}
}}
");
            }
            w.File($"Tests/{m}Tests/{m}Tests.swift", executable
                ? $@"import Testing
@testable import {m}

@Test func greetingNamesTheVisitor() {{
    #expect(greeting(for: ""Mac"") == ""Hello, Mac!"")
}}
"
                : $@"import Testing
@testable import {m}

@Test func greetingNamesTheVisitor() {{
    #expect(Greeting(name: ""Mac"").text == ""Hello, Mac!"")
}}
");
            w.ProjectRelative = ".";
            w.Scheme = executable ? n : "";
            w.Made.Project = w.Folder;
            w.Made.Scheme = w.Scheme;
        }
    }

    /// <summary>Visual Studio's project file for a project of the Mac (.macproj).</summary>
    public static class MacProj
    {
        /// <summary>
        /// The project file: it names the Xcode project, workspace or package folder (@project,
        /// relative to the file), the scheme and the destination, and imports vMac-M's MSBuild files,
        /// which Install.cmd registers.
        /// </summary>
        public static string Content(string project, string scheme, Guid guid, string destination = "mac")
        {
            string X(string s) => (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
            return $@"<?xml version=""1.0"" encoding=""utf-8""?>
<Project ToolsVersion=""Current"" DefaultTargets=""Build"" InitialTargets=""VMacMInstalled"">
  <PropertyGroup Label=""Globals"">
    <ProjectGuid>{{{guid.ToString().ToUpperInvariant()}}}</ProjectGuid>
    <!-- What builds in macOS: an Xcode project or workspace, or the folder of a Swift package (.) -->
    <MacProject>{X(project)}</MacProject>
    <MacScheme>{X(scheme)}</MacScheme>
    <!-- mac, simulator:NAME-OR-ID, device:ID, generic:iOS -->
    <MacDestination>{X(destination)}</MacDestination>
  </PropertyGroup>
  <PropertyGroup>
    <VMacMMSBuild Condition=""'$(VMacMMSBuild)' == ''"">$([MSBuild]::GetRegistryValue('HKEY_CURRENT_USER\Software\vMac-M', 'MSBuild'))</VMacMMSBuild>
  </PropertyGroup>
  <Import Project=""$(VMacMMSBuild)\vMac-M.Mac.props"" Condition=""Exists('$(VMacMMSBuild)\vMac-M.Mac.props')"" />
  <Import Project=""$(VMacMMSBuild)\vMac-M.Mac.targets"" Condition=""Exists('$(VMacMMSBuild)\vMac-M.Mac.targets')"" />
  <!-- Runs before any target: without vMac-M there is nothing to build with. -->
  <Target Name=""VMacMInstalled"">
    <Error Condition=""!Exists('$(VMacMMSBuild)\vMac-M.Mac.targets')""
           Text=""This project builds in vMac-M's macOS. vMac-M's developer tools are not set up for this Windows user: run Install.cmd -DeveloperTools of vMac-M, or turn them on in vMac-M's Control Center, Settings > Developer tools."" />
  </Target>
</Project>
";
        }
    }
}
