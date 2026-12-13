// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace VMacM.App
{
    /// <summary>The Control Center: every VM, template and archived VM, and what to do with them.</summary>
    sealed class ControlCenter : AppForm
    {
        readonly AppHost host;
        readonly ListView list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Tile,
            MultiSelect = false,
            HideSelection = false,
            FullRowSelect = true,
            ShowGroups = true,
            BorderStyle = BorderStyle.None,
        };
        readonly ImageList images = new ImageList { ColorDepth = ColorDepth.Depth32Bit };
        readonly ToolStripTextBox search = new ToolStripTextBox { Alignment = ToolStripItemAlignment.Right, ToolTipText = "Search" };
        readonly ToolStripStatusLabel statusText = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        readonly Timer timer = new Timer { Interval = 2000 };
        readonly ToolStrip bar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 2, 6, 2) };
        readonly MenuStrip menu = new MenuStrip();
        bool refreshQueued;

        enum Kind { Vm, Template, Archive }

        sealed class Entry
        {
            public Kind Kind;
            public Vm Vm;
            public ArchiveInfo Archive;
            public string Key => (Kind == Kind.Archive ? "arc:" + Archive.Name : (Kind == Kind.Template ? "tpl:" : "vm:") + Vm.Name);
        }

        public ControlCenter(AppHost host)
        {
            this.host = host;
            Text = "vMac-M Control Center";
            ClientSize = new Size(980, 620);
            MinimumSize = new Size(640, 400);

            int iconSize = LogicalToDeviceUnits(48);
            images.ImageSize = new Size(iconSize, iconSize);
            list.LargeImageList = images;
            list.TileSize = new Size(LogicalToDeviceUnits(330), LogicalToDeviceUnits(72));
            list.Columns.Add("Name");
            list.Columns.Add("Status");
            list.Columns.Add("Details");
            list.DoubleClick += (s, e) => Primary();
            list.SelectedIndexChanged += (s, e) => UpdateCommands();
            list.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                    Primary();
                else if (e.KeyCode == Keys.Delete)
                    Delete();
            };
            list.ContextMenuStrip = new ContextMenuStrip();
            list.ContextMenuStrip.Opening += (s, e) =>
            {
                FillVmMenu(list.ContextMenuStrip.Items);
                e.Cancel = list.ContextMenuStrip.Items.Count == 0;
            };

            BuildMenu();
            BuildBar();
            var statusBar = new StatusStrip();
            statusBar.Items.Add(statusText);
            Controls.Add(list);
            Controls.Add(bar);
            Controls.Add(menu);
            Controls.Add(statusBar);
            MainMenuStrip = menu;

            search.TextChanged += (s, e) => RefreshList();
            host.Changed += QueueRefresh;
            timer.Tick += (s, e) => RefreshList();
            timer.Start();
            RefreshList();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            host.Changed -= QueueRefresh;
            timer.Dispose();
            base.OnFormClosed(e);
        }

        void QueueRefresh()
        {
            if (refreshQueued || IsDisposed)
                return;
            refreshQueued = true;
            BeginInvoke((Action)(() =>
            {
                refreshQueued = false;
                RefreshList();
            }));
        }

        // ------------------------------------------------------------- the list

        Entry Selected => list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag as Entry : null;
        Vm SelectedVm => Selected?.Kind == Kind.Vm ? Selected.Vm : null;

        void RefreshList()
        {
            List<Entry> entries;
            try
            {
                entries = Vm.All(true).Select(v => new Entry { Kind = Kind.Vm, Vm = v })
                    .Concat(Vm.Templates().Select(v => new Entry { Kind = Kind.Template, Vm = v }))
                    .Concat(Archives.All().Select(a => new Entry { Kind = Kind.Archive, Archive = a })).ToList();
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
            {
                statusText.Text = e.Message;
                return;
            }
            string filter = search.Text.Trim();
            if (filter.Length > 0)
                entries = entries.Where(e => Matches(e, filter)).ToList();
            string selectedKey = Selected?.Key;

            list.BeginUpdate();
            try
            {
                var groups = new Dictionary<string, ListViewGroup>();
                ListViewGroup GroupOf(string name)
                {
                    if (!groups.TryGetValue(name, out ListViewGroup g))
                    {
                        g = list.Groups.Cast<ListViewGroup>().FirstOrDefault(x => x.Header == name) ?? new ListViewGroup(name, name);
                        if (!list.Groups.Contains(g))
                            list.Groups.Add(g);
                        groups[name] = g;
                    }
                    return g;
                }
                var keep = new HashSet<string>();
                foreach (Entry e in entries.OrderBy(e => e.Kind).ThenBy(e => e.Kind == Kind.Vm ? e.Vm.Settings.Group ?? "" : "")
                             .ThenBy(e => e.Kind == Kind.Archive ? e.Archive.DisplayName : e.Vm.DisplayName, StringComparer.CurrentCultureIgnoreCase))
                {
                    keep.Add(e.Key);
                    ListViewItem item = list.Items.ContainsKey(e.Key) ? list.Items[e.Key] : list.Items.Add(new ListViewItem { Name = e.Key });
                    item.Tag = e;
                    item.ImageKey = IconKey(e);
                    string group = e.Kind == Kind.Template ? "Templates" : e.Kind == Kind.Archive ? "Archived" :
                        string.IsNullOrWhiteSpace(e.Vm.Settings.Group) ? "Virtual machines" : e.Vm.Settings.Group;
                    item.Group = GroupOf(group);
                    string[] texts = Texts(e);
                    item.Text = texts[0];
                    while (item.SubItems.Count < 3)
                        item.SubItems.Add("");
                    item.SubItems[1].Text = texts[1];
                    item.SubItems[2].Text = texts[2];
                    item.ToolTipText = e.Kind == Kind.Vm ? e.Vm.Settings.Description : null;
                }
                foreach (ListViewItem item in list.Items.Cast<ListViewItem>().Where(i => !keep.Contains(i.Name)).ToList())
                    list.Items.Remove(item);
                foreach (ListViewGroup g in list.Groups.Cast<ListViewGroup>().Where(g => g.Items.Count == 0).ToList())
                    list.Groups.Remove(g);
                if (selectedKey != null && list.Items.ContainsKey(selectedKey))
                    list.Items[selectedKey].Selected = true;
                else if (list.SelectedItems.Count == 0 && list.Items.Count > 0)
                    list.Items[0].Selected = true;
            }
            finally
            {
                list.EndUpdate();
            }
            var mem = Native.Memory();
            int running = entries.Count(e => e.Kind == Kind.Vm && e.Vm.IsRunning);
            int vms = entries.Count(e => e.Kind == Kind.Vm);
            statusText.Text = vms == 0 && filter.Length == 0 ? "No VM yet: File > New VM installs macOS." :
                $"{running} of {vms} VMs running   ·   {Cli.Output.Bytes((long)mem.AvailPhys)} of {Cli.Output.Bytes((long)mem.TotalPhys)} memory available";
            UpdateCommands();
        }

        static bool Matches(Entry e, string filter)
        {
            string[] fields = e.Kind == Kind.Archive
                ? new[] { e.Archive.Name, e.Archive.DisplayName }
                : new[] { e.Vm.Name, e.Vm.DisplayName, e.Vm.Settings.Group, e.Vm.Settings.Description };
            return fields.Any(f => f != null && f.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0);
        }

        string[] Texts(Entry e)
        {
            if (e.Kind == Kind.Archive)
                return new[] { e.Archive.DisplayName, "Archived " + (e.Archive.Archived ?? "").Replace('T', ' '), Cli.Output.Bytes(e.Archive.ArchiveBytes) + " packed" };
            Vm vm = e.Vm;
            string hardware = $"{vm.Cpus} processors · {vm.MemoryMiB / 1024.0:0.#} GB memory";
            if (e.Kind == Kind.Template)
                return new[] { vm.DisplayName, "Template", hardware };
            string state;
            if (!vm.IsReady)
                state = "Not installed yet";
            else if (host.BackingUp(vm))
                state = "Backing up...";
            else if (vm.IsRunning)
            {
                VmSession s = host.SessionOf(vm);
                string run = VmControl.RunState(vm);
                state = run == "paused" ? "Paused" : host.InCoherence(vm) ? "Running in Coherence" :
                    ServiceMark.IsSet(vm) ? "Running in the service" : s != null && s.AgentReady ? "Running" : "Starting";
            }
            else
                state = "Shut down";
            return new[] { vm.DisplayName, state, hardware };
        }

        string IconKey(Entry e)
        {
            string file = e.Kind == Kind.Archive ? null : e.Vm.IconFile;
            string key = file != null ? "file:" + file + ":" + File.GetLastWriteTimeUtc(file).Ticks : "default";
            if (!images.Images.ContainsKey(key))
            {
                try
                {
                    using (var icon = file != null ? new Icon(file, images.ImageSize) : new Icon(AppHost.AppIcon, images.ImageSize))
                        images.Images.Add(key, icon.ToBitmap());
                }
                catch (Exception ex) when (ex is ArgumentException || ex is IOException)
                {
                    return "default";
                }
            }
            return key;
        }

        // -------------------------------------------------------------- commands

        ToolStripButton startButton, stopButton, coherenceButton, windowButton, settingsButton, cloneButton, deleteButton;

        void BuildBar()
        {
            ToolStripButton Button(string text, Action a)
            {
                var b = new ToolStripButton(text) { DisplayStyle = ToolStripItemDisplayStyle.Text, Padding = new Padding(4, 2, 4, 2) };
                b.Click += (s, e) => Run(a);
                bar.Items.Add(b);
                return b;
            }
            Button("New VM", NewVm);
            bar.Items.Add(new ToolStripSeparator());
            startButton = Button("Start", Primary);
            stopButton = Button("Shut down", () => Actions.Stop(host, SelectedVm, false));
            coherenceButton = Button("Coherence", () => host.SetView(SelectedVm, "coherence"));
            windowButton = Button("Window", () => host.SetView(SelectedVm, "window"));
            bar.Items.Add(new ToolStripSeparator());
            settingsButton = Button("Settings", OpenSettings);
            cloneButton = Button("Clone", () => Clone(false, false));
            deleteButton = Button("Delete", Delete);
            bar.Items.Add(search);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            search.Control.Width = LogicalToDeviceUnits(170);
            Win32.SendMessage(search.Control.Handle, 0x1501 /* EM_SETCUEBANNER */, (IntPtr)1, "Search");
        }

        void UpdateCommands()
        {
            Entry e = Selected;
            Vm vm = SelectedVm;
            bool running = vm?.IsRunning == true;
            startButton.Text = e?.Kind == Kind.Archive ? "Unarchive" : e?.Kind == Kind.Template ? "New VM from it" : running ? "Show" : "Start";
            startButton.Enabled = e != null;
            stopButton.Enabled = running;
            coherenceButton.Enabled = running && !host.InCoherence(vm);
            windowButton.Enabled = running && host.InCoherence(vm);
            settingsButton.Enabled = e != null && e.Kind != Kind.Archive;
            cloneButton.Enabled = e != null && e.Kind != Kind.Archive && !running;
            deleteButton.Enabled = e != null && !running;
        }

        void Run(Action a)
        {
            try
            {
                a();
            }
            catch (Exception ex) when (ex is VMacException || ex is IOException || ex is UnauthorizedAccessException)
            {
                AppHost.Fail(ex);
            }
            RefreshList();
        }

        /// <summary>Enter or a double click: start, show, unarchive or make a VM of a template.</summary>
        void Primary()
        {
            Entry e = Selected;
            if (e == null)
                return;
            switch (e.Kind)
            {
                case Kind.Archive:
                    Unarchive(e.Archive);
                    return;
                case Kind.Template:
                    Clone(true, false);
                    return;
            }
            Vm vm = e.Vm;
            if (!vm.IsReady)
            {
                NewVm(vm.Name);
                return;
            }
            if (vm.IsRunning)
            {
                host.SetView(vm, host.ViewOf(vm) == "coherence" ? "coherence" : "window");
                if (!host.InCoherence(vm))
                    ShowVmWindow(vm);
                return;
            }
            host.StartVm(vm);
        }

        static void ShowVmWindow(Vm vm)
        {
            int? pid = vm.Pid;
            if (pid == null)
                return;
            foreach (IntPtr h in Win32.WindowsOf(pid.Value))
            {
                if (Win32.IsIconic(h))
                    Win32.ShowWindow(h, Win32.SW_RESTORE);
                Win32.SetForegroundWindow(h);
                return;
            }
        }

        void FillVmMenu(ToolStripItemCollection items)
        {
            items.Clear();
            Entry e = Selected;
            if (e == null)
                return;
            void Add(string text, Action a, bool enabled = true) => items.Add(new ToolStripMenuItem(text, null, (s, x) => Run(a)) { Enabled = enabled });
            if (e.Kind == Kind.Archive)
            {
                Add("Unarchive", () => Unarchive(e.Archive));
                Add("Open its folder", () => Actions.OpenFolder(e.Archive.Dir));
                items.Add(new ToolStripSeparator());
                Add("Delete...", Delete);
                return;
            }
            Vm vm = e.Vm;
            if (e.Kind == Kind.Template)
            {
                Add("New VM from it...", () => Clone(true, false));
                Add("Make it a VM again", () => Clones.ConvertToVm(vm));
                Add("Settings...", OpenSettings);
                Add("Open its folder", () => Actions.OpenFolder(vm.Dir));
                items.Add(new ToolStripSeparator());
                Add("Delete...", Delete);
                return;
            }
            bool running = vm.IsRunning;
            if (running)
            {
                Add("Show in its window", () => { host.SetView(vm, "window"); ShowVmWindow(vm); });
                Add("Show in full screen", () => { host.SetView(vm, "window"); ShowVmWindow(vm); VmWindow.SetFullScreen(vm, true); });
                Add("Coherence", () => host.SetView(vm, "coherence"), !host.InCoherence(vm));
                items.Add(new ToolStripSeparator());
                Add("Shut down", () => Actions.Stop(host, vm, false));
                Add("Restart", () => VmControl.Restart(vm));
                bool paused = VmControl.RunState(vm) == "paused";
                Add(paused ? "Resume" : "Pause", () => { if (paused) VmControl.Resume(vm); else VmControl.Pause(vm); });
                Add("Reset", () =>
                {
                    if (Actions.Confirm(this, $"Reset {vm.DisplayName}? macOS does not shut down first: what is not saved is lost."))
                        VmControl.Reset(vm);
                });
                Add("Turn off", () =>
                {
                    if (Actions.Confirm(this, $"Turn {vm.DisplayName} off at once? macOS does not shut down first: what is not saved is lost."))
                        Actions.Stop(host, vm, true);
                });
                items.Add(new ToolStripSeparator());
                Add("Open a file in macOS...", () =>
                {
                    using (var d = new OpenFileDialog { Title = "Open in " + vm.DisplayName, Multiselect = true, CheckFileExists = true })
                        if (d.ShowDialog(this) == DialogResult.OK)
                            host.OpenFiles(vm, null, d.FileNames);
                });
                Add("Save a picture of its screen", () =>
                {
                    string file = ScreenPicture.DefaultFile(vm);
                    ScreenPicture.Save(vm, file);
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + file + "\"")?.Dispose();
                });
                Add("Ask macOS for permissions", () => host.AskPermissions(vm));
                Add("Put vMac-M's tools into macOS again", () => ProgressForm.Run(this, "vMac-M's tools", (p, c) =>
                {
                    using (var qga = new QgaClient(vm, 30000))
                        GuestTools.Install(qga, t => p(t, -1));
                }));
            }
            else
            {
                Add("Start in its window", () => host.StartVm(vm, "window"), vm.IsReady);
                Add("Start in Coherence", () => host.StartVm(vm, "coherence"), vm.IsReady);
                Add("Start with no window", () => host.StartVm(vm, "headless"), vm.IsReady);
            }
            items.Add(new ToolStripSeparator());
            Add("Settings...", OpenSettings);
            Add("Snapshots...", () => new SnapshotsForm(vm).ShowDialog(this));
            Add("USB devices...", () =>
            {
                using (var f = new UsbForm(vm))
                    f.ShowDialog(this);
            });
            var more = new ToolStripMenuItem("Clone");
            more.DropDownItems.Add("Clone...", null, (s, x) => Run(() => Clone(false, false)));
            more.DropDownItems.Add("Linked clone...", null, (s, x) => Run(() => Clone(true, false)));
            more.DropDownItems.Add("Make a template of it...", null, (s, x) => Run(() => Clone(true, true)));
            more.DropDownItems.Add("Turn it into a template", null, (s, x) => Run(() =>
            {
                if (Actions.Confirm(this, $"Turn {vm.DisplayName} into a template? It no longer starts; new VMs come from it."))
                    Clones.ConvertToTemplate(vm);
            }));
            more.Enabled = !running;
            items.Add(more);
            Add("Back up now", () => ProgressForm.Run(this, $"Backing up {vm.DisplayName}", (p, c) =>
            {
                Backups.Backup(vm, p, c);
            }, true, () => MessageBox.Show(this, $"{vm.DisplayName} is backed up in {Backups.FolderOf(vm)}." +
                (Backups.FileHistoryOn ? " File History keeps it." : " Turn on File History to keep copies on another drive."), "vMac-M")), !running);
            Add("Archive", () => Archive(vm), !running);
            Add("Open its folder", () => Actions.OpenFolder(vm.Dir));
            items.Add(new ToolStripSeparator());
            Add("Delete...", Delete, !running);
        }

        void BuildMenu()
        {
            var file = new ToolStripMenuItem("File");
            file.DropDownItems.Add("New VM...", null, (s, e) => Run(NewVm));
            file.DropDownItems.Add("Restore from a backup...", null, (s, e) => Run(Restore));
            file.DropDownItems.Add(new ToolStripSeparator());
            file.DropDownItems.Add("Close window", null, (s, e) => Close());
            file.DropDownItems.Add("Quit vMac-M", null, (s, e) => host.Quit());
            var vmMenu = new ToolStripMenuItem("VM");
            vmMenu.DropDownOpening += (s, e) => FillVmMenu(vmMenu.DropDownItems);
            vmMenu.DropDownItems.Add("(none)");
            var tools = new ToolStripMenuItem("Tools");
            tools.DropDownItems.Add("Disk cleanup...", null, (s, e) => new CleanupForm(host).Show(this));
            tools.DropDownItems.Add("Free memory...", null, (s, e) => new MemoryForm(host).Show(this));
            tools.DropDownItems.Add("Download and convert media...", null, (s, e) => new MediaForm(host).Show(this));
            var settings = new ToolStripMenuItem("Settings");
            settings.DropDownOpening += (s, e) => FillSettingsMenu(settings.DropDownItems);
            settings.DropDownItems.Add("(none)");
            var help = new ToolStripMenuItem("Help");
            help.DropDownItems.Add("Guide", null, (s, e) => Run(() =>
            {
                string guide = Paths.Root != null ? Path.Combine(Paths.Root, "docs", "GUIDE.md") : null;
                if (guide == null || !File.Exists(guide))
                    throw new VMacException("The guide is in the docs folder of vMac-M.");
                Actions.OpenFile(guide);
            }));
            help.DropDownItems.Add("Check this installation...", null, (s, e) => Run(() => new CheckForm().Show(this)));
            help.DropDownItems.Add("Open the log", null, (s, e) => Run(() => Actions.OpenFile(Log.File)));
            help.DropDownItems.Add("Open the data folder", null, (s, e) => Actions.OpenFolder(Paths.Data));
            help.DropDownItems.Add(new ToolStripSeparator());
            help.DropDownItems.Add("About vMac-M", null, (s, e) => MessageBox.Show(this,
                $"vMac-M {typeof(AppHost).Assembly.GetName().Version.ToString(3)} by SvenGDK\nmacOS on Windows.\n\nData folder: {Paths.Data}\n\n" +
                "Copyright (C) 2026 SvenGDK. Free software under the GNU General Public License, version 2 or later.", "About vMac-M"));
            menu.Items.AddRange(new ToolStripItem[] { file, vmMenu, tools, settings, help });
        }

        void FillSettingsMenu(ToolStripItemCollection items)
        {
            items.Clear();
            var autostart = new ToolStripMenuItem("Start vMac-M with Windows") { Checked = Setup.Autostart };
            autostart.Click += (s, e) => Run(() =>
            {
                Setup.SetAutostart(!Setup.Autostart);
                host.Refresh();
            });
            items.Add(autostart);
            var bar = new ToolStripMenuItem("Show macOS's menu bar in Coherence") { Checked = host.Settings.CoherenceMenuBar || host.Settings.CoherenceMenuBarAlways };
            bar.Click += (s, e) => Run(() =>
            {
                var g = Json.Load<GlobalSettings>(Paths.Settings);
                g.CoherenceMenuBar = !(g.CoherenceMenuBar || g.CoherenceMenuBarAlways);
                g.CoherenceMenuBarAlways = false;
                Json.Save(Paths.Settings, g);
                host.Refresh();
            });
            items.Add(bar);
            // With no window of macOS open or in front, its menu bar is the way to Finder's menus, the Apple menu and Spotlight.
            var always = new ToolStripMenuItem("Always show Finder's menu bar in Coherence") { Checked = host.Settings.CoherenceMenuBarAlways };
            always.Click += (s, e) => Run(() =>
            {
                var g = Json.Load<GlobalSettings>(Paths.Settings);
                g.CoherenceMenuBarAlways = !g.CoherenceMenuBarAlways;
                if (g.CoherenceMenuBarAlways)
                    g.CoherenceMenuBar = true;
                Json.Save(Paths.Settings, g);
                host.Refresh();
            });
            items.Add(always);
            items.Add("Backup folder...", null, (s, e) => Run(() =>
            {
                string chosen = FolderPicker.Pick(this, "Where backups of VMs go. File History keeps this folder.", Backups.Root);
                if (chosen == null)
                    return;
                var g = Json.Load<GlobalSettings>(Paths.Settings);
                g.BackupFolder = string.Equals(chosen, Backups.DefaultRoot, StringComparison.OrdinalIgnoreCase) ? null : chosen;
                Json.Save(Paths.Settings, g);
                Backups.EnsureLibrary(chosen);
            }));
            items.Add(new ToolStripSeparator());
            string state = Service.State;
            var service = new ToolStripMenuItem("Windows service: " + state);
            service.DropDownItems.Add(state == "not installed" ? "Install..." : "Remove...", null, (s, e) => Run(() =>
            {
                bool install = state == "not installed";
                if (!Actions.Confirm(this, install
                        ? "Install vMac-M's service? It starts the VMs set to start with Windows (start-host) before anyone signs in, with no window. Windows asks for administrator rights."
                        : "Remove vMac-M's service? Its VMs shut down first. Windows asks for administrator rights."))
                    return;
                ProgressForm.Run(this, install ? "Installing the service" : "Removing the service",
                    (p, c) => Actions.Elevated("service", install ? "install" : "uninstall"));
            }));
            items.Add(service);
            bool developer = DeveloperTools.On;
            var developerItem = new ToolStripMenuItem("Developer tools: Visual Studio and Xcode") { Checked = developer };
            developerItem.Click += (s, e) => Run(() =>
            {
                if (!Actions.Confirm(this, developer
                        ? "Turn vMac-M's developer tools off? Visual Studio's extension leaves Visual Studio, and the build service leaves the running VMs. " +
                          "Close Visual Studio first."
                        : "Turn vMac-M's developer tools on? vMac-M puts its extension into Visual Studio 2022 and 2026, and Xcode's build service " +
                          "into each VM. Close Visual Studio first."))
                    return;
                List<string> notes = null;
                ProgressForm.Run(this, developer ? "Turning the developer tools off" : "Turning the developer tools on", (p, c) =>
                    notes = developer ? DeveloperTools.Disable(t => p(t, -1)) : DeveloperTools.Enable(t => p(t, -1)), false, () =>
                {
                    host.Refresh();
                    MessageBox.Show(this, (developer ? "vMac-M's developer tools are off." : "vMac-M's developer tools are on.") +
                        (notes != null && notes.Count > 0 ? "\n\n" + string.Join("\n", notes) : ""), "vMac-M");
                });
            });
            items.Add(developerItem);
            items.Add("Set up vmacmctl in terminals", null, (s, e) => Run(() =>
            {
                var notes = Setup.Install(Setup.Autostart);
                MessageBox.Show(this, "vmacmctl and vmacmsrvctl work in new terminals, with Tab completion." +
                    (notes.Count > 0 ? "\n\n" + string.Join("\n", notes) : ""), "vMac-M");
            }));
        }

        // ---------------------------------------------------------------- actions

        void NewVm() => NewVm(null);

        void NewVm(string resume)
        {
            using (var f = new NewVmForm(host, resume))
                f.ShowDialog(this);
            RefreshList();
        }

        void OpenSettings()
        {
            Entry e = Selected;
            if (e == null || e.Kind == Kind.Archive)
                return;
            host.ShowSettings(e.Vm);
        }

        void Clone(bool linked, bool template)
        {
            Entry e = Selected;
            if (e == null || e.Kind == Kind.Archive)
                return;
            Vm source = e.Vm;
            if (source.IsRunning)
                throw new VMacException($"Shut {source.DisplayName} down first.");
            bool fromTemplate = e.Kind == Kind.Template;
            string name = PromptForm.Ask(this, template ? "New template" : fromTemplate ? "New VM from a template" : linked ? "Linked clone" : "Clone",
                template ? "The template's name:" : "The new VM's name:", source.DisplayName + (template ? " template" : fromTemplate ? "" : " copy"));
            if (string.IsNullOrEmpty(name))
                return;
            ProgressForm.Run(this, "Making " + name, (p, c) => Clones.Clone(source, name, linked, template, p), false, RefreshList);
        }

        void Delete()
        {
            Entry e = Selected;
            if (e == null)
                return;
            if (e.Kind == Kind.Archive)
            {
                if (Actions.Confirm(this, $"Delete the archive of {e.Archive.DisplayName}? It cannot be undone."))
                    Clones.TryDeleteFolder(e.Archive.Dir);
                RefreshList();
                return;
            }
            Vm vm = e.Vm;
            if (vm.IsRunning)
                throw new VMacException($"Shut {vm.DisplayName} down first.");
            if (!Actions.Confirm(this, $"Delete {vm.DisplayName} and everything in it, its snapshots too? It cannot be undone."))
                return;
            ProgressForm.Run(this, "Deleting " + vm.DisplayName, (p, c) => Clones.Delete(vm, p), false, RefreshList);
        }

        void Archive(Vm vm)
        {
            if (!Actions.Confirm(this, $"Archive {vm.DisplayName}? Its disk is packed into data\\archives and takes a fraction of its room. Unarchive it to use it again."))
                return;
            ProgressForm.Run(this, "Archiving " + vm.DisplayName, (p, c) => Archives.Archive(vm, p), false, RefreshList);
        }

        void Unarchive(ArchiveInfo a) =>
            ProgressForm.Run(this, "Unarchiving " + a.DisplayName, (p, c) => Archives.Unarchive(a, p), false, RefreshList);

        void Restore()
        {
            string dir = FolderPicker.Pick(this, "The backup folder of a VM: in vMac-M Backups, or one File History gave back", Backups.Root, "Restore");
            if (dir == null)
                return;
            ProgressForm.Run(this, "Restoring a backup", (p, c) => Backups.Restore(dir, null, p), false, RefreshList);
        }
    }

    /// <summary>A VM's snapshots: take one, go back to one, delete one.</summary>
    sealed class SnapshotsForm : AppForm
    {
        readonly Vm vm;
        readonly ListView list = new ListView { View = View.Details, FullRowSelect = true, MultiSelect = false, Dock = DockStyle.Fill, HideSelection = false };

        public SnapshotsForm(Vm vm)
        {
            this.vm = vm;
            Text = "Snapshots of " + vm.DisplayName;
            ClientSize = new Size(620, 360);
            list.Columns.Add("Name", LogicalToDeviceUnits(200));
            list.Columns.Add("Taken", LogicalToDeviceUnits(150));
            list.Columns.Add("Description", LogicalToDeviceUnits(240));
            var take = new Button { Text = "Take snapshot" };
            var back = new Button { Text = "Go back to it" };
            var delete = new Button { Text = "Delete" };
            var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel };
            take.Click += (s, e) => AppHost.Guard(() =>
            {
                if (vm.IsRunning)
                    throw new VMacException($"Shut {vm.DisplayName} down first: vMac-M takes snapshots of a VM that is off.");
                string name = PromptForm.Ask(this, "Take snapshot", "The snapshot's name:", "Snapshot " + DateTime.Now.ToString("g"));
                if (name == null)
                    return;
                Clones.TakeSnapshot(vm, name, "");
                Fill();
            });
            back.Click += (s, e) => AppHost.Guard(() =>
            {
                if (!(list.SelectedItems.Count > 0 && list.SelectedItems[0].Tag is SnapshotInfo snap))
                    return;
                if (!Actions.Confirm(this, $"Take {vm.DisplayName} back to \"{snap.Name}\"? What changed since then is lost."))
                    return;
                Clones.SwitchToSnapshot(vm, snap.Id);
                MessageBox.Show(this, $"{vm.DisplayName} is back at \"{snap.Name}\".", "vMac-M");
            });
            delete.Click += (s, e) => AppHost.Guard(() =>
            {
                if (!(list.SelectedItems.Count > 0 && list.SelectedItems[0].Tag is SnapshotInfo snap))
                    return;
                if (!Actions.Confirm(this, $"Delete the snapshot \"{snap.Name}\"?"))
                    return;
                // Where the VM's disk merges into the snapshot's, that takes a while.
                ProgressForm.Run(this, "Deleting the snapshot", (p, c) => Clones.DeleteSnapshot(vm, snap.Id, p), false, Fill);
            });
            Controls.Add(list);
            Controls.Add(Buttons(close, delete, back, take));
            CancelButton = close;
            Fill();
        }

        void Fill()
        {
            list.Items.Clear();
            foreach (SnapshotInfo s in Clones.Snapshots(vm))
                list.Items.Add(new ListViewItem(new[] { s.Name, (s.Created ?? "").Replace('T', ' '), s.Description }) { Tag = s });
        }
    }
}
