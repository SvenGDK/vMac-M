// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading;

namespace VMacM
{
    public sealed class HostDisk
    {
        public uint Number;
        public string UniqueId;
        public string Name;
        public string Bus;
        public long Size;
        public bool IsBoot;
        public bool IsSystem;
        public bool IsOffline;
        public bool HoldsVms;
        public bool HoldsVMacM;
        public bool HoldsPageFile;
        /// <summary>APFS, HFS+, NTFS... as the partitions' types say</summary>
        public string Formats = "";
        /// <summary>The drive letters of its volumes, such as "D:, E:", which Windows loses while a VM has the drive.</summary>
        public string Letters = "";

        /// <summary>Why the VM can't have it, or null where it can.</summary>
        /// <summary>What Windows needs the drive for, or null: it stays Windows', as a disk and as a USB device.</summary>
        public string Refusal =>
            IsBoot || IsSystem ? "Windows starts from it" :
            HoldsPageFile ? "Windows' page file is on it" :
            HoldsVms ? "vMac-M's VMs are on it" :
            HoldsVMacM ? "vMac-M itself is on it" : null;

        /// <summary>
        /// Why no VM can have the drive as its disk, or null. An empty card reader is no disk; as a USB
        /// device, macOS can have it, and the card that goes in later.
        /// </summary>
        public string DiskRefusal => Refusal ?? (Size <= 0 ? "it has no medium in it" : null);

        /// <summary>What it holds: its formats, and its drive letters in Windows.</summary>
        public string Holds => string.Join("; ", new[] { Formats, Letters }.Where(x => x.Length > 0));

        public override string ToString() => $"{Number}: {Name}, {Size >> 30} GB, {Bus}{(Holds.Length > 0 ? ", " + Holds : "")}";
    }

    /// <summary>The drives and smart card readers of this PC that a VM can be given.</summary>
    public static class HostDevices
    {
        const string Storage = @"\\.\root\Microsoft\Windows\Storage";

        static readonly Dictionary<string, string> GptTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["{7c3457ef-0000-11aa-aa11-00306543ecac}"] = "APFS",
            ["{48465300-0000-11aa-aa11-00306543ecac}"] = "HFS+",
            ["{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}"] = "NTFS, exFAT or FAT32",
            ["{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}"] = "EFI",
            ["{e3c9e316-0b5c-4db8-817d-f92df00215ae}"] = "Microsoft reserved",
            ["{de94bba4-06d1-4d40-a16a-bfd50179d6ac}"] = "Windows recovery",
        };

        static readonly string[] BusTypes =
        {
            "Unknown", "SCSI", "ATAPI", "ATA", "1394", "SSA", "Fibre Channel", "USB", "RAID", "iSCSI", "SAS", "SATA", "SD",
            "MMC", "Virtual", "File-backed virtual", "Storage spaces", "NVMe", "SCM", "UFS",
        };

