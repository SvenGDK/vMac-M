// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using VMacM.Cli;

namespace VMacM.Vmacmctl
{
    /// <summary>vmacmctl: vMac-M's VMs from PowerShell, the Command Prompt and scripts.</summary>
    static class Program
    {
        static int Main(string[] argv)
        {
            var p = new Cli.Program("vmacmctl", "controls vMac-M's macOS VMs");

            p.Add("list", "[VM] [-a] [-t] [--archived] [-i] [-o FIELDS] [-j] [-H]",
                    "Lists the running VMs; -a every VM, -t the templates, --archived the archived VMs. -i shows all there is to know of each.",
                    List, ValueKind.VmOrTemplate)
                .Opt("all", help: "every VM, running or not", shortName: "a")
                .Opt("template", help: "the templates", shortName: "t")
                .Opt("archived", help: "the archived VMs")
                .Opt("info", help: "everything of each VM", shortName: "i")
                .Opt("output", ValueKind.Text, "the columns, comma-separated: " + string.Join(", ", Fields.Keys), "o", valueName: "FIELDS")
                .Opt("json", help: "JSON", shortName: "j")
                .Opt("no-header", help: "no line of column names", shortName: "H");

            p.Add("status", "VM", "Says whether a VM runs, is paused or stopped.", Status, ValueKind.VmOrTemplate);

            p.Add("start", "VM [--view window|coherence|headless] [--no-app]",
                    "Starts a VM in its window, in Coherence (macOS's windows on the Windows desktop) or with no window.",
                    Start, ValueKind.Vm)
                .Opt("view", help: "how to show it; the VM's startup view where not given", choices: Launcher.Views)
                .Opt("no-app", help: "no clipboard or Coherence: the vMac-M app does not start with it");

            p.Add("stop", "VM [--kill] [--timeout SECONDS]", "Shuts macOS down as its menu does, and waits until it is off.", Stop, ValueKind.Vm)
                .Opt("kill", help: "turns the VM off at once, as a power cut does")
                .Opt("timeout", ValueKind.Number, "how long to wait for macOS (300 seconds)", valueName: "SECONDS");

            p.Add("restart", "VM", "Restarts macOS as its menu does.", a => Simple(a, VmControl.Restart, "restarts"), ValueKind.Vm);
            p.Add("reset", "VM", "Resets the VM, as the reset button of a PC does: macOS does not shut down first.",
                a => Simple(a, VmControl.Reset, "was reset"), ValueKind.Vm);
            p.Add("pause", "VM", "Pauses the VM: macOS stands still and its processors rest.", a => Simple(a, VmControl.Pause, "is paused"), ValueKind.Vm);
            p.Add("resume", "VM", "Lets a paused VM run on.", a => Simple(a, VmControl.Resume, "runs on"), ValueKind.Vm);

            p.Add("create", "NAME [--display-name TEXT] [--ipsw FILE|latest] [--cpus N] [--memsize MB] [--disk-size GB] [--resolution WxH] [--no-shortcuts]",
                    "Installs macOS in a new VM: it downloads macOS from Apple where needed. NAME has letters, digits and hyphens.",
                    Create, ValueKind.Text)
                .Opt("display-name", ValueKind.Text, "what Windows shows of it", valueName: "TEXT")
                .Opt("ipsw", ValueKind.File, "an IPSW file of macOS, or latest; none: macOS " + Installer.MacosVersion, valueName: "FILE")
                .Opt("cpus", ValueKind.Number, "processors (as many as suit this PC)", valueName: "N")
                .Opt("memsize", ValueKind.Number, "memory in MB (as much as suits this PC)", valueName: "MB")
                .Opt("disk-size", ValueKind.Number, "the most the disk takes, in GB (256)", valueName: "GB")
                .Opt("resolution", ValueKind.Text, "the window's size, such as 1920x1080", valueName: "WxH")
                .Opt("no-shortcuts", help: "no shortcuts on the desktop and in the Start menu");

            p.Add("clone", "VM --name NEW [--linked] [--template]",
                    "Copies a VM or template, which must be shut down. A linked clone shares the disk of the original and keeps only what it changes.",
                    Clone, ValueKind.VmOrTemplate)
                .Opt("name", ValueKind.Text, "the new VM's name", valueName: "NEW")
                .Opt("linked", help: "a linked clone: made in seconds, and small")
                .Opt("template", help: "make a template, not a VM");

            p.Add("delete", "VM [--yes]", "Deletes a VM or template and everything in it.", Delete, ValueKind.VmOrTemplate)
                .Opt("yes", help: "no question first", shortName: "y");

            Command set = p.Add("set", "VM [OPTIONS]", "Changes a VM's settings. Hardware, shared folders, drives and smart cards change at its next start.",
                Set, ValueKind.VmOrTemplate);
            set.Opt("name", ValueKind.Text, "what Windows shows of it", valueName: "TEXT")
                .Opt("description", ValueKind.Text, "a note about it", valueName: "TEXT")
                .Opt("group", ValueKind.Text, "its group in the Control Center; empty for none", valueName: "TEXT")
                .Opt("cpus", ValueKind.Number, "processors", valueName: "N")
                .Opt("memsize", ValueKind.Number, "memory in MB", valueName: "MB")
                .Opt("displays", ValueKind.Number, "displays, 1 to 4, each in a window", valueName: "N")
                .Opt("resolution", ValueKind.Text, "the size each window opens at, such as 1920x1080", valueName: "WxH")
                .Opt("gpu", ValueKind.Text, "the graphics adapter of this PC that draws macOS and codes its video: auto, monitor (the one that drives the screen of its window), power-saving, or its number or name from \"vmacmsrvctl info\"", valueName: "ADAPTER")
                .Opt("display-colors", help: "the colors of macOS's display: those of the PC's screen, sRGB's, or Display P3's", choices: Picture.Colors)
                .Opt("variable-refresh", ValueKind.Text, "whether a G-SYNC, FreeSync or Adaptive-Sync screen refreshes as macOS's pictures come: auto, off, or its range of rates such as 48-144", valueName: "SETTING")
                .Opt("display-refresh", ValueKind.Text, "the most pictures a second macOS's display shows: a number such as 60 or 120, or screen for as many as the PC's screen", valueName: "HZ")
                .Opt("display-rest", ValueKind.OnOff, "the display rests at one picture a second while nobody looks at it: with no window, or in Coherence with no window of macOS open")
                .Opt("keep-code", ValueKind.OnOff, "the code QEMU translated stays in the VM's folder (up to 4 GB), so that a program's first run after a start of the VM takes less time; off deletes it")
                .Opt("large-pages", ValueKind.OnOff, "the VM's memory lies in large pages of Windows where your account may lock pages in memory (vmacmsrvctl large-pages on): macOS runs faster, and the memory stays the VM's while it runs")
                .Opt("ssh-port", ValueKind.Number, "SSH from Windows: localhost:NUMBER leads to macOS's SSH; 0 for none", valueName: "NUMBER")
                .Opt("startup-view", help: "how it starts", choices: Launcher.Views)
                .Opt("full-screen", ValueKind.OnOff, "its window covers the whole screen as it opens; Ctrl+Alt+Enter in the window changes it at any time")
                .Opt("autostart", help: "start with Windows: at sign-in (user-logon), as Windows starts (start-host), or not", choices: new[] { "off", "user-logon", "start-host" })
                .Opt("autostart-delay", ValueKind.Number, "seconds to wait before it starts with Windows", valueName: "SECONDS")
                .Opt("shared-clipboard", ValueKind.OnOff, "copy and paste between Windows and macOS")
                .Opt("drag-and-drop", ValueKind.OnOff, "drag files and text between Windows and macOS's windows in Coherence")
                .Opt("window-surfaces", ValueKind.OnOff, "Coherence shows each macOS window from a picture of its own, whole and with macOS's shadow; off: cut out of the picture of macOS's screen")
                .Opt("open-in-windows", ValueKind.OnOff, "macOS opens its files in programs of Windows: Open in Windows in Finder, and vmac-open")
                .Opt("notifications", help: "macOS's notifications in Windows' notification center: in Coherence, always, or not",
                    choices: VmSettings.NotificationModes)
                .Opt("keymap", help: "the shortcuts of macOS's windows in Coherence: those of Windows (Ctrl+C copies), or the Mac's own (the Windows key is Command)",
                    choices: Keymap.Names)
                .Opt("docker", ValueKind.OnOff, "macOS's docker command uses Docker Desktop on Windows")
                .Opt("rollback-mode", ValueKind.OnOff, "forget every change to the disk at shutdown")
                .Opt("undo-disks", help: "the same as --rollback-mode: discard is on", choices: new[] { "off", "discard" })
                .Opt("file-history", ValueKind.OnOff, "back the VM up after each shutdown, for File History")
                .Opt("icon", ValueKind.File, "a picture for its shortcuts and windows (.ico, .png, .jpg), or default", valueName: "FILE")
                .Opt("template", ValueKind.OnOff, "make it a template, or a VM again")
                .Opt("shf-host-add", ValueKind.Text, "share a folder of Windows: give --path and --mode with it", valueName: "NAME")
                .Opt("shf-host-set", ValueKind.SharedFolder, "change a shared folder: give --path or --mode with it", valueName: "NAME")
                .Opt("shf-host-del", ValueKind.SharedFolder, "share a folder no longer", valueName: "NAME")
                .Opt("path", ValueKind.Folder, "the folder of Windows to share", valueName: "FOLDER")
                .Opt("mode", help: "rw: macOS writes in it; ro: it only reads", choices: new[] { "rw", "ro" })
                .Opt("smart-card-add", ValueKind.Reader, "give macOS the card in a reader; * for every reader", valueName: "READER")
                .Opt("smart-card-del", ValueKind.Reader, "give macOS a reader's card no longer", valueName: "READER")
                .Opt("smart-card-exclusive", ValueKind.OnOff, "Windows does not use the cards while macOS has them")
                .Opt("usb-add", ValueKind.Usb, "macOS takes a USB device of this PC at each start: its bus ID, VID:PID or name", valueName: "DEVICE")
                .Opt("usb-del", ValueKind.Text, "macOS takes a USB device no longer", valueName: "DEVICE")
                .Opt("device-add", help: "with --device: give macOS a whole drive of this PC", choices: new[] { "hdd" })
                .Opt("device", ValueKind.Disk, "the drive's number, from vmacmsrvctl disk-list", valueName: "N")
                .Opt("device-del", ValueKind.Disk, "give a drive back to Windows", valueName: "N")
                .Opt("qemu-args", ValueKind.Text, "more QEMU arguments of your own, in one string; empty for none", valueName: "ARGS");

            Command exec = p.Add("exec", "VM [--user NAME] [--timeout SECONDS] [-n] [--live] [--keychain-cert CERT]... COMMAND [ARG...]",
                    "Runs a command in macOS, as root or as a user, and passes on what it prints and its exit code. One argument runs in the shell.",
                    Exec, ValueKind.Vm)
                .Opt("user", ValueKind.Text, "the macOS user to run it as", valueName: "NAME")
                .Opt("timeout", ValueKind.Number, "seconds before it is stopped (3600)", valueName: "SECONDS")
                .Opt("no-input", ValueKind.None, "no input for the command: for scripts whose own input stays open", shortName: "n")
                .Opt("live", help: "what the command prints shows while it runs, as a build's log should; without it, whole at its end");
            JobCommands.SigningOpts(exec);
            exec.RestIsCommand = true;

            p.Add("enter", "VM [--user NAME]", "Opens a shell in macOS through SSH: it needs set --ssh-port, and Remote Login in macOS.",
                    Enter, ValueKind.Vm)
                .Opt("user", ValueKind.Text, "the macOS user", valueName: "NAME");

            p.Add("snapshot", "VM [-n NAME] [-d TEXT]", "Takes a snapshot of a shut-down VM, to go back to later.", Snapshot, ValueKind.Vm)
                .Opt("name", ValueKind.Text, "the snapshot's name", "n", valueName: "NAME")
                .Opt("description", ValueKind.Text, "a note about it", "d", valueName: "TEXT");
            p.Add("snapshot-list", "VM [-j]", "Lists a VM's snapshots.", SnapshotList, ValueKind.Vm)
                .Opt("json", help: "JSON", shortName: "j");
            p.Add("snapshot-switch", "VM -i ID", "Takes a shut-down VM back to a snapshot: what changed since is gone.", SnapshotSwitch, ValueKind.Vm)
                .Opt("id", ValueKind.Snapshot, "the snapshot", "i", valueName: "ID");
            p.Add("snapshot-delete", "VM -i ID", "Deletes a snapshot.", SnapshotDelete, ValueKind.Vm)
                .Opt("id", ValueKind.Snapshot, "the snapshot", "i", valueName: "ID");

            p.Add("archive", "VM", "Packs a shut-down VM into a compressed archive, which takes a fraction of its room.", Archive, ValueKind.Vm);
            p.Add("unarchive", "NAME", "Makes an archived VM a VM again.", Unarchive, ValueKind.Archive);

            p.Add("backup", "VM", "Brings the VM's copy in the backup folder up to date; File History keeps that folder.", Backup, ValueKind.Vm);
            p.Add("backup-list", "[VM] [-j]", "Lists the backups in the backup folder.", BackupList, ValueKind.Backup)
                .Opt("json", help: "JSON", shortName: "j");
            p.Add("restore", "BACKUP [--name NEW]", "Makes a VM of a backup: a VM's name in the backup folder, or a folder File History gave back.",
                    Restore, ValueKind.Backup)
                .Opt("name", ValueKind.Text, "the new VM's name", valueName: "NEW");

            p.Add("installtools", "VM", "Puts vMac-M's tools into a running macOS again.", InstallTools, ValueKind.Vm);
            p.Add("coherence", "VM", "Shows a running VM's windows on the Windows desktop, each on its own.", a => View(a, "coherence"), ValueKind.Vm);
            p.Add("window", "VM [--full-screen on|off]", "Shows a running VM in its window again, or in a window that covers the whole screen.",
                    a => View(a, "window"), ValueKind.Vm)
                .Opt("full-screen", ValueKind.OnOff, "the window covers the screen it is on (on), or comes back to its size and place (off)");

            UsbCommands.Register(p);
            XcodeCommands.Register(p);
            CoherenceCommands.Register(p);
            ToolCommands.Register(p);
            JobCommands.Register(p);
            GitLabExecutor.Register(p);

            return p.Main(argv);
        }

