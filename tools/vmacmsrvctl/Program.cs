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
using VMacM.Cli;

namespace VMacM.Vmacmsrvctl
{
    /// <summary>vmacmsrvctl: vMac-M on this PC, its service, devices and system tools.</summary>
    static class Program
    {
        static string[] argvAll;

        static int Main(string[] argv)
        {
            // An elevated start of this program writes what it says to a file its first start shows.
            int fileAt = Array.IndexOf(argv, "--output-file");
            StreamWriter file = null;
            if (fileAt >= 0 && fileAt + 1 < argv.Length)
            {
                file = new StreamWriter(argv[fileAt + 1], false, new UTF8Encoding(false)) { AutoFlush = true };
                Console.SetOut(file);
                Console.SetError(file);
                argv = argv.Where((_, i) => i != fileAt && i != fileAt + 1).ToArray();
            }
            int dataAt = Array.IndexOf(argv, "--data");
            if (dataAt >= 0 && dataAt + 1 < argv.Length)
            {
                Paths.Use(argv[dataAt + 1]);
                argv = argv.Where((_, i) => i != dataAt && i != dataAt + 1).ToArray();
            }
            argvAll = argv;
            try
            {
                return Build().Main(argv);
            }
            finally
            {
                file?.Dispose();
            }
        }

