// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace VMacM
{
    /// <summary>
    /// A program that runs on after the process that starts it, such as a USB device's bridge or the
    /// app in the notification area. It inherits its own pipes, where it is given some, and no other
    /// handle of this process. Process.Start hands a child every inheritable handle, the pipes this
    /// process writes its own output to among them: a script or Visual Studio that read this
    /// process's output to its end then waited until the child ended too, with a VM's USB device
    /// that was the VM's stop.
    /// </summary>
    public sealed class LoneProcess : IDisposable
    {
        readonly SafeProcessHandle process;
        readonly ProcessWait exited;

        LoneProcess(SafeProcessHandle process, int id)
        {
            this.process = process;
            Id = id;
            exited = new ProcessWait(process);
        }

        /// <summary>The process's handle, which Windows signals as the process ends.</summary>
        sealed class ProcessWait : WaitHandle
        {
            public ProcessWait(SafeProcessHandle process) =>
                SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), false);
        }

        public int Id { get; }

        /// <summary>What the program reads; null where it was given no pipes.</summary>
        public StreamWriter StandardInput { get; private set; }

        /// <summary>What the program prints; null where it was given no pipes.</summary>
        public StreamReader StandardOutput { get; private set; }

        /// <summary>What the program prints as errors; null where it was given no pipes.</summary>
        public StreamReader StandardError { get; private set; }

        public bool HasExited => exited.WaitOne(0);

        /// <summary>The program's exit code, once it ended.</summary>
        public int ExitCode
        {
            get
            {
                if (!HasExited)
                    throw new InvalidOperationException("The program still runs.");
                if (!GetExitCodeProcess(process, out int code))
                    throw new Win32Exception();
                return code;
            }
        }

        public bool WaitForExit(int milliseconds) => exited.WaitOne(milliseconds);

        /// <summary>Ends the program, where it still runs.</summary>
        public void Kill()
        {
            if (!HasExited && !TerminateProcess(process, 1) && !HasExited)
                throw new Win32Exception();
        }

        public void Dispose()
        {
            StandardInput?.Dispose();
            StandardOutput?.Dispose();
            StandardError?.Dispose();
            exited.Dispose();
            process.Dispose();
        }

        /// <summary>
        /// Starts @exe with @args in @workingDir, its environment this process's with @env's
        /// variables set. With @pipes, it reads and prints through pipes of its own, its output read
        /// as UTF-8; without, it gets no handle of this process at all, as a program Explorer starts.
        /// The program leaves any job this process is in where the job lets it, so a caller that ends
        /// its job as its command ends does not end the program with it.
        /// </summary>
        public static LoneProcess Start(string exe, IEnumerable<string> args, string workingDir,
            IDictionary<string, string> env = null, bool pipes = false, bool window = false)
        {
            var commandLine = new StringBuilder(Run.Quote(exe));
            string joined = Run.Join(args);
            if (joined.Length > 0)
                commandLine.Append(' ').Append(joined);
            IntPtr environment = env == null ? IntPtr.Zero : Marshal.StringToHGlobalUni(EnvironmentBlock(env));
            SafeFileHandle inRead = null, inWrite = null, outRead = null, outWrite = null, errRead = null, errWrite = null;
            IntPtr attributes = IntPtr.Zero, handles = IntPtr.Zero;
            try
            {
                var info = new STARTUPINFOEX();
                info.StartupInfo.cb = Marshal.SizeOf(pipes ? typeof(STARTUPINFOEX) : typeof(STARTUPINFO));
                uint flags = CREATE_UNICODE_ENVIRONMENT | (window ? 0 : CREATE_NO_WINDOW);
                if (pipes)
                {
                    // The child's ends are inheritable, this process's are not; stderr takes 64 KB, so a
                    // long error before the program's first line does not hold it.
                    Pipe(out inRead, out inWrite, childReads: true, size: 0);
                    Pipe(out outRead, out outWrite, childReads: false, size: 0);
                    Pipe(out errRead, out errWrite, childReads: false, size: 65536);
                    info.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
                    info.StartupInfo.hStdInput = inRead.DangerousGetHandle();
                    info.StartupInfo.hStdOutput = outWrite.DangerousGetHandle();
                    info.StartupInfo.hStdError = errWrite.DangerousGetHandle();
                    // Only these three handles go to the child (PROC_THREAD_ATTRIBUTE_HANDLE_LIST).
                    IntPtr size = IntPtr.Zero;
                    InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                    attributes = Marshal.AllocHGlobal(size);
                    if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size))
                    {
                        Marshal.FreeHGlobal(attributes);
                        attributes = IntPtr.Zero;
                        throw new Win32Exception();
                    }
                    handles = Marshal.AllocHGlobal(3 * IntPtr.Size);
                    Marshal.WriteIntPtr(handles, 0, info.StartupInfo.hStdInput);
                    Marshal.WriteIntPtr(handles, IntPtr.Size, info.StartupInfo.hStdOutput);
                    Marshal.WriteIntPtr(handles, 2 * IntPtr.Size, info.StartupInfo.hStdError);
                    if (!UpdateProcThreadAttribute(attributes, 0, (IntPtr)PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles,
                            (IntPtr)(3 * IntPtr.Size), IntPtr.Zero, IntPtr.Zero))
                        throw new Win32Exception();
                    info.lpAttributeList = attributes;
                    flags |= EXTENDED_STARTUPINFO_PRESENT;
                }
                PROCESS_INFORMATION pi;
                // Out of this process's job first, where the job allows that; else in it.
                bool made = CreateProcess(null, new StringBuilder(commandLine.ToString()), IntPtr.Zero, IntPtr.Zero, pipes,
                    flags | CREATE_BREAKAWAY_FROM_JOB, environment, workingDir, ref info, out pi);
                if (!made && Marshal.GetLastWin32Error() == ERROR_ACCESS_DENIED)
                    made = CreateProcess(null, new StringBuilder(commandLine.ToString()), IntPtr.Zero, IntPtr.Zero, pipes,
                        flags, environment, workingDir, ref info, out pi);
                if (!made)
                {
                    int error = Marshal.GetLastWin32Error();
                    throw new VMacException($"{Path.GetFileName(exe)} does not start: {new Win32Exception(error).Message}");
                }
                CloseHandle(pi.hThread);
                var started = new LoneProcess(new SafeProcessHandle(pi.hProcess, true), pi.dwProcessId);
                if (pipes)
                {
                    var utf8 = new UTF8Encoding(false);
                    started.StandardInput = new StreamWriter(new FileStream(inWrite, FileAccess.Write, 4096, false), utf8) { AutoFlush = true };
                    started.StandardOutput = new StreamReader(new FileStream(outRead, FileAccess.Read, 4096, false), utf8);
                    started.StandardError = new StreamReader(new FileStream(errRead, FileAccess.Read, 4096, false), utf8);
                    inWrite = outRead = errRead = null;
                }
                return started;
            }
            finally
            {
                // The child holds its own ends now; this process lets go of its copies.
                inRead?.Dispose();
                outWrite?.Dispose();
                errWrite?.Dispose();
                inWrite?.Dispose();
                outRead?.Dispose();
                errRead?.Dispose();
                if (attributes != IntPtr.Zero)
                {
                    DeleteProcThreadAttributeList(attributes);
                    Marshal.FreeHGlobal(attributes);
                }
                if (handles != IntPtr.Zero)
                    Marshal.FreeHGlobal(handles);
                if (environment != IntPtr.Zero)
                    Marshal.FreeHGlobal(environment);
            }
        }

        /// <summary>This process's environment with @env's variables set, as CreateProcess reads it: sorted, each NAME=value ended by a null, the block by another.</summary>
        static string EnvironmentBlock(IDictionary<string, string> env)
        {
            var all = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
                all[(string)e.Key] = (string)e.Value;
            foreach (var kv in env)
                all[kv.Key] = kv.Value;
            var block = new StringBuilder();
            foreach (var kv in all.Where(kv => kv.Key.Length > 0))
                block.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
            return block.Append('\0').ToString();
        }

        static void Pipe(out SafeFileHandle read, out SafeFileHandle write, bool childReads, int size)
        {
            var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES)), bInheritHandle = 1 };
            if (!CreatePipe(out read, out write, ref sa, size))
                throw new Win32Exception();
            // This process's end is not inherited, by this child or any other.
            if (!SetHandleInformation(childReads ? write : read, HANDLE_FLAG_INHERIT, 0))
                throw new Win32Exception();
        }

        const uint CREATE_NO_WINDOW = 0x08000000, CREATE_UNICODE_ENVIRONMENT = 0x00000400;
        const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000, CREATE_BREAKAWAY_FROM_JOB = 0x01000000;
        const int STARTF_USESTDHANDLES = 0x00000100, HANDLE_FLAG_INHERIT = 1, ERROR_ACCESS_DENIED = 5;
        const int PROC_THREAD_ATTRIBUTE_HANDLE_LIST = 0x00020002;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute;
            public int dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct STARTUPINFOEX
        {
            public STARTUPINFO StartupInfo;
            public IntPtr lpAttributeList;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SECURITY_ATTRIBUTES
        {
            public int nLength;
            public IntPtr lpSecurityDescriptor;
            public int bInheritHandle;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CreateProcess(string application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
            bool inheritHandles, uint flags, IntPtr environment, string currentDirectory, ref STARTUPINFOEX startupInfo,
            out PROCESS_INFORMATION information);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref SECURITY_ATTRIBUTES attributes, int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetHandleInformation(SafeFileHandle handle, int mask, int flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr attribute, IntPtr value, IntPtr size,
            IntPtr previous, IntPtr returnSize);

        [DllImport("kernel32.dll")]
        static extern void DeleteProcThreadAttributeList(IntPtr list);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetExitCodeProcess(SafeProcessHandle process, out int code);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool TerminateProcess(SafeProcessHandle process, int code);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr handle);
    }
}