        // ---------------------------------------------------------------- helpers

        static Vm VmOrTemplate(string name) =>
            Vm.Find(name) ?? Vm.Find(name, true) ?? throw new VMacException($"There is no VM or template named {name}. \"vmacmctl list -a\" lists the VMs, \"vmacmctl list -t\" the templates.");

        static Vm RunningVm(Args a)
        {
            Vm vm = Vm.Get(a.Arg(0, "VM"));
            if (!vm.IsRunning)
                throw new VMacException($"{vm.DisplayName} is not running. \"vmacmctl start {vm.Name}\" starts it.");
            return vm;
        }

        internal static CancellationToken CtrlC()
        {
            var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (s, e) =>
            {
                if (cts.IsCancellationRequested)
                    return; // a second Ctrl+C ends the program at once
                e.Cancel = true;
                Console.Error.WriteLine();
                Console.Error.WriteLine("Stopping. Ctrl+C again ends vmacmctl at once.");
                cts.Cancel();
            };
            return cts.Token;
        }

        static bool Confirm(string question)
        {
            if (Wsl.InputRedirected)
                throw new VMacException(question + " Add --yes to confirm.");
            Console.Write(question + " [y/N] ");
            string answer = Console.ReadLine()?.Trim().ToLowerInvariant();
            return answer == "y" || answer == "yes";
        }

        static int Simple(Args a, Action<Vm> action, string done)
        {
            Vm vm = RunningVm(a);
            action(vm);
            Console.WriteLine($"{vm.DisplayName} {done}.");
            return 0;
        }

        // ------------------------------------------------------------------ list

