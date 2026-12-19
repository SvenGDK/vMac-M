// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using VMacM.Cli;

namespace VMacM
{
    /// <summary>One thing the check of an installation looked at, and what it found.</summary>
    public sealed class Finding
    {
        public const string Ok = "ok", Note = "note", Problem = "problem";

        /// <summary>What was looked at: "Windows", "Programs", a VM's name.</summary>
        public string Area = "";
        /// <summary>ok, note (works, and could be better) or problem (something does not work).</summary>
        public string State = Ok;
        public string Text = "";
        /// <summary>What to do about it; empty where there is nothing to do.</summary>
        public string Fix = "";
    }

    /// <summary>
    /// The check of an installation: this PC, vMac-M's programs and its setup in Windows, the
    /// developer tools, and each VM. It changes nothing; "vmacmsrvctl check" prints what it finds,
    /// and the Control Center shows it under Help.
    /// </summary>
    public static class Checkup
    {
        public static List<Finding> Run(Action<string> status = null)
        {
            var found = new List<Finding>();
            void Add(string area, string state, string text, string fix = "") =>
                found.Add(new Finding { Area = area, State = state, Text = text, Fix = fix });
            void Try(string area, Action look)
            {
                try
                {
                    status?.Invoke(area);
                    look();
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException || e is SocketException ||
                                          e is InvalidOperationException || e is System.ComponentModel.Win32Exception)
                {
                    Add(area, Finding.Problem, "The check itself did not get through: " + e.Message);
                }
            }

            Try("Windows", () =>
            {
                var mem = Native.Memory();
                long gib = (long)Math.Round(mem.TotalPhys / (1024.0 * 1024 * 1024));
                int build = Installer.WindowsBuild;
                string pc = $"build {build}, {gib} GB of memory, {Environment.ProcessorCount} processors";
                if (build < 19041)
                    Add("Windows", Finding.Problem, pc, "vMac-M needs Windows 11, or Windows 10 version 2004 or later.");
                else if (gib < 16)
                    Add("Windows", Finding.Note, pc, "macOS has little room beside Windows with under 16 GB of memory: give the VM 4 to 6 GB and close other programs.");
                else
                    Add("Windows", Finding.Ok, pc);
            });

            Try("Large pages", () =>
            {
                if (LargePages.Allowed)
                    Add("Large pages", Finding.Ok, "this account may lock pages in memory: VMs take their memory in large pages");
                else if (LargePages.AtNextSignIn)
                    Add("Large pages", Finding.Ok, "this account may lock pages in memory from its next sign-in to Windows",
                        "Sign out of Windows and in again: VMs then take their memory in large pages.");
                else
                    Add("Large pages", Finding.Ok, "not in use: this account may not lock pages in memory",
                        "\"vmacmsrvctl large-pages on\" gives it the right: macOS then starts programs and builds faster, and a running VM's memory stays in the PC's memory.");
            });

            Try("Programs", () =>
            {
                var missing = new[] { Paths.Qemu, Paths.ReimsCtl, Paths.QemuImg }.Where(f => !File.Exists(f)).Select(Path.GetFileName).ToList();
                string marker = Path.Combine(Paths.Programs, "version.txt");
                string version = File.Exists(marker) ? File.ReadAllText(marker).Trim() : "";
                if (missing.Count > 0)
                    Add("Programs", Finding.Problem, "Missing in " + Paths.Programs + ": " + string.Join(", ", missing), "Run Setup or Install.cmd again.");
                else
                    Add("Programs", Finding.Ok, "QEMU and reims-ctl" + (version.Length > 0 ? " " + version.Substring(0, Math.Min(12, version.Length)) : "") +
                                                ", tools for macOS " + (GuestTools.BundledVersion ?? "none"));
            });

            Try("Data folder", () =>
            {
                long free = Native.FreeSpace(Paths.Data);
                string text = $"{Paths.Data}, {Output.Bytes(free)} free";
                if (free < 5L * 1024 * 1024 * 1024)
                    Add("Data folder", Finding.Problem, text, "QEMU pauses a VM whose drive is full. Free some room: vmacmsrvctl cleanup, or the Control Center's Tools > Disk cleanup.");
                else if (free < 30L * 1024 * 1024 * 1024)
                    Add("Data folder", Finding.Note, text, "Xcode and its simulators take tens of GB: keep 30 GB or more free.");
                else
                    Add("Data folder", Finding.Ok, text);
            });

            Try("Graphics", () =>
            {
                if (!File.Exists(Paths.ReimsCtl))
                    return;
                List<HostGpu> gpus = HostGpus.All();
                if (gpus.Count == 0)
                    Add("Graphics", Finding.Problem, "reims-ctl finds no graphics adapter with a Vulkan driver.",
                        "Install the current driver of the PC's graphics adapter from NVIDIA, AMD or Intel.");
                else
                    Add("Graphics", Finding.Ok, string.Join("; ", gpus.Select((g, i) => g.Name + (i == 0 && gpus.Count > 1 ? " (VMs take this one unless set otherwise)" : ""))));
            });

            Try("Setup in Windows", () =>
            {
                var lacks = new List<string>();
                if (!Setup.OnPath)
                    lacks.Add("vmacmctl and vmacmsrvctl are not on the PATH");
                if (!File.Exists(Setup.CompletionScript))
                    lacks.Add("no Tab completion");
                if (!File.Exists(Path.Combine(Paths.Bin, "PowerShell", "vMacM", "vMacM.psd1")))
                    lacks.Add("the PowerShell module is missing");
                if (!File.Exists(Setup.StartMenuShortcut))
                    lacks.Add("not in the Start menu");
                if (!Setup.NotificationsRegistered)
                    lacks.Add("macOS's notifications show as notes of vMac-M's icon, not in the notification center");
                if (lacks.Count > 0)
                    Add("Setup in Windows", Finding.Note, string.Join("; ", lacks) + ".",
                        "\"vmacmsrvctl setup\" sets these up. A portable installation leaves them out on purpose.");
                else
                    Add("Setup in Windows", Finding.Ok, "PATH, Tab completion, PowerShell module, Start menu, notifications" + (Setup.Autostart ? ", starts as you sign in" : ""));
            });

            Try("App", () =>
            {
                bool runs = AppLink.TrySend(new Dictionary<string, object> { ["command"] = "ping" }, 300) != null;
                if (runs)
                    Add("App", Finding.Ok, "vMac-M runs in the notification area.");
                else if (Vm.All().Any(v => v.IsRunning))
                    Add("App", Finding.Note, "vMac-M's app is not running.", "The shared clipboard, Coherence, drag and drop and macOS's notifications need it: start vMac-M from the Start menu.");
                else
                    Add("App", Finding.Ok, "not running; it starts with a VM.");
            });

            Try("Service", () =>
            {
                List<Vm> wanted = Vm.All().Where(v => v.Settings.Autostart == "service").ToList();
                string state = Service.State;
                if (wanted.Count > 0 && !Service.IsInstalled)
                    Add("Service", Finding.Problem, $"{string.Join(", ", wanted.Select(v => v.DisplayName))} {(wanted.Count == 1 ? "is" : "are")} set to start as Windows starts, and the service is not installed.",
                        "\"vmacmsrvctl service install\", as administrator.");
                else
                    Add("Service", Finding.Ok, state);
            });

            Try("Developer tools", () =>
            {
                if (!DeveloperTools.On)
                {
                    Add("Developer tools", Finding.Ok, "off");
                    return;
                }
                var editors = new List<string>();
                if (VisualStudioSetup.AnyVisualStudio)
                    editors.Add("Visual Studio");
                if (VisualStudioCodeSetup.Any)
                    editors.Add("Visual Studio Code");
                if (JetBrainsSetup.AnyIde)
                    editors.Add("JetBrains IDEs or Android Studio");
                var packages = new List<string>();
                foreach (var (file, what) in new[] { ("vMac-M.vsix", "Visual Studio"), ("vmac-m-vscode.vsix", "Visual Studio Code"), ("vMac-M.JetBrains.zip", "JetBrains IDEs") })
                    if (!File.Exists(Path.Combine(Paths.Bin, file)))
                        packages.Add(what);
                string text = "on; editors found: " + (editors.Count > 0 ? string.Join(", ", editors) : "none");
                if (packages.Count > 0)
                    Add("Developer tools", Finding.Note, text + ". This vMac-M came without the extension for: " + string.Join(", ", packages) + ".",
                        "Build vMac-M anew to get them: build\\Build.cmd -Tools (docs\\BUILDING.md). Visual Studio's needs Visual Studio on the PC that builds.");
                else
                    Add("Developer tools", Finding.Ok, text);
            });

            Try("USB devices", () =>
            {
                if (Usb.UsbDevices.Usbipd != null)
                    Add("USB devices", Finding.Ok, "through usbipd-win");
                else
                    Add("USB devices", Finding.Note, "usbipd-win is not installed.", "macOS takes iPhones, Android phones and other USB devices once \"vmacmsrvctl usb-setup\" installed it.");
            });

            foreach (Vm vm in Vm.All())
                Try(vm.Name, () => CheckVm(vm, Add));
            return found;
        }

