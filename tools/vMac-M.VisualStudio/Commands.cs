// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.TaskStatusCenter;
using Task = System.Threading.Tasks.Task;

namespace VMacM.VisualStudio
{
    /// <summary>The commands of the vMac-M menu, its toolbar and the menu of projects of the Mac.</summary>
    static class Commands
    {
        static VMacMPackage package;

        public static async Task InitializeAsync(VMacMPackage p)
        {
            package = p;
            if (!(await p.GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService mcs))
                return;
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            Button(mcs, CommandIds.ShowVirtualMacs, () => VirtualMacsWindow.Show(package));
            Button(mcs, CommandIds.ToolbarVirtualMacs, () => VirtualMacsWindow.Show(package));
            Button(mcs, CommandIds.NewVm, () => StartApp("new"));
            Button(mcs, CommandIds.ControlCenter, () => StartApp());
            Button(mcs, CommandIds.RestartLanguageServer, () => MacLanguageClient.RestartAll());
            Button(mcs, CommandIds.Options, () => package.ShowOptionPage(typeof(OptionsPage)));
            ProjectButton(mcs, CommandIds.ShowVmWindow, ShowMac, false);
            ProjectButton(mcs, CommandIds.OpenInXcode, OpenInXcode, false);
            ProjectButton(mcs, CommandIds.SyncToMac, SyncToMac, false);
            ProjectButton(mcs, CommandIds.ContextOpenInXcode, OpenInXcode, true);
            ProjectButton(mcs, CommandIds.ContextSyncToMac, SyncToMac, true);
            ProjectButton(mcs, CommandIds.Archive, Archive, false);
            ProjectButton(mcs, CommandIds.ContextArchive, Archive, true);
            ProjectButton(mcs, CommandIds.DeviceLog, DeviceLog, false);
            ProjectButton(mcs, CommandIds.SimulatorScreenshot, SimulatorScreenshot, false);
            ProjectButton(mcs, CommandIds.SimulatorOpenUrl, SimulatorOpenUrl, false);
            DestinationBox.Register(mcs);
            // The destination box's list, ready before its first opening
            Microsoft.VisualStudio.Shell.Interop.IVsHierarchy h = MacProjects.ForDestination();
            if (h != null)
                DestinationBox.Refresh(MacProjects.Read(h)?.Vm ?? "");
        }

        static void Button(OleMenuCommandService mcs, int id, Action run)
        {
            mcs.AddCommand(new OleMenuCommand((s, e) => Guard(run), new CommandID(Guids.CommandSetGuid, id)));
        }

        /// <summary>A command for a project of the Mac: on the selected project's menu, or for the current project.</summary>
        static void ProjectButton(OleMenuCommandService mcs, int id, Action<MacProjectInfo> run, bool contextMenu)
        {
            var cmd = new OleMenuCommand((s, e) => Guard(() =>
            {
                MacProjectInfo info = MacProjects.CurrentInfo();
                if (info != null)
                    run(info);
            }), new CommandID(Guids.CommandSetGuid, id));
            cmd.BeforeQueryStatus += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (contextMenu)
                {
                    bool mine = MacProjects.IsMacProject(MacProjects.Selected());
                    cmd.Visible = mine;
                    cmd.Enabled = mine;
                }
                else
                    cmd.Enabled = MacProjects.Current() != null;
            };
            mcs.AddCommand(cmd);
        }

        /// <summary>Runs a command; what fails reaches the person as a message, not as a crash of Visual Studio.</summary>
        static void Guard(Action run)
        {
            try
            {
                run();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                VMacMPackage.Tell(e.Message, true);
            }
        }

        static void StartApp(params string[] args) => Vmac.StartApp(args);

        // ------------------------------------------------------------------ the project's commands

        static void ShowMac(MacProjectInfo p)
        {
            var args = new List<string> { "xcode-show" };
            if (!string.IsNullOrWhiteSpace(p.Vm))
                args.AddRange(new[] { "--vm", p.Vm });
            Job.Run($"Showing the Mac of {p.Name}", args);
        }

        static void OpenInXcode(MacProjectInfo p)
        {
            var args = new List<string> { "xcode-open", p.MacProject };
            args.AddRange(p.VmOptions());
            Job.Run($"Opening {p.Name} in Xcode", args);
        }

        static void SyncToMac(MacProjectInfo p)
        {
            var args = new List<string> { "xcode-sync", p.MacProject, "--back" };
            if (!string.IsNullOrWhiteSpace(p.Vm))
                args.AddRange(new[] { "--vm", p.Vm });
            args.AddRange(p.SyncOptions());
            Job.Run($"Copying {p.Name} to macOS", args);
        }

