// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace VMacM
{
    public sealed class SnapshotInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string Created { get; set; }
        public string Layer { get; set; }
    }

    /// <summary>Clones, linked clones, templates, snapshots, and the deletion of VMs.</summary>
    public static class Clones
    {
        /// <summary>The files of a VM that are not its disk, and that a copy of it takes along.</summary>
        static IEnumerable<string> SmallFiles(Vm vm)
        {
            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "disk.img", "disk.qcow2", "qemu.pid", "ready.txt", "vm.toml", "vmac.json",
            };
            foreach (string f in Directory.GetFiles(Paths.Long(vm.Dir)))
            {
                string name = Path.GetFileName(f);
                if (skip.Contains(name) || name.EndsWith(".sock", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || Vm.IsCodeFile(name) ||
                    string.Equals(Path.GetFullPath(Paths.Short(f)), Path.GetFullPath(vm.DiskFile), StringComparison.OrdinalIgnoreCase))
                    continue;
                yield return name;
            }
        }

        public static string RandomMac()
        {
            var b = new byte[3];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(b);
            return $"52:54:00:{b[0]:x2}:{b[1]:x2}:{b[2]:x2}";
        }

        /// <summary>
        /// Copies a VM: a full clone has a disk of its own; a linked clone reads what both had
        /// from a shared base and keeps only what it changes. The source must be shut down.
        /// </summary>
        public static Vm Clone(Vm source, string displayName, bool linked, bool template = false, Action<string, double> progress = null) =>
            // The source starts nowhere while its disk is copied, or frozen for a linked clone.
            DiskWork.Run(source, DiskWork.Copy, $"vMac-M copies {source.DisplayName}'s disk already: clone it once that is done.",
                () => CloneNow(source, displayName, linked, template, progress));

        /// <summary>
        /// A linked clone for a job, which several programs may ask for at once: each waits its
        /// turn at the source's disk, up to @waitSeconds, where Clone would refuse.
        /// </summary>
        public static Vm LinkedCloneInTurn(Vm source, string name, int waitSeconds, System.Threading.CancellationToken cancel = default)
        {
            var until = DateTime.UtcNow.AddSeconds(waitSeconds);
            while (true)
            {
                // A job that is stopped while it waits for its turn makes no clone any more.
                cancel.ThrowIfCancellationRequested();
                if (DiskWork.TryRun(source, DiskWork.Copy, () => CloneNow(source, name, true, false, null), out Vm made))
                    return made;
                if (DateTime.UtcNow > until)
                    throw new VMacException($"vMac-M works on {source.DisplayName}'s disk for over {waitSeconds} seconds: try again once that is done.");
                cancel.WaitHandle.WaitOne(200);
            }
        }

        static Vm CloneNow(Vm source, string displayName, bool linked, bool template, Action<string, double> progress)
        {
            if (source.IsRunning)
                throw new VMacException($"Shut {source.DisplayName} down first.");
            Paths.EnsureFolders();
            string name = Vm.NewName(displayName);
            string dir = Path.Combine(template ? Paths.Templates : Paths.Vms, name);
            if (Directory.Exists(dir))
                throw new VMacException($"There is a folder {dir} already.");
            if (linked && !source.DiskIsQcow2 && Images.IsQcow2(source.DiskFile))
                throw new VMacException($"{source.DisplayName}'s settings name a raw disk, but it is a qcow2 image. Check vm.toml.");
            Directory.CreateDirectory(dir);
            try
            {
                foreach (string f in SmallFiles(source))
                    File.Copy(Paths.Long(Path.Combine(source.Dir, f)), Paths.Long(Path.Combine(dir, f)));
                string disk;
                if (linked)
                {
                    progress?.Invoke("Freezing the disk both VMs read", -1);
                    string base_ = Images.Freeze(source, "base");
                    disk = Path.Combine(dir, "disk.qcow2");
                    Images.CreateOverlay(disk, base_);
                }
                else if (Images.IsQcow2(source.DiskFile))
                {
                    // A qcow2 disk and what it reads through, as one raw disk of its own
                    disk = Path.Combine(dir, "disk.img");
                    Images.Convert(source.DiskFile, disk, "raw", false, p => progress?.Invoke("Copying the disk", p));
                }
                else
                {
                    disk = Path.Combine(dir, "disk.img");
                    Images.SparseCopy(source.DiskFile, disk, (done, total) => progress?.Invoke("Copying the disk", total > 0 ? done * 100.0 / total : 100));
                }
                TomlDocument toml = TomlDocument.Load(Path.Combine(source.Dir, "vm.toml"));
                toml.Set("", "name", name);
                toml.Set("", "disk", Path.GetFileName(disk));
                toml.Set("", "disk_format", disk.EndsWith(".qcow2", StringComparison.OrdinalIgnoreCase) ? "qcow2" : "raw");
                if (toml.Get("network", "mac") != null)
                    toml.Set("network", "mac", RandomMac());
                // Two VMs can't take the same port of this PC.
                toml.Remove("network", "ssh_port");
                toml.Save(Path.Combine(dir, "vm.toml"));

                source.Reload();
                var settings = Json.Read<VmSettings>(Json.Write(source.Settings));
                settings.DisplayName = displayName;
                settings.CreatedFrom = source.DisplayName;
                settings.Created = DateTime.Now.ToString("s", CultureInfo.InvariantCulture);
                settings.Autostart = "off";
                settings.PhysicalDisks.Clear(); // a drive can be one VM's alone
                settings.LastBackup = null;
                Json.Save(Path.Combine(dir, "vmac.json"), settings);
                File.WriteAllText(Path.Combine(dir, "ready.txt"), $"Made from {source.DisplayName}.");
                CopySnapshotsNot(dir);
            }
            catch
            {
                TryDeleteFolder(dir);
                throw;
            }
            Reims.UpdateVmList();
            Log.Info($"{name}: {(linked ? "linked clone" : "clone")} of {source.Name}{(template ? ", a template" : "")}");
            return Vm.Open(dir);
        }

        static void CopySnapshotsNot(string dir)
        {
            // A clone starts with no snapshots of its own.
            string snaps = Path.Combine(dir, "snapshots");
            if (Directory.Exists(snaps))
                TryDeleteFolder(snaps);
        }

        public static void TryDeleteFolder(string dir)
        {
            try
            {
                if (!Directory.Exists(Paths.Long(dir)))
                    return;
                foreach (string f in Directory.GetFiles(Paths.Long(dir), "*", SearchOption.AllDirectories))
                    File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(Paths.Long(dir), true);
            }
            catch (IOException e)
            {
                Log.Warn($"{dir}: {e.Message}");
            }
            catch (UnauthorizedAccessException e)
            {
                Log.Warn($"{dir}: {e.Message}");
            }
        }

        /// <summary>Makes a VM a template: it no longer starts, and new VMs come from it.</summary>
        public static Vm ConvertToTemplate(Vm vm)
        {
            if (vm.IsTemplate)
                return vm;
            return DiskWork.Run(vm, DiskWork.Layers, $"vMac-M works on {vm.DisplayName}'s disk now: try again once that is done.", () =>
            {
                if (vm.IsRunning)
                    throw new VMacException($"Shut {vm.DisplayName} down first.");
                Directory.CreateDirectory(Paths.Templates);
                string target = Path.Combine(Paths.Templates, vm.Name);
                if (Directory.Exists(target))
                    throw new VMacException($"There is a template named {vm.Name} already.");
                // While the folder moves, a look at the VMs' disks would miss it, and take its bases for unused.
                Images.Exclusive(() =>
                {
                    Directory.Move(Paths.Long(vm.Dir), Paths.Long(target));
                    return true;
                });
                OpenWith.Unoffer(vm);
                Shortcuts.Remove(vm);
                Reims.UpdateVmList();
                Log.Info($"{vm.Name}: a template now");
                return Vm.Open(target);
            });
        }

        /// <summary>
        /// Gives a shut-down VM another name: its folder's, by which the commands know it. What
        /// Windows offers of it under its old name (shortcuts, Open with) goes.
        /// </summary>
        public static Vm Rename(Vm vm, string name)
        {
            if (!Vm.ValidName(name))
                throw new VMacException("A VM's name has up to 30 letters (A to Z), digits and hyphens.");
            if (string.Equals(vm.Name, name, StringComparison.Ordinal))
                return vm;
            return DiskWork.Run(vm, DiskWork.Layers, $"vMac-M works on {vm.DisplayName}'s disk now: try again once that is done.", () =>
            {
                if (vm.IsRunning)
                    throw new VMacException($"Shut {vm.DisplayName} down first.");
                bool sameFolder = string.Equals(vm.Name, name, StringComparison.OrdinalIgnoreCase);
                if (!sameFolder && (Directory.Exists(Path.Combine(Paths.Vms, name)) || Directory.Exists(Path.Combine(Paths.Templates, name)) ||
                                    Directory.Exists(Path.Combine(Paths.Archives, name))))
                    throw new VMacException($"There is a VM, a template or an archive named {name} already.");
                string target = Path.Combine(Path.GetDirectoryName(vm.Dir), name);
                OpenWith.Unoffer(vm);
                Shortcuts.Remove(vm);
                Images.Exclusive(() =>
                {
                    if (sameFolder)
                    {
                        // The same name in other letters: Windows moves a folder onto itself only by way of another name.
                        string between = target + ".renaming";
                        Directory.Move(Paths.Long(vm.Dir), Paths.Long(between));
                        Directory.Move(Paths.Long(between), Paths.Long(target));
                    }
                    else
                        Directory.Move(Paths.Long(vm.Dir), Paths.Long(target));
                    return true;
                });
                TomlDocument toml = TomlDocument.Load(Path.Combine(target, "vm.toml"));
                toml.Set("", "name", name);
                toml.Save(Path.Combine(target, "vm.toml"));
                Reims.UpdateVmList();
                Log.Info($"{vm.Name}: named {name} now");
                return Vm.Open(target);
            });
        }

        /// <summary>Makes a template a VM again.</summary>
        public static Vm ConvertToVm(Vm template)
        {
            if (!template.IsTemplate)
                return template;
            return DiskWork.Run(template, DiskWork.Layers, $"vMac-M works on {template.DisplayName}'s disk now: try again once that is done.", () =>
            {
                string target = Path.Combine(Paths.Vms, template.Name);
                if (Directory.Exists(target))
                    throw new VMacException($"There is a VM named {template.Name} already.");
                Images.Exclusive(() =>
                {
                    Directory.Move(Paths.Long(template.Dir), Paths.Long(target));
                    return true;
                });
                Reims.UpdateVmList();
                Log.Info($"{template.Name}: a VM again");
                OpenWith.Refresh();
                return Vm.Open(target);
            });
        }

        /// <summary>
        /// Deletes a VM or template and everything in it; bases nothing uses go with it. A VM or template that
        /// shared a base with it alone merges its disk into that base. Returns how many such bases took in a disk.
        /// </summary>
        public static int Delete(Vm vm, Action<string, double> progress = null) => Delete(vm, progress, true);

        /// <summary>
        /// Deletes a VM as Delete does. Without @merge, what it shared a base with stays as it is: a
        /// template that serves one job after another keeps its base, and is not merged and frozen
        /// again around each of them.
        /// </summary>
        public static int Delete(Vm vm, Action<string, double> progress, bool merge)
        {
            string busy = $"vMac-M works on {vm.DisplayName}'s disk now: delete it once that is done.";
            HashSet<string> shared = DiskWork.Run(vm, DiskWork.Layers, busy, () =>
            {
                if (vm.IsRunning)
                    throw new VMacException($"Shut {vm.DisplayName} down first.");
                foreach (string kind in new[] { DiskWork.Backup, DiskWork.Archive, DiskWork.Copy })
                    if (DiskWork.IsRunning(vm, kind))
                        throw new VMacException(busy);
                HashSet<string> bases = Images.BasesOf(vm);
                OpenWith.Unoffer(vm);
                Shortcuts.Remove(vm);
                if (!vm.IsTemplate)
                {
                    Reims.UpdateVmList();
                    RunResult r = Reims.Run("delete", vm.Name, "--yes");
                    if (r.ExitCode != 0)
                        Log.Warn($"reims-ctl delete {vm.Name}: {Reims.Clean(r.All)}");
                }
                TryDeleteFolder(vm.Dir);
                if (Directory.Exists(Paths.Long(vm.Dir)))
                    throw new VMacException($"Windows did not let vMac-M delete all of {vm.Dir}: a program may hold a file of it.");
                Reims.UpdateVmList();
                Log.Info($"{vm.Name}: deleted");
                return bases;
            });
            int merged = merge ? MergeRelatives(shared, progress) : 0;
            Images.RemoveUnusedBases();
            return merged;
        }

        /// <summary>
        /// After a VM or template is gone: the shut-down VMs and templates that read through one of @bases merge
        /// their disk into the base where they are the last to read through it. Returns how many bases took in a disk.
        /// </summary>
        public static int MergeRelatives(HashSet<string> bases, Action<string, double> progress)
        {
            int merged = 0;
            if (bases.Count == 0)
                return 0;
            foreach (Vm other in Vm.All(true).Concat(Vm.Templates()))
                if (!other.IsRunning && Images.BasesOf(other).Overlaps(bases))
                    merged += Merge(other, progress);
            return merged;
        }

        /// <summary>Merges a VM's disk where it can. A merge that fails leaves the VM as it was, and says why in the log.</summary>
        static int Merge(Vm vm, Action<string, double> progress)
        {
            try
            {
                return Images.MergeLayers(vm, progress, out _);
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
            {
                Log.Warn($"{vm.Name}: its disk did not merge: {e.Message}");
                return 0;
            }
        }

        // ------------------------------------------------------------ snapshots

        static string SnapshotsDir(Vm vm) => Path.Combine(vm.Dir, "snapshots");

        public static List<SnapshotInfo> Snapshots(Vm vm)
        {
            var list = new List<SnapshotInfo>();
            string dir = SnapshotsDir(vm);
            if (!Directory.Exists(dir))
                return list;
            foreach (string d in Directory.GetDirectories(dir))
            {
                string f = Path.Combine(d, "snapshot.json");
                if (File.Exists(f))
                    list.Add(Json.Load<SnapshotInfo>(f));
            }
            return list.OrderBy(s => s.Created, StringComparer.Ordinal).ThenBy(s => s.Id.Length).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();
        }

        /// <summary>Keeps the VM's state as it is: its disk becomes a base, and its small files are copied.</summary>
        public static SnapshotInfo TakeSnapshot(Vm vm, string name, string description) =>
            DiskWork.Run(vm, DiskWork.Layers, $"vMac-M works on {vm.DisplayName}'s disk already: try again once that is done.",
                () => TakeNow(vm, name, description));

        static SnapshotInfo TakeNow(Vm vm, string name, string description)
        {
            if (vm.IsRunning)
                throw new VMacException($"Shut {vm.DisplayName} down first: vMac-M takes snapshots of a VM that is off.");
            // The time names the snapshot. One taken in the same second gets a number, and a folder of its own: a
            // failure deletes the folder it made, and no other snapshot's.
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string id = stamp;
            for (int i = 2; Directory.Exists(Path.Combine(SnapshotsDir(vm), id)); i++)
                id = $"{stamp}-{i}";
            string dir = Path.Combine(SnapshotsDir(vm), id);
            Directory.CreateDirectory(dir);
            try
            {
                foreach (string f in SmallFiles(vm))
                    File.Copy(Paths.Long(Path.Combine(vm.Dir, f)), Paths.Long(Path.Combine(dir, f)));
                File.Copy(Paths.Long(Path.Combine(vm.Dir, "vm.toml")), Paths.Long(Path.Combine(dir, "vm.toml")));
                string layer = Images.Freeze(vm, "snapshot");
                File.WriteAllText(Path.Combine(dir, "layer.txt"), layer);
                var info = new SnapshotInfo
                {
                    Id = id,
                    Name = string.IsNullOrWhiteSpace(name) ? "Snapshot " + DateTime.Now.ToString("g", CultureInfo.CurrentCulture) : name,
                    Description = description ?? "",
                    Created = DateTime.Now.ToString("s", CultureInfo.InvariantCulture),
                    Layer = layer,
                };
                Json.Save(Path.Combine(dir, "snapshot.json"), info);
                Log.Info($"{vm.Name}: snapshot {id}");
                return info;
            }
            catch
            {
                TryDeleteFolder(dir);
                throw;
            }
        }

        /// <summary>Goes back to a snapshot: what changed since it is gone.</summary>
        public static void SwitchToSnapshot(Vm vm, string id) =>
            DiskWork.Run(vm, DiskWork.Layers, $"vMac-M works on {vm.DisplayName}'s disk already: try again once that is done.", () =>
            {
                SwitchNow(vm, id);
                return true;
            });

        static void SwitchNow(Vm vm, string id)
        {
            if (vm.IsRunning)
                throw new VMacException($"Shut {vm.DisplayName} down first.");
            SnapshotInfo snap = Snapshots(vm).FirstOrDefault(s => s.Id == id || string.Equals(s.Name, id, StringComparison.CurrentCultureIgnoreCase))
                ?? throw new VMacException($"{vm.DisplayName} has no snapshot {id}.");
            if (!File.Exists(snap.Layer))
                throw new VMacException($"The disk of snapshot {snap.Name} is gone: {snap.Layer}");
            string dir = Path.Combine(SnapshotsDir(vm), snap.Id);
            string disk = vm.DiskFile;
            string next = Path.Combine(vm.Dir, "disk.qcow2.new");
            if (File.Exists(next))
                File.Delete(next);
            Images.CreateOverlay(next, snap.Layer);
            foreach (string f in Directory.GetFiles(Paths.Long(dir)))
            {
                string n = Path.GetFileName(f);
                if (n == "snapshot.json" || n == "layer.txt")
                    continue;
                File.Copy(f, Paths.Long(Path.Combine(vm.Dir, n)), true);
            }
            if (File.Exists(Paths.Long(disk)))
            {
                File.SetAttributes(Paths.Long(disk), FileAttributes.Normal);
                File.Delete(Paths.Long(disk));
            }
            File.Move(Paths.Long(next), Paths.Long(Path.Combine(vm.Dir, "disk.qcow2")));
            vm.Reload();
            vm.Config.Set("", "disk", "disk.qcow2");
            vm.Config.Set("", "disk_format", "qcow2");
            vm.Config.Save(Path.Combine(vm.Dir, "vm.toml"));
            Images.RemoveUnusedBases();
            Log.Info($"{vm.Name}: back at snapshot {snap.Id}");
        }

        /// <summary>
        /// Deletes a snapshot; the VM stays as it is. Where nothing but the VM reads through the snapshot's disk
        /// any longer, the VM's disk merges into it while the VM is shut down: one file again, which shrinks
        /// where macOS frees room. Returns how many such disks took in the VM's.
        /// </summary>
        public static int DeleteSnapshot(Vm vm, string id, Action<string, double> progress = null) =>
            DiskWork.Run(vm, DiskWork.Layers, $"vMac-M works on {vm.DisplayName}'s disk already: try again once that is done.", () =>
            {
                SnapshotInfo snap = Snapshots(vm).FirstOrDefault(s => s.Id == id || string.Equals(s.Name, id, StringComparison.CurrentCultureIgnoreCase))
                    ?? throw new VMacException($"{vm.DisplayName} has no snapshot {id}.");
                TryDeleteFolder(Path.Combine(SnapshotsDir(vm), snap.Id));
                Log.Info($"{vm.Name}: deleted snapshot {snap.Id}");
                int merged = vm.IsRunning ? 0 : Merge(vm, progress);
                // Its disk goes once nothing reads through it.
                Images.RemoveUnusedBases();
                return merged;
            });
    }

    /// <summary>The shortcuts that start a VM: on the desktop and in the Start menu.</summary>
    public static class Shortcuts
    {
        public static string File(Environment.SpecialFolder folder, Vm vm) =>
            Path.Combine(Environment.GetFolderPath(folder), (vm.Name == "macos" ? "macOS" : $"macOS ({vm.Name})") + ".lnk");

        public static void Remove(Vm vm)
        {
            foreach (var folder in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs })
            {
                string f = File(folder, vm);
                try
                {
                    if (System.IO.File.Exists(f))
                        System.IO.File.Delete(f);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }

        /// <summary>A shortcut that starts the VM through the vMac-M app, with the VM's icon.</summary>
        public static void Create(Vm vm, Environment.SpecialFolder folder) =>
            Make(File(folder, vm), AppLink.AppExe, "start " + vm.Name, vm.IconFile ?? Path.Combine(Paths.Bin, "macos.ico"), "Starts " + vm.DisplayName);

        /// <summary>Makes the VM's shortcuts again where it has some: its name or icon changed.</summary>
        public static void Refresh(Vm vm)
        {
            foreach (var folder in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs })
                if (System.IO.File.Exists(File(folder, vm)))
                    Create(vm, folder);
        }

        /// <summary>A shortcut file: WScript.Shell's, which every Windows has.</summary>
        public static void Make(string file, string target, string arguments, string icon, string description)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
                return;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            dynamic shell = Activator.CreateInstance(shellType);
            try
            {
                dynamic link = shell.CreateShortcut(file);
                link.TargetPath = target;
                link.Arguments = arguments ?? "";
                link.WorkingDirectory = Path.GetDirectoryName(target);
                link.IconLocation = (System.IO.File.Exists(icon ?? "") ? icon : target) + ",0";
                link.Description = description ?? "";
                link.Save();
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link);
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            }
        }
    }
}
