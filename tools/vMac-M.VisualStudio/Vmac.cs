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
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace VMacM.VisualStudio
{
    /// <summary>What a run of vmacmctl printed, and how it ended.</summary>
    public sealed class VmacmctlResult
    {
        public int ExitCode;
        public string Output = "";
        public string Errors = "";
        public bool Ok => ExitCode == 0;
        /// <summary>What went wrong, as vmacmctl said it.</summary>
        public string Message => (Errors.Trim().Length > 0 ? Errors : Output).Trim();
    }

    /// <summary>
    /// vMac-M's command line, vmacmctl.exe of the vMac-M installed for this Windows user: the extension
    /// does all its work in macOS through it, so it works with whatever vMac-M is installed.
    /// </summary>
    public static class Vmac
    {
        static string found;

        /// <summary>Tools > Options > vMac-M can name vmacmctl.exe; else vMac-M's registration, else the PATH.</summary>
        public static string OverridePath;

        /// <summary>vmacmctl.exe, or null where vMac-M is not installed.</summary>
        public static string Vmacmctl
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(OverridePath) && File.Exists(OverridePath))
                    return OverridePath;
                if (found != null && File.Exists(found))
                    return found;
                string bin = Registry.GetValue(@"HKEY_CURRENT_USER\Software\vMac-M", "Bin", null) as string;
                if (!string.IsNullOrEmpty(bin) && File.Exists(Path.Combine(bin, "vmacmctl.exe")))
                    return found = Path.Combine(bin, "vmacmctl.exe");
                foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                {
                    try
                    {
                        string p = Path.Combine(dir.Trim().Trim('"'), "vmacmctl.exe");
                        if (dir.Trim().Length > 0 && File.Exists(p))
                            return found = p;
                    }
                    catch (ArgumentException)
                    {
                    }
                }
                return null;
            }
        }

        /// <summary>vMac-M's app (the Control Center), beside vmacmctl.exe.</summary>
        public static string App => Vmacmctl == null ? null : Path.Combine(Path.GetDirectoryName(Vmacmctl), "vMac-M.exe");

        public const string NotInstalled = "vMac-M's developer tools are not set up for this Windows user: run Install.cmd -DeveloperTools of vMac-M, or turn them on in vMac-M's Control Center, Settings > Developer tools. Then restart Visual Studio.";

        /// <summary>A command line of Windows for these arguments, as CommandLineToArgvW reads it back.</summary>
        public static string Quote(IEnumerable<string> args) => string.Join(" ", args.Select(QuoteOne));

        static string QuoteOne(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"', '\n' }) < 0)
                return a;
            var sb = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in a)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }
                if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1).Append('"');
                    backslashes = 0;
                    continue;
                }
                sb.Append('\\', backslashes).Append(c);
                backslashes = 0;
            }
            return sb.Append('\\', backslashes * 2).Append('"').ToString();
        }

        static ProcessStartInfo StartInfo(IEnumerable<string> args)
        {
            string vmacmctl = Vmacmctl ?? throw new InvalidOperationException(NotInstalled);
            return new ProcessStartInfo(vmacmctl, Quote(args))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
                WorkingDirectory = Path.GetDirectoryName(vmacmctl),
            };
        }

        /// <summary>Runs vmacmctl to its end, with each line of its output to @onLine as it comes.</summary>
        public static Task<VmacmctlResult> RunAsync(IEnumerable<string> args, CancellationToken cancel = default, Action<string> onLine = null)
        {
            var list = args.ToList();
            return Task.Run(() =>
            {
                using (var p = new Process { StartInfo = StartInfo(list) })
                {
                    var output = new StringBuilder();
                    var errors = new StringBuilder();
                    p.OutputDataReceived += (s, e) =>
                    {
                        if (e.Data == null)
                            return;
                        lock (output)
                            output.AppendLine(e.Data);
                        onLine?.Invoke(e.Data);
                    };
                    p.ErrorDataReceived += (s, e) =>
                    {
                        if (e.Data == null)
                            return;
                        lock (errors)
                            errors.AppendLine(e.Data);
                        onLine?.Invoke(e.Data);
                    };
                    p.Start();
                    p.StandardInput.Close();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    using (cancel.Register(() =>
                    {
                        try
                        {
                            if (!p.HasExited)
                                p.Kill();
                        }
                        catch (InvalidOperationException)
                        {
                        }
                    }))
                    {
                        p.WaitForExit();
                    }
                    cancel.ThrowIfCancellationRequested();
                    lock (output)
                        lock (errors)
                            return new VmacmctlResult { ExitCode = p.ExitCode, Output = output.ToString(), Errors = errors.ToString() };
                }
            }, cancel);
        }

        /// <summary>Runs vmacmctl with -j and reads its JSON; fails with vmacmctl's message.</summary>
        public static async Task<object> JsonAsync(IEnumerable<string> args, CancellationToken cancel = default)
        {
            VmacmctlResult r = await RunAsync(args, cancel).ConfigureAwait(false);
            if (!r.Ok)
                throw new InvalidOperationException(r.Message);
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(r.Output);
        }

        /// <summary>Starts vmacmctl with its input and output for a protocol (the language server, the debugger).</summary>
        public static Process StartStdio(IEnumerable<string> args, Action<string> onError)
        {
            ProcessStartInfo info = StartInfo(args);
            info.StandardOutputEncoding = null;
            var p = new Process { StartInfo = info, EnableRaisingEvents = true };
            p.ErrorDataReceived += (s, e) =>
            {
                if (e.Data != null)
                    onError?.Invoke(e.Data);
            };
            p.Start();
            p.BeginErrorReadLine();
            return p;
        }

        /// <summary>Starts vMac-M's app with a request, such as show, settings VM or new.</summary>
        public static void StartApp(params string[] args)
        {
            string app = App;
            if (app == null || !File.Exists(app))
                throw new InvalidOperationException(NotInstalled);
            // Started as Explorer starts a program: the app inherits none of Visual Studio's handles.
            Process.Start(new ProcessStartInfo(app, Quote(args)) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(app) })?.Dispose();
        }

        public static Dictionary<string, object> Obj(object o) => o as Dictionary<string, object> ?? new Dictionary<string, object>();

        public static IEnumerable<object> List(object o) => (o as System.Collections.IEnumerable)?.Cast<object>() ?? Enumerable.Empty<object>();

        public static string Str(this Dictionary<string, object> d, string key) =>
            d != null && d.TryGetValue(key, out object v) && v != null ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : null;
    }
}
