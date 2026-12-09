// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace VMacM.Usb
{
    /// <summary>
    /// iPhones and iPads for a VM, on Windows' side.
    ///
    /// macOS talks to an iPhone's debugger, to Instruments and to Device Hub over a network link
    /// the iPhone offers on USB, in its fifth configuration. usbipd-win's driver for a shared
    /// device (VirtualBox's VBoxUSB) knows the first four configurations of a device and no more
    /// (VBOXUSBRT_MAX_CFGS), so a VM cannot have an iPhone through usbipd-win's USB/IP server as it
    /// has other devices: usbipd-win ends the connection as macOS selects configuration 5.
    ///
    /// So an iPhone that is shared gets two drivers. usbipd-win's, put on it for good (bind
    /// --force), keeps Windows' own drivers and Apple's Mobile Device Service away from it, and does
    /// nothing with it itself. Above it lies libusb0.sys of libusb-win32, as a filter of that one
    /// device: it passes a program's requests straight to the device as they are, any
    /// configuration among them, and vMac-M's bridge of the device talks to the iPhone through it
    /// (Libusb0Transport). The filter has to be the upper one: Windows hands a program's requests
    /// to the top of a device's drivers, and usbipd-win's would turn down what it does not know.
    /// Both drivers are signed, and both go as the iPhone is shared no longer.
    /// </summary>
    public static class AppleUsb
    {
        public const string DriverVersion = "1.4.0.2";
        const string ZipName = "libusb-win32-bin-1.4.0.2.zip";
        const string ZipUrl = "https://github.com/mcuee/libusb-win32/releases/download/release_1.4.0.2/" + ZipName;
        const string ZipSha256 = "00004c92cdb99be36e17fb2377165eb97e63b48ba895bfc04a642ea9c3e26d94";
        const string SysEntry = "libusb-win32-bin-1.4.0.2/bin/amd64/libusb0.sys";
        /// <summary>libusb0.sys of libusb-win32 1.4.0.2 for x64, the only one vMac-M installs or uses.</summary>
        const string SysSha256 = "cda0070fe4f7c5de5d3bb06fa6d7e29e6f6740c0f2fa319fb5c1af235d78d616";
        public const string Filter = "libusb0";
        const string OurImage = @"System32\drivers\vmacm-libusb0.sys";
        const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\" + Filter;

        static string Folder => Path.Combine(Paths.Data, "usb");
        static string DriverFile => Path.Combine(Folder, "libusb0.sys");

        // ------------------------------------------------------------- the driver

        static string Hash(string file)
        {
            using (var sha = SHA256.Create())
            using (FileStream s = File.OpenRead(file))
                return string.Concat(sha.ComputeHash(s).Select(b => b.ToString("x2")));
        }

        /// <summary>The file of the libusb0 service of this PC, or null where there is no such service.</summary>
        static string ServiceImage()
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(ServiceKey))
            {
                if (k == null)
                    return null;
                string path = (k.GetValue("ImagePath") as string ?? "").Trim('"');
                string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (path.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
                    path = Path.Combine(windows, path.Substring(12));
                else if (path.StartsWith(@"\??\", StringComparison.Ordinal))
                    path = path.Substring(4);
                else if (!Path.IsPathRooted(path))
                    path = Path.Combine(windows, path);
                return path;
            }
        }

        /// <summary>Whether this PC has the libusb0 service with the driver vMac-M knows.</summary>
        static bool ServiceGood()
        {
            string image = ServiceImage();
            try
            {
                return image != null && File.Exists(image) && Hash(image) == SysSha256;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>
        /// Gets libusb0.sys where this PC has neither its service nor the file yet: downloads
        /// libusb-win32's release from GitHub (0.9 MB), checks it against its SHA-256, and keeps the
        /// driver's file, checked against its own, in vMac-M's data folder for the installation,
        /// which runs as administrator.
        /// </summary>
        public static void GetDriver(Action<string> status = null)
        {
            if (File.Exists(DriverFile) && Hash(DriverFile) == SysSha256)
                return;
            if (ServiceGood())
            {
                // The driver is on this PC already. Its file is kept here too: the service of the
                // earlier iPhone connection goes as its leftovers are cleared, and vMac-M's own comes from this file.
                TakeDriver(ServiceImage());
                if (File.Exists(DriverFile) && Hash(DriverFile) == SysSha256 || !OldService())
                    return;
            }
            DownloadDriver(status);
        }

        /// <summary>Downloads libusb-win32's release, checks it, and keeps its driver for x64 in vMac-M's data folder.</summary>
        static void DownloadDriver(Action<string> status)
        {
            Directory.CreateDirectory(Folder);
            Directory.CreateDirectory(Paths.Downloads);
            string zip = Path.Combine(Paths.Downloads, ZipName);
            status?.Invoke("Downloading libusb-win32 " + DriverVersion);
            Download.File(ZipUrl, zip, -1, ZipSha256, null, default, null);
            string fresh = DriverFile + ".new";
            try
            {
                using (ZipArchive archive = ZipFile.OpenRead(zip))
                {
                    ZipArchiveEntry entry = archive.GetEntry(SysEntry) ?? throw new VMacException($"{ZipName} has no {SysEntry}.");
                    entry.ExtractToFile(fresh, true);
                }
                if (Hash(fresh) != SysSha256)
                    throw new VMacException($"The libusb0.sys in {ZipName} is not the one of libusb-win32 {DriverVersion}.");
                if (File.Exists(DriverFile))
                    File.Delete(DriverFile);
                File.Move(fresh, DriverFile);
            }
            finally
            {
                if (File.Exists(fresh))
                    File.Delete(fresh);
                File.Delete(zip);
            }
            Log.Info("libusb-win32 " + DriverVersion + ": libusb0.sys is ready for iPhones and iPads");
        }

        /// <summary>Keeps a copy of the driver's file that is on this PC already, where it is the one vMac-M knows and none is kept yet.</summary>
        internal static void TakeDriver(string file)
        {
            try
            {
                if (!File.Exists(file) || File.Exists(DriverFile) && Hash(DriverFile) == SysSha256 || Hash(file) != SysSha256)
                    return;
                Directory.CreateDirectory(Folder);
                File.Copy(file, DriverFile, true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // Downloaded as an iPhone is connected, then.
            }
        }

        /// <summary>
        /// Elevated: makes sure the libusb0 service is there, with the driver vMac-M knows. A service
        /// that is there already is used as it is where its driver is that one (the first version of
        /// vMac-M's iPhone connection left one), and is refused where it is another.
        /// </summary>
        static void EnsureService()
        {
            string image = ServiceImage();
            if (image != null)
            {
                if (ServiceGood())
                    return;
                if (File.Exists(image))
                    throw new VMacException($"This PC has another version of libusb-win32's driver ({image}). vMac-M connects iPhones through version {DriverVersion} alone and leaves the installed one as it is.");
                // A service whose file is gone: remade below.
                Sc(new[] { "delete", Filter }, 0, 1060, 1072);
            }
            if (!File.Exists(DriverFile) || Hash(DriverFile) != SysSha256)
                throw new VMacException("libusb-win32's driver is not there yet: connect the iPhone from vMac-M once more, which downloads it.");
            string target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), OurImage);
            if (!File.Exists(target) || Hash(target) != SysSha256)
                File.Copy(DriverFile, target, true);
            Sc(new[] { "create", Filter, "type=", "kernel", "start=", "demand", "binPath=", OurImage }, 0);
            if (!ServiceGood())
                throw new VMacException("Windows did not take libusb-win32's driver as a service.");
            Log.Info("USB: libusb0 " + DriverVersion + " installed as a driver service");
        }

        /// <summary>Whether the libusb0 service of this PC is the one vMac-M's first iPhone connection made for a session (reims-ipad-*.sys).</summary>
        static bool OldService()
        {
            string name = Path.GetFileName(ServiceImage() ?? "");
            return name.StartsWith("reims-ipad-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".sys", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Whether that service is still there with no device that uses it.</summary>
        internal static bool OldServiceUnused() => OldService() && !FilterInUse();

        static void Sc(string[] args, params int[] allowed)
        {
            RunResult r = Run.Program(Path.Combine(Environment.SystemDirectory, "sc.exe"), args, timeout: TimeSpan.FromSeconds(30));
            if (!allowed.Contains(r.ExitCode))
                throw new VMacException($"sc {args[0]} {Filter} failed with Windows error {r.ExitCode}.");
        }

        // --------------------------------------------------------- device nodes

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_DevNode_Registry_PropertyW(uint node, uint property, out uint type, byte[] buffer, ref int length, uint flags);

        [DllImport("cfgmgr32.dll")]
        static extern int CM_Set_DevNode_Registry_PropertyW(uint node, uint property, byte[] buffer, int length, uint flags);

        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);

        const uint CM_DRP_SERVICE = 0x05, CM_DRP_UPPERFILTERS = 0x12, CM_DRP_LOWERFILTERS = 0x13, CM_LOCATE_DEVNODE_PHANTOM = 1, DN_STARTED = 0x8;

        /// <summary>A string or list-of-strings property of a device node; empty where it has none.</summary>
        static string[] Property(uint node, uint property)
        {
            var buffer = new byte[2048];
            int length = buffer.Length;
            if (CM_Get_DevNode_Registry_PropertyW(node, property, out _, buffer, ref length, 0) != 0 || length < 2)
                return new string[0];
            return Encoding.Unicode.GetString(buffer, 0, length).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>
        /// Whether a device is set up for a VM and ready: usbipd-win's driver is on it, libusb0
        /// filters it, and Windows has started it so.
        /// </summary>
        public static bool Ready(string instanceId)
        {
            if (CM_Locate_DevNodeW(out uint node, instanceId, 0) != 0)
                return false;
            string service = Property(node, CM_DRP_SERVICE).FirstOrDefault() ?? "";
            return service.StartsWith("VBoxUSB", StringComparison.OrdinalIgnoreCase) &&
                   Property(node, CM_DRP_UPPERFILTERS).Contains(Filter, StringComparer.OrdinalIgnoreCase) &&
                   CM_Get_DevNode_Status(out uint status, out uint problem, node, 0) == 0 && (status & DN_STARTED) != 0 && problem == 0 &&
                   !UsbDevices.WaitsForReplug(instanceId);
        }

        /// <summary>
        /// Puts libusb0 among a device's upper filters, or takes it out of them, and out of the lower
        /// ones in any case. Elevated. Whether that changed anything: the device's drivers are as
        /// its filters say only once Windows has started it anew.
        /// </summary>
        static bool SetFilter(string instanceId, bool on)
        {
            bool changed = false;
            if (CM_Locate_DevNodeW(out uint node, instanceId, CM_LOCATE_DEVNODE_PHANTOM) != 0)
            {
                if (on)
                    throw new VMacException("Windows does not know the device any longer.");
                return false;
            }
            foreach (uint property in new[] { CM_DRP_UPPERFILTERS, CM_DRP_LOWERFILTERS })
            {
                bool want = on && property == CM_DRP_UPPERFILTERS;
                var filters = Property(node, property).ToList();
                bool has = filters.Contains(Filter, StringComparer.OrdinalIgnoreCase);
                if (has == want)
                    continue;
                if (want)
                    filters.Add(Filter);
                else
                    filters.RemoveAll(f => string.Equals(f, Filter, StringComparison.OrdinalIgnoreCase));
                byte[] data = filters.Count == 0 ? null : Encoding.Unicode.GetBytes(string.Join("\0", filters) + "\0\0");
                int rc = CM_Set_DevNode_Registry_PropertyW(node, property, data, data?.Length ?? 0, 0);
                if (rc != 0)
                    throw new VMacException($"Windows did not change the device's filters (error {rc}).");
                changed = true;
            }
            return changed;
        }

        /// <summary>Whether any USB device of this PC, plugged in or not, has libusb0 among its filters.</summary>
        static bool FilterInUse()
        {
            using (RegistryKey usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB"))
            {
                if (usb == null)
                    return false;
                foreach (string device in usb.GetSubKeyNames())
                    using (RegistryKey d = usb.OpenSubKey(device))
                    {
                        if (d == null)
                            continue;
                        foreach (string instance in d.GetSubKeyNames())
                            using (RegistryKey i = d.OpenSubKey(instance))
                                foreach (string name in new[] { "LowerFilters", "UpperFilters" })
                                    if (i?.GetValue(name) is string[] filters && filters.Contains(Filter, StringComparer.OrdinalIgnoreCase))
                                        return true;
                    }
            }
            return false;
        }

        // ------------------------------------------------- sharing, elevated

        /// <summary>usbipd-win's record of the device at a bus ID or with an instance ID; null where it has none.</summary>
        static Dictionary<string, object> State(string usbipd, string key)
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

        /// <summary>
        /// vmacmsrvctl usb-helper share-apple BUSID, elevated: usbipd-win's driver on the device for
        /// good, libusb0 as its filter, and a restart of its port, with which Windows starts it so.
        /// Safe to run again for a device that is set up in part.
        /// </summary>
        public static void ShareElevated(string busId)
        {
            string usbipd = UsbDevices.Usbipd ?? throw new VMacException(UsbDevices.NoUsbipd);
            Dictionary<string, object> state = State(usbipd, busId) ?? throw new VMacException($"There is no USB device {busId}.");
            string instance = state.Str("InstanceId");
            // What a session of the earlier iPhone connection left on this iPhone or another goes first.
            OldIphoneTool.Recover();
            EnsureService();
            bool shared = state.Str("PersistedGuid") != null, forced = state.Get("IsForced") is bool f && f;
            if (shared && !forced)
            {
                // Shared the way of other devices: Windows' drivers are on it still.
                Run.Program(usbipd, new[] { "unbind", "--busid", busId }, timeout: TimeSpan.FromMinutes(1));
            }
            if (!forced)
            {
                RunResult r = Run.Program(usbipd, new[] { "bind", "--force", "--busid", busId }, timeout: TimeSpan.FromMinutes(1));
                if (r.ExitCode != 0)
                    throw new VMacException($"usbipd-win did not take {busId} over: {r.All.Trim()}");
            }
            // The filter goes on after usbipd-win's driver: Windows clears a device's filters as it gives it a driver.
            if (SetFilter(instance, true) || !Ready(instance))
            {
                bool cycled = UsbDevices.CyclePort(instance);
                Thread.Sleep(500);
                for (int i = 0; i < 150 && !Ready(instance); i++)
                {
                    Thread.Sleep(100);
                    // Windows gave the device its driver only now, and cleared the filter with it:
                    // the filter goes on again, and the device starts once more with it.
                    if (i % 10 == 9 && SetFilter(instance, true) || i == 60)
                        UsbDevices.CyclePort(instance);
                }
                Log.Info($"USB {busId}: usbipd-win's driver and libusb0 are on the device; its port was {(cycled ? "restarted" : "not restarted")}" +
                         (Ready(instance) ? "" : ", and Windows has not started it so yet"));
            }
            if (!Ready(instance))
                throw new VMacException("Windows did not start the device with its new drivers. Unplug it and plug it in again, then connect it once more.");
        }

        /// <summary>
        /// vmacmsrvctl usb-helper unshare-apple BUSID|INSTANCE, elevated: the filter goes, usbipd-win
        /// lets go of the device, and Windows starts it with its own drivers again. The libusb0
        /// service goes with the last device that used it, where vMac-M installed it.
        /// </summary>
        public static void UnshareElevated(string key)
        {
            string usbipd = UsbDevices.Usbipd ?? throw new VMacException(UsbDevices.NoUsbipd);
            OldIphoneTool.Recover();
            Dictionary<string, object> state = State(usbipd, key);
            string instance = state?.Str("InstanceId") ?? (key.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase) ? key : null);
            if (instance != null)
                SetFilter(instance, false);
            if (state?.Str("PersistedGuid") is string guid)
            {
                RunResult r = Run.Program(usbipd, new[] { "unbind", "--guid", guid }, timeout: TimeSpan.FromMinutes(1));
                if (r.ExitCode != 0)
                    throw new VMacException($"usbipd-win did not let go of {key}: {r.All.Trim()}");
            }
            if (instance != null && state?.Str("BusId") != null)
            {
                // Windows gives the device its own drivers as it starts anew.
                for (int i = 0; i < 20 && !UsbDevices.WaitsForReplug(instance) && Property(Node(instance), CM_DRP_SERVICE).FirstOrDefault()?.StartsWith("VBoxUSB", StringComparison.OrdinalIgnoreCase) == true; i++)
                    Thread.Sleep(100);
                if (UsbDevices.WaitsForReplug(instance))
                    UsbDevices.CyclePort(instance);
            }
            RemoveServiceIfUnused();
            Log.Info($"USB {key}: Windows has the device again");
        }

        static uint Node(string instanceId) => CM_Locate_DevNodeW(out uint node, instanceId, CM_LOCATE_DEVNODE_PHANTOM) == 0 ? node : 0;

        /// <summary>
        /// Takes the libusb0 service and its file out of Windows once no device has the filter, where
        /// vMac-M put them there: its own file, or the one the first version of its iPhone connection
        /// left (reims-ipad-*.sys, the same driver). Another installation's service stays.
        /// </summary>
        internal static void RemoveServiceIfUnused()
        {
            string image = ServiceImage();
            if (image == null || FilterInUse())
                return;
            bool ours = Path.GetFileName(image).Equals(Path.GetFileName(OurImage), StringComparison.OrdinalIgnoreCase) || OldService();
            if (!ours || File.Exists(image) && Hash(image) != SysSha256)
                return;
            // 1062: not started; 1060: no such service; 1072: marked for deletion already
            Sc(new[] { "stop", Filter }, 0, 1062, 1060, 1072);
            Sc(new[] { "delete", Filter }, 0, 1060, 1072);
            try
            {
                File.Delete(image);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // Windows still has the driver loaded: the file goes with the next removal, or stays unused.
                Log.Info($"USB: {image} stays until Windows has unloaded it ({e.Message})");
            }
            Log.Info("USB: the libusb0 driver service is removed");
        }
    }
}
