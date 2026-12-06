// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace VMacM.Xcode
{
    public enum MacProjectKind { XcodeProject, XcodeWorkspace, SwiftPackage }

    /// <summary>Where a build runs: this Mac, a simulated device, a real device, or any device of a platform.</summary>
    public sealed class Destination
    {
        public enum Kinds { Mac, Simulator, Device, Generic }

        public Kinds Kind;
        /// <summary>The simulator's or device's identifier, or a simulator's name.</summary>
        public string Id;
        /// <summary>For Generic: iOS, watchOS, tvOS, visionOS or macOS.</summary>
        public string Platform;

        public static readonly Destination Mac = new Destination { Kind = Kinds.Mac };

        /// <summary>
        /// mac; simulator:NAME-OR-UDID; device:ID; generic:PLATFORM (iOS, watchOS, tvOS, visionOS).
        /// An empty value is this Mac.
        /// </summary>
        public static Destination Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Equals("mac", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("macos", StringComparison.OrdinalIgnoreCase))
                return Mac;
            int colon = text.IndexOf(':');
            string kind = colon < 0 ? text : text.Substring(0, colon);
            string value = colon < 0 ? "" : text.Substring(colon + 1).Trim();
            switch (kind.Trim().ToLowerInvariant())
            {
                case "simulator":
                case "sim":
                    if (value.Length == 0)
                        throw new VMacException("A simulator destination needs a name or identifier: simulator:\"iPhone 17\".");
                    return new Destination { Kind = Kinds.Simulator, Id = value };
                case "device":
                    if (value.Length == 0)
                        throw new VMacException("A device destination needs the device's identifier: device:ID. \"vmacmctl xcode-destinations\" lists them.");
                    return new Destination { Kind = Kinds.Device, Id = value };
                case "generic":
                case "any":
                    return new Destination { Kind = Kinds.Generic, Platform = value.Length == 0 ? "iOS" : value };
                default:
                    throw new VMacException($"\"{text}\" is no destination. Use mac, simulator:NAME, device:ID or generic:PLATFORM.");
            }
        }

        /// <summary>The platform name in build settings (PLATFORM_NAME) a generic destination builds for.</summary>
        public string GenericSdk
        {
            get
            {
                switch ((Platform ?? "iOS").ToLowerInvariant())
                {
                    case "ios": return "iphoneos";
                    case "ios simulator": return "iphonesimulator";
                    case "watchos": return "watchos";
                    case "tvos": return "appletvos";
                    case "visionos":
                    case "xros": return "xros";
                    case "macos": return "macosx";
                    default: return null;
                }
            }
        }

        public override string ToString()
        {
            switch (Kind)
            {
                case Kinds.Simulator: return "simulator:" + Id;
                case Kinds.Device: return "device:" + Id;
                case Kinds.Generic: return "generic:" + Platform;
                default: return "mac";
            }
        }
    }

    /// <summary>
    /// A project of the Mac, as Windows has it: an Xcode project, an Xcode workspace, or a folder
    /// with a Swift package (Package.swift). Its files live on Windows; macOS reaches them through
    /// a shared folder or a linked project folder, and builds into a folder of its own disk.
    /// </summary>
    public sealed class MacProject
    {
        public MacProjectKind Kind;
        /// <summary>The .xcodeproj or .xcworkspace folder, or the package's folder.</summary>
        public string WindowsPath;
        /// <summary>The same in macOS.</summary>
        public string MacPath;
        /// <summary>The folder that holds it: where Visual Studio's project is, and the language server's root.</summary>
        public string WindowsFolder => Kind == MacProjectKind.SwiftPackage ? WindowsPath : Path.GetDirectoryName(WindowsPath);
        public string MacFolder => Kind == MacProjectKind.SwiftPackage ? MacPath : MacPath.Substring(0, MacPath.LastIndexOf('/'));
        public string Name => Kind == MacProjectKind.SwiftPackage ? Path.GetFileName(WindowsPath) : Path.GetFileNameWithoutExtension(WindowsPath);

        /// <summary>
        /// Finds the project at or in @path: an .xcodeproj or .xcworkspace folder, a Package.swift, or a
        /// folder that holds one of them, a workspace before a project before a package.
        /// </summary>
        public static MacProject Find(string path)
        {
            string full = Path.GetFullPath(path).TrimEnd('\\');
            string ext = Path.GetExtension(full).ToLowerInvariant();
            if (ext == ".xcworkspace" && Directory.Exists(full))
                return new MacProject { Kind = MacProjectKind.XcodeWorkspace, WindowsPath = full };
            if (ext == ".xcodeproj" && Directory.Exists(full))
                return new MacProject { Kind = MacProjectKind.XcodeProject, WindowsPath = full };
            if (string.Equals(Path.GetFileName(full), "Package.swift", StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                return new MacProject { Kind = MacProjectKind.SwiftPackage, WindowsPath = Path.GetDirectoryName(full) };
            if (!Directory.Exists(full))
                throw new VMacException($"There is no Xcode project, workspace or Swift package at {full}.");
            // A workspace beside a project is the one to build (CocoaPods makes one so); the workspace
            // inside every .xcodeproj is not.
            string[] workspaces = Directory.GetDirectories(full, "*.xcworkspace");
            if (workspaces.Length == 1)
                return new MacProject { Kind = MacProjectKind.XcodeWorkspace, WindowsPath = workspaces[0] };
            string[] projects = Directory.GetDirectories(full, "*.xcodeproj");
            if (projects.Length == 1)
                return new MacProject { Kind = MacProjectKind.XcodeProject, WindowsPath = projects[0] };
            if (File.Exists(Path.Combine(full, "Package.swift")))
                return new MacProject { Kind = MacProjectKind.SwiftPackage, WindowsPath = full };
            if (workspaces.Length + projects.Length > 1)
                throw new VMacException($"{full} holds more than one Xcode project or workspace: name the one to build.");
            throw new VMacException($"{full} holds no Xcode project, workspace or Swift package (Package.swift).");
        }

        /// <summary>
        /// The folder whose copy in macOS builds work on: @syncRoot where given (a folder above the
        /// project, for projects that use files beside their folder), else the project's folder.
        /// </summary>
        public string SyncRoot(string syncRoot)
        {
            if (string.IsNullOrWhiteSpace(syncRoot))
                return WindowsFolder;
            string root = ProjectFolders.Normalize(syncRoot);
            if (!WindowsFolder.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(WindowsFolder, root, StringComparison.OrdinalIgnoreCase))
                throw new VMacException($"The folder to copy, {root}, does not hold the project {WindowsPath}.");
            return root;
        }

        /// <summary>The copy of the project's folder on the Mac's disk, once it is up to date.</summary>
        public ProjectMirror Mirror { get; private set; }

        /// <summary>
        /// Brings the project's copy on the Mac's disk up to date and gives the project its path
        /// there: builds, the language server and the debugger work on that copy (ProjectMirror).
        /// </summary>
        public ProjectMirror.SyncResult Sync(MacBridge bridge, string home, string syncRoot = null, Action<string> status = null,
            IEnumerable<string> excludes = null)
        {
            Mirror = ProjectMirror.For(bridge, home, SyncRoot(syncRoot), excludes);
            ProjectMirror.SyncResult r = Mirror.Sync(status);
            MacPath = Mirror.ToMac(WindowsPath);
            return r;
        }

        /// <summary>Gives the project its path in a shared folder of macOS, linking its folder where macOS doesn't see it yet.</summary>
        public void MapShared(MacPathMap map)
        {
            // The whole folder that holds it: a project refers to files beside it.
            string folderMac = map.Ensure(WindowsFolder);
            MacPath = Kind == MacProjectKind.SwiftPackage ? folderMac : folderMac + "/" + Path.GetFileName(WindowsPath);
        }

        /// <summary>A short, stable name of this project for folders in macOS: its name and a hash of its path in Windows.</summary>
        public string Key
        {
            get
            {
                using (var sha = SHA256.Create())
                {
                    byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(WindowsPath.ToUpperInvariant()));
                    string hex = string.Concat(h.Take(6).Select(b => b.ToString("x2")));
                    var sb = new StringBuilder();
                    foreach (char c in Name)
                        sb.Append(char.IsLetterOrDigit(c) && c < 0x80 ? c : '-');
                    return sb + "-" + hex;
                }
            }
        }

        /// <summary>Where macOS builds it: a folder of its own disk, in the user's home.</summary>
        public string DerivedData(string home) => $"{home}/Library/Developer/vMac-M/DerivedData/{Key}";

        public override string ToString() => WindowsPath;
    }
}
