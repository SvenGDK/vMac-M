// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace VMacM
{
    /// <summary>What vMac-M does with administrator rights: vmacmsrvctl, run again with them, which Windows asks for.</summary>
    public static class Elevation
    {
        /// <summary>Runs vmacmsrvctl with administrator rights and waits for it; throws with what it said where it failed.</summary>
        public static void Srvctl(params string[] args)
        {
            // vmacmsrvctl of the same build as this code, beside it; else the installed one.
            string exe = Path.Combine(Path.GetDirectoryName(typeof(Elevation).Assembly.Location), "vmacmsrvctl.exe");
            if (!File.Exists(exe))
                exe = Path.Combine(Paths.Bin, "vmacmsrvctl.exe");
            if (!File.Exists(exe))
                throw new VMacException($"There is no {exe}. Run Install.cmd again.");
            string output = Path.Combine(Path.GetTempPath(), "vmac-m-" + Guid.NewGuid().ToString("n") + ".txt");
            var all = args.Concat(new[] { "--output-file", output, "--data", Paths.Data });
            try
            {
                using (Process p = Process.Start(new ProcessStartInfo(exe, Run.Join(all))
                       { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }))
                {
                    p.WaitForExit();
                    string said = File.Exists(output) ? File.ReadAllText(output).Trim() : "";
                    if (File.Exists(output))
                        File.Delete(output);
                    if (p.ExitCode != 0)
                        throw new VMacException(said.Length > 0 ? said : "It did not work. The log has the reason: " + Log.File);
                }
            }
            catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                throw new VMacException("Nothing changed: Windows' request for administrator rights was declined, or nobody answered it.");
            }
        }
    }
}
