// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace VMacMSetup
{
    /// <summary>What there is to remove of an installation: Setup lists it before it removes anything.</summary>
    sealed class RemovalFacts
    {
        public Folders Folders;
        /// <summary>Setup changed nothing in Windows for it.</summary>
        public bool Portable;
        /// <summary>/portable on the command line: the removal touches nothing in Windows, whatever leads to this installation there.</summary>
        public bool LeaveWindows;
        /// <summary>Installed apps lists this installation.</summary>
        public bool Entry;
        /// <summary>The developer tools are on, and are the ones of this installation: Visual Studio has its extension.</summary>
        public bool DeveloperTools;
        /// <summary>vMac-M's Windows service is installed, with its program in this installation.</summary>
        public bool Service;
        /// <summary>
        /// The tools of this installation are on the PATH, in the Start menu or start at sign-in: "vmacmsrvctl
        /// setup --remove" has something to take back. A portable installation gets there only where someone
        /// ran "vmacmsrvctl setup" in it later.
        /// </summary>
        public bool InWindows;
        /// <summary>vMac-M installed usbipd-win for USB devices: it stays, and Setup says so.</summary>
        public bool Usbipd;
        /// <summary>The backup folder, where the person set another than vMac-M Backups in the user folder; else null.</summary>
        public string BackupFolder;
        public List<string> Vms = new List<string>();
        public long ProgramBytes, VmBytes, FileBytes;
        /// <summary>The single download put vMac-M's files into the root: the removal deletes them too.</summary>
        public bool MadeBySetup;

        /// <summary>
        /// Looks at what there is. What the removal takes out of Windows is what leads to this installation: the
        /// commands that do it would take any other vMac-M of this person out as well. With @leaveWindows
        /// (/portable on the command line), the removal touches nothing in Windows whatever it finds there.
        /// </summary>
        public static RemovalFacts Read(Folders site, Machine machine, WindowsSteps windows, bool leaveWindows)
        {
            var f = new RemovalFacts { Folders = site, Portable = leaveWindows || site.Portable, LeaveWindows = leaveWindows, MadeBySetup = site.MadeBySetup };
            string settings = "";
            try
            {
                string file = Path.Combine(site.Data, Folders.SettingsName);
                if (File.Exists(file))
                    settings = File.ReadAllText(file);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // Settings Setup cannot read count as the usual ones.
            }
            f.Usbipd = Regex.IsMatch(settings, "\"UsbipdByVMacM\"\\s*:\\s*true");
            Match backup = Regex.Match(settings, "\"BackupFolder\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)+)\"");
            if (backup.Success)
                f.BackupFolder = Regex.Unescape(backup.Groups[1].Value);
            if (!leaveWindows)
            {
                f.DeveloperTools = Regex.IsMatch(settings, "\"DeveloperTools\"\\s*:\\s*true") && windows.DeveloperToolsOf(site.Bin);
                string service = machine.ServiceFile();
                f.Service = service != null && Words.Inside(service, site.Bin);
                f.InWindows = windows.IsSetUp(site.Bin);
                f.Entry = windows.InstalledRoot is string listed && Words.SamePath(listed, site.Root);
            }
            f.Vms = site.VmNames().Select(v => v.Key).ToList();
            f.HasVmData = f.VmDataLeft();
            foreach (string name in Folders.ProgramNames)
                f.ProgramBytes += FileTools.Size(Path.Combine(site.Data, name));
            foreach (string name in Folders.VmFolders)
                f.VmBytes += FileTools.Size(Path.Combine(site.Data, name));
            if (f.MadeBySetup)
                foreach (string file in File.ReadAllLines(site.FileList))
                    f.FileBytes += FileTools.Size(Path.Combine(site.Root, file));
            return f;
        }

        /// <summary>Whether there was a VM, a template, an archive or a download of macOS to keep or delete, as Setup looked.</summary>
        public bool HasVmData;

        /// <summary>The same, as it is now.</summary>
        public bool VmDataLeft() => Folders.VmFolders.Any(n => !FileTools.Empty(Path.Combine(Folders.Data, n)));

        /// <summary>The steps of the removal, in their order.</summary>
        public List<StepId> Plan(bool deleteVms)
        {
            var steps = new List<StepId> { StepId.RemoveCheck };
            if (DeveloperTools)
                steps.Add(StepId.RemoveDeveloperTools);
            if (Service)
                steps.Add(StepId.RemoveService);
            if (InWindows)
                steps.Add(StepId.RemoveWindows);
            steps.Add(StepId.RemoveApp);
            steps.Add(StepId.RemovePrograms);
            if (deleteVms && HasVmData)
                steps.Add(StepId.RemoveVms);
            if (Entry)
                steps.Add(StepId.RemoveEntry);
            if (MadeBySetup)
                steps.Add(StepId.RemoveFiles);
            return steps;
        }
    }

    /// <summary>What the removal left, for its last page.</summary>
    sealed class RemovalOutcome
    {
        /// <summary>The data folder still holds VMs or downloads of macOS.</summary>
        public bool VmsStay;
        /// <summary>The data folder stays without them: it holds files that are not vMac-M's.</summary>
        public bool DataStays;
        /// <summary>The folder with vMac-M's own files stays: Setup did not put them there.</summary>
        public bool RootStays;
        /// <summary>Setup's own file and folder go a moment after Setup has ended.</summary>
        public bool SelfDelete;
    }

    /// <summary>
    /// The removal of vMac-M: what README.md lists to do by hand. The developer tools, the service and
    /// "vmacmsrvctl setup --remove" first, while the tools are still there; then the app, the programs, and the
    /// VMs where the person asked for that.
    /// </summary>
    sealed class Removal
    {
        readonly RemovalFacts f;
        readonly Folders site;
        readonly Machine machine;
        readonly WindowsSteps windows;
        readonly IReport report;
        CancellationToken cancel;

        public Removal(RemovalFacts facts, Machine machine, WindowsSteps windows, IReport report)
        {
            f = facts;
            site = facts.Folders;
            this.machine = machine;
            this.windows = windows;
            this.report = report;
        }

        public RemovalOutcome Run(bool deleteVms, CancellationToken cancellation = default)
        {
            cancel = cancellation;
            var o = new RemovalOutcome();
            bool tools = File.Exists(Path.Combine(site.Bin, "vmacmsrvctl.exe"));

            Do(StepId.RemoveCheck, () =>
            {
                if (machine.Running(site.Programs, false, "qemu-system-aarch64").Count > 0)
                    throw new SetupException("macOS is running. Shut it down first.");
                var busy = machine.Running(site.Bin, true, "vmacmctl", "vmacmsrvctl", "vMacService")
                    .Where(p => !Regex.IsMatch(p.CommandLine ?? "", @"\susb-bridge\s") && !(f.Service && p.Name == "vMacService")).ToList();
                if (busy.Count > 0)
                    throw new SetupException(Installation.StillRun(busy));
            });

            if (f.DeveloperTools)
                Do(StepId.RemoveDeveloperTools, () =>
                {
                    if (tools && windows.DeveloperTools(site.Bin, false, report.Line) != 0)
                        throw new SetupException("vMac-M could not turn its developer tools off. The reason is above.");
                });
            if (f.Service)
                Do(StepId.RemoveService, () =>
                {
                    report.Line("Windows asks for administrator rights to remove the service.");
                    if (!tools)
                        throw new SetupException($"vMac-M's Windows service is installed, and {site.Bin} has no vmacmsrvctl.exe to remove it with. " +
                                                 "Remove it in a terminal you opened as administrator: sc delete " + Machine.ServiceName);
                    if (windows.RemoveService(site.Bin, report.Line) != 0)
                        throw new SetupException("vMac-M's Windows service is still installed. The reason is above. Run Setup again and approve Windows' question.");
                });
            if (f.InWindows)
                Do(StepId.RemoveWindows, () =>
                {
                    if (!tools)
                        report.Line($"{site.Bin} has no vmacmsrvctl.exe to do it with: the folder stays on the PATH, and vMac-M in the Start menu.");
                    else if (windows.TakeDown(site.Bin, report.Line) != 0)
                        throw new SetupException("vMac-M could not take itself out of Windows. The reason is above.");
                });

            Do(StepId.RemoveApp, () =>
            {
                var apps = machine.Running(site.Bin, false, "vMac-M");
                if (apps.Count > 0)
                {
                    machine.QuitApp();
                    foreach (RunningProgram app in apps)
                        if (!machine.WaitForExit(app.Id, 15000))
                            machine.Kill(app.Id);
                }
                // USB devices in VMs pass through programs of data\bin: they go back to Windows first.
                if (machine.Running(site.Bin, false, "vmacmctl").Count > 0)
                {
                    machine.Run(Path.Combine(site.Bin, "vmacmctl.exe"), new[] { "usb-release" }, null);
                    machine.Pause(500);
                }
                var busy = machine.Running(site.Bin, false, "vmacmctl", "vmacmsrvctl", "vMacService", "vMac-M");
                if (busy.Count > 0)
                    throw new SetupException(Installation.StillRun(busy));
            });

            Do(StepId.RemovePrograms, () =>
            {
                // The shortcuts of the VMs that start this app: their target goes with the programs.
                if (!f.LeaveWindows && f.Vms.Count > 0)
                    windows.RemoveShortcuts(f.Vms, site.Bin);
                foreach (string name in Folders.ProgramNames)
                    Delete(Path.Combine(site.Data, name));
                // Empty folders of VMs and downloads are no VMs: they go too.
                foreach (string name in Folders.VmFolders)
                    if (Directory.Exists(Path.Combine(site.Data, name)) && FileTools.Empty(Path.Combine(site.Data, name)))
                        Delete(Path.Combine(site.Data, name));
            });

            if (deleteVms && f.VmDataLeft())
                Do(StepId.RemoveVms, () =>
                {
                    foreach (string name in Folders.VmFolders)
                        Delete(Path.Combine(site.Data, name));
                });

            // vMac-M's settings go with the last VM; with VMs that stay, a later installation in the same folder reads them.
            o.VmsStay = f.VmDataLeft();
            if (!o.VmsStay)
            {
                foreach (string name in Folders.KeptWithVms)
                    Delete(Path.Combine(site.Data, name));
                // The data folder goes where nothing is left in it; what Setup does not know stays, and the folder with it.
                if (Directory.Exists(site.Data) && FileTools.Empty(site.Data))
                    Delete(site.Data);
            }
            if (!Directory.Exists(site.Data))
                Delete(site.Pointer);
            o.DataStays = !o.VmsStay && Directory.Exists(site.Data);

            if (f.Entry)
                Do(StepId.RemoveEntry, () => windows.RemoveEntry());

            o.RootStays = !f.MadeBySetup;
            if (f.MadeBySetup)
                Do(StepId.RemoveFiles, () => o.SelfDelete = RemoveFiles());
            return o;
        }

        /// <summary>What a removal left on this PC, in sentences for its last page and the output.</summary>
        public static List<string> Left(RemovalFacts f, RemovalOutcome o)
        {
            var lines = new List<string>();
            if (o.VmsStay)
                lines.Add($"Your VMs and the downloads of macOS stay in {f.Folders.Data}. A later Setup that is given this folder finds them.");
            else if (o.DataStays)
                lines.Add($"{f.Folders.Data} stays: it holds files that are not vMac-M's.");
            if (o.RootStays)
                lines.Add($"vMac-M's folder {f.Folders.Root} stays, as Setup did not make it: delete it yourself.");
            lines.Add(f.BackupFolder != null ? $"Backups of your VMs stay in {f.BackupFolder}." : "Backups of your VMs stay in your user folder under vMac-M Backups.");
            if (f.Usbipd)
                lines.Add("usbipd-win, which vMac-M installed for USB devices, stays: Installed apps in Windows' Settings removes it.");
            return lines;
        }

        void Do(StepId step, Action work)
        {
            cancel.ThrowIfCancellationRequested();
            report.Step(step, StepState.Running, null);
            report.Line(Steps.Title(step));
            try
            {
                work();
            }
            catch
            {
                report.Step(step, StepState.Failed, null);
                throw;
            }
            report.Step(step, StepState.Done, null);
        }

        void Delete(string path)
        {
            try
            {
                FileTools.Delete(path, cancel);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new SetupException($"Windows did not let Setup delete {path}: {e.Message} Close the program that holds it and run Setup again.", e);
            }
        }

        /// <summary>
        /// Deletes the files the single download put into vMac-M's folder, and the folders that are empty after.
        /// Returns whether Setup's own file is among them: Windows deletes no program that runs, so that file
        /// and the folder go a moment after Setup has ended.
        /// </summary>
        bool RemoveFiles()
        {
            string root = site.Root;
            string self = System.Reflection.Assembly.GetExecutingAssembly().Location;
            bool selfInRoot = false;
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string relative in File.ReadAllLines(site.FileList).Where(l => l.Trim().Length > 0))
            {
                string file = Path.GetFullPath(Path.Combine(root, relative));
                if (!Words.Inside(file, root))
                    continue;
                for (string dir = Path.GetDirectoryName(file); dir != null && !Words.SamePath(dir, root) && Words.Inside(dir, root); dir = Path.GetDirectoryName(dir))
                    folders.Add(dir);
                if (Words.SamePath(file, self))
                {
                    selfInRoot = true;
                    continue;
                }
                Delete(file);
            }
            Delete(site.FileList);
            foreach (string dir in folders.OrderByDescending(d => d.Length))
                if (Directory.Exists(dir) && FileTools.Empty(dir))
                    Delete(dir);
            if (selfInRoot)
                return true;
            if (FileTools.Empty(root))
                Delete(root);
            return false;
        }

        /// <summary>
        /// Has Windows delete Setup's own file, and vMac-M's folder if nothing else is left in it, once Setup has
        /// ended: a hidden command prompt waits two seconds and does it. The folder goes only if it is empty.
        /// </summary>
        public static void DeleteSelfLater(string root)
        {
            string self = System.Reflection.Assembly.GetExecutingAssembly().Location;
            string command = $"/d /c ping -n 3 127.0.0.1 >nul & del /f /q \"{self}\" & rd \"{root}\"";
            try
            {
                // Started as Explorer starts programs: it gets none of Setup's pipes, which would hold whoever reads Setup's output.
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), command)
                {
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = Environment.SystemDirectory,
                })?.Dispose();
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                SetupLog.Write($"Setup.exe stays in {root}: {e.Message}");
            }
        }
    }
}
