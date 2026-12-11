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
        /// <summary>The name, with what tells the device apart from others of its name: "iPhone (port 1-19)", "iPhone (ID A1B2)".</summary>
        public string Name;
        /// <summary>The name alone, as the device or Windows gives it.</summary>
        public string BareName;
        /// <summary>
        /// The end of the device's ID that its name shows ("A1B2" of "iPhone (ID A1B2)"), where it
        /// shows one: for a device that is not plugged in and shares its name. It names the device in a command.
        /// </summary>
        public string IdEnd;
        /// <summary>
        /// For a device that is not plugged in: the name it reported itself when it last was
        /// ("iPhone"), where Windows lists it under another. It names the device in a command as the
        /// listed name does.
        /// </summary>
        public string OwnName;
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
        /// <summary>
        /// Shared with usbipd-win's driver on it for good, in place of Windows' own ("usbipd bind
        /// --force"): what vMac-M does with a device whose driver on Windows does not let go of it
        /// for the time a VM has it, as the driver of a Samsung phone.
        /// </summary>
        public bool Forced;

        public bool Present => BusId != null;

        /// <summary>
        /// An iPhone, iPad or iPod touch (Apple's product numbers 0x1290 to 0x12af), in its normal mode.
        /// Windows' Apple Mobile Device Service opens each one as it is plugged in and keeps it, and
        /// macOS needs a configuration of it that usbipd-win does not pass on: such a device is shared
        /// with drivers of its own on it from the start (AppleUsb), and is Windows' again once it is
        /// shared no longer.
        /// </summary>
        public bool AppleMobile
        {
            get
            {
                string[] parts = (VidPid ?? "").Split(':');
                return parts.Length == 2 && parts[0] == "05ac" &&
                       int.TryParse(parts[1], System.Globalization.NumberStyles.HexNumber, null, out int product) &&
                       product >= 0x1290 && product <= 0x12af;
            }
        }

        /// <summary>
        /// Kept for macOS while it is shared: an iPhone or iPad, and a device that vMac-M took over
        /// from its driver on Windows. Windows and its programs cannot use such a device, with no VM
        /// running too, until it is given back (UsbDevices.Unshare).
        /// </summary>
        public bool Kept => Shared && (AppleMobile || Forced);

        public override string ToString() => $"{Name} ({VidPid})";
    }

    /// <summary>
    /// usbipd-win could not take a shared device from Windows: Windows started the device anew for
    /// it, and the device came back with a driver of Windows. usbipd-win's own driver on the device
    /// for good ends that (UsbDevices.Connect takes the device over).
    /// </summary>
    public sealed class UsbHeldException : VMacException
    {
        public UsbHeldException(string message) : base(message) { }
    }

    /// <summary>
    /// USB devices of this PC in macOS. usbipd-win (github.com/dorssel/usbipd-win) takes a shared
    /// device from Windows while a client has it, and gives it back as the client lets go; vMac-M is
    /// that client: "vmacmctl usb-bridge", a process for each device, imports it through usbipd-win's
    /// USB/IP server on this PC and passes it on to the VM's QEMU through usbredir (UsbRedirBridge).
    /// An iPhone or iPad takes another way to the same bridge, which AppleUsb describes.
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

        /// <summary>
        /// The USB devices plugged into this PC, and the shared ones that are not plugged in now, with
        /// what keeps a VM from having each, and the VM that has it.
        /// </summary>
        public static List<UsbDevice> List()
        {
            string usbipd = Usbipd ?? throw new VMacException(NoUsbipd);
            RunResult r = Run.Program(usbipd, new[] { "state" }, timeout: TimeSpan.FromSeconds(30));
            if (r.ExitCode != 0)
                throw new VMacException("usbipd-win does not list the USB devices: " + r.All.Trim());
            return FromState(r.Output);
        }

        /// <summary>The list where usbipd-win gives one; empty where it is not installed or does not answer.</summary>
        public static List<UsbDevice> ListOrNone()
        {
            try
            {
                return Usbipd != null ? List() : new List<UsbDevice>();
            }
            catch (VMacException e)
            {
                Log.Info("USB: " + e.Message);
                return new List<UsbDevice>();
            }
        }

        /// <summary>The devices of what "usbipd state" prints, as List gives them.</summary>
        internal static List<UsbDevice> FromState(string json)
        {
            var list = new List<UsbDevice>();
            if (!(Json.ParseAny(json) is Dictionary<string, object> state) || !(state.Get("Devices") is object[] devices))
                return list;
            foreach (object o in devices)
            {
                if (!(o is Dictionary<string, object> d))
                    continue;
                string instance = d.Str("InstanceId") ?? "";
                string busId = d.Str("BusId");
                string listed = (d.Str("Description") ?? "USB device").Trim();
                string name = busId != null ? NameOf(instance, listed) : listed;
                // One that is not plugged in keeps the name usbipd-win noted for it; what it calls itself names it too.
                string own = busId == null ? ReportedName(instance) : null;
                list.Add(new UsbDevice
                {
                    BusId = busId,
                    InstanceId = instance,
                    Name = name,
                    BareName = name,
                    OwnName = own != null && !string.Equals(own, name, StringComparison.OrdinalIgnoreCase) ? own : null,
                    VidPid = VidPidOf(instance),
                    Shared = d.Str("PersistedGuid") != null,
                    Forced = d.Get("IsForced") is bool forced && forced,
                    Client = d.Str("ClientIPAddress"),
                });
            }
            TellApart(list);
            Mark(list);
            return list;
        }

        /// <summary>
        /// Tells devices of one name apart, as two iPhones: those plugged in by their ports
        /// ("iPhone (port 1-19)"); those that are not by the ends of their IDs ("iPhone (ID A1B2)"),
        /// which name them in a command as a bus ID names the others.
        /// </summary>
        internal static void TellApart(List<UsbDevice> list)
        {
            foreach (UsbDevice d in list)
            {
                d.BareName = d.BareName ?? d.Name ?? "USB device";
                d.Name = d.BareName;
                d.IdEnd = null;
            }
            foreach (var same in list.GroupBy(d => d.BareName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                var plugged = same.Where(d => d.Present).ToList();
                if (plugged.Count > 1)
                    foreach (UsbDevice d in plugged)
                        d.Name = $"{d.BareName} (port {d.BusId})";
                var unplugged = same.Where(d => !d.Present).ToList();
                List<string> ends = IdEnds(unplugged.Select(d => d.InstanceId).ToList());
                for (int i = 0; i < unplugged.Count; i++)
                {
                    if (ends[i].Length == 0)
                        continue;
                    unplugged[i].IdEnd = ends[i];
                    unplugged[i].Name = $"{unplugged[i].BareName} (ID {ends[i]})";
                }
            }
        }

        /// <summary>
        /// A device's own part of its instance ID, its letters and digits alone: its serial number,
        /// which is an iPhone's identifier; for a device without one, what Windows made up for its port.
        /// </summary>
        internal static string IdOf(string instanceId)
        {
            string own = (instanceId ?? "").Substring((instanceId ?? "").LastIndexOf('\\') + 1);
            return new string(own.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        }

        /// <summary>
        /// The ends of the IDs of some devices that tell them apart: of each the last 4 characters, or
        /// as many more as it takes; all of an ID that is shorter.
        /// </summary>
        internal static List<string> IdEnds(IList<string> instanceIds)
        {
            List<string> ids = instanceIds.Select(IdOf).ToList();
            int longest = ids.Select(i => i.Length).DefaultIfEmpty(0).Max();
            for (int length = 4; ; length++)
            {
                List<string> ends = ids.Select(i => i.Length > length ? i.Substring(i.Length - length) : i).ToList();
                if (length >= longest || ends.Distinct(StringComparer.Ordinal).Count() == ends.Count)
                    return ends;
            }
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
                else if (d.AppleMobile)
                {
                    if (d.Present && !d.Shared)
                        d.Warning = "Windows and its apps, such as Apple Devices and iTunes, can't use it while it is shared with macOS, " +
                                    "also while no VM runs. \"Give back to Windows\" in the VM's USB devices, or \"vmacmctl usb-unshare\", gives it back to them.";
                }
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

        /// <summary>
        /// The product name a device that is not plugged in reported when it last was: Windows keeps
        /// it with its record of the device. Null where Windows has none.
        /// </summary>
        static string ReportedName(string instanceId)
        {
            const uint CM_LOCATE_DEVNODE_PHANTOM = 1;
            if (CM_Locate_DevNodeW(out uint node, instanceId, CM_LOCATE_DEVNODE_PHANTOM) != 0)
                return null;
            string own = BusReported(node);
            return string.IsNullOrWhiteSpace(own) ? null : own;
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
            // Windows' name for every iPhone, iPad and iPod touch; each reports which of them it is.
            "Apple Mobile Device USB Composite Device",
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
        /// The device of this PC that @key names: its bus ID, its instance ID, VID:PID, its name, a
        /// part of its name, or the end of its ID. An error where none matches, or several: that one
        /// says how to name each of them.
        /// </summary>
        public static UsbDevice Find(List<UsbDevice> devices, string key) =>
            TryFind(devices, key) ?? throw new VMacException($"No USB device of this PC matches {key.Trim()}. vmacmctl usb-list lists them.");

        /// <summary>
        /// The one of @devices that @key names, as Find reads it; null where none does. @which says
        /// what the devices are, for the error where several match.
        /// </summary>
        public static UsbDevice TryFind(IList<UsbDevice> devices, string key, string which = "USB devices")
        {
            if (string.IsNullOrWhiteSpace(key))
                throw new VMacException("Name the USB device: its bus ID, VID:PID or name, as vmacmctl usb-list shows it.");
            key = key.Trim();
            List<UsbDevice> found = Matches(devices, key);
            if (found.Count > 1)
                throw new VMacException($"{found.Count} {which} match {key}: {HowToName(found, devices)}.");
            return found.FirstOrDefault();
        }

        /// <summary>
        /// The devices that @key names in the first way that finds any: by bus ID, by instance ID, by
        /// VID:PID, by the whole name, then by a part of the name or the end of the ID.
        /// </summary>
        static List<UsbDevice> Matches(IList<UsbDevice> devices, string key)
        {
            bool Is(string value) => string.Equals(value, key, StringComparison.OrdinalIgnoreCase);
            var ways = new Func<UsbDevice, bool>[]
            {
                d => Is(d.BusId),
                d => Is(d.InstanceId),
                d => Is(d.VidPid),
                // "iPhone" is the iPhone, not also the "iPhone Dock"; two iPhones both have that name.
                d => Is(d.BareName ?? d.Name) || Is(d.OwnName),
                d => HasInName(d, key) || HasIdEnd(d, key),
            };
            foreach (Func<UsbDevice, bool> way in ways)
            {
                List<UsbDevice> found = devices.Where(way).ToList();
                if (found.Count > 0)
                    return found;
            }
            return new List<UsbDevice>();
        }

        static bool HasInName(UsbDevice d, string key) =>
            (d.Name ?? "").IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0 || (d.OwnName ?? "").IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>
        /// Whether the device's ID ends with @key: 4 of its letters and digits or more, as a name
        /// shows them ("A1B2"), up to the whole serial number, with dashes or without, as Finder and
        /// Xcode show an iPhone's identifier.
        /// </summary>
        static bool HasIdEnd(UsbDevice d, string key)
        {
            string end = new string(key.Where(char.IsLetterOrDigit).ToArray());
            return end.Length >= 4 && IdOf(d.InstanceId).EndsWith(end, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// How to name one of several devices a key matched: each one's bus ID, and for one that is
        /// not plugged in the end of its ID.
        /// </summary>
        static string HowToName(List<UsbDevice> found, IList<UsbDevice> devices)
        {
            bool plugged = found.Any(d => d.Present), unplugged = found.Any(d => !d.Present);
            string how = !unplugged ? "name one by its bus ID" :
                !plugged ? "name one by the end of its ID" :
                "name one by its bus ID, or by the end of its ID where it is not plugged in";
            return $"{how} ({string.Join(", ", found.Select(d => d.BusId ?? IdEndOf(d, devices)))})";
        }

        /// <summary>
        /// The shortest end of a device's ID, from 4 characters on, that names it alone among
        /// @devices; its whole instance ID where no end does.
        /// </summary>
        static string IdEndOf(UsbDevice d, IList<UsbDevice> devices)
        {
            string id = IdOf(d.InstanceId);
            for (int length = 4; length <= id.Length; length++)
            {
                string end = id.Substring(id.Length - length);
                List<UsbDevice> named = Matches(devices, end);
                if (named.Count == 1 && named[0] == d)
                    return end;
            }
            return d.InstanceId;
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

        /// <summary>
        /// The devices the VM has now, to name one of them: each as @listed, the list of this PC's
        /// devices, has it, with the name that tells it apart there; as its bridge noted it where the
        /// list does not have it.
        /// </summary>
        public static List<UsbDevice> Held(Vm vm, IList<UsbDevice> listed)
        {
            var held = new List<UsbDevice>();
            foreach (Connection c in Connections(vm))
            {
                UsbDevice d = listed.FirstOrDefault(x => string.Equals(x.InstanceId, c.InstanceId, StringComparison.OrdinalIgnoreCase));
                held.Add(new UsbDevice
                {
                    // The port its bridge took it at: the list has none for a device that just left it.
                    BusId = d?.BusId ?? c.BusId,
                    InstanceId = c.InstanceId ?? "",
                    Name = d?.Name ?? c.Name ?? "USB device",
                    BareName = d?.BareName ?? c.Name ?? "USB device",
                    OwnName = d?.OwnName,
                    VidPid = d?.VidPid ?? c.VidPid ?? "",
                    Shared = d?.Shared ?? false,
                    Forced = d?.Forced ?? false,
                    Vm = vm.Name,
                });
            }
            return held;
        }

        /// <summary>
        /// The devices the VM takes at its start, to name one of them, in the order of @entries: each
        /// as @listed, the list of this PC's devices, has it, with its port and the name that tells
        /// it apart there; as the entry noted it where this PC knows the device no longer. Those of
        /// one name that no port tells apart, as two iPhones that are away, show the ends of their IDs.
        /// </summary>
        public static List<UsbDevice> AtStart(IList<UsbDeviceEntry> entries, IList<UsbDevice> listed)
        {
            var devices = new List<UsbDevice>();
            foreach (UsbDeviceEntry e in entries)
            {
                UsbDevice d = listed.FirstOrDefault(x => string.Equals(x.InstanceId, e.InstanceId, StringComparison.OrdinalIgnoreCase));
                string noted = e.Name ?? "USB device";
                string own = d == null ? ReportedName(e.InstanceId ?? "") : null;
                devices.Add(new UsbDevice
                {
                    BusId = d?.BusId,
                    InstanceId = e.InstanceId ?? "",
                    Name = d?.Name ?? noted,
                    BareName = d?.BareName ?? noted,
                    OwnName = d != null ? d.OwnName : own != null && !string.Equals(own, noted, StringComparison.OrdinalIgnoreCase) ? own : null,
                    IdEnd = d?.IdEnd,
                    VidPid = d?.VidPid ?? e.VidPid ?? "",
                    Shared = d?.Shared ?? false,
                    Forced = d?.Forced ?? false,
                });
            }
            foreach (var same in devices.GroupBy(d => d.BareName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                var plain = same.Where(d => !d.Present && d.Name == d.BareName).ToList();
                List<string> ends = IdEnds(plain.Select(d => d.InstanceId).ToList());
                for (int i = 0; i < plain.Count; i++)
                {
                    if (ends[i].Length == 0)
                        continue;
                    plain[i].IdEnd = ends[i];
                    plain[i].Name = $"{plain[i].BareName} (ID {ends[i]})";
                }
            }
            return devices;
        }

        /// <summary>
        /// The names of the devices a VM takes at its start, in the order of @entries: those of one
        /// name told apart by the ends of their IDs, which name them in a command.
        /// </summary>
        public static List<string> NamesAtStart(IList<UsbDeviceEntry> entries) =>
            AtStart(entries, new List<UsbDevice>()).Select(d => d.Name).ToList();

        /// <summary>
        /// The entry of a VM's list that makes it take the device @d at its start: the one with its
        /// instance ID. A device without a serial number has another instance ID in another port, and
        /// its entry is then the one of its VID:PID whose own instance ID no device of @listed has,
        /// where there is one such entry. Null where the VM does not take the device at its start.
        /// </summary>
        public static UsbDeviceEntry EntryOf(IList<UsbDeviceEntry> entries, UsbDevice d, IList<UsbDevice> listed)
        {
            UsbDeviceEntry own = entries.FirstOrDefault(e => string.Equals(e.InstanceId, d.InstanceId, StringComparison.OrdinalIgnoreCase));
            if (own != null || string.IsNullOrEmpty(d.VidPid) || HasSerial(d.InstanceId))
                return own;
            List<UsbDeviceEntry> moved = entries.Where(e => string.Equals(e.VidPid, d.VidPid, StringComparison.OrdinalIgnoreCase) && !HasSerial(e.InstanceId) &&
                                                            !listed.Any(x => string.Equals(x.InstanceId, e.InstanceId, StringComparison.OrdinalIgnoreCase))).ToList();
            return moved.Count == 1 ? moved[0] : null;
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
            {
                // Shared, but Windows could not give it usbipd-win's driver while a program had it open.
                if (d.Present && d.AppleMobile && !AppleUsb.Ready(d.InstanceId))
                {
                    AppleUsb.GetDriver(status);
                    status?.Invoke($"Taking {d.Name} over from Windows (Windows asks for administrator rights)");
                    Elevation.Srvctl("usb-helper", "share-apple", d.BusId);
                }
                else if (d.Present && WaitsForReplug(d.InstanceId))
                {
                    status?.Invoke($"Restarting the USB port of {d.Name} (Windows asks for administrator rights)");
                    Elevation.Srvctl("usb-helper", "replug", d.BusId);
                }
                return;
            }
            if (d.BusId == null)
                throw new VMacException($"{d.Name} is not plugged in.");
            if (d.AppleMobile)
                AppleUsb.GetDriver(status);
            status?.Invoke($"Sharing {d.Name} with vMac-M's VMs (Windows asks for administrator rights)");
            if (d.AppleMobile)
                Elevation.Srvctl("usb-helper", "share-apple", d.BusId);
            else
                Elevation.Srvctl("usb-helper", "share", d.BusId);
            d.Shared = true;
        }

        /// <summary>
        /// Takes a device out of usbipd-win's sharing again, which Windows asks administrator rights
        /// for: no VM takes it until it is shared again, and a device that was kept for macOS is
        /// Windows' once more.
        /// </summary>
        public static void Unshare(UsbDevice d, Action<string> status = null)
        {
            if (!d.Shared)
                return;
            if (d.Vm != null)
                throw new VMacException($"The VM {d.Vm} has {d.Name}. Disconnect it there first.");
            status?.Invoke($"Giving {d.Name} back to Windows (Windows asks for administrator rights)");
            Elevation.Srvctl("usb-helper", d.AppleMobile ? "unshare-apple" : "unshare", d.BusId ?? d.InstanceId);
            d.Shared = false;
        }

        /// <summary>Whether a VM takes the device at each of its starts.</summary>
        public static bool Listed(string instanceId) =>
            Vm.All(true).Any(v => v.Settings.UsbDevices.Any(e => string.Equals(e.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase)));

        /// <summary>The elevated part of sharing (vmacmsrvctl usb-helper share BUSID).</summary>
        public static void ShareElevated(string busId)
        {
            string usbipd = Usbipd ?? throw new VMacException(NoUsbipd);
            RunResult r = Run.Program(usbipd, new[] { "bind", "--busid", busId }, timeout: TimeSpan.FromMinutes(1));
            if (r.ExitCode != 0)
                throw new VMacException($"usbipd-win did not share {busId}: {r.All.Trim()}");
        }

        /// <summary>
        /// vmacmsrvctl usb-helper share-kept BUSID, elevated: usbipd-win's driver goes on the device
        /// for good, in place of the driver of Windows that did not let go of it. Windows starts the
        /// device anew with it; where a program has the device open, once its port restarts.
        /// </summary>
        public static void ShareKeptElevated(string busId)
        {
            string usbipd = Usbipd ?? throw new VMacException(NoUsbipd);
            string instance = InstanceOf(usbipd, busId) ?? throw new VMacException($"There is no USB device {busId}.");
            RunResult r = Run.Program(usbipd, new[] { "bind", "--force", "--busid", busId }, timeout: TimeSpan.FromMinutes(1));
            if (r.ExitCode != 0)
                throw new VMacException($"usbipd-win did not take {busId} over: {r.All.Trim()}");
            for (int i = 0; i < 50 && !HasUsbipdDriver(instance) && !WaitsForReplug(instance); i++)
                Thread.Sleep(100);
            bool cycled = false;
            if (!HasUsbipdDriver(instance))
            {
                cycled = CyclePort(instance);
                for (int i = 0; i < 100 && !HasUsbipdDriver(instance); i++)
                    Thread.Sleep(100);
            }
            if (!HasUsbipdDriver(instance))
                throw new VMacException("Windows did not start the device with usbipd-win's driver. Unplug it and plug it in again, then connect it once more.");
            Log.Info($"USB {busId}: usbipd-win's driver is on the device in place of Windows' own" + (cycled ? "; its port was restarted" : ""));
        }

        /// <summary>
        /// vmacmsrvctl usb-helper unshare BUSID|INSTANCE, elevated: usbipd-win shares the device no
        /// longer. A device that had usbipd-win's driver on it for good gets Windows' own back as
        /// Windows starts it anew; where a program has it open, once its port restarts.
        /// </summary>
        public static void UnshareElevated(string key)
        {
            string usbipd = Usbipd ?? throw new VMacException(NoUsbipd);
            Dictionary<string, object> state = Record(usbipd, key);
            if (!(state?.Str("PersistedGuid") is string guid))
                return;
            RunResult r = Run.Program(usbipd, new[] { "unbind", "--guid", guid }, timeout: TimeSpan.FromMinutes(1));
            if (r.ExitCode != 0)
                throw new VMacException($"usbipd-win did not stop sharing {key}: {r.All.Trim()}");
            string instance = state.Str("InstanceId");
            if (!(state.Get("IsForced") is bool forced) || !forced || state.Str("BusId") == null || instance == null)
                return;
            for (int i = 0; i < 30 && HasUsbipdDriver(instance) && !WaitsForReplug(instance); i++)
                Thread.Sleep(100);
            bool cycled = (HasUsbipdDriver(instance) || WaitsForReplug(instance)) && CyclePort(instance);
            for (int i = 0; i < 50 && HasUsbipdDriver(instance); i++)
                Thread.Sleep(100);
            Log.Info($"USB {key}: " + (HasUsbipdDriver(instance)
                ? "usbipd-win's driver is still on the device: Windows gives it its own as it is plugged in the next time"
                : "Windows has the device with its own driver again" + (cycled ? "; its port was restarted" : "")));
        }

        const uint CM_DRP_SERVICE = 0x05;

        /// <summary>Whether Windows runs a device with usbipd-win's driver (VBoxUSB), through which a client takes it.</summary>
        internal static bool HasUsbipdDriver(string instanceId) =>
            CM_Locate_DevNodeW(out uint node, instanceId, 0) == 0 &&
            (RegistryProperty(node, CM_DRP_SERVICE) ?? "").StartsWith("VBoxUSB", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The elevated restart of a device's port (vmacmsrvctl usb-helper replug BUSID), for a device
        /// that waits to be plugged in again before it gets usbipd-win's driver.
        /// </summary>
        public static void ReplugElevated(string busId)
        {
            string usbipd = Usbipd ?? throw new VMacException(NoUsbipd);
            string instance = InstanceOf(usbipd, busId) ?? throw new VMacException($"There is no USB device {busId}.");
            if (!CyclePort(instance))
                throw new VMacException($"Windows did not restart the port of the USB device {busId} (error {Marshal.GetLastWin32Error()}). Unplug the device and plug it in again.");
            for (int i = 0; i < 100 && WaitsForReplug(instance); i++)
                Thread.Sleep(100);
            Log.Info($"USB {busId}: its port was restarted");
        }

        /// <summary>The instance ID of the device at a bus ID, as usbipd-win knows it; null where there is none.</summary>
        internal static string InstanceOf(string usbipd, string busId) =>
            Record(usbipd, busId) is Dictionary<string, object> d && d.Str("BusId") == busId ? d.Str("InstanceId") : null;

        /// <summary>usbipd-win's record of the device at a bus ID or with an instance ID; null where it has none.</summary>
        internal static Dictionary<string, object> Record(string usbipd, string key)
        {
            RunResult r = Run.Program(usbipd, new[] { "state" }, timeout: TimeSpan.FromSeconds(30));
            if (r.ExitCode != 0 || !(Json.ParseAny(r.Output) is Dictionary<string, object> state) || !(state.Get("Devices") is object[] devices))
                return null;
            foreach (object o in devices)
                if (o is Dictionary<string, object> d &&
                    (d.Str("BusId") == key || string.Equals(d.Str("InstanceId"), key, StringComparison.OrdinalIgnoreCase)))
                    return d;
            return null;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_Interface_List_SizeW(out int length, ref Guid interfaceClass, string deviceId, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_Interface_ListW(ref Guid interfaceClass, string deviceId, char[] buffer, int length, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        struct UsbCyclePortParams
        {
            public uint ConnectionIndex;
            public uint StatusReturned;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref UsbCyclePortParams input, int inputSize,
            ref UsbCyclePortParams output, int outputSize, out int returned, IntPtr overlapped);

        /// <summary>
        /// Restarts the port of the hub a USB device is plugged into (IOCTL_USB_HUB_CYCLE_PORT), which
        /// is to Windows as if the device were pulled and plugged in again: it leaves, whoever has it
        /// open or not, and comes back with the driver Windows has for it now. Needs administrator
        /// rights. False where Windows refuses.
        /// </summary>
        internal static bool CyclePort(string instanceId)
        {
            const uint IOCTL_USB_HUB_CYCLE_PORT = 0x220444;
            using (SafeFileHandle h = OpenHub(instanceId, out uint port))
            {
                if (h == null)
                    return false;
                var p = new UsbCyclePortParams { ConnectionIndex = port };
                return DeviceIoControl(h, IOCTL_USB_HUB_CYCLE_PORT, ref p, Marshal.SizeOf(typeof(UsbCyclePortParams)),
                    ref p, Marshal.SizeOf(typeof(UsbCyclePortParams)), out _, IntPtr.Zero);
            }
        }

        /// <summary>Opens the hub a device is plugged into, and says the number of the device's port on it. Null where Windows does not tell.</summary>
        static SafeFileHandle OpenHub(string instanceId, out uint port)
        {
            port = 0;
            var hubInterface = new Guid("f18a0e88-c30c-11d0-8815-00a0c906bed8"); // GUID_DEVINTERFACE_USB_HUB
            if (CM_Locate_DevNodeW(out uint node, instanceId, 0) != 0 || CM_Get_Parent(out uint hub, node, 0) != 0)
                return null;
            // The device's address on its hub is the number of its port (DEVPKEY_Device_Address, an int).
            var key = new DevPropKey { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 30 };
            var address = new byte[4];
            int length = address.Length;
            if (CM_Get_DevNode_PropertyBytes(node, ref key, out uint type, address, ref length, 0) != 0 || type != 0x07 || length != 4)
                return null;
            port = BitConverter.ToUInt32(address, 0);
            var hubId = new StringBuilder(512);
            if (port == 0 || CM_Get_Device_IDW(hub, hubId, hubId.Capacity, 0) != 0)
                return null;
            if (CM_Get_Device_Interface_List_SizeW(out int size, ref hubInterface, hubId.ToString(), 0) != 0 || size <= 1)
                return null;
            var paths = new char[size];
            if (CM_Get_Device_Interface_ListW(ref hubInterface, hubId.ToString(), paths, size, 0) != 0)
                return null;
            string path = new string(paths).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (path == null)
                return null;
            SafeFileHandle h = Native.CreateFile(path, Native.GENERIC_WRITE, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
                IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
            if (!h.IsInvalid)
                return h;
            h.Dispose();
            return null;
        }

        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "DeviceIoControl")]
        static extern bool DeviceIoControlBytes(SafeFileHandle device, uint code, byte[] input, int inputSize, byte[] output, int outputSize,
            out int returned, IntPtr overlapped);

        /// <summary>
        /// The speed a device runs at on its port, in USB/IP's numbers (1 low, 2 full, 3 high,
        /// 5 SuperSpeed, 6 SuperSpeed Plus), as its hub knows it; high speed where the hub does not say.
        /// </summary>
        internal static uint SpeedOf(string instanceId)
        {
            const uint IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX = 0x220448, IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX_V2 = 0x22045C;
            using (SafeFileHandle h = OpenHub(instanceId, out uint port))
            {
                if (h == null)
                    return 3;
                // USB_NODE_CONNECTION_INFORMATION_EX_V2: the port, the structure's size, the protocols asked
                // about (USB 1.1, 2.0 and 3.0), and the hub's flags for the connection. The older request
                // knows no speed above high speed.
                var v2 = new byte[16];
                BitConverter.GetBytes(port).CopyTo(v2, 0);
                BitConverter.GetBytes(v2.Length).CopyTo(v2, 4);
                BitConverter.GetBytes(7).CopyTo(v2, 8);
                if (DeviceIoControlBytes(h, IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX_V2, v2, v2.Length, v2, v2.Length, out _, IntPtr.Zero))
                {
                    uint flags = BitConverter.ToUInt32(v2, 12);
                    if ((flags & 4) != 0) // DeviceIsOperatingAtSuperSpeedPlusOrHigher
                        return 6;
                    if ((flags & 1) != 0) // DeviceIsOperatingAtSuperSpeedOrHigher
                        return 5;
                }
                // USB_NODE_CONNECTION_INFORMATION_EX: the port, the device's descriptor (18 bytes), its configuration, its speed
                var ex = new byte[1024];
                BitConverter.GetBytes(port).CopyTo(ex, 0);
                if (DeviceIoControlBytes(h, IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX, ex, ex.Length, ex, ex.Length, out _, IntPtr.Zero))
                    return ex[23] == 0 ? 1u : ex[23] == 1 ? 2u : ex[23] == 3 ? 5u : 3u;
            }
            return 3;
        }

        /// <summary>
        /// When Windows last started a device (DEVPKEY_Device_LastArrivalDate), which tells one
        /// arrival of a device from its next one; 0 for a device that is not there.
        /// </summary>
        internal static long ArrivalOf(string instanceId)
        {
            if (CM_Locate_DevNodeW(out uint node, instanceId, 0) != 0)
                return 0;
            var key = new DevPropKey { Format = new Guid("83da6326-97a6-4088-9453-a1923f573b29"), Id = 102 };
            var time = new byte[8];
            int length = time.Length;
            // DEVPROP_TYPE_FILETIME (0x10)
            return CM_Get_DevNode_PropertyBytes(node, ref key, out uint type, time, ref length, 0) == 0 && type == 0x10 && length == 8
                ? BitConverter.ToInt64(time, 0) : 0;
        }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, EntryPoint = "CM_Get_DevNode_PropertyW")]
        static extern int CM_Get_DevNode_PropertyBytes(uint node, ref DevPropKey key, out uint type, byte[] buffer, ref int length, uint flags);

        /// <summary>
        /// Whether Windows could not give the device its new driver while it was plugged in
        /// (DEVPKEY_Device_IsRebootRequired): a program kept it open as usbipd-win's driver was to take
        /// it. The device gets the driver as it is plugged in the next time.
        /// </summary>
        public static bool WaitsForReplug(string instanceId)
        {
            if (CM_Locate_DevNodeW(out uint node, instanceId, 0) != 0)
                return false;
            var key = new DevPropKey { Format = new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), Id = 16 };
            var buffer = new byte[4];
            int length = buffer.Length;
            // DEVPROP_TYPE_BOOLEAN (0x11): one byte, 0xff for true
            return CM_Get_DevNode_PropertyBytes(node, ref key, out uint type, buffer, ref length, 0) == 0 && type == 0x11 && length >= 1 && buffer[0] != 0;
        }

        // ----------------------------------------------------- connecting

        /// <summary>
        /// Gives a running VM a USB device: shares it where it isn't yet, then starts the device's bridge,
        /// which takes it from Windows. Returns once macOS has the device, or says why not.
        /// </summary>
        /// <param name="takeOver">
        /// whether a device that its driver on Windows does not let go of gets usbipd-win's driver for
        /// good, which Windows asks administrator rights for. A start of a VM does not ask: it says
        /// what to do instead.
        /// </param>
        public static void Connect(Vm vm, UsbDevice d, Action<string> status = null, bool takeOver = true)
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
            if (d.AppleMobile)
            {
                // Its port was restarted as it got its drivers: it is back within moments.
                for (int i = 0; i < 50 && !AppleUsb.Ready(d.InstanceId); i++)
                    Thread.Sleep(200);
                if (!AppleUsb.Ready(d.InstanceId))
                    throw new VMacException($"Windows has not started {d.Name} with the drivers that take it to macOS. Unplug it and plug it in again, then connect it once more.");
            }
            else if (WaitsForReplug(d.InstanceId))
                throw new VMacException($"A program of Windows had {d.Name} open as vMac-M took it over. Unplug it and plug it in again, then connect it once more.");
            status?.Invoke($"Connecting {d.Name} to {vm.DisplayName}");
            // The bridge of the same build as this code, beside it; else the installed one.
            string ctl = Path.Combine(Path.GetDirectoryName(typeof(UsbDevices).Assembly.Location), "vmacmctl.exe");
            if (!File.Exists(ctl))
                ctl = Path.Combine(Paths.Bin, "vmacmctl.exe");
            // Drives of the device that Windows uses leave Windows first, their writes on them. Where
            // the device then does not reach macOS, Windows mounts them again as they are next used.
            TakeVolumes(d, status);
            if (TryBridge(vm, d, ctl))
                return;
            if (d.Forced || d.AppleMobile)
                throw new VMacException($"Windows has not started {d.Name} with the driver that takes it to macOS yet. " +
                                        "Connect it again in a moment; where that does not help, unplug it and plug it in again.");
            if (!takeOver)
                throw new VMacException($"Windows' driver of {d.Name} does not let go of it: connect it once from the VM's USB devices, " +
                                        "which takes it over for macOS.");
            // usbipd-win's driver on the device for good: Windows has the device no longer, until it is given back.
            status?.Invoke($"Windows' driver does not let go of {d.Name}: taking it over for macOS (Windows asks for administrator rights)");
            Elevation.Srvctl("usb-helper", "share-kept", d.BusId);
            d.Shared = d.Forced = true;
            Log.Info($"USB {d.Name} ({d.VidPid}, {d.BusId}): taken over from its driver on Windows, and kept for macOS until it is given back");
            status?.Invoke($"Connecting {d.Name} to {vm.DisplayName}");
            if (!TryBridge(vm, d, ctl))
                throw new VMacException($"Windows has not started {d.Name} with the driver that takes it to macOS. " +
                                        "Unplug it and plug it in again, then connect it once more.");
        }

        /// <summary>
        /// Starts the device's bridge. Where Windows holds the device, or the device does not answer,
        /// it tries twice more, a moment later each time: Windows starts a device anew as usbipd-win
        /// takes it, and a phone takes a moment to answer again. False where it is held still.
        /// </summary>
        static bool TryBridge(Vm vm, UsbDevice d, string ctl)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    StartBridge(vm, d, ctl);
                    return true;
                }
                catch (UsbHeldException e)
                {
                    Log.Info($"{vm.Name}: USB {d.Name}: {e.Message}{(attempt < 2 ? " Trying again." : "")}");
                    if (attempt >= 2)
                        return false;
                    Thread.Sleep(2000);
                }
            }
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
                if (said.StartsWith("held: ", StringComparison.Ordinal))
                    throw new UsbHeldException(said.Substring(6));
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

        /// <summary>
        /// Takes a USB device from a VM and gives it back to Windows: Disconnect, and for a device
        /// kept for macOS (an iPhone or iPad, a device taken over from its driver on Windows) that no
        /// VM takes at its start also the end of its sharing, without which Windows cannot use it.
        /// False where such a device stays shared, as a VM takes it at its start.
        /// </summary>
        public static bool GiveBack(Vm vm, string instanceId, Action<string> status = null)
        {
            Disconnect(vm, instanceId);
            UsbDevice d = List().FirstOrDefault(x => string.Equals(x.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase));
            if (d == null || !d.Kept)
                return true;
            if (Listed(instanceId))
                return false;
            Unshare(d, status);
            return true;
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
                // A device without a serial number has another instance ID in another port: its VID:PID finds it,
                // among the devices the list names nowhere else. One with a serial number is itself in any
                // port: a second iPhone does not stand in for the listed one that is away.
                if (d == null && !string.IsNullOrEmpty(entry.VidPid) && !HasSerial(entry.InstanceId))
                {
                    var same = devices.Where(x => x.VidPid == entry.VidPid && x.Vm == null && x.Client == null && !HasSerial(x.InstanceId) &&
                                                  !vm.Settings.UsbDevices.Any(o => string.Equals(o.InstanceId, x.InstanceId, StringComparison.OrdinalIgnoreCase))).ToList();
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
                // Its setup needs administrator rights, which a start does not ask for.
                if (d.AppleMobile && !AppleUsb.Ready(d.InstanceId))
                {
                    notes.Add($"Windows has {d.Name} without the drivers that take it to macOS: connect it once from the VM's USB devices, which sets it up again.");
                    continue;
                }
                try
                {
                    Connect(vm, d, status, takeOver: false);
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

        /// <summary>How long a device that left Windows' USB has to come back, before its bridge gives it up.</summary>
        static readonly TimeSpan ReturnWait = TimeSpan.FromSeconds(25);

        /// <summary>Plugs a usb-redir device for the bridge into the VM's QEMU, and connects to its end of it.</summary>
        static Socket PlugIn(Vm vm, string id, string socket)
        {
            if (File.Exists(socket))
                File.Delete(socket);
            using (var qmp = new QmpClient(vm.Socket("vmac-qmp")))
            {
                // What an earlier bridge of the device left
                Unplug(qmp, id);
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
            return UnixEndPoint.Connect(socket, 10000);
        }

        /// <summary>
        /// Takes the bridge's device out of QEMU, and its chardev with it. QEMU lets go of the chardev
        /// a moment after the device: asked again until it is gone.
        /// </summary>
        static void Unplug(QmpClient qmp, string id)
        {
            TryQmp(qmp, "device_del", id);
            for (int i = 0; i < 30; i++)
            {
                try
                {
                    qmp.Execute("chardev-remove", new Dictionary<string, object> { ["id"] = id });
                    return;
                }
                catch (VMacException e)
                {
                    // "Chardev 'ID' is busy" while the device still holds it; anything else: there is none.
                    if (e.Message.IndexOf("busy", StringComparison.OrdinalIgnoreCase) < 0)
                        return;
                    Thread.Sleep(100);
                }
            }
        }

        /// <summary>
        /// Takes a device from Windows for its bridge: an iPhone or iPad through libusb0, which filters
        /// it while it is shared (AppleUsb); any other through usbipd-win's USB/IP server.
        /// </summary>
        static IUsbTransport OpenDevice(UsbDevice d)
        {
            if (!d.AppleMobile)
                return UsbIpClient.Import(d.BusId, attachedElsewhere: d.Client != null);
            if (!AppleUsb.Ready(d.InstanceId))
                throw new VMacException($"{d.Name} is not set up for macOS on this PC. Connect it from the VM's USB devices, which sets it up.");
            // Windows starts a device's drivers a moment after the device.
            for (int i = 0; ; i++)
            {
                try
                {
                    return Libusb0Transport.Open(d.InstanceId, d.BusId);
                }
                catch (VMacException) when (i < 20)
                {
                    Thread.Sleep(150);
                }
            }
        }

        /// <summary>
        /// vmacmctl usb-bridge VM BUSID: takes the device from Windows, plugs a usb-redir device into
        /// the VM's QEMU, and passes everything between them until the VM, the device or a
        /// disconnect ends it. Says "ready" on its output once the device has answered and QEMU has
        /// it; else "held: ..." where Windows keeps the device or the device stays silent, which
        /// another try or a takeover of the device ends, and "error: ..." for anything else.
        ///
        /// A device that leaves Windows' USB and comes back to its port within moments stays the
        /// VM's: the bridge waits for it and plugs it into QEMU again, as the same port of a Mac
        /// would see it leave and come. An iPhone does that when macOS switches it to the mode that
        /// carries its network connection to the Mac, which Xcode's debugger, Instruments and Device
        /// Hub talk through; other devices do it to start their firmware anew.
        /// </summary>
        public static int Bridge(string vmName, string busId)
        {
            TextWriter said = Console.Out;
            Vm vm;
            UsbDevice d;
            IUsbTransport client;
            try
            {
                vm = Vm.Get(vmName);
                if (!vm.IsRunning)
                    throw new VMacException($"{vm.DisplayName} is not running.");
                d = List().FirstOrDefault(x => x.BusId == busId) ?? throw new VMacException($"There is no USB device {busId}.");
                client = OpenDevice(d);
            }
            catch (UsbHeldException e)
            {
                // Its driver on Windows keeps it: Connect takes the device over, and starts this again.
                said.WriteLine("held: " + e.Message);
                said.Flush();
                return 1;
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
                qemuSide = PlugIn(vm, id, socket);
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
            string why;
            int returns = 0;
            bool ready = false;
            using (var stop = new EventWaitHandle(false, EventResetMode.ManualReset, StopEventName(key)))
            {
                for (;;)
                {
                    UsbRedirBridge bridge;
                    using (var stream = new NetworkStream(qemuSide, true))
                    {
                        bridge = new UsbRedirBridge(stream, client, m => Log.Info($"{vm.Name}: USB {d.Name}: {m}"));
                        bridge.Connected = () =>
                        {
                            if (ready)
                                return;
                            ready = true;
                            said.WriteLine("ready");
                            said.Flush();
                            // The process that started this goes away; nothing more goes to its pipes.
                            Console.SetOut(TextWriter.Null);
                            Console.SetError(TextWriter.Null);
                        };
                        var gone = new ManualResetEvent(false);
                        var watcher = new Thread(() =>
                        {
                            if (WaitHandle.WaitAny(new WaitHandle[] { stop, gone }) == 0)
                                bridge.Dispose();
                        }) { IsBackground = true, Name = "USB stop" };
                        watcher.Start();
                        why = bridge.Run();
                        gone.Set();
                        watcher.Join();
                        if (!ready)
                        {
                            // The device never reached the guest: QEMU loses the empty port again, and the caller hears why.
                            TryDelete(note);
                            try
                            {
                                using (var qmp = new QmpClient(vm.Socket("vmac-qmp")))
                                    Unplug(qmp, id);
                            }
                            catch (Exception e) when (e is VMacException || e is IOException || e is SocketException)
                            {
                            }
                            TryDelete(socket);
                            said.WriteLine(bridge.DeviceSilent
                                ? $"held: {d.Name} does not answer: Windows has started it anew, or a driver of Windows has it again."
                                : "error: " + why);
                            said.Flush();
                            return 1;
                        }
                        why += "; " + bridge.Statistics;
                    }
                    if (stop.WaitOne(0))
                    {
                        why = "disconnected; " + bridge.Statistics;
                        break;
                    }
                    if (!bridge.DeviceLeft || !vm.IsRunning)
                        break;
                    // The device left Windows' USB on its own. macOS sees it leave now, and come again if it does.
                    Log.Info($"{vm.Name}: USB {d.Name} left ({why}); waiting for it to come back to its port");
                    try
                    {
                        using (var qmp = new QmpClient(vm.Socket("vmac-qmp")))
                            Unplug(qmp, id);
                    }
                    catch (Exception e) when (e is VMacException || e is IOException || e is SocketException)
                    {
                        why = e.Message;
                        break;
                    }
                    client = OpenAgain(busId, d, stop, () => vm.IsRunning);
                    if (client == null)
                    {
                        // An iPhone that is there without its drivers got Windows' own again as it came back.
                        why = (d.AppleMobile && ArrivalOf(d.InstanceId) != 0 && !AppleUsb.Ready(d.InstanceId)
                            ? "it came back with Windows' own drivers: connect it once more, which sets it up again; "
                            : "it did not come back; ") + why;
                        break;
                    }
                    try
                    {
                        qemuSide = PlugIn(vm, id, socket);
                    }
                    catch (Exception e) when (e is VMacException || e is IOException || e is SocketException || e is UnauthorizedAccessException)
                    {
                        client.Dispose();
                        why = e.Message;
                        break;
                    }
                    returns++;
                    Log.Info($"{vm.Name}: USB {d.Name} is back, and macOS's again");
                }
            }
            TryDelete(note);
            if (vm.IsRunning)
            {
                try
                {
                    using (var qmp = new QmpClient(vm.Socket("vmac-qmp")))
                        Unplug(qmp, id);
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is SocketException)
                {
                }
            }
            TryDelete(socket);
            // An iPhone or iPad keeps its drivers for macOS until it is given back (AppleUsb), as does a device taken over from its driver on Windows.
            Log.Info($"{vm.Name}: USB {d.Name} {(d.AppleMobile || d.Forced ? "left the VM and stays kept for macOS" : "is Windows' again")} " +
                     $"({why}{(returns > 0 ? $"; it left and came back {returns} times" : "")})");
            return 0;
        }

        /// <summary>
        /// Takes a device that left its port again once it is back: the same device (its instance ID,
        /// which carries its serial number, or for a device without one its port and vendor), shared
        /// as before. Null where it stays away for ReturnWait, the VM stops, or @stop is set.
        /// </summary>
        static IUsbTransport OpenAgain(string busId, UsbDevice was, WaitHandle stop, Func<bool> vmRuns)
        {
            DateTime until = DateTime.UtcNow + ReturnWait;
            if (was.AppleMobile)
            {
                // The same iPhone, which its instance ID names, with the drivers Windows keeps for it.
                while (DateTime.UtcNow < until)
                {
                    if (stop.WaitOne(100) || !vmRuns())
                        return null;
                    if (!AppleUsb.Ready(was.InstanceId))
                        continue;
                    try
                    {
                        return Libusb0Transport.Open(was.InstanceId, busId);
                    }
                    catch (VMacException)
                    {
                        // its drivers are still starting
                    }
                }
                return null;
            }
            string vendor = (was.VidPid ?? "").Split(':')[0];
            while (DateTime.UtcNow < until)
            {
                if (stop.WaitOne(300) || !vmRuns())
                    return null;
                UsbDevice now;
                try
                {
                    now = List().FirstOrDefault(x => x.BusId == busId);
                }
                catch (VMacException)
                {
                    continue;
                }
                if (now == null || !now.Shared || now.Client != null)
                    continue;
                bool same = string.Equals(now.InstanceId, was.InstanceId, StringComparison.OrdinalIgnoreCase) ||
                            (now.VidPid ?? "").StartsWith(vendor + ":", StringComparison.OrdinalIgnoreCase) && vendor.Length == 4 && !HasSerial(was.InstanceId);
                if (!same)
                    return null; // another device took the port
                try
                {
                    return UsbIpClient.Import(busId);
                }
                catch (VMacException)
                {
                    // usbipd-win's driver is still starting on it
                }
            }
            return null;
        }

        /// <summary>
        /// Whether a device's instance ID ends in its own serial number: Windows makes up the last
        /// part of the ID of a device without one from its port, and such a part has an ampersand.
        /// </summary>
        static bool HasSerial(string instanceId)
        {
            int last = (instanceId ?? "").LastIndexOf('\\');
            return last >= 0 && instanceId.IndexOf('&', last) < 0;
        }
    }
}
