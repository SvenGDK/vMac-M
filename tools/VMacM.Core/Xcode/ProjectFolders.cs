// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace VMacM.Xcode
{
    /// <summary>
    /// The folders of Windows that macOS builds from without a shared folder of their own: vMac-M
    /// shares one folder with every VM, data\projects, as /Volumes/WindowsProjects, and puts a
    /// junction into it for each project folder. QEMU's shared folder follows those junctions and
    /// nothing else there, and macOS can't add or remove any (patch 0013), so a project folder
    /// shows up in macOS the moment vMac-M links it, with no restart.
    /// </summary>
    public static class ProjectFolders
    {
        public const string Tag = "WindowsProjects";
        public const string MacRoot = "/Volumes/" + Tag;

        public static string Root => Path.Combine(Paths.Data, "projects");

        public sealed class Entry
        {
            public string Name;
            /// <summary>The folder of Windows the junction leads to.</summary>
            public string Target;
            public string MacPath => MacRoot + "/" + Name;
        }

        /// <summary>The linked folders, those whose folder no longer exists among them.</summary>
        public static List<Entry> All()
        {
            var list = new List<Entry>();
            if (!Directory.Exists(Root))
                return list;
            foreach (string dir in Directory.GetDirectories(Root))
            {
                string target = JunctionTarget(dir);
                if (target != null)
                    list.Add(new Entry { Name = Path.GetFileName(dir), Target = target });
            }
            return list.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Links @folder for macOS, where it isn't yet, and returns its entry.</summary>
        public static Entry Link(string folder)
        {
            string full = Normalize(folder);
            if (!Directory.Exists(full))
                throw new VMacException($"The folder {full} does not exist.");
            if (full.StartsWith(@"\\", StringComparison.Ordinal))
                throw new VMacException(Wsl.SharedFolderRefusal(full) ??
                                        $"{full} is a folder of the network, which vMac-M can't pass on to macOS this way. " +
                                        "Share it in the VM's settings, or work on a copy on a drive of this PC.");
            Directory.CreateDirectory(Root);
            var all = All();
            Entry existing = all.FirstOrDefault(e => string.Equals(Normalize(e.Target), full, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
                return existing;
            string baseName = NameFor(full);
            string name = baseName;
            for (int i = 2; Directory.Exists(Path.Combine(Root, name)) || File.Exists(Path.Combine(Root, name)); i++)
                name = baseName + "-" + i;
            string link = Path.Combine(Root, name);
            Directory.CreateDirectory(link);
            try
            {
                MakeJunction(link, full);
            }
            catch
            {
                try
                {
                    Directory.Delete(link);
                }
                catch (IOException)
                {
                }
                throw;
            }
            Log.Info($"project folder {full} is {MacRoot}/{name} in macOS");
            return new Entry { Name = name, Target = full };
        }

        /// <summary>Removes the link named @name; the folder it leads to stays as it is.</summary>
        public static bool Unlink(string name)
        {
            string link = Path.Combine(Root, name);
            if (JunctionTarget(link) == null)
                return false;
            // A junction goes as an empty folder does; what it leads to is not touched.
            Directory.Delete(link, false);
            return true;
        }

        /// <summary>Removes the links whose folders no longer exist.</summary>
        public static int Prune()
        {
            int n = 0;
            foreach (Entry e in All())
                if (!Directory.Exists(e.Target) && Unlink(e.Name))
                    n++;
            return n;
        }

        public static string Normalize(string folder)
        {
            string full = Path.GetFullPath(folder);
            if (full.Length > 3)
                full = full.TrimEnd('\\', '/');
            return full;
        }

        /// <summary>A name for macOS: the folder's own, with what macOS's tools trip over replaced.</summary>
        static string NameFor(string full)
        {
            string leaf = Path.GetFileName(full);
            if (string.IsNullOrEmpty(leaf))
                leaf = "Drive-" + full.Substring(0, 1);
            var sb = new StringBuilder();
            foreach (char c in leaf)
                sb.Append(char.IsLetterOrDigit(c) && c < 0x80 || c == '-' || c == '_' || c == '.' ? c : '-');
            string name = sb.ToString().Trim('-', '.');
            while (name.Contains("--"))
                name = name.Replace("--", "-");
            if (name.Length == 0)
                name = "Project";
            return name.Length > 60 ? name.Substring(0, 60).TrimEnd('-', '.') : name;
        }

        // ------------------------------------------------------------------ junctions

        const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
        const uint ShareAll = 7;
        const uint OpenExisting = 3;
        const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
        const uint FsctlSetReparsePoint = 0x000900A4, FsctlGetReparsePoint = 0x000900A8;
        const uint TagMountPoint = 0xA0000003;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags,
            IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, byte[] output, int outputSize,
            out int returned, IntPtr overlapped);

        static void MakeJunction(string link, string target)
        {
            string substitute = @"\??\" + target;
            byte[] sub = Encoding.Unicode.GetBytes(substitute);
            byte[] print = Encoding.Unicode.GetBytes(target);
            int dataLength = 8 + sub.Length + 2 + print.Length + 2;
            var buf = new byte[8 + dataLength];
            BitConverter.GetBytes(TagMountPoint).CopyTo(buf, 0);
            BitConverter.GetBytes((ushort)dataLength).CopyTo(buf, 4);
            BitConverter.GetBytes((ushort)0).CopyTo(buf, 8); // substitute name offset
            BitConverter.GetBytes((ushort)sub.Length).CopyTo(buf, 10);
            BitConverter.GetBytes((ushort)(sub.Length + 2)).CopyTo(buf, 12); // print name offset
            BitConverter.GetBytes((ushort)print.Length).CopyTo(buf, 14);
            sub.CopyTo(buf, 16);
            print.CopyTo(buf, 16 + sub.Length + 2);
            using (SafeFileHandle h = CreateFileW(link, GenericRead | GenericWrite, ShareAll, IntPtr.Zero, OpenExisting,
                       BackupSemantics | OpenReparsePoint, IntPtr.Zero))
            {
                if (h.IsInvalid)
                    throw new VMacException($"vMac-M could not link {target}: {new Win32Exception().Message}");
                if (!DeviceIoControl(h, FsctlSetReparsePoint, buf, buf.Length, null, 0, out _, IntPtr.Zero))
                    throw new VMacException($"vMac-M could not link {target}: {new Win32Exception().Message}");
            }
        }

        /// <summary>The folder a junction leads to, or null where @path is no junction.</summary>
        public static string JunctionTarget(string path)
        {
            if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                return null;
            using (SafeFileHandle h = CreateFileW(path, GenericRead, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint,
                       IntPtr.Zero))
            {
                if (h.IsInvalid)
                    return null;
                var buf = new byte[16 * 1024];
                if (!DeviceIoControl(h, FsctlGetReparsePoint, null, 0, buf, buf.Length, out int got, IntPtr.Zero) || got < 16)
                    return null;
                if (BitConverter.ToUInt32(buf, 0) != TagMountPoint)
                    return null;
                int subOffset = BitConverter.ToUInt16(buf, 8), subLength = BitConverter.ToUInt16(buf, 10);
                if (16 + subOffset + subLength > got)
                    return null;
                string target = Encoding.Unicode.GetString(buf, 16 + subOffset, subLength);
                if (target.StartsWith(@"\??\", StringComparison.Ordinal))
                    target = target.Substring(4);
                return target;
            }
        }
    }
}
