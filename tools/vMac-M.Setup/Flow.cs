// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace VMacMSetup
{
    /// <summary>What the wizard and a run without a window decide the same way: the folders, and what an update does.</summary>
    static class Flow
    {
        public static string SystemDrive => Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";

        /// <summary>
        /// Where the single download puts vMac-M's files unless told otherwise: where Installed apps says
        /// vMac-M is, so that a newer download updates it, else vMac-M on the system drive.
        /// </summary>
        public static string DefaultRoot(WindowsSteps windows)
        {
            string listed = windows?.InstalledRoot;
            if (!string.IsNullOrWhiteSpace(listed) && Folders.IsRoot(listed))
                return Words.Trim(listed);
            return SystemDrive + "\\vMac-M";
        }

        /// <summary>The choices of a new installation, from the command line. The wizard's pages change them.</summary>
        public static Choices New(string root, string data, Arguments a, Payload payload)
        {
            var c = new Choices
            {
                Root = root,
                Data = data,
                Payload = payload,
                Portable = a.Portable,
                Autostart = !a.NoAutostart,
                DeveloperTools = a.DeveloperTools,
                Shortcuts = !a.NoShortcuts,
                StartMacos = !a.NoStart,
                Vm = !a.NoVm,
            };
            Hardware(c, a);
            if (a.Name != null)
                c.Name = a.Name;
            return c;
        }

        /// <summary>
        /// The choices of an update, as running Install.cmd again makes them: the programs and the tools, the
        /// setup of Windows as it is, and macOS only where a VM is named or one is not finished.
        /// </summary>
        public static Choices Update(Folders site, Arguments a, WindowsSteps windows, Payload payload)
        {
            var c = new Choices { Root = site.Root, Data = site.Data, Update = true, Payload = payload, Vm = false };
            c.Portable = a.Portable || site.Portable;
            if (c.Portable && a.DeveloperTools)
                throw new UsageException("This installation is portable, and the developer tools change Visual Studio and Windows: /developer-tools does not go with it.");
            // The app starts at sign-in where it did before: an update keeps what the person set.
            c.Autostart = !c.Portable && !a.NoAutostart && windows.Autostart;
            c.DeveloperTools = a.DeveloperTools;
            if (!a.NoVm)
            {
                // The VM a stopped run was installing, with its hardware; else one whose folder is there and not ready.
                bool resumed = Answers.Load(site, c);
                if (a.Name != null)
                {
                    if (resumed && !string.Equals(c.Name, a.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        Forget(c);
                        resumed = false;
                    }
                    c.Name = a.Name;
                    c.Vm = true;
                }
                else if (resumed)
                    c.Vm = true;
                else if (site.VmNames().Where(v => !v.Value).Select(v => v.Key).FirstOrDefault() is string unfinished)
                {
                    c.Name = unfinished;
                    c.Vm = true;
                }
                c.Resumes = c.Vm && (resumed || site.FindVm(c.Name) == VmFound.Unfinished);
                Hardware(c, a);
            }
            if (a.NoShortcuts)
                c.Shortcuts = false;
            if (a.NoStart)
                c.StartMacos = false;
            return c;
        }

        static void Forget(Choices c)
        {
            c.Ipsw = c.Resolution = null;
            c.Cpus = c.MemoryGiB = c.DiskGiB = 0;
        }

        static void Hardware(Choices c, Arguments a)
        {
            if (a.Ipsw != null)
                c.Ipsw = a.Ipsw;
            if (a.Cpus > 0)
                c.Cpus = a.Cpus;
            if (a.MemoryGiB > 0)
                c.MemoryGiB = a.MemoryGiB;
            if (a.DiskGiB > 0)
                c.DiskGiB = a.DiskGiB;
            if (a.Resolution != null)
                c.Resolution = a.Resolution;
        }

        /// <summary>Reads which macOS the tools download: from the installed tools, or from the package Setup is about to unpack.</summary>
        public static void ReadMacosFacts(string root, Payload payload)
        {
            string zip = string.IsNullOrEmpty(root) ? null : Path.Combine(root, "dist", "tools.zip");
            if (zip != null && File.Exists(zip) && payload == null)
                MacosFacts.Read(null, () => new FileStream(zip, FileMode.Open, FileAccess.Read, FileShare.Read));
            else if (payload != null)
                MacosFacts.Read(null, () => new MemoryStream(payload.ReadBytes("dist/tools.zip") ?? new byte[0]));
            else if (!string.IsNullOrEmpty(root))
                MacosFacts.Read(Folders.Of(root).Bin, null);
        }
    }

    /// <summary>A run without a window: Setup.exe /quiet. What it does goes to the log and the output, why it failed to the error output.</summary>
    static class Quiet
    {
        /// <summary>The report of a run without a window: each line, and of a long step each tenth of its way.</summary>
        sealed class ConsoleReport : IReport
        {
            readonly TextWriter output;
            string lastText;
            int lastTenth = -1;

            public ConsoleReport(TextWriter output) => this.output = output;

            public void Step(StepId step, StepState state, string note)
            {
                // Each step says in a line of its own what it does.
            }

            public void Line(string text)
            {
                if (string.IsNullOrEmpty(text) || text == lastText)
                    return;
                lastText = text;
                lastTenth = -1;
                Say(text);
            }

            public void Progress(string text, double percent)
            {
                if (percent < 0)
                    return;
                int tenth = (int)Math.Min(100, percent) / 10;
                if (tenth == lastTenth)
                    return;
                lastTenth = tenth;
                Say($"{text}: {Math.Min(100, percent):0}%");
            }

            public void Say(string text)
            {
                SetupLog.Write(text);
                output.WriteLine(text);
            }
        }

        public static int Run(Arguments a, Origin origin, Machine machine, WindowsSteps windows, IVmInstaller vms,
            Func<IDrives> drives, Func<PcFacts> pc, TextWriter output, TextWriter errors, CancellationToken cancel = default)
        {
            var report = new ConsoleReport(output);
            try
            {
                if (a.Uninstall)
                    return Remove(a, origin, machine, windows, report, cancel);
                Choices c = Decide(a, origin, windows, drives(), report);
                Flow.ReadMacosFacts(c.Root, c.Payload);
                Outcome o = new Installation(c, pc(), machine, windows, vms, report).Run(cancel);
                Folders site = c.Folders;
                report.Say(c.Update ? $"vMac-M in {site.Root} is up to date." : $"vMac-M is installed in {site.Root}.");
                report.Say($"Its programs and macOS are in {site.Data}.");
                if (c.Portable)
                    report.Say($"Nothing in Windows changed. The tools run by their paths, as {Path.Combine(site.Bin, "vmacmctl.exe")}.");
                if (o.VmInstalled)
                    report.Say("In macOS's setup, skip the sign-in to an Apple Account: it does not work in a VM on a PC.");
                foreach (string name in o.Unfinished)
                    report.Say($"The installation of the VM {name} is not finished: run Setup with /name {name} to go on with it.");
                return Program.Ok;
            }
            catch (UsageException e)
            {
                return Fail(errors, e.Message + " Setup.exe /? lists the options.", Program.WrongArguments);
            }
            catch (PcException e)
            {
                return Fail(errors, e.Message, Program.PcCannot);
            }
            catch (SetupException e)
            {
                return Fail(errors, e.Message, Program.Failed);
            }
            catch (OperationCanceledException)
            {
                return Fail(errors, Installation.Stopped, Program.Failed);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                SetupLog.Error("Setup", e);
                return Fail(errors, e.Message, Program.Failed);
            }
        }

        static int Fail(TextWriter errors, string message, int code)
        {
            SetupLog.Write("Setup ends with exit code " + code + ": " + message);
            errors.WriteLine(message);
            return code;
        }

        /// <summary>Where vMac-M goes and what a run without a window does there, from the command line alone.</summary>
        public static Choices Decide(Arguments a, Origin origin, WindowsSteps windows, IDrives drives, IReport report)
        {
            string root = origin.Root;
            if (root == null)
            {
                if (origin.Payload == null)
                    throw new SetupException(Origin.Lost);
                root = Places.Normal(a.Folder ?? Flow.DefaultRoot(windows));
                string problem = Places.RootProblem(root, drives, origin.Payload.UnpackedBytes());
                if (problem != null)
                    throw new UsageException($"vMac-M's files cannot go into {root}. {problem}");
            }
            else if (a.Folder != null && !Words.SamePath(a.Folder, root))
                throw new UsageException($"/folder goes with vMac-M-Setup.exe. This Setup.exe installs the vMac-M of its own folder, {root}.");

            Folders site = Folders.Of(root);
            if (site.Installed)
            {
                if (a.Data != null && !Words.SamePath(a.Data, site.Data))
                    throw new UsageException($"vMac-M in {root} keeps macOS in {site.Data} already. Leave out /data.");
                return Flow.Update(site, a, windows, origin.Payload);
            }
            string data;
            var clouds = Places.Clouds();
            if (Folders.Decided(root))
            {
                // An earlier run chose the place, as Install.cmd holds it too.
                data = site.Data;
                if (a.Data != null && !Words.SamePath(a.Data, data))
                    throw new UsageException($"An earlier run put macOS into {data}. Leave out /data, or delete {site.Pointer} and {Path.Combine(root, "data")} first.");
            }
            else if (a.Data != null)
            {
                data = Places.Normal(a.Data);
                Verdict v = Places.Measure(data, drives, clouds);
                if (!v.Usable)
                    throw new UsageException($"macOS cannot go into {data}. {v.Reason}");
                if (Places.Foreign(data) is string foreign)
                    throw new UsageException($"macOS cannot go into {data}. {foreign}");
                if (v.Score == 1)
                    report.Line(v.Reason);
            }
            else
            {
                Place best = Places.Best(root, drives, clouds, Flow.SystemDrive);
                if (best == null)
                    throw new PcException(Places.NoPlace);
                data = best.Folder;
                if (!Words.SamePath(data, Path.Combine(root, "data")))
                    report.Line($"macOS goes to {data}, as this folder is not a good place for it.");
                if (best.Score == 1)
                    report.Line(Places.SlowPlace);
            }
            return Flow.New(root, data, a, origin.Payload);
        }

        static int Remove(Arguments a, Origin origin, Machine machine, WindowsSteps windows, ConsoleReport report, CancellationToken cancel)
        {
            Folders site = RemovalSite(a, origin, windows);
            RemovalFacts facts = RemovalFacts.Read(site, machine, windows, a.Portable);
            RemovalOutcome o = new Removal(facts, machine, windows, report).Run(a.DeleteVms, cancel);
            report.Say($"vMac-M is removed from {site.Root}.");
            foreach (string line in Removal.Left(facts, o))
                report.Say(line);
            if (o.SelfDelete)
                Removal.DeleteSelfLater(site.Root);
            return Program.Ok;
        }

        /// <summary>The installation a removal is about: the one Setup.exe lies in, or the one /folder or Installed apps names.</summary>
        public static Folders RemovalSite(Arguments a, Origin origin, WindowsSteps windows)
        {
            string root = origin.Root ?? Places.Normal(a.Folder ?? Flow.DefaultRoot(a.Portable ? null : windows));
            Folders site = Folders.Of(root);
            if (!Folders.IsRoot(root) && !Directory.Exists(site.Data))
                throw new SetupException($"There is no vMac-M in {root} to remove." + (origin.Root == null ? " /folder names another folder." : ""));
            return site;
        }
    }
}
