// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace VMacM.VisualStudio
{
    /// <summary>A project of the Mac in the open solution, with what its project file and .user file say.</summary>
    public sealed class MacProjectInfo
    {
        public IVsHierarchy Hierarchy;
        /// <summary>The .macproj</summary>
        public string ProjectFile;
        public string Name;
        /// <summary>The Xcode project, workspace or package folder, as a full path of Windows.</summary>
        public string MacProject;
        public string Scheme;
        public string Configuration;
        public string Destination;
        public string Vm;
        public string Xcode;
        /// <summary>The folder copied to macOS, as a full path; null for the project's own folder.</summary>
        public string SyncRoot;
        public List<string> SyncExclude = new List<string>();
        public string DebugArguments;
        public string DebugEnvironment;
        public string DebugWorkingDirectory;
        public bool DebugStopOnEntry;

        public string Folder => Path.GetDirectoryName(ProjectFile);

        /// <summary>vmacmctl's options for this project's VM and Xcode.</summary>
        public IEnumerable<string> VmOptions()
        {
            if (!string.IsNullOrWhiteSpace(Vm))
            {
                yield return "--vm";
                yield return Vm;
            }
            if (!string.IsNullOrWhiteSpace(Xcode))
            {
                yield return "--xcode";
                yield return Xcode;
            }
        }

        /// <summary>vmacmctl's options for the project's copy in macOS.</summary>
        public IEnumerable<string> SyncOptions()
        {
            if (SyncRoot != null)
            {
                yield return "--sync-root";
                yield return SyncRoot;
            }
            foreach (string x in SyncExclude)
            {
                yield return "--sync-exclude";
                yield return x;
            }
        }
    }

    /// <summary>The projects of the Mac (.macproj) of the open solution.</summary>
    public static class MacProjects
    {
        /// <summary>The capability vMac-M.Mac.targets gives each project of the Mac.</summary>
        public const string Capability = "VMacMMac";

        public static bool IsMacProject(IVsHierarchy h)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                return h != null && h.IsCapabilityMatch(Capability);
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is System.Runtime.InteropServices.COMException)
            {
                return false;
            }
        }

        /// <summary>Every loaded project of the Mac.</summary>
        public static List<IVsHierarchy> All()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var list = new List<IVsHierarchy>();
            if (!(Package.GetGlobalService(typeof(SVsSolution)) is IVsSolution solution))
                return list;
            Guid any = Guid.Empty;
            if (solution.GetProjectEnum((uint)__VSENUMPROJFLAGS.EPF_LOADEDINSOLUTION, ref any, out IEnumHierarchies e) != VSConstants.S_OK || e == null)
                return list;
            var one = new IVsHierarchy[1];
            while (e.Next(1, one, out uint n) == VSConstants.S_OK && n == 1)
                if (IsMacProject(one[0]))
                    list.Add(one[0]);
            return list;
        }

        /// <summary>The project selected in Solution Explorer, or the active document's.</summary>
        public static IVsHierarchy Selected()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(Package.GetGlobalService(typeof(SVsShellMonitorSelection)) is IVsMonitorSelection selection))
                return null;
            IntPtr hierPtr = IntPtr.Zero, containerPtr = IntPtr.Zero;
            try
            {
                if (selection.GetCurrentSelection(out hierPtr, out uint _, out IVsMultiItemSelect multi, out containerPtr) != VSConstants.S_OK)
                    return null;
                if (hierPtr != IntPtr.Zero)
                    return System.Runtime.InteropServices.Marshal.GetObjectForIUnknown(hierPtr) as IVsHierarchy;
                if (multi != null && multi.GetSelectionInfo(out uint count, out int _) == VSConstants.S_OK && count > 0)
                {
                    var items = new VSITEMSELECTION[count];
                    if (multi.GetSelectedItems(0, count, items) == VSConstants.S_OK)
                        return items.Select(i => i.pHier).FirstOrDefault(h => h != null);
                }
                return null;
            }
            finally
            {
                if (hierPtr != IntPtr.Zero)
                    System.Runtime.InteropServices.Marshal.Release(hierPtr);
                if (containerPtr != IntPtr.Zero)
                    System.Runtime.InteropServices.Marshal.Release(containerPtr);
            }
        }

        /// <summary>The solution's startup project.</summary>
        public static IVsHierarchy Startup()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (Package.GetGlobalService(typeof(SVsSolutionBuildManager)) is IVsSolutionBuildManager sbm &&
                sbm.get_StartupProject(out IVsHierarchy h) == VSConstants.S_OK)
                return h;
            return null;
        }

        /// <summary>The project of the Mac a command works on: the selected one, else the startup project, else the only one.</summary>
        public static IVsHierarchy Current()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            IVsHierarchy selected = Selected();
            if (IsMacProject(selected))
                return selected;
            IVsHierarchy startup = Startup();
            if (IsMacProject(startup))
                return startup;
            List<IVsHierarchy> all = All();
            return all.Count == 1 ? all[0] : null;
        }

        /// <summary>The project of the Mac the destination box works on: the startup project, else the selected one, else the only one.</summary>
        public static IVsHierarchy ForDestination()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            IVsHierarchy startup = Startup();
            if (IsMacProject(startup))
                return startup;
            IVsHierarchy selected = Selected();
            if (IsMacProject(selected))
                return selected;
            List<IVsHierarchy> all = All();
            return all.Count >= 1 ? all[0] : null;
        }

        public static string ProjectFile(IVsHierarchy h)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (h is IVsProject p && p.GetMkDocument((uint)VSConstants.VSITEMID.Root, out string file) == VSConstants.S_OK)
                return file;
            return null;
        }

        /// <summary>A property as MSBuild evaluates it for the active configuration, with the .user file's.</summary>
        public static string Property(IVsHierarchy h, string name)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(h is IVsBuildPropertyStorage storage))
                return null;
            return storage.GetPropertyValue(name, null, (uint)_PersistStorageType.PST_PROJECT_FILE, out string value) == VSConstants.S_OK
                ? value
                : null;
        }

        /// <summary>Sets a property in the .user file, for all configurations.</summary>
        public static bool SetUserProperty(IVsHierarchy h, string name, string value)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(h is IVsBuildPropertyStorage storage))
                return false;
            return storage.SetPropertyValue(name, null, (uint)_PersistStorageType.PST_USER_FILE, value ?? "") == VSConstants.S_OK;
        }

        public static MacProjectInfo Read(IVsHierarchy h)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string file = ProjectFile(h);
            if (file == null)
                return null;
            string dir = Path.GetDirectoryName(file);
            string Full(string relative) => string.IsNullOrWhiteSpace(relative) ? null : Path.GetFullPath(Path.Combine(dir, relative.Trim()));
            string P(string name) => (Property(h, name) ?? "").Trim();
            var info = new MacProjectInfo
            {
                Hierarchy = h,
                ProjectFile = file,
                Name = Path.GetFileNameWithoutExtension(file),
                MacProject = Full(P("MacProject")),
                Scheme = P("MacScheme"),
                Configuration = P("MacConfiguration"),
                Destination = P("MacDestination"),
                Vm = P("MacVm"),
                Xcode = P("MacXcode"),
                SyncRoot = Full(P("MacSyncRoot")),
                DebugArguments = P("MacDebugArguments"),
                DebugEnvironment = Property(h, "MacDebugEnvironment") ?? "",
                DebugWorkingDirectory = P("MacDebugWorkingDirectory"),
                DebugStopOnEntry = string.Equals(P("MacDebugStopOnEntry"), "true", StringComparison.OrdinalIgnoreCase),
            };
            info.SyncExclude.AddRange(P("MacSyncExclude").Split(';').Select(x => x.Trim()).Where(x => x.Length > 0));
            if (string.IsNullOrEmpty(info.Configuration))
                info.Configuration = P("Configuration");
            if (string.IsNullOrEmpty(info.Destination))
                info.Destination = "mac";
            if (string.IsNullOrEmpty(info.Vm))
                info.Vm = VMacMPackage.Instance?.Options.DefaultVm?.Trim() ?? "";
            return info;
        }

        /// <summary>The project of the Mac a command works on, read; null with the reason told where there is none.</summary>
        public static MacProjectInfo CurrentInfo()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            IVsHierarchy h = Current();
            if (h == null)
            {
                VMacMPackage.Tell("Select a project of the Mac (.macproj) in Solution Explorer first.");
                return null;
            }
            MacProjectInfo info = Read(h);
            if (info?.MacProject == null)
            {
                VMacMPackage.Tell($"{info?.Name ?? "The project"} names no Xcode project, workspace or Swift package: set it in the project's properties, on the Mac page.",
                    true);
                return null;
            }
            return info;
        }
    }
}
