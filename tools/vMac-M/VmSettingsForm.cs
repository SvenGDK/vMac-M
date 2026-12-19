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

namespace VMacM.App
{
    /// <summary>A VM's or template's settings.</summary>
    sealed partial class VmSettingsForm : AppForm
    {
        readonly AppHost host;
        readonly Vm vm;
        readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };

        // General
        readonly TextBox name = new TextBox { Width = 320 };
        readonly TextBox description = new TextBox { Width = 320, Height = 60, Multiline = true, ScrollBars = ScrollBars.Vertical };
        readonly ComboBox group = new ComboBox { Width = 320 };
        readonly PictureBox icon = new PictureBox { Width = 48, Height = 48, SizeMode = PictureBoxSizeMode.Zoom };
        string iconChoice; // null: unchanged, "": vMac-M's, a file: that picture
        readonly ComboBox view = new ComboBox { Width = 220, DropDownStyle = ComboBoxStyle.DropDownList };
        readonly CheckBox fullScreen = new CheckBox { Text = "Its window covers the whole screen", AutoSize = true };
        readonly ComboBox autostart = new ComboBox { Width = 220, DropDownStyle = ComboBoxStyle.DropDownList };
        readonly NumericUpDown delay = new NumericUpDown { Width = 80, Minimum = 0, Maximum = 3600 };

        // Hardware
        readonly NumericUpDown cpus = new NumericUpDown { Width = 80, Minimum = 1 };
        readonly NumericUpDown memory = new NumericUpDown { Width = 100, Minimum = 4096, Increment = 1024 };
        readonly NumericUpDown displays = new NumericUpDown { Width = 80, Minimum = 1, Maximum = 4 };
        readonly TextBox resolution = new TextBox { Width = 160 };
        readonly ComboBox refresh = new ComboBox { Width = 220, DropDownStyle = ComboBoxStyle.DropDownList };
        readonly CheckBox displayRest = new CheckBox { Text = "One picture a second while nobody looks at the screen", AutoSize = true };
        readonly CheckBox keepCode = new CheckBox { Text = "Keep it for the next start", AutoSize = true };
        readonly CheckBox largePages = new CheckBox { Text = "Large pages, where Windows gives them to your account", AutoSize = true };
        // The rates the list offers, in hertz: 0 is the PC's screen's. A rate set by vmacmctl joins them.
        readonly List<int> refreshRates = new List<int> { 60, 120, 0 };
        readonly NumericUpDown ssh = new NumericUpDown { Width = 100, Minimum = 0, Maximum = 65535 };
        readonly ComboBox gpu = new ComboBox { Width = 320, DropDownStyle = ComboBoxStyle.DropDownList };
        // What the list offers before the graphics adapters of this PC, each with its rule (Picture.GpuRule).
        static readonly (string Text, string Rule)[] GpuRules =
        {
            ("Automatic", null),
            ("Automatic: the one of the window's screen", Picture.MonitorGpu),
            ("Automatic: the processor's own first", Picture.SavingGpu),
        };
        // The graphics adapters of this PC, as the list offers them after the rules.
        List<HostGpu> gpus = new List<HostGpu>();
        // In the order of Picture.Colors.
        readonly ComboBox colors = new ComboBox { Width = 220, DropDownStyle = ComboBoxStyle.DropDownList };
        // Its two words and a range of rates of one's own, such as 48-144.
        readonly ComboBox variable = new ComboBox { Width = 160 };

        // Sharing
        readonly CheckBox clipboard = new CheckBox { Text = "Copy and paste between Windows and macOS", AutoSize = true };
        readonly CheckBox docker = new CheckBox { Text = "macOS's docker command uses Docker Desktop on Windows", AutoSize = true };
        readonly ListView shares = new ListView { View = View.Details, FullRowSelect = true, Width = 520, Height = 150, HideSelection = false };

        // Devices
        readonly CheckedListBox readers = new CheckedListBox { Width = 520, Height = 90, CheckOnClick = true, HorizontalScrollbar = true };
        readonly CheckBox exclusive = new CheckBox { Text = "Windows does not use the cards while macOS has them", AutoSize = true };
        readonly CheckedListBox disks = new CheckedListBox { Width = 520, Height = 110, CheckOnClick = true, HorizontalScrollbar = true };
        List<HostDisk> hostDisks = new List<HostDisk>();

