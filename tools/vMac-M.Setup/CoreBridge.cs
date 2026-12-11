// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

namespace VMacMSetup
{
    /// <summary>
    /// Setup's way to vMac-M's own library, VMacM.Core.dll, which installs macOS for vmacmctl and the Control
    /// Center too. Setup.exe is one file and starts without the library: it comes with vMac-M's tools, which
    /// Setup unpacks into data\bin first. Windows looks for a library when the first method that names one of
    /// its types is about to run; by then Attach has told it where the library is.
    ///
    /// Only CoreCalls, below, names types of the library. Everything else in Setup runs without it.
    /// </summary>
    static class CoreBridge
    {
        static string folder;
        static bool attached;

        /// <summary>Says where the library is: the bin folder of the data folder.</summary>
        public static void Attach(string bin)
        {
            folder = bin;
            if (attached)
                return;
            attached = true;
            AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        }

        static Assembly Resolve(object sender, ResolveEventArgs e)
        {
            if (new AssemblyName(e.Name).Name != "VMacM.Core")
                return null;
            string file = Path.Combine(folder, "VMacM.Core.dll");
            return File.Exists(file) ? Assembly.LoadFrom(file) : null;
        }

        /// <summary>The version of the library in an installation's tools.</summary>
        public static string Version(Folders site)
        {
            Attach(site.Bin);
            try
            {
                return CoreCalls.Version(site.Data, site.Root);
            }
            catch (Exception e) when (IsMisfit(e))
            {
                throw Misfit(site.Bin, e);
            }
        }

        /// <summary>Installs macOS in a VM as "vmacmctl create" does, with the library of the tools in the data folder.</summary>
        public static VmResult Install(VmRequest request, Action<string, double> progress, CancellationToken cancel)
        {
            string bin = Path.Combine(request.Data, "bin");
            Attach(bin);
            try
            {
                return CoreCalls.Install(request, progress, cancel);
            }
            catch (Exception e) when (IsMisfit(e))
            {
                throw Misfit(bin, e);
            }
        }

        /// <summary>
        /// The library is missing, or not the one this Setup was built with: Windows says so as the call starts,
        /// before any of it runs. What the library itself fails with, CoreCalls hands on as Setup's own error.
        /// </summary>
        static bool IsMisfit(Exception e) =>
            e is FileNotFoundException || e is FileLoadException || e is BadImageFormatException || e is TypeLoadException || e is MissingMemberException;

        static SetupException Misfit(string bin, Exception e) =>
            new SetupException($"vMac-M's tools in {bin} do not fit this Setup: they are of another version, or files of them are missing. " +
                               "Download vMac-M again and run its Setup.", e);
    }

    /// <summary>The calls into VMacM.Core.dll. No method here runs before CoreBridge.Attach.</summary>
    static class CoreCalls
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string Version(string data, string root)
        {
            VMacM.Paths.Use(data, root);
            return typeof(VMacM.Installer).Assembly.GetName().Version.ToString(3);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static VmResult Install(VmRequest r, Action<string, double> progress, CancellationToken cancel)
        {
            try
            {
                VMacM.Paths.Use(r.Data, r.Root);
                var options = new VMacM.InstallOptions
                {
                    Name = r.Name,
                    Ipsw = r.Ipsw,
                    Cpus = r.Cpus,
                    MemoryGiB = r.MemoryGiB,
                    Resolution = r.Resolution,
                    Shortcuts = r.Shortcuts,
                };
                if (r.DiskGiB > 0)
                    options.DiskGiB = r.DiskGiB;
                VMacM.Vm vm = VMacM.Installer.Install(options, progress, cancel);
                return new VmResult { Cpus = vm.Cpus, MemoryMiB = vm.MemoryMiB };
            }
            catch (VMacM.VMacException e)
            {
                throw new SetupException(e.Message, e);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is Win32Exception || e is InvalidOperationException)
            {
                // Not one of the library's own errors, which say what to do: the log keeps where it came from.
                SetupLog.Error("Installing macOS", e);
                throw new SetupException("The installation of macOS stopped: " + e.Message, e);
            }
        }
    }
}
