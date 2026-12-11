// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace VMacMSetup
{
    /// <summary>The first page: what Setup does, and whether this PC can run vMac-M.</summary>
    sealed class WelcomePage : Page
    {
        readonly Label intro = Ui.Text("");
        readonly LinesBox checks = new LinesBox();
        readonly Label stop = Ui.Text("");
        readonly Button again = Ui.Button("Check again");
        // An update asks one thing: whether to go on with a VM whose installation was stopped.
        readonly CheckBox resume = new CheckBox { AutoSize = true, UseMnemonic = false, Checked = true, Visible = false, Margin = new Padding(0, 0, 0, 6) };
        bool passed;

        public WelcomePage(WizardForm w) : base(w)
        {
            Add(intro);
            Add(resume);
            Add(Ui.Caption("This PC"));
            Add(checks);
            Add(stop);
            Add(again);
            stop.ForeColor = Ui.Bad;
            stop.Margin = new Padding(0, 4, 0, 8);
            again.Click += (s, e) => W.CheckPc();
        }

        public override string Title => S.Mode == Mode.Update ? "Update vMac-M" : "Set up vMac-M";
        public override string NextText => S.Mode == Mode.Update ? "Update" : "Next";
        public override bool CanNext => passed;

        public override void Opening() => Fill();

        public override bool Advance()
        {
            if (resume.Visible)
                S.Choices.Vm = resume.Checked;
            return true;
        }

        /// <summary>Shows what Setup knows of this PC by now.</summary>
        public void Fill()
        {
            Choices c = S.Choices;
            if (S.Mode == Mode.Update)
            {
                intro.Text = $"vMac-M is installed in {c.Root}, with macOS and its programs in {c.Data}. " +
                             "Setup brings the programs and vMac-M's tools up to date, as running Install.cmd again does. Your VMs stay as they are." +
                             (c.Portable ? " This installation is portable: Setup changes nothing in Windows." : "");
                if (!resume.Visible && c.Vm && (S.Sample || c.Folders.FindVm(c.Name) != VmFound.Ready))
                {
                    resume.Text = c.Resumes || S.Sample
                        ? $"Go on with the installation of macOS in the VM {c.Name}, which was stopped"
                        : $"Install macOS in a new VM named {c.Name}";
                    resume.Visible = true;
                }
            }
            else
            {
                string known = !S.Sample && S.Origin.Root == null && S.DefaultRoot != null && Folders.Of(S.DefaultRoot).Installed
                    ? $" vMac-M is installed in {S.DefaultRoot}: with that folder, Setup updates it."
                    : "";
                intro.Text = "Setup puts vMac-M's programs on this PC and installs macOS in a VM; it downloads macOS from Apple for that. " +
                             "It asks where macOS goes and what to set up in Windows, and changes nothing before you choose Install. " +
                             "Once the download is there, the installation takes about 15 minutes." + known;
            }
            if (S.Pc == null || S.Drives == null)
            {
                checks.Set(new[] { new Line(Mark.Running, "Looking at this PC") });
                passed = false;
                stop.Visible = again.Visible = false;
            }
            else
            {
                List<CheckLine> lines;
                string root = c.Root ?? S.DefaultRoot;
                // Where the place of macOS is settled, by an installation or by an earlier run, the line is about its drive, as Install.cmd measures no folder twice.
                string settled = S.Mode == Mode.Update ? c.Data : root != null && !S.Sample && Folders.Decided(root) ? Folders.DataOf(root) : null;
                if (settled != null && settled.Length > 0)
                    lines = PcCheck.Lines(S.Pc, null, null, S.Drives.Get(settled[0]) ?? new DriveFacts { Letter = settled[0] });
                else
                {
                    Place best = Places.Best(root, S.Drives, S.Clouds, Flow.SystemDrive);
                    lines = PcCheck.Lines(S.Pc, best, best != null ? S.Drives.Get(best.Folder[0]) : null);
                }
                checks.Set(lines.Select(l => new Line { Mark = l.Mark, Title = l.Title, Text = l.Text, Color = l.Mark == Mark.Fail ? Ui.Bad : Color.Empty }));
                passed = lines.All(l => l.Mark != Mark.Fail);
                stop.Text = passed ? "" : "Setup goes on once the points in red are solved.";
                stop.Visible = !passed;
                again.Visible = true;
            }
            PerformLayout();
        }
    }

    /// <summary>The license: the GNU General Public License, which the person accepts to go on.</summary>
    sealed class LicensePage : Page
    {
        readonly TextBox text = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = false, BackColor = SystemColors.Window,
            Margin = new Padding(0, 0, 0, 10),
        };
        readonly CheckBox accept = new CheckBox { Text = "I accept the license", AutoSize = true, UseMnemonic = false };

        public LicensePage(WizardForm w) : base(w)
        {
            Add(Ui.Text("vMac-M is free software under the GNU General Public License, version 2 or later. " +
                        "Apple's license allows macOS only on Apple hardware. vMac-M contains no part of macOS."));
            AddRest(text);
            Add(accept);
            text.Font = Ui.Mono;
            accept.CheckedChanged += (s, e) => Changed();
        }

        public override string Title => "License";
        public override bool CanNext => accept.Checked;

        /// <summary>Checks the box, as the person does.</summary>
        public void Accept(bool on) => accept.Checked = on;

        public override void Opening()
        {
            if (text.TextLength > 0)
                return;
            text.Text = Words.WindowsLines(S.License ??
                "The LICENSE file is not among vMac-M's files.\n\nvMac-M is free software under the GNU General Public License, version 2 or later:\n" +
                "https://www.gnu.org/licenses/old-licenses/gpl-2.0.html");
            text.Select(0, 0);
        }
    }

    /// <summary>The single download asks where vMac-M's own files go: Install.cmd, the packages of its programs, the guide, and Setup itself.</summary>
    sealed class FilesPage : Page
    {
        readonly Label intro = Ui.Text("");
        readonly TextBox folder = new TextBox();
        readonly Button browse = Ui.Button("Browse...");
        readonly LinesBox verdict = new LinesBox();
        string problem = "";
        long bytes;

        public FilesPage(WizardForm w) : base(w)
        {
            Add(intro);
            Add(Ui.Caption("Folder"));
            var row = Add(new Row { Margin = new Padding(0, 0, 0, 8) });
            row.Add(folder, true);
            browse.Margin = new Padding(8, 0, 0, 0);
            row.Add(browse);
            Add(verdict);
            Add(Ui.Note("A plain path of up to 60 characters: the letters A to Z, digits, spaces and common signs. " +
                        "macOS can go to another drive: the next page asks where."));
            folder.TextChanged += (s, e) => Judge();
            browse.Click += (s, e) =>
            {
                string picked = FolderPicker.Pick(W, "The folder for vMac-M's files", folder.Text);
                if (picked == null)
                    return;
                // A folder with other files in it gets a folder of vMac-M's own.
                if (!Folders.IsRoot(picked) && !FileTools.Empty(picked))
                    picked = Path.Combine(picked, "vMac-M");
                folder.Text = Places.Normal(picked);
            };
        }

        public override string Title => "Where vMac-M's files go";
        public override bool CanNext => problem == null;

        public override void Opening()
        {
            if (bytes == 0 && S.Origin.Payload != null)
                bytes = S.Origin.Payload.UnpackedBytes();
            intro.Text = "Setup unpacks vMac-M into this folder: the packages of its programs, Install.cmd, the guide, and Setup itself, " +
                         $"which updates and removes vMac-M later. They take {Words.Bytes(bytes)}.";
            if (folder.TextLength == 0)
                folder.Text = S.Choices?.Root ?? S.DefaultRoot ?? "";
            Judge();
        }

        /// <summary>For /render: the page with a folder and the size of the files.</summary>
        public void Sample(string path, long size)
        {
            bytes = size;
            folder.Text = path;
        }

        void Judge()
        {
            if (S.Drives == null)
                return;
            string root = Places.Normal(folder.Text);
            problem = Places.RootProblem(root, S.Drives, bytes, !S.Sample);
            if (problem != null)
                verdict.Set(new[] { new Line(Mark.Fail, problem) { Color = Ui.Bad } });
            else if (S.Sample)
                verdict.Set(new[] { new Line(Mark.Ok, "Setup makes this folder.") });
            else if (Folders.IsRoot(root) && Folders.Of(root).Installed)
                verdict.Set(new[] { new Line(Mark.Ok, "vMac-M is installed here: Setup updates it.") });
            else if (Folders.IsRoot(root))
                verdict.Set(new[] { new Line(Mark.Ok, "vMac-M's files are here already: Setup replaces them with the ones it brings.") });
            else
                verdict.Set(new[] { new Line(Mark.Ok, Directory.Exists(root) ? "The folder is empty: a good place." : "Setup makes this folder.") });
            PerformLayout();
            Changed();
        }

        public override bool Advance()
        {
            try
            {
                W.UseRoot(Places.Normal(folder.Text));
                return true;
            }
            catch (UsageException e)
            {
                MessageBox.Show(W, e.Message, W.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
        }
    }

    /// <summary>Where macOS goes: the data folder, by the rules of Measure-Folder in scripts\install.ps1.</summary>
    sealed class DataPage : Page
    {
        readonly Stack drives = new Stack { Margin = new Padding(0, 0, 0, 6) };
        readonly TextBox folder = new TextBox();
        readonly Button browse = Ui.Button("Browse...");
        readonly LinesBox verdict = new LinesBox();
        readonly List<RadioButton> options = new List<RadioButton>();
        Verdict current;
        string foreign, shownFor;
        bool syncing, settled;

        public DataPage(WizardForm w) : base(w)
        {
            Add(Ui.Text("macOS, your VMs and vMac-M's programs go into one folder. It needs 100 GB of free space while macOS installs; " +
                        "macOS takes 29 GB of it once it is set up. An SSD is the place for it: macOS is slow on a hard disk."));
            Add(Ui.Caption("The drives of this PC"));
            Add(drives);
            Add(Ui.Caption("Folder"));
            var row = Add(new Row { Margin = new Padding(0, 0, 0, 8) });
            row.Add(folder, true);
            browse.Margin = new Padding(8, 0, 0, 0);
            row.Add(browse);
            Add(verdict);
            folder.TextChanged += (s, e) => Judge();
            browse.Click += (s, e) =>
            {
                string picked = FolderPicker.Pick(W, "The folder for macOS and vMac-M's programs", folder.Text);
                if (picked == null)
                    return;
                // A folder with other files in it gets a folder of vMac-M's own.
                if (Places.Foreign(picked) != null)
                    picked = Path.Combine(picked, "vMac-M");
                folder.Text = Places.Normal(picked);
            };
        }

        public override string Title => "Where macOS goes";
        public override bool CanNext => current != null && ((current.Usable && foreign == null) || settled);

        public override void Opening()
        {
            string root = S.Choices.Root;
            if (shownFor != root)
            {
                shownFor = root;
                ShowDrives(root);
                string start = S.Choices.Data;
                if (start == null && !S.Sample && Folders.Decided(root))
                    start = Folders.DataOf(root);
                if (start == null && S.Args.Data != null)
                    start = Places.Normal(S.Args.Data);
                if (start == null)
                    start = Places.Best(root, S.Drives, S.Clouds, Flow.SystemDrive)?.Folder ?? Path.Combine(root, "data");
                folder.Text = start;
            }
            Judge();
        }

        /// <summary>A line for each fixed drive, with its free room and kind, and the folder Setup would take on it.</summary>
        void ShowDrives(string root)
        {
            drives.SuspendLayout();
            foreach (RadioButton old in options)
                old.Dispose();
            options.Clear();
            drives.Controls.Clear();
            char system = char.ToUpperInvariant(Flow.SystemDrive[0]);
            foreach (DriveFacts d in S.Drives.Fixed().OrderBy(d => char.ToUpperInvariant(d.Letter) != system).ThenByDescending(d => d.Free))
            {
                // data in vMac-M's own folder where that is on this drive and a good place, else a folder vMac-M on the drive.
                string own = Path.Combine(root, "data");
                string place = char.ToUpperInvariant(root[0]) == char.ToUpperInvariant(d.Letter) && Places.Measure(own, S.Drives, S.Clouds).Usable ? own : d.Name + "\\vMac-M";
                Verdict v = Places.Measure(place, S.Drives, S.Clouds);
                string why = v.Usable ? "" :
                    !string.Equals(d.Format, "NTFS", StringComparison.OrdinalIgnoreCase) && !string.Equals(d.Format, "ReFS", StringComparison.OrdinalIgnoreCase) ? ": macOS needs NTFS or ReFS" :
                    d.Free < Places.Needed ? ": less than 100 GB free" : ": cannot hold macOS";
                var option = new RadioButton { Text = d.Describe() + why, AutoSize = true, UseMnemonic = false, Enabled = v.Usable, Tag = place, Margin = new Padding(0) };
                option.CheckedChanged += (s, e) =>
                {
                    if (option.Checked && !syncing)
                        folder.Text = (string)option.Tag;
                };
                options.Add(option);
                drives.Add(option);
            }
            drives.ResumeLayout(true);
        }

        void Judge()
        {
            if (S.Drives == null)
                return;
            string f = Places.Normal(folder.Text);
            current = Places.Measure(f, S.Drives, S.Clouds);
            foreign = current.Usable && !S.Sample ? Places.Foreign(f) : null;
            // The folder an earlier run of Setup or Install.cmd chose stays a choice, as Install.cmd goes on with it unmeasured.
            settled = !S.Sample && Folders.Decided(S.Choices.Root) && Words.SamePath(f, Folders.DataOf(S.Choices.Root));
            syncing = true;
            foreach (RadioButton option in options)
                option.Checked = Words.SamePath((string)option.Tag, f);
            syncing = false;
            if (settled && !current.Usable)
                verdict.Set(new[] { new Line(Mark.Warn, "An earlier run put macOS here, and Setup goes on with this folder. " + current.Reason) });
            else if (!current.Usable)
                verdict.Set(new[] { new Line(Mark.Fail, "macOS cannot go here. " + current.Reason) { Color = Ui.Bad } });
            else if (foreign != null)
                verdict.Set(new[] { new Line(Mark.Fail, "macOS cannot go here. " + foreign) { Color = Ui.Bad } });
            else
            {
                DriveFacts d = current.Drive;
                string room = $"{Words.Room(d.Free)} free on drive {d.Name}";
                var site = new Folders(S.Choices.Root, f);
                int vms = S.Sample ? 0 : site.VmNames().Count;
                string kept = vms > 0 ? $" The folder holds {vms} VM{(vms == 1 ? "" : "s")} of an earlier installation: Setup keeps {(vms == 1 ? "it" : "them")}." : "";
                bool own = Words.SamePath(f, Path.Combine(S.Choices.Root, "data"));
                string pointer = own ? "" : $" {Path.Combine(S.Choices.Root, "data.txt")} will name the folder, as Install.cmd writes it.";
                verdict.Set(new[]
                {
                    current.Score == 1
                        ? new Line(Mark.Warn, $"{room}, a hard disk: macOS is slow on it.{kept}{pointer}")
                        : new Line(Mark.Ok, $"A good place: {room}{(d.Kind == DriveKind.Ssd ? ", an SSD" : "")}.{kept}{pointer}"),
                });
            }
            PerformLayout();
            Changed();
        }

        /// <summary>For /render: the page with a folder typed in.</summary>
        public void Sample(string path) => folder.Text = path;

        public override bool Advance()
        {
            S.Choices.Data = Places.Normal(folder.Text);
            return true;
        }
    }

    /// <summary>macOS: the VM's name, where macOS comes from, and under More its hardware.</summary>
    sealed class MacosPage : Page
    {
        readonly TextBox name = new TextBox { Width = 220, MaxLength = 30 };
        readonly RadioButton fromApple = new RadioButton { AutoSize = true, UseMnemonic = false, Checked = true, Margin = new Padding(0, 0, 0, 2) };
        readonly RadioButton fromFile = new RadioButton { Text = "An IPSW file of macOS:", AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 0, 0, 2) };
        readonly RadioButton none = new RadioButton { Text = "No macOS now: the programs only", AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 0, 0, 2) };
        readonly TextBox ipsw = new TextBox();
        readonly Button browse = Ui.Button("Browse...");
        readonly LinkLabel more = new LinkLabel { Text = "More", AutoSize = true, Margin = new Padding(0, 6, 0, 6) };
        readonly Stack hardware = new Stack { Visible = false, Margin = new Padding(0) };
        readonly HintBox cpus = new HintBox { Width = 52, Hint = "auto", MaxLength = 2 };
        readonly HintBox memory = new HintBox { Width = 52, Hint = "auto", MaxLength = 4 };
        readonly HintBox disk = new HintBox { Width = 52, Hint = Arguments.DefaultDisk.ToString(CultureInfo.InvariantCulture), MaxLength = 4 };
        readonly HintBox window = new HintBox { Width = 96, Hint = "auto", MaxLength = 11 };
        readonly LinesBox state = new LinesBox { Margin = new Padding(0, 4, 0, 0) };
        readonly Label fileNote;
        string problem;
        VmFound found;

        public MacosPage(WizardForm w) : base(w)
        {
            Add(Ui.Caption("Name of the VM")).Margin = new Padding(0, 0, 0, 4);
            Add(name);
            Add(Ui.Note("Up to 30 letters, digits and hyphens. It names the VM in commands, as in: vmacmctl start macos")).Margin = new Padding(0, 3, 0, 6);
            Add(Ui.Caption("Where macOS comes from"));
            Add(fromApple);
            Add(fromFile);
            var file = Add(new Row { Margin = new Padding(19, 0, 0, 2) });
            file.Add(ipsw, true);
            browse.Margin = new Padding(8, 0, 0, 0);
            file.Add(browse);
            fileNote = Add(Ui.Note("", true));
            fileNote.Margin = new Padding(19, 0, 0, 4);
            Add(none);
            Add(Ui.Note("New VM in the Control Center installs macOS later.", true)).Margin = new Padding(19, 0, 0, 2);
            Add(more);
            var fields = hardware.Add(new Row { Margin = new Padding(0, 0, 0, 4) });
            foreach (var field in new[] { Tuple.Create("Processors", cpus), Tuple.Create("Memory (GB)", memory), Tuple.Create("Disk (GB)", disk), Tuple.Create("Window", window) })
            {
                fields.Add(new Label { Text = field.Item1, AutoSize = false, UseMnemonic = false, Margin = new Padding(field.Item2 == cpus ? 0 : 14, 0, 4, 0) });
                fields.Add(field.Item2);
            }
            hardware.Add(Ui.Note("Empty means that vMac-M decides: up to 12 processors, the fast cores first; half of this PC's memory less 2 GB, 16 GB at most; " +
                                 $"a disk that grows up to {Arguments.DefaultDisk} GB; the largest usual window that fits the screen. " +
                                 $"You can give {Arguments.MinCpus} to {Arguments.MaxCpus} processors, {Arguments.MinMemory} GB of memory or more, " +
                                 $"a disk of {Arguments.MinDisk} to {Arguments.MaxDisk} GB, and a window such as 1920x1080.")).Margin = new Padding(0);
            Add(hardware);
            Add(state);

            EventHandler changed = (s, e) => Judge();
            foreach (Control c in new Control[] { name, ipsw, cpus, memory, disk, window })
                c.TextChanged += changed;
            foreach (RadioButton r in new[] { fromApple, fromFile, none })
                r.CheckedChanged += changed;
            more.LinkClicked += (s, e) => ShowMore(!hardware.Visible);
            browse.Click += (s, e) =>
            {
                using (var d = new OpenFileDialog { Filter = "macOS restore images (*.ipsw)|*.ipsw", Title = "An IPSW file of macOS" })
                    if (d.ShowDialog(W) == DialogResult.OK)
                    {
                        ipsw.Text = d.FileName;
                        fromFile.Checked = true;
                    }
            };
        }

        public override string Title => "macOS";
        public override bool CanNext => problem == null;

        public void ShowMore(bool show)
        {
            hardware.Visible = show;
            more.Text = show ? "Less" : "More";
            PerformLayout();
        }

        public override void Opening()
        {
            Choices c = S.Choices;
            Folders site = c.Folders;
            long part = S.Sample ? 0 : site.DownloadedPart;
            fromApple.Text = !S.Sample && site.Downloaded ? $"macOS {MacosFacts.Version} from Apple, which is downloaded already" :
                $"Download macOS {MacosFacts.Version} from Apple ({MacosFacts.SizeText}" + (part > 0 ? $"; {Words.Bytes(part)} of it are here already)" : ")");
            fileNote.Text = $"Or type latest for the newest macOS Apple offers. vMac-M was tested with macOS {MacosFacts.Version}; another version may need changes.";
            if (name.TextLength == 0)
            {
                name.Text = c.Name;
                if (!c.Vm)
                    none.Checked = true;
                else if (c.Ipsw != null)
                {
                    ipsw.Text = c.Ipsw;
                    fromFile.Checked = true;
                }
                cpus.Text = c.Cpus > 0 ? c.Cpus.ToString(CultureInfo.InvariantCulture) : "";
                memory.Text = c.MemoryGiB > 0 ? c.MemoryGiB.ToString(CultureInfo.InvariantCulture) : "";
                disk.Text = c.DiskGiB > 0 ? c.DiskGiB.ToString(CultureInfo.InvariantCulture) : "";
                window.Text = c.Resolution ?? "";
                if (c.Cpus > 0 || c.MemoryGiB > 0 || c.DiskGiB > 0 || c.Resolution != null)
                    ShowMore(true);
            }
            Judge();
        }

        static bool Number(TextBox box, int min, int max, out int value)
        {
            value = 0;
            string t = box.Text.Trim();
            return t.Length == 0 || (int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= min && value <= max);
        }

        void Judge()
        {
            if (S.Choices == null)
                return;
            string vm = name.Text.Trim();
            bool named = Regex.IsMatch(vm, Arguments.NamePattern);
            found = named && !S.Sample ? S.Choices.Folders.FindVm(vm) : VmFound.None;
            // A VM that is there needs no source, and one whose disk is made no hardware.
            bool source = found == VmFound.None;
            fromApple.Enabled = fromFile.Enabled = none.Enabled = found != VmFound.Ready;
            ipsw.Enabled = browse.Enabled = fromFile.Checked && source;
            hardware.Enabled = !none.Checked && source;
            string file = ipsw.Text.Trim().Trim('"');
            problem = null;
            if (!named)
                problem = Arguments.NameRule;
            else if (found == VmFound.Ready)
                problem = null;
            else if (!none.Checked && fromFile.Checked && source && !string.Equals(file, "latest", StringComparison.OrdinalIgnoreCase))
            {
                if (file.Length == 0)
                    problem = "Choose the IPSW file, or type latest.";
                else if (!File.Exists(file))
                    problem = $"There is no file {file}.";
            }
            if (problem == null && !none.Checked && source)
            {
                if (!Number(cpus, Arguments.MinCpus, Arguments.MaxCpus, out _))
                    problem = $"Processors: a whole number from {Arguments.MinCpus} to {Arguments.MaxCpus}, or nothing.";
                else if (!Number(memory, Arguments.MinMemory, Arguments.MaxMemory, out _))
                    problem = $"Memory: the GB as a whole number, {Arguments.MinMemory} or more, or nothing.";
                else if (!Number(disk, Arguments.MinDisk, Arguments.MaxDisk, out _))
                    problem = $"Disk: the GB as a whole number from {Arguments.MinDisk} to {Arguments.MaxDisk}, or nothing.";
                else if (window.Text.Trim().Length > 0 && !Regex.IsMatch(window.Text.Trim(), Arguments.WindowPattern))
                    problem = "Window: width and height as in 1920x1080, or nothing.";
                if (problem != null && !hardware.Visible)
                    ShowMore(true);
            }
            if (problem != null)
                state.Set(new[] { new Line(Mark.Fail, problem) { Color = Ui.Bad } });
            else if (found == VmFound.Ready)
                state.Set(new[] { new Line(Mark.Ok, $"A VM named {vm} is installed in {S.Choices.Data} already. Setup keeps it, and installs the programs.") });
            else if (found == VmFound.Unfinished)
                state.Set(new[] { new Line(Mark.Ok, $"The installation of {vm} was stopped. Setup goes on with it.") });
            else
                state.Set(new Line[0]);
            PerformLayout();
            Changed();
        }

        public override bool Advance()
        {
            Choices c = S.Choices;
            c.Name = name.Text.Trim();
            c.Vm = !none.Checked || found == VmFound.Ready;
            string file = ipsw.Text.Trim().Trim('"');
            c.Ipsw = fromFile.Checked && !none.Checked ? (string.Equals(file, "latest", StringComparison.OrdinalIgnoreCase) ? "latest" : Path.GetFullPath(file)) : null;
            Number(cpus, 0, int.MaxValue, out c.Cpus);
            Number(memory, 0, int.MaxValue, out c.MemoryGiB);
            Number(disk, 0, int.MaxValue, out c.DiskGiB);
            c.Resolution = window.Text.Trim().Length > 0 ? window.Text.Trim() : null;
            return true;
        }
    }

    /// <summary>What Setup sets up in Windows, each with a line that says what it means.</summary>
    sealed class OptionsPage : Page
    {
        readonly CheckBox autostart = Check("Start vMac-M as I sign in to Windows");
        readonly CheckBox shortcuts = Check("Shortcuts for the VM on the desktop and in the Start menu");
        readonly CheckBox developer = Check("Developer tools");
        readonly CheckBox start = Check("Start macOS when Setup is done");
        readonly CheckBox portable = Check("Portable: change nothing in Windows");
        readonly Label portableNote = Ui.Note("", true);

        static CheckBox Check(string text) => new CheckBox { Text = text, AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 4, 0, 1) };

        public OptionsPage(WizardForm w) : base(w)
        {
            Add(autostart);
            Add(Ui.Note("It waits in the notification area and shares the clipboard with macOS. Setup puts vMac-M into the Start menu either way, " +
                        "and vmacmctl and vmacmsrvctl on the PATH of new terminals.", true));
            Add(shortcuts);
            Add(Ui.Note("A double-click on one starts macOS.", true));
            Add(developer);
            Add(Ui.Note("vMac-M's extension of Visual Studio 2022 and 2026, and Xcode's build service in the VMs. " +
                        "Settings > Developer tools in the Control Center turns them on later too.", true));
            Add(start);
            Add(Ui.Note("macOS opens in its own window and shows its setup.", true));
            Add(portable);
            Add(portableNote);
            portable.CheckedChanged += (s, e) => Sync();
        }

        public override string Title => "Options";
        public override string NextText => "Install";

        bool entered;

        public override void Opening()
        {
            Choices c = S.Choices;
            if (!entered)
            {
                entered = true;
                autostart.Checked = c.Autostart;
                shortcuts.Checked = c.Shortcuts;
                developer.Checked = c.DeveloperTools;
                start.Checked = c.StartMacos;
                portable.Checked = c.Portable;
            }
            portableNote.Text = "No Start menu, no PATH, no start at sign-in, no entry under Installed apps. The tools run by their paths, " +
                                $"as {Path.Combine(c.Data ?? "data", "bin", "vmacmctl.exe")}.";
            Sync();
        }

        void Sync()
        {
            Choices c = S.Choices;
            bool installs = c.Vm && (S.Sample || c.Folders.FindVm(c.Name) != VmFound.Ready);
            autostart.Enabled = developer.Enabled = !portable.Checked;
            shortcuts.Enabled = !portable.Checked && installs;
            start.Enabled = installs;
            PerformLayout();
        }

        /// <summary>For /render: the page as it is with Portable checked.</summary>
        public void SamplePortable(bool on) => portable.Checked = on;

        public override bool Advance()
        {
            Choices c = S.Choices;
            c.Portable = portable.Checked;
            c.Autostart = autostart.Checked;
            c.Shortcuts = shortcuts.Checked;
            c.DeveloperTools = developer.Checked && !portable.Checked;
            c.StartMacos = start.Checked && start.Enabled;
            return true;
        }
    }
}
