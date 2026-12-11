// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace VMacMSetup
{
    enum Mode { Install, Update, Remove }

    /// <summary>What the pages of the wizard share.</summary>
    sealed class Session
    {
        public Arguments Args = new Arguments();
        public Origin Origin = new Origin();
        public Machine Machine;
        public WindowsSteps Windows;
        public IVmInstaller Vms;
        public Mode Mode = Mode.Install;
        /// <summary>What the pages have chosen so far.</summary>
        public Choices Choices;
        /// <summary>The folder the single download proposes for vMac-M's files.</summary>
        public string DefaultRoot;
        /// <summary>This PC and its drives; null until Setup has looked.</summary>
        public PcFacts Pc;
        public IDrives Drives;
        public List<string> Clouds = new List<string>();
        public string License;
        public RemovalFacts Removal;
        public bool DeleteVms;
        public Outcome Outcome;
        public RemovalOutcome Removed;
        /// <summary>Setup's own file and folder go once the window has closed.</summary>
        public bool SelfDelete;
        public int ExitCode;
        /// <summary>/render: the pages show what they are given, and nothing runs.</summary>
        public bool Sample;
        /// <summary>The tests run the wizard off the screen: its window takes no part in what the person at the PC does.</summary>
        public bool OffScreen;
    }

    /// <summary>A page of the wizard.</summary>
    abstract class Page : Stack
    {
        protected readonly WizardForm W;
        protected Session S => W.S;

        protected Page(WizardForm wizard)
        {
            W = wizard;
            Dock = DockStyle.Fill;
            Visible = false;
            // Where Windows shows text larger than usual, a page can be taller than the window: it scrolls then.
            AutoScroll = true;
        }

        public abstract string Title { get; }
        public virtual string NextText => "Next";
        public virtual bool CanNext => true;
        public virtual bool CanBack => true;
        public virtual string CancelText => "Cancel";
        /// <summary>The last page has no way on or back.</summary>
        public virtual bool Last => false;

        /// <summary>The page shows.</summary>
        public virtual void Opening() { }

        /// <summary>Next was chosen: false keeps the page.</summary>
        public virtual bool Advance() => true;

        /// <summary>The window is about to close: false keeps it open.</summary>
        public virtual bool Closing() => true;

        /// <summary>What the page allows has changed: the buttons follow.</summary>
        protected void Changed() => W.UpdateButtons();
    }

    /// <summary>
    /// The wizard: one window with a page at a time, and Back, Next and Cancel below. A new installation goes
    /// Welcome, License, Where macOS goes, macOS, Options, Installing, Done; an update Welcome, Installing,
    /// Done; a removal lists what it does, removes, and says what stays.
    /// </summary>
    sealed class WizardForm : SetupForm
    {
        public readonly Session S;
        readonly Panel shell = new Panel { Dock = DockStyle.Fill };
        readonly Panel header = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = SystemColors.Window };
        readonly Label title = new Label
        {
            AutoSize = false, Location = new Point(16, 0), Size = new Size(570, 64), TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false,
            ForeColor = SystemColors.WindowText,
        };
        readonly PictureBox picture = new PictureBox { Location = new Point(612, 16), Size = new Size(32, 32), SizeMode = PictureBoxSizeMode.Zoom };
        readonly Panel body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 14, 16, 6) };
        readonly Button back = Ui.Button("Back"), next = Ui.Button("Next"), cancel = Ui.Button("Cancel");
        readonly Stack<Page> history = new Stack<Page>();
        Page current;

        public readonly WelcomePage Welcome;
        public readonly LicensePage License;
        public readonly FilesPage Files;
        public readonly DataPage Data;
        public readonly MacosPage Macos;
        public readonly OptionsPage Options;
        public readonly ProgressPage Progress;
        public readonly DonePage Done;
        public readonly RemovePage Remove;

        public WizardForm(Session session)
        {
            S = session;
            Text = "vMac-M Setup";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            ClientSize = new Size(660, 540);

            title.Font = Ui.Title;
            header.Controls.Add(title);
            header.Controls.Add(picture);
            var footer = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8),
            };
            footer.Controls.Add(cancel);
            footer.Controls.Add(next);
            footer.Controls.Add(back);

            Welcome = new WelcomePage(this);
            License = new LicensePage(this);
            Files = new FilesPage(this);
            Data = new DataPage(this);
            Macos = new MacosPage(this);
            Options = new OptionsPage(this);
            Progress = new ProgressPage(this);
            Done = new DonePage(this);
            Remove = new RemovePage(this);
            foreach (Page p in new Page[] { Welcome, License, Files, Data, Macos, Options, Progress, Done, Remove })
                body.Controls.Add(p);

            // Windows Forms docks from the last control to the first: the body takes what the others leave.
            shell.Controls.Add(body);
            shell.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = SystemColors.ControlLight });
            shell.Controls.Add(footer);
            shell.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = SystemColors.ControlLight });
            shell.Controls.Add(header);
            Controls.Add(shell);

            AcceptButton = next;
            back.Click += (s, e) => GoBack();
            next.Click += (s, e) => GoNext();
            cancel.Click += (s, e) => Close();
        }

        /// <summary>The part of the window below its title bar, as /render saves it.</summary>
        public Control Shell => shell;

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            picture.Image = Ui.AppPicture(Math.Max(16, picture.Width));
            if (!S.Sample)
                Begin();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            picture.Image = Ui.AppPicture(Math.Max(16, picture.Width));
            current?.PerformLayout();
        }

        /// <summary>The size of the title's font, in points.</summary>
        public float TitleSize => title.Font.SizeInPoints;

        protected override bool ShowWithoutActivation => S.Sample || S.OffScreen;

        /// <summary>The page that shows.</summary>
        public Page Current => current;

        /// <summary>Does what the Next button does.</summary>
        public void Next() => GoNext();

        /// <summary>Finds out what this run is, a new installation, an update or a removal, and shows its first page.</summary>
        void Begin()
        {
            S.Clouds = Places.Clouds();
            if (S.Mode == Mode.Remove)
            {
                Open(Remove);
                return;
            }
            try
            {
                if (S.Origin.Root != null)
                    UseRoot(S.Origin.Root);
                else
                {
                    S.DefaultRoot = Places.Normal(S.Args.Folder ?? Flow.DefaultRoot(S.Windows));
                    S.Choices = Flow.New(null, null, S.Args, S.Origin.Payload);
                }
            }
            catch (UsageException e)
            {
                MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                S.ExitCode = Program.WrongArguments;
                Close();
                return;
            }
            S.License = S.Origin.License(S.Origin.Root);
            Open(Welcome);
            CheckPc();
        }

        /// <summary>
        /// vMac-M's folder is known: beside Setup.exe, or as the Files page of the single download named it.
        /// Where vMac-M is installed there, the run becomes an update.
        /// </summary>
        public void UseRoot(string root)
        {
            Folders site = Folders.Of(root);
            if (site.Installed)
            {
                S.Mode = Mode.Update;
                S.Choices = Flow.Update(site, S.Args, S.Windows, S.Origin.Payload);
            }
            else
            {
                S.Mode = Mode.Install;
                if (S.Choices == null || S.Choices.Update)
                    S.Choices = Flow.New(root, null, S.Args, S.Origin.Payload);
                if (!Words.SamePath(S.Choices.Root ?? "", root))
                    S.Choices.Data = null;
                S.Choices.Root = Words.Trim(root);
            }
        }

        /// <summary>Looks at this PC and its drives on a thread of its own, which takes Windows a second, and fills the Welcome page.</summary>
        public void CheckPc()
        {
            if (S.Sample)
                return;
            S.Pc = null;
            Welcome.Fill();
            UpdateButtons();
            string root = S.Origin.Root;
            Payload payload = S.Origin.Payload;
            var thread = new Thread(() =>
            {
                PcFacts pc = PcFacts.Read();
                IDrives drives = new PcDrives();
                Flow.ReadMacosFacts(root, payload);
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        S.Pc = pc;
                        S.Drives = drives;
                        Welcome.Fill();
                        UpdateButtons();
                    }));
                }
                catch (InvalidOperationException)
                {
                    // The window closed meanwhile.
                }
            }) { IsBackground = true, Name = "Checking this PC" };
            thread.Start();
        }

        Page After(Page p)
        {
            if (p == Remove)
                return Progress;
            if (p == Welcome)
                return S.Mode == Mode.Update ? (Page)Progress : License;
            if (p == License)
                return S.Origin.Root == null ? (Page)Files : Data;
            if (p == Files)
                return S.Mode == Mode.Update ? (Page)Progress : Data;
            if (p == Data)
                return Macos;
            if (p == Macos)
                return Options;
            if (p == Options)
                return Progress;
            return p == Progress ? Done : null;
        }

        /// <summary>Shows a page. With @keep, Back leads to the page that showed before.</summary>
        public void Open(Page page, bool keep = false)
        {
            if (keep && current != null)
                history.Push(current);
            if (current != null)
                current.Visible = false;
            current = page;
            page.Opening();
            title.Text = page.Title;
            page.Visible = true;
            page.PerformLayout();
            UpdateButtons();
            if (!S.Sample && !S.OffScreen)
                (next.Enabled && next.Visible ? next : cancel).Select();
        }

        void GoNext()
        {
            if (current == null || !current.CanNext || !current.Advance())
                return;
            Page to = After(current);
            if (to == null)
                return;
            Open(to, true);
        }

        void GoBack()
        {
            if (current == null || !current.CanBack || history.Count == 0)
                return;
            Open(history.Pop());
        }

        /// <summary>The work of the Installing page is done: its last page shows, with no way back.</summary>
        public void Finish()
        {
            history.Clear();
            Open(Done);
        }

        public void UpdateButtons()
        {
            if (current == null)
                return;
            title.Text = current.Title;
            back.Visible = next.Visible = !current.Last;
            back.Enabled = current.CanBack && history.Count > 0;
            next.Enabled = current.CanNext;
            next.Text = current.NextText;
            cancel.Text = current.CancelText;
            AcceptButton = current.Last ? cancel : next;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (current != null && e.CloseReason == CloseReason.UserClosing && !current.Closing())
                e.Cancel = true;
            base.OnFormClosing(e);
        }
    }
}
