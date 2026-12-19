// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace VMacM
{
    public sealed class StartOptions
    {
        /// <summary>No window: reims-ctl's --headless.</summary>
        public bool Headless;
        /// <summary>Windows' service starts it, in session 0, with no sound device.</summary>
        public bool AsService;
        /// <summary>For each physical disk: the NBD socket its helper serves.</summary>
        public Dictionary<string, string> DiskSockets = new Dictionary<string, string>();
        /// <summary>The installation starts the VM before it is ready.</summary>
        internal bool Installing;
        /// <summary>
        /// The VM's window begins off the screen (REIMS_VGPU_WINDOW_CLOAKED): the vMac-M app shows the windows of
        /// one of its apps alone, and brings the VM's own window back where a person asks for it.
        /// </summary>
        public bool Hidden;
    }

    /// <summary>Starts, stops and controls VMs.</summary>
    public static class VmControl
    {
        /// <summary>Sound output, a microphone, and more USB sockets than QEMU has by itself (Install.cmd's).</summary>
        static readonly string[] SoundAndUsb =
        {
            "-device", "virtio-sound-pci,audiodev=sound,streams=1",
            "-device", "virtio-sound-pci,audiodev=sound,streams=1,input-streams=1",
            "-global", "qemu-xhci.p2=7", "-global", "qemu-xhci.p3=7",
        };

        /// <summary>What Install.cmd gave a VM as its extra arguments, before vMac-M managed them.</summary>
        static readonly string[] InstallDevices =
        {
            "-audiodev", "dsound,id=sound",
            "-device", "virtio-sound-pci,audiodev=sound,streams=1",
            "-device", "virtio-sound-pci,audiodev=sound,streams=1,input-streams=1",
            "-global", "qemu-xhci.p2=7", "-global", "qemu-xhci.p3=7",
        };

        /// <summary>An option's value as QEMU reads it in a list of options: its commas doubled.</summary>
        public static string Opt(string value) => value.Replace(",", ",,");

        /// <summary>The name macOS mounts a shared folder by: a tag of up to 36 bytes.</summary>
        public static string ShareTag(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name.Trim())
            {
                bool ok = char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_' || c == '.';
                string add = ok ? c.ToString() : "-";
                if (Encoding.UTF8.GetByteCount(sb + add) > 36)
                    break;
                sb.Append(add);
            }
            string tag = sb.ToString().Trim(' ', '.');
            return tag.Length == 0 ? "Windows" : tag;
        }

        /// <summary>
        /// The VM's shared folders that exist, each with the name macOS mounts it by: no two the
        /// same, and none the projects folder's.
        /// </summary>
        public static List<(SharedFolder Folder, string Tag)> ShareTags(Vm vm, bool warn = false)
        {
            var list = new List<(SharedFolder, string)>();
            var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Xcode.ProjectFolders.Tag, Transfer.Tag };
            foreach (SharedFolder f in vm.Settings.SharedFolders)
            {
                if (!Directory.Exists(f.Path))
                {
                    if (warn)
                        Log.Warn($"{vm.Name}: the shared folder {f.Path} is not there; macOS gets it again once it is.");
                    continue;
                }
                string tag = ShareTag(f.Name);
                for (int i = 2; !tags.Add(tag); i++)
                    tag = ShareTag(f.Name + " " + i);
                list.Add((f, tag));
            }
            return list;
        }

        /// <summary>What a VM started with, for the paths of Windows in macOS (Xcode\MacPathMap.cs).</summary>
        static void WriteStartedShares(Vm vm, List<(SharedFolder Folder, string Tag)> shares)
        {
            int? pid = vm.Pid;
            for (int i = 0; i < 100 && pid == null; i++)
            {
                System.Threading.Thread.Sleep(100);
                pid = vm.Pid;
            }
            if (pid == null)
                return;
            var d = new Dictionary<string, object>
            {
                ["qemu"] = pid.Value,
                ["projects"] = true,
                ["transfer"] = true,
                ["shares"] = shares.Select(s => new Dictionary<string, object>
                {
                    ["path"] = Path.GetFullPath(s.Folder.Path), ["tag"] = s.Tag, ["readonly"] = s.Folder.ReadOnly,
                }).ToArray(),
            };
            try
            {
                File.WriteAllText(Path.Combine(vm.Dir, "shares.json"), Json.Write(d));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Warn($"{vm.Name}: shares.json: {e.Message}");
            }
        }

        /// <summary>Arguments the person gave QEMU themselves, kept apart from vMac-M's.</summary>
        static List<string> OwnArguments(Vm vm)
        {
            string file = Path.Combine(vm.Dir, "vmac-extra-args.txt");
            if (File.Exists(file))
                return File.ReadAllLines(file).Where(l => l.Length > 0).ToList();
            // Before vMac-M managed them: Install.cmd's devices, and what was set beyond them.
            var current = vm.Config.GetStrings("", "extra_args") ?? new List<string>();
            var own = new List<string>();
            for (int i = 0; i < current.Count; i++)
            {
                bool install = false;
                for (int j = 0; j + 1 < InstallDevices.Length && !install; j += 2)
                    install = i + 1 < current.Count && current[i] == InstallDevices[j] && current[i + 1] == InstallDevices[j + 1];
                bool agent = i + 1 < current.Count && (current[i] == "-chardev" || current[i] == "-device") &&
                             (current[i + 1].Contains("guest_agent") || current[i + 1].StartsWith("socket,id=agent", StringComparison.Ordinal) ||
                              current[i + 1].StartsWith("virtio-serial-pci,id=serial", StringComparison.Ordinal));
                if (install || agent)
                {
                    i++;
                    continue;
                }
                own.Add(current[i]);
            }
            File.WriteAllLines(file, own);
            return own;
        }

        /// <summary>The QEMU arguments vMac-M adds for a start.</summary>
        public static List<string> ExtraArguments(Vm vm, StartOptions o)
        {
            var a = new List<string>();
            a.AddRange(new[] { "-audiodev", o.AsService ? "none,id=sound" : "dsound,id=sound" });
            a.AddRange(SoundAndUsb);
            // vMac-M's own monitor, macOS's guest agent and vMac-M's agent
            a.AddRange(new[]
            {
                "-chardev", $"socket,id=vmacqmp,path={Opt(vm.Socket("vmac-qmp"))},server=on,wait=off",
                "-object", "monitor-qmp,id=vmacmonitor,chardev=vmacqmp",
                // a second monitor for Coherence's keyboard and mouse, which holds it while it runs
                "-chardev", $"socket,id=vmacinput,path={Opt(vm.Socket("input"))},server=on,wait=off",
                "-object", "monitor-qmp,id=vmacinputmonitor,chardev=vmacinput",
                "-device", "virtio-serial-pci,id=vmacserial",
                "-chardev", $"socket,id=vmacqga,path={Opt(vm.Socket("qga"))},server=on,wait=off",
                "-device", "virtserialport,bus=vmacserial.0,chardev=vmacqga,name=org.qemu.guest_agent.0",
                "-chardev", $"socket,id=vmacagent,path={Opt(vm.Socket("agent"))},server=on,wait=off",
                "-device", "virtserialport,bus=vmacserial.0,chardev=vmacagent,name=com.vmac-m.agent",
            });
            int n = 0;
            foreach (var (f, tag) in ShareTags(vm, true))
            {
                a.AddRange(new[] { "-device", $"virtio-fs-local-pci,id=vmacshare{n++},tag={Opt(tag)},path={Opt(Path.GetFullPath(f.Path))}" +
                                              (f.ReadOnly ? ",readonly=on" : "") });
            }
            // The transfer folder: drag and drop between Windows and macOS's windows, and files of Windows open in Mac apps (Transfer.cs).
            Transfer.Prepare(vm);
            a.AddRange(new[] { "-device", $"virtio-fs-local-pci,id=vmactransfer,tag={Transfer.Tag},path={Opt(Transfer.Root(vm))}" });
            // The project folders Visual Studio and vmacmctl build, with the developer tools: vMac-M links each into this one (Xcode\ProjectFolders.cs).
            if (DeveloperTools.On)
            {
                Directory.CreateDirectory(Xcode.ProjectFolders.Root);
                a.AddRange(new[] { "-device", $"virtio-fs-local-pci,id=vmacprojects,tag={Xcode.ProjectFolders.Tag}," +
                                              $"path={Opt(Xcode.ProjectFolders.Root)},projects=on" });
            }
            n = 0;
            foreach (string reader in vm.Settings.SmartCardReaders)
            {
                a.AddRange(new[] { "-device", $"usb-ccid,id=vmacccid{n},bus=usb-bus.0" });
                string card = $"ccid-card-pcsc,id=vmaccard{n},bus=vmacccid{n}.0";
                if (reader != "*" && reader.Length > 0)
                    card += ",reader=" + Opt(reader);
                if (vm.Settings.SmartCardExclusive)
                    card += ",exclusive=on";
                a.AddRange(new[] { "-device", card });
                n++;
            }
            n = 0;
            foreach (var disk in o.DiskSockets)
            {
                a.AddRange(new[]
                {
                    "-blockdev", $"driver=nbd,node-name=vmacdisk{n},server.type=unix,server.path={Opt(disk.Value)},export=disk,read-only=off",
                    "-device", $"virtio-blk-pci,id=vmacdiskdev{n},drive=vmacdisk{n}",
                });
                n++;
            }
            // The VM's screen for a viewer: QEMU's VNC server on a socket in the VM's folder, which the accounts that may open
            // the folder may open. The vMac-M app shows a VM with no window through it (Vnc.cs). QEMU sends nothing and reads
            // no screen while no viewer is connected. Its VNC server needs a keymap file, though the keys go another way.
            if (EnsureKeymap())
            {
                a.AddRange(new[] { "-L", KeymapFolder });
                a.AddRange(new[] { "-vnc", "unix:" + Opt(vm.Socket("vnc")) });
            }
            if (vm.Settings.RollbackMode)
                a.Add("-snapshot");
            a.AddRange(OwnArguments(vm));
            return a;
        }

        /// <summary>The folder QEMU reads its keymap from: share\keymaps\en-us, for its VNC server.</summary>
        public static string KeymapFolder => Path.Combine(Paths.Programs, "share");

        /// <summary>
        /// Puts the keymap file of vMac-M's package (en-us.keymap, among the programs) where QEMU looks for it.
        /// False where the package has none: programs of a vMac-M before this one, whose VMs get no VNC socket.
        /// </summary>
        static bool EnsureKeymap()
        {
            string packed = Path.Combine(Paths.Programs, "en-us.keymap");
            string placed = Path.Combine(KeymapFolder, "keymaps", "en-us");
            try
            {
                if (!File.Exists(packed))
                    return File.Exists(placed);
                if (!File.Exists(placed) || new FileInfo(placed).Length != new FileInfo(packed).Length)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(placed));
                    File.Copy(packed, placed, true);
                }
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Warn($"QEMU's keymap file: {e.Message}");
                return File.Exists(placed);
            }
        }

        /// <summary>Where QEMU keeps what a VM in rollback mode writes, until it stops.</summary>
        public static string RollbackFolder(Vm vm) => Path.Combine(vm.Dir, "rollback");

        /// <summary>Removes what a VM in rollback mode wrote, which QEMU leaves where it was cut off.</summary>
        public static void CleanRollback(Vm vm)
        {
            string dir = RollbackFolder(vm);
            if (!Directory.Exists(dir) || vm.IsRunning)
                return;
            foreach (string f in Directory.GetFiles(dir, "vl.*"))
            {
                try
                {
                    File.Delete(f);
                }
                catch (IOException e)
                {
                    Log.Warn($"{f}: {e.Message}");
                }
            }
        }

        /// <summary>Starts a VM with vMac-M's devices; reims-ctl does the start itself.</summary>
        public static void Start(Vm vm, StartOptions o, Action<string> status = null)
        {
            if (vm.IsTemplate)
                throw new VMacException($"{vm.DisplayName} is a template: make a VM from it first (vmacmctl clone).");
            if (!vm.IsReady && !o.Installing)
                throw new VMacException($"{vm.DisplayName} is not installed yet. \"vmacmctl create {vm.Name}\" goes on with its installation.");
            if (vm.IsRunning)
                return;
            Reims.UpdateVmList();
            CleanRollback(vm);
            Directory.CreateDirectory(RollbackFolder(vm));
            foreach (string kind in new[] { "vmac-qmp", "input", "qga", "agent", "vnc" })
            {
                string sock = vm.Socket(kind);
                if (File.Exists(sock))
                    File.Delete(sock);
            }
            var args = new List<string> { "set", vm.Name, "--extra-args", Reims.ShellQuote(ExtraArguments(vm, o)) };
            string temp = vm.Settings.RollbackMode ? RollbackFolder(vm) : "";
            args.AddRange(new[] { "--env", "TEMP=" + temp, "--env", "TMP=" + temp });
            args.AddRange(new[] { "--env", "REIMS_VGPU_TITLE=" + vm.DisplayName });
            args.AddRange(new[] { "--env", "REIMS_VGPU_ICON=" + (vm.IconFile ?? DefaultIcon() ?? "") });
            // With no value, the display runs as fast as the PC's screen.
            int refresh = vm.Settings.DisplayRefresh;
            args.AddRange(new[] { "--env", "REIMS_VGPU_WINDOW_REFRESH=" + (refresh > 0 ? refresh.ToString(CultureInfo.InvariantCulture) : "") });
            args.AddRange(new[] { "--env", "REIMS_VGPU_WINDOW_CLOAKED=" + (o.Hidden && !o.Headless && !o.AsService ? "1" : "") });
            // A display nobody looks at rests at a refresh a second, unless the VM's settings keep it at its rate.
            // For measurements, VMACM_DISPLAY_REST_HZ names another rate for a resting display than one refresh a second (0.1 to 30).
            // macOS's shaders, as translated and as the graphics driver compiled them, for every VM and whoever starts it: the app, or
            // the service in an account of its own.
            args.AddRange(new[] { "--env", "REIMS_VGPU_CACHE_DIR=" + Path.Combine(Paths.Cache, "graphics") });
            // The window of a VM that starts in Coherence stays a framed one: the app hides it, and gives it the screen's size.
            args.AddRange(new[] { "--env", "REIMS_VGPU_WINDOW_BORDERLESS=" + (vm.Settings.FullScreen && !o.Hidden ? "1" : "") });
            foreach (string variable in Picture.Variables(vm.Settings, vm.Dir))
                args.AddRange(new[] { "--env", variable });
            args.AddRange(new[] { "--env", "REIMS_VGPU_REST_REFRESH=" + (vm.Settings.DisplayRest ? Environment.GetEnvironmentVariable("VMACM_DISPLAY_REST_HZ") ?? "" : "0") });
            // Turned off while the VM ran, when QEMU had the file open: it goes now.
            if (!vm.Settings.KeepCode)
                vm.DeleteCode();
            foreach (string variable in CodeVariables(vm))
                args.AddRange(new[] { "--env", variable });
            args.AddRange(new[] { "--env", LargePagesVariable(vm) });
            Reims.Must(args.ToArray());
            status?.Invoke($"Starting {vm.DisplayName}");
            var start = new List<string> { "start", vm.Name };
            if (o.Headless || o.AsService)
                start.Add("--headless");
            RunResult r = Reims.Run(start);
            if (r.ExitCode != 0)
                throw new VMacException($"{vm.DisplayName} did not start: {Reims.Clean(r.All)}");
            WriteStartedShares(vm, ShareTags(vm));
            Log.Info($"{vm.Name}: started{(o.Headless ? " with no window" : "")}{(vm.Settings.RollbackMode ? " in rollback mode" : "")}");
        }

        /// <summary>
        /// The translated code that QEMU keeps from one run of the VM to the next, and takes instead of translating
        /// again: the file in the VM's folder. The VM of a job is gone with the job: its file lies beside the shared
        /// disk that its template's clones read through, and serves them all. The first of them that runs adds to
        /// it, and the others read it meanwhile. A drive with little room left gets no new file.
        /// </summary>
        static IEnumerable<string> CodeVariables(Vm vm) => CodeVariables(vm, SharedDisk(vm));

        /// <summary>The same, for a VM whose disk reads through the shared disk @sharedDisk, or through none.</summary>
        static IEnumerable<string> CodeVariables(Vm vm, string sharedDisk)
        {
            string file = "";
            if (vm.Settings.KeepCode)
            {
                JobMark job = vm.Settings.Job;
                if (job == null || job.Kind == "build")
                    file = vm.CodeFile;
                else if (sharedDisk != null)
                    file = Vm.SharedCodeFile(sharedDisk);
                if (file.Length > 0 && !File.Exists(file) &&
                    Native.FreeSpace(Path.GetDirectoryName(Path.GetDirectoryName(file))) <= 4L * Vm.CodeFileMiB * 1024 * 1024)
                    file = "";
            }
            if (file.Length > 0)
                Directory.CreateDirectory(Path.GetDirectoryName(file));
            yield return "QEMU_TB_CACHE=" + file;
            yield return "QEMU_TB_CACHE_MODE=" + (file.Length > 0 ? "rw" : "");
            yield return "QEMU_TB_CACHE_SIZE=" + (file.Length > 0 ? Vm.CodeFileMiB.ToString(CultureInfo.InvariantCulture) : "");
        }

        /// <summary>
        /// QEMU takes large pages for the VM's memory, its translated code and its jump tables by itself, where Windows
        /// gives them to the account that starts it: "off" keeps it from them (VmSettings.LargePages).
        /// </summary>
        static string LargePagesVariable(Vm vm) => "QEMU_LARGE_PAGES=" + (vm.Settings.LargePages ? "" : "off");

        /// <summary>The shared disk in data\bases that the disk of a job's VM reads through, or null.</summary>
        static string SharedDisk(Vm vm)
        {
            JobMark job = vm.Settings.Job;
            if (job == null || job.Kind == "build" || !vm.Settings.KeepCode || !vm.DiskIsQcow2 || !File.Exists(Paths.QemuImg))
                return null;
            try
            {
                string under = Images.BackingFile(vm.DiskFile);
                return under != null && Images.IsBase(under) ? under : null;
            }
            catch (VMacException e)
            {
                Log.Warn($"{vm.Name}: {e.Message}");
                return null;
            }
        }

        static string DefaultIcon()
        {
            string ico = Path.Combine(Paths.Bin, "macos.ico");
            return File.Exists(ico) ? ico : null;
        }

        /// <summary>
        /// Shuts macOS down as its own menu does, and waits until QEMU has ended: through its
        /// guest agent, else through the VM's power button. @force cuts the power at once.
        /// </summary>
        public static void Stop(Vm vm, bool force = false, int timeoutSeconds = 300, Action<string> status = null)
        {
            int? pid = vm.Pid;
            if (pid == null)
                return;
            if (force)
            {
                Reims.Run("stop", vm.Name, "--force");
                WaitForExit(pid.Value, 30);
                AfterStop(vm);
                return;
            }
            status?.Invoke($"Shutting {vm.DisplayName} down");
            bool byAgent = AgentShutdown(vm, 10000, out string why);
            bool asked = byAgent;
            if (!byAgent)
                Log.Info($"{vm.Name}: the guest agent did not take the shutdown ({why}); the power button does");
            if (!asked)
            {
                try
                {
                    using (var qmp = new QmpClient(vm.Socket("vmac-qmp")))
                        qmp.Execute("system_powerdown");
                    asked = true;
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
                {
                    Log.Info($"{vm.Name}: no QMP of vMac-M's ({e.Message}): reims-ctl stops it");
                }
            }
            if (!asked)
            {
                RunResult r = Reims.Run(new[] { "stop", vm.Name, "--timeout", timeoutSeconds.ToString() }, timeout: TimeSpan.FromSeconds(timeoutSeconds + 60));
                Log.Info($"{vm.Name}: {Reims.Clean(r.All)}");
            }
            // A macOS that is still starting misses the power button, and its agent answers only once
            // it has started: the agent is asked again while the VM runs, so a stop asked during the
            // start goes through as soon as macOS can take it.
            DateTime until = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (!WaitForExit(pid.Value, (int)Math.Max(1, Math.Min(15, (until - DateTime.UtcNow).TotalSeconds))))
            {
                if (DateTime.UtcNow >= until)
                    throw new VMacException($"{vm.DisplayName} did not shut down within {timeoutSeconds} seconds. macOS may ask a question in its " +
                                            $"window. \"vmacmctl stop {vm.Name} --kill\" turns it off at once.");
                if (!byAgent && AgentShutdown(vm, 3000, out _))
                {
                    byAgent = true;
                    Log.Info($"{vm.Name}: the guest agent took the shutdown once macOS had started");
                }
            }
            AfterStop(vm);
        }

        /// <summary>Asks macOS to shut down through its guest agent: false, and why, where the agent does not answer within @timeoutMs.</summary>
        static bool AgentShutdown(Vm vm, int timeoutMs, out string why)
        {
            try
            {
                using (var qga = new QgaClient(vm, timeoutMs))
                    qga.Execute("guest-shutdown", new Dictionary<string, object> { ["mode"] = "powerdown" });
                why = null;
                return true;
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
            {
                why = e.Message;
                return false;
            }
        }

        static void AfterStop(Vm vm)
        {
            CleanRollback(vm);
            Log.Info($"{vm.Name}: stopped");
        }

        public static bool WaitForExit(int pid, int seconds)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid))
                    return p.WaitForExit(seconds * 1000);
            }
            catch (ArgumentException)
            {
                return true;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // A VM of vMac-M's service: SYSTEM's process lets a user ask whether it runs, no more.
                var deadline = DateTime.UtcNow.AddSeconds(seconds);
                while (Native.ProcessRunning(pid))
                {
                    if (DateTime.UtcNow > deadline)
                        return false;
                    System.Threading.Thread.Sleep(250);
                }
                return true;
            }
        }

        /// <summary>Restarts macOS as its own menu does.</summary>
        public static void Restart(Vm vm)
        {
            using (var qga = new QgaClient(vm, 15000))
                qga.Execute("guest-shutdown", new Dictionary<string, object> { ["mode"] = "reboot" });
        }

        /// <summary>QEMU's reset: like the reset button of a PC, with no shutdown first.</summary>
        public static void Reset(Vm vm)
        {
            using (var qmp = new QmpClient(vm.Socket("vmac-qmp")))
                qmp.Execute("system_reset");
        }

        public static void Pause(Vm vm)
        {
            using (var qmp = new QmpClient(vm.Socket("vmac-qmp")))
                qmp.Execute("stop");
        }

        public static void Resume(Vm vm)
        {
            // A VM QEMU paused for a full disk resumes through reims-ctl, which checks the room.
            using (var qmp = new QmpClient(vm.Socket("vmac-qmp")))
            {
                var status = qmp.Execute("query-status") as Dictionary<string, object>;
                if (status.Str("status") == "io-error")
                {
                    Reims.Must("resume", vm.Name);
                    return;
                }
                qmp.Execute("cont");
            }
        }

        public static string RunState(Vm vm)
        {
            if (!vm.IsRunning)
                return vm.IsTemplate ? "template" : "stopped";
            try
            {
                using (var qmp = new QmpClient(vm.Socket("vmac-qmp"), 2000))
                {
                    var s = qmp.Execute("query-status", null, 3000) as Dictionary<string, object>;
                    string status = s.Str("status");
                    return status == "running" ? "running" : status == "paused" ? "paused" : status ?? "running";
                }
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
            {
                return "running";
            }
        }

        /// <summary>Changes reims-ctl's settings of a stopped or running VM (from its next start).</summary>
        public static void Set(Vm vm, params string[] args)
        {
            Reims.UpdateVmList();
            var all = new List<string> { "set", vm.Name };
            all.AddRange(args);
            Reims.Must(all.ToArray());
            vm.Reload();
        }
    }
}