        static readonly Dictionary<string, Func<Vm, string>> Fields = new Dictionary<string, Func<Vm, string>>
        {
            ["name"] = v => v.Name,
            ["status"] = v => VmControl.RunState(v),
            ["display"] = v => v.DisplayName,
            ["group"] = v => v.Settings.Group ?? "",
            ["description"] = v => v.Settings.Description ?? "",
            ["cpus"] = v => v.Cpus.ToString(CultureInfo.InvariantCulture),
            ["memory"] = v => v.MemoryMiB + " MB",
            ["disk"] = v => Output.Bytes(DiskBytes(v)),
            ["view"] = v => v.Settings.StartupView,
            ["autostart"] = v => AutostartName(v.Settings.Autostart),
            ["rollback"] = v => v.Settings.RollbackMode ? "on" : "off",
            ["tools"] = v => v.Settings.ToolsVersion ?? "",
        };

        static long DiskBytes(Vm v)
        {
            try
            {
                return File.Exists(v.DiskFile) ? Native.AllocatedSize(v.DiskFile) : -1;
            }
            catch (IOException)
            {
                return -1;
            }
        }

        /// <summary>
        /// How much of a running VM's memory lies in large pages, in bytes: 0 for a VM that is off, -1 where Windows
        /// does not let this account look, as at a VM that vMac-M's service started.
        /// </summary>
        static long LargePagesBytes(Vm v)
        {
            int? pid = v.Pid;
            return pid == null ? 0 : LargePages.InUse(pid.Value);
        }

        static string LargePagesText(Vm vm)
        {
            if (!vm.Settings.LargePages)
                return "off";
            long bytes = LargePagesBytes(vm);
            if (bytes > 0)
                return $"on: {Output.Bytes(bytes)} of its memory lie in them";
            if (bytes < 0)
                return "on";
            if (!LargePages.Allowed)
                return "on, once this account may lock pages in memory (vmacmsrvctl large-pages on)";
            return vm.IsRunning ? "on, but Windows had too little free memory for them as it started" : "on";
        }

        static string AutostartName(string a) => a == "logon" ? "user-logon" : a == "service" ? "start-host" : "off";

        static int List(Args a)
        {
            if (a.Has("archived"))
                return ListArchives(a);
            List<Vm> vms = a.Has("template") ? Vm.Templates() : Vm.All(true);
            if (a.Positional.Count > 0)
                vms = new List<Vm> { a.Has("template") ? Vm.Find(a.Positional[0], true) ?? throw new VMacException($"There is no template named {a.Positional[0]}.") : VmOrTemplate(a.Positional[0]) };
            else if (!a.Has("all") && !a.Has("template") && !a.Has("info"))
                vms = vms.Where(v => v.IsRunning).ToList();
            if (a.Has("info"))
            {
                if (a.Has("json"))
                    Output.Json(vms.Select(Info).ToList());
                else
                    foreach (Vm vm in vms)
                        PrintInfo(vm);
                return 0;
            }
            var fields = (a.Get("output") ?? "name,status,display").Split(',').Select(f => f.Trim().ToLowerInvariant()).Where(f => f.Length > 0).ToList();
            foreach (string f in fields)
                if (!Fields.ContainsKey(f))
                    throw new UsageException($"there is no column {f}. These are: {string.Join(", ", Fields.Keys)}.");
            if (a.Has("json"))
            {
                Output.Json(vms.Select(v => fields.ToDictionary(f => f, f => (object)Fields[f](v))).ToList());
                return 0;
            }
            Output.Table(fields.Select(f => f.ToUpperInvariant()).ToList(), vms.Select(v => (IList<string>)fields.Select(f => Fields[f](v)).ToList()),
                !a.Has("no-header"));
            return 0;
        }

        static int ListArchives(Args a)
        {
            var archives = Archives.All();
            if (a.Has("json"))
            {
                Output.Json(archives.Select(x => new Dictionary<string, object>
                {
                    ["name"] = x.Name, ["display"] = x.DisplayName, ["archived"] = x.Archived, ["diskBytes"] = x.DiskBytes, ["archiveBytes"] = x.ArchiveBytes,
                }).ToList());
                return 0;
            }
            Output.Table(new[] { "NAME", "ARCHIVED", "SIZE", "DISPLAY" },
                archives.Select(x => (IList<string>)new[] { x.Name, x.Archived?.Replace('T', ' ') ?? "", Output.Bytes(x.ArchiveBytes), x.DisplayName }),
                !a.Has("no-header"));
            return 0;
        }

        static Dictionary<string, object> Info(Vm vm)
        {
            vm.Reload();
            var s = vm.Settings;
            return new Dictionary<string, object>
            {
                ["name"] = vm.Name,
                ["displayName"] = vm.DisplayName,
                ["description"] = s.Description ?? "",
                ["group"] = s.Group ?? "",
                ["status"] = VmControl.RunState(vm),
                ["template"] = vm.IsTemplate,
                ["folder"] = vm.Dir,
                ["created"] = s.Created ?? "",
                ["createdFrom"] = s.CreatedFrom ?? "",
                ["cpus"] = vm.Cpus,
                ["memoryMB"] = vm.MemoryMiB,
                ["displays"] = vm.Displays,
                ["resolution"] = vm.Resolution ?? "",
                ["displayRefresh"] = s.DisplayRefresh,
                ["displayRest"] = s.DisplayRest,
                ["keepCode"] = s.KeepCode,
                ["largePages"] = s.LargePages,
                ["largePagesBytes"] = LargePagesBytes(vm),
                ["codeBytesOnWindows"] = vm.CodeBytes(),
                ["graphicsAdapter"] = HostGpus.Setting(vm),
                ["displayColors"] = s.DisplayColors,
                ["variableRefresh"] = s.VariableRefresh,
                ["disk"] = vm.DiskFile,
                ["diskFormat"] = vm.DiskIsQcow2 ? "qcow2" : "raw",
                ["diskBytesOnWindows"] = DiskBytes(vm),
                ["sshPort"] = (object)vm.SshPort ?? 0,
                ["startupView"] = s.StartupView,
                ["fullScreen"] = s.FullScreen,
                ["autostart"] = AutostartName(s.Autostart),
                ["autostartDelay"] = s.StartupDelay,
                ["rollbackMode"] = s.RollbackMode,
                ["sharedClipboard"] = s.ShareClipboard,
                ["dragAndDrop"] = s.DragAndDrop,
                ["windowSurfaces"] = s.WindowSurfaces,
                ["openInWindows"] = s.OpenInWindows,
                ["notifications"] = s.Notifications,
                ["keymap"] = s.Keymap,
                ["docker"] = s.ShareDocker,
                ["fileHistory"] = s.FileHistoryBackup,
                ["lastBackup"] = s.LastBackup ?? "",
                ["sharedFolders"] = s.SharedFolders.Select(f => new Dictionary<string, object> { ["name"] = f.Name, ["path"] = f.Path, ["mode"] = f.ReadOnly ? "ro" : "rw" }).ToList(),
                ["smartCardReaders"] = s.SmartCardReaders,
                ["smartCardExclusive"] = s.SmartCardExclusive,
                ["physicalDrives"] = s.PhysicalDisks.Select(d => new Dictionary<string, object> { ["id"] = d.UniqueId, ["name"] = d.Name, ["size"] = d.Size }).ToList(),
                ["usbDevices"] = s.UsbDevices.Select(d => new Dictionary<string, object> { ["instanceId"] = d.InstanceId, ["vidPid"] = d.VidPid, ["name"] = d.Name }).ToList(),
                ["usbConnected"] = vm.IsTemplate ? new List<string>() : Usb.UsbDevices.Connections(vm).Select(c => c.Name).ToList(),
                ["snapshots"] = vm.IsTemplate ? 0 : Clones.Snapshots(vm).Count,
                ["toolsVersion"] = s.ToolsVersion ?? "",
                ["icon"] = vm.IconFile ?? "",
            };
        }

        /// <summary>The adapter a VM is set to, by its name where this PC has it; "automatic" where the VM takes its pick.</summary>
        static string AdapterText(Vm vm)
        {
            string chosen = HostGpus.Chosen(vm);
            if (chosen == null)
                switch (Picture.GpuRule(vm.Settings.GpuRule))
                {
                    case Picture.MonitorGpu: return "automatic: the one that drives the screen of its window";
                    case Picture.SavingGpu: return "automatic: the processor's own before a graphics card";
                    default: return "automatic";
                }
            try
            {
                List<HostGpu> all = HostGpus.All();
                HostGpu gpu = HostGpus.Of(vm, all);
                return gpu != null ? $"{gpu.Name} ({gpu.Id})" : all.Count > 0 ? chosen + ", which this PC does not have now" : chosen;
            }
            catch (VMacException)
            {
                return chosen;
            }
        }

