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

namespace VMacM
{
    /// <summary>
    /// vMac-M's extension in Visual Studio Code, which the developer tools put in and take out
    /// again. Visual Studio Code installs an extension for the Windows user through its own
    /// command line (code.cmd), with no administrator rights; each edition found gets it, the
    /// Insiders one too. An open window takes a new copy at its next start.
    /// </summary>
    public static class VisualStudioCodeSetup
    {
        /// <summary>The extension's ID in Visual Studio Code: publisher and name of its package.json.</summary>
        public const string ExtensionId = "svengdk.vmac-m";
        static string Vsix => Path.Combine(Paths.Bin, "vmac-m-vscode.vsix");
        static string Marker => Path.Combine(Paths.Bin, "vscode-installed.txt");

        /// <summary>An edition's command line and the name to say it by.</summary>
        sealed class Edition
        {
            public string Command, Name;
        }

        static List<Edition> Editions()
        {
            var found = new List<Edition>();
            void Add(string command, string name)
            {
                if (!string.IsNullOrEmpty(command) && File.Exists(command) &&
                    !found.Any(e => string.Equals(e.Command, command, StringComparison.OrdinalIgnoreCase)))
                    found.Add(new Edition { Command = command, Name = name });
            }
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string programs = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            foreach (string root in new[] { Path.Combine(local, "Programs"), programs })
            {
                Add(Path.Combine(root, "Microsoft VS Code", "bin", "code.cmd"), "Visual Studio Code");
                Add(Path.Combine(root, "Microsoft VS Code Insiders", "bin", "code-insiders.cmd"), "Visual Studio Code Insiders");
            }
            // One installed elsewhere, such as by a package manager, is on the PATH.
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                if (string.IsNullOrWhiteSpace(dir))
                    continue;
                try
                {
                    Add(Path.Combine(dir.Trim(), "code.cmd"), "Visual Studio Code");
                    Add(Path.Combine(dir.Trim(), "code-insiders.cmd"), "Visual Studio Code Insiders");
                }
                catch (ArgumentException)
                {
                    // an entry of the PATH that is no folder name
                }
            }
            return found;
        }

        /// <summary>Whether this PC has a Visual Studio Code.</summary>
        public static bool Any => Editions().Count > 0;

        /// <summary>Puts the extension into each Visual Studio Code that lacks this copy of it. Says what happened.</summary>
        public static List<string> Install()
        {
            var notes = new List<string>();
            if (!File.Exists(Vsix))
                return notes;
            List<Edition> all = Editions();
            if (all.Count == 0)
                return notes;
            string want = Sha256(Vsix) + " " + string.Join("|", all.Select(e => e.Command.ToLowerInvariant()).OrderBy(c => c, StringComparer.Ordinal));
            // The marker alone is not enough: the extension may have been removed in Visual Studio Code since.
            if (File.Exists(Marker) && File.ReadAllText(Marker).Trim() == want && all.All(Present))
                return notes;
            var done = new List<string>();
            foreach (Edition e in all)
            {
                string output = Run(e.Command, $"--install-extension \"{Vsix}\" --force", out int code);
                if (code == 0)
                    done.Add(e.Name);
                else
                    notes.Add($"The vMac-M extension did not go into {e.Name} (code {code}): {LastLine(output)}");
            }
            if (done.Count > 0)
                notes.Add("Visual Studio Code has vMac-M's extension: " + string.Join(", ", done) + ". Open windows take it at their next start.");
            if (done.Count == all.Count)
                File.WriteAllText(Marker, want);
            else if (File.Exists(Marker))
                File.Delete(Marker);
            Log.Info("Visual Studio Code extension: " + (done.Count > 0 ? string.Join(", ", done) : "not installed"));
            return notes;
        }

        /// <summary>Takes the extension out of each Visual Studio Code. Says what happened.</summary>
        public static List<string> Uninstall()
        {
            var notes = new List<string>();
            var done = new List<string>();
            foreach (Edition e in Editions())
            {
                if (!Present(e))
                    continue;
                string output = Run(e.Command, "--uninstall-extension " + ExtensionId, out int code);
                // An extension that is not there is taken out: Visual Studio Code says so with code 1.
                if (code == 0 || output.IndexOf("is not installed", StringComparison.OrdinalIgnoreCase) >= 0)
                    done.Add(e.Name);
                else
                    notes.Add($"The vMac-M extension did not leave {e.Name} (code {code}): {LastLine(output)}");
            }
            if (File.Exists(Marker))
                File.Delete(Marker);
            if (done.Count > 0)
                notes.Add("vMac-M's extension left " + string.Join(", ", done) + ".");
            return notes;
        }

        static bool Present(Edition e)
        {
            string list = Run(e.Command, "--list-extensions", out int code);
            return code == 0 && list.Split('\n').Any(l => l.Trim().Equals(ExtensionId, StringComparison.OrdinalIgnoreCase));
        }

        static string LastLine(string output)
        {
            string line = (output ?? "").Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
            return string.IsNullOrEmpty(line) ? "Visual Studio Code gave no reason." : line;
        }

        /// <summary>Runs Visual Studio Code's command line, a batch file, with no window, and returns what it printed.</summary>
        static string Run(string command, string args, out int exitCode)
        {
            string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            var info = new ProcessStartInfo(cmd, $"/d /s /c \"\"{command}\" {args}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            // A terminal of Visual Studio Code that runs vMac-M's tools would have this run open in its window.
            foreach (string name in new[] { "ELECTRON_RUN_AS_NODE", "VSCODE_IPC_HOOK_CLI", "VSCODE_IPC_HOOK" })
                info.EnvironmentVariables.Remove(name);
            try
            {
                using (Process p = Process.Start(info))
                {
                    // Both streams at once: a full pipe of one would stop the program.
                    var errors = p.StandardError.ReadToEndAsync();
                    string output = p.StandardOutput.ReadToEnd();
                    errors.Wait();
                    if (!p.WaitForExit(5 * 60 * 1000))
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
                    return output + errors.Result;
                }
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is InvalidOperationException || e is IOException)
            {
                exitCode = -1;
                return e.Message;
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
