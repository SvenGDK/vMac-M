// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace VMacM.App
{
    /// <summary>
    /// What the check of this installation finds (Checkup.cs): this PC, vMac-M's programs and setup,
    /// the developer tools and each VM, with what to do where something is wrong.
    /// </summary>
    sealed class CheckForm : AppForm
    {
        readonly ListView list = new ListView { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false, ShowItemToolTips = true };
        readonly Label summary = new Label { AutoSize = true, Margin = new Padding(3, 9, 12, 3) };
        readonly Button again = new Button { Text = "Check again" };
        readonly Button copy = new Button { Text = "Copy" };
        List<Finding> found = new List<Finding>();

        public CheckForm()
        {
            Text = "vMac-M - Check this installation";
            ClientSize = new Size(860, 460);
            MinimumSize = new Size(640, 320);
            list.Columns.Add("", LogicalToDeviceUnits(150));
            list.Columns.Add("", LogicalToDeviceUnits(70));
            list.Columns.Add("Found", LogicalToDeviceUnits(600));
            var close = new Button { Text = "Close" };
            close.Click += (s, e) => Close();
            again.Click += (s, e) => Check();
            copy.Click += (s, e) =>
            {
                if (found.Count > 0)
                    Clipboard.SetText(string.Join(Environment.NewLine, Checkup.Lines(found)));
            };
            FlowLayoutPanel buttons = Buttons(close, copy, again);
            buttons.Controls.Add(summary);
            Controls.Add(list);
            Controls.Add(buttons);
            CancelButton = close;
            Shown += (s, e) => Check();
        }

        void Check()
        {
            again.Enabled = copy.Enabled = false;
            list.Items.Clear();
            summary.Text = "Checking...";
            Task.Run(() =>
            {
                List<Finding> result;
                try
                {
                    result = Checkup.Run(area => Post(() => summary.Text = "Checking " + area + "..."));
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
                {
                    result = new List<Finding> { new Finding { Area = "Check", State = Finding.Problem, Text = e.Message } };
                }
                Post(() => Show(result));
            });
        }

        void Post(Action a)
        {
            if (IsDisposed || !IsHandleCreated)
                return;
            try
            {
                BeginInvoke(a);
            }
            catch (InvalidOperationException)
            {
                // the window closed meanwhile
            }
        }

        void Show(List<Finding> result)
        {
            found = result;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (Finding f in result)
            {
                var item = new ListViewItem(new[] { f.Area, f.State, f.Text }) { ToolTipText = string.IsNullOrEmpty(f.Fix) ? f.Text : f.Text + "\n" + f.Fix };
                if (f.State == Finding.Problem)
                    item.ForeColor = Color.Firebrick;
                else if (f.State == Finding.Note)
                    item.ForeColor = Color.DarkGoldenrod;
                list.Items.Add(item);
                if (!string.IsNullOrEmpty(f.Fix))
                    list.Items.Add(new ListViewItem(new[] { "", "", f.Fix }) { ForeColor = SystemColors.GrayText, ToolTipText = f.Fix });
            }
            list.EndUpdate();
            int problems = result.Count(f => f.State == Finding.Problem), notes = result.Count(f => f.State == Finding.Note);
            summary.Text = problems == 0 && notes == 0 ? "All is well." : $"{problems} problem{(problems == 1 ? "" : "s")}, {notes} note{(notes == 1 ? "" : "s")}.";
            again.Enabled = copy.Enabled = true;
        }
    }
}
