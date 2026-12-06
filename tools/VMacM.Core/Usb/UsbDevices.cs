// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace VMacM.Usb
{
    /// <summary>A USB device of this PC, as usbipd-win and Windows know it, and where vMac-M has it.</summary>
    public sealed class UsbDevice
    {
        /// <summary>usbipd-win's bus ID ("1-3"), which names the port; null where the device is not plugged in.</summary>
        public string BusId;
        /// <summary>Windows' device instance ID, which stays the same in any port for a device with a serial number.</summary>
        public string InstanceId;
        public string Name;
        /// <summary>"2e8a:0003"</summary>
        public string VidPid;
        /// <summary>Shared in usbipd-win, so that a client of this PC can take it.</summary>
        public bool Shared;
        /// <summary>The address of the client that has it.</summary>
        public string Client;
        /// <summary>The VM of this PC that has it.</summary>
        public string Vm;
        /// <summary>Why no VM can have it, or null.</summary>
        public string Refusal;
        /// <summary>What to know before a VM takes it, or null.</summary>
        public string Warning;

        public bool Present => BusId != null;

        public override string ToString() => $"{Name} ({VidPid})";
    }

    /// <summary>
    /// USB devices of this PC in macOS. usbipd-win (github.com/dorssel/usbipd-win) takes a shared
    /// device from Windows while a client has it, and gives it back as the client lets go; vMac-M is
    /// that client: "vmacmctl usb-bridge", a process for each device, imports it through usbipd-win's
    /// USB/IP server on this PC and passes it on to the VM's QEMU through usbredir (UsbRedirBridge).
    /// </summary>
    public static class UsbDevices
    {
        public const string UsbipdVersion = "5.3.0";
        const string MsiName = "usbipd-win_5.3.0_x64.msi";
        const string MsiUrl = "https://github.com/dorssel/usbipd-win/releases/download/v5.3.0/" + MsiName;
        const string MsiSha256 = "1c984914aec944de19b64eff232421439629699f8138e3ddc29301175bc6d938";

        public const string NoUsbipd = "USB devices reach macOS through usbipd-win, which is not installed. " +
                                       "Install it: vmacmsrvctl usb-setup, or the USB devices menu of a running VM in the Control Center.";

        /// <summary>usbipd.exe, or null where usbipd-win is not installed.</summary>
        public static string Usbipd
        {
            get
            {
                string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "usbipd-win", "usbipd.exe");
                if (File.Exists(f))
                    return f;
                foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                {
                    try
                    {
                        string p = Path.Combine(dir.Trim().Trim('"'), "usbipd.exe");
                        if (dir.Trim().Length > 0 && File.Exists(p))
                            return p;
                    }
                    catch (ArgumentException)
                    {
                    }
                }
                return null;
            }
        }

        // ------------------------------------------------------------- listing

        /// <summary>The USB devices plugged into this PC, with what keeps a VM from having each, and the VM that has it.</summary>
        public static List<UsbDevice> List()
        {
            string usbipd = Usbipd ?? throw new VMacException(NoUsbipd);
            RunResult r = Run.Program(usbipd, new[] { "state" }, timeout: TimeSpan.FromSeconds(30));
            if (r.ExitCode != 0)
                throw new VMacException("usbipd-win does not list the USB devices: " + r.All.Trim());
            var list = new List<UsbDevice>();
            if (!(Json.ParseAny(r.Output) is Dictionary<string, object> state) || !(state.Get("Devices") is object[] devices))
                return list;
            foreach (object o in devices)
            {
                if (!(o is Dictionary<string, object> d))
                    continue;
                string instance = d.Str("InstanceId") ?? "";
                string busId = d.Str("BusId");
                var device = new UsbDevice
                {
                    BusId = busId,
                    InstanceId = instance,
                    Name = busId != null ? NameOf(instance, (d.Str("Description") ?? "USB device").Trim()) : (d.Str("Description") ?? "USB device").Trim(),
                    VidPid = VidPidOf(instance),
                    Shared = d.Str("PersistedGuid") != null,
                    Client = d.Str("ClientIPAddress"),
                };
                list.Add(device);
            }
            Mark(list);
            return list;
        }

        static string VidPidOf(string instance)
        {
            int v = instance.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
            int p = instance.IndexOf("PID_", StringComparison.OrdinalIgnoreCase);
            if (v < 0 || p < 0 || v + 8 > instance.Length || p + 8 > instance.Length)
                return "";
            return (instance.Substring(v + 4, 4) + ":" + instance.Substring(p + 4, 4)).ToLowerInvariant();
        }

        /// <summary>The VM that has each device, and the devices no VM can have: drives that Windows, vMac-M or its VMs need.</summary>
        static void Mark(List<UsbDevice> list)
        {
            foreach (Vm vm in Vm.All(true).Where(v => v.IsRunning))
                foreach (Connection c in Connections(vm))
                {
                    UsbDevice d = list.FirstOrDefault(x => string.Equals(x.InstanceId, c.InstanceId, StringComparison.OrdinalIgnoreCase));
                    if (d != null)
                        d.Vm = vm.Name;
                }
            Dictionary<string, string> drives = DriveRefusals();
            foreach (UsbDevice d in list)
            {
                if (drives.TryGetValue(d.InstanceId, out string why))
                    d.Refusal = why;
                // Windows' Apple Mobile Device Service keeps an iPhone busy for usbipd-win; iPhone.cmd
                // hands it to macOS past that service, and refuses one usbipd-win shares.
                else if (string.Equals(d.VidPid, "05ac:12a8", StringComparison.OrdinalIgnoreCase))
                    d.Refusal = "iPhone.cmd connects it to macOS";
                else if (d.Present && Role(d.InstanceId) is string role)
                    d.Warning = $"It is a {role} of Windows, which can't use it while macOS has it.";
                else if (d.Present && d.Vm == null && Letters(VolumesOf(d.InstanceId)) is string letters)
                    d.Warning = $"Windows has {letters} on it, which it lets go of while macOS has the device.";
            }
        }

        /// <summary>
        /// The volumes Windows has mounted from the drives of the USB device @instanceId: each one's
        /// path (\\?\Volume{...}) and drive letter, where it has one.
        /// </summary>
        static List<(string Volume, string Letter)> VolumesOf(string instanceId)
        {
            var found = new List<(string, string)>();
            try
            {
                var numbers = new List<uint>();
                using (var drives = new ManagementObjectSearcher(@"\\.\root\cimv2", "SELECT Index, PNPDeviceID FROM Win32_DiskDrive"))
                    foreach (ManagementObject d in drives.Get())
                        if (d["PNPDeviceID"] is string pnp && string.Equals(UsbAncestor(pnp), instanceId, StringComparison.OrdinalIgnoreCase))
                            numbers.Add(Convert.ToUInt32(d["Index"]));
                foreach (uint n in numbers)
                    using (var parts = new ManagementObjectSearcher(@"\\.\root\Microsoft\Windows\Storage",
                               $"SELECT AccessPaths, DriveLetter FROM MSFT_Partition WHERE DiskNumber = {n}"))
                        foreach (ManagementObject p in parts.Get())
                        {
                            if (!(p["AccessPaths"] is string[] access))
                                continue;
                            string volume = access.FirstOrDefault(a => a.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase))?.TrimEnd('\\');
                            // A volume mounted nowhere (no letter, no folder) is not Windows' to lose.
                            if (volume == null || access.All(a => a.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase)))
                                continue;
                            char letter = p["DriveLetter"] is char c ? c : '\0';
                            found.Add((volume, letter != '\0' ? letter + ":" : null));
                        }
            }
            catch (ManagementException)
            {
            }
            return found;
        }

        /// <summary>The volumes' drive letters, as "E:" or "E: and F:", or "a drive" for volumes in folders alone; null for none.</summary>
        static string Letters(List<(string Volume, string Letter)> volumes)
        {
            if (volumes.Count == 0)
                return null;
            var letters = volumes.Where(v => v.Letter != null).Select(v => v.Letter).Distinct().ToList();
            return letters.Count == 0 ? "a drive" : string.Join(" and ", letters);
        }

        /// <summary>
        /// Takes the volumes Windows has mounted from the USB device @d from Windows before macOS
        /// gets the device: each is locked, which writes what Windows holds of it, and dismounted, so
        /// no program of Windows loses a write as the device leaves. A volume a program of Windows
        /// keeps a file open on is not taken: the device stays Windows'. The handles close once all
        /// are dismounted: an open one would keep Windows from letting go of the device.
        /// </summary>
        static void TakeVolumes(UsbDevice d, Action<string> status)
        {
            var volumes = VolumesOf(d.InstanceId);
            var handles = new List<SafeFileHandle>();
            if (volumes.Count == 0)
                return;
            string letters = Letters(volumes);
            status?.Invoke($"Taking {letters} from Windows");
            try
            {
                foreach (var (volume, letter) in volumes)
                {
                    SafeFileHandle h = Native.CreateFile(volume, Native.GENERIC_READ | Native.GENERIC_WRITE, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
                        IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
                    if (h.IsInvalid)
                    {
                        int error = Marshal.GetLastWin32Error();
                        h.Dispose();
                        throw new VMacException(error == 5
                            ? $"Windows lets only an administrator take {letter ?? "a drive"} of {d.Name}: connect it from a terminal opened as administrator, or eject {letter ?? "the drive"} in Windows first."
                            : $"Windows does not let go of {letter ?? "a drive"} of {d.Name} (error {error}).");
                    }
                    handles.Add(h);
                    // Programs that just closed their files let go within moments.
                    bool locked = false;
                    for (int tries = 0; tries < 10 && !locked; tries++)
                    {
                        locked = Native.DeviceIoControl(h, FSCTL_LOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
                        if (!locked)
                            Thread.Sleep(300);
                    }
                    if (!locked)
                        throw new VMacException($"Programs of Windows have files open on {letter ?? "a drive"} of {d.Name}: close them, then connect it again.");
                    if (!Native.DeviceIoControl(h, FSCTL_DISMOUNT_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
                        throw new VMacException($"Windows does not dismount {letter ?? "a drive"} of {d.Name} (error {Marshal.GetLastWin32Error()}).");
                    Log.Info($"USB {d.Name}: {letter ?? volume} locked and dismounted for macOS");
                }
            }
            finally
            {
                foreach (SafeFileHandle h in handles)
                {
                    Native.DeviceIoControl(h, FSCTL_UNLOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
                    h.Dispose();
                }
            }
        }

        const uint FSCTL_LOCK_VOLUME = 0x00090018, FSCTL_UNLOCK_VOLUME = 0x0009001C, FSCTL_DISMOUNT_VOLUME = 0x00090020;

        /// <summary>
        /// The USB devices of drives that no VM may have, with the reason: each drive's own refusal
        /// (Windows starts from it, vMac-M or its VMs are on it). Their USB device is the drive's
        /// nearest ancestor of the USB bus.
        /// </summary>
        static Dictionary<string, string> DriveRefusals()
        {
            var refused = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            List<HostDisk> disks;
            try
            {
                disks = HostDevices.Disks();
            }
            catch (VMacException)
            {
                return refused;
            }
            var reasons = disks.Where(d => d.Refusal != null).ToDictionary(d => d.Number, d => d.Refusal);
            if (reasons.Count == 0)
                return refused;
            try
            {
                using (var drives = new ManagementObjectSearcher(@"\\.\root\cimv2", "SELECT Index, PNPDeviceID FROM Win32_DiskDrive"))
                    foreach (ManagementObject d in drives.Get())
                    {
                        uint index = Convert.ToUInt32(d["Index"]);
                        if (!reasons.TryGetValue(index, out string why) || !(d["PNPDeviceID"] is string pnp))
                            continue;
                        string usb = UsbAncestor(pnp);
                        if (usb != null)
                            refused[usb] = "Windows needs its drive: " + why;
                    }
            }
            catch (ManagementException)
            {
            }
            return refused;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);

        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_Parent(out uint parent, uint node, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_IDW(uint node, StringBuilder buffer, int length, uint flags);

        /// <summary>The device instance ID of the nearest USB device above a device node, as usbipd-win lists them.</summary>
        static string UsbAncestor(string instanceId)
        {
            if (CM_Locate_DevNodeW(out uint node, instanceId, 0) != 0)
                return null;
            for (int depth = 0; depth < 16; depth++)
            {
                var id = new StringBuilder(512);
                if (CM_Get_Device_IDW(node, id, id.Capacity, 0) != 0)
                    return null;
                string s = id.ToString();
                // A USB device itself (USB\VID_xxxx&PID_yyyy\...), not one of its interfaces (...&MI_nn)
                if (s.StartsWith(@"USB\VID_", StringComparison.OrdinalIgnoreCase) && s.IndexOf("&MI_", StringComparison.OrdinalIgnoreCase) < 0)
                    return s;
                if (CM_Get_Parent(out uint parent, node, 0) != 0)
                    return null;
                node = parent;
            }
            return null;
        }

        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_Child(out uint child, uint node, uint flags);

        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_Sibling(out uint sibling, uint node, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_DevNode_Registry_PropertyW(uint node, uint property, out uint type, StringBuilder buffer, ref int length, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        struct DevPropKey
        {
            public Guid Format;
            public uint Id;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_DevNode_PropertyW(uint node, ref DevPropKey key, out uint type, byte[] buffer, ref int length, uint flags);

        const uint CM_DRP_CLASS = 0x08, CM_DRP_FRIENDLYNAME = 0x0D;

        static string RegistryProperty(uint node, uint property)
        {
            var b = new StringBuilder(512);
            int length = b.Capacity * 2;
            return CM_Get_DevNode_Registry_PropertyW(node, property, out _, b, ref length, 0) == 0 ? b.ToString() : null;
        }

        /// <summary>The product's name as the device itself reports it (DEVPKEY_Device_BusReportedDeviceDesc).</summary>
        static string BusReported(uint node)
        {
            var key = new DevPropKey { Format = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), Id = 4 };
            var buffer = new byte[1024];
            int length = buffer.Length;
            if (CM_Get_DevNode_PropertyW(node, ref key, out uint type, buffer, ref length, 0) != 0 || type != 0x12 || length < 2)
                return null;
            return Encoding.Unicode.GetString(buffer, 0, length).TrimEnd('\0').Trim();
        }

        /// <summary>The device nodes under a node: its interfaces, and what Windows made of them.</summary>
        static IEnumerable<uint> Descendants(uint node, int depth = 0)
        {
            if (depth > 6 || CM_Get_Child(out uint child, node, 0) != 0)
                yield break;
            for (uint c = child; ;)
            {
                yield return c;
                foreach (uint d in Descendants(c, depth + 1))
                    yield return d;
                if (CM_Get_Sibling(out uint next, c, 0) != 0)
                    break;
                c = next;
            }
        }

        static readonly string[] Generic =
        {
            "USB Mass Storage Device", "USB Composite Device", "USB Input Device", "USB Device", "Unknown USB Device", "USB-Massenspeichergerät",
        };

        /// <summary>
        /// A name people know the device by: where usbipd-win's is a generic one (USB Mass Storage
        /// Device, USB Input Device), the name of its drive, as Explorer shows it, or the product name
        /// the device itself reports.
        /// </summary>
        static string NameOf(string instanceId, string listed)
        {
            if (CM_Locate_DevNodeW(out uint node, instanceId, 0) != 0)
                return listed;
            bool generic = Generic.Any(g => listed.StartsWith(g, StringComparison.OrdinalIgnoreCase)) && listed.IndexOf(',') < 0;
            if (!generic)
                return listed;
            foreach (uint d in Descendants(node))
            {
                string kind = RegistryProperty(d, CM_DRP_CLASS);
                if (string.Equals(kind, "DiskDrive", StringComparison.OrdinalIgnoreCase) || string.Equals(kind, "CDROM", StringComparison.OrdinalIgnoreCase))
                {
                    string drive = RegistryProperty(d, CM_DRP_FRIENDLYNAME);
                    if (!string.IsNullOrWhiteSpace(drive))
                    {
                        drive = drive.Trim();
                        if (drive.EndsWith(" USB Device", StringComparison.OrdinalIgnoreCase))
                            drive = drive.Substring(0, drive.Length - " USB Device".Length);
                        return drive;
                    }
                }
            }
            string own = BusReported(node);
            return string.IsNullOrWhiteSpace(own) ? listed : own;
        }

        /// <summary>"keyboard" or "mouse" where one of the device's interfaces is one to Windows.</summary>
        static string Role(string instanceId)
        {
            if (CM_Locate_DevNodeW(out uint node, instanceId, 0) != 0)
                return null;
            bool mouse = false, keyboard = false;
            foreach (uint d in Descendants(node))
            {
                string kind = RegistryProperty(d, CM_DRP_CLASS);
                keyboard |= string.Equals(kind, "Keyboard", StringComparison.OrdinalIgnoreCase);
                mouse |= string.Equals(kind, "Mouse", StringComparison.OrdinalIgnoreCase);
            }
            // A mouse with buttons for keys has both.
            return mouse && keyboard ? "mouse and keyboard" : mouse ? "mouse" : keyboard ? "keyboard" : null;
        }

        /// <summary>
        /// The device that @key names: its bus ID, its instance ID, VID:PID, or a part of its name.
        /// The VM's own list of devices passes its entries (an instance ID and VID:PID) as keys too.
        /// </summary>
        public static UsbDevice Find(List<UsbDevice> devices, string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new VMacException("Name the USB device: its bus ID, VID:PID or name, as vmacmctl usb-list shows it.");
            key = key.Trim();
            UsbDevice one(IEnumerable<UsbDevice> found, string what)
            {
                var all = found.ToList();
                if (all.Count > 1)
                    throw new VMacException($"{all.Count} USB devices match {what}: name one by its bus ID ({string.Join(", ", all.Select(d => d.BusId))}).");
                return all.FirstOrDefault();
            }
            return one(devices.Where(d => string.Equals(d.BusId, key, StringComparison.OrdinalIgnoreCase)), key)
                ?? one(devices.Where(d => string.Equals(d.InstanceId, key, StringComparison.OrdinalIgnoreCase)), key)
                ?? one(devices.Where(d => string.Equals(d.VidPid, key, StringComparison.OrdinalIgnoreCase)), key)
                ?? one(devices.Where(d => d.Name.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0), key)
                ?? throw new VMacException($"No USB device of this PC matches {key}. vmacmctl usb-list lists them.");
        }

        // -------------------------------------------------- what each VM has

        /// <summary>A device a bridge of a VM has, as the bridge noted it in the VM's folder.</summary>
        public sealed class Connection
        {
            public string InstanceId { get; set; }
            public string BusId { get; set; }
            public string Name { get; set; }
            public string VidPid { get; set; }
            public int Pid { get; set; }
            public string Since { get; set; }
            [System.Web.Script.Serialization.ScriptIgnore]
            public string File { get; set; }
        }

        static string Folder(Vm vm) => Path.Combine(vm.Dir, "usb");

        /// <summary>The event that ends a device's bridge, in this Windows session.</summary>
        static string StopEventName(string key) => @"Local\vMac-M.usb." + key;

        /// <summary>A short name for a device that QEMU's IDs and file names take.</summary>
        static string Key(string instanceId)
        {
            using (var sha = SHA1.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(instanceId.ToUpperInvariant())).Take(5).Select(b => b.ToString("x2")));
        }

        /// <summary>The devices the VM has: those whose bridge still runs.</summary>
        public static List<Connection> Connections(Vm vm)
        {
            var list = new List<Connection>();
            string folder = Folder(vm);
            if (!Directory.Exists(folder))
                return list;
            foreach (string f in Directory.GetFiles(folder, "*.json"))
            {
                Connection c;
                try
                {
                    c = Json.Load<Connection>(f);
                }
                catch (Exception e) when (e is IOException || e is ArgumentException || e is InvalidOperationException)
                {
                    continue;
                }
                c.File = f;
                if (BridgeRuns(c.Pid))
                    list.Add(c);
                else
                    TryDelete(f);
            }
            return list;
        }

        static bool BridgeRuns(int pid)
        {
            if (pid <= 0)
                return false;
            try
            {
                using (Process p = Process.GetProcessById(pid))
                    return !p.HasExited && string.Equals(p.ProcessName, "vmacmctl", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }

        static void TryDelete(string f)
        {
            try
            {
                File.Delete(f);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }

        // ------------------------------------------------- usbipd-win itself

        /// <summary>
        /// Downloads usbipd-win's installer from its release on GitHub, checks it against its SHA-256,
        /// and installs it, which Windows asks administrator rights for. As vMac-M installed it, only
        /// programs of this PC reach it: the rule of Windows' firewall that lets the local network in goes off.
        /// </summary>
        public static void Install(Action<string> status = null)
        {
            if (Usbipd != null)
                return;
            Directory.CreateDirectory(Paths.Downloads);
            string msi = Path.Combine(Paths.Downloads, MsiName);
            status?.Invoke("Downloading usbipd-win " + UsbipdVersion);
            Download.File(MsiUrl, msi, -1, MsiSha256, null, default, null);
            status?.Invoke("Installing usbipd-win (Windows asks for administrator rights)");
            Elevation.Srvctl("usb-helper", "install", msi);
            TryDelete(msi);
            if (Usbipd == null)
                throw new VMacException("usbipd-win did not install. Its log is in Windows' Event Viewer, under Applications.");
            var g = Json.Load<GlobalSettings>(Paths.Settings);
            g.UsbipdByVMacM = true;
            Json.Save(Paths.Settings, g);
            Log.Info("usbipd-win " + UsbipdVersion + " installed");
        }

        /// <summary>The elevated part of the installation (vmacmsrvctl usb-helper install MSI).</summary>
        public static void InstallElevated(string msi)
        {
            if (!File.Exists(msi))
                throw new VMacException($"There is no {msi}.");
            using (var sha = SHA256.Create())
            using (FileStream s = File.OpenRead(msi))
            {
                string hash = string.Concat(sha.ComputeHash(s).Select(b => b.ToString("x2")));
                if (hash != MsiSha256)
                    throw new VMacException($"{msi} is not usbipd-win {UsbipdVersion}'s installer.");
            }
            RunResult r = Run.Program("msiexec.exe", new[] { "/i", msi, "/qn", "/norestart" }, timeout: TimeSpan.FromMinutes(10));
            // 3010: installed; Windows wants a restart for some of it.
            if (r.ExitCode != 0 && r.ExitCode != 3010)
                throw new VMacException($"usbipd-win's installer ended with code {r.ExitCode}.");
            // Only programs of this PC reach the service: Windows' firewall lets nobody else in.
            Run.Program("netsh.exe", new[] { "advfirewall", "firewall", "set", "rule", "name=usbipd", "new", "enable=no" }, timeout: TimeSpan.FromMinutes(1));
        }

        /// <summary>Shares a device in usbipd-win, which Windows asks administrator rights for; a VM can then take it without asking.</summary>
        public static void Share(UsbDevice d, Action<string> status = null)
        {
            if (d.Shared)
                return;
            if (d.BusId == null)
                throw new VMacException($"{d.Name} is not plugged in.");
            status?.Invoke($"Sharing {d.Name} with vMac-M's VMs (Windows asks for administrator rights)");
            Elevation.Srvctl("usb-helper", "share", d.BusId);
            d.Shared = true;
        }

        /// <summary>Takes a device out of usbipd-win's sharing again.</summary>
        public static void Unshare(UsbDevice d)
        {
            if (!d.Shared)
                return;
            Elevation.Srvctl("usb-helper", "unshare", d.BusId ?? d.InstanceId);
            d.Shared = false;
        }

        /// <summary>The elevated part of sharing (vmacmsrvctl usb-helper share|unshare BUSID).</summary>
        public static void ShareElevated(string busId, bool share)
        {
            string usbipd = Usbipd ?? throw new VMacException(NoUsbipd);
            RunResult r = Run.Program(usbipd, share ? new[] { "bind", "--busid", busId } : new[] { "unbind", "--busid", busId },
                timeout: TimeSpan.FromMinutes(1));
            if (r.ExitCode != 0)
                throw new VMacException($"usbipd-win did not {(share ? "share" : "stop sharing")} {busId}: {r.All.Trim()}");
        }

        // ----------------------------------------------------- connecting

        /// <summary>
        /// Gives a running VM a USB device: shares it where it isn't yet, then starts the device's bridge,
        /// which takes it from Windows. Returns once macOS has the device, or says why not.
        /// </summary>
        public static void Connect(Vm vm, UsbDevice d, Action<string> status = null)
        {
            if (!vm.IsRunning)
                throw new VMacException($"{vm.DisplayName} is not running: start it first.");
            if (d.Refusal != null)
                throw new VMacException($"No VM can have {d.Name}: {d.Refusal}.");
            if (d.BusId == null)
                throw new VMacException($"{d.Name} is not plugged in.");
            if (d.Vm != null)
            {
                if (d.Vm == vm.Name)
                    return;
                throw new VMacException($"The VM {d.Vm} has {d.Name}. Disconnect it there first.");
            }
            if (d.Client != null)
                throw new VMacException($"{d.Name} is attached to another USB/IP client ({d.Client}).");
            Share(d, status);
            status?.Invoke($"Connecting {d.Name} to {vm.DisplayName}");
            // The bridge of the same build as this code, beside it; else the installed one.
            string ctl = Path.Combine(Path.GetDirectoryName(typeof(UsbDevices).Assembly.Location), "vmacmctl.exe");
            if (!File.Exists(ctl))
                ctl = Path.Combine(Paths.Bin, "vmacmctl.exe");
            // Drives of the device that Windows uses leave Windows first, their writes on them. Where
            // the device then does not reach macOS, Windows mounts them again as they are next used.
            TakeVolumes(d, status);
            StartBridge(vm, d, ctl);
        }

        /// <summary>Starts the device's bridge, and waits until it says that macOS has the device, or why not.</summary>
        static void StartBridge(Vm vm, UsbDevice d, string ctl)
        {
            // The bridge runs on after this process: it gets its own pipes and no other handle of this
            // process, so whatever reads this process's output to its end is not held until the VM stops.
            using (LoneProcess p = LoneProcess.Start(ctl, new[] { "usb-bridge", vm.Name, d.BusId }, Paths.Bin,
                       new Dictionary<string, string> { ["VMACM_DATA"] = Paths.Data }, pipes: true))
            {
                p.StandardInput.Close();
                // The bridge says "ready" once QEMU has the device, or why it could not; then it goes on alone.
                var line = p.StandardOutput.ReadLineAsync();
                if (!line.Wait(TimeSpan.FromMinutes(2)))
                {
                    TryKill(p);
                    throw new VMacException($"{d.Name} did not reach macOS within 2 minutes.");
                }
                string said = line.Result ?? "";
                if (said.StartsWith("ready", StringComparison.Ordinal))
                {
                    Log.Info($"{vm.Name}: USB {d.Name} ({d.VidPid}, {d.BusId}) connected");
                    return;
                }
                // What it printed as errors, once it ended; an error line says it all.
                string errors = "";
                if (!said.StartsWith("error: ", StringComparison.Ordinal) && p.WaitForExit(10000))
                {
                    var rest = p.StandardError.ReadToEndAsync();
                    if (rest.Wait(2000))
                        errors = rest.Result;
                }
                string why = said.StartsWith("error: ", StringComparison.Ordinal) ? said.Substring(7) : (said + " " + errors).Trim();
                throw new VMacException(why.Length > 0 ? why : $"{d.Name} did not reach macOS. The log says why: {Log.File}");
            }
        }

        static void TryKill(LoneProcess p)
        {
            try
            {
                p.Kill();
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        }

        /// <summary>Takes a USB device from a VM: QEMU unplugs it, its bridge ends, and Windows has it again.</summary>
        public static void Disconnect(Vm vm, string instanceId)
        {
            Connection c = Connections(vm).FirstOrDefault(x => string.Equals(x.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase));
            if (c == null)
                throw new VMacException($"{vm.DisplayName} does not have that USB device.");
            string key = Key(c.InstanceId);
            string id = "vmacusb" + key;
            Eject(vm, c);
            try
            {
                using (var qmp = new QmpClient(vm.Socket("vmac-qmp")))
                {
                    // macOS sees the device go as QEMU unplugs it; the chardev goes with the device.
                    TryQmp(qmp, "device_del", id);
                    TryQmp(qmp, "chardev-remove", id);
                }
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is SocketException)
            {
                Log.Info($"{vm.Name}: USB {c.Name}: {e.Message}");
            }
            // QEMU on Windows does not always close the connection of a chardev it deletes: the bridge
            // hears its end through its event, and gives the device back to Windows as it ends.
            if (EventWaitHandle.TryOpenExisting(StopEventName(key), out EventWaitHandle stop))
                using (stop)
                    stop.Set();
            for (int i = 0; i < 100 && BridgeRuns(c.Pid); i++)
                Thread.Sleep(100);
            if (BridgeRuns(c.Pid))
            {
                try
                {
                    using (Process p = Process.GetProcessById(c.Pid))
                        p.Kill();
                }
                catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is System.ComponentModel.Win32Exception)
                {
                }
            }
            TryDelete(c.File);
            Log.Info($"{vm.Name}: USB {c.Name} disconnected");
        }

        /// <summary>
        /// Has macOS eject the disks of a device before it goes, as a Mac's user would before pulling
        /// it: what macOS still has to write reaches the drive, and macOS does not warn of a disk that
        /// was not ejected. A device's disks are the IOMedia below its IOUSBHostDevice, which has the
        /// device's vendor and product numbers. Where macOS does not answer, the device goes as it is.
        /// </summary>
        static void Eject(Vm vm, Connection c)
        {
            string[] parts = (c.VidPid ?? "").Split(':');
            if (parts.Length != 2 || !int.TryParse(parts[0], System.Globalization.NumberStyles.HexNumber, null, out int vendor) ||
                !int.TryParse(parts[1], System.Globalization.NumberStyles.HexNumber, null, out int product))
                return;
            string script =
                "ioreg -r -c IOUSBHostDevice -l -w0 | awk -v v=" + vendor + " -v p=" + product + " '\n" +
                "  /<class IOUSBHostDevice,/ { vid = \"\"; pid = \"\" }\n" +
                "  /\"idVendor\" = / { vid = $NF }\n" +
                "  /\"idProduct\" = / { pid = $NF }\n" +
                "  /\"BSD Name\" = \"disk[0-9]+\"$/ { if (vid == v && pid == p) { gsub(/\"/, \"\", $NF); print $NF } }\n" +
                "' | sort -u | while read -r d; do diskutil eject \"$d\" >/dev/null 2>&1 && echo \"$d\"; done\n";
            try
            {
                using (var qga = new QgaClient(vm, 10000))
                {
                    QgaClient.ExecResult r = qga.Shell(script, 60000);
                    string ejected = r.Text.Trim();
                    if (ejected.Length > 0)
                        Log.Info($"{vm.Name}: USB {c.Name}: macOS ejected {ejected.Replace("\n", ", ")}");
                }
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is SocketException)
            {
                Log.Info($"{vm.Name}: USB {c.Name}: macOS ejected nothing ({e.Message})");
            }
        }

        static void TryQmp(QmpClient qmp, string command, string id)
        {
            try
            {
                qmp.Execute(command, new Dictionary<string, object> { ["id"] = id });
            }
            catch (VMacException)
            {
                // It is gone already.
            }
        }

        /// <summary>
        /// Connects the devices of the VM's list that are plugged in and free. Runs after each start,
        /// and as devices arrive while the VM runs. Says what it could not connect.
        /// </summary>
        public static List<string> ConnectListed(Vm vm, Action<string> status = null)
        {
            var notes = new List<string>();
            if (vm.Settings.UsbDevices.Count == 0 || !vm.IsRunning)
                return notes;
            if (Usbipd == null)
            {
                notes.Add(NoUsbipd);
                return notes;
            }
            // QEMU's monitor comes a moment after its start.
            for (int i = 0; ; i++)
            {
                try
                {
                    using (new QmpClient(vm.Socket("vmac-qmp")))
                        break;
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is SocketException)
                {
                    if (i >= 60 || !vm.IsRunning)
                    {
                        notes.Add($"QEMU's monitor does not answer: {e.Message}");
                        return notes;
                    }
                    Thread.Sleep(500);
                }
            }
            List<UsbDevice> devices;
            try
            {
                devices = List();
            }
            catch (VMacException e)
            {
                notes.Add(e.Message);
                return notes;
            }
            foreach (UsbDeviceEntry entry in vm.Settings.UsbDevices)
            {
                UsbDevice d = devices.FirstOrDefault(x => string.Equals(x.InstanceId, entry.InstanceId, StringComparison.OrdinalIgnoreCase));
                // A device without a serial number has another instance ID in another port: its VID:PID finds it.
                if (d == null && !string.IsNullOrEmpty(entry.VidPid))
                {
                    var same = devices.Where(x => x.VidPid == entry.VidPid && x.Vm == null && x.Client == null).ToList();
                    if (same.Count == 1)
                        d = same[0];
                }
                if (d == null || d.Vm != null || d.Client != null || !d.Present)
                    continue;
                if (!d.Shared)
                {
                    notes.Add($"{d.Name} is not shared any longer: connect it once from the VM's USB devices, which shares it again.");
                    continue;
                }
                try
                {
                    Connect(vm, d, status);
                }
                catch (VMacException e)
                {
                    notes.Add(e.Message);
                    Log.Warn($"{vm.Name}: USB {d.Name}: {e.Message}");
                }
            }
            return notes;
        }

        // ----------------------------------------------------------- the bridge

        /// <summary>
        /// vmacmctl usb-bridge VM BUSID: takes the device from Windows through usbipd-win, plugs a
        /// usb-redir device into the VM's QEMU, and passes everything between them until the VM, the
        /// device or a disconnect ends it. Says "ready" or "error: ..." on its output once QEMU has it.
        /// </summary>
        public static int Bridge(string vmName, string busId)
        {
            TextWriter said = Console.Out;
            Vm vm;
            UsbDevice d;
            UsbIpClient client;
            try
            {
                vm = Vm.Get(vmName);
                if (!vm.IsRunning)
                    throw new VMacException($"{vm.DisplayName} is not running.");
                d = List().FirstOrDefault(x => x.BusId == busId) ?? throw new VMacException($"There is no USB device {busId}.");
                client = UsbIpClient.Import(busId, attachedElsewhere: d.Client != null);
            }
            catch (VMacException e)
            {
                said.WriteLine("error: " + e.Message);
                said.Flush();
                return 1;
            }
            string key = Key(d.InstanceId);
            string id = "vmacusb" + key;
            string socket = vm.Socket("usb-" + key);
            Directory.CreateDirectory(Folder(vm));
            string note = Path.Combine(Folder(vm), key + ".json");
            Socket qemuSide = null;
            try
            {
                if (File.Exists(socket))
                    File.Delete(socket);
                using (var qmp = new QmpClient(vm.Socket("vmac-qmp")))
                {
                    // What an earlier bridge of the device left
                    TryQmp(qmp, "device_del", id);
                    TryQmp(qmp, "chardev-remove", id);
                    qmp.Execute("chardev-add", new Dictionary<string, object>
                    {
                        ["id"] = id,
                        ["backend"] = new Dictionary<string, object>
                        {
                            ["type"] = "socket",
                            ["data"] = new Dictionary<string, object>
                            {
                                ["addr"] = new Dictionary<string, object> { ["type"] = "unix", ["data"] = new Dictionary<string, object> { ["path"] = socket } },
                                ["server"] = true,
                                ["wait"] = false,
                            },
                        },
                    });
                    qmp.Execute("device_add", new Dictionary<string, object>
                    {
                        ["driver"] = "usb-redir",
                        ["id"] = id,
                        ["chardev"] = id,
                        ["bus"] = "usb-bus.0",
                    });
                }
                qemuSide = UnixEndPoint.Connect(socket, 10000);
                Json.Save(note, new Connection
                {
                    InstanceId = d.InstanceId,
                    BusId = busId,
                    Name = d.Name,
                    VidPid = d.VidPid,
                    Pid = Process.GetCurrentProcess().Id,
                    Since = DateTime.Now.ToString("s"),
                });
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is SocketException || e is UnauthorizedAccessException)
            {
                client.Dispose();
                qemuSide?.Close();
                said.WriteLine("error: " + e.Message);
                said.Flush();
                return 1;
            }
            said.WriteLine("ready");
            said.Flush();
            // The process that started this goes away; nothing more goes to its pipes.
            Console.SetOut(TextWriter.Null);
            Console.SetError(TextWriter.Null);
            string why;
            using (var stop = new EventWaitHandle(false, EventResetMode.ManualReset, StopEventName(key)))
            using (var stream = new NetworkStream(qemuSide, true))
            {
                var bridge = new UsbRedirBridge(stream, client, m => Log.Info($"{vm.Name}: USB {d.Name}: {m}"));
                bool asked = false;
                var watcher = new Thread(() =>
                {
                    if (stop.WaitOne())
                    {
                        asked = true;
                        bridge.Dispose();
                    }
                }) { IsBackground = true, Name = "USB stop" };
                watcher.Start();
                why = bridge.Run();
                if (asked)
                    why = "disconnected";
                why += "; " + bridge.Statistics;
            }
            TryDelete(note);
            if (vm.IsRunning)
            {
                try
                {
                    using (var qmp = new QmpClient(vm.Socket("vmac-qmp")))
                    {
                        TryQmp(qmp, "device_del", id);
                        TryQmp(qmp, "chardev-remove", id);
                    }
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is SocketException)
                {
                }
            }
            TryDelete(socket);
            Log.Info($"{vm.Name}: USB {d.Name} is Windows' again ({why})");
            return 0;
        }
    }
}
