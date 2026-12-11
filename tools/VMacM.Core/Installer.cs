// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace VMacM
{
    public sealed class InstallOptions
    {
        /// <summary>The VM's folder name: up to 30 letters, digits and hyphens.</summary>
        public string Name = "macos";
        public string DisplayName;
        /// <summary>An IPSW file, or "latest"; none: the version vMac-M was tested with, which it downloads.</summary>
        public string Ipsw;
        /// <summary>0: as many as suit this PC.</summary>
        public int Cpus;
        /// <summary>0: as much as suits this PC.</summary>
        public int MemoryGiB;
        public int DiskGiB = 256;
        public string Resolution;
        public bool Shortcuts = true;
    }

    /// <summary>
    /// The installation of macOS in a new VM, as Install.cmd does it: the download from Apple, the
    /// restore, the first start, and the settings that matter in a VM.
    /// </summary>
    public static class Installer
    {
        public const string MacosVersion = "27.2.1";
        public const string IpswName = "UniversalMac_27.2.1_26B131_Restore.ipsw";
        const string IpswUrl = "https://updates.cdn-apple.com/2026FallFCS/c202a724-db7e-4d56-917b-110aa0226507/" + IpswName;
        public const long IpswSize = 25595954706;
        const string IpswSha256 = "233e85a09887579d47d0b195e7db72be7f204261059c6946f719acf6b300814f";
        const long GiB = 1L << 30;

        /// <summary>Where vMac-M downloads macOS to, and reims-ctl keeps what it downloads.</summary>
        public static string IpswFile => Path.Combine(Paths.Installers, IpswName);

        public static int WindowsBuild
        {
            get
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    return int.TryParse(k?.GetValue("CurrentBuildNumber") as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out int b) ? b : 0;
            }
        }

        public static int MemoryGiBOfPc => (int)Math.Round(Native.Memory().TotalPhys / (double)GiB);

        public static void CheckPc()
        {
            string arch = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE");
            if (RuntimeInformation.OSArchitecture != Architecture.X64 || !string.Equals(arch, "AMD64", StringComparison.OrdinalIgnoreCase) ||
                WindowsBuild < 19041)
                throw new VMacException("This needs a PC with an Intel or AMD processor and Windows 11, or Windows 10 version 2004 or later.");
            int memory = MemoryGiBOfPc;
            if (memory < 15)
                throw new VMacException($"macOS needs a PC with 16 GB of memory. This one has {memory} GB.");
        }

        /// <summary>Has QEMU describe a machine with the virtual graphics card, which works only where the real one does.</summary>
        public static void CheckGraphics()
        {
            string file = Path.Combine(Paths.Data, "graphics-test");
            if (File.Exists(file))
                File.Delete(file);
            var env = Reims.Environment();
            env["REIMS_VGPU_WINDOW"] = "0";
            RunResult r = Run.Program(Paths.Qemu, new[] { "-machine", "virt,dumpdtb=" + VmControl.Opt(file), "-nodefaults", "-display", "none",
                "-device", "reims-graphics-pci" }, env, timeout: TimeSpan.FromMinutes(2));
            if (!File.Exists(file))
            {
                Match m = Regex.Match(r.All, @"refused it \((.+?)\);");
                throw new VMacException("This PC's graphics card can't draw macOS. Install its newest driver and try again." +
                                        (m.Success ? " " + m.Groups[1].Value : ""));
            }
            File.Delete(file);
        }

        /// <summary>How many processors macOS gets: as many as this PC has fast cores, and up to 4 of its slower ones.</summary>
        public static int ProcessorCount()
        {
            Native.GetSystemCpuSetInformation(null, 0, out int size, IntPtr.Zero, 0);
            var info = new byte[Math.Max(size, 0)];
            if (size <= 0 || !Native.GetSystemCpuSetInformation(info, size, out size, IntPtr.Zero, 0))
                return Math.Max(2, Math.Min(12, Environment.ProcessorCount - 1));
            var speed = new Dictionary<int, byte>(); // efficiency class of each core
            int threads = 0;
            for (int i = 0; i + 19 <= size;)
            {
                int length = BitConverter.ToInt32(info, i);
                if (length < 19)
                    break;
                int group = BitConverter.ToUInt16(info, i + 12);
                speed[group << 8 | info[i + 15]] = info[i + 18];
                threads++;
                i += length;
            }
            if (speed.Count == 0)
                return Math.Max(2, Math.Min(12, Environment.ProcessorCount - 1));
            byte fastest = speed.Values.Max();
            int fast = speed.Values.Count(v => v == fastest);
            int slow = speed.Count - fast;
            if (slow == 0 && speed.Count == threads)
                fast--; // leaves a core to Windows
            return Math.Max(2, Math.Min(12, fast + Math.Min(4, slow)));
        }

        /// <summary>Half of the PC's memory, less 2 GB, and 16 GB at most.</summary>
        public static int DefaultMemoryGiB() => Math.Max(4, Math.Min(16, MemoryGiBOfPc / 2 - 2));

        /// <summary>The largest of the usual sizes that fits on the main screen, in the desktop's points.</summary>
        public static string WindowSize()
        {
            int width = 1920, height = 1040;
            var area = new Native.Rect();
            if (Native.SystemParametersInfo(Native.SPI_GETWORKAREA, 0, ref area, 0))
            {
                IntPtr dc = Native.GetDC(IntPtr.Zero);
                int dpi = dc != IntPtr.Zero ? Native.GetDeviceCaps(dc, Native.LOGPIXELSX) : 96;
                if (dc != IntPtr.Zero)
                    Native.ReleaseDC(IntPtr.Zero, dc);
                if (dpi <= 0)
                    dpi = 96;
                width = (area.Right - area.Left) * 96 / dpi;
                height = (area.Bottom - area.Top) * 96 / dpi;
            }
            foreach (var (w, h) in new[] { (2560, 1440), (1920, 1080), (1600, 900) })
                if (w < width && h + 40 < height)
                    return $"{w}x{h}";
            return "1280x720";
        }

        /// <summary>
        /// Installs macOS in a new VM, or goes on with an installation that was cut off. One
        /// installation runs at a time.
        /// </summary>
        public static Vm Install(InstallOptions o, Action<string, double> progress = null, CancellationToken cancel = default)
        {
            void Say(string text, double percent = -1)
            {
                Log.Info($"{o.Name}: {text}{(percent >= 0 ? $" {percent:0}%" : "")}");
                progress?.Invoke(text, percent);
            }

            if (!Vm.ValidName(o.Name))
                throw new VMacException("A VM's name has up to 30 letters (A to Z), digits and hyphens.");
            using (Mutex one = QgaClient.Turn("vMac-M.install"))
            {
                bool owned;
                try
                {
                    owned = one.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    owned = true;
                }
                if (!owned)
                    throw new VMacException("Another installation of macOS runs. Start this one once it is done.");
                try
                {
                    return InstallNow(o, Say, cancel);
                }
                finally
                {
                    one.ReleaseMutex();
                }
            }
        }

        static Vm InstallNow(InstallOptions o, Action<string, double> say, CancellationToken cancel)
        {
            say("Checking this PC", -1);
            CheckPc();
            if (!File.Exists(Paths.Qemu) || !File.Exists(Paths.ReimsCtl))
                throw new VMacException("vMac-M's programs are not installed. Run Install.cmd first.");
            Paths.EnsureFolders();
            CheckGraphics();
            Reims.UpdateVmList();
            string dir = Path.Combine(Paths.Vms, o.Name);
            if (Directory.Exists(Path.Combine(Paths.Templates, o.Name)) || Directory.Exists(Path.Combine(Paths.Archives, o.Name)))
                throw new VMacException($"There is a template or an archive named {o.Name} already.");
            if (File.Exists(Path.Combine(dir, "ready.txt")))
                throw new VMacException($"There is a VM named {o.Name} already.");
            if (File.Exists(Path.Combine(dir, "vm.toml")) && Vm.Open(dir).IsRunning)
                throw new VMacException($"{o.Name} is running. Shut it down first.");

            if (!File.Exists(Path.Combine(dir, "vm.toml")))
            {
                string ipsw = o.Ipsw;
                if (string.IsNullOrWhiteSpace(ipsw))
                    ipsw = DownloadMacos(say, cancel);
                else if (!string.Equals(ipsw, "latest", StringComparison.OrdinalIgnoreCase))
                {
                    if (!File.Exists(ipsw))
                        throw new VMacException($"There is no file {ipsw}.");
                    ipsw = Path.GetFullPath(ipsw);
                }
                if (Directory.Exists(dir))
                    Clones.TryDeleteFolder(dir); // what an installation that was cut off left
                int cpus = o.Cpus > 0 ? o.Cpus : ProcessorCount();
                int memory = o.MemoryGiB > 0 ? o.MemoryGiB : DefaultMemoryGiB();
                say("Installing macOS (about 7 minutes)", 0);
                var line = new Regex(@"^\S+: ([^:]{1,80})(?:: (\d+)%)?$");
                RunResult r = Reims.Run(new[]
                {
                    "create", o.Name, "--ipsw", ipsw, "--cpus", cpus.ToString(CultureInfo.InvariantCulture),
                    "--memory", memory.ToString(CultureInfo.InvariantCulture) + "G",
                    "--disk-size", o.DiskGiB.ToString(CultureInfo.InvariantCulture) + "G",
                    "--resolution", string.IsNullOrWhiteSpace(o.Resolution) ? WindowSize() : o.Resolution,
                }, text =>
                {
                    Match m = line.Match(text);
                    if (m.Success)
                        say(m.Groups[1].Value, m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : -1);
                }, cancel: cancel);
                if (r.ExitCode != 0)
                    throw new VMacException("macOS was not installed: " + Reims.Clean(r.All));
                if (!File.Exists(Path.Combine(dir, "vm.toml")))
                    throw new VMacException($"reims-ctl made no VM in {dir}.");
                say($"macOS gets {cpus} processors and {memory} GB of memory", -1);
            }
            Vm vm = Vm.Open(dir);
            // Its name shows in the Control Center while the installation goes on.
            if (!string.IsNullOrWhiteSpace(o.DisplayName) && vm.Settings.DisplayName != o.DisplayName.Trim())
            {
                vm.Settings.DisplayName = o.DisplayName.Trim();
                vm.Save();
            }

            // At its first start macOS makes the volume for your data and restarts. Then
            // reims-restore makes the VM ready for use, or for another first start, which is often needed.
            string eacs = Path.Combine(dir, "isc.pre-eacs");
            if (File.Exists(eacs))
            {
                say("Starting macOS for the first time (about 2 minutes)", -1);
                VmControl.Set(vm, "--audio", "false", "--extra-args=-no-reboot");
                string answer = "";
                for (int attempt = 1; File.Exists(eacs); attempt++)
                {
                    if (attempt > 5)
                        throw new VMacException($"macOS does not get through its first start. Delete {dir} and try again.\n{answer}");
                    Reims.Must("start", vm.Name, "--headless");
                    WaitForQemu(vm, TimeSpan.FromMinutes(90), "macOS prepares its disk", say, cancel);
                    RunResult f = Run.Program(Path.Combine(Paths.Programs, "reims-restore.exe"), new[] { "finish-eacs", dir },
                        Reims.Environment(), timeout: TimeSpan.FromMinutes(30), cancel: cancel);
                    answer = Reims.Clean(f.All);
                }
            }

            say("Changing the settings that matter in a VM (about 1 minute)", -1);
            // The person's own QEMU arguments: none yet. vMac-M adds its devices at each start.
            File.WriteAllText(Path.Combine(dir, "vmac-extra-args.txt"), "");
            VmControl.Set(vm, "--audio", "false", "--extra-args=", "--stop-timeout", "0");
            if (!string.IsNullOrWhiteSpace(o.DisplayName))
                vm.Settings.DisplayName = o.DisplayName.Trim();
            if (vm.Settings.Created == null)
                vm.Settings.Created = DateTime.Now.ToString("s", CultureInfo.InvariantCulture);
            vm.Save();
            VmControl.Start(vm, new StartOptions { Headless = true, Installing = true });
            try
            {
                using (QgaClient qga = WaitForMacos(vm, TimeSpan.FromMinutes(20), cancel))
                {
                    GuestTools.ApplySettings(qga);
                    if (GuestTools.BundledVersion != null)
                    {
                        GuestTools.Install(qga);
                        vm.Settings.ToolsVersion = GuestTools.BundledVersion;
                        vm.Save();
                    }
                }
                say("macOS shuts down", -1);
                VmControl.Stop(vm, false, 600);
            }
            catch
            {
                try
                {
                    VmControl.Stop(vm, true);
                }
                catch (Exception e) when (e is VMacException || e is IOException)
                {
                    Log.Warn($"{vm.Name}: {e.Message}");
                }
                throw;
            }

            File.WriteAllText(Path.Combine(dir, "ready.txt"), "The installation finished.");
            // The download takes 24 GB; new VMs come quicker as clones of this one.
            foreach (string f in Directory.Exists(Paths.Installers) ? Directory.GetFiles(Paths.Installers, "*.ipsw") : new string[0])
            {
                try
                {
                    File.Delete(f);
                }
                catch (IOException e)
                {
                    Log.Warn($"{f}: {e.Message}");
                }
                catch (UnauthorizedAccessException e)
                {
                    Log.Warn($"{f}: {e.Message}");
                }
            }
            if (o.Shortcuts)
            {
                vm = Vm.Open(dir);
                Shortcuts.Create(vm, Environment.SpecialFolder.DesktopDirectory);
                Shortcuts.Create(vm, Environment.SpecialFolder.Programs);
            }
            Reims.UpdateVmList();
            say("macOS is ready", 100);
            return Vm.Open(dir);
        }

        static string DownloadMacos(Action<string, double> say, CancellationToken cancel)
        {
            string file = IpswFile;
            if (File.Exists(file))
                return file;
            long here = File.Exists(file + ".part") ? new FileInfo(file + ".part").Length : 0;
            long free = Native.FreeSpace(Paths.Data);
            if (free >= 0 && free + here < 100 * GiB)
                throw new VMacException($"macOS needs 100 GB of free space in {Paths.Data}. There are {free / GiB} GB.");
            string what = $"Downloading macOS {MacosVersion} from Apple (23.8 GB)";
            say(what, here * 100.0 / IpswSize);
            Download.File(IpswUrl, file, IpswSize, IpswSha256,
                (done, total) => say(what, done * 100.0 / IpswSize), cancel,
                (done, total) => say("Checking the download", total > 0 ? done * 100.0 / total : -1));
            return file;
        }

        /// <summary>Waits until the VM's QEMU has ended; one that takes too long is turned off.</summary>
        static void WaitForQemu(Vm vm, TimeSpan limit, string what, Action<string, double> say, CancellationToken cancel)
        {
            var started = DateTime.UtcNow;
            // reims-ctl returns once QEMU runs; its process ID may come a moment later.
            while (vm.Pid == null && DateTime.UtcNow - started < TimeSpan.FromSeconds(30))
                if (cancel.WaitHandle.WaitOne(500))
                    break;
            var last = DateTime.MinValue;
            while (vm.Pid is int pid)
            {
                if (cancel.IsCancellationRequested || DateTime.UtcNow - started > limit)
                {
                    VmControl.Stop(vm, true);
                    cancel.ThrowIfCancellationRequested();
                    throw new VMacException($"macOS took too long. \"reims-ctl logs {vm.Name}\" shows why.");
                }
                if (DateTime.UtcNow - last > TimeSpan.FromSeconds(5))
                {
                    last = DateTime.UtcNow;
                    say($"{what} ({(DateTime.UtcNow - started):m\\:ss} minutes)", -1);
                }
                VmControl.WaitForExit(pid, 1);
            }
        }

        /// <summary>Waits until macOS's guest agent answers.</summary>
        static QgaClient WaitForMacos(Vm vm, TimeSpan limit, CancellationToken cancel)
        {
            var until = DateTime.UtcNow + limit;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (vm.Pid == null)
                    throw new VMacException($"{vm.DisplayName} stopped before macOS had started. \"reims-ctl logs {vm.Name}\" shows why.");
                try
                {
                    return new QgaClient(vm, 15000);
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
                {
                    if (DateTime.UtcNow > until)
                        throw new VMacException($"macOS does not answer within {limit.TotalMinutes:0} minutes. \"reims-ctl logs {vm.Name}\" shows why.");
                    if (cancel.WaitHandle.WaitOne(2000))
                        cancel.ThrowIfCancellationRequested();
                }
            }
        }
    }
}
