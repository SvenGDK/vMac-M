// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VMacM.OpenWith
{
    /// <summary>
    /// A Mac app as Windows' "Open with" offers it. vMac-M keeps one copy of this program per app,
    /// named after the app ("TextEdit (macOS).exe"), with a file of the same name beside it that
    /// says which app of which VM it stands for. Started with files, it hands them to vMac-M, which
    /// opens them in the app; started alone, it opens the app.
    /// </summary>
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            string self = Assembly.GetExecutingAssembly().Location;
            try
            {
                string about = Path.ChangeExtension(self, ".json");
                if (!File.Exists(about))
                    throw new FileNotFoundException("vMac-M makes this program stand for a Mac app: choose the app in a VM's settings, under Coherence.");
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(about));
                string app = Text(d, "App"), vm = Text(d, "Vm"), bundle = Text(d, "Bundle");
                if (vm.Length == 0 || bundle.Length == 0)
                    throw new InvalidDataException($"{about} names no VM or no app.");
                if (!File.Exists(app))
                    throw new FileNotFoundException($"vMac-M is not at {app} any more: set it up again.");
                var line = new StringBuilder("open ").Append(Quote(vm)).Append(' ').Append(Quote(bundle));
                foreach (string a in args)
                    line.Append(' ').Append(Quote(Path.GetFullPath(a)));
                using (Process.Start(new ProcessStartInfo(app, line.ToString()) { UseShellExecute = false }))
                {
                }
                return 0;
            }
            catch (Exception e) when (e is IOException || e is InvalidOperationException || e is ArgumentException ||
                                      e is System.ComponentModel.Win32Exception || e is UnauthorizedAccessException || e is NotSupportedException)
            {
                MessageBox.Show(e.Message, Path.GetFileNameWithoutExtension(self), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
        }

        static string Text(Dictionary<string, object> d, string key) => d != null && d.TryGetValue(key, out object v) ? v as string ?? "" : "";

        /// <summary>An argument as a Windows program reads it back from its command line.</summary>
        static string Quote(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
                return a;
            var b = new StringBuilder("\"");
            for (int i = 0; ; i++)
            {
                int slashes = 0;
                while (i < a.Length && a[i] == '\\')
                {
                    slashes++;
                    i++;
                }
                if (i == a.Length)
                {
                    b.Append('\\', slashes * 2);
                    break;
                }
                if (a[i] == '"')
                    b.Append('\\', slashes * 2 + 1);
                else
                    b.Append('\\', slashes);
                b.Append(a[i]);
            }
            return b.Append('"').ToString();
        }
    }
}