        public static List<HostDisk> Disks()
        {
            var list = new List<HostDisk>();
            string dataDrive = DriveLetter(Paths.Data);
            string programDrive = DriveLetter(Path.GetDirectoryName(typeof(HostDevices).Assembly.Location));
            // vMac-M's own folder, with Install.cmd and its scripts, where the data folder is on another drive
            string rootDrive = Paths.Root != null ? DriveLetter(Paths.Root) : "";
            HashSet<char> pageDrives = PageFileDrives();
            uint? dataDisk = null, programDisk = null, rootDisk = null;
            var formats = new Dictionary<uint, SortedSet<string>>();
            var letters = new Dictionary<uint, SortedSet<char>>();
            var pageDisks = new HashSet<uint>();
            // The file system of each volume with a drive letter: a partition's type says only "Windows data".
            var systems = new Dictionary<char, string>();
            try
            {
                using (var volumes = new ManagementObjectSearcher(Storage, "SELECT DriveLetter, FileSystem FROM MSFT_Volume"))
                    foreach (ManagementObject v in volumes.Get())
                        if (v["DriveLetter"] is char l && char.IsLetter(l) && v["FileSystem"] is string fs && fs.Length > 0)
                            systems[char.ToUpperInvariant(l)] = fs;
                using (var parts = new ManagementObjectSearcher(Storage, "SELECT DiskNumber, DriveLetter, GptType, MbrType FROM MSFT_Partition"))
                    foreach (ManagementObject p in parts.Get())
                    {
                        uint n = Convert.ToUInt32(p["DiskNumber"]);
                        if (!formats.TryGetValue(n, out var set))
                            formats[n] = set = new SortedSet<string>();
                        if (p["DriveLetter"] is char c && char.IsLetter(c))
                        {
                            if (systems.TryGetValue(char.ToUpperInvariant(c), out string system))
                                set.Add(system);
                            char letter = char.ToUpperInvariant(c);
                            if (!letters.TryGetValue(n, out var on))
                                letters[n] = on = new SortedSet<char>();
                            on.Add(letter);
                            if (letter.ToString() == dataDrive)
                                dataDisk = n;
                            if (letter.ToString() == programDrive)
                                programDisk = n;
                            if (letter.ToString() == rootDrive)
                                rootDisk = n;
                            if (pageDrives.Contains(letter))
                                pageDisks.Add(n);
                            if (system != null)
                                continue;
                        }
                        if (p["GptType"] is string gpt && GptTypes.TryGetValue(gpt, out string kind))
                            set.Add(kind);
                        else if (p["MbrType"] is ushort mbr && mbr != 0)
                            set.Add(mbr == 7 ? "NTFS or exFAT" : mbr == 0x0C || mbr == 0x0B ? "FAT32" : mbr == 0xAF ? "HFS+" : "MBR type " + mbr);
                    }
                using (var disks = new ManagementObjectSearcher(Storage,
                    "SELECT Number, UniqueId, FriendlyName, BusType, Size, IsBoot, IsSystem, IsOffline FROM MSFT_Disk"))
                    foreach (ManagementObject d in disks.Get())
                    {
                        uint n = Convert.ToUInt32(d["Number"]);
                        ushort bus = Convert.ToUInt16(d["BusType"]);
                        list.Add(new HostDisk
                        {
                            Number = n,
                            UniqueId = d["UniqueId"] as string ?? "",
                            Name = (d["FriendlyName"] as string ?? "Disk " + n).Trim(),
                            Bus = bus < BusTypes.Length ? BusTypes[bus] : "Bus " + bus,
                            Size = Convert.ToInt64(d["Size"]),
                            IsBoot = d["IsBoot"] is bool b && b,
                            IsSystem = d["IsSystem"] is bool s && s,
                            IsOffline = d["IsOffline"] is bool o && o,
                            HoldsVms = dataDisk == n,
                            HoldsVMacM = programDisk == n || rootDisk == n,
                            HoldsPageFile = pageDisks.Contains(n),
                            Formats = formats.TryGetValue(n, out var set) ? string.Join(", ", set.Where(x => x != "Microsoft reserved")) : "",
                            Letters = letters.TryGetValue(n, out var on) ? string.Join(", ", on.Select(l => l + ":")) : "",
                        });
                    }
            }
            catch (ManagementException e)
            {
                throw new VMacException("Windows does not list its disks: " + e.Message, e);
            }
            return list.OrderBy(d => d.Number).ToList();
        }

        /// <summary>The upper-case drive letter of a path, or "" for a network path.</summary>
        static string DriveLetter(string path)
        {
            string root = Path.GetPathRoot(Path.GetFullPath(Paths.Short(path))) ?? "";
            return root.Length >= 2 && root[1] == ':' ? char.ToUpperInvariant(root[0]).ToString() : "";
        }

        /// <summary>The drive letters of Windows' page files: a drive with one has to stay online.</summary>
        static HashSet<char> PageFileDrives()
        {
            var set = new HashSet<char>();
            try
            {
                using (var files = new ManagementObjectSearcher(@"\\.\root\cimv2", "SELECT Name FROM Win32_PageFileUsage"))
                    foreach (ManagementObject f in files.Get())
                        if (f["Name"] is string name && name.Length >= 2 && name[1] == ':')
                            set.Add(char.ToUpperInvariant(name[0]));
            }
            catch (ManagementException)
            {
                // Without the list, the drive Windows starts from, where the page file is by default, stays refused anyway.
            }
            return set;
        }

        public static HostDisk FindDisk(string uniqueIdOrNumber)
        {
            var disks = Disks();
            return disks.FirstOrDefault(d => string.Equals(d.UniqueId, uniqueIdOrNumber, StringComparison.OrdinalIgnoreCase)) ??
                   disks.FirstOrDefault(d => d.Number.ToString() == uniqueIdOrNumber);
        }