        static void CheckVm(Vm vm, Action<string, string, string, string> add)
        {
            string area = vm.Name;
            var notes = new List<(string State, string Text, string Fix)>();
            if (!File.Exists(vm.DiskFile))
                notes.Add((Finding.Problem, "Its disk " + vm.DiskFile + " is missing.", "Restore it from a backup: vmacmctl restore."));
            foreach (SharedFolder f in vm.Settings.SharedFolders ?? new List<SharedFolder>())
                if (!Directory.Exists(f.Path))
                    notes.Add((Finding.Note, $"The shared folder {f.Name} leads to {f.Path}, which is not there.", "Change or remove it in the VM's settings, under Sharing."));
            if (vm.Settings.ShareDocker && !DockerBridge.DockerRunning)
                notes.Add((Finding.Note, "It uses Docker Desktop, which is not running.", "Start Docker Desktop on Windows."));
            foreach (OpenWithEntry e in OpenWith.Registered(vm))
                if (!File.Exists(Path.Combine(OpenWith.Folder(vm), e.Exe)))
                    notes.Add((Finding.Note, $"Windows offers {e.Name} under \"Open with\", and its program is missing.", "\"vmacmsrvctl setup\" writes it anew."));
            string summary;
            if (!vm.IsRunning)
            {
                summary = "off";
                if (GuestTools.BundledVersion != null && vm.Settings.ToolsVersion != null && vm.Settings.ToolsVersion != GuestTools.BundledVersion)
                    summary += "; gets this vMac-M's tools at its next start";
            }
            else
            {
                summary = "running";
                try
                {
                    using (var qga = new QgaClient(vm, 4000))
                    {
                        bool current = GuestTools.IsCurrent(qga);
                        summary += current ? "; macOS answers, vMac-M's tools are current" : "; macOS answers";
                        if (!current)
                            notes.Add((Finding.Note, "vMac-M's tools in macOS are older than this vMac-M's.", "\"vmacmctl installtools " + vm.Name + "\" renews them; the app does so by itself."));
                        QgaClient.ExecResult agent = qga.Shell("/usr/bin/pgrep -f 'vMac-M Agent' >/dev/null && echo yes || echo no", 10000);
                        if (agent.Text.Trim() != "yes")
                            notes.Add((Finding.Note, "vMac-M's agent is not running in macOS: nobody is signed in, or the tools are not installed.",
                                "The shared clipboard and Coherence start once someone is signed in."));
                    }
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is SocketException)
                {
                    notes.Add((Finding.Note, "macOS does not answer: it starts, or vMac-M's tools are not installed (" + e.Message + ").", ""));
                }
                if (!Transfer.Has(vm))
                    notes.Add((Finding.Note, "It was started by an earlier vMac-M.", "Drag and drop, \"vmacmctl copy\" and Mac apps under \"Open with\" work from its next start."));
            }
            if (notes.Count == 0)
            {
                add(area, Finding.Ok, summary, "");
                return;
            }
            bool first = true;
            foreach (var n in notes)
            {
                add(area, n.State, (first ? summary + ". " : "") + n.Text, n.Fix);
                first = false;
            }
        }

        /// <summary>The findings as lines of text, one thing to a line, what to do under it.</summary>
        public static List<string> Lines(List<Finding> found)
        {
            var lines = new List<string>();
            int width = Math.Max(12, found.Count == 0 ? 0 : found.Max(f => f.Area.Length)) + 2;
            foreach (Finding f in found)
            {
                lines.Add(f.Area.PadRight(width) + f.State.PadRight(9) + f.Text);
                if (!string.IsNullOrEmpty(f.Fix))
                    lines.Add(new string(' ', width + 9) + f.Fix);
            }
            int problems = found.Count(f => f.State == Finding.Problem), notes = found.Count(f => f.State == Finding.Note);
            lines.Add("");
            lines.Add(problems == 0 && notes == 0 ? "All is well." :
                $"{problems} problem{(problems == 1 ? "" : "s")}, {notes} note{(notes == 1 ? "" : "s")}.");
            return lines;
        }
    }
}
