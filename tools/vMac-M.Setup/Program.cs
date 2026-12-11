// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace VMacMSetup
{
    /// <summary>
    /// vMac-M's Setup: the installation of Install.cmd in a window, for people who prefer a guided setup to
    /// a console.
    ///
    ///   Setup.exe                         the wizard: a new installation, or an update where vMac-M is installed
    ///   Setup.exe /uninstall              removes vMac-M
    ///   Setup.exe /quiet [OPTIONS]        the same without a window
    ///   Setup.exe /?                      lists the options
    ///   Setup.exe /pack FOLDER /out FILE  makes the single download: this program with vMac-M's files appended
    ///   Setup.exe /render FOLDER          saves a picture of each page of the wizard, for its tests
    /// </summary>
    static class Program
    {
        public const int Ok = 0, Failed = 1, WrongArguments = 2, PcCannot = 3;

        public static string Version => typeof(Program).Assembly.GetName().Version.ToString(3);

        [STAThread]
        static int Main(string[] argv)
        {
            UseConfiguration();
            // vMac-M's tools take another data folder from these variables, as tests give them one. The tools Setup
            // runs work on the installation they are in.
            Environment.SetEnvironmentVariable("VMACM_DATA", null);
            Environment.SetEnvironmentVariable("VMACM_ROOT", null);
            Arguments a;
            try
            {
                a = Arguments.Parse(argv);
            }
            catch (UsageException e)
            {
                string message = e.Message + " Setup.exe /? lists the options.";
                if (Terminal.Open())
                    Console.Error.WriteLine(message);
                else
                    MessageBox.Show(message, "vMac-M Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return WrongArguments;
            }
            var machine = new Machine();
            var windows = new WindowsSteps(machine);
            if (a.Help)
            {
                string usage = Arguments.Usage(Flow.SystemDrive + "\\vMac-M");
                if (Terminal.Open())
                    Console.Out.Write(usage);
                else
                    MessageBox.Show(usage, "vMac-M Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return Ok;
            }

            SetupLog.Open(a.Log, a.Line);
            try
            {
                if (a.Pack != null)
                    return Pack(a);
                Origin origin = Origin.Find();
                if (a.Render != null)
                    return Render.Run(a.Render, origin);

                // One Setup at a time for each person: two would unpack into the same folders.
                using (var one = new Mutex(false, @"Local\vMac-M.Setup"))
                {
                    bool owned;
                    try
                    {
                        owned = one.WaitOne(0);
                    }
                    catch (AbandonedMutexException)
                    {
                        owned = true;
                    }
                    if (!owned)
                        return Say(a, "Setup of vMac-M runs already. Wait until it is done.", Failed);
                    try
                    {
                        if (a.Quiet)
                        {
                            Terminal.Open();
                            using (var stop = new CancellationTokenSource())
                            {
                                Console.CancelKeyPress += (s, e) =>
                                {
                                    e.Cancel = true;
                                    stop.Cancel();
                                };
                                return Quiet.Run(a, origin, machine, windows, new CoreVmInstaller(), () => new PcDrives(), PcFacts.Read,
                                    Console.Out, Console.Error, stop.Token);
                            }
                        }
                        return Window(a, origin, machine, windows);
                    }
                    finally
                    {
                        one.ReleaseMutex();
                    }
                }
            }
            catch (SetupException e)
            {
                SetupLog.Error("Setup", e);
                return Say(a, e.Message, Failed);
            }
            catch (Exception e)
            {
                // The top of the program: an error nobody expected ends it with its message and exit code 1, and the log keeps where it came from.
                SetupLog.Error("Setup", e);
                return Say(a, e.Message + " The log has the details: " + SetupLog.File, Failed);
            }
            finally
            {
                SetupLog.Close();
            }
        }

        /// <summary>The wizard, or the removal in a window.</summary>
        static int Window(Arguments a, Origin origin, Machine machine, WindowsSteps windows)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) =>
            {
                SetupLog.Error("Setup", e.Exception);
                MessageBox.Show(e.Exception.Message + "\n\nThe log has the details: " + SetupLog.File, "vMac-M Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            if (origin.Root == null && origin.Payload == null && !a.Uninstall)
                throw new SetupException(Origin.Lost);
            var session = new Session
            {
                Args = a,
                Origin = origin,
                Machine = machine,
                Windows = windows,
                Vms = new CoreVmInstaller(),
            };
            if (a.Uninstall)
            {
                Folders site = Quiet.RemovalSite(a, origin, windows);
                session.Mode = Mode.Remove;
                session.Removal = RemovalFacts.Read(site, machine, windows, a.Portable);
            }
            using (var wizard = new WizardForm(session))
            {
                Application.Run(wizard);
                if (session.SelfDelete)
                    Removal.DeleteSelfLater(session.Removal.Folders.Root);
                return session.ExitCode;
            }
        }

        static int Pack(Arguments a)
        {
            Terminal.Open();
            try
            {
                string output = a.Out ?? Path.Combine(a.Pack, "dist", "vMac-M-Setup.exe");
                int files = Payload.Pack(System.Reflection.Assembly.GetExecutingAssembly().Location, a.Pack, output);
                Console.Out.WriteLine($"{output}: {new FileInfo(output).Length / 1024:N0} KB, Setup and {files} files of {a.Pack}");
                return Ok;
            }
            catch (Exception e) when (e is SetupException || e is IOException || e is UnauthorizedAccessException)
            {
                SetupLog.Error("Pack", e);
                Console.Error.WriteLine(e.Message);
                return Failed;
            }
        }

        /// <summary>A message where Setup cannot start its work: on the error output of a run without a window, else in a box.</summary>
        static int Say(Arguments a, string message, int code)
        {
            if (a.Quiet || a.Pack != null || a.Render != null)
            {
                Terminal.Open();
                Console.Error.WriteLine(message);
            }
            else
                MessageBox.Show(message, "vMac-M Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return code;
        }

        /// <summary>
        /// Gives Windows Forms the setting the Control Center has in its vMac-M.exe.config: windows that follow
        /// the scale of each screen. Setup is one file and brings no .config beside it, so it writes the few
        /// lines to the temporary folder and names them as its configuration, before anything reads one.
        /// Where that fails, the windows keep the scale of the main screen.
        /// </summary>
        static void UseConfiguration()
        {
            try
            {
                string file = Path.Combine(Path.GetTempPath(), "vMac-M-Setup.config");
                const string text = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<configuration>\r\n" +
                                    "  <System.Windows.Forms.ApplicationConfigurationSection>\r\n" +
                                    "    <add key=\"DpiAwareness\" value=\"PerMonitorV2\" />\r\n" +
                                    "  </System.Windows.Forms.ApplicationConfigurationSection>\r\n</configuration>\r\n";
                if (!File.Exists(file) || File.ReadAllText(file) != text)
                    File.WriteAllText(file, text, new UTF8Encoding(false));
                AppDomain.CurrentDomain.SetData("APP_CONFIG_FILE", file);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // The main screen's scale it is.
            }
        }
    }

    /// <summary>
    /// What Setup prints. A program for windows has no console of its own: its lines go to the pipe or file
    /// it was started with, or else to the console of the terminal that started it.
    /// </summary>
    static class Terminal
    {
        static bool opened, usable;

        /// <summary>Makes Console.Out and Console.Error write where someone reads them; false where nobody does.</summary>
        public static bool Open()
        {
            if (opened)
                return usable;
            opened = true;
            bool outGiven = Given(GetStdHandle(-11)), errGiven = Given(GetStdHandle(-12));
            if (outGiven && errGiven)
                return usable = true;
            if (!AttachConsole(-1))
                return usable = outGiven || errGiven;
            // The parent's console: its own output, by name, whatever handles this program was started with.
            if (!outGiven)
                Console.SetOut(ConsoleWriter() ?? Console.Out);
            if (!errGiven)
                Console.SetError(ConsoleWriter() ?? Console.Error);
            return usable = true;
        }

        /// <summary>Whether a handle leads to a file or a pipe: a place output was sent to on purpose.</summary>
        static bool Given(IntPtr handle)
        {
            if (handle == IntPtr.Zero || handle == new IntPtr(-1))
                return false;
            int type = GetFileType(handle);
            return type == 1 || type == 3;
        }

        static TextWriter ConsoleWriter()
        {
            var handle = CreateFile("CONOUT$", 0x40000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle.IsInvalid)
                return null;
            return new StreamWriter(new FileStream(handle, FileAccess.Write), Console.OutputEncoding) { AutoFlush = true };
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AttachConsole(int process);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr GetStdHandle(int which);

        [DllImport("kernel32.dll")]
        static extern int GetFileType(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    }
}