        static void PrintInfo(Vm vm)
        {
            var i = Info(vm);
            var s = vm.Settings;
            void Line(string key, object value) => Console.WriteLine((key + ":").PadRight(22) + value);
            Line("Name", vm.Name);
            Line("Display name", vm.DisplayName);
            if (!string.IsNullOrEmpty(s.Description))
                Line("Description", s.Description);
            if (!string.IsNullOrEmpty(s.Group))
                Line("Group", s.Group);
            Line("Status", i["status"]);
            Line("Folder", vm.Dir);
            if (!string.IsNullOrEmpty(s.Created))
                Line("Created", s.Created.Replace('T', ' ') + (string.IsNullOrEmpty(s.CreatedFrom) ? "" : ", from " + s.CreatedFrom));
            Line("Processors", vm.Cpus);
            Line("Memory", vm.MemoryMiB + " MB");
            Line("Displays", vm.Displays + (string.IsNullOrEmpty(vm.Resolution) ? "" : ", " + vm.Resolution) +
                (s.DisplayRefresh > 0 ? $", {s.DisplayRefresh} Hz at most" : ", as fast as the PC's screen") +
                (s.DisplayRest ? "" : ", no rest while nobody looks"));
            Line("Graphics adapter", AdapterText(vm));
            if (s.DisplayColors != "auto")
                Line("Display colors", s.DisplayColors == "p3" ? "Display P3" : "sRGB");
            if (s.VariableRefresh != "auto")
                Line("Variable refresh", s.VariableRefresh == "off" ? "off" : s.VariableRefresh + " Hz");
            Line("Disk", $"{Path.GetFileName(vm.DiskFile)} ({i["diskFormat"]}), {Output.Bytes(DiskBytes(vm))} on Windows' drive");
            Line("Translated code", s.KeepCode ? $"kept, {Output.Bytes(vm.CodeBytes())} on Windows' drive" : "not kept");
            Line("Large pages", LargePagesText(vm));
            Line("SSH port", vm.SshPort?.ToString(CultureInfo.InvariantCulture) ?? "none");
            Line("Startup view", s.StartupView + (s.FullScreen ? ", full screen" : ""));
            Line("Autostart", AutostartName(s.Autostart) + (s.Autostart != "off" && s.StartupDelay > 0 ? $", after {s.StartupDelay} seconds" : ""));
            Line("Rollback mode", s.RollbackMode ? "on" : "off");
            Line("Shared clipboard", s.ShareClipboard ? "on" : "off");
            Line("Drag and drop", s.DragAndDrop ? "on" : "off");
            Line("Window surfaces", s.WindowSurfaces ? "on: in Coherence, each window from a picture of its own" : "off: in Coherence, each window is cut out of macOS's screen");
            Line("Open in Windows", s.OpenInWindows ? "on" : "off: Windows asks at the first file");
            Line("Notifications", s.Notifications == "always" ? "in Windows, always" : s.Notifications == "off" ? "off" : "in Windows, while in Coherence");
            Line("Keymap", s.Keymap == Keymap.Mac ? "mac: the Mac's own shortcuts" : "windows: the shortcuts of Windows");
            Line("Docker", s.ShareDocker ? "Docker Desktop on Windows" : "off");
            Line("File History", s.FileHistoryBackup ? "on" + (string.IsNullOrEmpty(s.LastBackup) ? "" : ", last backup " + s.LastBackup.Replace('T', ' ')) : "off");
            Line("Shared folders", s.SharedFolders.Count == 0 ? "none" : "");
            foreach (SharedFolder f in s.SharedFolders)
                Console.WriteLine($"  {f.Name} = {f.Path} ({(f.ReadOnly ? "read only" : "read and write")})");
            Line("Smart card readers", s.SmartCardReaders.Count == 0 ? "none" : string.Join(", ", s.SmartCardReaders) + (s.SmartCardExclusive ? " (macOS's alone)" : ""));
            Line("Physical drives", s.PhysicalDisks.Count == 0 ? "none" : string.Join(", ", s.PhysicalDisks.Select(d => $"{d.Name} ({Output.Bytes(d.Size)})")));
            // Devices of one name, as two iPhones, show the ends of their IDs, which name them in --usb-del and usb-disconnect --forget.
            List<string> usbNames = Usb.UsbDevices.NamesAtStart(s.UsbDevices);
            Line("USB devices", s.UsbDevices.Count == 0 ? "none at its start" :
                string.Join(", ", s.UsbDevices.Select((d, n) => $"{usbNames[n]} ({d.VidPid})")) + " at each start");
            if (!vm.IsTemplate && vm.IsRunning)
                foreach (var c in Usb.UsbDevices.Connections(vm))
                    Console.WriteLine($"  has {c.Name} ({c.VidPid}) since {c.Since.Replace('T', ' ')}");
            Line("Snapshots", i["snapshots"]);
            Line("vMac-M's tools", string.IsNullOrEmpty(s.ToolsVersion) ? "not in macOS yet" : s.ToolsVersion);
            Console.WriteLine();
        }

        static int Status(Args a)
        {
            Vm vm = VmOrTemplate(a.Arg(0, "VM"));
            Console.WriteLine($"{vm.Name}: {VmControl.RunState(vm)}");
            return 0;
        }

        // ------------------------------------------------------- start and stop

        static int Start(Args a)
        {
            Vm vm = Vm.Get(a.Arg(0, "VM"));
            string view = (a.Get("view") ?? vm.Settings.StartupView ?? "window").ToLowerInvariant();
            if (!vm.IsRunning)
            {
                var progress = new Output.Progress();
                Launcher.Start(vm, view, false, s => progress.Report(s, -1));
                progress.Done();
                Console.WriteLine($"{vm.DisplayName} starts{(view == "headless" ? " with no window" : "")}.");
            }
            else
                Console.WriteLine($"{vm.DisplayName} runs already.");
            if (view != "headless" && !a.Has("no-app"))
            {
                try
                {
                    var answer = AppLink.Send(new Dictionary<string, object> { ["command"] = "view", ["vm"] = vm.Name, ["view"] = view }, true);
                    if (answer == null && view == "coherence")
                        Console.Error.WriteLine("The vMac-M app does not run, so the VM shows in its window: Coherence needs the app.");
                }
                catch (VMacException e)
                {
                    Console.Error.WriteLine(e.Message);
                }
            }
            return 0;
        }

        static int Stop(Args a)
        {
            Vm vm = Vm.Get(a.Arg(0, "VM"));
            if (!vm.IsRunning)
            {
                Console.WriteLine($"{vm.DisplayName} is not running.");
                return 0;
            }
            int timeout = a.Int("timeout", 300, 5, 86400);
            VmControl.Stop(vm, a.Has("kill"), timeout, s => Console.WriteLine(s));
            Console.WriteLine($"{vm.DisplayName} is off.");
            // The app backs a VM up after it stopped; without the app, vmacmctl does.
            vm.Reload();
            if (vm.Settings.FileHistoryBackup && AppLink.TrySend(new Dictionary<string, object> { ["command"] = "ping" }) == null)
                RunBackup(vm, CtrlC());
            return 0;
        }

        static int View(Args a, string view)
        {
            Vm vm = RunningVm(a);
            if (AppLink.Send(new Dictionary<string, object> { ["command"] = "view", ["vm"] = vm.Name, ["view"] = view }, true) == null)
                throw new VMacException("The vMac-M app does not run, and cannot start here.");
            bool? fullScreen = view == "window" ? a.Switch("full-screen") : null;
            if (fullScreen is bool on)
                VmWindow.SetFullScreen(vm, on);
            Console.WriteLine($"{vm.DisplayName} shows {(view == "coherence" ? "in Coherence" : fullScreen == true ? "in full screen: Ctrl+Alt+Enter brings its window back" : "in its window")}.");
            return 0;
        }

        // ------------------------------------------------- create, clone, delete