        static Cli.Program Build()
        {
            var p = new Cli.Program("vmacmsrvctl", "vMac-M on this PC: its settings, service, devices and system tools");

            p.Add("info", "[-j]", "Shows vMac-M's state on this PC.", Info).Opt("json", help: "JSON", shortName: "j");
            CheckCommand.Register(p);

            p.Add("set", "[--backup-folder FOLDER] [--start-with-windows on|off] [--coherence-menu-bar on|off|always] [--developer-tools on|off]",
                    "Changes vMac-M's settings.", Set)
                .Opt("backup-folder", ValueKind.Folder, "where backups of VMs go (vMac-M Backups in your user folder)", valueName: "FOLDER")
                .Opt("start-with-windows", ValueKind.OnOff, "the vMac-M app starts as you sign in, and starts the VMs set to user-logon")
                .Opt("coherence-menu-bar", help: "Coherence shows macOS's menu bar at the top of the screen: while a window of macOS is in front (on), all the time (always), or never (off)",
                    choices: new[] { "on", "off", "always" })
                .Opt("developer-tools", ValueKind.OnOff, "Visual Studio's extension, and Xcode in the VMs for it and vmacmctl's xcode commands");

            p.Add("disk-list", "[-j]", "Lists this PC's drives and whether a VM can have each.", DiskList).Opt("json", help: "JSON", shortName: "j");
            p.Add("smartcard-list", "[-j]", "Lists the smart card readers Windows knows.", SmartCardList).Opt("json", help: "JSON", shortName: "j");

            Command service = p.Add("service", "install|uninstall|start|stop|status",
                "vMac-M's Windows service, which starts the VMs set to start-host as Windows starts, with no window. All but status need administrator rights.",
                Service);
            service.ArgumentChoices = new[] { new[] { "install", "uninstall", "start", "stop", "status" } };
            service.Arguments = new[] { ValueKind.Choice };

            p.Add("cleanup", "[--vm VM] [--windows] [--measure] [--include IDS] [--yes]",
                    "Disk cleanup: what vMac-M leaves on Windows, and caches and logs in each running macOS. It lists what it would delete and asks first.",
                    Cleanup)
                .Opt("vm", ValueKind.Vm, "this VM's macOS alone", valueName: "VM")
                .Opt("windows", help: "Windows alone")
                .Opt("measure", help: "list what there is to delete, and delete nothing")
                .Opt("include", ValueKind.Text, "what to delete, comma-separated, beyond what it deletes by itself: trash, installers, partial, cache; or all", valueName: "IDS")
                .Opt("yes", help: "no question first", shortName: "y");

            p.Add("free-memory", "[--vm VM] [--standby]",
                    "Memory cleaner: programs on Windows give back memory they don't use, and each running macOS empties its disk cache.",
                    FreeMemory)
                .Opt("vm", ValueKind.Vm, "this VM's macOS alone", valueName: "VM")
                .Opt("standby", help: "empty Windows' standby list too (asks for administrator rights)")
                .Opt("standby-only", help: "");

            p.Add("media-tools", "[--update]", "Downloads yt-dlp and FFmpeg for media download and conversion, or their newer releases.", MediaTools)
                .Opt("update", help: "look for newer releases");

            p.Add("download", "URL [--kind video|best|audio|mp3] [--to FOLDER] [--playlist]",
                    "Downloads a video or its sound from a web page. Respect the rights of the people who made it.", DownloadMedia, ValueKind.Text)
                .Opt("kind", help: "video: MP4 that plays everywhere (the default); best: the best quality, in MKV; audio: M4A; mp3: MP3",
                    choices: new[] { "video", "best", "audio", "mp3" })
                .Opt("to", ValueKind.Folder, "the folder (Downloads)", valueName: "FOLDER")
                .Opt("playlist", help: "the whole playlist where the page has one");

            Command convert = p.Add("convert", "FILE... --to FORMAT [--out FILE]",
                    "Converts video and sound files: " + string.Join(", ", Media.Presets.Select(x => x.Id)) + ".", Convert, ValueKind.File)
                .Opt("to", help: "the format", choices: Media.Presets.Select(x => x.Id).ToArray())
                .Opt("out", ValueKind.File, "the new file (beside the old one)", valueName: "FILE");

            p.Add("setup", "[--remove] [--no-autostart]",
                    "Puts vmacmctl and vmacmsrvctl on the PATH, sets up their Tab completion and the app's shortcut. Install.cmd runs this.", SetupCommand)
                .Opt("remove", help: "takes all of it away again")
                .Opt("no-autostart", help: "the app does not start at sign-in");

            Command completion = p.Add("completion", "[powershell|clink]", "Prints the script of Tab completion for PowerShell or Clink.", Completion);
            completion.Arguments = new[] { ValueKind.Choice };
            completion.ArgumentChoices = new[] { new[] { "powershell", "clink" } };

            p.Add("usb-setup", "", "Downloads and installs usbipd-win " + Usb.UsbDevices.UsbipdVersion +
                    ", through which USB devices of this PC reach macOS. Windows asks for administrator rights.", UsbSetup);

            WslCommands.Register(p);
            RunnerCommands.Register(p);

            Command largePages = p.Add("large-pages", "[on|off]",
                "Says whether your Windows account may lock pages in memory, which large pages need: a VM with its memory in them runs faster, and " +
                "the memory stays the VM's while it runs. on gives your account the right and off takes it away: Windows asks for administrator " +
                "rights, and your next sign-in to Windows has the change.", LargePagesCommand);
            largePages.Arguments = new[] { ValueKind.Choice };
            largePages.ArgumentChoices = new[] { new[] { "on", "off" } };

            p.Add("disk-helper", "VM", "", DiskHelper, ValueKind.Vm).Hidden = true;
            p.Add("large-pages-helper", "grant|revoke ACCOUNT", "", LargePagesHelper, ValueKind.Text, ValueKind.Text).Hidden = true;
            p.Add("usb-helper", "install MSI | share BUSID | share-kept BUSID | share-apple BUSID | replug BUSID | unshare BUSID | unshare-apple BUSID | cleanup", "",
                UsbHelper, ValueKind.Text, ValueKind.Text).Hidden = true;
            return p;
        }

