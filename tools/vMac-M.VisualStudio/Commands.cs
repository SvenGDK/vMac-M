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