        /// <summary>The ways Xcode exports an archive, as vmacmctl xcode-archive names them.</summary>
        static readonly string[][] ArchiveMethods =
        {
            new[] { "Debugging: for your own devices", "debugging" },
            new[] { "Release testing: for the devices of your testers", "release-testing" },
            new[] { "App Store Connect: TestFlight and the App Store", "app-store-connect" },
            new[] { "Enterprise: for the devices of your organization", "enterprise" },
            new[] { "Developer ID: a Mac app outside the App Store, notarized by Apple", "developer-id" },
            new[] { "Mac application: the app as it is", "mac-application" },
        };

        /// <summary>Archives the project in Xcode and brings what Xcode exports to build\archive beside the project file.</summary>
        static void Archive(MacProjectInfo p)
        {
            string method = Dialogs.Choose("Archive " + p.Name, "How Xcode exports the archive:", ArchiveMethods);
            if (method == null)
                return;
            string folder = System.IO.Path.Combine(p.Folder, "build", "archive");
            var args = new List<string> { "xcode-archive", p.MacProject };
            if (!string.IsNullOrWhiteSpace(p.Scheme))
                args.AddRange(new[] { "--scheme", p.Scheme });
            args.AddRange(p.VmOptions());
            args.AddRange(p.SyncOptions());
            args.AddRange(new[] { "--method", method, "--out", folder, "--msbuild" });
            VMacMPackage.Instance.ShowOutput();
            Job.Run($"Archiving {p.Name}", args, r =>
            {
                if (r.Ok && System.IO.Directory.Exists(folder))
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + folder + "\"")?.Dispose();
            });
        }

        /// <summary>The simulated device the project runs in, by its name or ID; null, with a word to the person, where its destination is none.</summary>
        static string SimulatorOf(MacProjectInfo p)
        {
            const string prefix = "simulator:";
            string d = (p.Destination ?? "").Trim();
            if (d.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && d.Length > prefix.Length)
                return d.Substring(prefix.Length);
            VMacMPackage.Tell($"{p.Name} runs on {(OnMac(d) ? "this Mac" : d)}. Choose a simulated device as the Mac destination in vMac-M's toolbar first.");
            return null;
        }

        /// <summary>Whether a destination is the Mac itself: "mac", or none named.</summary>
        static bool OnMac(string destination) => destination.Length == 0 || destination.Equals("mac", StringComparison.OrdinalIgnoreCase);

        /// <summary>Shows the log of the Mac, or of the simulated device the project runs in, in the Output window until the person stops it.</summary>
        static void DeviceLog(MacProjectInfo p)
        {
            string d = (p.Destination ?? "").Trim();
            if (d.StartsWith("device:", StringComparison.OrdinalIgnoreCase) || d.StartsWith("generic:", StringComparison.OrdinalIgnoreCase))
            {
                VMacMPackage.Tell("vMac-M shows the log of this Mac and of simulated devices. Xcode's Devices window shows the log of a connected device.");
                return;
            }
            var args = new List<string> { "xcode-log" };
            if (!OnMac(d))
                args.AddRange(new[] { "--destination", d });
            args.AddRange(p.VmOptions());
            const string simulator = "simulator:";
            string where = OnMac(d) ? "this Mac" : d.StartsWith(simulator, StringComparison.OrdinalIgnoreCase) ? d.Substring(simulator.Length) : d;
            VMacMPackage.Instance.ShowOutput();
            VMacMPackage.Instance.Say($"The log of {where} follows until you stop it: the task status center, at the left end of the status bar, has its Cancel.");
            Job.Run($"The log of {where}", args);
        }

        static void SimulatorScreenshot(MacProjectInfo p)
        {
            string device = SimulatorOf(p);
            if (device == null)
                return;
            string file = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "vMac-M",
                $"{p.Name} {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png");
            var args = new List<string> { "xcode-simulator", "screenshot", device, "--out", file };
            if (!string.IsNullOrWhiteSpace(p.Vm))
                args.AddRange(new[] { "--vm", p.Vm });
            Job.Run($"A picture of {device}'s screen", args, r =>
            {
                if (r.Ok && System.IO.File.Exists(file))
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + file + "\"")?.Dispose();
            });
        }

        static void SimulatorOpenUrl(MacProjectInfo p)
        {
            string device = SimulatorOf(p);
            if (device == null)
                return;
            string url = Dialogs.Ask("Open a link in " + device, "A web address, or a link of the app such as myapp://item/1:", "https://");
            if (string.IsNullOrWhiteSpace(url))
                return;
            var args = new List<string> { "xcode-simulator", "open-url", device, url.Trim() };
            if (!string.IsNullOrWhiteSpace(p.Vm))
                args.AddRange(new[] { "--vm", p.Vm });
            Job.Run($"Opening {url.Trim()} in {device}", args);
        }
    }

    /// <summary>Two small questions to the person, in windows of Visual Studio's own look: one of a list, and a line of text.</summary>
    static class Dialogs
    {
        static System.Windows.Window Frame(string title, string prompt, System.Windows.FrameworkElement input, out System.Windows.Controls.Button ok)
        {
            var panel = new System.Windows.Controls.StackPanel { Margin = new System.Windows.Thickness(14) };
            panel.Children.Add(new System.Windows.Controls.TextBlock { Text = prompt, Margin = new System.Windows.Thickness(0, 0, 0, 8), TextWrapping = System.Windows.TextWrapping.Wrap });
            panel.Children.Add(input);
            var buttons = new System.Windows.Controls.StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                Margin = new System.Windows.Thickness(0, 14, 0, 0),
            };
            ok = new System.Windows.Controls.Button { Content = "OK", IsDefault = true, MinWidth = 86, MinHeight = 24, Margin = new System.Windows.Thickness(0, 0, 8, 0) };
            var cancel = new System.Windows.Controls.Button { Content = "Cancel", IsCancel = true, MinWidth = 86, MinHeight = 24 };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            var window = new Microsoft.VisualStudio.PlatformUI.DialogWindow
            {
                Title = title, Content = panel, Width = 480, SizeToContent = System.Windows.SizeToContent.Height,
                ResizeMode = System.Windows.ResizeMode.NoResize, WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false, HasMaximizeButton = false, HasMinimizeButton = false,
            };
            var w = window;
            ok.Click += (s, e) => w.DialogResult = true;
            return window;
        }

        /// <summary>One of a list: each entry is what the person reads and the value it stands for. Null where the person gave up.</summary>
        public static string Choose(string title, string prompt, string[][] choices)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var list = new System.Windows.Controls.ListBox { MinHeight = 120 };
            foreach (string[] c in choices)
                list.Items.Add(c[0]);
            list.SelectedIndex = 0;
            var window = (Microsoft.VisualStudio.PlatformUI.DialogWindow)Frame(title, prompt, list, out var ok);
            list.MouseDoubleClick += (s, e) => window.DialogResult = true;
            return window.ShowModal() == true && list.SelectedIndex >= 0 ? choices[list.SelectedIndex][1] : null;
        }

        /// <summary>A line of text. Null where the person gave up.</summary>
        public static string Ask(string title, string prompt, string value)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var box = new System.Windows.Controls.TextBox { Text = value ?? "" };
            var window = (Microsoft.VisualStudio.PlatformUI.DialogWindow)Frame(title, prompt, box, out var ok);
            window.Loaded += (s, e) =>
            {
                box.Focus();
                box.CaretIndex = box.Text.Length;
            };
            return window.ShowModal() == true ? box.Text : null;
        }
    }

    /// <summary>
    /// A run of vmacmctl in the background: Visual Studio's task status center shows it and can cancel
    /// it, and its output goes to the vMac-M pane of the Output window.
    /// </summary>
    static class Job
    {
        public static void Run(string title, IEnumerable<string> args, Action<VmacmctlResult> done = null)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var list = args.ToList();
            VMacMPackage package = VMacMPackage.Instance;
            package.Say($"> vmacmctl {Vmac.Quote(list)}");
            ITaskHandler handler = null;
            if (Package.GetGlobalService(typeof(SVsTaskStatusCenterService)) is IVsTaskStatusCenterService tsc)
                handler = tsc.PreRegister(new TaskHandlerOptions { Title = title, ActionsAfterCompletion = CompletionActions.None },
                    new TaskProgressData { CanBeCanceled = true, ProgressText = title });
            CancellationToken cancel = handler?.UserCancellation ?? CancellationToken.None;
            Task task = Task.Run(async () =>
            {
                VmacmctlResult r;
                try
                {
                    r = await Vmac.RunAsync(list, cancel, line =>
                    {
                        package.Say(line);
                        handler?.Progress.Report(new TaskProgressData { CanBeCanceled = true, ProgressText = line });
                    }).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    package.Say(title + ": stopped.");
                    return;
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    package.Say(title + ": " + e.Message);
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    VMacMPackage.Tell(e.Message, true);
                    return;
                }
                if (!r.Ok)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    VMacMPackage.Tell($"{title} failed:\n\n{r.Message}", true);
                }
                if (done != null)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    done(r);
                }
            });
            handler?.RegisterTask(task);
        }
    }
}
