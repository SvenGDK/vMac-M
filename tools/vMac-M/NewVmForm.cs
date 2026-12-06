// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace VMacM.App
{
    /// <summary>
    /// A new VM: macOS installed from Apple's download in one go, or from an IPSW file, or a copy
    /// of a VM or template. An installation that was cut off goes on where it stopped.
    /// </summary>
    sealed class NewVmForm : AppForm
    {
        readonly AppHost host;
        readonly string resume;
        readonly TextBox name = new TextBox { Width = 300 };
        readonly RadioButton fromApple = new RadioButton { AutoSize = true, Checked = true };
        readonly RadioButton fromFile = new RadioButton { Text = "Install macOS from an IPSW file:", AutoSize = true };
        readonly RadioButton fromCopy = new RadioButton { Text = "Copy a VM or template:", AutoSize = true };
        readonly TextBox ipsw = new TextBox { Width = 300 };
        readonly ComboBox source = new ComboBox { Width = 300, DropDownStyle = ComboBoxStyle.DropDownList };
        readonly CheckBox linked = new CheckBox { Text = "Linked clone: ready in seconds, it shares the disk of the original", AutoSize = true, Checked = true };
        readonly NumericUpDown cpus = new NumericUpDown { Width = 80, Minimum = 2 };
        readonly NumericUpDown memory = new NumericUpDown { Width = 80, Minimum = 4 };
        readonly CheckBox shortcuts = new CheckBox { Text = "Shortcuts on the desktop and in the Start menu", AutoSize = true, Checked = true };
        readonly CheckBox startAfter = new CheckBox { Text = "Start it once it is ready", AutoSize = true, Checked = true };

        Control content, buttonBar;

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            // As tall as what it holds, once it is laid out at the screen's scale, and no taller than the screen
            int want = content.PreferredSize.Height + buttonBar.Height + LogicalToDeviceUnits(8);
            int most = Screen.FromControl(this).WorkingArea.Height - (Height - ClientSize.Height);
            ClientSize = new Size(ClientSize.Width, Math.Min(want, most));
            CenterToScreen();
        }

        public NewVmForm(AppHost host, string resume = null)
        {
            this.host = host;
            this.resume = resume;
            Text = resume != null ? "Go on with the installation" : "New VM";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ClientSize = new Size(600, 650);
            AutoScroll = true;

            bool downloaded = File.Exists(Installer.IpswFile);
            fromApple.Text = $"Install macOS {Installer.MacosVersion} from Apple" + (downloaded ? " (downloaded already)" : ", a download of 23.8 GB");
            var g = Grid(1);
            g.Controls.Add(Caption("Name"));
            name.Text = resume ?? NextName();
            name.Enabled = resume == null;
            g.Controls.Add(name);
            g.Controls.Add(Caption("macOS", true));
            g.Controls.Add(fromApple);
            g.Controls.Add(Note("About 15 minutes after the download. macOS needs 100 GB of free space while it installs, and gives half back after."));
            g.Controls.Add(fromFile);
            var fileRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            var browse = new Button { Text = "Browse...", AutoSize = true };
            browse.Click += (s, e) =>
            {
                using (var d = new OpenFileDialog { Filter = "macOS restore images (*.ipsw)|*.ipsw" })
                    if (d.ShowDialog(this) == DialogResult.OK)
                    {
                        ipsw.Text = d.FileName;
                        fromFile.Checked = true;
                    }
            };
            fileRow.Controls.Add(ipsw);
            fileRow.Controls.Add(browse);
            g.Controls.Add(fileRow);
            g.Controls.Add(fromCopy);
            foreach (Vm v in Vm.All().Concat(Vm.Templates()))
                source.Items.Add(new Choice(v));
            if (source.Items.Count > 0)
                source.SelectedIndex = Math.Max(0, source.Items.Cast<Choice>().ToList().FindIndex(c => c.Vm.IsTemplate));
            else
                fromCopy.Enabled = false;
            g.Controls.Add(source);
            g.Controls.Add(linked);
            g.Controls.Add(Caption("Hardware of a new installation", true));
            var hw = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            cpus.Maximum = Math.Max(2, Environment.ProcessorCount);
            memory.Maximum = Math.Max(4, Installer.MemoryGiBOfPc - 2);
            cpus.Value = Math.Min(cpus.Maximum, Installer.ProcessorCount());
            memory.Value = Math.Min(memory.Maximum, Installer.DefaultMemoryGiB());
            hw.Controls.Add(new Label { Text = "Processors", AutoSize = true, Margin = new Padding(3, 7, 4, 0) });
            hw.Controls.Add(cpus);
            hw.Controls.Add(new Label { Text = "Memory (GB)", AutoSize = true, Margin = new Padding(16, 7, 4, 0) });
            hw.Controls.Add(memory);
            g.Controls.Add(hw);
            g.Controls.Add(Note("What suits this PC is set; Settings changes it later."));
            g.Controls.Add(shortcuts);
            g.Controls.Add(startAfter);
            if (resume != null)
            {
                fromCopy.Enabled = source.Enabled = linked.Enabled = false;
                g.Controls.Add(Note("The installation goes on from where it stopped."));
            }
            var create = new Button { Text = resume != null ? "Go on" : "Create" };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
            create.Click += (s, e) => Create();
            content = g;
            buttonBar = Buttons(cancel, create);
            Controls.Add(g);
            Controls.Add(buttonBar);
            AcceptButton = create;
            CancelButton = cancel;
            EventHandler sync = (s, e) =>
            {
                ipsw.Enabled = fromFile.Checked;
                source.Enabled = linked.Enabled = fromCopy.Checked && resume == null;
                cpus.Enabled = memory.Enabled = !fromCopy.Checked;
            };
            fromApple.CheckedChanged += sync;
            fromFile.CheckedChanged += sync;
            fromCopy.CheckedChanged += sync;
            sync(null, null);
        }

        sealed class Choice
        {
            public readonly Vm Vm;
            public Choice(Vm vm) => Vm = vm;
            public override string ToString() => Vm.DisplayName + (Vm.IsTemplate ? " (template)" : "");
        }

        static string NextName()
        {
            if (!Vm.All(true).Any())
                return "macOS";
            for (int i = 2; ; i++)
                if (Vm.Find("macOS " + i) == null)
                    return "macOS " + i;
        }

        void Create()
        {
            IWin32Window owner = Owner;
            string display = name.Text.Trim();
            if (display.Length == 0)
            {
                MessageBox.Show(this, "Give the VM a name.", Text);
                return;
            }
            if (fromCopy.Checked)
            {
                if (!(source.SelectedItem is Choice c))
                    return;
                if (c.Vm.IsRunning)
                {
                    MessageBox.Show(this, $"Shut {c.Vm.DisplayName} down first.", Text);
                    return;
                }
                bool link = linked.Checked, start = startAfter.Checked, links = shortcuts.Checked;
                Vm made = null;
                Hide();
                ProgressForm.Run(owner, "Making " + display, (p, t) => made = Clones.Clone(c.Vm, display, link, false, p), false, () =>
                {
                    if (links)
                    {
                        Shortcuts.Create(made, Environment.SpecialFolder.DesktopDirectory);
                        Shortcuts.Create(made, Environment.SpecialFolder.Programs);
                    }
                    if (start)
                        AppHost.Guard(() => host.StartVm(made));
                });
                Close();
                return;
            }
            if (fromFile.Checked && !File.Exists(ipsw.Text))
            {
                MessageBox.Show(this, "Choose an IPSW file of macOS.", Text);
                return;
            }
            var o = new InstallOptions
            {
                Name = resume ?? Vm.NewName(display),
                DisplayName = display,
                Ipsw = fromFile.Checked ? ipsw.Text : null,
                Cpus = (int)cpus.Value,
                MemoryGiB = (int)memory.Value,
                Shortcuts = shortcuts.Checked,
            };
            bool startIt = startAfter.Checked;
            Vm vm = null;
            Hide();
            ProgressForm.Run(owner, "Installing macOS in " + display, (p, t) => vm = Installer.Install(o, p, t), true, () =>
            {
                MessageBox.Show(owner, $"{vm.DisplayName} is ready. In macOS's setup, skip the sign-in to an Apple Account: it does not work in a VM on a PC.",
                    "vMac-M", MessageBoxButtons.OK, MessageBoxIcon.Information);
                if (startIt)
                    AppHost.Guard(() => host.StartVm(vm, "window"));
            });
            Close();
        }
    }
}
