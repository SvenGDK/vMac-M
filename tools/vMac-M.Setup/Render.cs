// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace VMacMSetup
{
    /// <summary>
    /// Setup.exe /render FOLDER: saves a picture of each page of the wizard, at 100 % and at 150 %, with made-up
    /// data of a PC. The window is made off the screen and nothing is installed, looked up or changed: it is
    /// how the pages are checked for clipped text and misplaced controls without anyone at the desktop.
    /// </summary>
    static class Render
    {
        const long GiB = 1L << 30;
        const string Beside = @"C:\Users\Sam\Downloads\vMac-M-main", Single = @"C:\vMac-M";

        /// <summary>The drives of a made-up PC: an SSD, a hard disk, a drive of another format, and a full one.</summary>
        sealed class SampleDrives : IDrives
        {
            readonly List<DriveFacts> drives = new List<DriveFacts>
            {
                new DriveFacts { Letter = 'C', Ready = true, Fixed = true, Format = "NTFS", Free = 412 * GiB, Total = 931 * GiB, Kind = DriveKind.Ssd },
                new DriveFacts { Letter = 'D', Ready = true, Fixed = true, Format = "NTFS", Free = 2890 * GiB, Total = 3726 * GiB, Kind = DriveKind.Hdd },
                new DriveFacts { Letter = 'E', Ready = true, Fixed = true, Format = "exFAT", Free = 301 * GiB, Total = 465 * GiB, Kind = DriveKind.Ssd },
                new DriveFacts { Letter = 'F', Ready = true, Fixed = true, Format = "NTFS", Free = 38 * GiB, Total = 238 * GiB, Kind = DriveKind.Ssd },
            };

            public DriveFacts Get(char letter) => drives.FirstOrDefault(d => d.Letter == char.ToUpperInvariant(letter));
            public List<DriveFacts> Fixed() => drives.ToList();
        }

        static PcFacts Pc(bool good) => new PcFacts
        {
            Build = 26100,
            X64 = true,
            MemoryBytes = (good ? 32 : 8) * GiB,
            SmartAppControl = good ? 0 : 1,
            GraphicsCards = new List<string> { "NVIDIA GeForce RTX 4080 SUPER", "Intel(R) UHD Graphics 770" },
        };

        static Session NewSession(Origin origin, Mode mode, bool single = false, bool goodPc = true)
        {
            string root = single ? Single : Beside;
            var s = new Session
            {
                Sample = true,
                Mode = mode,
                Origin = new Origin { Exe = origin.Exe, Root = single ? null : root, Payload = single ? origin.Payload : null },
                Pc = Pc(goodPc),
                Drives = new SampleDrives(),
                Clouds = new List<string> { @"C:\Users\Sam\OneDrive" },
                DefaultRoot = Single,
                License = origin.License(origin.Root) ?? "GNU GENERAL PUBLIC LICENSE\nVersion 2, June 1991\n\n(The LICENSE file of vMac-M's folder shows here.)",
                Choices = new Choices { Root = root, Data = Path.Combine(root, "data"), Update = mode == Mode.Update, Vm = true },
            };
            if (mode == Mode.Update)
                s.Choices.Data = @"D:\vMac-M";
            if (mode == Mode.Remove)
                s.Removal = new RemovalFacts
                {
                    Folders = new Folders(Single, Path.Combine(Single, "data")),
                    DeveloperTools = true, Service = true, InWindows = true, Entry = true, MadeBySetup = true, Usbipd = true, HasVmData = true,
                    Vms = new List<string> { "macos", "new" },
                    ProgramBytes = 1512L << 20, VmBytes = 61 * GiB + (300L << 20), FileBytes = 42L << 20,
                };
            return s;
        }

        public static int Run(string folder, Origin origin)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Directory.CreateDirectory(folder);
            // The setting Program.UseConfiguration gives Windows Forms: the log says whether it took it.
            object follows = typeof(Form).Assembly.GetType("System.Windows.Forms.DpiHelper")
                ?.GetProperty("EnableDpiChangedMessageHandling", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
                ?.GetValue(null);
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                SetupLog.Write($"The screen has {g.DpiX:0} dots an inch. Windows Forms follows each screen's scale: {follows ?? "unknown"}.");
            foreach (float scale in new[] { 1f, 1.5f })
            {
                Ui.Simulate(scale);
                Pages(folder, (int)(scale * 100), origin);
            }
            return Program.Ok;
        }

        static void Pages(string folder, int percent, Origin origin)
        {
            int n = 0;
            void Shot(string name, Session s, Func<WizardForm, Page> page, Action<WizardForm> before = null, Action<WizardForm> after = null)
            {
                using (var w = new WizardForm(s))
                {
                    w.StartPosition = FormStartPosition.Manual;
                    w.Location = new Point(-30000, -30000);
                    w.ShowInTaskbar = false;
                    w.Show();
                    before?.Invoke(w);
                    Page p = page(w);
                    // A page in the middle of the wizard has a page to go back to.
                    if (p != w.Welcome && p != w.Remove && p != w.Done)
                        w.Open(s.Mode == Mode.Remove ? (Page)w.Remove : w.Welcome);
                    w.Open(p, true);
                    after?.Invoke(w);
                    Application.DoEvents();
                    using (var picture = new Bitmap(w.Shell.Width, w.Shell.Height))
                    {
                        w.Shell.DrawToBitmap(picture, new Rectangle(0, 0, picture.Width, picture.Height));
                        picture.Save(Path.Combine(folder, $"{++n:00}-{name}@{percent}.png"), ImageFormat.Png);
                    }
                    w.Close();
                }
            }

            Shot("welcome", NewSession(origin, Mode.Install), w => w.Welcome);
            Shot("welcome-stopped", NewSession(origin, Mode.Install, goodPc: false), w => w.Welcome);
            Shot("welcome-update", NewSession(origin, Mode.Update), w => w.Welcome);
            Shot("license", NewSession(origin, Mode.Install), w => w.License);
            Shot("files", NewSession(origin, Mode.Install, single: true), w => w.Files, w => w.Files.Sample(Single, 44L << 20));
            Shot("data", NewSession(origin, Mode.Install), w => w.Data);
            Shot("data-refused", NewSession(origin, Mode.Install), w => w.Data, null, w => w.Data.Sample(@"C:\Users\Sam\OneDrive\Dokumente\vMac-M"));
            Shot("macos", NewSession(origin, Mode.Install), w => w.Macos);
            Shot("macos-more", NewSession(origin, Mode.Install), w => w.Macos, null, w => w.Macos.ShowMore(true));
            Shot("options", NewSession(origin, Mode.Install), w => w.Options);
            Shot("options-portable", NewSession(origin, Mode.Install), w => w.Options, null, w => w.Options.SamplePortable(true));

            Session installing = NewSession(origin, Mode.Install);
            installing.Choices.DeveloperTools = true;
            List<StepId> plan = Steps.Plan(installing.Choices, VmFound.None, false);
            string[] printed =
            {
                "Checking this PC", "Unpacking the programs: QEMU, Reims and Ambrosia", "vMac-M's tools are current.",
                "vmacmctl and vmacmsrvctl are on the PATH of new terminals, with Tab completion.", "Setting up the developer tools",
                "Putting vMac-M's extension into Visual Studio...", "vMac-M's developer tools are on.", "Changed.", "Installing macOS",
                $"Downloading macOS {MacosFacts.Version} from Apple ({MacosFacts.SizeText})",
            };
            Shot("installing", installing, w => w.Progress, null, w => w.Progress.Sample(plan, plan.IndexOf(StepId.Download),
                $"Downloading macOS {MacosFacts.Version} from Apple ({MacosFacts.SizeText})", 52.3, printed, null));
            Session failed = NewSession(origin, Mode.Install);
            failed.Choices.DeveloperTools = true;
            Shot("installing-failed", failed, w => w.Progress, null, w => w.Progress.Sample(plan, plan.IndexOf(StepId.Macos), "Checking this PC", -1,
                printed.Concat(new[] { "Checking the download", "Checking this PC" }).ToArray(),
                "This PC's graphics card can't draw macOS. Install its newest driver and try again."));

            Session done = NewSession(origin, Mode.Install);
            done.Outcome = new Outcome { VmInstalled = true, MacosStarted = true, Vm = VmFound.Ready, VmFacts = new VmResult { Cpus = 12, MemoryMiB = 16384 } };
            Shot("done", done, w => w.Done);
            Session portable = NewSession(origin, Mode.Install);
            portable.Choices.Portable = true;
            portable.Choices.Vm = false;
            portable.Outcome = new Outcome();
            Shot("done-portable", portable, w => w.Done);
            Session updated = NewSession(origin, Mode.Update);
            updated.Choices.Vm = false;
            updated.Outcome = new Outcome { Unfinished = new List<string> { "new" } };
            Shot("done-updated", updated, w => w.Done);

            Shot("remove", NewSession(origin, Mode.Remove), w => w.Remove, null, w => w.Remove.Sample(true));
            Session removing = NewSession(origin, Mode.Remove);
            List<StepId> removal = removing.Removal.Plan(true);
            Shot("removing", removing, w => w.Progress, null, w => w.Progress.Sample(removal, removal.IndexOf(StepId.RemoveVms), Steps.Title(StepId.RemoveVms), -1,
                removal.Take(removal.IndexOf(StepId.RemoveVms) + 1).Select(Steps.Title).ToArray(), null));
            Session removed = NewSession(origin, Mode.Remove);
            removed.Removed = new RemovalOutcome { VmsStay = true, SelfDelete = true };
            removed.SelfDelete = true;
            Shot("removed", removed, w => w.Done);
        }
    }
}
