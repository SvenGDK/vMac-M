// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace VMacM.App
{
    /// <summary>
    /// vMac-M's app: the Control Center, the icon in the notification area, Coherence and the
    /// shared clipboard. One runs for each person; a second start hands its request to it.
    ///
    ///   vMac-M                      the Control Center
    ///   vMac-M --tray               in the notification area alone
    ///   vMac-M --autostart          as Windows signs in: starts the VMs set to user-logon
    ///   vMac-M start VM [VIEW]      starts a VM: window, coherence or headless
    ///   vMac-M coherence|window VM  switches a running VM's view
    ///   vMac-M launch VM BUNDLE     opens a macOS app, as a pinned app's taskbar button does
    ///   vMac-M launch-app VM APP    opens a macOS app alone: a VM that is off starts with no window, and only the app's windows show
    ///   vMac-M settings VM          a VM's settings
    ///   vMac-M new                  a new VM
    ///   vMac-M cleanup|memory|media disk cleanup, the memory cleaner, media download and conversion
    /// </summary>
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            var list = args.ToList();
            int dataAt = list.IndexOf("--data");
            if (dataAt >= 0 && dataAt + 1 < list.Count)
            {
                Paths.Use(list[dataAt + 1]);
                list.RemoveRange(dataAt, 2);
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => AppHost.Fail(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Error("vMac-M stopped", e.ExceptionObject as Exception);

            Dictionary<string, object> request;
            try
            {
                request = RequestOf(list);
            }
            catch (ArgumentException e)
            {
                MessageBox.Show(e.Message, "vMac-M", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 2;
            }
            try
            {
                Paths.EnsureFolders();
            }
            catch (VMacException e)
            {
                MessageBox.Show(e.Message, "vMac-M", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }

            // The app that runs already takes the request.
            if (Forward(request))
                return 0;
            using (var one = new Mutex(false, @"Local\" + AppLink.PipeName))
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
                {
                    // Another start is on its way up: it answers within moments.
                    for (int i = 0; i < 40; i++)
                    {
                        Thread.Sleep(250);
                        if (Forward(request))
                            return 0;
                    }
                    return 1;
                }
                using (var host = new AppHost())
                {
                    host.Handle(request, true);
                    Application.Run(host);
                }
                one.ReleaseMutex();
            }
            return 0;
        }

        static bool Forward(Dictionary<string, object> request)
        {
            Dictionary<string, object> answer;
            try
            {
                answer = AppLink.TrySend(request, 300, 30000);
            }
            catch (VMacException e)
            {
                MessageBox.Show(e.Message, "vMac-M", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return true;
            }
            if (answer == null)
                return false;
            if (answer.Str("error") is string error)
                MessageBox.Show(error, "vMac-M", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }

        static Dictionary<string, object> RequestOf(List<string> args)
        {
            var r = new Dictionary<string, object>();
            string first = args.FirstOrDefault() ?? "";
            switch (first)
            {
                case "":
                case "show":
                    r["command"] = "show";
                    break;
                case "--tray":
                    r["command"] = "tray";
                    break;
                case "--autostart":
                    r["command"] = "autostart";
                    break;
                case "start":
                    r["command"] = "start";
                    r["vm"] = Need(args, 1, "start VM");
                    if (args.Count > 2)
                        r["view"] = args[2];
                    break;
                case "coherence":
                case "window":
                    r["command"] = "view";
                    r["vm"] = Need(args, 1, first + " VM");
                    r["view"] = first;
                    break;
                case "launch":
                    r["command"] = "launch";
                    r["vm"] = Need(args, 1, "launch VM BUNDLE");
                    r["bundle"] = Need(args, 2, "launch VM BUNDLE");
                    break;
                case "launch-app":
                    // As a Mac app's shortcut in the Start menu and vmacmctl launch-app ask: the app alone, with nothing else of the VM on the desktop.
                    r["command"] = "launch";
                    r["vm"] = Need(args, 1, "launch-app VM APP");
                    r["bundle"] = Need(args, 2, "launch-app VM APP");
                    r["appOnly"] = true;
                    break;
                case "open":
                    // As Windows' "Open with" starts it for a Mac app, and vmacmctl open: "-" stands for the app macOS has for each file.
                    r["command"] = "open";
                    r["vm"] = Need(args, 1, "open VM BUNDLE FILE...");
                    r["bundle"] = Need(args, 2, "open VM BUNDLE FILE...");
                    r["files"] = args.Skip(3).Select(System.IO.Path.GetFullPath).ToArray();
                    break;
                case "settings":
                    r["command"] = "settings";
                    r["vm"] = Need(args, 1, "settings VM");
                    break;
                case "new":
                case "cleanup":
                case "memory":
                case "media":
                    r["command"] = first;
                    break;
                default:
                    throw new ArgumentException("vMac-M takes: show, start VM, coherence VM, window VM, settings VM, launch VM BUNDLE, " +
                                                "open VM BUNDLE FILE..., new, cleanup, memory, media, --tray. vmacmctl does all else from a terminal.");
            }
            return r;
        }

        static string Need(List<string> args, int i, string usage) =>
            i < args.Count ? args[i] : throw new ArgumentException("vMac-M " + usage);
    }
}