        static int Create(Args a)
        {
            var o = new InstallOptions
            {
                Name = a.Arg(0, "new VM"),
                DisplayName = a.Get("display-name"),
                Ipsw = a.Get("ipsw"),
                Cpus = a.Int("cpus", 0, 1, 64),
                MemoryGiB = a.Has("memsize") ? Math.Max(4, a.Int("memsize", 0, 4096, 1 << 20) / 1024) : 0,
                DiskGiB = a.Int("disk-size", 256, 64, 4096),
                Resolution = a.Get("resolution"),
                Shortcuts = !a.Has("no-shortcuts"),
            };
            if (o.Resolution != null && !System.Text.RegularExpressions.Regex.IsMatch(o.Resolution, @"^\d{3,5}x\d{3,5}$"))
                throw new UsageException("--resolution takes WIDTHxHEIGHT, such as 1920x1080.");
            var progress = new Output.Progress();
            Vm vm = Installer.Install(o, progress.Report, CtrlC());
            progress.Done();
            Console.WriteLine($"{vm.DisplayName} is ready: vmacmctl start {vm.Name}");
            Console.WriteLine("In macOS's setup, skip the sign-in to an Apple Account: it does not work in a VM on a PC.");
            return 0;
        }

        static int Clone(Args a)
        {
            Vm source = VmOrTemplate(a.Arg(0, "VM"));
            string name = a.Get("name") ?? throw new UsageException("Name the new VM: --name NEW.");
            var progress = new Output.Progress();
            Vm vm = Clones.Clone(source, name, a.Has("linked"), a.Has("template"), progress.Report);
            progress.Done();
            Console.WriteLine($"{(vm.IsTemplate ? "Template" : "VM")} {vm.Name} is a {(a.Has("linked") ? "linked clone" : "copy")} of {source.DisplayName}.");
            return 0;
        }

        static int Delete(Args a)
        {
            Vm vm = VmOrTemplate(a.Arg(0, "VM"));
            if (!a.Has("yes") && !Confirm($"Delete {vm.DisplayName} and everything in it? This cannot be undone."))
            {
                Console.WriteLine("Nothing was deleted.");
                return 1;
            }
            var progress = new Output.Progress();
            int merged = Clones.Delete(vm, progress.Report);
            progress.Done();
            Console.WriteLine($"{vm.DisplayName} is deleted." + (merged > 0 ? " The VMs that shared a disk with it alone keep theirs in one file again." : ""));
            return 0;
        }

        // -------------------------------------------------------------------- set

