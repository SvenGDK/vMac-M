// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace VMacMSetup
{
    /// <summary>
    /// The page that does the work: the steps with their state, the running step's progress, and the lines
    /// the steps print. The work runs on a thread of its own; Cancel stops it where it can stop cleanly.
    /// </summary>
    sealed class ProgressPage : Page, IReport
    {
        enum State { Idle, Running, Stopping, Stopped, Failed, Done }

        readonly LinesBox steps = new LinesBox();
        readonly Label status = Ui.Text("");
        // One more than the thousand steps it shows: see ShowProgress.
        readonly ProgressBar bar = new ProgressBar { Height = 18, Maximum = 1001, MarqueeAnimationSpeed = 30, Margin = new Padding(0, 0, 0, 4) };
        readonly Label detail = Ui.Note("");
        readonly TextBox details = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, BackColor = SystemColors.Window, Margin = new Padding(0),
        };
        readonly Dictionary<StepId, Line> lines = new Dictionary<StepId, Line>();
        readonly SpeedMeter speed = new SpeedMeter();
        State state = State.Idle;
        CancellationTokenSource stop;
        DateTime shown = DateTime.MinValue;

        public ProgressPage(WizardForm w) : base(w)
        {
            Add(steps);
            status.Margin = new Padding(0, 4, 0, 4);
            Add(status);
            Add(bar, true);
            Add(detail);
            AddRest(details);
        }

        public override string Title => S.Mode == Mode.Remove ? "Removing vMac-M" : S.Mode == Mode.Update ? "Updating vMac-M" : "Installing vMac-M";
        public override string NextText => state == State.Stopped ? "Go on" : state == State.Failed ? "Try again" : "Next";
        public override bool CanNext => state == State.Failed || state == State.Stopped;
        public override bool CanBack => state == State.Failed || state == State.Stopped;
        public override string CancelText => state == State.Running || state == State.Stopping ? "Cancel" : "Close";

        /// <summary>What the page says of the running step, or of how the work ended.</summary>
        public string Status => status.Text;

        public override void Opening()
        {
            if (!S.Sample && state != State.Running && state != State.Stopping)
                Start();
        }

        /// <summary>Next on this page, which only shows once the work stopped or failed, does the work again: each step goes on where it was.</summary>
        public override bool Advance()
        {
            Start();
            return false;
        }

        public override bool Closing()
        {
            if (state != State.Running && state != State.Stopping)
                return true;
            RequestStop();
            return false;
        }

        void ShowPlan(List<StepId> plan)
        {
            lines.Clear();
            foreach (StepId step in plan)
                lines[step] = new Line(Mark.Pending, Steps.Title(step));
            steps.Set(plan.Select(s => lines[s]));
        }

        void Start()
        {
            Choices c = S.Choices;
            ShowPlan(S.Mode == Mode.Remove ? S.Removal.Plan(S.DeleteVms) : Steps.Plan(c, c.Folders.FindVm(c.Name), c.Folders.Downloaded));
            state = State.Running;
            S.ExitCode = Program.Failed; // until the work is done
            status.ForeColor = SystemColors.ControlText;
            status.Text = "";
            detail.Text = "";
            bar.Style = ProgressBarStyle.Marquee;
            stop = new CancellationTokenSource();
            CancellationToken token = stop.Token;
            Mode mode = S.Mode;
            var worker = new Thread(() =>
            {
                try
                {
                    if (mode == Mode.Remove)
                    {
                        RemovalOutcome removed = new Removal(S.Removal, S.Machine, S.Windows, this).Run(S.DeleteVms, token);
                        Post(() =>
                        {
                            S.Removed = removed;
                            S.SelfDelete = removed.SelfDelete;
                            Finished();
                        });
                    }
                    else
                    {
                        Outcome outcome = new Installation(c, S.Pc ?? PcFacts.Read(), S.Machine, S.Windows, S.Vms, this).Run(token);
                        Post(() =>
                        {
                            S.Outcome = outcome;
                            Finished();
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                    Post(() => Ended(State.Stopped, mode == Mode.Remove
                        ? "Setup stopped. What it removed so far is gone; Go on removes the rest."
                        : Installation.Stopped));
                }
                catch (SetupException e)
                {
                    SetupLog.Error(Title, e);
                    Post(() => Ended(State.Failed, e.Message));
                }
                catch (Exception e)
                {
                    // The top of the thread that works: whatever went wrong there shows on the page, and the log keeps where.
                    SetupLog.Error(Title, e);
                    Post(() => Ended(State.Failed, e.Message + " The log has the details: " + SetupLog.File));
                }
            }) { IsBackground = true, Name = "Setup" };
            // As the Control Center runs its installations: the shortcuts of a VM are made through a part of Windows that wants this.
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            PerformLayout();
            Changed();
        }

        void RequestStop()
        {
            if (state != State.Running)
                return;
            state = State.Stopping;
            status.Text = "Stopping. Setup ends the step it is at.";
            stop?.Cancel();
            Changed();
        }

        void Finished()
        {
            state = State.Done;
            S.ExitCode = Program.Ok;
            W.Finish();
        }

        void Ended(State how, string message)
        {
            state = how;
            status.ForeColor = how == State.Failed ? Ui.Bad : SystemColors.ControlText;
            status.Text = message;
            detail.Text = how == State.Failed ? "Try again does the step again. The steps before it are done." : "";
            bar.Style = ProgressBarStyle.Continuous;
            bar.Value = 0;
            SetupLog.Write(message);
            Append(message);
            PerformLayout();
            Changed();
        }

        /// <summary>Runs @action on the window's thread; the reports come from the thread that works.</summary>
        void Post(Action action)
        {
            if (IsDisposed || !IsHandleCreated)
                return;
            try
            {
                BeginInvoke(action);
            }
            catch (InvalidOperationException)
            {
                // The window closed meanwhile.
            }
        }

        void Append(string text)
        {
            details.AppendText((details.TextLength > 0 ? "\r\n" : "") + Words.WindowsLines(text ?? ""));
        }

        // ------------------------------------------------------------ IReport

        void IReport.Step(StepId step, StepState to, string note) => Post(() => ShowStep(step, to, note));

        void ShowStep(StepId step, StepState to, string note)
        {
            if (!lines.TryGetValue(step, out Line line))
                return;
            line.Mark = to == StepState.Running ? Mark.Running : to == StepState.Done ? Mark.Ok : to == StepState.Failed ? Mark.Fail : Mark.Pending;
            line.Strong = to == StepState.Running;
            line.Color = to == StepState.Failed ? Ui.Bad : Color.Empty;
            line.Side = to == StepState.Done ? note : null;
            if (to == StepState.Running)
            {
                status.Text = Steps.Title(step);
                detail.Text = "";
                bar.Style = ProgressBarStyle.Marquee;
            }
            steps.Changed();
        }

        void IReport.Line(string text)
        {
            SetupLog.Write(text);
            Post(() => Append(text));
        }

        void IReport.Progress(string text, double percent)
        {
            // At most ten times a second; the end of a step always shows.
            DateTime now = DateTime.UtcNow;
            if ((now - shown).TotalMilliseconds < 100 && percent < 100)
                return;
            shown = now;
            Post(() => ShowProgress(text, percent, now));
        }

        /// <summary>The running step's text and bar; of the download of macOS also its size, speed and the time it still takes.</summary>
        public void ShowProgress(string text, double percent, DateTime now)
        {
            if (state != State.Running && !S.Sample)
                return;
            if (status.Text != text)
            {
                status.Text = text;
                PerformLayout();
            }
            if (percent < 0)
            {
                bar.Style = ProgressBarStyle.Marquee;
                detail.Text = "";
                return;
            }
            bar.Style = ProgressBarStyle.Continuous;
            // Windows moves the bar up to a value slowly and down to one at once: one step past the value and back shows it now.
            int value = (int)Math.Max(0, Math.Min(1000, Math.Round(percent * 10)));
            bar.Value = value + 1;
            bar.Value = value;
            if ((text ?? "").StartsWith("Downloading macOS", StringComparison.Ordinal))
            {
                long done = (long)Math.Round(percent / 100 * MacosFacts.Size);
                detail.Text = Words.Download(done, MacosFacts.Size, S.Sample ? 40e6 : speed.Add(done, now));
            }
            else
                detail.Text = Math.Floor(percent).ToString("0") + " %";
        }

        /// <summary>For /render: the page in the middle of some work, or after it failed.</summary>
        public void Sample(List<StepId> plan, int running, string text, double percent, string[] printed, string failure)
        {
            ShowPlan(plan);
            details.Clear();
            for (int i = 0; i < plan.Count && i <= running; i++)
                ShowStep(plan[i], i < running ? StepState.Done : failure != null ? StepState.Failed : StepState.Running, plan[i] == StepId.Programs ? "current" : null);
            foreach (string line in printed)
                Append(line);
            state = State.Running;
            ShowProgress(text, percent, DateTime.UtcNow);
            if (failure != null)
                Ended(State.Failed, failure);
            PerformLayout();
            Changed();
        }
    }

    /// <summary>The last page: what was installed where, or what a removal left.</summary>
    sealed class DonePage : Page
    {
        readonly LinesBox facts = new LinesBox();
        readonly Label note = Ui.Text("");
        readonly Row buttons = new Row { Margin = new Padding(0, 6, 0, 0) };
        readonly Button center = Ui.Button("Open the Control Center"), guide = Ui.Button("Open the guide");

        public DonePage(WizardForm w) : base(w)
        {
            Add(facts);
            note.Margin = new Padding(0, 6, 0, 8);
            Add(note);
            buttons.Add(center);
            guide.Margin = new Padding(8, 0, 0, 0);
            buttons.Add(guide);
            Add(buttons);
            center.Click += (s, e) => Open(S.Choices.Folders.AppExe);
            guide.Click += (s, e) => Open(S.Choices.Folders.Guide);
        }

        public override string Title => S.Mode == Mode.Remove ? "vMac-M is removed" : S.Mode == Mode.Update ? "vMac-M is up to date" : "vMac-M is installed";
        public override bool Last => true;
        public override string CancelText => "Close";

        /// <summary>Opens a file as Explorer would; a guide no program is set for opens in Notepad.</summary>
        void Open(string file)
        {
            try
            {
                if (!File.Exists(file))
                    throw new FileNotFoundException($"There is no {file}.");
                try
                {
                    Process.Start(new ProcessStartInfo(file) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file) })?.Dispose();
                }
                catch (Win32Exception) when (file.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo("notepad.exe", "\"" + file + "\"") { UseShellExecute = true })?.Dispose();
                }
            }
            catch (Exception e) when (e is Win32Exception || e is IOException || e is InvalidOperationException)
            {
                MessageBox.Show(W, e.Message, W.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        public override void Opening()
        {
            if (S.Mode == Mode.Remove)
            {
                facts.Set(Removal.Left(S.Removal, S.Removed ?? new RemovalOutcome()).Select(l => new Line(Mark.Bullet, l)));
                note.Text = S.SelfDelete ? "Setup's own file goes as you close this window." : "";
                note.Visible = note.Text.Length > 0;
                buttons.Visible = false;
                return;
            }
            Choices c = S.Choices;
            Folders site = c.Folders;
            Outcome o = S.Outcome ?? new Outcome();
            var list = new List<Line>
            {
                new Line { Mark = Mark.Ok, Title = "Programs", Text = $"{site.Bin}: the Control Center, vmacmctl, vmacmsrvctl. {site.Programs}: QEMU and Reims." },
            };
            if (o.VmInstalled)
                list.Add(new Line
                {
                    Mark = Mark.Ok, Title = "macOS",
                    Text = Path.Combine(site.Vms, c.Name) + (o.VmFacts != null && o.VmFacts.Cpus > 0 ? $": {o.VmFacts.Cpus} processors, {o.VmFacts.MemoryMiB / 1024} GB of memory" : ""),
                });
            else if (o.Vm == VmFound.Ready)
                list.Add(new Line { Mark = Mark.Ok, Title = "macOS", Text = Path.Combine(site.Vms, c.Name) + ", as it was" });
            else
                list.Add(new Line { Mark = Mark.Skipped, Title = "macOS", Text = S.Mode == Mode.Update ? "Your VMs are as they were." : "Not installed. New VM in the Control Center installs it." });
            list.Add(c.Portable
                ? new Line { Mark = Mark.Skipped, Title = "Windows", Text = $"Nothing changed. The Control Center is {site.AppExe}." }
                : new Line
                {
                    Mark = Mark.Ok, Title = "Windows",
                    Text = "vMac-M is in the Start menu" + (c.Autostart ? " and starts as you sign in" : "") + ". vmacmctl and vmacmsrvctl work in every new terminal." +
                           (c.DeveloperTools ? " The developer tools are on." : "") + " Installed apps removes vMac-M.",
                });
            list.Add(new Line { Mark = Mark.Ok, Title = "Files", Text = $"{site.Root}: Install.cmd, the guide, and Setup.exe, which updates and removes vMac-M." });
            foreach (string name in o.Unfinished)
                list.Add(new Line { Mark = Mark.Warn, Title = "macOS", Text = $"The installation of the VM {name} is not finished. Go on with it in the Control Center." });
            facts.Set(list);
            string skip = "Skip the sign-in to an Apple Account, which doesn't work in a VM on a PC.";
            note.Text = !o.VmInstalled ? "" :
                o.MacosStarted ? "macOS starts in its own window. Go through its setup. " + skip :
                (c.Portable || !c.Shortcuts ? "Start macOS in the Control Center" : "Start macOS with the new shortcut on your desktop, or in the Control Center") +
                ", and go through its setup. " + skip;
            note.Visible = note.Text.Length > 0;
            buttons.Visible = true;
            center.Enabled = S.Sample || File.Exists(site.AppExe);
            guide.Enabled = S.Sample || File.Exists(site.Guide);
        }
    }

    /// <summary>The first page of a removal: what Setup will do, and the choice to delete the VMs too.</summary>
    sealed class RemovePage : Page
    {
        readonly Label intro = Ui.Text("");
        readonly LinesBox actions = new LinesBox();
        readonly CheckBox vms = new CheckBox { AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 6, 0, 1) };
        readonly Label vmsNote = Ui.Note("", true);
        readonly Label stays = Ui.Note("");

        public RemovePage(WizardForm w) : base(w)
        {
            Add(intro);
            Add(Ui.Caption("Setup will"));
            Add(actions);
            Add(vms);
            Add(vmsNote);
            Add(stays);
        }

        public override string Title => "Remove vMac-M";
        public override string NextText => "Remove";

        public override void Opening()
        {
            RemovalFacts f = S.Removal;
            Folders site = f.Folders;
            intro.Text = $"Setup removes vMac-M from this PC: the vMac-M of {site.Root}, with its programs in {site.Data}." +
                         (f.Portable && !f.InWindows && !f.Service && !f.DeveloperTools && !f.Entry ? " This installation is portable: nothing of it is in Windows, and nothing there changes." : "");
            var list = new List<Line>();
            foreach (StepId step in f.Plan(false))
                switch (step)
                {
                    case StepId.RemoveDeveloperTools:
                        list.Add(new Line(Mark.Bullet, "turn the developer tools off: vMac-M's extension leaves Visual Studio"));
                        break;
                    case StepId.RemoveService:
                        list.Add(new Line(Mark.Bullet, "remove vMac-M's Windows service. Windows asks for administrator rights for that."));
                        break;
                    case StepId.RemoveWindows:
                        list.Add(new Line(Mark.Bullet, "take vMac-M out of the Start menu, off the PATH and out of the start at sign-in, as vmacmsrvctl setup --remove does, with the shortcuts of its VMs"));
                        break;
                    case StepId.RemoveApp:
                        list.Add(new Line(Mark.Bullet, "quit vMac-M in the notification area"));
                        break;
                    case StepId.RemovePrograms:
                        list.Add(new Line(Mark.Bullet, $"delete the programs and what they keep in {site.Data}: {Words.Bytes(f.ProgramBytes)}"));
                        break;
                    case StepId.RemoveEntry:
                        list.Add(new Line(Mark.Bullet, "remove vMac-M from Installed apps"));
                        break;
                    case StepId.RemoveFiles:
                        list.Add(new Line(Mark.Bullet, $"delete vMac-M's files in {site.Root}: {Words.Bytes(f.FileBytes)}"));
                        break;
                }
            actions.Set(list);
            bool some = f.HasVmData || S.Sample;
            vms.Enabled = some;
            vms.Text = some
                ? $"Delete the VMs and the downloads of macOS too: {f.Vms.Count} VM{(f.Vms.Count == 1 ? "" : "s")}, {Words.Bytes(f.VmBytes)}"
                : "Delete the VMs and the downloads of macOS too: there are none";
            vmsNote.Text = $"Unchecked, they stay in {site.Data}, and a later Setup that is given this folder finds them. Checked, they are gone for good.";
            stays.Text = (f.BackupFolder != null ? $"Backups of your VMs stay in {f.BackupFolder}." : "Backups of your VMs stay in your user folder under vMac-M Backups.") +
                         (f.Usbipd ? " usbipd-win, which vMac-M installed for USB devices, stays: Installed apps removes it." : "") +
                         (f.MadeBySetup ? "" : $" vMac-M's folder {site.Root} stays too, as Setup did not make it.");
            PerformLayout();
        }

        /// <summary>For /render: the page with the check box set.</summary>
        public void Sample(bool delete) => vms.Checked = delete;

        public override bool Advance()
        {
            S.DeleteVms = vms.Checked && vms.Enabled;
            return true;
        }
    }
}
