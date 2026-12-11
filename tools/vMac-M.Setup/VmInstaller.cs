// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Threading;

namespace VMacMSetup
{
    /// <summary>A VM to install: what "vmacmctl create" takes.</summary>
    sealed class VmRequest
    {
        public string Root, Data, Name = "macos";
        /// <summary>An IPSW file, or "latest"; null: the version vMac-M was tested with, which it downloads.</summary>
        public string Ipsw;
        /// <summary>0: what suits this PC.</summary>
        public int Cpus, MemoryGiB, DiskGiB;
        public string Resolution;
        public bool Shortcuts = true;

        /// <summary>The command of vMac-M's tools that does the same installation.</summary>
        public string CommandLine()
        {
            var words = new List<string> { "vmacmctl", "create", Name };
            if (Ipsw != null)
                words.AddRange(new[] { "--ipsw", Ipsw });
            if (Cpus > 0)
                words.AddRange(new[] { "--cpus", Cpus.ToString(CultureInfo.InvariantCulture) });
            if (MemoryGiB > 0)
                words.AddRange(new[] { "--memsize", (MemoryGiB * 1024).ToString(CultureInfo.InvariantCulture) });
            if (DiskGiB > 0)
                words.AddRange(new[] { "--disk-size", DiskGiB.ToString(CultureInfo.InvariantCulture) });
            if (Resolution != null)
                words.AddRange(new[] { "--resolution", Resolution });
            if (!Shortcuts)
                words.Add("--no-shortcuts");
            return Machine.Join(words);
        }
    }

    /// <summary>The VM that was installed.</summary>
    sealed class VmResult
    {
        public int Cpus;
        public long MemoryMiB;
    }

    /// <summary>The installation of macOS in a VM. Tests put a recorder in its place.</summary>
    interface IVmInstaller
    {
        /// <summary>The version of vMac-M's tools that install it, for the log.</summary>
        string Tools(Folders site);

        /// <summary>Installs macOS, or goes on with an installation that was cut off. It reports each step with its percentage, or -1.</summary>
        VmResult Install(VmRequest request, Action<string, double> progress, CancellationToken cancel);
    }

    /// <summary>The installation vMac-M's own library does: the one of "vmacmctl create" and the Control Center's New VM.</summary>
    sealed class CoreVmInstaller : IVmInstaller
    {
        public string Tools(Folders site) => CoreBridge.Version(site);

        public VmResult Install(VmRequest request, Action<string, double> progress, CancellationToken cancel) =>
            CoreBridge.Install(request, progress, cancel);
    }

    /// <summary>
    /// What Setup says about the macOS that vMac-M's tools download, before those tools are unpacked: its
    /// version and the size of the download. The numbers come from the VMacM.Core.dll that this Setup installs,
    /// read as data, so they are right for the tools in the dist folder; the ones here stand in where that fails.
    /// </summary>
    static class MacosFacts
    {
        /// <summary>The version vMac-M was tested with, and downloads.</summary>
        public static string Version = VMacM.Installer.MacosVersion;
        /// <summary>The download's size in bytes.</summary>
        public static long Size = 25595954706;
        /// <summary>The download's file name in the installers folder; null where the tools do not say.</summary>
        public static string FileName;

        public static string SizeText => Words.Bytes(Size);

        /// <summary>Reads the facts from the tools of an installation, or from the package of tools that Setup is about to unpack.</summary>
        public static void Read(string binFolder, Func<Stream> toolsZip)
        {
            try
            {
                byte[] library = null;
                string installed = Path.Combine(binFolder ?? "", "VMacM.Core.dll");
                if (!string.IsNullOrEmpty(binFolder) && File.Exists(installed) && toolsZip == null)
                    library = File.ReadAllBytes(installed);
                else if (toolsZip != null)
                    using (Stream zip = toolsZip())
                    using (var archive = new ZipArchive(zip, ZipArchiveMode.Read))
                    {
                        ZipArchiveEntry entry = archive.GetEntry("VMacM.Core.dll");
                        if (entry != null)
                            using (Stream s = entry.Open())
                            using (var copy = new MemoryStream())
                            {
                                s.CopyTo(copy);
                                library = copy.ToArray();
                            }
                    }
                if (library == null)
                    return;
                // Loaded to be read, not to be run: nothing of it executes, and no file stays open.
                Type installer = Assembly.ReflectionOnlyLoad(library).GetType("VMacM.Installer");
                const BindingFlags any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                if (installer?.GetField("MacosVersion", any)?.GetRawConstantValue() is string version)
                    Version = version;
                if (installer?.GetField("IpswSize", any)?.GetRawConstantValue() is long size && size > 0)
                    Size = size;
                if (installer?.GetField("IpswName", any)?.GetRawConstantValue() is string name)
                    FileName = name;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException || e is BadImageFormatException ||
                                      e is FileLoadException || e is TypeLoadException || e is InvalidOperationException || e is NotSupportedException)
            {
                SetupLog.Write("The tools do not tell which macOS they download: " + e.Message);
            }
        }
    }
}
