// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;

namespace VMacMSetup
{
    /// <summary>
    /// The ZIP files of the dist folder, as scripts\install.ps1 handles them: checked against their checksum
    /// (Test-Zip), unpacked beside the folder they replace, and swapped in (Expand-Into).
    /// </summary>
    static class Package
    {
        /// <summary>
        /// Checks a ZIP file of the dist folder against its .sha256 file. Returns the checksum, or null where
        /// @marker, the version.txt of the folder it unpacks to, says that this very file is installed already.
        /// </summary>
        public static string Test(string zip, string marker, CancellationToken cancel = default)
        {
            string name = Path.GetFileName(zip);
            if (!File.Exists(zip))
                throw new SetupException($"The dist folder has no {name}. Build it first: build\\Build.cmd");
            if (!File.Exists(zip + ".sha256"))
                throw new SetupException($"The dist folder has no {name}.sha256, which Setup checks {name} against. Download vMac-M again.");
            string expected = File.ReadAllText(zip + ".sha256").Split(' ')[0].Trim();
            if (File.Exists(marker) && File.ReadAllLines(marker).Any(line => string.Equals(line.Trim(), expected, StringComparison.OrdinalIgnoreCase)))
                return null;
            if (!string.Equals(FileTools.Sha256(zip, cancel), expected, StringComparison.OrdinalIgnoreCase))
                throw new SetupException($"dist\\{name} is damaged. Download vMac-M again.");
            return expected;
        }

        /// <summary>
        /// Unpacks @zip into @folder.new and puts that in @folder's place. Until the last moment the old folder
        /// is whole: a run that is stopped, or a file a program still holds, leaves it as it was.
        /// </summary>
        public static void Expand(string zip, string folder, Action<long, long> progress = null, CancellationToken cancel = default)
        {
            string next = folder + ".new", old = folder + ".old";
            try
            {
                FileTools.Delete(next);
                Directory.CreateDirectory(next);
                Unpack(zip, next, progress, cancel);
                cancel.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                FileTools.TryDelete(next);
                throw;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException)
            {
                FileTools.TryDelete(next);
                throw new SetupException($"Setup could not unpack dist\\{Path.GetFileName(zip)} into {next}: {e.Message}", e);
            }

            // The swap. The old folder steps aside whole: Windows moves no folder a program holds a file of.
            try
            {
                FileTools.Delete(old);
                if (Directory.Exists(folder))
                    Move(folder, old);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                FileTools.TryDelete(next);
                throw new SetupException($"Windows did not let Setup replace {folder}: a program holds a file of it. Close vMac-M's programs and run Setup again.", e);
            }
            try
            {
                Move(next, folder);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // The old folder comes back, so that what worked before still works.
                if (Directory.Exists(old) && !Directory.Exists(folder))
                    Directory.Move(old, folder);
                throw new SetupException($"Windows did not let Setup put the new files into {folder}: {e.Message} Run Setup again.", e);
            }
            // What stays of the old folder goes at the next run.
            FileTools.TryDelete(old);
        }

        /// <summary>Moves a folder. A virus scanner may hold a file that was just written for a moment, so it tries for three seconds.</summary>
        static void Move(string from, string to)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    Directory.Move(from, to);
                    return;
                }
                catch (Exception e) when ((e is IOException || e is UnauthorizedAccessException) && attempt < 10)
                {
                    Thread.Sleep(300);
                }
            }
        }

        static void Unpack(string zip, string folder, Action<long, long> progress, CancellationToken cancel)
        {
            string prefix = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            using (ZipArchive archive = ZipFile.OpenRead(zip))
            {
                long total = archive.Entries.Sum(e => e.Length), done = 0;
                var buffer = new byte[1 << 16];
                var shown = DateTime.MinValue;
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    cancel.ThrowIfCancellationRequested();
                    string target = Path.GetFullPath(Path.Combine(folder, entry.FullName.Replace('/', '\\')));
                    if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"it names {entry.FullName}, a file outside its folder");
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                    {
                        Directory.CreateDirectory(target);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (Stream input = entry.Open())
                    using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length))
                    {
                        int n;
                        while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            cancel.ThrowIfCancellationRequested();
                            output.Write(buffer, 0, n);
                            done += n;
                            if (progress != null && (DateTime.UtcNow - shown).TotalMilliseconds >= 100)
                            {
                                shown = DateTime.UtcNow;
                                progress(done, total);
                            }
                        }
                    }
                    File.SetLastWriteTime(target, entry.LastWriteTime.DateTime);
                }
                progress?.Invoke(total, total);
            }
        }
    }
}