        static int Set(Args a)
        {
            Vm vm = VmOrTemplate(a.Arg(0, "VM"));
            if (a.Order.Count == 0)
                throw new UsageException("Give a setting to change. \"vmacmctl help set\" lists them.");
            var reims = new List<string>();
            var notes = new List<string>();
            bool hardware = false;
            VmSettings s = vm.Settings;

            if (a.Has("name"))
            {
                string n = a.Get("name").Trim();
                if (n.Length == 0)
                    throw new UsageException("--name needs a name.");
                s.DisplayName = n;
            }
            if (a.Has("description"))
                s.Description = a.Get("description");
            if (a.Has("group"))
                s.Group = string.IsNullOrWhiteSpace(a.Get("group")) ? null : a.Get("group").Trim();
            if (a.Has("cpus"))
            {
                reims.AddRange(new[] { "--cpus", a.Int("cpus", 0, 1, Environment.ProcessorCount).ToString(CultureInfo.InvariantCulture) });
                hardware = true;
            }
            if (a.Has("memsize"))
            {
                int mb = a.Int("memsize", 0, 4096, 1 << 20);
                long total = (long)(Native.Memory().TotalPhys / (1024 * 1024));
                if (mb > total - 2048)
                    throw new VMacException($"This PC has {total} MB of memory: give macOS {total - 2048} MB at most.");
                reims.AddRange(new[] { "--memory", mb.ToString(CultureInfo.InvariantCulture) + "M" });
                hardware = true;
            }
            if (a.Has("displays"))
            {
                reims.AddRange(new[] { "--displays", a.Int("displays", 1, 1, 4).ToString(CultureInfo.InvariantCulture) });
                hardware = true;
            }
            if (a.Has("resolution"))
            {
                string r = a.Get("resolution");
                if (!System.Text.RegularExpressions.Regex.IsMatch(r, @"^\d{3,5}x\d{3,5}(,\d{3,5}x\d{3,5}){0,3}$"))
                    throw new UsageException("--resolution takes WIDTHxHEIGHT, such as 1920x1080.");
                reims.AddRange(new[] { "--resolution", r });
                hardware = true;
            }
            if (a.Has("gpu"))
            {
                // A rule leaves reims-ctl's own setting at automatic. An adapter goes to it by its number in its list, which
                // the name or the vendor and device lead to.
                string gpu = a.Get("gpu").Trim();
                s.GpuRule = Picture.GpuRule(gpu);
                if (s.GpuRule != null || gpu.Length == 0 || gpu.Equals("auto", StringComparison.OrdinalIgnoreCase))
                    gpu = "auto";
                else
                    try
                    {
                        gpu = HostGpus.Find(HostGpus.All(), gpu).Number.ToString(CultureInfo.InvariantCulture);
                    }
                    catch (VMacException e)
                    {
                        throw new UsageException(e.Message);
                    }
                reims.AddRange(new[] { "--gpu", gpu });
                hardware = true;
            }
            if (a.Has("display-colors"))
            {
                s.DisplayColors = a.Get("display-colors").ToLowerInvariant();
                hardware = true;
            }
            if (a.Has("variable-refresh"))
            {
                s.VariableRefresh = Picture.VariableRefresh(a.Get("variable-refresh")) ??
                    throw new UsageException("--variable-refresh takes auto, off, or a range of rates such as 48-144.");
                hardware = true;
            }
            if (a.Has("display-refresh"))
            {
                string r = a.Get("display-refresh").Trim();
                if (r.Equals("screen", StringComparison.OrdinalIgnoreCase))
                    s.DisplayRefresh = 0;
                else if (int.TryParse(r, NumberStyles.None, CultureInfo.InvariantCulture, out int hz) && hz >= 24 && hz <= 480)
                    s.DisplayRefresh = hz;
                else
                    throw new UsageException("--display-refresh takes a number from 24 to 480, such as 60, or screen.");
                hardware = true;
                if (s.DisplayRefresh == 0 || s.DisplayRefresh > 75)
                    notes.Add("macOS draws a picture for each refresh while anything on its screen moves: more than 60 a second take its " +
                              "emulated processor longer than there is time, and windows follow the mouse later. 60 suits most PCs.");
            }
            if (a.Switch("display-rest") is bool rest)
            {
                s.DisplayRest = rest;
                hardware = true;
            }
            if (a.Switch("large-pages") is bool large)
            {
                s.LargePages = large;
                hardware = true;
                if (large && !LargePages.Allowed)
                    notes.Add("This account may not lock pages in memory yet, which large pages need: \"vmacmsrvctl large-pages on\" gives it the right, " +
                              "and your next sign-in to Windows has it. Until then the VM runs in pages of 4 KB.");
            }
            if (a.Switch("keep-code") is bool keep)
            {
                s.KeepCode = keep;
                hardware = true;
                // What was kept goes at once where the VM is off, and as it next starts otherwise: QEMU has the file open.
                if (!keep && !vm.IsRunning)
                    vm.DeleteCode();
            }
            if (a.Has("ssh-port"))
            {
                int port = a.Int("ssh-port", 0, 0, 65535);
                if (port != 0 && Vm.All(true).Any(v => v.Name != vm.Name && v.SshPort == port))
                    throw new VMacException($"Another VM has {port} for its SSH already.");
                reims.AddRange(new[] { "--ssh-port", port.ToString(CultureInfo.InvariantCulture) });
                hardware = true;
                if (port != 0)
                    notes.Add("Turn on Remote Login in macOS (System Settings > General > Sharing) to reach it through SSH.");
            }
            if (a.Has("startup-view"))
                s.StartupView = a.Get("startup-view").ToLowerInvariant();
            if (a.Switch("full-screen") is bool fullScreen)
                s.FullScreen = fullScreen;
            if (a.Has("autostart"))
            {
                string v = a.Get("autostart").ToLowerInvariant();
                s.Autostart = v == "user-logon" ? "logon" : v == "start-host" ? "service" : "off";
                if (s.Autostart == "logon" && !Setup.Autostart)
                    notes.Add("The vMac-M app starts the VM as you sign in: turn on \"vmacmsrvctl set --start-with-windows on\" too.");
                if (s.Autostart == "service" && !Service.IsInstalled)
                    notes.Add("vMac-M's service starts the VM as Windows starts: install it first, \"vmacmsrvctl service install\" (as administrator).");
            }
            if (a.Has("autostart-delay"))
                s.StartupDelay = a.Int("autostart-delay", 0, 0, 3600);
            if (a.Switch("shared-clipboard") is bool clip)
                s.ShareClipboard = clip;
            if (a.Switch("drag-and-drop") is bool drag)
                s.DragAndDrop = drag;
            if (a.Switch("window-surfaces") is bool surfaces)
                s.WindowSurfaces = surfaces;
            if (a.Switch("open-in-windows") is bool openInWindows)
                s.OpenInWindows = openInWindows;
            if (a.Has("notifications"))
                s.Notifications = a.Get("notifications");
            if (a.Has("keymap"))
                s.Keymap = a.Get("keymap");
            if (a.Switch("docker") is bool docker)
            {
                s.ShareDocker = docker;
                hardware |= vm.IsRunning;
            }
            if (a.Switch("rollback-mode") is bool rollback)
            {
                s.RollbackMode = rollback;
                hardware = true;
            }
            if (a.Has("undo-disks"))
            {
                s.RollbackMode = a.Get("undo-disks") == "discard";
                hardware = true;
            }
            if (a.Switch("file-history") is bool history)
            {
                s.FileHistoryBackup = history;
                if (history)
                {
                    Backups.EnsureLibrary(Backups.Root);
                    if (!Backups.FileHistoryOn)
                        notes.Add("File History is off. Turn it on in Control Panel > File History; vMac-M's backups then go along.");
                }
            }

            // shared folders
            if (a.Has("shf-host-add"))
            {
                string name = a.Get("shf-host-add").Trim();
                string path = a.Get("path") ?? throw new UsageException("Give the folder with --path.");
                if (!Directory.Exists(path))
                    throw new VMacException($"There is no folder {path}.");
                if (s.SharedFolders.Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
                    throw new VMacException($"{vm.DisplayName} shares a folder named {name} already: --shf-host-set changes it.");
                if (VmControl.ShareTag(name) != name)
                    notes.Add($"macOS shows the folder as {VmControl.ShareTag(name)}.");
                s.SharedFolders.Add(new SharedFolder { Name = name, Path = Path.GetFullPath(path), ReadOnly = a.Get("mode") == "ro" });
                hardware = true;
            }
            else if (a.Has("shf-host-set"))
            {
                SharedFolder f = s.SharedFolders.FirstOrDefault(x => string.Equals(x.Name, a.Get("shf-host-set"), StringComparison.OrdinalIgnoreCase))
                                 ?? throw new VMacException($"{vm.DisplayName} shares no folder named {a.Get("shf-host-set")}.");
                if (a.Has("path"))
                {
                    if (!Directory.Exists(a.Get("path")))
                        throw new VMacException($"There is no folder {a.Get("path")}.");
                    f.Path = Path.GetFullPath(a.Get("path"));
                }
                if (a.Has("mode"))
                    f.ReadOnly = a.Get("mode") == "ro";
                hardware = true;
            }
            else if (a.Has("path") || a.Has("mode"))
                throw new UsageException("--path and --mode go with --shf-host-add or --shf-host-set.");
            if (a.Has("shf-host-del"))
            {
                int removed = s.SharedFolders.RemoveAll(x => string.Equals(x.Name, a.Get("shf-host-del"), StringComparison.OrdinalIgnoreCase));
                if (removed == 0)
                    throw new VMacException($"{vm.DisplayName} shares no folder named {a.Get("shf-host-del")}.");
                hardware = true;
            }

            // smart cards
            if (a.Has("smart-card-add"))
            {
                string reader = a.Get("smart-card-add").Trim();
                if (reader.Length == 0)
                    throw new UsageException("Name the reader, or * for every reader.");
                if (!s.SmartCardReaders.Contains(reader, StringComparer.OrdinalIgnoreCase))
                    s.SmartCardReaders.Add(reader);
                var known = HostDevices.SmartCardReaders();
                if (reader != "*" && !known.Any(k => k.IndexOf(reader, StringComparison.OrdinalIgnoreCase) >= 0))
                    notes.Add($"No reader named {reader} is plugged in now; macOS gets its card once it is.");
                hardware = true;
            }
            if (a.Has("smart-card-del"))
            {
                if (s.SmartCardReaders.RemoveAll(r => string.Equals(r, a.Get("smart-card-del"), StringComparison.OrdinalIgnoreCase)) == 0)
                    throw new VMacException($"{vm.DisplayName} has no reader {a.Get("smart-card-del")}.");
                hardware = true;
            }
            if (a.Switch("smart-card-exclusive") is bool exclusive)
            {
                s.SmartCardExclusive = exclusive;
                hardware = true;
            }

            // USB devices
            if (a.Has("usb-add"))
            {
                Usb.UsbDevice d = Usb.UsbDevices.Find(Usb.UsbDevices.List(), a.Get("usb-add"));
                if (d.Refusal != null)
                    throw new VMacException($"No VM can have {d.Name}: {d.Refusal}.");
                if (!s.UsbDevices.Any(e => string.Equals(e.InstanceId, d.InstanceId, StringComparison.OrdinalIgnoreCase)))
                    s.UsbDevices.Add(new UsbDeviceEntry { InstanceId = d.InstanceId, VidPid = d.VidPid, Name = d.BareName ?? d.Name });
                Usb.UsbDevices.Share(d, t => Console.WriteLine(t + "..."));
                notes.Add($"{vm.DisplayName} takes {d.Name} at each start, and as it is plugged in while the VM runs. Windows can't use it meanwhile.");
                if (d.Warning != null)
                    notes.Add(d.Warning);
            }
            if (a.Has("usb-del"))
            {
                string key = a.Get("usb-del");
                // One device of the VM's list, named as usb-list names it where this PC still knows it: where the
                // name fits several, as with two iPhones, the error says how to name each.
                List<Usb.UsbDevice> atStart = Usb.UsbDevices.AtStart(s.UsbDevices, Usb.UsbDevices.ListOrNone());
                Usb.UsbDevice named = Usb.UsbDevices.TryFind(atStart, key, $"USB devices that {vm.DisplayName} takes at its start")
                    ?? throw new VMacException($"{vm.DisplayName} takes no USB device {key} at its start.");
                s.UsbDevices.RemoveAt(atStart.IndexOf(named));
                notes.Add($"{vm.DisplayName} no longer takes {named.Name} at its start.");
            }

            // physical drives
            if (a.Has("device-add") || a.Has("device"))
            {
                if (!a.Has("device-add") || !a.Has("device"))
                    throw new UsageException("Give a drive with --device-add hdd --device N.");
                HostDisk disk = HostDevices.FindDisk(a.Get("device")) ?? throw new VMacException($"There is no drive {a.Get("device")}. \"vmacmsrvctl disk-list\" lists them.");
                if (disk.DiskRefusal != null)
                    throw new VMacException($"{disk.Name} stays Windows': {disk.DiskRefusal}.");
                Vm other = Vm.All(true).FirstOrDefault(v => v.Name != vm.Name && v.Settings.PhysicalDisks.Any(d => d.UniqueId == disk.UniqueId));
                if (other != null)
                    throw new VMacException($"{other.DisplayName} has {disk.Name} already: a drive can be one VM's alone.");
                if (!s.PhysicalDisks.Any(d => d.UniqueId == disk.UniqueId))
                    s.PhysicalDisks.Add(new PhysicalDiskEntry { UniqueId = disk.UniqueId, Name = disk.Name, Size = disk.Size });
                notes.Add($"While {vm.DisplayName} runs, {disk.Name} is macOS's alone: Windows takes it offline, and asks for administrator rights at each start.");
                hardware = true;
            }
            if (a.Has("device-del"))
            {
                string which = a.Get("device-del");
                HostDisk disk = HostDevices.FindDisk(which);
                int removed = s.PhysicalDisks.RemoveAll(d => d.UniqueId == which || (disk != null && d.UniqueId == disk.UniqueId));
                if (removed == 0)
                    throw new VMacException($"{vm.DisplayName} has no drive {which}.");
                hardware = true;
            }

            if (a.Has("qemu-args"))
            {
                var own = ShellWords(a.Get("qemu-args"));
                File.WriteAllLines(Path.Combine(vm.Dir, "vmac-extra-args.txt"), own);
                hardware = true;
            }

            // reims-ctl's settings first: where it refuses one, nothing else changes either.
            if (reims.Count > 0)
            {
                if (vm.IsTemplate)
                    throw new VMacException($"{vm.DisplayName} is a template: change the hardware of the VMs made from it.");
                VmSettings mine = s;
                VmControl.Set(vm, reims.ToArray()); // reloads the VM's settings from its files
                CopySettings(mine, vm.Settings);
            }
            vm.Save();
            if ((a.Has("usb-add") || a.Has("usb-del")) && vm.IsRunning)
                notes.AddRange(Usb.UsbDevices.ConnectListed(vm, t => Console.WriteLine(t + "...")));
            if (a.Has("icon"))
            {
                string icon = a.Get("icon");
                Icons.SetVmIcon(vm, string.Equals(icon, "default", StringComparison.OrdinalIgnoreCase) ? null : icon);
            }
            if (a.Has("name"))
                Shortcuts.Refresh(vm);
            if (a.Switch("template") is bool template)
            {
                if (template && !vm.IsTemplate)
                    vm = Clones.ConvertToTemplate(vm);
                else if (!template && vm.IsTemplate)
                    vm = Clones.ConvertToVm(vm);
            }
            AppLink.TrySend(new Dictionary<string, object> { ["command"] = "refresh", ["vm"] = vm.Name }, 200);
            Console.WriteLine($"{vm.DisplayName}: changed.{(hardware && vm.IsRunning ? " The changes to its hardware take effect at its next start." : "")}");
            foreach (string n in notes)
                Console.WriteLine(n);
            return 0;
        }

        static void CopySettings(VmSettings from, VmSettings to)
        {
            foreach (var property in typeof(VmSettings).GetProperties())
                if (property.CanWrite)
                    property.SetValue(to, property.GetValue(from));
        }

        /// <summary>Words as a POSIX shell splits them: quotes keep spaces, a backslash keeps the next character.</summary>
        static List<string> ShellWords(string text)
        {
            var words = new List<string>();
            var w = new System.Text.StringBuilder();
            bool inWord = false;
            char quote = '\0';
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quote == '\'')
                {
                    if (c == '\'')
                        quote = '\0';
                    else
                        w.Append(c);
                }
                else if (quote == '"')
                {
                    if (c == '"')
                        quote = '\0';
                    else if (c == '\\' && i + 1 < text.Length && (text[i + 1] == '"' || text[i + 1] == '\\'))
                        w.Append(text[++i]);
                    else
                        w.Append(c);
                }
                else if (c == '\'' || c == '"')
                {
                    quote = c;
                    inWord = true;
                }
                else if (char.IsWhiteSpace(c))
                {
                    if (inWord)
                        words.Add(w.ToString());
                    w.Clear();
                    inWord = false;
                }
                else
                {
                    w.Append(c);
                    inWord = true;
                }
            }
            if (quote != '\0')
                throw new UsageException("--qemu-args has a quote that is not closed.");
            if (inWord)
                words.Add(w.ToString());
            return words;
        }

