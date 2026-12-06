// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace VMacM
{
    /// <summary>
    /// vMac-M in Visual Studio: the registration its extension and its MSBuild files read
    /// (HKEY_CURRENT_USER\Software\vMac-M), and the extension itself, in each Visual Studio 2022 and
    /// 2026 of this PC, for this Windows user.
    /// </summary>
    public static class VisualStudioSetup
    {
        public const string Key = @"Software\vMac-M";
        public const string ExtensionId = "vMac-M.VisualStudio.7B1C3A52-6F0E-4D7E-9A3B-2F9A8D4C1E01";
        static string Vsix => Path.Combine(Paths.Bin, "vMac-M.vsix");
        static string Marker => Path.Combine(Paths.Bin, "vsix-installed.txt");
        static string InstallLog => Path.Combine(Paths.Data, "logs", "vsix-install.log");

        sealed class Instance
        {
            public string Id;
            public string Path;
            public string Name;
        }

        /// <summary>Where vMac-M is, for the extension (Bin) and for projects of the Mac (MSBuild).</summary>
        public static void Register()
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Key))
            {
                key.SetValue("Bin", Paths.Bin);
                key.SetValue("Data", Paths.Data);
                key.SetValue("MSBuild", Path.Combine(Paths.Bin, "MSBuild"));
            }
        }

        public static void Unregister()
        {
            Registry.CurrentUser.DeleteSubKeyTree(Key, false);
        }

        /// <summary>Visual Studio 2022 (17.14 and later) and 2026, as Visual Studio's own vswhere lists them.</summary>
        static List<Instance> Instances()
        {
            var list = new List<Instance>();
            string vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer", "vswhere.exe");
            if (!File.Exists(vswhere))
                return list;
            string output = RunTool(vswhere, "-all -prerelease -products * -version [17.14,19.0) -format json -utf8", out int code);
            if (code != 0 || string.IsNullOrWhiteSpace(output))
                return list;
            foreach (object o in (Json.ParseAny(output) as object[]) ?? new object[0])
            {
                if (!(o is Dictionary<string, object> d) || d.Str("instanceId") == null || d.Str("installationPath") == null)
                    continue;
                list.Add(new Instance { Id = d.Str("instanceId"), Path = d.Str("installationPath"), Name = d.Str("displayName") ?? "Visual Studio" });
            }
            return list;
        }

        /// <summary>
        /// Puts the extension into each Visual Studio, where this vMac-M's VSIX is not in it yet; says
        /// what happened. A Visual Studio that runs keeps the old one until it is closed and this runs again.
        /// </summary>
        public static List<string> Install()
        {
            var notes = new List<string>();
            if (!File.Exists(Vsix))
                return notes;
            // Build Tools have no IDE and take no extension.
            List<Instance> all = Instances().Where(i => File.Exists(Installer(i))).ToList();
            if (all.Count == 0)
                return notes;
            string hash = Sha256(Vsix);
            string want = hash + " " + string.Join(",", all.Select(i => i.Id).OrderBy(i => i, StringComparer.Ordinal));
            // The marker alone is not enough: the extension may have been removed in Visual Studio since.
            if (File.Exists(Marker) && File.ReadAllText(Marker).Trim() == want && all.All(Present))
                return notes;
            Directory.CreateDirectory(Path.GetDirectoryName(InstallLog));
            var done = new List<string>();
            foreach (Instance vs in all)
            {
                string installer = Installer(vs);
                // An extension of the same version is replaced only after it is gone.
                RunTool(installer, $"/quiet /instanceIds:{vs.Id} /logFile:\"{InstallLog}\" /uninstall:{ExtensionId}", out int _);
                RunTool(installer, $"/quiet /instanceIds:{vs.Id} /logFile:\"{InstallLog}\" \"{Vsix}\"", out int code);
                if (code == 0)
                {
                    // Visual Studio keeps where each extension's code is in a cache. After a replacement it can
                    // still name the folder of the old copy, and the package then fails to load; this rebuilds it.
                    string devenv = Path.Combine(vs.Path, "Common7", "IDE", "devenv.exe");
                    if (File.Exists(devenv))
                        UpdateConfiguration(devenv);
                    done.Add(vs.Name);
                }
                else
                    notes.Add($"The vMac-M extension did not go into {vs.Name} (code {code}). Close Visual Studio and run Install.cmd again; " +
                              $"{InstallLog} says more.");
            }
            if (done.Count > 0)
                notes.Add("Visual Studio has vMac-M's extension: " + string.Join(", ", done) + ".");
            if (done.Count == all.Count)
                File.WriteAllText(Marker, want);
            Log.Info("Visual Studio extension: " + (done.Count > 0 ? string.Join(", ", done) : "not installed"));
            return notes;
        }

        /// <summary>Whether this PC has a Visual Studio that takes the extension.</summary>
        public static bool AnyVisualStudio => Instances().Any(i => File.Exists(Installer(i)));

        /// <summary>Takes the extension out of each Visual Studio that has it; says what went wrong.</summary>
        public static List<string> Uninstall()
        {
            var notes = new List<string>();
            foreach (Instance vs in Instances())
            {
                string installer = Installer(vs);
                if (!File.Exists(installer) || !Present(vs))
                    continue;
                Directory.CreateDirectory(Path.GetDirectoryName(InstallLog));
                RunTool(installer, $"/quiet /instanceIds:{vs.Id} /logFile:\"{InstallLog}\" /uninstall:{ExtensionId}", out int code);
                // Without the rebuilt cache, the next start would still look for the package that is gone.
                string devenv = Path.Combine(vs.Path, "Common7", "IDE", "devenv.exe");
                if (code == 0 && File.Exists(devenv))
                    UpdateConfiguration(devenv);
                if (code != 0)
                    notes.Add($"The vMac-M extension did not leave {vs.Name} (code {code}). Close Visual Studio and try again; {InstallLog} says more.");
                else
                    Log.Info("Visual Studio extension removed from " + vs.Name);
            }
            if (File.Exists(Marker))
                File.Delete(Marker);
            return notes;
        }

        static string Installer(Instance vs) => Path.Combine(vs.Path, "Common7", "IDE", "VSIXInstaller.exe");

        /// <summary>
        /// Whether a Visual Studio has the extension for this Windows user: its manifest is in the
        /// instance's folder of extensions (17.0_ID or 18.0_ID, where the Experimental instance is 18.0_IDExp).
        /// </summary>
        static bool Present(Instance vs)
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "VisualStudio");
            try
            {
                if (!Directory.Exists(root))
                    return false;
                foreach (string dir in Directory.GetDirectories(root, "*_" + vs.Id))
                {
                    string extensions = Path.Combine(dir, "Extensions");
                    if (!Directory.Exists(extensions))
                        continue;
                    foreach (string manifest in Directory.EnumerateFiles(extensions, "extension.vsixmanifest", SearchOption.AllDirectories))
                    {
                        if (File.ReadAllText(manifest).IndexOf("Id=\"" + ExtensionId + "\"", StringComparison.OrdinalIgnoreCase) >= 0)
                            return true;
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
            return false;
        }

        /// <summary>
        /// devenv /updateconfiguration, without redirected output: processes devenv starts could inherit
        /// the pipes and hold a read of them open long after devenv ends.
        /// </summary>
        static void UpdateConfiguration(string devenv)
        {
            using (Process p = Process.Start(new ProcessStartInfo(devenv, "/updateconfiguration") { UseShellExecute = false, CreateNoWindow = true }))
            {
                if (p.WaitForExit(10 * 60 * 1000))
                    return;
                Log.Info("devenv /updateconfiguration did not end in 10 minutes: " + devenv);
            }
        }

        static string RunTool(string exe, string args, out int exitCode)
        {
            var info = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using (Process p = Process.Start(info))
            {
                // Both streams at once: a full pipe of one would stop the program.
                var errors = p.StandardError.ReadToEndAsync();
                string output = p.StandardOutput.ReadToEnd();
                errors.Wait();
                // VSIXInstaller can take minutes where Visual Studio updates its caches.
                if (!p.WaitForExit(15 * 60 * 1000))
                {
                    try
                    {
                        p.Kill();
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    exitCode = -1;
                    return output;
                }
                exitCode = p.ExitCode;
                return output;
            }
        }

        static string Sha256(string file)
        {
            using (var sha = SHA256.Create())
            using (FileStream s = File.OpenRead(file))
                return string.Concat(sha.ComputeHash(s).Select(b => b.ToString("x2")));
        }
    }
}
