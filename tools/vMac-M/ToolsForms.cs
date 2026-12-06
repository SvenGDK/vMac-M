// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace VMacM.App
{
    /// <summary>Disk cleanup: what vMac-M leaves on Windows, and caches and logs in each running macOS.</summary>
    sealed class CleanupForm : AppForm
    {
        readonly AppHost host;
        readonly ListView list = new ListView { View = View.Details, CheckBoxes = true, FullRowSelect = true, Dock = DockStyle.Fill, ShowGroups = true };
        readonly Label status = new Label { Dock = DockStyle.Top, Height = 34, Padding = new Padding(8, 8, 8, 0) };
        readonly Button clean = new Button { Text = "Clean up", Enabled = false };
        readonly Button measure = new Button { Text = "Measure again" };
        readonly List<(string place, Vm vm)> places = new List<(string, Vm)>();

        public CleanupForm(AppHost host)
        {
            this.host = host;
            Text = "Disk cleanup";
            ClientSize = new Size(720, 460);
            list.Columns.Add("What", LogicalToDeviceUnits(260));
            list.Columns.Add("Size", LogicalToDeviceUnits(80), HorizontalAlignment.Right);
            list.Columns.Add("", LogicalToDeviceUnits(340));
            var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel };
            close.Click += (s, e) => Close();
            clean.Click += (s, e) => Clean();
            measure.Click += (s, e) => Measure();
            list.ItemChecked += (s, e) => UpdateTotal();
            Controls.Add(list);
            Controls.Add(status);
            Controls.Add(Buttons(close, clean, measure));
            CancelButton = close;
            Shown += (s, e) => Measure();
        }

        void Measure()
        {
            clean.Enabled = measure.Enabled = false;
            list.Items.Clear();
            list.Groups.Clear();
            status.Text = "Measuring what can go...";
            var vms = Vm.All().Where(v => v.IsRunning && host.SessionOf(v) != null).ToList();
            Task.Run(() =>
            {
                var results = new List<(string place, Vm vm, List<CleanupItem> items, string error)>();
                try
                {
                    results.Add(("Windows", null, Cleanup.MeasureHost(), null));
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
                {
                    results.Add(("Windows", null, new List<CleanupItem>(), e.Message));
                }
                foreach (Vm vm in vms)
                {
                    try
                    {
                        results.Add(("macOS in " + vm.DisplayName, vm, Cleanup.MeasureGuest(vm), null));
                    }
                    catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
                    {
                        results.Add(("macOS in " + vm.DisplayName, vm, new List<CleanupItem>(), e.Message));
                    }
                }
                return results;
            }).ContinueWith(t =>
            {
                if (IsDisposed)
                    return;
                places.Clear();
                foreach (var (place, vm, items, error) in t.Result)
                {
                    var group = new ListViewGroup(place, place);
                    list.Groups.Add(group);
                    places.Add((place, vm));
                    if (error != null)
                        list.Items.Add(new ListViewItem(new[] { error, "", "" }, group) { ForeColor = SystemColors.GrayText });
                    foreach (CleanupItem item in items)
                        list.Items.Add(new ListViewItem(new[] { item.Title, Cli.Output.Bytes(item.Bytes), item.Detail }, group)
                        {
                            Checked = item.Recommended && item.Bytes != 0,
                            Tag = (place, vm, item),
                        });
                }
                measure.Enabled = true;
                if (vms.Count == 0)
                    status.Text = "Start a VM to clean up its macOS too. ";
                else
                    status.Text = "";
                UpdateTotal();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void UpdateTotal()
        {
            long total = list.CheckedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<(string, Vm, CleanupItem)>().Sum(t => Math.Max(0, t.Item3.Bytes));
            clean.Enabled = list.CheckedItems.Count > 0 && measure.Enabled;
            string start = status.Text.StartsWith("Start a VM", StringComparison.Ordinal) ? "Start a VM to clean up its macOS too. " : "";
            status.Text = start + $"The checked items take {Cli.Output.Bytes(total)}.";
        }

        void Clean()
        {
            var chosen = list.CheckedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<(string place, Vm vm, CleanupItem item)>().ToList();
            if (chosen.Any(c => c.item.Id == "trash") &&
                !Actions.Confirm(this, "Empty the Trash of every user in macOS? Its files cannot be put back."))
                return;
            long freed = 0;
            ProgressForm.Run(this, "Disk cleanup", (p, c) =>
            {
                foreach (var g in chosen.GroupBy(x => x.place))
                {
                    p("Cleaning up " + g.Key, -1);
                    Vm vm = g.First().vm;
                    var ids = g.Select(x => x.item.Id).ToList();
                    freed += vm == null ? Cleanup.CleanHost(ids, p) : Cleanup.CleanGuest(vm, ids);
                }
            }, false, () =>
            {
                MessageBox.Show(this, $"Disk cleanup freed {Cli.Output.Bytes(freed)}. What macOS freed, its disk gives back to Windows as macOS passes it on.",
                    "Disk cleanup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                Measure();
            });
        }
    }

    /// <summary>The memory cleaner, for Windows and each running macOS.</summary>
    sealed class MemoryForm : AppForm
    {
        readonly AppHost host;
        readonly Label state = new Label { AutoSize = true, MaximumSize = new Size(520, 0), Margin = new Padding(3, 8, 3, 8) };
        readonly CheckBox programs = new CheckBox { Text = "Programs on Windows give back memory they hold but don't use", AutoSize = true, Checked = true };
        readonly CheckBox standby = new CheckBox { Text = "Empty Windows' standby list, its cache of files (asks for administrator rights)", AutoSize = true };
        readonly CheckBox guests = new CheckBox { Text = "Each running macOS empties its disk cache (purge)", AutoSize = true, Checked = true };
        readonly Label result = new Label { AutoSize = true, MaximumSize = new Size(520, 0), Margin = new Padding(3, 8, 3, 3) };

        public MemoryForm(AppHost host)
        {
            this.host = host;
            Text = "Free memory";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ClientSize = new Size(600, 360);
            AutoScroll = true;
            var g = Grid(1);
            g.Controls.Add(state);
            g.Controls.Add(programs);
            g.Controls.Add(standby);
            g.Controls.Add(guests);
            g.Controls.Add(Note("Running VMs keep their memory on Windows: macOS would wait for each page as Windows read it back."));
            g.Controls.Add(result);
            var free = new Button { Text = "Free memory" };
            var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel };
            close.Click += (s, e) => Close();
            free.Click += (s, e) => Free();
            Controls.Add(g);
            Controls.Add(Buttons(close, free));
            CancelButton = close;
            ShowState();
        }

        void ShowState()
        {
            var m = Native.Memory();
            var running = Vm.All().Where(v => v.IsRunning).ToList();
            long vmMemory = 0;
            foreach (Vm vm in running)
            {
                try
                {
                    using (var p = Process.GetProcessById(vm.Pid ?? 0))
                        vmMemory += p.WorkingSet64;
                }
                catch (Exception e) when (e is ArgumentException || e is InvalidOperationException)
                {
                    // It ended meanwhile.
                }
            }
            state.Text = $"Windows has {Cli.Output.Bytes((long)m.AvailPhys)} of its {Cli.Output.Bytes((long)m.TotalPhys)} available." +
                         (running.Count > 0 ? $" {running.Count} running VM{(running.Count == 1 ? "" : "s")} use {Cli.Output.Bytes(vmMemory)}." : "");
            guests.Enabled = running.Count > 0;
        }

        void Free()
        {
            bool doPrograms = programs.Checked, doStandby = standby.Checked, doGuests = guests.Checked && guests.Enabled;
            var lines = new List<string>();
            ProgressForm.Run(this, "Free memory", (p, c) =>
            {
                if (doPrograms)
                {
                    p("Windows' programs", -1);
                    var r = MemoryCleaner.CleanHost(false);
                    lines.Add($"Programs gave back {Cli.Output.Bytes(r.WorkingSetsTrimmed)}.");
                }
                if (doStandby)
                {
                    p("Windows' standby list", -1);
                    if (Native.IsElevated())
                        lines.Add(MemoryCleaner.EmptyStandbyList() ? "The standby list is empty." : "The standby list stays.");
                    else
                    {
                        try
                        {
                            Actions.Elevated("free-memory", "--standby-only");
                            lines.Add("The standby list is empty.");
                        }
                        catch (VMacException e)
                        {
                            lines.Add(e.Message);
                        }
                    }
                }
                if (doGuests)
                    foreach (Vm vm in Vm.All().Where(v => v.IsRunning))
                    {
                        p("macOS in " + vm.DisplayName, -1);
                        var r = new MemoryResult();
                        try
                        {
                            MemoryCleaner.CleanGuest(vm, r);
                            lines.Add($"{vm.DisplayName}: macOS has {Cli.Output.Bytes(r.GuestFreeAfter)} free, {Cli.Output.Bytes(Math.Max(0, r.GuestFreeAfter - r.GuestFreeBefore))} more.");
                        }
                        catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
                        {
                            lines.Add($"{vm.DisplayName}: {e.Message}");
                        }
                    }
            }, false, () =>
            {
                result.Text = string.Join(Environment.NewLine, lines);
                ShowState();
            });
        }
    }

    /// <summary>Media download and conversion, with yt-dlp and FFmpeg.</summary>
    sealed class MediaForm : AppForm
    {
        readonly AppHost host;
        readonly TextBox url = new TextBox { Width = 460 };
        readonly ComboBox kind = new ComboBox { Width = 300, DropDownStyle = ComboBoxStyle.DropDownList };
        readonly ComboBox folder = new ComboBox { Width = 380, DropDownStyle = ComboBoxStyle.DropDownList };
        readonly CheckBox playlist = new CheckBox { Text = "The whole playlist, where the page has one", AutoSize = true };
        readonly ListBox files = new ListBox { Width = 520, Height = 120, HorizontalScrollbar = true, SelectionMode = SelectionMode.MultiExtended };
        readonly ComboBox format = new ComboBox { Width = 380, DropDownStyle = ComboBoxStyle.DropDownList };
        readonly Label versions = new Label { AutoSize = true, Margin = new Padding(3, 6, 3, 3), ForeColor = SystemColors.GrayText };

        sealed class Place
        {
            public string Title, Path;
            public override string ToString() => Title;
        }

        public MediaForm(AppHost host)
        {
            this.host = host;
            Text = "Download and convert media";
            ClientSize = new Size(600, 440);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            var tabs = new TabControl { Dock = DockStyle.Fill };
            tabs.TabPages.Add(DownloadPage());
            tabs.TabPages.Add(ConvertPage());
            var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel };
            close.Click += (s, e) => Close();
            var update = new Button { Text = "Update tools" };
            update.Click += (s, e) => ProgressForm.Run(this, "Updating yt-dlp and FFmpeg", (p, c) => Media.InstallTools(true, p, c), true, ShowVersions);
            Controls.Add(tabs);
            var footer = Buttons(close, update);
            footer.Controls.Add(versions);
            Controls.Add(footer);
            CancelButton = close;
            ShowVersions();
        }

        void ShowVersions()
        {
            var v = Media.Versions();
            versions.Text = v.Count == 0 ? "yt-dlp and FFmpeg come from GitHub at the first use." :
                $"yt-dlp {(v.TryGetValue("yt-dlp", out string y) ? y : "-")}, FFmpeg {(v.TryGetValue("ffmpeg", out string f) ? f : "-")}";
        }

        TabPage DownloadPage()
        {
            var page = new TabPage("Download") { Padding = new Padding(6) };
            var g = Grid(1);
            g.Controls.Add(Caption("The address of a page with a video or sound"));
            g.Controls.Add(url);
            g.Controls.Add(Caption("Keep"));
            kind.Items.AddRange(new object[] { "Video, MP4 that plays everywhere", "Video, best quality (MKV)", "Sound, M4A", "Sound, MP3" });
            kind.SelectedIndex = 0;
            g.Controls.Add(kind);
            g.Controls.Add(Caption("Into"));
            folder.Items.Add(new Place { Title = "Downloads", Path = Native.DownloadsFolder() });
            foreach (Vm vm in Vm.All())
                foreach (SharedFolder f in vm.Settings.SharedFolders.Where(f => !f.ReadOnly && Directory.Exists(f.Path)))
                    folder.Items.Add(new Place { Title = $"{f.Name}, shared with {vm.DisplayName}", Path = f.Path });
            folder.Items.Add(new Place { Title = "Another folder..." });
            folder.SelectedIndex = 0;
            folder.SelectedIndexChanged += (s, e) =>
            {
                if (folder.SelectedItem is Place p && p.Path == null)
                {
                    string path = FolderPicker.Pick(this, "The folder for the download");
                    if (path != null)
                    {
                        var chosen = new Place { Title = path, Path = path };
                        folder.Items.Insert(folder.Items.Count - 1, chosen);
                        folder.SelectedItem = chosen;
                    }
                    else
                        folder.SelectedIndex = 0;
                }
            };
            g.Controls.Add(folder);
            g.Controls.Add(playlist);
            var go = new Button { Text = "Download", AutoSize = true, MinimumSize = new Size(100, 28) };
            go.Click += (s, e) => Download();
            g.Controls.Add(go);
            g.Controls.Add(Note("Respect the rights of the people who made what you download."));
            page.Controls.Add(g);
            return page;
        }

        TabPage ConvertPage()
        {
            var page = new TabPage("Convert") { Padding = new Padding(6) };
            var g = Grid(1);
            g.Controls.Add(Caption("Files: drop them here, or add them"));
            files.AllowDrop = true;
            files.DragEnter += (s, e) => e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            files.DragDrop += (s, e) =>
            {
                if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
                    foreach (string p in paths.Where(File.Exists))
                        if (!files.Items.Contains(p))
                            files.Items.Add(p);
            };
            g.Controls.Add(files);
            var row = new FlowLayoutPanel { AutoSize = true };
            var add = new Button { Text = "Add...", AutoSize = true };
            var remove = new Button { Text = "Remove", AutoSize = true };
            add.Click += (s, e) =>
            {
                using (var d = new OpenFileDialog { Multiselect = true, Filter = "Video and sound|*.mp4;*.mov;*.mkv;*.webm;*.avi;*.m4v;*.mp3;*.m4a;*.wav;*.flac;*.aac;*.ogg;*.opus|All files|*.*" })
                    if (d.ShowDialog(this) == DialogResult.OK)
                        foreach (string p in d.FileNames)
                            if (!files.Items.Contains(p))
                                files.Items.Add(p);
            };
            remove.Click += (s, e) =>
            {
                foreach (object o in files.SelectedItems.Cast<object>().ToList())
                    files.Items.Remove(o);
            };
            row.Controls.Add(add);
            row.Controls.Add(remove);
            g.Controls.Add(row);
            g.Controls.Add(Caption("Into"));
            foreach (MediaPreset p in Media.Presets)
                format.Items.Add(p.Title);
            format.SelectedIndex = 0;
            g.Controls.Add(format);
            var go = new Button { Text = "Convert", AutoSize = true, MinimumSize = new Size(100, 28) };
            go.Click += (s, e) => Convert();
            g.Controls.Add(go);
            g.Controls.Add(Note("The new files go beside the old ones; the old ones stay."));
            page.Controls.Add(g);
            return page;
        }

        static void NeedTools(Action<string, double> p, CancellationToken c)
        {
            if (!Media.HasTools)
                Media.InstallTools(false, p, c);
        }

        void Download()
        {
            string address = url.Text.Trim();
            if (address.Length == 0)
                return;
            var kinds = new[] { MediaKind.Video, MediaKind.BestVideo, MediaKind.Audio, MediaKind.Mp3 };
            MediaKind k = kinds[Math.Max(0, kind.SelectedIndex)];
            string into = (folder.SelectedItem as Place)?.Path ?? Native.DownloadsFolder();
            bool all = playlist.Checked;
            List<string> got = null;
            ProgressForm.Run(this, "Downloading", (p, c) =>
            {
                NeedTools(p, c);
                got = Media.DownloadMedia(address, into, k, all, p, c);
            }, true, () =>
            {
                ShowVersions();
                if (MessageBox.Show(this, string.Join(Environment.NewLine, got.Select(Path.GetFileName)) + "\n\nOpen the folder?", "Downloaded",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    Process.Start("explorer.exe", "/select,\"" + got[0] + "\"")?.Dispose();
            });
        }

        void Convert()
        {
            var inputs = files.Items.Cast<string>().ToList();
            if (inputs.Count == 0)
                return;
            string preset = Media.Presets[Math.Max(0, format.SelectedIndex)].Id;
            var made = new List<string>();
            var failed = new List<string>();
            ProgressForm.Run(this, "Converting", (p, c) =>
            {
                NeedTools(p, c);
                int n = 0;
                foreach (string input in inputs)
                {
                    n++;
                    try
                    {
                        made.Add(Media.Convert(input, preset, null, (t, percent) => p($"{Path.GetFileName(input)} ({n} of {inputs.Count})", percent), c));
                    }
                    catch (VMacException e)
                    {
                        failed.Add($"{Path.GetFileName(input)}: {e.Message}");
                    }
                }
            }, true, () =>
            {
                ShowVersions();
                string text = (made.Count > 0 ? "Made:\n" + string.Join("\n", made.Select(Path.GetFileName)) : "") +
                              (failed.Count > 0 ? "\n\nNot converted:\n" + string.Join("\n", failed) : "");
                MessageBox.Show(this, text.Trim(), "Converted", MessageBoxButtons.OK, failed.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                if (failed.Count == 0)
                    files.Items.Clear();
            });
        }
    }
}
