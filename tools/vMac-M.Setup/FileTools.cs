// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

namespace VMacMSetup
{
    /// <summary>Files and folders as Setup deletes and measures them.</summary>
    static class FileTools
    {
        /// <summary>
        /// The path in Windows' long form (\\?\): a VM's folder holds aux.img, which is a device's name to
        /// Windows in the short form, and paths in it may be longer than 260 characters.
        /// </summary>
        public static string Long(string path)
        {
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
                return path;
            string full = Path.GetFullPath(path);
            return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full.Substring(2) : @"\\?\" + full;
        }

        /// <summary>
        /// Deletes a file, or a folder with all that is in it. A link in it goes as a link: the folder it leads
        /// to stays, with its files. vMac-M's folder of projects holds such links to project folders anywhere on Windows.
        /// </summary>
        public static void Delete(string path, CancellationToken cancel = default)
        {
            string p = Long(path);
            var dir = new DirectoryInfo(p);
            if (dir.Exists)
                DeleteFolder(dir, cancel);
            else
            {
                var file = new FileInfo(p);
                if (file.Exists)
                    DeleteFile(file);
            }
        }

        static void DeleteFile(FileInfo file)
        {
            if ((file.Attributes & FileAttributes.ReadOnly) != 0)
                file.Attributes = FileAttributes.Normal;
            file.Delete();
        }

        static void DeleteFolder(DirectoryInfo dir, CancellationToken cancel)
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) == 0)
                foreach (FileSystemInfo entry in dir.EnumerateFileSystemInfos())
                {
                    cancel.ThrowIfCancellationRequested();
                    if (entry is DirectoryInfo sub)
                        DeleteFolder(sub, cancel);
                    else
                        DeleteFile((FileInfo)entry);
                }
            if ((dir.Attributes & FileAttributes.ReadOnly) != 0)
                dir.Attributes &= ~FileAttributes.ReadOnly;
            // Not recursive: of a link, Windows removes the link alone.
            dir.Delete(false);
        }

        /// <summary>Deletes what it can and says nothing where a file stays: for what a later run clears anyway.</summary>
        public static bool TryDelete(string path)
        {
            try
            {
                Delete(path);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>The bytes a file or a folder takes on its drive: less than its length where a disk image has holes. Links are not followed.</summary>
        public static long Size(string path)
        {
            try
            {
                string p = Long(path);
                var dir = new DirectoryInfo(p);
                if (dir.Exists)
                    return SizeOfFolder(dir);
                var file = new FileInfo(p);
                return file.Exists ? SizeOfFile(file) : 0;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return 0;
            }
        }

        static long SizeOfFolder(DirectoryInfo dir)
        {
            long total = 0;
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                return 0;
            try
            {
                foreach (FileSystemInfo entry in dir.EnumerateFileSystemInfos())
                    total += entry is DirectoryInfo sub ? SizeOfFolder(sub) : SizeOfFile((FileInfo)entry);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // A folder Windows does not let Setup read counts as nothing.
            }
            return total;
        }

        static long SizeOfFile(FileInfo file)
        {
            uint low = GetCompressedFileSize(file.FullName, out uint high);
            if (low == 0xFFFFFFFF && Marshal.GetLastWin32Error() != 0)
                return file.Length;
            return ((long)high << 32) | low;
        }

        /// <summary>Whether a folder is missing or holds nothing.</summary>
        public static bool Empty(string folder)
        {
            try
            {
                return !Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>The SHA-256 of a file, as lower-case hexadecimal digits.</summary>
        public static string Sha256(string file, CancellationToken cancel = default)
        {
            using (var sha = SHA256.Create())
            using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
            {
                var buffer = new byte[1 << 20];
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, n, null, 0);
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetCompressedFileSizeW")]
        static extern uint GetCompressedFileSize(string name, out uint high);
    }
}