        /// <summary>Runs this program again with administrator rights, which Windows asks for, and shows what it said.</summary>
        static int Elevated(IEnumerable<string> args)
        {
            string output = Path.Combine(Path.GetTempPath(), "vmac-m-" + Guid.NewGuid().ToString("n") + ".txt");
            var all = args.Concat(new[] { "--output-file", output, "--data", Paths.Data }).ToList();
            var start = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName, Run.Join(all))
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            try
            {
                using (Process p = Process.Start(start))
                {
                    p.WaitForExit();
                    if (File.Exists(output))
                    {
                        Console.Write(File.ReadAllText(output));
                        File.Delete(output);
                    }
                    return p.ExitCode;
                }
            }
            catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                throw new VMacException("Nothing changed: the request for administrator rights was declined.");
            }
        }

        // -------------------------------------------------------------- info, set

        static int Info(Args a)
        {
            var vms = Vm.All(true);
            var g = Json.Load<GlobalSettings>(Paths.Settings);
            var media = Media.Versions();
            var mem = Native.Memory();
            string programsVersion = File.Exists(Path.Combine(Paths.Programs, "version.txt")) ? File.ReadAllText(Path.Combine(Paths.Programs, "version.txt")).Trim() : null;
            // The graphics adapters a VM can draw with: "vmacmctl set VM --gpu" takes one by its number or name.
            List<HostGpu> gpus = File.Exists(Paths.ReimsCtl) ? HostGpus.All() : new List<HostGpu>();
            var info = new Dictionary<string, object>
            {
                ["version"] = typeof(Program).Assembly.GetName().Version.ToString(),
                ["dataFolder"] = Paths.Data,
                ["freeBytes"] = Native.FreeSpace(Paths.Data),
                ["programs"] = programsVersion != null ? programsVersion.Substring(0, Math.Min(12, programsVersion.Length)) : "",
                ["programsInstalled"] = File.Exists(Paths.Qemu) && File.Exists(Paths.ReimsCtl),
                ["toolsForMacos"] = GuestTools.BundledVersion ?? "",
                ["vms"] = vms.Count,
                ["running"] = vms.Count(v => v.IsRunning),
                ["templates"] = Vm.Templates().Count,
                ["archived"] = Archives.All().Count,
                ["service"] = VMacM.Service.State,
                ["app"] = AppLink.TrySend(new Dictionary<string, object> { ["command"] = "ping" }, 300) != null ? "running" : "not running",
                ["startWithWindows"] = Setup.Autostart,
                ["onPath"] = Setup.OnPath,
                ["developerTools"] = DeveloperTools.On,
                ["backupFolder"] = Backups.Root,
                ["fileHistory"] = Backups.FileHistoryOn,
                ["docker"] = DockerBridge.DockerRunning,
                ["smartCardReaders"] = HostDevices.SmartCardReaders().Count,
                ["usbipd"] = Usb.UsbDevices.Usbipd ?? "",
                ["ytDlp"] = media.TryGetValue("yt-dlp", out string y) ? y : "",
                ["ffmpeg"] = media.TryGetValue("ffmpeg", out string f) ? f : "",
                ["largePages"] = LargePages.Allowed,
                ["memoryBytes"] = (long)mem.TotalPhys,
                ["availableMemoryBytes"] = (long)mem.AvailPhys,
                ["processors"] = Environment.ProcessorCount,
                ["windowsBuild"] = Installer.WindowsBuild,
                ["graphicsAdapters"] = gpus.Select(x => new Dictionary<string, object> { ["number"] = x.Number, ["name"] = x.Name, ["id"] = x.Id }).ToList(),
            };
            if (a.Has("json"))
            {
                Output.Json(info);
                return 0;
            }
            void Line(string key, object value) => Console.WriteLine((key + ":").PadRight(22) + value);
            Line("vMac-M", info["version"]);
            Line("Data folder", $"{Paths.Data} ({Output.Bytes((long)info["freeBytes"])} free)");
            Line("Programs", (bool)info["programsInstalled"] ? "installed" + (programsVersion != null ? ", " + info["programs"] : "") : "not installed: run Install.cmd");
            Line("Tools for macOS", GuestTools.BundledVersion ?? "none");
            Line("VMs", $"{info["vms"]}, {info["running"]} running; {info["templates"]} templates; {info["archived"]} archived");
            Line("Service", info["service"]);
            Line("App", $"{info["app"]}{(Setup.Autostart ? ", starts as you sign in" : "")}");
            Line("PATH", Setup.OnPath ? "vmacmctl and vmacmsrvctl are on it" : "not on it: vmacmsrvctl setup");
            Line("Developer tools", DeveloperTools.On ? "on: the extensions of Visual Studio, Visual Studio Code and the JetBrains IDEs, Xcode in the VMs"
                : "off: vmacmsrvctl set --developer-tools on");
            for (int i = 0; i < gpus.Count; i++)
                Line(i == 0 ? "Graphics adapters" : "", $"{gpus[i].Number}: {gpus[i].Name} [{gpus[i].Id}]");
            Line("Backups", Backups.Root + (Backups.FileHistoryOn ? ", kept by File History" : ", File History is off"));
            Line("Docker Desktop", DockerBridge.DockerRunning ? "running" : "not running");
            Line("Smart card readers", info["smartCardReaders"]);
            Line("USB devices", Usb.UsbDevices.Usbipd != null ? "through usbipd-win" : "usbipd-win is not installed: vmacmsrvctl usb-setup");
            Line("Media tools", media.Count == 0 ? "not downloaded: vmacmsrvctl media-tools" : $"yt-dlp {info["ytDlp"]}, FFmpeg {info["ffmpeg"]}");
            Line("Memory", $"{Output.Bytes((long)mem.TotalPhys)}, {Output.Bytes((long)mem.AvailPhys)} available");
            Line("Large pages", LargePagesState());
            Line("Processors", Environment.ProcessorCount);
            Line("Windows build", Installer.WindowsBuild);
            return 0;
        }

        static int Set(Args a)
        {
            if (a.Order.Count == 0)
                throw new UsageException("Give a setting to change. \"vmacmsrvctl help set\" lists them.");
            var g = Json.Load<GlobalSettings>(Paths.Settings);
            if (a.Has("backup-folder"))
            {
                string folder = Path.GetFullPath(a.Get("backup-folder"));
                Directory.CreateDirectory(folder);
                g.BackupFolder = string.Equals(folder, Backups.DefaultRoot, StringComparison.OrdinalIgnoreCase) ? null : folder;
                Json.Save(Paths.Settings, g);
                Backups.EnsureLibrary(folder);
                Console.WriteLine($"Backups go to {folder}. The ones in the folder before stay there.");
            }
            if (a.Get("coherence-menu-bar") is string bar)
            {
                g = Json.Load<GlobalSettings>(Paths.Settings);
                g.CoherenceMenuBarAlways = string.Equals(bar, "always", StringComparison.OrdinalIgnoreCase);
                g.CoherenceMenuBar = g.CoherenceMenuBarAlways || string.Equals(bar, "on", StringComparison.OrdinalIgnoreCase);
                Json.Save(Paths.Settings, g);
            }
            if (a.Switch("start-with-windows") is bool start)
                Setup.SetAutostart(start);
            if (a.Switch("developer-tools") is bool developer)
            {
                var notes = developer ? DeveloperTools.Enable(s => Console.WriteLine(s + "...")) : DeveloperTools.Disable(s => Console.WriteLine(s + "..."));
                foreach (string note in notes)
                    Console.WriteLine(note);
                Console.WriteLine(developer ? "vMac-M's developer tools are on." : "vMac-M's developer tools are off.");
            }
            AppLink.TrySend(new Dictionary<string, object> { ["command"] = "refresh" }, 200);
            Console.WriteLine("Changed.");
            return 0;
        }

        // ------------------------------------------------------------ devices

        static int DiskList(Args a)
        {
            var disks = HostDevices.Disks();
            var owners = Vm.All(true).SelectMany(v => v.Settings.PhysicalDisks.Select(d => (d.UniqueId, v.Name))).ToList();
            if (a.Has("json"))
            {
                Output.Json(disks.Select(d => new Dictionary<string, object>
                {
                    ["number"] = d.Number, ["id"] = d.UniqueId, ["name"] = d.Name, ["bus"] = d.Bus, ["size"] = d.Size, ["formats"] = d.Formats,
                    ["letters"] = d.Letters, ["available"] = d.DiskRefusal == null, ["refusal"] = d.DiskRefusal ?? "", ["vm"] = owners.FirstOrDefault(o => o.UniqueId == d.UniqueId).Name ?? "",
                }).ToList());
                return 0;
            }
            Output.Table(new[] { "N", "SIZE", "BUS", "NAME", "HOLDS", "FOR MACOS" }, disks.Select(d => (IList<string>)new[]
            {
                d.Number.ToString(CultureInfo.InvariantCulture), Output.Bytes(d.Size), d.Bus, d.Name, d.Holds,
                d.DiskRefusal != null ? "no: " + d.DiskRefusal : owners.FirstOrDefault(o => o.UniqueId == d.UniqueId).Name is string vm ? "VM " + vm : "yes",
            }));
            Console.WriteLine();
            Console.WriteLine("vmacmctl set VM --device-add hdd --device N gives a VM a drive: macOS sees it as an internal disk, APFS too.");
            return 0;
        }

        static int SmartCardList(Args a)
        {
            var readers = HostDevices.SmartCardReaders();
            if (a.Has("json"))
            {
                Output.Json(readers);
                return 0;
            }
            if (readers.Count == 0)
                Console.WriteLine("Windows knows no smart card reader: plug one in, or a security key such as a YubiKey.");
            foreach (string r in readers)
                Console.WriteLine(r);
            return 0;
        }

        static int Service(Args a)
        {
            string what = a.Arg(0, "action: install, uninstall, start, stop or status");
            if (what == "status")
            {
                Console.WriteLine(VMacM.Service.State);
                return 0;
            }
            if (!Native.IsElevated())
                return Elevated(new[] { "service", what });
            switch (what)
            {
                case "install":
                    VMacM.Service.Install();
                    VMacM.Service.Start();
                    Console.WriteLine("vMac-M's service is installed and runs. It starts the VMs set to start-host: vmacmctl set VM --autostart start-host");
                    break;
                case "uninstall":
                    VMacM.Service.Uninstall();
                    Console.WriteLine("vMac-M's service is removed.");
                    break;
                case "start":
                    VMacM.Service.Start();
                    Console.WriteLine("vMac-M's service runs.");
                    break;
                case "stop":
                    VMacM.Service.Stop();
                    Console.WriteLine("vMac-M's service stopped, and with it its VMs.");
                    break;
                default:
                    throw new UsageException("install, uninstall, start, stop or status.");
            }
            return 0;
        }

        // ------------------------------------------------------------ cleanup

        static readonly string[] Optional = { "trash", "installers", "partial", "cache", "code" };

        static int Cleanup(Args a)
        {
            var include = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in (a.Get("include") ?? "").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0))
            {
                if (id == "all")
                    include.UnionWith(Optional);
                else if (Optional.Contains(id, StringComparer.OrdinalIgnoreCase) || id == "bases" || id == "rollback" || id == "jobs" || id == "logs" || id == "caches" || id == "xcode" || id == "snapshots")
                    include.Add(id);
                else
                    throw new UsageException($"there is nothing named {id}. These are: {string.Join(", ", Optional)}, all.");
            }
            var parts = new List<(string where, Vm vm, List<CleanupItem> items)>();
            Vm only = a.Has("vm") ? Vm.Get(a.Get("vm")) : null;
            if (only == null)
                parts.Add(("Windows", null, VMacM.Cleanup.MeasureHost()));
            if (!a.Has("windows"))
            {
                foreach (Vm vm in only != null ? new List<Vm> { only } : Vm.All().Where(v => v.IsRunning).ToList())
                {
                    if (!vm.IsRunning)
                        throw new VMacException($"{vm.DisplayName} is not running: disk cleanup reaches into a running macOS.");
                    Console.WriteLine($"Measuring in {vm.DisplayName}...");
                    parts.Add((vm.DisplayName, vm, VMacM.Cleanup.MeasureGuest(vm)));
                }
            }
            long total = 0;
            foreach (var (where, _, items) in parts)
            {
                Console.WriteLine();
                Console.WriteLine(where);
                foreach (CleanupItem item in items)
                {
                    bool chosen = item.Recommended || include.Contains(item.Id);
                    if (chosen && item.Bytes > 0)
                        total += item.Bytes;
                    Console.WriteLine($"  [{(chosen ? "x" : " ")}] {item.Id,-11} {Output.Bytes(item.Bytes),9}  {item.Title}: {item.Detail}");
                }
            }
            Console.WriteLine();
            if (a.Has("measure"))
            {
                Console.WriteLine($"Disk cleanup would free about {Output.Bytes(total)}. --include adds what is not marked.");
                return 0;
            }
            if (!a.Has("yes") && !Confirm($"Delete what is marked, about {Output.Bytes(total)}?"))
            {
                Console.WriteLine("Nothing was deleted.");
                return 1;
            }
            long freed = 0;
            foreach (var (where, vm, items) in parts)
            {
                var ids = items.Where(i => i.Recommended || include.Contains(i.Id)).Select(i => i.Id).ToList();
                if (ids.Count == 0)
                    continue;
                var progress = new Output.Progress();
                long f = vm == null ? VMacM.Cleanup.CleanHost(ids, progress.Report) : VMacM.Cleanup.CleanGuest(vm, ids);
                progress.Done();
                Console.WriteLine($"{where}: {Output.Bytes(f)} freed");
                freed += f;
            }
            Console.WriteLine($"Disk cleanup freed {Output.Bytes(freed)}. What macOS freed, its disk gives back to Windows as macOS passes it on.");
            return 0;
        }

        static bool Confirm(string question)
        {
            if (Wsl.InputRedirected)
                throw new VMacException(question + " Add --yes to confirm.");
            Console.Write(question + " [y/N] ");
            string answer = Console.ReadLine()?.Trim().ToLowerInvariant();
            return answer == "y" || answer == "yes";
        }

        static int FreeMemory(Args a)
        {
            if (a.Has("standby-only"))
                return MemoryCleaner.EmptyStandbyList() ? 0 : 1;
            Vm only = a.Has("vm") ? Vm.Get(a.Get("vm")) : null;
            var result = only == null ? MemoryCleaner.CleanHost(false) : new MemoryResult();
            if (only == null)
                Console.WriteLine($"Windows: programs gave back {Output.Bytes(result.WorkingSetsTrimmed)} of memory they did not use.");
            if (a.Has("standby") && only == null)
            {
                bool ok = Native.IsElevated() ? MemoryCleaner.EmptyStandbyList() : Elevated(new[] { "free-memory", "--standby-only" }) == 0;
                Console.WriteLine(ok ? "Windows: the standby list is empty." : "Windows: the standby list stays: it needs administrator rights.");
            }
            foreach (Vm vm in only != null ? new List<Vm> { only } : Vm.All().Where(v => v.IsRunning).ToList())
            {
                if (!vm.IsRunning)
                    throw new VMacException($"{vm.DisplayName} is not running.");
                var r = new MemoryResult();
                MemoryCleaner.CleanGuest(vm, r);
                Console.WriteLine($"{vm.DisplayName}: macOS has {Output.Bytes(r.GuestFreeAfter)} of free memory, {Output.Bytes(Math.Max(0, r.GuestFreeAfter - r.GuestFreeBefore))} more than before.");
            }
            var mem = Native.Memory();
            Console.WriteLine($"Windows has {Output.Bytes((long)mem.AvailPhys)} of memory available.");
            return 0;
        }

        // -------------------------------------------------------------- media

        static CancellationToken CtrlC()
        {
            var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (s, e) =>
            {
                if (cts.IsCancellationRequested)
                    return;
                e.Cancel = true;
                cts.Cancel();
            };
            return cts.Token;
        }

        static void NeedMediaTools(CancellationToken cancel)
        {
            if (Media.HasTools)
                return;
            Console.WriteLine("vMac-M downloads yt-dlp (Unlicense) and FFmpeg (GPL) from their releases on GitHub first.");
            var progress = new Output.Progress();
            Media.InstallTools(false, progress.Report, cancel);
            progress.Done();
        }

        static int MediaTools(Args a)
        {
            CancellationToken cancel = CtrlC();
            var progress = new Output.Progress();
            bool changed = Media.InstallTools(a.Has("update"), progress.Report, cancel);
            progress.Done();
            var v = Media.Versions();
            Console.WriteLine($"{(changed ? "Downloaded" : "Current")}: yt-dlp {v["yt-dlp"]}, FFmpeg {v["ffmpeg"]}, in {Media.ToolsFolder}.");
            return 0;
        }

        static int DownloadMedia(Args a)
        {
            string url = a.Arg(0, "web page");
            CancellationToken cancel = CtrlC();
            NeedMediaTools(cancel);
            string kind = a.Get("kind") ?? "video";
            var k = kind == "best" ? MediaKind.BestVideo : kind == "audio" ? MediaKind.Audio : kind == "mp3" ? MediaKind.Mp3 : MediaKind.Video;
            string folder = Path.GetFullPath(a.Get("to") ?? Native.DownloadsFolder());
            var progress = new Output.Progress();
            var files = Media.DownloadMedia(url, folder, k, a.Has("playlist"), progress.Report, cancel);
            progress.Done();
            foreach (string f in files)
                Console.WriteLine(f);
            return 0;
        }

        static int Convert(Args a)
        {
            if (a.Positional.Count == 0)
                throw new UsageException("Name the file to convert.");
            string to = a.Get("to") ?? throw new UsageException("Name the format: --to " + string.Join("|", Media.Presets.Select(x => x.Id)) + ".");
            if (a.Has("out") && a.Positional.Count > 1)
                throw new UsageException("--out goes with one file.");
            CancellationToken cancel = CtrlC();
            NeedMediaTools(cancel);
            int failed = 0;
            foreach (string input in a.Positional)
            {
                var progress = new Output.Progress();
                try
                {
                    string output = Media.Convert(input, to, a.Get("out"), (text, percent) => progress.Report(Path.GetFileName(input), percent), cancel);
                    progress.Done();
                    Console.WriteLine(output);
                }
                catch (VMacException e)
                {
                    progress.Done();
                    Console.Error.WriteLine($"{input}: {e.Message}");
                    failed++;
                }
            }
            return failed == 0 ? 0 : 1;
        }

        // ------------------------------------------------------- setup, helper

        static int SetupCommand(Args a)
        {
            if (a.Has("remove"))
            {
                foreach (string note in VMacM.Setup.Uninstall())
                    Console.WriteLine(note);
                Console.WriteLine("vmacmctl and vmacmsrvctl are off the PATH, their Tab completion and the app's shortcut are gone.");
                return 0;
            }
            foreach (string note in VMacM.Setup.Install(!a.Has("no-autostart"), s => Console.WriteLine(s + "...")))
                Console.WriteLine(note);
            Console.WriteLine("vmacmctl and vmacmsrvctl are on the PATH of new terminals, with Tab completion.");
            return 0;
        }

        static int Completion(Args a)
        {
            string which = a.Positional.Count > 0 ? a.Positional[0] : "powershell";
            Console.Write(which == "clink" ? VMacM.Setup.ClinkCompletion() : VMacM.Setup.PowerShellCompletion());
            return 0;
        }

        static int DiskHelper(Args a) => HostDevices.RunHelper(a.Arg(0, "VM"));

        /// <summary>What "info" and "large-pages" say of this account and large pages.</summary>
        static string LargePagesState()
        {
            if (LargePages.Allowed)
                return "this account may lock pages in memory: VMs take their memory in large pages";
            return LargePages.AtNextSignIn
                ? "this account has the right to lock pages in memory from its next sign-in to Windows"
                : "this account may not lock pages in memory: vmacmsrvctl large-pages on";
        }

        static int LargePagesCommand(Args a)
        {
            if (a.Positional.Count == 0)
            {
                Console.WriteLine("Large pages: " + LargePagesState() + ".");
                foreach (Vm vm in Vm.All(true).Where(v => v.IsRunning))
                {
                    long bytes = vm.Pid is int pid ? LargePages.InUse(pid) : 0;
                    Console.WriteLine($"{vm.DisplayName}: " + (bytes > 0 ? $"{Output.Bytes(bytes)} in large pages"
                        : bytes < 0 ? "runs in another account, which Windows does not let this one look at"
                        : !vm.Settings.LargePages ? "large pages are off for it (vmacmctl set VM --large-pages on)"
                        : "none of its memory is in large pages: they are taken as a VM starts"));
                }
                return 0;
            }
            bool on = a.Positional[0] == "on";
            if (on && LargePages.Allowed)
            {
                Console.WriteLine("This account may lock pages in memory already: VMs take their memory in large pages.");
                return 0;
            }
            if (on && LargePages.AtNextSignIn)
            {
                Console.WriteLine("This account has the right already, from its next sign-in to Windows: sign out and in again.");
                return 0;
            }
            if (!on && !LargePages.Allowed && LargePages.Granted() == false)
            {
                Console.WriteLine("This account has no right to lock pages in memory.");
                return 0;
            }
            LargePages.Set(on);
            var g = Json.Load<GlobalSettings>(Paths.Settings);
            g.LargePagesGivenTo = on ? LargePages.CurrentAccount() : null;
            Json.Save(Paths.Settings, g);
            Console.WriteLine(on
                ? "Your account may lock pages in memory from its next sign-in to Windows. Sign out and in again: the VMs you start after that take " +
                  "their memory in large pages, where the PC has as much memory free."
                : "Your account may no longer lock pages in memory from its next sign-in to Windows. VMs that run keep their large pages until they stop.");
            return 0;
        }

        /// <summary>The part of "large-pages" that needs administrator rights; LargePages.Set runs it through Elevation.Srvctl.</summary>
        static int LargePagesHelper(Args a)
        {
            string what = a.Arg(0, "grant or revoke");
            string account = a.Arg(1, "ACCOUNT");
            if (!Native.IsElevated())
                return Elevated(new[] { "large-pages-helper", what, account });
            if (what != "grant" && what != "revoke")
                throw new UsageException("grant or revoke.");
            LargePages.Set(what == "grant", account);
            return 0;
        }

        static int UsbSetup(Args a)
        {
            if (Usb.UsbDevices.Usbipd != null)
            {
                Console.WriteLine("usbipd-win is installed: " + Usb.UsbDevices.Usbipd);
                return 0;
            }
            Usb.UsbDevices.Install(s => Console.WriteLine(s + "..."));
            Console.WriteLine("usbipd-win is installed. vmacmctl usb-list lists the USB devices a VM can have.");
            return 0;
        }

        /// <summary>The parts of USB devices that need administrator rights; the others run this through Elevation.Srvctl.</summary>
        static int UsbHelper(Args a)
        {
            string what = a.Arg(0, "install, share or unshare");
            string value = what == "cleanup" ? null : a.Arg(1, what == "install" ? "MSI" : "BUSID");
            if (!Native.IsElevated())
                return Elevated(value == null ? new[] { "usb-helper", what } : new[] { "usb-helper", what, value });
            switch (what)
            {
                case "cleanup":
                    Usb.OldIphoneTool.Recover();
                    break;
                case "install":
                    Usb.UsbDevices.InstallElevated(value);
                    break;
                case "share":
                    Usb.UsbDevices.ShareElevated(value);
                    break;
                case "share-kept":
                    Usb.UsbDevices.ShareKeptElevated(value);
                    break;
                case "share-apple":
                    Usb.AppleUsb.ShareElevated(value);
                    break;
                case "replug":
                    Usb.UsbDevices.ReplugElevated(value);
                    break;
                case "unshare":
                    Usb.UsbDevices.UnshareElevated(value);
                    break;
                case "unshare-apple":
                    Usb.AppleUsb.UnshareElevated(value);
                    break;
                default:
                    throw new UsageException("install, share, share-kept, share-apple, replug, unshare, unshare-apple or cleanup.");
            }
            return 0;
        }
    }
}
