// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VMacM
{
    /// <summary>
    /// A VM's transfer folder: what a person drags from Windows into one of macOS's windows, and out
    /// of one onto Windows, passes through it. The folder is the VM's own (transfer, in the VM's
    /// folder), shared with macOS as a volume Finder does not list. What comes from Windows lies in
    /// "in", as copies, so nothing macOS does with them reaches the files of Windows; what macOS
    /// hands over lies in "out". Each drag has a folder of its own in there, which goes an hour
    /// later, and all of it goes as the VM starts. "open" holds the copies of files of Windows that
    /// a Mac app has open (OpenMirrors.cs). "windows" holds the copies of files of macOS that a
    /// program of Windows has open (WindowsOpen.cs): those stay over a start, and macOS's agent,
    /// which carries back what Windows saves in them, takes them away three days after their last use.
    /// </summary>
    public static class Transfer
    {
        /// <summary>The share's name: macOS's tools mount it apart from the folders a person shares.</summary>
        public const string Tag = "vMacTransfer";
        /// <summary>Where macOS has the folder.</summary>
        public const string MacRoot = "/Library/Application Support/vMac-M/Transfer";

        public static string Root(Vm vm) => Path.Combine(vm.Dir, "transfer");

        static string Side(Vm vm, bool toMac) => Path.Combine(Root(vm), toMac ? "in" : "out");

        /// <summary>
        /// The folder as a VM starts with it: there, and empty. What macOS saved in a copy of a file
        /// a Mac app had open, and nobody carried back to Windows yet, is carried back first.
        /// </summary>
        public static void Prepare(Vm vm)
        {
            OpenMirrors.Finish(vm, text => Log.Warn($"{vm.Name}: {text}"));
            foreach (bool toMac in new[] { true, false })
            {
                string side = Side(vm, toMac);
                Directory.CreateDirectory(side);
                foreach (string batch in Directory.GetDirectories(side))
                    Remove(batch);
            }
        }

        /// <summary>Whether the VM that runs has the folder: one started by a vMac-M before this has none until it starts again.</summary>
        public static bool Has(Vm vm)
        {
            try
            {
                string f = Path.Combine(vm.Dir, "shares.json");
                return File.Exists(f) && Json.Parse(File.ReadAllText(f)).Bool("transfer");
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is InvalidOperationException)
            {
                return false;
            }
        }

        /// <summary>A new folder for one drag: its path on Windows and in macOS. Folders of drags over an hour ago go.</summary>
        public static (string Windows, string Mac) NewBatch(Vm vm, bool toMac)
        {
            string side = Side(vm, toMac);
            Directory.CreateDirectory(side);
            foreach (string old in Directory.GetDirectories(side))
            {
                try
                {
                    if ((DateTime.UtcNow - Directory.GetCreationTimeUtc(old)).TotalMinutes > 60)
                        Remove(old);
                }
                catch (IOException)
                {
                }
            }
            string name = DateTime.UtcNow.ToString("HHmmss") + "-" + Guid.NewGuid().ToString("n").Substring(0, 8);
            string folder = Path.Combine(side, name);
            Directory.CreateDirectory(folder);
            return (folder, MacRoot + "/" + (toMac ? "in" : "out") + "/" + name);
        }

        /// <summary>The path on Windows of what macOS names in the transfer folder; null where it is elsewhere.</summary>
        public static string ToWindows(Vm vm, string macPath)
        {
            if (macPath == null || !macPath.StartsWith(MacRoot + "/", StringComparison.Ordinal))
                return null;
            string rest = macPath.Substring(MacRoot.Length + 1).Replace('/', '\\');
            // No way out of the folder by "..".
            if (rest.Split('\\').Any(p => p == ".." || p.Length == 0))
                return null;
            return Path.Combine(Root(vm), rest);
        }

        /// <summary>Deletes a drag's folder with what it holds: a file a program still reads stays until the next try.</summary>
        public static void Remove(string batch)
        {
            try
            {
                // Read-only files, as macOS marks some, go too.
                foreach (string f in Directory.EnumerateFiles(Paths.Long(batch), "*", SearchOption.AllDirectories))
                {
                    FileAttributes a = File.GetAttributes(f);
                    if ((a & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(f, a & ~FileAttributes.ReadOnly);
                }
                Directory.Delete(Paths.Long(batch), true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Info($"transfer: {Path.GetFileName(batch)} stays for now: {e.Message}");
            }
        }

        /// <summary>The size of a file, or of all the files in a folder, and how many there are.</summary>
        public static (long Bytes, int Files) Measure(IEnumerable<string> paths)
        {
            long bytes = 0;
            int files = 0;
            foreach (string p in paths)
            {
                if (Directory.Exists(p))
                {
                    foreach (string f in Directory.EnumerateFiles(Paths.Long(p), "*", SearchOption.AllDirectories))
                    {
                        bytes += new FileInfo(f).Length;
                        files++;
                    }
                }
                else if (File.Exists(p))
                {
                    bytes += new FileInfo(p).Length;
                    files++;
                }
            }
            return (bytes, files);
        }

        /// <summary>
        /// Copies files and folders of Windows into a drag's folder: each under its own name, a second
        /// of the same name with a number. @progress gets the bytes copied so far; @cancelled ends
        /// the copy, with what it wrote left for the folder's removal.
        /// </summary>
        public static List<string> CopyIn(IEnumerable<string> paths, string batch, Action<long> progress, Func<bool> cancelled)
        {
            var made = new List<string>();
            long done = 0;
            var buffer = new byte[1 << 20];
            void CopyFile(string from, string to)
            {
                using (var input = new FileStream(Paths.Long(from), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
                using (var output = new FileStream(Paths.Long(to), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    int n;
                    while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (cancelled())
                            throw new OperationCanceledException();
                        output.Write(buffer, 0, n);
                        done += n;
                        progress?.Invoke(done);
                    }
                }
                File.SetLastWriteTimeUtc(Paths.Long(to), File.GetLastWriteTimeUtc(Paths.Long(from)));
            }
            void CopyFolder(string from, string to)
            {
                Directory.CreateDirectory(Paths.Long(to));
                foreach (string f in Directory.GetFiles(Paths.Long(from)))
                    CopyFile(f, Path.Combine(to, Path.GetFileName(f)));
                foreach (string d in Directory.GetDirectories(Paths.Long(from)))
                {
                    // A link to another folder is not followed: its files are not the dragged folder's.
                    if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0)
                        continue;
                    CopyFolder(d, Path.Combine(to, Path.GetFileName(d)));
                }
            }
            foreach (string p in paths)
            {
                string name = Path.GetFileName(p.TrimEnd('\\'));
                if (string.IsNullOrEmpty(name))
                    name = "Drive " + p.Substring(0, 1); // a whole drive, dragged from This PC
                string target = Path.Combine(batch, name);
                for (int i = 2; File.Exists(target) || Directory.Exists(target); i++)
                    target = Path.Combine(batch, Path.GetFileNameWithoutExtension(name) + " " + i + Path.GetExtension(name));
                if (Directory.Exists(p))
                    CopyFolder(p, target);
                else if (File.Exists(p))
                    CopyFile(p, target);
                else
                    continue;
                made.Add(target);
            }
            return made;
        }
    }
}
