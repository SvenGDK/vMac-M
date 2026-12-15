// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace VMacM
{
    /// <summary>Disk images: qemu-img, copies that keep holes, and the shared bases of linked VMs.</summary>
    public static class Images
    {
        static void NeedQemuImg()
        {
            if (!File.Exists(Paths.QemuImg))
                throw new VMacException("vMac-M's programs lack qemu-img. Run Install.cmd again.");
        }

        /// <summary>The images an image reads through: itself first, then its backing files.</summary>
        public static List<Dictionary<string, object>> Chain(string image)
        {
            NeedQemuImg();
            RunResult r = Run.Program(Paths.QemuImg, new[] { "info", "--output=json", "--backing-chain", "-U", image });
            if (r.ExitCode != 0)
                throw new VMacException($"qemu-img cannot read {image}: {r.All}");
            var list = new List<Dictionary<string, object>>();
            if (Json.ParseAny(r.Output) is object[] arr)
                foreach (object o in arr)
                    if (o is Dictionary<string, object> d)
                        list.Add(d);
            return list;
        }

        /// <summary>The image a qcow2 image reads through, or null where it reads through none.</summary>
        public static string BackingFile(string image)
        {
            var chain = Chain(image);
            return chain.Count > 1 ? chain[1].Str("filename") : null;
        }

        /// <summary>Whether a qcow2 image holds data of its own, beyond what it reads through.</summary>
        public static bool HoldsData(string image)
        {
            NeedQemuImg();
            RunResult r = Run.Program(Paths.QemuImg, new[] { "map", "--output=json", "-U", image });
            if (r.ExitCode != 0)
                throw new VMacException($"qemu-img cannot read {image}: {r.All}");
            if (Json.ParseAny(r.Output) is object[] ranges)
                foreach (object o in ranges)
                    if (o is Dictionary<string, object> d && d.Long("depth", -1) == 0 && (d.Bool("present") || d.Bool("data") || d.Bool("zero")))
                        return true;
            return false;
        }

        /// <summary>A new qcow2 image that reads what it does not hold from @backing.</summary>
        public static void CreateOverlay(string overlay, string backing)
        {
            NeedQemuImg();
            string format = IsQcow2(backing) ? "qcow2" : "raw";
            RunResult r = Run.Program(Paths.QemuImg, new[]
            {
                "create", "-q", "-f", "qcow2", "-o", "cluster_size=65536", "-F", format, "-b", Path.GetFullPath(backing), overlay,
            });
            if (r.ExitCode != 0)
                throw new VMacException($"qemu-img cannot make {overlay}: {r.All}");
        }

        public static bool IsQcow2(string image)
        {
            using (var f = new FileStream(Paths.Long(image), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var magic = new byte[4];
                return f.Read(magic, 0, 4) == 4 && magic[0] == 'Q' && magic[1] == 'F' && magic[2] == 'I' && magic[3] == 0xFB;
            }
        }

        /// <summary>Converts an image, its backing files' data with it: progress from 0 to 100.</summary>
        public static void Convert(string source, string target, string format, bool compress, Action<double> progress = null)
        {
            NeedQemuImg();
            var args = new List<string> { "convert", "-p", "-U", "-W", "-m", "8", "-O", format };
            if (compress)
                args.AddRange(new[] { "-c", "-o", "compression_type=zstd,cluster_size=65536" });
            args.Add(source);
            args.Add(target);
            var percent = new Regex(@"\((\d+(?:\.\d+)?)/100%\)");
            RunResult r = Run.Program(Paths.QemuImg, args, null, line =>
            {
                Match m = percent.Match(line);
                if (m.Success)
                    progress?.Invoke(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            });
            if (r.ExitCode != 0)
                throw new VMacException($"qemu-img cannot convert {source}: {r.All}");
        }

        /// <summary>
        /// Copies a file and keeps its holes: only the parts that hold data are read and written,
        /// and those that hold zeros stay holes. ReFS shares the data instead, as a block clone.
        /// </summary>
        public static void SparseCopy(string source, string target, Action<long, long> progress = null)
        {
            using (var src = new FileStream(Paths.Long(source), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
            using (var dst = new FileStream(Paths.Long(target), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20))
            {
                long length = src.Length;
                Native.DeviceIoControl(dst.SafeFileHandle, Native.FSCTL_SET_SPARSE, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
                dst.SetLength(length);
                if (TryBlockClone(src, dst, length))
                {
                    progress?.Invoke(length, length);
                    return;
                }
                var ranges = AllocatedRanges(src.SafeFileHandle, length);
                long total = ranges.Sum(r => r.Length), done = 0;
                var buf = new byte[4 << 20];
                foreach (var range in ranges)
                {
                    long off = range.Offset, end = range.Offset + range.Length;
                    while (off < end)
                    {
                        int n = (int)Math.Min(buf.Length, end - off);
                        src.Position = off;
                        int got = ReadFull(src, buf, n);
                        if (got <= 0)
                            break;
                        if (!AllZero(buf, got))
                        {
                            dst.Position = off;
                            dst.Write(buf, 0, got);
                        }
                        off += got;
                        done += got;
                        progress?.Invoke(done, total);
                    }
                }
                dst.Flush(true);
            }
        }

        static int ReadFull(Stream s, byte[] buf, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = s.Read(buf, got, count - got);
                if (n <= 0)
                    break;
                got += n;
            }
            return got;
        }

        public static bool AllZero(byte[] buf, int count)
        {
            // eight bytes at a time
            int i = 0;
            for (; i + 8 <= count; i += 8)
                if (BitConverter.ToInt64(buf, i) != 0)
                    return false;
            for (; i < count; i++)
                if (buf[i] != 0)
                    return false;
            return true;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct DuplicateExtents
        {
            public IntPtr FileHandle;
            public long SourceOffset;
            public long TargetOffset;
            public long ByteCount;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref DuplicateExtents input, int inputSize,
            IntPtr output, int outputSize, out int returned, IntPtr overlapped);

        /// <summary>ReFS's block clone of all of the file: instant, and shares the clusters.</summary>
        static bool TryBlockClone(FileStream src, FileStream dst, long length)
        {
            const long step = 1L << 30; // ReFS takes up to 4 GB less a cluster at a time
            long rounded = (length + 65535) & ~65535L;
            for (long off = 0; off < rounded; off += step)
            {
                var d = new DuplicateExtents
                {
                    FileHandle = src.SafeFileHandle.DangerousGetHandle(),
                    SourceOffset = off,
                    TargetOffset = off,
                    ByteCount = Math.Min(step, rounded - off),
                };
                if (!DeviceIoControl(dst.SafeFileHandle, Native.FSCTL_DUPLICATE_EXTENTS_TO_FILE, ref d, Marshal.SizeOf(d), IntPtr.Zero, 0, out _, IntPtr.Zero))
                    return off == 0 ? false : throw new VMacException($"Windows stopped cloning {src.Name}: error {Marshal.GetLastWin32Error()}");
            }
            dst.SetLength(length);
            return true;
        }

        /// <summary>Where the file holds data; all of it where Windows says nothing.</summary>
        public static List<Native.AllocatedRange> AllocatedRanges(SafeFileHandle file, long length)
        {
            var result = new List<Native.AllocatedRange>();
            var query = new Native.AllocatedRange { Offset = 0, Length = length };
            var buf = new Native.AllocatedRange[1024];
            while (query.Length > 0)
            {
                bool ok = Native.DeviceIoControl(file, Native.FSCTL_QUERY_ALLOCATED_RANGES, ref query, Marshal.SizeOf(query),
                    buf, buf.Length * Marshal.SizeOf(typeof(Native.AllocatedRange)), out int returned, IntPtr.Zero);
                int error = Marshal.GetLastWin32Error();
                if (!ok && error != Native.ERROR_MORE_DATA)
                {
                    result.Clear();
                    result.Add(new Native.AllocatedRange { Offset = 0, Length = length });
                    return result;
                }
                int count = returned / Marshal.SizeOf(typeof(Native.AllocatedRange));
                for (int i = 0; i < count; i++)
                    result.Add(buf[i]);
                if (ok || count == 0)
                    break;
                long next = buf[count - 1].Offset + buf[count - 1].Length;
                query = new Native.AllocatedRange { Offset = next, Length = length - next };
            }
            return result;
        }

        // ------------------------------------------------------------ shared bases

        /// <summary>Whether an image is one of the shared bases in data\bases.</summary>
        internal static bool IsBase(string image) =>
            string.Equals(Path.GetDirectoryName(Path.GetFullPath(image)), Path.GetFullPath(Paths.Bases), StringComparison.OrdinalIgnoreCase);

        /// <summary>The qcow2 disks in a VM's or template's folder, and the disks its snapshots keep.</summary>
        static IEnumerable<string> DisksOf(string dir)
        {
            foreach (string f in Directory.GetFiles(dir, "*.qcow2"))
                yield return f;
            string snaps = Path.Combine(dir, "snapshots");
            if (Directory.Exists(snaps))
                foreach (string s in Directory.GetDirectories(snaps))
                {
                    string txt = Path.Combine(s, "layer.txt");
                    string layer = File.Exists(txt) ? File.ReadAllText(txt).Trim() : null;
                    if (!string.IsNullOrEmpty(layer))
                        yield return layer;
                }
        }

        /// <summary>
        /// Each disk of every VM, template and snapshot, with the images it reads through: its own file
        /// first. @complete is false where qemu-img could not read a disk, whose bases are then unknown.
        /// </summary>
        static Dictionary<string, List<string>> AllChains(out bool complete)
        {
            complete = true;
            var disks = new List<string>();
            foreach (string parent in new[] { Paths.Vms, Paths.Templates })
                if (Directory.Exists(parent))
                    foreach (string dir in Directory.GetDirectories(parent))
                        disks.AddRange(DisksOf(dir));
            var chains = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string disk in disks.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!File.Exists(disk))
                    continue;
                // Each disk's chain names every base under it, intermediate ones too.
                var chain = new List<string> { disk };
                try
                {
                    foreach (var image in Chain(disk).Skip(1))
                        if (image.Str("filename") is string f)
                            chain.Add(Path.GetFullPath(f));
                }
                catch (VMacException e)
                {
                    complete = false;
                    Log.Warn(e.Message);
                }
                chains[disk] = chain;
            }
            return chains;
        }

        /// <summary>Every image a VM, a template or a snapshot reads through.</summary>
        public static HashSet<string> ImagesInUse() => ImagesInUse(out _);

        /// <summary>
        /// Every image a VM, a template or a snapshot reads through; @complete is false where
        /// qemu-img could not read a disk, whose bases are then unknown.
        /// </summary>
        public static HashSet<string> ImagesInUse(out bool complete)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (List<string> chain in AllChains(out complete).Values)
                used.UnionWith(chain);
            return used;
        }

        /// <summary>The shared bases nothing reads through any longer, which RemoveUnusedBases deletes.</summary>
        public static List<string> UnusedBases()
        {
            var list = new List<string>();
            if (!Directory.Exists(Paths.Bases))
                return list;
            var used = ImagesInUse(out bool complete);
            if (!complete)
                return list; // a disk qemu-img could not read may read through any of them
            foreach (string f in Directory.GetFiles(Paths.Bases))
                if (!used.Contains(Path.GetFullPath(f)))
                    list.Add(f);
            return list;
        }

        /// <summary>
        /// The room deleting a base gives back: none where the file has a second name, which keeps it, as a
        /// VM's disk does after a merge that Windows kept from deleting the base's own name.
        /// </summary>
        public static long BaseBytes(string f) => Native.LinkCount(f) > 1 ? 0 : Math.Max(0, Native.AllocatedSize(f));

        /// <summary>Deletes the shared bases that nothing reads through any longer.</summary>
        public static long RemoveUnusedBases()
        {
            try
            {
                return Exclusive(() =>
                {
                    long freed = 0;
                    foreach (string f in UnusedBases())
                    {
                        long size = BaseBytes(f);
                        if (DeleteName(f))
                        {
                            freed += size;
                            Log.Info($"deleted {f}, which no VM uses any longer");
                        }
                    }
                    // What jobs kept of translated code beside a shared disk goes with the disk.
                    freed += Vm.DeleteSharedCode(true);
                    return freed;
                });
            }
            catch (VMacException e)
            {
                Log.Warn(e.Message); // the next cleanup deletes them
                return 0;
            }
        }

        /// <summary>
        /// Runs @work while no other program of vMac-M changes which disks read through the shared bases or
        /// deletes bases: while a snapshot moves a VM's disk into data\bases, nothing names that disk yet, and
        /// neither a deletion nor a merge may take it for unused then. The work is short; a wait ends after 30 seconds.
        /// </summary>
        internal static T Exclusive<T>(Func<T> work)
        {
            using (Mutex m = QgaClient.Turn("vMac-M.bases"))
            {
                bool owned;
                try
                {
                    owned = m.WaitOne(TimeSpan.FromSeconds(30));
                }
                catch (AbandonedMutexException)
                {
                    owned = true; // a program that did it ended without letting go
                }
                if (!owned)
                    throw new VMacException("Another program of vMac-M changes the disks of VMs now: try again in a moment.");
                try
                {
                    return work();
                }
                finally
                {
                    m.ReleaseMutex();
                }
            }
        }

        /// <summary>Deletes a name of a file, and the file where it has no other: false where Windows refuses.</summary>
        static bool DeleteName(string f)
        {
            try
            {
                if (!File.Exists(Paths.Long(f)))
                    return true;
                File.SetAttributes(Paths.Long(f), File.GetAttributes(Paths.Long(f)) & ~FileAttributes.ReadOnly);
                File.Delete(Paths.Long(f));
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Warn($"{f}: {e.Message}");
                return false;
            }
        }

        /// <summary>
        /// Makes a VM's disk a shared base that nothing writes again, and gives the VM a new disk
        /// that reads through it: the start of a linked clone or of a snapshot. Returns the base.
        /// </summary>
        public static string Freeze(Vm vm, string label) =>
            DiskWork.Run(vm, DiskWork.Layers, $"vMac-M works on {vm.DisplayName}'s disk already: try again once that is done.",
                () => Exclusive(() => FreezeNow(vm, label)));

        static string FreezeNow(Vm vm, string label)
        {
            if (vm.IsRunning)
                throw new VMacException($"Shut {vm.DisplayName} down first.");
            Directory.CreateDirectory(Paths.Bases);
            string disk = vm.DiskFile;
            bool qcow2 = IsQcow2(disk);
            // A disk that holds nothing of its own over a base: that base is the state to keep,
            // and a further layer would only lengthen the chain every read goes through.
            if (qcow2 && BackingFile(disk) is string under && IsBase(under) && !HoldsData(disk))
            {
                Log.Info($"{vm.Name}: its disk holds nothing beyond {under}, which serves as it is");
                return Path.GetFullPath(under);
            }
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string base_ = Path.Combine(Paths.Bases, $"{vm.Name}-{label}-{stamp}" + (qcow2 ? ".qcow2" : ".img"));
            for (int i = 2; File.Exists(base_); i++)
                base_ = Path.Combine(Paths.Bases, $"{vm.Name}-{label}-{stamp}-{i}" + (qcow2 ? ".qcow2" : ".img"));
            string overlay = Path.Combine(vm.Dir, "disk.qcow2");
            // On the same drive as the VMs, a move is a rename: no data moves.
            File.Move(Paths.Long(disk), Paths.Long(base_));
            File.SetAttributes(Paths.Long(base_), File.GetAttributes(Paths.Long(base_)) | FileAttributes.ReadOnly);
            try
            {
                CreateOverlay(overlay, base_);
            }
            catch
            {
                // Put the disk back as it was.
                if (File.Exists(Paths.Long(overlay)))
                    File.Delete(Paths.Long(overlay));
                File.SetAttributes(Paths.Long(base_), FileAttributes.Normal);
                File.Move(Paths.Long(base_), Paths.Long(disk));
                throw;
            }
            if (!string.Equals(vm.Config.GetString("", "disk"), "disk.qcow2", StringComparison.OrdinalIgnoreCase) || !vm.DiskIsQcow2)
            {
                vm.Config.Set("", "disk", "disk.qcow2");
                vm.Config.Set("", "disk_format", "qcow2");
                vm.Config.Save(Path.Combine(vm.Dir, "vm.toml"));
                vm.Reload();
            }
            Log.Info($"{vm.Name}: its disk is the base {base_} now, and it writes {overlay}");
            return base_;
        }

        // ------------------------------------------------------------ merges

        /// <summary>The bases a VM or template reads through: under its disk and under its snapshots.</summary>
        public static HashSet<string> BasesOf(Vm vm)
        {
            var bases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!Directory.Exists(vm.Dir))
                return bases;
            foreach (string disk in DisksOf(vm.Dir))
            {
                if (!File.Exists(disk))
                    continue;
                try
                {
                    foreach (var image in Chain(disk))
                        if (image.Str("filename") is string f && IsBase(f))
                            bases.Add(Path.GetFullPath(f));
                }
                catch (VMacException e)
                {
                    Log.Warn(e.Message);
                }
            }
            return bases;
        }

        /// <summary>
        /// The base right under @disk where nothing but @disk reads through it any longer, so that @disk can
        /// go into it; null where there is none.
        /// </summary>
        static string LoneBase(string disk, Dictionary<string, List<string>> chains)
        {
            if (!chains.TryGetValue(disk, out List<string> chain) || chain.Count < 2 || !IsBase(chain[1]))
                return null;
            string under = chain[1];
            foreach (var other in chains)
                if (!string.Equals(other.Key, disk, StringComparison.OrdinalIgnoreCase) && other.Value.Contains(under, StringComparer.OrdinalIgnoreCase))
                    return null;
            return File.Exists(Paths.Long(under)) ? under : null;
        }

        /// <summary>
        /// What a merge left in a VM's folder where Windows kept it from finishing: a second name of the
        /// merged base, or the VM's former disk, whose data the merged base holds.
        /// </summary>
        static List<string> Leftovers(Vm vm)
        {
            var list = new List<string>();
            foreach (string name in new[] { "disk.qcow2.merged", "disk.img.merged" })
            {
                string f = Path.Combine(vm.Dir, name);
                if (File.Exists(Paths.Long(f)))
                    list.Add(f);
            }
            string disk = vm.DiskFile, former = Path.Combine(vm.Dir, "disk.qcow2");
            if (!vm.DiskIsQcow2 && File.Exists(Paths.Long(former)) && File.Exists(Paths.Long(disk)))
            {
                try
                {
                    if (BackingFile(former) is string under && Native.SameFile(under, disk))
                        list.Add(former);
                }
                catch (VMacException e)
                {
                    Log.Warn(e.Message); // a disk qemu-img cannot read stays
                }
            }
            return list;
        }

        static bool CanMerge(Vm vm, Dictionary<string, List<string>> chains, bool complete) =>
            !vm.IsRunning && (Leftovers(vm).Count > 0 || complete && vm.DiskIsQcow2 && LoneBase(Path.GetFullPath(vm.DiskFile), chains) != null);

        /// <summary>The shut-down VMs and templates whose disk can merge into a base under it.</summary>
        public static List<Vm> Mergeable()
        {
            var chains = AllChains(out bool complete);
            return Vm.All(true).Concat(Vm.Templates()).Where(v => CanMerge(v, chains, complete)).ToList();
        }

        /// <summary>
        /// Merges a shut-down VM's disk into the bases under it that nothing else reads through any longer,
        /// as deleted snapshots and linked clones leave them: the VM keeps its data, reads through fewer
        /// files, and its disk shrinks again where macOS frees room. Nothing happens while the VM runs or
        /// other work on its disk runs. Returns how many bases took in the disk; @freed, the room this gave
        /// back on the drive.
        /// </summary>
        public static int MergeLayers(Vm vm, Action<string, double> progress, out long freed)
        {
            freed = 0;
            if (!DiskWork.TryRun(vm, DiskWork.Layers, () =>
                {
                    // Asked while this holds the VM's disk: a copy for a clone, a backup or an archive that runs
                    // already keeps the files as they are. One that starts now reads what stays the same, or is refused.
                    if (vm.IsRunning || DiskWork.IsRunning(vm, DiskWork.Backup) || DiskWork.IsRunning(vm, DiskWork.Archive) ||
                        DiskWork.IsRunning(vm, DiskWork.Copy))
                        return (0, 0L);
                    return MergeNow(vm, progress);
                }, out (int layers, long bytes) done))
                return 0;
            freed = done.bytes;
            return done.layers;
        }

        static (int layers, long bytes) MergeNow(Vm vm, Action<string, double> progress)
        {
            int layers = 0;
            long freed = 0;
            foreach (string f in Leftovers(vm))
            {
                long size = Native.LinkCount(f) > 1 ? 0 : Math.Max(0, Native.AllocatedSize(f));
                if (DeleteName(f))
                {
                    freed += size;
                    Log.Info($"{vm.Name}: deleted {f}, which an earlier merge left");
                }
            }
            while (!vm.IsRunning && vm.DiskIsQcow2)
            {
                string disk = Path.GetFullPath(vm.DiskFile);
                // No disk reads through the base but the VM's own, nor can one start to: a snapshot or linked clone
                // of this VM is refused until the merge is done, and those of others never read through it.
                string under = Exclusive(() =>
                {
                    var chains = AllChains(out bool complete);
                    return complete ? LoneBase(disk, chains) : null;
                });
                if (under == null)
                    break;
                long before = Math.Max(0, Native.AllocatedSize(disk)) + Math.Max(0, Native.AllocatedSize(under));
                string text = $"Merging {vm.DisplayName}'s disk";
                progress?.Invoke(text, 0);
                Commit(disk, under, p => progress?.Invoke(text, p));
                string now = Adopt(vm, disk, under);
                long after = Math.Max(0, Native.AllocatedSize(now)) +
                             (!string.Equals(now, disk, StringComparison.OrdinalIgnoreCase) && File.Exists(Paths.Long(disk)) ? Math.Max(0, Native.AllocatedSize(disk)) : 0);
                freed += Math.Max(0, before - after);
                layers++;
                Log.Info($"{vm.Name}: its disk merged into {under}, which is its disk {now} now");
            }
            return (layers, freed);
        }

        /// <summary>Writes what @top holds into @base_, the image it reads through: qemu-img's commit.</summary>
        static void Commit(string top, string base_, Action<double> progress)
        {
            NeedQemuImg();
            FileAttributes attributes = File.GetAttributes(Paths.Long(base_));
            File.SetAttributes(Paths.Long(base_), attributes & ~FileAttributes.ReadOnly);
            var percent = new Regex(@"\((\d+(?:\.\d+)?)/100%\)");
            RunResult r = Run.Program(Paths.QemuImg, new[] { "commit", "-p", "-d", "-f", "qcow2", top }, null, line =>
            {
                Match m = percent.Match(line);
                if (m.Success)
                    progress?.Invoke(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            });
            if (r.ExitCode != 0)
            {
                // The base holds part of what @top holds now; through @top, the VM reads what it read before.
                File.SetAttributes(Paths.Long(base_), attributes);
                string why = string.Join(" ", r.All.Replace('\r', '\n').Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !percent.IsMatch(l)));
                throw new VMacException($"qemu-img cannot merge {top} into {base_}: {why}");
            }
        }

        /// <summary>
        /// Makes @base_, into which @disk merged, the VM's disk: in the VM's folder, under the name of a disk of
        /// its kind. The base gets that name as a second one first, so that each step leaves a VM that starts
        /// with all its data; where a VM or program has the former disk open, all stays as it was. Returns the
        /// path of the VM's disk.
        /// </summary>
        static string Adopt(Vm vm, string disk, string base_)
        {
            bool qcow2 = IsQcow2(base_);
            string target = qcow2 ? disk : Path.Combine(vm.Dir, "disk.img");
            string link = target + ".merged";
            if (!DeleteName(link))
                throw new VMacException($"Windows does not let vMac-M delete {link}.");
            Native.Check(Native.CreateHardLink(Paths.Long(link), Paths.Long(base_), IntPtr.Zero), $"Windows cannot give {base_} a second name");
            // A qcow2 base takes the place of the VM's disk in one step; the VM's settings stay.
            if (!Native.MoveFileEx(Paths.Long(link), Paths.Long(target), Native.MOVEFILE_REPLACE_EXISTING | Native.MOVEFILE_WRITE_THROUGH))
            {
                var error = new Win32Exception(Marshal.GetLastWin32Error());
                DeleteName(link);
                throw new VMacException($"{vm.DisplayName}'s disk is in use: {error.Message}");
            }
            if (!qcow2)
            {
                // A raw base gets a name of its own, which the VM's settings then name. Nobody may have the
                // former disk open meanwhile: a VM that started would write it, and lose that at its next start.
                FileStream hold;
                try
                {
                    hold = new FileStream(Paths.Long(disk), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    DeleteName(target);
                    throw new VMacException($"{vm.DisplayName}'s disk is in use: {e.Message}");
                }
                using (hold)
                {
                    try
                    {
                        vm.Config.Set("", "disk", "disk.img");
                        vm.Config.Set("", "disk_format", "raw");
                        vm.Config.Save(Path.Combine(vm.Dir, "vm.toml"));
                    }
                    finally
                    {
                        vm.Reload();
                        if (vm.DiskIsQcow2)
                            DeleteName(target); // the settings did not change
                    }
                }
                // Where Windows keeps the former disk, it reads through the base's own name: the next merge deletes both.
                if (!DeleteName(disk))
                    return target;
            }
            DeleteName(base_);
            return target;
        }
    }
}
