// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace VMacM
{
    public sealed class ArchiveInfo
    {
        public string Name { get; set; }
        public string DisplayName { get; set; }
        public string Archived { get; set; }
        public long DiskBytes { get; set; }
        public long ArchiveBytes { get; set; }
        public string Dir { get; set; }
    }

    /// <summary>
    /// Archived VMs: a VM you don't use for a while, its disk compressed (zstd) into a qcow2 image
    /// in data\archives, which takes a fraction of the room. Unarchiving makes it a VM again.
    /// </summary>
    public static class Archives
    {
        public static List<ArchiveInfo> All()
        {
            var list = new List<ArchiveInfo>();
            if (!Directory.Exists(Paths.Archives))
                return list;
            foreach (string d in Directory.GetDirectories(Paths.Archives))
            {
                string f = Path.Combine(d, "archive.json");
                if (!File.Exists(f))
                    continue;
                var info = Json.Load<ArchiveInfo>(f);
                info.Dir = d;
                list.Add(info);
            }
            return list.OrderBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static ArchiveInfo Find(string name) => All().FirstOrDefault(a =>
            string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(a.DisplayName, name, StringComparison.CurrentCultureIgnoreCase));

        /// <summary>Packs a shut-down VM into an archive and removes it: it starts nowhere meanwhile.</summary>
        public static ArchiveInfo Archive(Vm vm, Action<string, double> progress = null) =>
            DiskWork.Run(vm, DiskWork.Archive, $"vMac-M archives {vm.DisplayName} already.", () =>
                // Its disk's files stay as they are until the VM is gone: no snapshot, linked clone or merge meanwhile.
                DiskWork.Run(vm, DiskWork.Layers, $"vMac-M works on {vm.DisplayName}'s disk now: archive it once that is done.",
                    () => ArchiveNow(vm, progress)));

        static ArchiveInfo ArchiveNow(Vm vm, Action<string, double> progress)
        {
            if (vm.IsRunning)
                throw new VMacException($"Shut {vm.DisplayName} down first.");
            if (vm.IsTemplate)
                throw new VMacException($"{vm.DisplayName} is a template. Make it a VM first.");
            if (Clones.Snapshots(vm).Count > 0)
                throw new VMacException($"{vm.DisplayName} has snapshots, which an archive does not keep. Delete them first.");
            string dir = Path.Combine(Paths.Archives, vm.Name);
            if (Directory.Exists(dir))
                throw new VMacException($"There is an archive named {vm.Name} already.");
            var chain = Images.Chain(vm.DiskFile);
            long virtualSize = chain.Count > 0 ? chain[0].Long("virtual-size") : 0;
            // macOS's own files are compressed already: the archive may take nearly what the disk holds.
            long used = 0;
            foreach (var image in chain)
                used += image.Long("actual-size");
            if (used <= 0)
                used = Native.AllocatedSize(vm.DiskFile);
            long free = Native.FreeSpace(Paths.Data);
            if (free >= 0 && used > 0 && free < used)
                throw new VMacException($"The archive needs up to {used >> 30} GB of free space, and the drive has {free >> 30} GB.");
            Directory.CreateDirectory(dir);
            try
            {
                foreach (string f in Directory.GetFiles(Paths.Long(vm.Dir)))
                {
                    string n = Path.GetFileName(f);
                    if (n.EndsWith(".sock", StringComparison.OrdinalIgnoreCase) || n == "qemu.pid" || Vm.IsCodeFile(n) ||
                        string.Equals(Path.GetFullPath(Paths.Short(f)), Path.GetFullPath(vm.DiskFile), StringComparison.OrdinalIgnoreCase))
                        continue;
                    File.Copy(f, Paths.Long(Path.Combine(dir, n)));
                }
                string target = Path.Combine(dir, "disk.qcow2");
                Images.Convert(vm.DiskFile, target, "qcow2", true, p => progress?.Invoke("Compressing the disk", p));
                var info = new ArchiveInfo
                {
                    Name = vm.Name,
                    DisplayName = vm.DisplayName,
                    Archived = DateTime.Now.ToString("s", CultureInfo.InvariantCulture),
                    DiskBytes = virtualSize,
                    ArchiveBytes = new FileInfo(target).Length,
                };
                Json.Save(Path.Combine(dir, "archive.json"), info);
                info.Dir = dir;
                HashSet<string> shared = Images.BasesOf(vm);
                OpenWith.Unoffer(vm);
                Shortcuts.Remove(vm);
                Clones.TryDeleteFolder(vm.Dir);
                Reims.UpdateVmList();
                Log.Info($"{vm.Name}: archived, {info.ArchiveBytes / 1_000_000} MB");
                // A VM or template that shared a base with it alone merges its disk into that base.
                Clones.MergeRelatives(shared, progress);
                Images.RemoveUnusedBases();
                return info;
            }
            catch
            {
                Clones.TryDeleteFolder(dir);
                throw;
            }
        }

        public static Vm Unarchive(ArchiveInfo archive, Action<string, double> progress = null)
        {
            string dir = Path.Combine(Paths.Vms, archive.Name);
            if (Directory.Exists(dir))
                throw new VMacException($"There is a VM named {archive.Name} already.");
            Directory.CreateDirectory(dir);
            try
            {
                // vm.toml comes last: until the disk is whole, the folder is no VM that starts, nor an installation to go on with.
                foreach (string f in Directory.GetFiles(Paths.Long(archive.Dir)))
                {
                    string n = Path.GetFileName(f);
                    if (n == "archive.json" || n == "disk.qcow2" || n == "vm.toml")
                        continue;
                    File.Copy(f, Paths.Long(Path.Combine(dir, n)));
                }
                string disk = Path.Combine(dir, "disk.img");
                Images.Convert(Path.Combine(archive.Dir, "disk.qcow2"), disk, "raw", false, p => progress?.Invoke("Unpacking the disk", p));
                if (!File.Exists(Path.Combine(dir, "ready.txt")))
                    File.WriteAllText(Path.Combine(dir, "ready.txt"), "Unarchived.");
                TomlDocument toml = TomlDocument.Load(Path.Combine(archive.Dir, "vm.toml"));
                toml.Set("", "disk", "disk.img");
                toml.Set("", "disk_format", "raw");
                toml.Save(Path.Combine(dir, "vm.toml"));
            }
            catch
            {
                Clones.TryDeleteFolder(dir);
                throw;
            }
            Clones.TryDeleteFolder(archive.Dir);
            Reims.UpdateVmList();
            Log.Info($"{archive.Name}: unarchived");
            // Windows offers the Mac apps it offered before the VM was archived.
            OpenWith.Refresh();
            return Vm.Open(dir);
        }
    }
}
