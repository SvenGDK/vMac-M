// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.IO;
using System.Reflection;

namespace VMacM
{
    /// <summary>
    /// Where vMac-M keeps everything. The data folder holds the programs, the VMs and all else that
    /// isn't part of the project; data.txt in the vMac-M folder names it where it is elsewhere, as
    /// Install.cmd puts it on the best drive. The programs of this folder run from data\bin.
    /// </summary>
    public static class Paths
    {
        static string data;
        static string root;

        /// <summary>The data folder.</summary>
        public static string Data => data ?? (data = FindData());

        /// <summary>The vMac-M folder, with Install.cmd, or null where it is unknown.</summary>
        public static string Root => root ?? (root = FindRoot());

        public static string Programs => Path.Combine(Data, "programs");
        public static string Bin => Path.Combine(Data, "bin");
        public static string Guest => Path.Combine(Bin, "guest");
        public static string Vms => Path.Combine(Data, "vms");
        public static string Templates => Path.Combine(Data, "templates");
        public static string Bases => Path.Combine(Data, "bases");
        public static string Archives => Path.Combine(Data, "archives");
        public static string Config => Path.Combine(Data, "config");
        public static string Cache => Path.Combine(Data, "cache");
        public static string Logs => Path.Combine(Data, "logs");
        public static string Downloads => Path.Combine(Data, "downloads");
        public static string Installers => Path.Combine(Data, "installers");
        public static string Settings => Path.Combine(Data, "vmac-m.json");

        public static string ReimsCtl => Path.Combine(Programs, "reims-ctl.exe");
        public static string Qemu => Path.Combine(Programs, "qemu-system-aarch64.exe");
        public static string QemuImg => Path.Combine(Programs, "qemu-img.exe");
        public static string StorageDaemon => Path.Combine(Programs, "qemu-storage-daemon.exe");

        /// <summary>Uses another data folder, as tests do.</summary>
        public static void Use(string dataFolder, string rootFolder = null)
        {
            data = Path.GetFullPath(dataFolder);
            root = rootFolder;
        }

        /// <summary>
        /// The path in Windows' long form (\\?\): it may name aux.img, which is a device's name
        /// to Windows in its short form, and be longer than 260 characters.
        /// </summary>
        public static string Long(string path)
        {
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
                return path;
            string full = Path.GetFullPath(path);
            return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full.Substring(2) : @"\\?\" + full;
        }

        /// <summary>The path without its long-form prefix, as people and QEMU read it.</summary>
        public static string Short(string path)
        {
            if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
                return @"\\" + path.Substring(8);
            return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path.Substring(4) : path;
        }

        public static void EnsureFolders()
        {
            foreach (string f in new[] { Vms, Templates, Bases, Archives, Config, Cache, Logs, Downloads })
                Directory.CreateDirectory(f);
        }

        static string AssemblyFolder => Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);

        static string FindData()
        {
            string env = Environment.GetEnvironmentVariable("VMACM_DATA");
            if (!string.IsNullOrWhiteSpace(env))
                return Path.GetFullPath(env.Trim());
            // data\bin\vMac-M.exe
            string bin = AssemblyFolder;
            string parent = Path.GetDirectoryName(bin);
            if (parent != null && string.Equals(Path.GetFileName(bin), "bin", StringComparison.OrdinalIgnoreCase) &&
                (File.Exists(Path.Combine(parent, "programs", "reims-ctl.exe")) || Directory.Exists(Path.Combine(parent, "vms"))))
                return parent;
            string r = FindRoot();
            if (r != null)
            {
                string pointer = Path.Combine(r, "data.txt");
                if (File.Exists(pointer))
                {
                    string named = File.ReadAllText(pointer).Trim();
                    if (named.Length > 0)
                        return Path.GetFullPath(named);
                }
                return Path.Combine(r, "data");
            }
            throw new VMacException("vMac-M cannot find its data folder. Run Install.cmd first.");
        }

        static string FindRoot()
        {
            string env = Environment.GetEnvironmentVariable("VMACM_ROOT");
            if (!string.IsNullOrWhiteSpace(env))
                return Path.GetFullPath(env.Trim());
            if (data != null)
            {
                string pointer = Path.Combine(data, "root.txt");
                if (File.Exists(pointer))
                {
                    string named = File.ReadAllText(pointer).Trim();
                    if (Directory.Exists(named))
                        return named;
                }
            }
            for (string d = AssemblyFolder; d != null; d = Path.GetDirectoryName(d))
            {
                if (File.Exists(Path.Combine(d, "Install.cmd")) && File.Exists(Path.Combine(d, "scripts", "common.ps1")))
                    return d;
                string pointer = Path.Combine(d, "root.txt");
                if (File.Exists(pointer))
                {
                    string named = File.ReadAllText(pointer).Trim();
                    if (Directory.Exists(named))
                        return named;
                }
            }
            return null;
        }
    }

    /// <summary>An error whose message tells the person what happened and what to do.</summary>
    public class VMacException : Exception
    {
        public VMacException(string message) : base(message) { }
        public VMacException(string message, Exception inner) : base(message, inner) { }
    }
}
