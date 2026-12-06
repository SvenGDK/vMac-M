// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Threading;

namespace VMacM
{
    /// <summary>
    /// Work on a shut-down VM's disk that a start would spoil: a backup, an archive (which removes
    /// the VM at its end), the copy of a clone, a change of the files its disk consists of. While it
    /// runs, the VM starts in no program of vMac-M.
    /// </summary>
    public static class DiskWork
    {
        public const string Backup = "backup";
        public const string Archive = "archive";
        public const string Copy = "copy";
        /// <summary>A snapshot, a linked clone, going back to a snapshot, a merge: what changes the files of the disk.</summary>
        public const string Layers = "layers";

        static Mutex MutexOf(Vm vm, string kind) => QgaClient.Turn($"vMac-M.{kind}.{vm.Name.ToLowerInvariant()}");

        /// <summary>Runs @work on the VM's disk; where such work runs already, it throws @busy.</summary>
        public static T Run<T>(Vm vm, string kind, string busy, Func<T> work)
        {
            if (!TryRun(vm, kind, work, out T result))
                throw new VMacException(busy);
            return result;
        }

        /// <summary>Runs @work on the VM's disk: false, without running it, where such work runs already.</summary>
        public static bool TryRun<T>(Vm vm, string kind, Func<T> work, out T result)
        {
            using (Mutex m = MutexOf(vm, kind))
            {
                bool owned;
                try
                {
                    owned = m.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    owned = true; // a program that did it ended without letting go
                }
                if (!owned)
                {
                    result = default(T);
                    return false;
                }
                try
                {
                    result = work();
                    return true;
                }
                finally
                {
                    m.ReleaseMutex();
                }
            }
        }

        /// <summary>Whether such work on the VM's disk runs now, in any program of vMac-M.</summary>
        public static bool IsRunning(Vm vm, string kind)
        {
            using (Mutex m = MutexOf(vm, kind))
            {
                try
                {
                    if (!m.WaitOne(0))
                        return true;
                }
                catch (AbandonedMutexException)
                {
                }
                m.ReleaseMutex();
                return false;
            }
        }

        /// <summary>Refuses a start while work on the VM's disk runs.</summary>
        public static void CheckStart(Vm vm)
        {
            if (IsRunning(vm, Backup))
                throw new VMacException($"A backup of {vm.DisplayName} runs: start it once the backup is done.");
            if (IsRunning(vm, Archive))
                throw new VMacException($"vMac-M archives {vm.DisplayName} now. Unarchive it once the archive is done, to start it.");
            if (IsRunning(vm, Copy))
                throw new VMacException($"vMac-M copies {vm.DisplayName}'s disk for a clone: start it once the copy is done.");
            if (IsRunning(vm, Layers))
                throw new VMacException($"vMac-M works on {vm.DisplayName}'s disk: start it once that is done.");
        }
    }
}