        // Backup
        readonly CheckBox rollback = new CheckBox { Text = "Rollback mode: every change to the disk is forgotten as macOS shuts down", AutoSize = true };
        readonly CheckBox history = new CheckBox { Text = "Back the VM up after each shutdown, for File History", AutoSize = true };

        // Advanced
        readonly TextBox qemuArgs = new TextBox { Width = 520, Height = 70, Multiline = true, ScrollBars = ScrollBars.Vertical };

        public VmSettingsForm(AppHost host, Vm vm)
        {
            this.host = host;
            this.vm = vm;
            vm.Reload();
            Text = vm.DisplayName + " - Settings";
            ClientSize = new Size(640, 560);
            MinimumSize = new Size(600, 480);

            tabs.TabPages.Add(Page("General", General()));
            tabs.TabPages.Add(Page("Hardware", Hardware()));
            tabs.TabPages.Add(Page("Sharing", Sharing()));
            tabs.TabPages.Add(Page("Coherence", Coherence()));
            tabs.TabPages.Add(Page("Devices", Devices()));
            tabs.TabPages.Add(Page("Backup and rollback", Backup()));
            tabs.TabPages.Add(Page("Advanced", Advanced()));
            var ok = new Button { Text = "OK" };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
            var apply = new Button { Text = "Apply" };
            ok.Click += (s, e) =>
            {
                if (Apply())
                    Close();
            };
            cancel.Click += (s, e) => Close();
            apply.Click += (s, e) => Apply();
            Controls.Add(tabs);
            Controls.Add(Buttons(apply, cancel, ok));
            AcceptButton = ok;
            CancelButton = cancel;
            LoadSettings();
        }

        static TabPage Page(string title, Control content)
        {
            var page = new TabPage(title) { AutoScroll = true, Padding = new Padding(6) };
            content.Dock = DockStyle.Top;
            page.Controls.Add(content);
            return page;
        }

