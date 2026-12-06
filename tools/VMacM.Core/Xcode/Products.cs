// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VMacM.Xcode
{
    /// <summary>What a build made, and how it starts.</summary>
    public sealed class BuiltProduct
    {
        public string Name;
        /// <summary>The program the debugger starts: for an app, the one inside it.</summary>
        public string MacExecutable;
        /// <summary>The .app (or .appex) folder, where the product is one.</summary>
        public string MacBundle;
        public string BundleId;
        /// <summary>macosx, iphonesimulator, iphoneos, watchsimulator and the like.</summary>
        public string Platform;
        public string ProductType;
        public bool IsApp => MacBundle != null;
        public bool IsForSimulator => Platform != null && Platform.EndsWith("simulator", StringComparison.Ordinal);
        public bool IsForDevice => Platform != null && Platform != "macosx" && !IsForSimulator;
    }

    /// <summary>Where builds put their products: from xcodebuild's build settings, or swift build's folder.</summary>
    public static class Products
    {
        static string CacheFile(BuildRequest r) =>
            Path.Combine(Paths.Cache, "xcode", $"{r.Project.Key}-{r.Scheme}-{r.Configuration}-{r.Destination.Kind}-{r.Destination.Platform}.json"
                .Replace(' ', '_'));

        /// <summary>The project's file whose changes change the products.</summary>
        static DateTime Stamp(MacProject p)
        {
            try
            {
                switch (p.Kind)
                {
                    case MacProjectKind.XcodeProject:
                        return File.GetLastWriteTimeUtc(Path.Combine(p.WindowsPath, "project.pbxproj"));
                    case MacProjectKind.XcodeWorkspace:
                        return Directory.GetFiles(Path.GetDirectoryName(p.WindowsPath), "project.pbxproj", SearchOption.AllDirectories)
                            .Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max();
                    default:
                        return File.GetLastWriteTimeUtc(Path.Combine(p.WindowsPath, "Package.swift"));
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return DateTime.MinValue;
            }
        }

        /// <summary>The runnable product of a build request; asks macOS once per change of the project.</summary>
        public static BuiltProduct Find(MacBridge bridge, BuildRequest r, string developerDir, string home)
        {
            string cache = CacheFile(r);
            DateTime stamp = Stamp(r.Project);
            try
            {
                if (File.Exists(cache))
                {
                    var d = Json.Parse(File.ReadAllText(cache));
                    if (d.Str("stamp") == stamp.Ticks.ToString() && d.Str("developerDir") == developerDir)
                        return Json.Read<BuiltProduct>(Json.Write(d.Obj("product")));
                }
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is InvalidOperationException)
            {
            }
            BuiltProduct product = r.Project.Kind == MacProjectKind.SwiftPackage && r.Destination.Kind == Destination.Kinds.Mac
                ? FromPackage(bridge, r, developerDir, home)
                : FromBuildSettings(bridge, r, developerDir, home);
            Directory.CreateDirectory(Path.GetDirectoryName(cache));
            File.WriteAllText(cache, Json.Write(new Dictionary<string, object>
            {
                ["stamp"] = stamp.Ticks.ToString(),
                ["developerDir"] = developerDir,
                ["product"] = product,
            }));
            return product;
        }

        static BuiltProduct FromBuildSettings(MacBridge bridge, BuildRequest r, string developerDir, string home)
        {
            RemoteCommand c = XcodeBuild.Command(new BuildRequest
            {
                Project = r.Project,
                Scheme = r.Scheme,
                Configuration = r.Configuration,
                Destination = r.Destination,
                Action = "-showBuildSettings",
            }, developerDir, home);
            c.Argv.Insert(c.Argv.Count - 1, "-json");
            c.Argv.Remove("-hideShellScriptEnvironment");
            string json = bridge.MustRun("Reading the build settings", c, 600000);
            int start = json.IndexOf('[');
            if (start < 0)
                throw new VMacException("xcodebuild gave no build settings.");
            var targets = (Json.ParseAny(json.Substring(start)) as System.Collections.IEnumerable)?.Cast<object>()
                .OfType<Dictionary<string, object>>().ToList() ?? new List<Dictionary<string, object>>();
            Dictionary<string, object> Pick(Func<string, bool> type) => targets
                .Select(t => t.Obj("buildSettings"))
                .FirstOrDefault(s => s != null && type(s.Str("PRODUCT_TYPE") ?? ""));
            Dictionary<string, object> settings =
                Pick(t => t == "com.apple.product-type.application" || t.StartsWith("com.apple.product-type.application.", StringComparison.Ordinal)) ??
                Pick(t => t == "com.apple.product-type.tool") ??
                Pick(t => t.Contains("bundle.unit-test") || t.Contains("bundle.ui-testing")) ??
                targets.Select(t => t.Obj("buildSettings")).FirstOrDefault(s => s != null);
            if (settings == null)
                throw new VMacException($"The scheme {r.Scheme} builds nothing that runs.");
            string dir = settings.Str("TARGET_BUILD_DIR");
            string full = settings.Str("FULL_PRODUCT_NAME");
            string exe = settings.Str("EXECUTABLE_PATH");
            string type = settings.Str("PRODUCT_TYPE") ?? "";
            bool bundle = !string.IsNullOrEmpty(settings.Str("WRAPPER_EXTENSION"));
            return new BuiltProduct
            {
                Name = settings.Str("PRODUCT_NAME") ?? settings.Str("TARGET_NAME"),
                MacBundle = bundle ? dir + "/" + full : null,
                MacExecutable = dir + "/" + (string.IsNullOrEmpty(exe) ? full : exe),
                BundleId = settings.Str("PRODUCT_BUNDLE_IDENTIFIER"),
                Platform = settings.Str("PLATFORM_NAME"),
                ProductType = type,
            };
        }

        static BuiltProduct FromPackage(MacBridge bridge, BuildRequest r, string developerDir, string home)
        {
            string config = string.Equals(r.Configuration, "Release", StringComparison.OrdinalIgnoreCase) ? "release" : "debug";
            string scratch = r.Project.DerivedData(home) + "/swiftpm";
            string bin = bridge.MustRun("Asking swift build for its folder", MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "swift", "build",
                "--package-path", r.Project.MacPath, "--scratch-path", scratch, "-c", config, "--show-bin-path"), 600000).Trim().Split('\n').Last().Trim();
            string name = r.Scheme;
            if (string.IsNullOrEmpty(name))
            {
                string json = bridge.MustRun("Reading the package", MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "swift", "package",
                    "--package-path", r.Project.MacPath, "--scratch-path", scratch, "describe", "--type", "json"), 600000);
                int start = json.IndexOf('{');
                var pkg = Json.Parse(start >= 0 ? json.Substring(start) : "{}");
                foreach (object o in pkg.List("products"))
                {
                    if (!(o is Dictionary<string, object> prod))
                        continue;
                    var type = prod.Get("type");
                    bool executable = type is Dictionary<string, object> td ? td.ContainsKey("executable") : (type as string) == "executable";
                    if (executable)
                    {
                        name = prod.Str("name");
                        break;
                    }
                }
                if (string.IsNullOrEmpty(name))
                    throw new VMacException($"The package {r.Project.Name} has no executable product to run.");
            }
            return new BuiltProduct
            {
                Name = name,
                MacExecutable = bin + "/" + name,
                Platform = "macosx",
                ProductType = "com.apple.product-type.tool",
            };
        }
    }
}
