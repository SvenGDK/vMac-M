// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace VMacM
{
    /// <summary>
    /// Large pages: pages of 2 MB that QEMU takes for a VM's memory, for the code it translated and for its jump
    /// tables. The PC's processor then finds the place of an address in memory without looking it up in Windows'
    /// page tables, which it does at nearly every access to a VM's memory in pages of 4 KB. Windows gives large pages
    /// to accounts with the right "Lock pages in memory", from the sign-in after the right was given, and keeps
    /// them in memory for as long as the VM runs.
    /// </summary>
    public static class LargePages
    {
        public const string Right = "SeLockMemoryPrivilege";

        /// <summary>Whether this session may use large pages: its programs hold the right.</summary>
        public static bool Allowed => Native.EnablePrivilege(Right);

        /// <summary>
        /// Whether the account has the right and this session does not hold it yet: Windows' policy says so, or vMac-M
        /// gave it the right itself (GlobalSettings.LargePagesGivenTo).
        /// </summary>
        public static bool AtNextSignIn
        {
            get
            {
                if (Allowed)
                    return false;
                if (Granted() == true)
                    return true;
                var g = Json.Load<GlobalSettings>(Paths.Settings);
                return string.Equals(g.LargePagesGivenTo, CurrentAccount(), StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>The account that runs this program, as Windows numbers it.</summary>
        public static string CurrentAccount()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                return id.User.Value;
        }

        /// <summary>
        /// Whether Windows' policy gives the right to an account itself, whatever its sessions hold by now: null
        /// where Windows does not say.
        /// </summary>
        public static bool? Granted(string account = null)
        {
            byte[] sid = Sid(string.IsNullOrEmpty(account) ? CurrentAccount() : account);
            if (!Open(PolicyLookupNames | PolicyViewLocalInformation, out IntPtr policy) && !Open(PolicyLookupNames, out policy))
                return null;
            try
            {
                uint status = LsaEnumerateAccountRights(policy, sid, out IntPtr rights, out int count);
                if (status == StatusObjectNameNotFound)
                    return false; // an account with no right of its own
                if (status != 0)
                    return null;
                try
                {
                    int size = Marshal.SizeOf(typeof(LsaString));
                    for (int i = 0; i < count; i++)
                    {
                        var s = (LsaString)Marshal.PtrToStructure(IntPtr.Add(rights, i * size), typeof(LsaString));
                        if (string.Equals(Marshal.PtrToStringUni(s.Buffer, s.Length / 2), Right, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    return false;
                }
                finally
                {
                    LsaFreeMemory(rights);
                }
            }
            finally
            {
                LsaClose(policy);
            }
        }

        /// <summary>
        /// Gives the account the right, or takes it away: with administrator rights, which Windows asks for where
        /// this program has none. The account's next sign-in has it.
        /// </summary>
        public static void Set(bool on, string account = null)
        {
            if (string.IsNullOrEmpty(account))
                account = CurrentAccount();
            if (!Native.IsElevated())
            {
                Elevation.Srvctl("large-pages-helper", on ? "grant" : "revoke", account);
                return;
            }
            byte[] sid = Sid(account);
            if (!Open(PolicyLookupNames | PolicyCreateAccount, out IntPtr policy))
                throw new VMacException("Windows does not open its policy of rights: " + LastError());
            IntPtr name = Marshal.StringToHGlobalUni(Right);
            try
            {
                var rights = new[] { new LsaString { Buffer = name, Length = (ushort)(Right.Length * 2), MaximumLength = (ushort)(Right.Length * 2 + 2) } };
                uint status = on ? LsaAddAccountRights(policy, sid, rights, 1) : LsaRemoveAccountRights(policy, sid, false, rights, 1);
                // An account that never had the right has nothing to take away.
                if (status != 0 && !(!on && status == StatusObjectNameNotFound))
                {
                    lastStatus = status;
                    throw new VMacException($"Windows did not {(on ? "give" : "take away")} the right \"Lock pages in memory\": " + LastError());
                }
            }
            finally
            {
                Marshal.FreeHGlobal(name);
                LsaClose(policy);
            }
            Log.Info($"The right to lock pages in memory was {(on ? "given to" : "taken from")} {account}.");
        }

        /// <summary>
        /// How much of a running program's memory lies in large pages, in bytes, of its blocks of 16 MB and more:
        /// -1 where Windows does not let this account look at the program, as at a VM of vMac-M's service.
        /// </summary>
        public static long InUse(int pid)
        {
            IntPtr process = Native.OpenProcess(ProcessQueryInformation, false, pid);
            if (process == IntPtr.Zero)
                return -1;
            try
            {
                long large = 0;
                ulong at = 0;
                bool looked = false;
                int infoSize = Marshal.SizeOf(typeof(MemoryBasicInformation));
                var probes = new WorkingSetExInformation[4];
                while (VirtualQueryEx(process, (IntPtr)(long)at, out MemoryBasicInformation m, (IntPtr)infoSize) == (IntPtr)infoSize)
                {
                    ulong size = (ulong)m.RegionSize.ToInt64();
                    looked = true;
                    if (m.State == MemCommit && size >= 16UL << 20)
                    {
                        // Windows makes a block of one kind of page: a few of its pages tell.
                        for (int i = 0; i < probes.Length; i++)
                        {
                            probes[i].VirtualAddress = (IntPtr)(long)((ulong)m.BaseAddress.ToInt64() + size / (ulong)probes.Length * (ulong)i);
                            probes[i].VirtualAttributes = UIntPtr.Zero;
                        }
                        if (QueryWorkingSetEx(process, probes, probes.Length * Marshal.SizeOf(typeof(WorkingSetExInformation))))
                        {
                            int hits = 0;
                            foreach (WorkingSetExInformation p in probes)
                            {
                                ulong bits = p.VirtualAttributes.ToUInt64();
                                if ((bits & 1) != 0 && (bits & LargePageBit) != 0)
                                    hits++;
                            }
                            if (hits > 0)
                                large += (long)size;
                        }
                    }
                    ulong next = (ulong)m.BaseAddress.ToInt64() + size;
                    if (size == 0 || next <= at)
                        break;
                    at = next;
                }
                // A program that has ended shows no memory at all.
                return looked ? large : -1;
            }
            finally
            {
                Native.CloseHandle(process);
            }
        }

        // ------------------------------------------------------------ Windows

        const uint PolicyViewLocalInformation = 0x0001;
        const uint PolicyCreateAccount = 0x0010;
        const uint PolicyLookupNames = 0x0800;
        const uint StatusObjectNameNotFound = 0xC0000034;
        const uint ProcessQueryInformation = 0x0400;
        const uint MemCommit = 0x1000;
        /// <summary>PSAPI_WORKING_SET_EX_BLOCK: Valid is bit 0, LargePage bit 23.</summary>
        const ulong LargePageBit = 1UL << 23;

        static uint lastStatus;

        [StructLayout(LayoutKind.Sequential)]
        struct LsaString
        {
            public ushort Length;
            public ushort MaximumLength;
            public IntPtr Buffer;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct LsaObjectAttributes
        {
            public int Length;
            public IntPtr RootDirectory;
            public IntPtr ObjectName;
            public int Attributes;
            public IntPtr SecurityDescriptor;
            public IntPtr SecurityQualityOfService;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MemoryBasicInformation
        {
            public IntPtr BaseAddress;
            public IntPtr AllocationBase;
            public uint AllocationProtect;
            public uint Partition;
            public IntPtr RegionSize;
            public uint State;
            public uint Protect;
            public uint Type;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct WorkingSetExInformation
        {
            public IntPtr VirtualAddress;
            public UIntPtr VirtualAttributes;
        }

        [DllImport("advapi32.dll")]
        static extern uint LsaOpenPolicy(IntPtr system, ref LsaObjectAttributes attributes, uint access, out IntPtr policy);

        [DllImport("advapi32.dll")]
        static extern uint LsaAddAccountRights(IntPtr policy, byte[] sid, LsaString[] rights, int count);

        [DllImport("advapi32.dll")]
        static extern uint LsaRemoveAccountRights(IntPtr policy, byte[] sid, [MarshalAs(UnmanagedType.U1)] bool all, LsaString[] rights, int count);

        [DllImport("advapi32.dll")]
        static extern uint LsaEnumerateAccountRights(IntPtr policy, byte[] sid, out IntPtr rights, out int count);

        [DllImport("advapi32.dll")]
        static extern uint LsaFreeMemory(IntPtr buffer);

        [DllImport("advapi32.dll")]
        static extern uint LsaClose(IntPtr policy);

        [DllImport("advapi32.dll")]
        static extern int LsaNtStatusToWinError(uint status);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr VirtualQueryEx(IntPtr process, IntPtr address, out MemoryBasicInformation info, IntPtr size);

        [DllImport("psapi.dll", SetLastError = true)]
        static extern bool QueryWorkingSetEx(IntPtr process, [In, Out] WorkingSetExInformation[] info, int size);

        static bool Open(uint access, out IntPtr policy)
        {
            var attributes = new LsaObjectAttributes { Length = Marshal.SizeOf(typeof(LsaObjectAttributes)) };
            lastStatus = LsaOpenPolicy(IntPtr.Zero, ref attributes, access, out policy);
            return lastStatus == 0;
        }

        static string LastError() => new System.ComponentModel.Win32Exception(LsaNtStatusToWinError(lastStatus)).Message;

        static byte[] Sid(string account)
        {
            SecurityIdentifier sid;
            try
            {
                sid = new SecurityIdentifier(account);
            }
            catch (ArgumentException)
            {
                try
                {
                    sid = (SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier));
                }
                catch (IdentityNotMappedException)
                {
                    throw new VMacException($"Windows knows no account {account}.");
                }
            }
            var bytes = new byte[sid.BinaryLength];
            sid.GetBinaryForm(bytes, 0);
            return bytes;
        }
    }
}
