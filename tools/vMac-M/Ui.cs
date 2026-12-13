// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace VMacM.App
{
    /// <summary>What every window of the app shares: its font, scaling and spacing.</summary>
    class AppForm : Form
    {
        bool layoutResumed;

        public AppForm()
        {
            // Layout waits until the window loads: then Windows Forms scales the whole window once,
            // from the sizes it was built with, for a screen at 100%, to the screen's DPI.
            SuspendLayout();
            Font = SystemFonts.MessageBoxFont;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Icon = AppHost.AppIcon;
            StartPosition = FormStartPosition.CenterScreen;
        }

        protected override void OnLoad(EventArgs e)
        {
            if (!layoutResumed)
            {
                layoutResumed = true;
                ResumeLayout(false);
                PerformLayout();
            }
            base.OnLoad(e);
        }

        protected static Label Caption(string text, bool bold = false) => new Label
        {
            Text = text,
            AutoSize = true,
            UseMnemonic = false,
            Margin = new Padding(3, 8, 3, 3),
            Font = bold ? new Font(SystemFonts.MessageBoxFont, FontStyle.Bold) : SystemFonts.MessageBoxFont,
            MaximumSize = new Size(560, 0),
        };

        protected static Label Note(string text) => new Label
        {
            Text = text,
            AutoSize = true,
            UseMnemonic = false,
            Margin = new Padding(3, 2, 3, 6),
            ForeColor = SystemColors.GrayText,
            MaximumSize = new Size(560, 0),
        };

        protected static TableLayoutPanel Grid(int columns)
        {
            var t = new TableLayoutPanel
            {
                ColumnCount = columns,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top,
                Padding = new Padding(8),
            };
            // Columns as wide as their widest control: a column that takes a share of the width
            // gets none while the window scales, and squeezes its controls.
            for (int i = 0; i < columns; i++)
                t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            return t;
        }

        protected static FlowLayoutPanel Buttons(params Button[] buttons)
        {
            var f = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                Dock = DockStyle.Bottom,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(8),
            };
            foreach (Button b in buttons)
            {
                b.AutoSize = true;
                b.MinimumSize = new Size(88, 28);
                f.Controls.Add(b);
            }
            return f;
        }
    }

    /// <summary>A long piece of work with its progress, which a Cancel button stops where the work allows.</summary>
    sealed class ProgressForm : AppForm
    {
        readonly Label status = new Label { AutoSize = false, Dock = DockStyle.Top, Height = 40, TextAlign = ContentAlignment.BottomLeft };
        readonly ProgressBar bar = new ProgressBar { Dock = DockStyle.Top, Height = 22, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30 };
        readonly Button cancel = new Button { Text = "Cancel" };
        readonly CancellationTokenSource cts = new CancellationTokenSource();
        DateTime lastUpdate = DateTime.MinValue;
        bool finished;

        ProgressForm(string title, bool cancellable)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ClientSize = new Size(460, 130);
            ShowInTaskbar = true;
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 8, 14, 0) };
            body.Controls.Add(bar);
            body.Controls.Add(status);
            Controls.Add(body);
            cancel.Enabled = cancellable;
            cancel.Click += (s, e) =>
            {
                cancel.Enabled = false;
                status.Text = "Stopping...";
                cts.Cancel();
            };
            Controls.Add(Buttons(cancel));
            status.Text = title;
        }

        void Report(string text, double percent)
        {
            if (IsDisposed || !IsHandleCreated)
                return;
            if ((DateTime.UtcNow - lastUpdate).TotalMilliseconds < 100 && percent < 100)
                return;
            lastUpdate = DateTime.UtcNow;
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed || cts.IsCancellationRequested)
                    return;
                status.Text = text;
                if (percent >= 0)
                {
                    bar.Style = ProgressBarStyle.Continuous;
                    bar.Value = (int)Math.Max(0, Math.Min(100, percent));
                }
                else
                    bar.Style = ProgressBarStyle.Marquee;
            }));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!finished && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (cancel.Enabled)
                    cancel.PerformClick();
            }
            base.OnFormClosing(e);
        }

        /// <summary>
        /// Runs @work on a thread of its own while the window shows its progress. @done runs on the
        /// app's thread once it succeeded; an error shows in a message.
        /// </summary>
        public static void Run(IWin32Window owner, string title, Action<Action<string, double>, CancellationToken> work, bool cancellable = false,
            Action done = null)
        {
            var form = new ProgressForm(title, cancellable);
            form.Show(owner);
            var t = new Thread(() =>
            {
                Exception error = null;
                try
                {
                    work(form.Report, form.cts.Token);
                }
                catch (Exception e)
                {
                    error = e;
                }
                form.BeginInvoke((Action)(() =>
                {
                    form.finished = true;
                    form.Close();
                    if (error == null)
                        done?.Invoke();
                    else if (error is OperationCanceledException)
                        MessageBox.Show(owner, title + ": stopped.", "vMac-M", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    else
                    {
                        if (!(error is VMacException))
                            Log.Error(title, error);
                        MessageBox.Show(owner, error.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    AppHost.Current?.Refresh();
                }));
            }) { IsBackground = true, Name = title };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
    }

    /// <summary>A question for a line of text.</summary>
    sealed class PromptForm : AppForm
    {
        readonly TextBox box = new TextBox { Width = 360 };

        PromptForm(string title, string question, string value)
        {
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ClientSize = new Size(420, 150);
            var grid = Grid(1);
            grid.Controls.Add(Caption(question));
            box.Text = value ?? "";
            grid.Controls.Add(box);
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
            Controls.Add(grid);
            Controls.Add(Buttons(cancel, ok));
            AcceptButton = ok;
            CancelButton = cancel;
        }

        public static string Ask(IWin32Window owner, string title, string question, string value = "")
        {
            using (var f = new PromptForm(title, question, value))
                return f.ShowDialog(owner) == DialogResult.OK ? f.box.Text.Trim() : null;
        }
    }

    /// <summary>What the tray menu and the Control Center do to a VM.</summary>
    static class Actions
    {
        public static void Stop(AppHost host, Vm vm, bool kill)
        {
            if (!vm.IsRunning)
                return;
            host.RunSta(kill ? $"Turning {vm.DisplayName} off" : $"Shutting {vm.DisplayName} down", () => VmControl.Stop(vm, kill),
                () => host.Refresh());
        }

        public static bool Confirm(IWin32Window owner, string text) =>
            MessageBox.Show(owner, text, "vMac-M", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.OK;

        public static void OpenFolder(string folder)
        {
            if (Directory.Exists(folder))
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true })?.Dispose();
        }

        public static void OpenFile(string file)
        {
            if (File.Exists(file))
                Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
        }

        /// <summary>Runs vmacmsrvctl with administrator rights, which Windows asks for, and waits for it.</summary>
        public static int Elevated(params string[] args)
        {
            Elevation.Srvctl(args);
            return 0;
        }
    }
}
