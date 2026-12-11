// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace VMacMSetup
{
    /// <summary>What a run of Setup is to do: the answers of the wizard's pages, or of the command line.</summary>
    sealed class Choices
    {
        /// <summary>vMac-M's folder, with Install.cmd and dist.</summary>
        public string Root;
        /// <summary>The data folder: the programs, macOS and the VMs.</summary>
        public string Data;
        /// <summary>The single download: its files go into the root first.</summary>
        public Payload Payload;
        /// <summary>vMac-M is installed there already: Setup brings it up to date.</summary>
        public bool Update;
        /// <summary>Change nothing in Windows.</summary>
        public bool Portable;
        public bool Autostart = true;
        public bool DeveloperTools;
        /// <summary>Install macOS in a VM, unless the VM is there and ready.</summary>
        public bool Vm = true;
        /// <summary>The VM is one whose installation an earlier run began and did not finish.</summary>
        public bool Resumes;
        public string Name = "macos";
        /// <summary>An IPSW file, or "latest"; null: the download of the version vMac-M was tested with.</summary>
        public string Ipsw;
        /// <summary>0: what suits this PC, which vMac-M's tools decide.</summary>
        public int Cpus, MemoryGiB, DiskGiB;
        public string Resolution;
        public bool Shortcuts = true;
        public bool StartMacos = true;

        public Folders Folders => new Folders(Root, Data);

        public VmRequest Request() => new VmRequest
        {
            Root = Root, Data = Data, Name = Name, Ipsw = Ipsw, Cpus = Cpus, MemoryGiB = MemoryGiB, DiskGiB = DiskGiB,
            Resolution = Resolution, Shortcuts = Shortcuts && !Portable,
        };
    }

    /// <summary>The steps of an installation and of a removal, in the order they run.</summary>
    enum StepId
    {
        Files, Check, Programs, Tools, Windows, DeveloperTools, Download, Macos, FirstStart,
        RemoveCheck, RemoveDeveloperTools, RemoveService, RemoveWindows, RemoveApp, RemovePrograms, RemoveVms, RemoveEntry, RemoveFiles,
    }

    enum StepState { Pending, Running, Done, Failed }

    /// <summary>Where a run tells what it does: the Installing page, the console of a run without a window, or a test.</summary>
    interface IReport
    {
        /// <summary>A step starts, ends or fails. @note says more of an end, as "current" where there was nothing to do.</summary>
        void Step(StepId step, StepState state, string note);
        /// <summary>A line for the details and the log.</summary>
        void Line(string text);
        /// <summary>The state of the running step; @percent is -1 where it has no measure.</summary>
        void Progress(string text, double percent);
    }

    /// <summary>What a run did.</summary>
    sealed class Outcome
    {
        public bool ProgramsUnpacked, ToolsUnpacked;
        /// <summary>The app ran from the tools' folder, and quit for the update.</summary>
        public bool AppWasRunning;
        /// <summary>Whether macOS was installed in this run, was there already, or was not asked for.</summary>
        public VmFound Vm = VmFound.None;
        public bool VmInstalled, MacosStarted;
        public VmResult VmFacts;
        /// <summary>VMs whose installation is not finished, beside the one of this run.</summary>
        public List<string> Unfinished = new List<string>();
    }

    static class Steps
    {
        public static string Title(StepId step)
        {
            switch (step)
            {
                case StepId.Files: return "Unpacking vMac-M's files";
                case StepId.Check: return "Checking this PC";
                case StepId.Programs: return "Unpacking the programs";
                case StepId.Tools: return "Unpacking vMac-M's tools";
                case StepId.Windows: return "Setting up Windows";
                case StepId.DeveloperTools: return "Setting up the developer tools";
                case StepId.Download: return "Downloading macOS";
                case StepId.Macos: return "Installing macOS";
                case StepId.FirstStart: return "Starting macOS for the first time";
                case StepId.RemoveCheck: return "Checking what runs";
                case StepId.RemoveDeveloperTools: return "Turning the developer tools off";
                case StepId.RemoveService: return "Removing vMac-M's Windows service";
                case StepId.RemoveWindows: return "Taking vMac-M out of Windows";
                case StepId.RemoveApp: return "Quitting vMac-M";
                case StepId.RemovePrograms: return "Deleting the programs";
                case StepId.RemoveVms: return "Deleting the VMs and the downloads of macOS";
                case StepId.RemoveEntry: return "Removing vMac-M from Installed apps";
                case StepId.RemoveFiles: return "Deleting vMac-M's files";
                default: return step.ToString();
            }
        }

        /// <summary>
        /// The steps of an installation or an update, for what was chosen. @vm says what is there of the VM
        /// already, @downloaded whether macOS is: a step with nothing left to do is not listed.
        /// </summary>
        public static List<StepId> Plan(Choices c, VmFound vm, bool downloaded)
        {
            var steps = new List<StepId>();
            if (c.Payload != null)
                steps.Add(StepId.Files);
            steps.Add(StepId.Check);
            steps.Add(StepId.Programs);
            steps.Add(StepId.Tools);
            if (!c.Portable)
            {
                steps.Add(StepId.Windows);
                if (c.DeveloperTools)
                    steps.Add(StepId.DeveloperTools);
            }
            if (c.Vm && vm != VmFound.Ready)
            {
                if (vm == VmFound.None)
                {
                    // An IPSW file needs no download; "latest" is reims-ctl's own download, a part of its installation.
                    if (c.Ipsw == null && !downloaded)
                        steps.Add(StepId.Download);
                    steps.Add(StepId.Macos);
                }
                steps.Add(StepId.FirstStart);
            }
            return steps;
        }
    }

    /// <summary>
    /// The installation, step for step as scripts\install.ps1 does it: Test-Computer, the programs, vMac-M's
    /// tools, root.txt, "vmacmsrvctl setup", the developer tools, the list of VMs, and macOS.
    /// </summary>
    sealed class Installation
    {
        readonly Choices c;
        readonly Folders site;
        readonly Machine machine;
        readonly WindowsSteps windows;
        readonly IVmInstaller vms;
        readonly PcFacts pc;
        readonly IReport report;
        CancellationToken cancel;

        public Installation(Choices choices, PcFacts pc, Machine machine, WindowsSteps windows, IVmInstaller vms, IReport report)
        {
            c = choices;
            site = choices.Folders;
            this.pc = pc;
            this.machine = machine;
            this.windows = windows;
            this.vms = vms;
            this.report = report;
        }

        public const string Stopped = "Setup stopped. Run it again: it goes on where it stopped.";

        public Outcome Run(CancellationToken cancellation = default)
        {
            cancel = cancellation;
            try
            {
                return RunSteps();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new SetupException($"Windows did not let Setup write into {site.Data}: {e.Message}", e);
            }
        }

        Outcome RunSteps()
        {
            var o = new Outcome();

            if (c.Payload != null)
                Do(StepId.Files, () =>
                {
                    report.Line($"Unpacking vMac-M's files into {site.Root}");
                    c.Payload.Unpack(site.Root, (done, total) => report.Progress(Steps.Title(StepId.Files), Percent(done, total)), cancel);
                    return null;
                });

            Do(StepId.Check, () =>
            {
                report.Line("Checking this PC");
                string reason = PcCheck.Stopper(pc);
                if (reason != null)
                    throw new PcException(reason);
                Pointer();
                return null;
            });
            // A run that is stopped from here on goes on with the same VM and hardware: the wizard of an update asks for neither.
            if (c.Vm && site.FindVm(c.Name) != VmFound.Ready)
                Answers.Save(site, c);

            Do(StepId.Programs, () => Programs(o));
            Do(StepId.Tools, () => Tools(o));
            File.WriteAllText(Path.Combine(site.Data, "root.txt"), site.Root);
            // A portable installation says so, for its updates and its removal. An update changes nothing about it.
            if (!c.Update)
            {
                if (c.Portable)
                    File.WriteAllText(site.PortableMarker, "Setup changed nothing in Windows for this installation, and keeps it so.");
                else if (File.Exists(site.PortableMarker))
                    File.Delete(site.PortableMarker);
            }

            if (!c.Portable)
            {
                Do(StepId.Windows, () =>
                {
                    // vmacmctl and vmacmsrvctl in every terminal, with Tab completion; the app in the Start menu and at sign-in
                    report.Line("Setting up Windows: vMac-M in the Start menu, vmacmctl and vmacmsrvctl in every terminal");
                    if (windows.SetUp(site.Bin, c.Autostart, report.Line) != 0)
                        throw new SetupException("vMac-M could not set itself up. The reason is above.");
                    long size = FileTools.Size(site.Programs) + FileTools.Size(site.Bin) + (site.MadeBySetup ? FileTools.Size(site.Dist) : 0);
                    windows.WriteEntry(UninstallEntry.For(site, size));
                    return null;
                });
                if (c.DeveloperTools)
                    Do(StepId.DeveloperTools, () =>
                    {
                        report.Line("Setting up the developer tools");
                        if (windows.DeveloperTools(site.Bin, true, report.Line) != 0)
                            throw new SetupException("vMac-M could not set up its developer tools. The reason is above.");
                        return null;
                    });
            }
            site.UpdateVmList();

            string start = c.Portable || !c.Shortcuts ? "in vMac-M's Control Center" : "with the new shortcut on your desktop, or in vMac-M's Control Center";
            o.Unfinished = site.VmNames().Where(v => !v.Value && !(c.Vm && string.Equals(v.Key, c.Name, StringComparison.OrdinalIgnoreCase))).Select(v => v.Key).ToList();
            if (!c.Vm)
            {
                report.Line(c.Update && site.VmNames().Any(v => v.Value) ? "macOS is installed and has the current programs." : "vMac-M's programs are installed.");
                Answers.Delete(site);
                // The app that quit for the update comes back as it was; after an update of the tools it starts, as Install.cmd starts it.
                if (o.ToolsUnpacked && (o.AppWasRunning || (c.Update && !c.Portable)))
                    machine.Start(site.AppExe, "--tray");
                return o;
            }
            if (site.FindVm(c.Name) == VmFound.Ready)
            {
                o.Vm = VmFound.Ready;
                report.Line("macOS is installed and has the current programs.");
                Answers.Delete(site);
                if (o.ToolsUnpacked && (!c.Portable || o.AppWasRunning))
                    machine.Start(site.AppExe, "--tray");
                return o;
            }

            report.Line("Installing macOS");
            o.VmFacts = InstallMacos();
            o.Vm = VmFound.Ready;
            o.VmInstalled = true;
            Answers.Delete(site);
            if (c.StartMacos)
            {
                machine.Start(site.AppExe, "start", c.Name);
                o.MacosStarted = true;
                report.Line($"macOS starts in its own window. Later, start it {start}.");
            }
            else
            {
                report.Line($"Start it {start}.");
                if (o.ToolsUnpacked && o.AppWasRunning)
                    machine.Start(site.AppExe, "--tray");
            }
            return o;
        }

        /// <summary>Runs a step; what it returns is the note of its end.</summary>
        void Do(StepId step, Func<string> work)
        {
            cancel.ThrowIfCancellationRequested();
            report.Step(step, StepState.Running, null);
            string note;
            try
            {
                note = work();
            }
            catch (OperationCanceledException)
            {
                // Stopped, not failed: the next run does the step.
                report.Step(step, StepState.Pending, null);
                throw;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                report.Step(step, StepState.Failed, null);
                throw new SetupException($"{Steps.Title(step)} did not work: {e.Message}", e);
            }
            catch
            {
                report.Step(step, StepState.Failed, null);
                throw;
            }
            report.Step(step, StepState.Done, note);
        }

        static double Percent(long done, long total) => total > 0 ? done * 100.0 / total : -1;

        /// <summary>data.txt in vMac-M's folder names the data folder where that is not its own data folder, as install.ps1 writes it.</summary>
        void Pointer()
        {
            Directory.CreateDirectory(site.Data);
            if (!Words.SamePath(site.Data, Path.Combine(site.Root, "data")))
            {
                if (!File.Exists(site.Pointer) || !Words.SamePath(File.ReadAllText(site.Pointer).Trim(), site.Data))
                {
                    File.WriteAllText(site.Pointer, site.Data);
                    report.Line($"macOS goes to {site.Data}.");
                }
            }
            else if (File.Exists(site.Pointer))
                File.Delete(site.Pointer);
        }

        /// <summary>Install-Programs: unpacks the programs if they aren't there yet or a newer version came.</summary>
        string Programs(Outcome o)
        {
            string zip = Path.Combine(site.Dist, "programs.zip");
            string expected = Package.Test(zip, Path.Combine(site.Programs, "version.txt"), cancel);
            if (expected == null)
            {
                report.Line("The programs are current.");
                return "current";
            }
            if (machine.Running(site.Programs, false, "qemu-system-aarch64").Count > 0)
                throw new SetupException("macOS is running. Shut it down first.");
            report.Line("Unpacking the programs: QEMU, Reims and Ambrosia");
            Package.Expand(zip, site.Programs, (done, total) => report.Progress(Steps.Title(StepId.Programs), Percent(done, total)), cancel);
            string ambrosia = Path.Combine(site.Data, "ambrosia");
            Directory.CreateDirectory(ambrosia);
            Directory.CreateDirectory(site.Installers);
            // The firmware of these programs, in place of any other build's.
            foreach (string old in Directory.GetFiles(ambrosia, "ambrosia-*.bin"))
                File.Delete(old);
            foreach (string firmware in Directory.GetFiles(site.Programs, "ambrosia-*.bin"))
                File.Copy(firmware, Path.Combine(ambrosia, Path.GetFileName(firmware)), true);
            File.WriteAllText(Path.Combine(site.Programs, "version.txt"), expected);
            o.ProgramsUnpacked = true;
            return null;
        }

        /// <summary>Install-Tools: vMac-M's programs for Windows (the Control Center, vmacmctl, vmacmsrvctl, the service) and its tools for macOS.</summary>
        string Tools(Outcome o)
        {
            string zip = Path.Combine(site.Dist, "tools.zip");
            string expected = Package.Test(zip, Path.Combine(site.Bin, "version.txt"), cancel);
            if (expected == null)
            {
                report.Line("vMac-M's tools are current.");
                return "current";
            }
            // The service of these tools; one that another vMac-M on this PC installed runs from that one's folder and stays out of this.
            string service = machine.ServiceState(), serviceFile = machine.ServiceFile();
            if (service != null && service != "Stopped" && (serviceFile == null || Words.Inside(serviceFile, site.Bin)))
                throw new SetupException("vMac-M's service runs. Stop it first, in a terminal you opened as administrator: vmacmsrvctl service stop");
            // Programs of data\bin that the update would have to stop (Visual Studio's language server, a terminal's command)
            // are named before anything stops: the app and its USB devices' bridges go and come back on their own.
            var busy = machine.Running(site.Bin, true, "vmacmctl", "vmacmsrvctl", "vMacService")
                .Where(p => !Regex.IsMatch(p.CommandLine ?? "", @"\susb-bridge\s")).ToList();
            if (busy.Count > 0)
                throw new SetupException(StillRun(busy));
            // The app runs from data\bin: it quits, and starts again after the update. VMs run on.
            var apps = machine.Running(site.Bin, false, "vMac-M");
            if (apps.Count > 0)
            {
                report.Line("vMac-M quits for the update, and comes back after it.");
                machine.QuitApp();
                foreach (RunningProgram app in apps)
                    if (!machine.WaitForExit(app.Id, 15000))
                        machine.Kill(app.Id);
            }
            // USB devices in VMs pass through programs of data\bin: they go back to Windows first. The app gives running VMs
            // the devices they take at their start again, once it runs anew.
            if (machine.Running(site.Bin, false, "vmacmctl").Count > 0)
            {
                machine.Run(Path.Combine(site.Bin, "vmacmctl.exe"), new[] { "usb-release" }, null);
                machine.Pause(500);
            }
            busy = machine.Running(site.Bin, false, "vmacmctl", "vmacmsrvctl", "vMacService");
            if (busy.Count > 0)
            {
                // One started meanwhile: the app comes back as it was, and the update waits for another run.
                if (apps.Count > 0)
                    machine.Start(site.AppExe, "--tray");
                throw new SetupException(StillRun(busy));
            }
            report.Line("Unpacking vMac-M's tools: the Control Center, vmacmctl, vmacmsrvctl and the tools for macOS");
            Package.Expand(zip, site.Bin, (done, total) => report.Progress(Steps.Title(StepId.Tools), Percent(done, total)), cancel);
            File.WriteAllText(Path.Combine(site.Bin, "version.txt"), expected);
            o.ToolsUnpacked = true;
            o.AppWasRunning = apps.Count > 0;
            return null;
        }

        /// <summary>The message of install.ps1 for programs an update would have to stop; Setup names itself in it.</summary>
        public static string StillRun(IEnumerable<RunningProgram> busy) =>
            "Programs of vMac-M still run: " + string.Join(", ", busy.Select(p => $"{p.Name} ({p.Id})")) + ". " +
            "Close Visual Studio and the terminals that use vmacmctl, or wait until they are done, then run Setup again.";

        /// <summary>
        /// macOS in the VM, through vMac-M's own library. What it reports tells which of the three steps it is at:
        /// the download, the installation, or the first start with the settings that follow it.
        /// </summary>
        VmResult InstallMacos()
        {
            var planned = Steps.Plan(c, site.FindVm(c.Name), site.Downloaded).Where(s => s >= StepId.Download && s <= StepId.FirstStart).ToList();
            StepId now = planned.Count > 0 ? planned[0] : StepId.Macos;
            string lastLine = null;
            report.Line($"vMac-M's tools {vms.Tools(site)} install it, as this command does: {c.Request().CommandLine()}");
            cancel.ThrowIfCancellationRequested();
            report.Step(now, StepState.Running, null);
            try
            {
                VmResult result = vms.Install(c.Request(), (text, percent) =>
                {
                    StepId at = StepOf(text, now);
                    if (at > now)
                    {
                        for (StepId s = now; s < at; s++)
                            report.Step(s, StepState.Done, null);
                        now = at;
                        report.Step(now, StepState.Running, null);
                    }
                    // A step that counts its minutes says so in one line of the details, not in one for each count.
                    string line = Regex.Replace(text ?? "", @" \(\d+:\d\d minutes\)$", "");
                    if (line != lastLine)
                    {
                        lastLine = line;
                        report.Line(line);
                    }
                    report.Progress(text, percent);
                }, cancel);
                for (StepId s = now; s <= StepId.FirstStart; s++)
                    report.Step(s, StepState.Done, null);
                return result;
            }
            catch (OperationCanceledException)
            {
                report.Step(now, StepState.Pending, null);
                throw;
            }
            catch
            {
                report.Step(now, StepState.Failed, null);
                throw;
            }
        }

        /// <summary>The step a line of the installer belongs to. It never goes back to an earlier one.</summary>
        public static StepId StepOf(string text, StepId now)
        {
            text = text ?? "";
            StepId at;
            if (text.StartsWith("Downloading macOS", StringComparison.Ordinal) || text.StartsWith("Checking the download", StringComparison.Ordinal))
                at = StepId.Download;
            else if (text.StartsWith("Starting macOS for the first time", StringComparison.Ordinal) || text.StartsWith("macOS prepares its disk", StringComparison.Ordinal) ||
                     text.StartsWith("Changing the settings", StringComparison.Ordinal) || text.StartsWith("macOS shuts down", StringComparison.Ordinal) ||
                     text.StartsWith("macOS is ready", StringComparison.Ordinal))
                at = StepId.FirstStart;
            else if (text.StartsWith("Checking this PC", StringComparison.Ordinal))
                at = now;
            else
                at = StepId.Macos;
            return at > now ? at : now;
        }
    }
}
