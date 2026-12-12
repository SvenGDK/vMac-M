// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace VMacM
{
    public sealed class RunResult
    {
        public int ExitCode;
        public string Output = "";
        public string Errors = "";
        public string All => (Output + Environment.NewLine + Errors).Trim();
    }

    /// <summary>Runs programs and collects what they print.</summary>
    public static class Run
    {
        /// <summary>Quotes an argument as Windows' programs read their command line.</summary>
        public static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"', '\n' }) < 0)
                return arg;
            var sb = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\')
                {
                    slashes++;
                    continue;
                }
                if (c == '"')
                    sb.Append('\\', slashes * 2 + 1).Append('"');
                else
                    sb.Append('\\', slashes).Append(c);
                slashes = 0;
            }
            return sb.Append('\\', slashes * 2).Append('"').ToString();
        }

        public static string Join(IEnumerable<string> args) => string.Join(" ", args.Select(Quote));

        /// <summary>
        /// Runs a program to its end: what it printed and its exit code. With @cancel, the program
        /// and every process it starts end when it is cancelled, and when this program ends: give
        /// none for a program that starts a VM, which runs on after it.
        /// </summary>
        public static RunResult Program(string exe, IEnumerable<string> args, IDictionary<string, string> env = null,
            Action<string> line = null, TimeSpan? timeout = null, string input = null, string workingDir = null,
            CancellationToken cancel = default)
        {
            var start = new ProcessStartInfo(exe, Join(args))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = input != null,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = workingDir ?? Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory,
            };
            if (env != null)
                foreach (var kv in env)
                    start.EnvironmentVariables[kv.Key] = kv.Value;
            var result = new RunResult();
            var output = new StringBuilder();
            var errors = new StringBuilder();
            using (var p = new Process { StartInfo = start })
            using (var group = cancel.CanBeCanceled ? new Native.ProcessGroup() : null)
            {
                using (var outDone = new ManualResetEvent(false))
                using (var errDone = new ManualResetEvent(false))
                {
                    p.OutputDataReceived += (s, e) =>
                    {
                        if (e.Data == null)
                        {
                            outDone.Set();
                            return;
                        }
                        lock (output)
                            output.AppendLine(e.Data);
                        line?.Invoke(e.Data);
                    };
                    p.ErrorDataReceived += (s, e) =>
                    {
                        if (e.Data == null)
                        {
                            errDone.Set();
                            return;
                        }
                        lock (errors)
                            errors.AppendLine(e.Data);
                        line?.Invoke(e.Data);
                    };
                    cancel.ThrowIfCancellationRequested();
                    p.Start();
                    group?.Add(p);
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (input != null)
                    {
                        p.StandardInput.Write(input);
                        p.StandardInput.Close();
                    }
                    bool ended;
                    using (cancel.Register(() => group?.Kill()))
                        ended = p.WaitForExit(timeout.HasValue ? (int)Math.Min(int.MaxValue, timeout.Value.TotalMilliseconds) : -1);
                    if (cancel.IsCancellationRequested)
                    {
                        group?.Kill();
                        throw new OperationCanceledException(cancel);
                    }
                    if (!ended)
                    {
                        group?.Kill();
                        try
                        {
                            p.Kill();
                        }
                        catch (InvalidOperationException)
                        {
                        }
                        throw new VMacException($"{Path.GetFileName(exe)} took longer than {timeout.Value.TotalMinutes:0} minutes.");
                    }
                    p.WaitForExit();
                    outDone.WaitOne(5000);
                    errDone.WaitOne(5000);
                    result.ExitCode = p.ExitCode;
                }
            }
            result.Output = output.ToString();
            result.Errors = errors.ToString();
            return result;
        }
    }

    /// <summary>reims-ctl, which makes, starts and stops the VMs, with vMac-M's data folder.</summary>
    public static class Reims
    {
        /// <summary>The environment reims-ctl and QEMU run in, as scripts\common.ps1 sets it.</summary>
        public static Dictionary<string, string> Environment() => new Dictionary<string, string>
        {
            ["REIMS_CTL_DATA_DIR"] = Paths.Data,
            ["REIMS_CTL_CONFIG_DIR"] = Paths.Config,
            ["XDG_CACHE_HOME"] = Paths.Cache,
            ["REIMS_CTL_QEMU"] = Paths.Qemu,
        };

        public static RunResult Run(params string[] args) => Run((IEnumerable<string>)args);

        public static RunResult Run(IEnumerable<string> args, Action<string> line = null, IDictionary<string, string> extraEnv = null,
            TimeSpan? timeout = null, CancellationToken cancel = default)
        {
            if (!File.Exists(Paths.ReimsCtl))
                throw new VMacException("vMac-M's programs are not installed. Run Install.cmd first.");
            var env = Environment();
            if (extraEnv != null)
                foreach (var kv in extraEnv)
                    env[kv.Key] = kv.Value;
            return VMacM.Run.Program(Paths.ReimsCtl, args, env, line, timeout, cancel: cancel);
        }

        /// <summary>Runs reims-ctl and stops with what it said where it failed.</summary>
        public static RunResult Must(params string[] args)
        {
            RunResult r = Run(args);
            if (r.ExitCode != 0)
                throw new VMacException($"reims-ctl {args.FirstOrDefault()} did not work: {Clean(r.All)}");
            return r;
        }

        /// <summary>reims-ctl's words without the note it adds after an update of its own.</summary>
        public static string Clean(string text)
        {
            var lines = text.Replace("\r", "").Split('\n')
                .Where(l => !l.StartsWith("reims-ctl is updated", StringComparison.Ordinal) && !l.StartsWith("nothing: each VM", StringComparison.Ordinal))
                .Select(l => l.TrimEnd()).Where(l => l.Length > 0);
            return string.Join(System.Environment.NewLine, lines);
        }

        /// <summary>
        /// reims-ctl's list of where the VMs are, written anew: the data folder may have moved, and
        /// vMac-M adds and removes VMs itself.
        /// </summary>
        public static void UpdateVmList()
        {
            Directory.CreateDirectory(Paths.Config);
            Directory.CreateDirectory(Paths.Vms);
            var sb = new StringBuilder();
            foreach (string dir in Directory.GetDirectories(Paths.Vms).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                if (!File.Exists(Path.Combine(dir, "vm.toml")))
                    continue;
                sb.Append("[[vm]]\nname = ").Append(TomlDocument.Quote(Path.GetFileName(dir)))
                  .Append("\ndir = ").Append(TomlDocument.Quote(dir)).Append("\n\n");
            }
            // Several programs write it at once where jobs start side by side: one at a time, and
            // whole, so that a reims-ctl that starts a VM meanwhile never reads half a list.
            string file = Path.Combine(Paths.Config, "vms.toml");
            using (System.Threading.Mutex one = QgaClient.Turn("vMac-M.vmlist"))
            {
                bool owned;
                try
                {
                    owned = one.WaitOne(TimeSpan.FromSeconds(20));
                }
                catch (System.Threading.AbandonedMutexException)
                {
                    owned = true;
                }
                try
                {
                    string text = sb.ToString();
                    if (File.Exists(file) && File.ReadAllText(file) == text)
                        return;
                    string temp = file + "." + System.Diagnostics.Process.GetCurrentProcess().Id.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".tmp";
                    File.WriteAllText(temp, text, new UTF8Encoding(false));
                    for (int attempt = 0; ; attempt++)
                    {
                        try
                        {
                            if (File.Exists(file))
                                File.Replace(temp, file, null);
                            else
                                File.Move(temp, file);
                            break;
                        }
                        catch (IOException) when (attempt < 20)
                        {
                            System.Threading.Thread.Sleep(50); // a reims-ctl reads it just now
                        }
                    }
                }
                finally
                {
                    if (owned)
                        one.ReleaseMutex();
                }
            }
        }

        /// <summary>
        /// Arguments as one shell-quoted string, which reims-ctl's --extra-args reads: in single
        /// quotes, so that Windows' backslashes stay.
        /// </summary>
        public static string ShellQuote(IEnumerable<string> args) =>
            string.Join(" ", args.Select(a => "'" + a.Replace("'", "'\\''") + "'"));
    }
}