        /// <summary>
        /// A label and its control, with a note under the control where it has one. The control
        /// sits in a panel of its own: a table cell would size it to the cell.
        /// </summary>
        static void Row(TableLayoutPanel grid, string label, Control control, string note = null)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 7, 12, 3) });
            var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            stack.Controls.Add(control);
            if (note != null)
            {
                // Beside the labels, a note has the window's width less theirs.
                Label n = Note(note);
                n.MaximumSize = new Size(460, 0);
                stack.Controls.Add(n);
            }
            grid.Controls.Add(stack);
        }

        Control General()
        {
            var g = Grid(2);
            Row(g, "Name", name);
            Row(g, "Description", description);
            Row(g, "Group", group, "The Control Center shows VMs of a group together.");
            var iconRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            var choose = new Button { Text = "Choose...", AutoSize = true };
            var reset = new Button { Text = "vMac-M's", AutoSize = true };
            choose.Click += (s, e) =>
            {
                using (var d = new OpenFileDialog { Filter = "Pictures (*.ico;*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.ico;*.png;*.jpg;*.jpeg;*.bmp;*.gif" })
                {
                    if (d.ShowDialog(this) != DialogResult.OK)
                        return;
                    iconChoice = d.FileName;
                    ShowPicture(d.FileName);
                }
            };
            reset.Click += (s, e) =>
            {
                iconChoice = "";
                ShowPicture(null);
            };
            iconRow.Controls.AddRange(new Control[] { icon, choose, reset });
            Row(g, "Icon", iconRow, "Its shortcuts, its window and the Control Center show it.");
            view.Items.AddRange(new object[] { "In its window", "In Coherence", "With no window" });
            Row(g, "Starts", view, "Coherence shows macOS's windows on the Windows desktop, each on its own.");
            Row(g, "Full screen", fullScreen, "Ctrl+Alt+Enter in the window brings it back, and makes it full screen again.");
            autostart.Items.AddRange(new object[] { "No", "When I sign in to Windows", "As Windows starts (vMac-M's service)" });
            var auto = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            auto.Controls.Add(autostart);
            auto.Controls.Add(new Label { Text = "after", AutoSize = true, Margin = new Padding(8, 7, 4, 0) });
            auto.Controls.Add(delay);
            auto.Controls.Add(new Label { Text = "seconds", AutoSize = true, Margin = new Padding(4, 7, 0, 0) });
            Row(g, "Starts with Windows", auto, "Delays start VMs one after another, so that Windows starts quickly.");
            return g;
        }

        const string LargePagesNote = "In pages of 2 MB the PC's processor finds an address of the VM's memory without a lookup in Windows' tables: " +
                                      "macOS runs faster. Windows keeps that memory for the VM while it runs.";

        Control Hardware()
        {
            var g = Grid(2);
            cpus.Maximum = Environment.ProcessorCount;
            memory.Maximum = Math.Max(4096, (long)(Native.Memory().TotalPhys / (1024 * 1024)) - 2048);
            Row(g, "Processors", cpus);
            Row(g, "Memory (MB)", memory);
            Row(g, "", largePages, LargePagesNote + (LargePages.Allowed ? "" : " Your account may not lock pages in memory yet: " +
                                                     "\"vmacmsrvctl large-pages on\" gives it the right, from your next sign-in to Windows."));
            Row(g, "Translated code", keepCode, "QEMU translates macOS's programs for the PC's processor as they run. Kept in the VM's folder, up to 4 GB, " +
                                                "a program's first run after a start of the VM takes less time.");
            Row(g, "Displays", displays, "Each display has a window of its own; Coherence shows the first.");
            Row(g, "Window size", resolution, "WIDTHxHEIGHT in points, such as 1920x1080; macOS follows the window's size.");
            Row(g, "Pictures a second", refresh, "macOS draws one for each while anything on its screen moves. More than 60 take its emulated processor longer than there is time: windows then follow the mouse later.");
            Row(g, "Display at rest", displayRest, "With no window, and in Coherence while no window of macOS is open, macOS draws next to nothing: the " +
                                                   "processors and the graphics adapter are free for builds. Turn it off for a VM whose jobs test Mac apps by their windows.");
            variable.Items.AddRange(new object[] { "auto", "off" });
            Row(g, "Variable refresh", variable, "On a G-SYNC, FreeSync or Adaptive-Sync screen that the window covers, each picture of macOS shows as it is ready. " +
                                                 "auto, off, or the screen's range of rates, such as 48-144, where Windows does not tell it.");
            colors.Items.AddRange(new object[] { "As the PC's screen", "sRGB", "Display P3" });
            Row(g, "Colors", colors, "On a screen with HDR or automatic color management on, macOS gets a Display P3 display and its colors reach the " +
                                     "screen whole. Choose Display P3 for a wide color screen that Windows does not manage.");
            Row(g, "Graphics adapter", gpu, "The adapter of this PC that draws macOS's screen and decodes and encodes its video. Automatic takes the only " +
                                            "one, or a graphics card before the processor's own. On a laptop with two, the one of the window's screen " +
                                            "saves the way of each picture from one to the other.");
            Row(g, "SSH from Windows", ssh, "localhost:NUMBER on Windows leads to macOS's SSH (Remote Login in macOS); 0 for none.");
            g.Controls.Add(new Label());
            g.Controls.Add(Note("Changes to the hardware take effect at the VM's next start."));
            return g;
        }

        Control Sharing()
        {
            var g = Grid(1);
            g.Controls.Add(clipboard);
            g.Controls.Add(docker);
            g.Controls.Add(Note("Docker Desktop must run on Windows. macOS gets the docker context vmac-m; install the docker command in macOS, " +
                                "with Homebrew for one: brew install docker."));
            g.Controls.Add(Caption("Folders of Windows that macOS shows under /Volumes", true));
            shares.Columns.Add("Name in macOS", LogicalToDeviceUnits(140));
            shares.Columns.Add("Folder", LogicalToDeviceUnits(250));
            shares.Columns.Add("Access", LogicalToDeviceUnits(110));
            g.Controls.Add(shares);
            var buttons = new FlowLayoutPanel { AutoSize = true };
            var add = new Button { Text = "Add...", AutoSize = true };
            var change = new Button { Text = "Change...", AutoSize = true };
            var remove = new Button { Text = "Remove", AutoSize = true };
            add.Click += (s, e) => EditShare(null);
            change.Click += (s, e) =>
            {
                if (shares.SelectedItems.Count > 0)
                    EditShare(shares.SelectedItems[0]);
            };
            shares.DoubleClick += (s, e) =>
            {
                if (shares.SelectedItems.Count > 0)
                    EditShare(shares.SelectedItems[0]);
            };
            remove.Click += (s, e) =>
            {
                foreach (ListViewItem i in shares.SelectedItems)
                    shares.Items.Remove(i);
            };
            buttons.Controls.AddRange(new Control[] { add, change, remove });
            g.Controls.Add(buttons);
            g.Controls.Add(Note("Xcode, Swift and other tools build in shared folders as on a Mac's own disk: they map files to memory there too."));
            return g;
        }

        void EditShare(ListViewItem item)
        {
            string folder = item?.SubItems[1].Text;
            if (item == null)
            {
                folder = FolderPicker.Pick(this, "The folder of Windows that macOS shows", null, "Share");
                if (folder == null)
                    return;
            }
            string shareName = PromptForm.Ask(this, "Shared folder", "Its name in macOS (/Volumes/NAME):", item?.Text ?? Path.GetFileName(folder.TrimEnd('\\')));
            if (string.IsNullOrEmpty(shareName))
                return;
            bool readOnly = MessageBox.Show(this, "May macOS change the files in it?\n\nYes: macOS reads and writes. No: macOS only reads.", "Shared folder",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.No;
            if (item == null)
            {
                item = new ListViewItem(new[] { "", "", "" });
                shares.Items.Add(item);
            }
            item.Text = shareName;
            item.SubItems[1].Text = folder;
            item.SubItems[2].Text = readOnly ? "read only" : "read and write";
        }

        Control Devices()
        {
            var g = Grid(1);
            g.Controls.Add(Caption("Smart cards", true));
            g.Controls.Add(Note("macOS gets the card in each reader checked here: YubiKeys and other security keys, CAC and PIV cards, tokens. " +
                                "Its Keychain and Safari use them as on a Mac."));
            g.Controls.Add(readers);
            g.Controls.Add(exclusive);
            g.Controls.Add(Caption("Drives of this PC", true));
            g.Controls.Add(Note("A drive checked here is macOS's own internal disk while the VM runs; an APFS drive of a Mac works too. " +
                                "Windows takes it offline for that time and asks for administrator rights at each start."));
            g.Controls.Add(disks);
            disks.ItemCheck += (s, e) =>
            {
                if (e.NewValue == CheckState.Checked && e.Index < hostDisks.Count && hostDisks[e.Index].DiskRefusal != null)
                    e.NewValue = CheckState.Unchecked;
            };
            return g;
        }

        Control Backup()
        {
            var g = Grid(1);
            g.Controls.Add(rollback);
            g.Controls.Add(Note("For tests and training: macOS starts each time as it was when rollback mode came on."));
            g.Controls.Add(history);
            string state = Backups.FileHistoryOn ? "File History is on: it keeps the backups on its drive." :
                "File History is off: turn it on in Control Panel > File History to keep the backups on another drive.";
            g.Controls.Add(Note($"Backups go to {Backups.FolderOf(vm)}, in pieces of which only the changed ones are written again. {state}"));
            if (!string.IsNullOrEmpty(vm.Settings.LastBackup))
                g.Controls.Add(Note("Last backup: " + vm.Settings.LastBackup.Replace('T', ' ')));
            return g;
        }

        Control Advanced()
        {
            var g = Grid(1);
            g.Controls.Add(Caption("More QEMU arguments", true));
            g.Controls.Add(Note("One string, quoted as a POSIX shell quotes; vMac-M adds them after its own."));
            g.Controls.Add(qemuArgs);
            g.Controls.Add(Caption("Folder", true));
            var folder = new LinkLabel { Text = vm.Dir, AutoSize = true, MaximumSize = new Size(520, 0) };
            folder.LinkClicked += (s, e) => Actions.OpenFolder(vm.Dir);
            g.Controls.Add(folder);
            return g;
        }

        void ShowPicture(string file)
        {
            icon.Image?.Dispose();
            try
            {
                if (string.IsNullOrEmpty(file))
                    icon.Image = new Icon(AppHost.AppIcon, 48, 48).ToBitmap();
                else if (file.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                    icon.Image = new Icon(file, 48, 48).ToBitmap();
                else
                    using (var s = new MemoryStream(File.ReadAllBytes(file)))
                        icon.Image = new Bitmap(Image.FromStream(s));
            }
            catch (Exception e) when (e is ArgumentException || e is IOException)
            {
                icon.Image = null;
            }
        }

        void LoadSettings()
        {
            VmSettings s = vm.Settings;
            name.Text = vm.DisplayName;
            description.Text = s.Description ?? "";
            group.Items.AddRange(Vm.All(true).Select(v => v.Settings.Group).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().OrderBy(x => x).ToArray());
            group.Text = s.Group ?? "";
            ShowPicture(vm.IconFile);
            view.SelectedIndex = Math.Max(0, Array.IndexOf(Launcher.Views, s.StartupView));
            fullScreen.Checked = s.FullScreen;
            autostart.SelectedIndex = s.Autostart == "logon" ? 1 : s.Autostart == "service" ? 2 : 0;
            delay.Value = Math.Min(delay.Maximum, Math.Max(0, s.StartupDelay));

            cpus.Value = Math.Max(cpus.Minimum, Math.Min(cpus.Maximum, vm.Cpus));
            memory.Value = Math.Max(memory.Minimum, Math.Min(memory.Maximum, vm.MemoryMiB));
            displays.Value = Math.Max(1, Math.Min(4, vm.Displays));
            resolution.Text = vm.Resolution ?? "";
            if (!refreshRates.Contains(s.DisplayRefresh))
                refreshRates.Insert(0, s.DisplayRefresh);
            refresh.Items.Clear();
            foreach (int hz in refreshRates)
                refresh.Items.Add(hz == 0 ? "As many as the PC's screen shows" : hz == VmSettings.DefaultDisplayRefresh ? $"{hz} (recommended)" : hz.ToString(CultureInfo.InvariantCulture));
            refresh.SelectedIndex = refreshRates.IndexOf(s.DisplayRefresh);
            displayRest.Checked = s.DisplayRest;
            keepCode.Checked = s.KeepCode;
            largePages.Checked = s.LargePages;
            ssh.Value = vm.SshPort ?? 0;
            gpu.Items.Clear();
            gpu.Items.AddRange(GpuRules.Select(r => (object)r.Text).ToArray());
            try
            {
                gpus = HostGpus.All();
            }
            catch (VMacException e)
            {
                Log.Warn("graphics adapters: " + e.Message);
                gpus = new List<HostGpu>();
            }
            foreach (HostGpu a in gpus)
                gpu.Items.Add(a.Name);
            HostGpu chosen = HostGpus.Of(vm, gpus);
            gpu.SelectedIndex = chosen != null ? gpus.IndexOf(chosen) + GpuRules.Length : GpuRuleIndex(vm);
            colors.SelectedIndex = Math.Max(0, Array.IndexOf(Picture.Colors, s.DisplayColors));
            variable.Text = s.VariableRefresh;
            bool template = vm.IsTemplate;
            foreach (Control c in new Control[] { cpus, memory, displays, resolution, refresh, variable, colors, ssh, gpu })
                c.Enabled = !template;

            clipboard.Checked = s.ShareClipboard;
            docker.Checked = s.ShareDocker;
            LoadCoherence(s);
            foreach (SharedFolder f in s.SharedFolders)
                shares.Items.Add(new ListViewItem(new[] { f.Name, f.Path, f.ReadOnly ? "read only" : "read and write" }));

            var present = HostDevices.SmartCardReaders();
            readers.Items.Add("Every reader (*)", s.SmartCardReaders.Contains("*"));
            foreach (string r in present.Union(s.SmartCardReaders.Where(x => x != "*"), StringComparer.OrdinalIgnoreCase))
                readers.Items.Add(r, s.SmartCardReaders.Any(x => string.Equals(x, r, StringComparison.OrdinalIgnoreCase)));
            exclusive.Checked = s.SmartCardExclusive;

            try
            {
                hostDisks = HostDevices.Disks();
            }
            catch (VMacException e)
            {
                hostDisks = new List<HostDisk>();
                disks.Items.Add(e.Message);
            }
            foreach (HostDisk d in hostDisks)
            {
                string owner = Vm.All(true).FirstOrDefault(v => v.Name != vm.Name && v.Settings.PhysicalDisks.Any(p => p.UniqueId == d.UniqueId))?.DisplayName;
                string text = $"{d.Name}, {Cli.Output.Bytes(d.Size)}, {d.Bus}" + (d.Holds.Length > 0 ? $" ({d.Holds})" : "") +
                              (d.DiskRefusal != null ? $": not for macOS, {d.DiskRefusal}" : owner != null ? $": {owner}'s" : "");
                disks.Items.Add(text, s.PhysicalDisks.Any(p => p.UniqueId == d.UniqueId));
            }

            rollback.Checked = s.RollbackMode;
            history.Checked = s.FileHistoryBackup;
            string own = Path.Combine(vm.Dir, "vmac-extra-args.txt");
            qemuArgs.Text = File.Exists(own) ? string.Join(" ", File.ReadAllLines(own).Where(l => l.Length > 0).Select(ShellQuote)) : "";
        }

        static string ShellQuote(string a) => a.Length > 0 && a.All(c => char.IsLetterOrDigit(c) || "-_=,.:/\\+".IndexOf(c) >= 0) ? a : "'" + a.Replace("'", "'\\''") + "'";

        bool Apply()
        {
            try
            {
                ApplyNow();
                host.Refresh();
                return true;
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            {
                MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        void ApplyNow()
        {
            if (name.Text.Trim().Length == 0)
                throw new VMacException("Give the VM a name.");
            if (resolution.Text.Trim().Length > 0 && !Regex.IsMatch(resolution.Text.Trim(), @"^\d{3,5}x\d{3,5}(,\d{3,5}x\d{3,5}){0,3}$"))
                throw new VMacException("The window size is WIDTHxHEIGHT, such as 1920x1080.");
            var folders = new List<SharedFolder>();
            foreach (ListViewItem i in shares.Items)
            {
                if (!Directory.Exists(i.SubItems[1].Text))
                    throw new VMacException($"There is no folder {i.SubItems[1].Text}.");
                if (folders.Any(f => string.Equals(f.Name, i.Text, StringComparison.OrdinalIgnoreCase)))
                    throw new VMacException($"Two shared folders are named {i.Text}.");
                folders.Add(new SharedFolder { Name = i.Text, Path = Path.GetFullPath(i.SubItems[1].Text), ReadOnly = i.SubItems[2].Text == "read only" });
            }
            if (Picture.VariableRefresh(variable.Text) == null)
                throw new VMacException("Variable refresh is auto, off, or a range of rates such as 48-144.");
            int port = (int)ssh.Value;
            if (port != 0 && Vm.All(true).Any(v => v.Name != vm.Name && v.SshPort == port))
                throw new VMacException($"Another VM has {port} for its SSH already.");
            var chosenDisks = new List<PhysicalDiskEntry>();
            for (int i = 0; i < hostDisks.Count; i++)
            {
                if (!disks.GetItemChecked(i))
                    continue;
                HostDisk d = hostDisks[i];
                Vm other = Vm.All(true).FirstOrDefault(v => v.Name != vm.Name && v.Settings.PhysicalDisks.Any(p => p.UniqueId == d.UniqueId));
                if (other != null)
                    throw new VMacException($"{other.DisplayName} has {d.Name} already: a drive is one VM's alone.");
                chosenDisks.Add(new PhysicalDiskEntry { UniqueId = d.UniqueId, Name = d.Name, Size = d.Size });
            }
            // drives that are not plugged in now stay the VM's
            vm.Reload();
            chosenDisks.AddRange(vm.Settings.PhysicalDisks.Where(p => hostDisks.All(d => d.UniqueId != p.UniqueId)));

            // reims-ctl's settings first: where it refuses one, nothing changes.
            var reims = new List<string>();
            bool picture = false;
            if (!vm.IsTemplate)
            {
                if (cpus.Value != vm.Cpus)
                    reims.AddRange(new[] { "--cpus", ((int)cpus.Value).ToString(CultureInfo.InvariantCulture) });
                if (memory.Value != vm.MemoryMiB)
                    reims.AddRange(new[] { "--memory", ((int)memory.Value).ToString(CultureInfo.InvariantCulture) + "M" });
                if (displays.Value != vm.Displays)
                    reims.AddRange(new[] { "--displays", ((int)displays.Value).ToString(CultureInfo.InvariantCulture) });
                if (resolution.Text.Trim().Length > 0 && resolution.Text.Trim() != (vm.Resolution ?? ""))
                    reims.AddRange(new[] { "--resolution", resolution.Text.Trim() });
                if (port != (vm.SshPort ?? 0))
                    reims.AddRange(new[] { "--ssh-port", port.ToString(CultureInfo.InvariantCulture) });
                int adapter = gpu.SelectedIndex - GpuRules.Length;
                HostGpu now = HostGpus.Of(vm, gpus), wanted = adapter >= 0 && adapter < gpus.Count ? gpus[adapter] : null;
                // An adapter the VM is set to that this PC lacks now stays the VM's until another is chosen.
                if (wanted != now && !(wanted == null && now == null && HostGpus.Chosen(vm) != null && gpu.SelectedIndex < 0))
                    reims.AddRange(new[] { "--gpu", wanted == null ? "auto" : wanted.Number.ToString(CultureInfo.InvariantCulture) });
                string rule = gpu.SelectedIndex >= 0 && adapter < 0 ? GpuRules[gpu.SelectedIndex].Rule : null;
                string refreshes = Picture.VariableRefresh(variable.Text);
                string tint = Picture.Colors[Math.Max(0, colors.SelectedIndex)];
                picture = rule != vm.Settings.GpuRule || refreshes != vm.Settings.VariableRefresh || tint != vm.Settings.DisplayColors;
                (vm.Settings.GpuRule, vm.Settings.VariableRefresh, vm.Settings.DisplayColors) = (rule, refreshes, tint);
                if (reims.Count > 0)
                    VmControl.Set(vm, reims.ToArray());
            }

            VmSettings s = vm.Settings;
            bool renamed = s.DisplayName != name.Text.Trim();
            s.DisplayName = name.Text.Trim();
            s.Description = description.Text.Trim().Length > 0 ? description.Text.Trim() : null;
            s.Group = group.Text.Trim().Length > 0 ? group.Text.Trim() : null;
            s.StartupView = Launcher.Views[Math.Max(0, view.SelectedIndex)];
            s.FullScreen = fullScreen.Checked;
            if (refresh.SelectedIndex >= 0)
                s.DisplayRefresh = refreshRates[refresh.SelectedIndex];
            s.DisplayRest = displayRest.Checked;
            // What was kept goes at once where the VM is off; QEMU has the file open while it runs.
            if (s.KeepCode && !keepCode.Checked && !vm.IsRunning)
                vm.DeleteCode();
            s.KeepCode = keepCode.Checked;
            s.LargePages = largePages.Checked;
            s.Autostart = autostart.SelectedIndex == 1 ? "logon" : autostart.SelectedIndex == 2 ? "service" : "off";
            s.StartupDelay = (int)delay.Value;
            s.ShareClipboard = clipboard.Checked;
            s.ShareDocker = docker.Checked;
            SaveCoherence(s);
            s.SharedFolders = folders;
            s.SmartCardReaders = readers.CheckedItems.Cast<string>().Select(r => r == "Every reader (*)" ? "*" : r).ToList();
            s.SmartCardExclusive = exclusive.Checked;
            s.PhysicalDisks = chosenDisks;
            s.RollbackMode = rollback.Checked;
            bool historyOn = history.Checked && !s.FileHistoryBackup;
            s.FileHistoryBackup = history.Checked;
            vm.Save();
            if (historyOn)
                Backups.EnsureLibrary(Backups.Root);
            File.WriteAllLines(Path.Combine(vm.Dir, "vmac-extra-args.txt"), ShellWords(qemuArgs.Text));
            if (iconChoice != null)
                Icons.SetVmIcon(vm, iconChoice.Length == 0 ? null : iconChoice);
            else if (renamed)
                Shortcuts.Refresh(vm);
            if (s.Autostart == "logon" && !Setup.Autostart)
                Setup.SetAutostart(true);
            if (s.Autostart == "service" && !Service.IsInstalled &&
                Actions.Confirm(this, "VMs that start as Windows starts need vMac-M's service. Install it now? Windows asks for administrator rights."))
                ProgressForm.Run(this, "Installing the service", (p, c) => Actions.Elevated("service", "install"));
            Text = vm.DisplayName + " - Settings";
            if (vm.IsRunning && (reims.Count > 0 || picture))
                MessageBox.Show(this, "The hardware changes take effect at the VM's next start.", "vMac-M");
        }

        // The place in the list of what the VM is set to without an adapter: a rule, or none where its adapter is not in this PC now.
        static int GpuRuleIndex(Vm vm) => HostGpus.Chosen(vm) != null ? -1 :
            Math.Max(0, Array.FindIndex(GpuRules, r => r.Rule == Picture.GpuRule(vm.Settings.GpuRule)));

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
                throw new VMacException("The QEMU arguments have a quote that is not closed.");
            if (inWord)
                words.Add(w.ToString());
            return words;
        }
    }
}