        // ------------------------------------------------------------- exec, enter

        /// <summary>
        /// sh -c AsUser sh USER PROGRAM [ARG...]: runs the program as the user, in the user's session, from
        /// the user's login shell (their PATH, Homebrew's too). sudo -i hands what it runs to that shell
        /// as one line and leaves each "$" in it as it is, so the login shell would read the variables of
        /// a command line itself, before the command set them: "for f in *; do echo $f; done" printed
        /// empty lines. The login shell gets a script of root's making instead, which names the program
        /// and each argument in single quotes and removes itself as it starts.
        /// </summary>
        const string AsUser =
            "u=$(/usr/bin/id -u -- \"$1\") || exit 1; n=$1; shift; " +
            "f=$(/usr/bin/mktemp /tmp/vmac-exec.XXXXXXXX) || exit 1; " +
            "q() { s=$1; while :; do case $s in *\\'*) printf \"%s'\\\\\\\\''\" \"${s%%\\'*}\"; s=${s#*\\'} ;; *) printf '%s' \"$s\"; break ;; esac; done; }; " +
            "{ printf 'rm -f \"$0\"\\nexec'; for a in \"$@\"; do printf \" '\"; q \"$a\"; printf \"'\"; done; printf '\\n'; } > \"$f\" && " +
            "/usr/sbin/chown \"$n\" \"$f\" || exit 1; " +
            "exec /bin/launchctl asuser \"$u\" /usr/bin/sudo -u \"$n\" -i -- /bin/sh \"$f\"";

        static int Exec(Args a)
        {
            Vm vm = RunningVm(a);
            if (a.Rest.Count == 0)
                throw new UsageException("Name the command to run in macOS.");
            int timeout = a.Int("timeout", 3600, 1, 7 * 86400);
            string path;
            var args = new List<string>();
            if (a.Rest.Count == 1)
            {
                path = "/bin/sh";
                args.AddRange(new[] { "-c", a.Rest[0] });
            }
            else
            {
                path = a.Rest[0].StartsWith("/", StringComparison.Ordinal) ? a.Rest[0] : "/usr/bin/env";
                if (path == "/usr/bin/env")
                    args.Add(a.Rest[0]);
                args.AddRange(a.Rest.Skip(1));
            }
            string user = a.Get("user");
            if (user != null)
            {
                // A login shell of the user (their PATH, Homebrew's too), in the user's session of macOS:
                // the clipboard, open and the Simulator work as in Terminal.
                args.InsertRange(0, new[] { "-c", AsUser, "sh", user, path });
                path = "/bin/sh";
            }
            // What is piped in goes to the command, once it ended: a script whose input stays open passes -n.
            byte[] input = null;
            if (Wsl.InputRedirected && !a.Has("no-input"))
            {
                using (var ms = new MemoryStream())
                {
                    Console.OpenStandardInput().CopyTo(ms);
                    input = ms.ToArray();
                }
            }
            CancellationToken cancel = CtrlC();
            // The certificates of this run alone: in a keychain that goes when the command has ended.
            SigningOptions signing = JobCommands.SigningOf(a);
            SigningSession keychain = signing != null ? SigningSession.Begin(vm, user, signing, cancel) : null;
            if (keychain != null)
                Console.Error.WriteLine($"A keychain for this command holds {keychain.Summary}.");
            QgaClient.ExecResult r;
            try
            {
                if (a.Has("live"))
                    return ExecLive(vm, a.Rest, user, input, timeout, cancel, keychain);
                // Other runs of exec, and the rest of vMac-M, talk to macOS while this one waits.
                r = QgaClient.ExecShared(vm, path, args, input, timeout * 1000, cancel);
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Stopped: the command ended in macOS too.");
                return 130;
            }
            finally
            {
                keychain?.Dispose();
            }
            using (Stream o = Console.OpenStandardOutput())
                o.Write(r.Output, 0, r.Output.Length);
            using (Stream e = Console.OpenStandardError())
                e.Write(r.Errors, 0, r.Errors.Length);
            if (r.Cut)
                Console.Error.WriteLine("The command printed more than 1 GB: what came after that is left out. Have it write a file instead.");
            if (r.TimedOut)
            {
                Console.Error.WriteLine($"The command ran longer than {timeout} seconds and was stopped.");
                return 124;
            }
            return r.ExitCode;
        }

