// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using VMacM.Usb;

namespace VMacM.App
{
    /// <summary>
    /// The USB devices of this PC for one VM: which macOS has now, which it takes at each start,
    /// and the buttons that connect and disconnect them. Without usbipd-win it offers to install it.
    /// </summary>
    sealed class UsbForm : AppForm
    {
        readonly Vm vm;
        readonly ListView list = new ListView
        {
            View = View.Details, FullRowSelect = true, MultiSelect = false, Dock = DockStyle.Fill, HideSelection = false, CheckBoxes = true,
        };
        readonly Label note = new Label { Dock = DockStyle.Top, AutoSize = false, Height = 54, Padding = new Padding(8, 8, 8, 4) };
        readonly Button connect = new Button { Text = "Connect", AutoSize = true };
        readonly Button disconnect = new Button { Text = "Disconnect", AutoSize = true };
        readonly Button giveBack = new Button { Text = "Give back to Windows", AutoSize = true };
        readonly Button refresh = new Button { Text = "Refresh", AutoSize = true };
        readonly Button install = new Button { Text = "Install usbipd-win", AutoSize = true };
        readonly Button close = new Button { Text = "Close", DialogResult = DialogResult.Cancel };
        List<UsbDevice> devices = new List<UsbDevice>();
        bool filling;

        public UsbForm(Vm vm)
        {
            this.vm = vm;
            Text = "USB devices of " + vm.DisplayName;
            ClientSize = new Size(760, 420);
            list.Columns.Add("At start", LogicalToDeviceUnits(70));
            // Wide enough for Windows' name of an iPhone that is not plugged in, with the ID that tells two of them apart
            list.Columns.Add("Device", LogicalToDeviceUnits(314));
            list.Columns.Add("VID:PID", LogicalToDeviceUnits(76));
            list.Columns.Add("Where", LogicalToDeviceUnits(270));
            list.ItemChecked += (s, e) => { if (!filling) AppHost.Guard(() => SetAtStart(e.Item)); };
            list.SelectedIndexChanged += (s, e) => UpdateButtons();
            list.DoubleClick += (s, e) => AppHost.Guard(Connect);
            connect.Click += (s, e) => AppHost.Guard(Connect);
            disconnect.Click += (s, e) => AppHost.Guard(Disconnect);
            giveBack.Click += (s, e) => AppHost.Guard(GiveBack);
            refresh.Click += (s, e) => Fill();
            install.Click += (s, e) => AppHost.Guard(Install);
            Controls.Add(list);
            Controls.Add(note);
            Controls.Add(Buttons(close, refresh, giveBack, disconnect, connect, install));
            CancelButton = close;
            note.TextChanged += (s, e) => FitNote();
            note.Resize += (s, e) => FitNote();
            Shown += (s, e) => Fill();
        }

        /// <summary>The note takes the height its words need at the window's width: with an iPhone in the list it runs longer.</summary>
        void FitNote()
        {
            int width = note.ClientSize.Width - note.Padding.Horizontal;
            if (width <= 0)
                return;
            Size words = TextRenderer.MeasureText(note.Text, note.Font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak);
            note.Height = words.Height + note.Padding.Vertical + 2;
        }

        Vm Current
        {
            get
            {
                vm.Reload();
                return vm;
            }
        }

        UsbDevice Selected => list.SelectedItems.Count > 0 ? list.SelectedItems[0].Tag as UsbDevice : null;

        void UpdateButtons()
        {
            bool have = UsbDevices.Usbipd != null;
            install.Visible = !have;
            list.Enabled = have;
            UsbDevice d = Selected;
            bool running = vm.IsRunning;
            connect.Enabled = have && running && d != null && d.Refusal == null && d.Vm == null && d.Client == null && d.Present;
            disconnect.Enabled = have && d != null && d.Vm == vm.Name;
            // A device kept for macOS is kept from Windows and its apps, with no VM too.
            giveBack.Visible = have && devices.Any(x => x.Kept);
            giveBack.Enabled = have && d != null && d.Kept && d.Vm == null && d.Client == null;
            refresh.Enabled = have;
        }

        /// <summary>Lists the devices on a thread of its own: usbipd-win and Windows' drives take a moment.</summary>
        void Fill()
        {
            if (UsbDevices.Usbipd == null)
            {
                note.Text = "USB devices of this PC reach macOS through usbipd-win, a program by Frans van Dorsselaer that shares USB devices " +
                            "(github.com/dorssel/usbipd-win, GPL 3.0). vMac-M downloads its installer (4.5 MB), checks it, and installs it; " +
                            "Windows asks for administrator rights.";
                list.Items.Clear();
                UpdateButtons();
                return;
            }
            note.Text = UsbNote;
            refresh.Enabled = false;
            var t = new Thread(() =>
            {
                List<UsbDevice> found = null;
                Exception error = null;
                try
                {
                    found = UsbDevices.List();
                }
                catch (Exception e) when (e is VMacException || e is System.IO.IOException)
                {
                    error = e;
                }
                if (IsDisposed)
                    return;
                BeginInvoke((Action)(() =>
                {
                    if (error != null)
                    {
                        note.Text = error.Message;
                        UpdateButtons();
                        return;
                    }
                    devices = found;
                    Show();
                }));
            }) { IsBackground = true, Name = "USB devices" };
            t.Start();
        }

