// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace VMacM
{
    /// <summary>What vMac-M asks of Windows directly.</summary>
    public static class Native
    {
        // ---------------------------------------------------------------- files

        public const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, FILE_SHARE_DELETE = 4;
        public const uint OPEN_EXISTING = 3, CREATE_ALWAYS = 2, CREATE_NEW = 1;
        public const uint FILE_ATTRIBUTE_NORMAL = 0x80, FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        public const uint FILE_FLAG_SEQUENTIAL_SCAN = 0x08000000;
        public const uint FSCTL_SET_SPARSE = 0x000900C4;
        public const uint FSCTL_SET_ZERO_DATA = 0x000980C8;
        public const uint FSCTL_QUERY_ALLOCATED_RANGES = 0x000940CF;
        public const uint FSCTL_DUPLICATE_EXTENTS_TO_FILE = 0x00098344;
        public const int ERROR_MORE_DATA = 234;

        [StructLayout(LayoutKind.Sequential)]
        public struct AllocatedRange
        {
            public long Offset;
            public long Length;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ZeroData
        {
            public long Offset;
            public long BeyondFinalZero;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref AllocatedRange input, int inputSize,
            [Out] AllocatedRange[] output, int outputSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr input, int inputSize,
            IntPtr output, int outputSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle device, uint code, ref ZeroData input, int inputSize,
            IntPtr output, int outputSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern uint GetCompressedFileSize(string name, out uint high);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool GetDiskFreeSpaceEx(string folder, out ulong available, out ulong total, out ulong free);

        /// <summary>The bytes a file takes on its drive: less than its length where it is sparse.</summary>
        public static long AllocatedSize(string path)
        {
            uint low = GetCompressedFileSize(Paths.Long(path), out uint high);
            if (low == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0)
                return -1;
            return ((long)high << 32) | low;
        }

        public static long FreeSpace(string folder)
        {
            return GetDiskFreeSpaceEx(folder, out ulong available, out _, out _) ? (long)available : -1;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool CreateHardLink(string link, string existing, IntPtr security);

        public const uint MOVEFILE_REPLACE_EXISTING = 1, MOVEFILE_WRITE_THROUGH = 8;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool MoveFileEx(string from, string to, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        struct FileStandardInfo
        {
            public long AllocationSize;
            public long EndOfFile;
            public uint NumberOfLinks;
            public byte DeletePending;
            public byte Directory;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FileIdInfo
        {
            public ulong VolumeSerialNumber;
            public ulong IdLow;
            public ulong IdHigh;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out FileStandardInfo info, int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out FileIdInfo info, int size);

        const int FileStandardInfoClass = 1, FileIdInfoClass = 18;

        /// <summary>A handle that only asks about a file, whoever has it open.</summary>
        static SafeFileHandle OpenToAsk(string path) =>
            CreateFile(Paths.Long(path), 0, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING,
                FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);

        /// <summary>How many names a file has: more than one where hard links share it, 1 where Windows does not tell.</summary>
        public static int LinkCount(string path)
        {
            using (SafeFileHandle h = OpenToAsk(path))
            {
                if (h.IsInvalid || !GetFileInformationByHandleEx(h, FileStandardInfoClass, out FileStandardInfo info, Marshal.SizeOf(typeof(FileStandardInfo))))
                    return 1;
                return (int)Math.Max(1, info.NumberOfLinks);
            }
        }

        /// <summary>Whether two paths name one file, as hard links do; false where either is missing.</summary>
        public static bool SameFile(string a, string b)
        {
            FileIdInfo? x = FileId(a), y = FileId(b);
            return x.HasValue && y.HasValue && x.Value.VolumeSerialNumber == y.Value.VolumeSerialNumber &&
                   x.Value.IdLow == y.Value.IdLow && x.Value.IdHigh == y.Value.IdHigh;
        }

        static FileIdInfo? FileId(string path)
        {
            using (SafeFileHandle h = OpenToAsk(path))
            {
                if (h.IsInvalid || !GetFileInformationByHandleEx(h, FileIdInfoClass, out FileIdInfo info, Marshal.SizeOf(typeof(FileIdInfo))))
                    return null;
                return info;
            }
        }

        public static void Check(bool ok, string what)
        {
            if (!ok)
                throw new VMacException($"{what}: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
        }

        // ------------------------------------------------------------- network

        const int AF_INET = 2;
        const int TCP_TABLE_OWNER_PID_ALL = 5;

        [DllImport("iphlpapi.dll", SetLastError = true)]
        static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

        /// <summary>
        /// The process whose socket is at local port @localPort, connected to @remotePort, both on
        /// 127.0.0.1: the program at the other end of a connection this host accepted.
        /// </summary>
        public static int OwnerOfConnection(int localPort, int remotePort)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
            for (int attempt = 0; attempt < 4; attempt++)
            {
                IntPtr buf = Marshal.AllocHGlobal(size + 4096);
                try
                {
                    int len = size + 4096;
                    if (GetExtendedTcpTable(buf, ref len, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0) != 0)
                    {
                        size = len;
                        continue;
                    }
                    int count = Marshal.ReadInt32(buf);
                    for (int i = 0; i < count; i++)
                    {
                        // MIB_TCPROW_OWNER_PID: state, local address, local port, remote address, remote port, pid
                        IntPtr row = buf + 4 + i * 24;
                        int lport = Port(Marshal.ReadInt32(row, 8));
                        int rport = Port(Marshal.ReadInt32(row, 16));
                        if (lport == localPort && rport == remotePort)
                            return Marshal.ReadInt32(row, 20);
                    }
                    return -1;
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            return -1;
        }

        static int Port(int raw) => ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);

        // -------------------------------------------------------------- memory

        [StructLayout(LayoutKind.Sequential)]
        public struct MemoryStatus
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhys;
            public ulong AvailPhys;
            public ulong TotalPageFile;
            public ulong AvailPageFile;
            public ulong TotalVirtual;
            public ulong AvailVirtual;
            public ulong AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

        public static MemoryStatus Memory()
        {
            var m = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
            GlobalMemoryStatusEx(ref m);
            return m;
        }

        public const uint PROCESS_QUERY_INFORMATION = 0x0400, PROCESS_SET_QUOTA = 0x0100;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetExitCodeProcess(IntPtr process, out uint code);

        /// <summary>
        /// Whether process @pid runs. Unlike Process.HasExited, this needs no more than the right to ask
        /// about a process, which a user has for one of SYSTEM's too, such as a VM that vMac-M's service
        /// started; where Windows refuses even that, the process is there all the same.
        /// </summary>
        public static bool ProcessRunning(int pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero)
                return Marshal.GetLastWin32Error() == 5; // ERROR_ACCESS_DENIED: it exists
            try
            {
                return GetExitCodeProcess(h, out uint code) && code == 259; // STILL_ACTIVE
            }
            finally
            {
                CloseHandle(h);
            }
        }

        [DllImport("psapi.dll", SetLastError = true)]
        public static extern bool EmptyWorkingSet(IntPtr process);

        [DllImport("ntdll.dll")]
        public static extern int NtSetSystemInformation(int infoClass, ref int info, int length);

        /// <summary>SYSTEM_INFORMATION_CLASS's SystemMemoryListInformation</summary>
        public const int SystemMemoryListInformation = 80;
        /// <summary>SYSTEM_MEMORY_LIST_COMMAND's MemoryPurgeStandbyList</summary>
        public const int MemoryPurgeStandbyList = 4;

        // ------------------------------------------------------- privileges

        // TOKEN_PRIVILEGES with one privilege: its LUID follows the count at once (Windows packs it to 4 bytes).
        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct TokenPrivileges
        {
            public int Count;
            public long Luid;
            public int Attributes;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool LookupPrivilegeValue(string system, string name, out long luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges state, int length,
            IntPtr previous, IntPtr returnLength);

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();

        /// <summary>Turns on a privilege this process holds; false where it holds none.</summary>
        public static bool EnablePrivilege(string name)
        {
            if (!OpenProcessToken(GetCurrentProcess(), 0x0020 | 0x0008, out IntPtr token))
                return false;
            try
            {
                if (!LookupPrivilegeValue(null, name, out long luid))
                    return false;
                var p = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 2 };
                return AdjustTokenPrivileges(token, false, ref p, 0, IntPtr.Zero, IntPtr.Zero) && Marshal.GetLastWin32Error() == 0;
            }
            finally
            {
                CloseHandle(token);
            }
        }

        public static bool IsElevated()
        {
            using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }

        // ---------------------------------------------------------- smart cards

        [DllImport("winscard.dll")]
        public static extern int SCardEstablishContext(int scope, IntPtr reserved1, IntPtr reserved2, out IntPtr context);

        [DllImport("winscard.dll")]
        public static extern int SCardReleaseContext(IntPtr context);

        [DllImport("winscard.dll", CharSet = CharSet.Unicode)]
        public static extern int SCardListReaders(IntPtr context, string groups, char[] readers, ref int length);

        public const int SCARD_SCOPE_USER = 0;
        public const int SCARD_E_NO_READERS_AVAILABLE = unchecked((int)0x8010002E);
        public const int SCARD_E_NO_SERVICE = unchecked((int)0x8010001D);

        // ------------------------------------------------------------ the PC

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetSystemCpuSetInformation(byte[] information, int length, out int returned, IntPtr process, int flags);

        [StructLayout(LayoutKind.Sequential)]
        public struct Rect
        {
            public int Left, Top, Right, Bottom;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SystemParametersInfo(int action, int param, ref Rect value, int winIni);

        public const int SPI_GETWORKAREA = 0x0030;

        [DllImport("user32.dll")]
        public static extern IntPtr GetDC(IntPtr window);

        [DllImport("user32.dll")]
        public static extern int ReleaseDC(IntPtr window, IntPtr dc);

        [DllImport("gdi32.dll")]
        public static extern int GetDeviceCaps(IntPtr dc, int index);

        public const int LOGPIXELSX = 88;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHGetKnownFolderPath(ref Guid id, int flags, IntPtr token, out IntPtr path);

        /// <summary>The Downloads folder, wherever the person moved it.</summary>
        public static string DownloadsFolder()
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr p) == 0)
            {
                try
                {
                    return Marshal.PtrToStringUni(p);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(p);
                }
            }
            return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);

        // ---------------------------------------------------------- job objects

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CreateJobObject(IntPtr security, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, int length);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool TerminateJobObject(IntPtr job, uint exitCode);

        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        /// <summary>
        /// A group of processes that ends together: on Kill, and when this program ends. A
        /// process's children join the group of their parent.
        /// </summary>
        public sealed class ProcessGroup : IDisposable
        {
            IntPtr job;

            public ProcessGroup()
            {
                job = CreateJobObject(IntPtr.Zero, null);
                if (job == IntPtr.Zero)
                    throw new System.ComponentModel.Win32Exception();
                var limits = new ExtendedLimits { LimitFlags = 0x2000 /* JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE */ };
                if (!SetInformationJobObject(job, 9 /* JobObjectExtendedLimitInformation */, ref limits, Marshal.SizeOf(typeof(ExtendedLimits))))
                {
                    CloseHandle(job);
                    throw new System.ComponentModel.Win32Exception();
                }
            }

            public bool Add(System.Diagnostics.Process p) => AssignProcessToJobObject(job, p.Handle);

            public void Kill()
            {
                if (job != IntPtr.Zero)
                    TerminateJobObject(job, 1);
            }

            public void Dispose()
            {
                if (job != IntPtr.Zero)
                    CloseHandle(job);
                job = IntPtr.Zero;
            }
        }

        /// <summary>Tells running programs, Explorer first, that the environment variables changed.</summary>
        public static void BroadcastEnvironmentChange() =>
            SendMessageTimeout((IntPtr)0xffff, 0x001A /* WM_SETTINGCHANGE */, IntPtr.Zero, "Environment", 0x0002 /* SMTO_ABORTIFHUNG */, 5000, out _);
    }
}