        /// <summary>The smart card readers Windows knows; none where its smart card service is off.</summary>
        public static List<string> SmartCardReaders()
        {
            var list = new List<string>();
            if (Native.SCardEstablishContext(Native.SCARD_SCOPE_USER, IntPtr.Zero, IntPtr.Zero, out IntPtr ctx) != 0)
                return list;
            try
            {
                int len = 0;
                if (Native.SCardListReaders(ctx, null, null, ref len) != 0 || len == 0)
                    return list;
                var buf = new char[len];
                if (Native.SCardListReaders(ctx, null, buf, ref len) != 0)
                    return list;
                list.AddRange(new string(buf, 0, len).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries));
            }
            finally
            {
                Native.SCardReleaseContext(ctx);
            }
            return list;
        }

        // ------------------------------------------------------ the disk helper

        /// <summary>The socket over which the VM reads and writes one of its drives.</summary>
        public static string DiskSocket(Vm vm, int index) => vm.Socket("disk" + index);

        /// <summary>
        /// Gives the VM its drives at its start: for each, a helper with administrator rights
        /// takes the drive from Windows and serves it to QEMU, until the VM stops. Windows asks
        /// for approval once for all of them.
        /// </summary>
        public static Dictionary<string, string> PrepareDisks(Vm vm, Action<string> status = null)
        {
            var sockets = new Dictionary<string, string>();
            if (vm.Settings.PhysicalDisks.Count == 0)
                return sockets;
            // An elevated program gets an environment of its own: it learns the data folder here.
            var args = new List<string> { "disk-helper", vm.Name, "--data", Paths.Data };
            int i = 0;
            foreach (var entry in vm.Settings.PhysicalDisks)
            {
                string socket = DiskSocket(vm, i++);
                if (File.Exists(socket))
                    File.Delete(socket);
                sockets[entry.UniqueId] = socket;
            }
            string ready = Path.Combine(vm.Dir, "disks-ready.txt");
            if (File.Exists(ready))
                File.Delete(ready);
            string release = Path.Combine(vm.Dir, "disks-release.txt");
            if (File.Exists(release))
                File.Delete(release);
            string helper = Path.Combine(Paths.Bin, "vmacmsrvctl.exe");
            status?.Invoke("Windows asks to let vMac-M give the drives to macOS");
            var start = new ProcessStartInfo(helper, Run.Join(args))
            {
                UseShellExecute = true,
                Verb = Native.IsElevated() ? "" : "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            Process p;
            try
            {
                p = Process.Start(start);
            }
            catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                throw new VMacException("The drives stay Windows': the approval was declined. Remove them from the VM's settings, or approve.");
            }
            // The helper says when every drive is served, or why one is not.
            var deadline = DateTime.UtcNow.AddMinutes(2);
            while (!File.Exists(ready))
            {
                if (p != null && p.HasExited)
                    throw new VMacException("The helper for the drives stopped: " + HelperError(vm));
                if (DateTime.UtcNow > deadline)
                    throw new VMacException("The helper for the drives does not get ready.");
                Thread.Sleep(250);
            }
            string text = File.ReadAllText(ready).Trim();
            if (text != "ok")
                throw new VMacException(text);
            return sockets;
        }

        /// <summary>Tells the helper that the VM did not start: it gives the drives back at once.</summary>
        public static void ReleaseDisks(Vm vm)
        {
            try
            {
                File.WriteAllText(Path.Combine(vm.Dir, "disks-release.txt"), "The VM did not start.");
            }
            catch (IOException e)
            {
                Log.Warn($"{vm.Name}: {e.Message}");
            }
        }

        static string HelperError(Vm vm)
        {
            string f = Path.Combine(vm.Dir, "disks-ready.txt");
            return File.Exists(f) ? File.ReadAllText(f).Trim() : "see " + Log.File;
        }

        /// <summary>
        /// The helper itself, with administrator rights: it takes each drive offline in Windows,
        /// serves it with qemu-storage-daemon, waits until the VM has run and stopped, and gives
        /// the drives back as they were.
        /// </summary>
        public static int RunHelper(string vmName)
        {
            Vm vm = Vm.Get(vmName);
            string ready = Path.Combine(vm.Dir, "disks-ready.txt");
            string release = Path.Combine(vm.Dir, "disks-release.txt");
            if (File.Exists(release))
                File.Delete(release);
            var restore = new List<(uint number, bool wasOffline)>();
            var locks = new List<Microsoft.Win32.SafeHandles.SafeFileHandle>();
            var daemons = new List<Process>();
            try
            {
                if (!Native.IsElevated())
                    throw new VMacException("The helper for the drives needs administrator rights.");
                int i = 0;
                foreach (var entry in vm.Settings.PhysicalDisks)
                {
                    HostDisk disk = FindDisk(entry.UniqueId) ?? throw new VMacException($"The drive {entry.Name} is not plugged in.");
                    if (disk.DiskRefusal != null)
                        throw new VMacException($"The drive {disk.Name} stays Windows': {disk.DiskRefusal}.");
                    if (!disk.IsOffline)
                    {
                        // Windows' programs keep the files they have open on it: the VM takes the drive
                        // once they closed them, as Windows' own ejection asks.
                        var held = LockVolumes(disk);
                        uint code = SetOffline(disk.Number, true, false);
                        if (code == 0)
                        {
                            // Offline, the volumes are gone from Windows until it comes back online.
                            restore.Add((disk.Number, false));
                            foreach (var h in held)
                                h.Dispose();
                        }
                        else if (code == 1)
                            // Windows takes no removable drive (a USB stick, a memory card) offline: its
                            // volumes stay locked and dismounted instead, for as long as the VM has it.
                            locks.AddRange(held);
                        else
                        {
                            foreach (var h in held)
                            {
                                Native.DeviceIoControl(h, FSCTL_UNLOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
                                h.Dispose();
                            }
                            throw new VMacException($"Windows does not take drive {disk.Number} offline (error {code}).");
                        }
                    }
                    string socket = DiskSocket(vm, i++);
                    if (File.Exists(socket))
                        File.Delete(socket);
                    var start = new ProcessStartInfo(Paths.StorageDaemon, Run.Join(new[]
                    {
                        "--blockdev", $"driver=host_device,node-name=drive,filename=\\\\.\\PhysicalDrive{disk.Number},cache.direct=on",
                        "--nbd-server", $"addr.type=unix,addr.path={VmControl.Opt(socket)}",
                        "--export", "type=nbd,id=export,node-name=drive,name=disk,writable=on",
                    }))
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                    Process d = Process.Start(start);
                    daemons.Add(d);
                    // What the daemon says goes to the log as it comes: a full pipe would stop it.
                    var said = new System.Text.StringBuilder();
                    string name = disk.Name;
                    DataReceivedEventHandler take = (s, e) =>
                    {
                        if (e.Data == null)
                            return;
                        lock (said)
                            if (said.Length < 4096)
                                said.AppendLine(e.Data);
                        Log.Warn($"qemu-storage-daemon ({name}): {e.Data}");
                    };
                    d.OutputDataReceived += take;
                    d.ErrorDataReceived += take;
                    d.BeginOutputReadLine();
                    d.BeginErrorReadLine();
                    var deadline = DateTime.UtcNow.AddSeconds(20);
                    while (!File.Exists(socket))
                    {
                        if (d.HasExited)
                        {
                            d.WaitForExit(); // the last lines
                            lock (said)
                                throw new VMacException($"qemu-storage-daemon cannot open {disk.Name}: {said.ToString().Trim()}");
                        }
                        if (DateTime.UtcNow > deadline)
                            throw new VMacException($"qemu-storage-daemon does not serve {disk.Name}.");
                        Thread.Sleep(100);
                    }
                    Log.Info($"{vm.Name}: drive {disk.Number} ({disk.Name}) is served at {socket}");
                }
                File.WriteAllText(ready, "ok");
                // The VM starts now; the drives are its until it stops.
                var until = DateTime.UtcNow.AddMinutes(3);
                int? pid = null;
                while (pid == null && DateTime.UtcNow < until && !File.Exists(release))
                {
                    pid = vm.Pid;
                    Thread.Sleep(500);
                }
                if (pid != null)
                    VmControl.WaitForExit(pid.Value, int.MaxValue / 1000);
                return 0;
            }
            catch (Exception e)
            {
                Log.Error($"{vm.Name}: the drives", e);
                try
                {
                    File.WriteAllText(ready, e is VMacException ? e.Message : Log.Describe(e));
                }
                catch (IOException)
                {
                }
                return 1;
            }
            finally
            {
                foreach (Process d in daemons)
                {
                    try
                    {
                        if (!d.HasExited)
                            d.Kill();
                        d.WaitForExit(10000);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }
                foreach (var (number, wasOffline) in restore)
                {
                    try
                    {
                        SetOffline(number, wasOffline, true);
                    }
                    catch (VMacException e)
                    {
                        Log.Error($"drive {number} stays offline", e);
                    }
                }
                foreach (var handle in locks)
                {
                    // Windows mounts the volume again at its next use, as macOS left it.
                    Native.DeviceIoControl(handle, FSCTL_UNLOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
                    handle.Dispose();
                }
                Log.Info($"{vm.Name}: its drives are Windows' again");
            }
        }

        const uint FSCTL_LOCK_VOLUME = 0x00090018, FSCTL_UNLOCK_VOLUME = 0x0009001C, FSCTL_DISMOUNT_VOLUME = 0x00090020;

        /// <summary>
        /// Takes a drive offline in Windows, which lets go of its volumes, or back online. Answers the
        /// method's result: 0, or 1 where Windows does not support it (removable media). Other results
        /// throw where @throwAll, and are answered otherwise.
        /// </summary>
        static uint SetOffline(uint number, bool offline, bool throwAll)
        {
            using (var disks = new ManagementObjectSearcher(Storage, $"SELECT * FROM MSFT_Disk WHERE Number = {number}"))
                foreach (ManagementObject d in disks.Get())
                {
                    // The methods have an output parameter (ExtendedStatus): the overload with an object
                    // array would write it into an array that isn't there.
                    using (ManagementBaseObject result = d.InvokeMethod(offline ? "Offline" : "Online", null, null))
                    {
                        uint code = result?["ReturnValue"] is object value ? Convert.ToUInt32(value) : 0;
                        if (code == 41001 /* already so */)
                            code = 0;
                        if (code != 0 && (throwAll || code != 1))
                            throw new VMacException($"Windows does not take drive {number} {(offline ? "offline" : "online")} (error {code}).");
                        return code;
                    }
                }
            throw new VMacException($"Windows has no drive {number}.");
        }

        /// <summary>
        /// Locks and dismounts each volume of @disk, so that Windows neither reads nor writes it while
        /// QEMU writes the drive: the handles hold the locks until they are unlocked and closed.
        /// </summary>
        static List<Microsoft.Win32.SafeHandles.SafeFileHandle> LockVolumes(HostDisk disk)
        {
            var handles = new List<Microsoft.Win32.SafeHandles.SafeFileHandle>();
            var paths = new List<string>();
            using (var parts = new ManagementObjectSearcher(Storage, $"SELECT AccessPaths FROM MSFT_Partition WHERE DiskNumber = {disk.Number}"))
                foreach (ManagementObject p in parts.Get())
                    if (p["AccessPaths"] is string[] access)
                        paths.AddRange(access.Where(a => a.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase)).Select(a => a.TrimEnd('\\')));
            try
            {
                foreach (string volume in paths.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var h = Native.CreateFile(volume, 0xC0000000 /* read and write */, 3 /* share read and write */, IntPtr.Zero,
                                              3 /* open existing */, 0, IntPtr.Zero);
                    if (h.IsInvalid)
                        throw new VMacException($"Windows does not let go of a volume of {disk.Name} (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}).");
                    handles.Add(h);
                    // Programs that only look at it, such as Explorer, let go within moments. A volume
                    // with files open stays theirs: dismounted under them, they would lose what they write.
                    bool locked = false;
                    for (int tries = 0; tries < 10 && !locked; tries++)
                    {
                        locked = Native.DeviceIoControl(h, FSCTL_LOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
                        if (!locked)
                            Thread.Sleep(300);
                    }
                    if (!locked)
                        throw new VMacException($"Programs of Windows have files open on {(disk.Letters.Length > 0 ? disk.Letters : "a volume")} of {disk.Name}: " +
                                                "close them, then start the VM again.");
                    if (!Native.DeviceIoControl(h, FSCTL_DISMOUNT_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
                        throw new VMacException($"Windows does not dismount a volume of {disk.Name} (error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}).");
                    Log.Info($"drive {disk.Number}: volume {volume} locked and dismounted");
                }
            }
            catch
            {
                foreach (var h in handles)
                {
                    Native.DeviceIoControl(h, FSCTL_UNLOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
                    h.Dispose();
                }
                throw;
            }
            return handles;
        }
    }
}