        const string UsbNote = "macOS has a device while the VM runs, and Windows can't use it meanwhile. Windows gets it back as you disconnect it " +
                            "or the VM stops. Checked devices go to macOS at each start, and as you plug them in while the VM runs.";

        /// <summary>
        /// An iPhone or iPad, and a device taken over from its driver on Windows, has drivers for macOS on it
        /// while it is shared: Windows and its apps have it again only once it is given back.
        /// </summary>
        const string KeptNote = " An iPhone or iPad, and a device whose driver on Windows does not let go of it, as some Android phones, " +
                                "stays kept for macOS between starts where a VM takes it at its start: Windows and its apps see it again " +
                                "once you give it back to Windows.";

        new void Show()
        {
            filling = true;
            note.Text = UsbNote + (devices.Any(x => x.AppleMobile && x.Present || x.Kept) ? KeptNote : "");
            string selected = Selected?.InstanceId;
            list.BeginUpdate();
            list.Items.Clear();
            Vm current = Current;
            foreach (UsbDevice d in devices.OrderBy(x => x.Refusal != null).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                string where = d.Refusal != null ? "Windows; no VM can have it: " + d.Refusal :
                    d.Vm == vm.Name ? "macOS in this VM" :
                    d.Vm != null ? "the VM " + d.Vm :
                    d.Client != null ? "a USB/IP client at " + d.Client :
                    d.Kept ? "kept for macOS; not Windows' until given back" : "Windows";
                var item = new ListViewItem(new[] { "", d.Name, d.VidPid, where })
                {
                    Tag = d,
                    Checked = current.Settings.UsbDevices.Any(e => string.Equals(e.InstanceId, d.InstanceId, StringComparison.OrdinalIgnoreCase)),
                    ForeColor = d.Refusal != null ? SystemColors.GrayText : SystemColors.WindowText,
                    ToolTipText = d.Warning ?? d.Refusal ?? d.InstanceId,
                };
                list.Items.Add(item);
                if (d.InstanceId == selected)
                    item.Selected = true;
            }
            list.ShowItemToolTips = true;
            list.EndUpdate();
            filling = false;
            UpdateButtons();
        }

        void SetAtStart(ListViewItem item)
        {
            var d = (UsbDevice)item.Tag;
            Vm current = Current;
            bool listed = current.Settings.UsbDevices.Any(e => string.Equals(e.InstanceId, d.InstanceId, StringComparison.OrdinalIgnoreCase));
            if (item.Checked == listed)
                return;
            if (item.Checked)
            {
                if (d.Refusal != null)
                {
                    filling = true;
                    item.Checked = false;
                    filling = false;
                    throw new VMacException($"No VM can have {d.Name}: {d.Refusal}.");
                }
                if (d.Warning != null && !Actions.Confirm(this, d.Warning + " Give it to macOS at each start anyway?"))
                {
                    filling = true;
                    item.Checked = false;
                    filling = false;
                    return;
                }
                current.Settings.UsbDevices.Add(new UsbDeviceEntry { InstanceId = d.InstanceId, VidPid = d.VidPid, Name = d.BareName ?? d.Name });
                current.Save();
                // Shared now, so that the start needs no administrator rights; connected now where the VM runs.
                ProgressForm.Run(this, "USB devices", (p, c) =>
                {
                    UsbDevices.Share(d, t => p(t, -1));
                    if (current.IsRunning && d.Vm == null && d.Present)
                        UsbDevices.Connect(current, d, t => p(t, -1));
                }, false, Fill);
            }
            else
            {
                current.Settings.UsbDevices.RemoveAll(e => string.Equals(e.InstanceId, d.InstanceId, StringComparison.OrdinalIgnoreCase));
                current.Save();
            }
        }

        void Connect()
        {
            UsbDevice d = Selected;
            if (d == null || !connect.Enabled)
                return;
            if (d.Warning != null && !Actions.Confirm(this, d.Warning + " Give it to macOS anyway?"))
                return;
            ProgressForm.Run(this, "Connecting " + d.Name, (p, c) => UsbDevices.Connect(vm, d, t => p(t, -1)), false, Fill);
        }

        void Disconnect()
        {
            UsbDevice d = Selected;
            if (d == null || d.Vm != vm.Name)
                return;
            ProgressForm.Run(this, "Disconnecting " + d.Name, (p, c) => UsbDevices.GiveBack(vm, d.InstanceId, t => p(t, -1)), false, Fill);
        }

        void GiveBack()
        {
            UsbDevice d = Selected;
            if (d == null || !giveBack.Enabled)
                return;
            if (UsbDevices.Listed(d.InstanceId) &&
                !Actions.Confirm(this, $"A VM takes {d.Name} at each start. Windows' apps get it back now; the VM takes it again once you connect it here."))
                return;
            ProgressForm.Run(this, "Giving back " + d.Name, (p, c) => UsbDevices.Unshare(d, t => p(t, -1)), false, Fill);
        }

        void Install()
        {
            ProgressForm.Run(this, "usbipd-win", (p, c) => UsbDevices.Install(t => p(t, -1)), false, Fill);
        }
    }
}
