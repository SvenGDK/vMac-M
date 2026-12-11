// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace VMacMSetup
{
    /// <summary>A program that runs on this PC.</summary>
    sealed class RunningProgram
    {
        /// <summary>Its name without .exe.</summary>
        public string Name;
        public int Id;
        public string File;
        /// <summary>Null where Setup did not ask for it, or Windows does not tell.</summary>
        public string CommandLine;
    }

    /// <summary>
    /// The programs of vMac-M that run while Setup works, and the ones Setup starts: what install.ps1 asks
    /// Get-Process, Get-Service and the app's pipe. Tests put a made-up PC in its place.
    /// </summary>
    class Machine
    {
        public const string ServiceName = "vMacM";

        /// <summary>
        /// The running programs with one of @names (without .exe) whose file lies in @folder. With
        /// @commandLines, each one's command line comes too, which takes Windows a moment longer.
        /// </summary>
        public virtual List<RunningProgram> Running(string folder, bool commandLines, params string[] names)
        {
            var found = new List<RunningProgram>();
            foreach (string name in names)
                foreach (Process p in Process.GetProcessesByName(name))
                    using (p)
                    {
                        string file = FileOf(p.Id);
                        if (file != null && Words.Inside(file, folder) && !Words.SamePath(file, folder))
                            found.Add(new RunningProgram { Name = name, Id = p.Id, File = file });
                    }
            if (commandLines && found.Count > 0)
            {
                try
                {
                    using (var search = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE " +
                               string.Join(" OR ", found.Select(f => "ProcessId=" + f.Id))))
                        foreach (ManagementBaseObject o in search.Get())
                        {
                            int id = Convert.ToInt32(o["ProcessId"]);
                            foreach (RunningProgram f in found.Where(f => f.Id == id))
                                f.CommandLine = o["CommandLine"] as string;
                        }
                }
                catch (Exception e) when (e is ManagementException || e is COMException || e is UnauthorizedAccessException)
                {
                    // Windows does not tell: each program counts as one that an update would stop.
                }
            }
            return found;
        }

        /// <summary>The state of vMac-M's Windows service, as Running or Stopped; null where it is not installed.</summary>
        public virtual string ServiceState()
        {
            try
            {
                using (var service = new ServiceController(ServiceName))
                    return service.Status.ToString();
            }
            catch (InvalidOperationException)
            {
                return null; // no such service
            }
        }

        /// <summary>The program file of vMac-M's Windows service; null where it is not installed.</summary>
        public virtual string ServiceFile()
        {
            string command = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + ServiceName, "ImagePath", null) as string;
            if (string.IsNullOrWhiteSpace(command))
                return null;
            command = command.Trim();
            if (command.StartsWith("\"", StringComparison.Ordinal))
            {
                int end = command.IndexOf('"', 1);
                return end > 0 ? command.Substring(1, end - 1) : command.Trim('"');
            }
            int exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exe > 0 ? command.Substring(0, exe + 4) : command;
        }

        /// <summary>
        /// Asks the running vMac-M app to quit, through its pipe, as install.ps1's Send-App does: Setup replaces
        /// the app, and the VMs run on. Where no app runs, nothing happens.
        /// </summary>
        public virtual void QuitApp()
        {
            string name;
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                name = "vMac-M.app." + id.User.Value;
            try
            {
                using (var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut))
                {
                    pipe.Connect(2000);
                    byte[] request = Encoding.UTF8.GetBytes("{\"command\":\"quit\",\"force\":true}\n");
                    pipe.Write(request, 0, request.Length);
                    pipe.Flush();
                    new StreamReader(pipe).ReadLine();
                }
            }
            catch (Exception e) when (e is System.TimeoutException || e is IOException || e is UnauthorizedAccessException)
            {
                // no app runs
            }
        }

        /// <summary>Waits until a program has ended; false where it still runs after @milliseconds.</summary>
        public virtual bool WaitForExit(int id, int milliseconds)
        {
            try
            {
                using (Process p = Process.GetProcessById(id))
                    return p.WaitForExit(milliseconds);
            }
            catch (ArgumentException)
            {
                return true; // it ended already
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }

        public virtual void Kill(int id)
        {
            try
            {
                using (Process p = Process.GetProcessById(id))
                {
                    p.Kill();
                    p.WaitForExit(5000);
                }
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is Win32Exception)
            {
                // It ended meanwhile, or Windows does not let Setup end it: the check after it says so.
            }
        }

        /// <summary>
        /// Runs one of vMac-M's tools to its end, with no console window, and hands on each line it prints.
        /// The tools print UTF-8 where their output goes to a pipe. Returns the exit code.
        /// </summary>
        public virtual int Run(string exe, IList<string> args, Action<string> line)
        {
            if (!File.Exists(exe))
                throw new SetupException($"There is no {exe}. Run Setup again.");
            var start = new ProcessStartInfo(exe, Join(args))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(exe),
            };
            using (var p = new Process { StartInfo = start })
            using (var outDone = new ManualResetEvent(false))
            using (var errDone = new ManualResetEvent(false))
            {
                p.OutputDataReceived += (s, e) =>
                {
                    if (e.Data == null)
                        outDone.Set();
                    else
                        line?.Invoke(e.Data);
                };
                p.ErrorDataReceived += (s, e) =>
                {
                    if (e.Data == null)
                        errDone.Set();
                    else
                        line?.Invoke(e.Data);
                };
                try
                {
                    p.Start();
                }
                catch (Win32Exception e)
                {
                    throw new SetupException($"{Path.GetFileName(exe)} does not start: {e.Message}", e);
                }
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
                outDone.WaitOne(5000);
                errDone.WaitOne(5000);
                return p.ExitCode;
            }
        }

        /// <summary>Starts a program that runs on after Setup, as Explorer would start it: the app, or the app with a VM to start.</summary>
        public virtual void Start(string exe, params string[] args)
        {
            try
            {
                Process.Start(new ProcessStartInfo(exe, Join(args)) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) })?.Dispose();
            }
            catch (Win32Exception e)
            {
                throw new SetupException($"{Path.GetFileName(exe)} does not start: {e.Message}", e);
            }
        }

        public virtual void Pause(int milliseconds) => Thread.Sleep(milliseconds);

        /// <summary>Arguments as one command line, quoted as Windows' programs read it.</summary>
        public static string Join(IEnumerable<string> args) => string.Join(" ", args.Select(Quote));

        static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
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

        /// <summary>
        /// The file a process runs. This asks no more of Windows than a user may ask of any process, one of
        /// the service among them; null where Windows does not tell.
        /// </summary>
        static string FileOf(int id)
        {
            IntPtr handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, id);
            if (handle == IntPtr.Zero)
                return null;
            try
            {
                var name = new StringBuilder(1024);
                int size = name.Capacity;
                return QueryFullProcessImageName(handle, 0, name, ref size) ? name.ToString(0, size) : null;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int id);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr handle);
    }
}