        /// <summary>exec --live: what the command prints goes to this terminal as it comes.</summary>
        static int ExecLive(Vm vm, List<string> words, string user, byte[] input, int timeout, CancellationToken cancel, SigningSession keychain)
        {
            var command = new GuestCommand { User = user, Input = input };
            if (words.Count == 1)
                command.Argv.AddRange(new[] { "/bin/sh", "-c", words[0] });
            else
            {
                if (!words[0].StartsWith("/", StringComparison.Ordinal))
                    command.Argv.Add("/usr/bin/env");
                command.Argv.AddRange(words);
            }
            if (keychain != null)
                foreach (var pair in keychain.Env)
                    command.Env[pair.Key] = pair.Value;
            using (Stream o = Console.OpenStandardOutput())
            using (Stream e = Console.OpenStandardError())
            {
                GuestResult r = GuestRun.Run(vm, command, timeout, cancel,
                    (b, n) =>
                    {
                        o.Write(b, 0, n);
                        o.Flush();
                    },
                    (b, n) =>
                    {
                        e.Write(b, 0, n);
                        e.Flush();
                    });
                if (r.TimedOut)
                {
                    Console.Error.WriteLine($"The command ran longer than {timeout} seconds and was stopped.");
                    return 124;
                }
                return r.ExitCode;
            }
        }

        static int Enter(Args a)
        {
            Vm vm = RunningVm(a);
            int port = vm.SshPort ?? throw new VMacException($"{vm.DisplayName} has no SSH from Windows yet. \"vmacmctl set {vm.Name} --ssh-port 2222\" gives it " +
                                                              "from its next start; turn on Remote Login in macOS too (System Settings > General > Sharing).");
            string ssh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", "ssh.exe");
            if (!File.Exists(ssh))
                throw new VMacException("Windows' OpenSSH client is not installed: Settings > System > Optional features > OpenSSH Client.");
            string user = a.Get("user") ?? Environment.UserName;
            var start = new ProcessStartInfo(ssh, Run.Join(new[] { "-p", port.ToString(CultureInfo.InvariantCulture), "-o", "StrictHostKeyChecking=accept-new",
                "-o", "HostKeyAlias=vmac-m-" + vm.Name, user + "@127.0.0.1" })) { UseShellExecute = false };
            using (Process p = Process.Start(start))
            {
                p.WaitForExit();
                return p.ExitCode;
            }
        }

        // -------------------------------------------------------------- snapshots

        static int Snapshot(Args a)
        {
            Vm vm = Vm.Get(a.Arg(0, "VM"));
            SnapshotInfo s = Clones.TakeSnapshot(vm, a.Get("name"), a.Get("description"));
            Console.WriteLine($"Snapshot {s.Id} ({s.Name}) of {vm.DisplayName}.");
            return 0;
        }

        static int SnapshotList(Args a)
        {
            Vm vm = Vm.Get(a.Arg(0, "VM"));
            var list = Clones.Snapshots(vm);
            if (a.Has("json"))
            {
                Output.Json(list.Select(s => new Dictionary<string, object> { ["id"] = s.Id, ["name"] = s.Name, ["description"] = s.Description, ["created"] = s.Created }).ToList());
                return 0;
            }
            if (list.Count == 0)
            {
                Console.WriteLine($"{vm.DisplayName} has no snapshots.");
                return 0;
            }
            Output.Table(new[] { "ID", "CREATED", "NAME", "DESCRIPTION" },
                list.Select(s => (IList<string>)new[] { s.Id, s.Created?.Replace('T', ' '), s.Name, s.Description }));
            return 0;
        }

        static int SnapshotSwitch(Args a)
        {
            Vm vm = Vm.Get(a.Arg(0, "VM"));
            string id = a.Get("id") ?? throw new UsageException("Name the snapshot: -i ID.");
            Clones.SwitchToSnapshot(vm, id);
            Console.WriteLine($"{vm.DisplayName} is back at snapshot {id}.");
            return 0;
        }

        static int SnapshotDelete(Args a)
        {
            Vm vm = Vm.Get(a.Arg(0, "VM"));
            string id = a.Get("id") ?? throw new UsageException("Name the snapshot: -i ID.");
            var progress = new Output.Progress();
            int merged = Clones.DeleteSnapshot(vm, id, progress.Report);
            progress.Done();
            Console.WriteLine($"Snapshot {id} of {vm.DisplayName} is deleted." +
                (merged > 0 ? $" {vm.DisplayName}'s disk merged into the snapshot's, which nothing else needed: one file fewer." :
                 vm.IsRunning ? $" {vm.DisplayName} runs: Disk cleanup merges its disk once it is shut down, where nothing else needs the snapshot's." : ""));
            return 0;
        }

        // ------------------------------------------------------ archive, backup

        static int Archive(Args a)
        {
            Vm vm = Vm.Get(a.Arg(0, "VM"));
            var progress = new Output.Progress();
            ArchiveInfo info = Archives.Archive(vm, progress.Report);
            progress.Done();
            Console.WriteLine($"{info.DisplayName} is archived: {Output.Bytes(info.ArchiveBytes)} in {info.Dir}.");
            return 0;
        }

        static int Unarchive(Args a)
        {
            string name = a.Arg(0, "archived VM");
            ArchiveInfo info = Archives.Find(name) ?? throw new VMacException($"There is no archived VM named {name}. \"vmacmctl list --archived\" lists them.");
            var progress = new Output.Progress();
            Vm vm = Archives.Unarchive(info, progress.Report);
            progress.Done();
            Console.WriteLine($"{vm.DisplayName} is a VM again: vmacmctl start {vm.Name}");
            return 0;
        }

        static void RunBackup(Vm vm, CancellationToken cancel)
        {
            var progress = new Output.Progress();
            string dir = Backups.Backup(vm, progress.Report, cancel);
            progress.Done();
            Console.WriteLine($"{vm.DisplayName} is backed up in {dir}.");
            Console.WriteLine(Backups.RunFileHistory() ? "File History backs it up now." :
                "File History is off: turn it on in Control Panel > File History to keep copies of it on another drive.");
        }

        static int Backup(Args a)
        {
            RunBackup(Vm.Get(a.Arg(0, "VM")), CtrlC());
            return 0;
        }

        static int BackupList(Args a)
        {
            string root = Backups.Root;
            var rows = new List<Dictionary<string, object>>();
            if (Directory.Exists(root))
                foreach (string dir in Directory.GetDirectories(root))
                {
                    if (a.Positional.Count > 0 && !string.Equals(Path.GetFileName(dir), a.Positional[0], StringComparison.OrdinalIgnoreCase))
                        continue;
                    string manifest = Path.Combine(dir, "disk", "manifest.json");
                    if (!File.Exists(manifest))
                        continue;
                    var m = Json.Load<BackupManifest>(manifest);
                    rows.Add(new Dictionary<string, object>
                    {
                        ["name"] = Path.GetFileName(dir), ["display"] = m.DisplayName ?? m.Name, ["saved"] = m.Saved ?? "",
                        ["diskBytes"] = m.Size, ["folder"] = dir,
                    });
                }
            if (a.Has("json"))
            {
                Output.Json(rows);
                return 0;
            }
            if (rows.Count == 0)
            {
                Console.WriteLine($"There are no backups in {root}.");
                return 0;
            }
            Output.Table(new[] { "NAME", "SAVED", "DISPLAY", "FOLDER" },
                rows.Select(r => (IList<string>)new[] { (string)r["name"], ((string)r["saved"]).Replace('T', ' '), (string)r["display"], (string)r["folder"] }));
            return 0;
        }

        static int Restore(Args a)
        {
            string which = a.Arg(0, "backup");
            string dir = Directory.Exists(which) ? Path.GetFullPath(which) : Path.Combine(Backups.Root, which);
            if (!Directory.Exists(dir))
                throw new VMacException($"There is no backup {which}. \"vmacmctl backup-list\" lists them.");
            var progress = new Output.Progress();
            Vm vm = Backups.Restore(dir, a.Get("name"), progress.Report);
            progress.Done();
            Console.WriteLine($"{vm.DisplayName} is restored as VM {vm.Name}: vmacmctl start {vm.Name}");
            return 0;
        }

        static int InstallTools(Args a)
        {
            Vm vm = RunningVm(a);
            using (var qga = new QgaClient(vm, 30000))
                GuestTools.Install(qga, s => Console.WriteLine(s));
            vm.Reload();
            vm.Settings.ToolsVersion = GuestTools.BundledVersion;
            vm.Save();
            Console.WriteLine($"vMac-M's tools {GuestTools.BundledVersion} are in {vm.DisplayName}.");
            return 0;
        }
    }
}
