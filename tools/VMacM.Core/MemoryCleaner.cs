// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;

namespace VMacM
{
    public sealed class MemoryResult
    {
        /// <summary>What programs on Windows gave back of the memory they held, in bytes.</summary>
        public long WorkingSetsTrimmed;
        public bool StandbyListEmptied;
        public long AvailableBefore, AvailableAfter;
        /// <summary>What macOS had free before and after, in bytes, where a VM was cleaned.</summary>
        public long GuestFreeBefore = -1, GuestFreeAfter = -1;
    }

    /// <summary>
    /// The memory cleaner. On Windows it empties the working sets of programs, which gives Windows
    /// the pages they hold but don't use, and with administrator rights it empties the standby
    /// list, Windows' cache of files. Running VMs keep their memory: macOS would wait for each page
    /// as Windows read it back. In macOS it runs purge, which empties macOS's disk cache.
    /// </summary>
    public static class MemoryCleaner
    {
        static readonly HashSet<string> Keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // VMs, sound (a trimmed audiodg stutters) and the desktop itself
            "qemu-system-aarch64", "qemu-storage-daemon", "audiodg", "dwm", "csrss", "System", "Idle", "Registry",
            "MemCompression", "Secure System", "smss", "wininit", "winlogon", "lsass", "fontdrvhost",
        };

        public static MemoryResult CleanHost(bool standbyList)
        {
            var result = new MemoryResult { AvailableBefore = (long)Native.Memory().AvailPhys };
            foreach (Process p in Process.GetProcesses())
            {
                using (p)
                {
                    if (Keep.Contains(p.ProcessName) || p.Id == 0 || p.Id == 4)
                        continue;
                    IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_INFORMATION | Native.PROCESS_SET_QUOTA, false, p.Id);
                    if (h == IntPtr.Zero)
                        continue; // another user's, or a protected process
                    try
                    {
                        long before;
                        try
                        {
                            before = p.WorkingSet64;
                        }
                        catch (InvalidOperationException)
                        {
                            continue;
                        }
                        if (!Native.EmptyWorkingSet(h))
                            continue;
                        p.Refresh();
                        try
                        {
                            result.WorkingSetsTrimmed += Math.Max(0, before - p.WorkingSet64);
                        }
                        catch (InvalidOperationException)
                        {
                        }
                    }
                    finally
                    {
                        Native.CloseHandle(h);
                    }
                }
            }
            if (standbyList)
                result.StandbyListEmptied = EmptyStandbyList();
            result.AvailableAfter = (long)Native.Memory().AvailPhys;
            Log.Info($"memory cleaner: programs gave back {result.WorkingSetsTrimmed / 1_000_000} MB" +
                     (standbyList ? $", standby list {(result.StandbyListEmptied ? "emptied" : "kept: it needs administrator rights")}" : ""));
            return result;
        }

        /// <summary>Empties Windows' standby list; it needs administrator rights.</summary>
        public static bool EmptyStandbyList()
        {
            if (!Native.IsElevated() || !Native.EnablePrivilege("SeProfileSingleProcessPrivilege"))
                return false;
            int command = Native.MemoryPurgeStandbyList;
            return Native.NtSetSystemInformation(Native.SystemMemoryListInformation, ref command, sizeof(int)) == 0;
        }

        /// <summary>Runs purge in macOS: its disk cache goes, so its apps have more free memory.</summary>
        public static void CleanGuest(Vm vm, MemoryResult result)
        {
            const string script =
                "free() { vm_stat | awk '/page size of/ {ps = $8} /^Pages free/ {gsub(/\\./, \"\", $3); f = $3} END {print f * ps}'; }\n" +
                "echo \"before $(free)\"\n" +
                "sync\n" +
                "/usr/sbin/purge\n" +
                "echo \"after $(free)\"\n";
            string output;
            using (var qga = new QgaClient(vm, 15000))
                output = qga.MustShell(script, "Emptying macOS's disk cache", 5 * 60 * 1000);
            foreach (string line in output.Split('\n'))
            {
                string[] p = line.Trim().Split(' ');
                if (p.Length == 2 && long.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long n))
                {
                    if (p[0] == "before")
                        result.GuestFreeBefore = n;
                    else if (p[0] == "after")
                        result.GuestFreeAfter = n;
                }
            }
            Log.Info($"{vm.Name}: purge in macOS, free memory {result.GuestFreeBefore / 1_000_000} MB before, {result.GuestFreeAfter / 1_000_000} MB after");
        }
    }
}
