// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace VMacMSetup
{
    /// <summary>
    /// vMac-M's files as a ZIP archive at the end of this program's file: the single download,
    /// vMac-M-Setup.exe. Windows runs the program and ignores what follows it, and a ZIP archive is read from
    /// its end, so one file is both. Pack makes such a file, Unpack puts its files into vMac-M's folder.
    /// </summary>
    sealed class Payload
    {
        /// <summary>The program's file.</summary>
        public readonly string File;
        /// <summary>Where the archive starts, which is where the program ends.</summary>
        public readonly long Start;
        public readonly long Length;

        Payload(string file, long start, long length)
        {
            File = file;
            Start = start;
            Length = length;
        }

        // What of vMac-M's folder the single download carries: all that Install.cmd needs, and the documents.
        static readonly string[] RootFiles = { "Install.cmd", "vMac.cmd", "LICENSE", "README.md", "THIRD-PARTY.md" };
        static readonly string[] RootFolders = { "scripts", "macos", "docs" };
        static readonly string[] DistFiles = { "programs.zip", "programs.zip.sha256", "tools.zip", "tools.zip.sha256" };

        /// <summary>
        /// Finds the archive at the end of a program's file; null where the file is the program alone. A ZIP
        /// archive ends with a record that says how long its directory is and where in the archive it starts:
        /// the archive starts as far before the directory.
        /// </summary>
        public static Payload Find(string file)
        {
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                long length = stream.Length;
                int tail = (int)Math.Min(length, 22 + 65535);
                var buffer = new byte[tail];
                stream.Seek(length - tail, SeekOrigin.Begin);
                for (int read = 0; read < tail;)
                {
                    int n = stream.Read(buffer, read, tail - read);
                    if (n <= 0)
                        return null;
                    read += n;
                }
                for (int i = tail - 22; i >= 0; i--)
                {
                    if (buffer[i] != 0x50 || buffer[i + 1] != 0x4b || buffer[i + 2] != 0x05 || buffer[i + 3] != 0x06)
                        continue;
                    // The record's comment runs to the end of the file, or this is not the record.
                    if (i + 22 + BitConverter.ToUInt16(buffer, i + 20) != tail)
                        continue;
                    long record = length - tail + i;
                    long directorySize = BitConverter.ToUInt32(buffer, i + 12), directoryOffset = BitConverter.ToUInt32(buffer, i + 16);
                    long start = record - directorySize - directoryOffset;
                    if (start <= 0 || directorySize == 0)
                        continue;
                    // The archive starts with a file's header, and its directory with an entry's.
                    if (!Signature(stream, start, 0x04034b50) || !Signature(stream, start + directoryOffset, 0x02014b50))
                        continue;
                    return new Payload(file, start, length - start);
                }
                return null;
            }
        }

        static bool Signature(Stream stream, long at, uint signature)
        {
            var four = new byte[4];
            stream.Seek(at, SeekOrigin.Begin);
            return stream.Read(four, 0, 4) == 4 && BitConverter.ToUInt32(four, 0) == signature;
        }

        /// <summary>Opens the archive. Whoever opens it closes it.</summary>
        public ZipArchive Open() =>
            new ZipArchive(new Slice(new FileStream(File, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete), Start, Length), ZipArchiveMode.Read);

        /// <summary>The bytes its files take once they are unpacked.</summary>
        public long UnpackedBytes()
        {
            using (ZipArchive archive = Open())
                return archive.Entries.Sum(e => e.Length) + Start;
        }

        /// <summary>One of its files as bytes; null where it has none of that name.</summary>
        public byte[] ReadBytes(string name)
        {
            using (ZipArchive archive = Open())
            {
                ZipArchiveEntry entry = archive.GetEntry(name);
                if (entry == null)
                    return null;
                using (Stream s = entry.Open())
                using (var copy = new MemoryStream())
                {
                    s.CopyTo(copy);
                    return copy.ToArray();
                }
            }
        }

        public string ReadText(string name)
        {
            byte[] bytes = ReadBytes(name);
            return bytes == null ? null : new UTF8Encoding(false).GetString(bytes);
        }

        /// <summary>
        /// Puts vMac-M's files into @root, and this program without the archive beside them as Setup.exe.
        /// setup-files.txt in the root lists what came: an update deletes what a newer version no longer
        /// has, and the removal deletes these files and no others.
        /// </summary>
        public void Unpack(string root, Action<long, long> progress = null, CancellationToken cancel = default)
        {
            Directory.CreateDirectory(root);
            string prefix = Path.GetFullPath(root).TrimEnd('\\') + "\\";
            string list = Path.Combine(root, Folders.FileListName);
            var before = System.IO.File.Exists(list) ? System.IO.File.ReadAllLines(list).Where(l => l.Trim().Length > 0).ToList() : new List<string>();
            var now = new List<string>();
            try
            {
                using (ZipArchive archive = Open())
                {
                    long total = archive.Entries.Sum(e => e.Length), done = 0;
                    var buffer = new byte[1 << 16];
                    var shown = DateTime.MinValue;
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                            continue;
                        string relative = entry.FullName.Replace('/', '\\');
                        string target = Path.GetFullPath(Path.Combine(root, relative));
                        if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException($"it names {entry.FullName}, a file outside vMac-M's folder");
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        // Whole or not at all: a file half written must not pass for the file.
                        string part = target + ".part";
                        using (Stream input = entry.Open())
                        using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length))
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
                        System.IO.File.SetLastWriteTime(part, entry.LastWriteTime.DateTime);
                        Replace(part, target);
                        now.Add(relative);
                    }
                    progress?.Invoke(total, total);
                }
                string setup = Path.Combine(root, "Setup.exe");
                // Started as Setup.exe of this very folder, the program stays as it is: Windows replaces no program that runs.
                if (!Words.SamePath(setup, File))
                {
                    CopyProgram(File, setup + ".part");
                    Replace(setup + ".part", setup);
                }
                now.Add("Setup.exe");
                foreach (string gone in before.Where(b => !now.Contains(b, StringComparer.OrdinalIgnoreCase)))
                {
                    string old = Path.GetFullPath(Path.Combine(root, gone));
                    if (old.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        FileTools.TryDelete(old);
                }
                System.IO.File.WriteAllLines(list, now);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException)
            {
                throw new SetupException($"Setup could not unpack vMac-M's files into {root}: {e.Message}", e);
            }
        }

        static void Replace(string part, string target)
        {
            if (System.IO.File.Exists(target))
            {
                System.IO.File.SetAttributes(target, FileAttributes.Normal);
                System.IO.File.Delete(target);
            }
            System.IO.File.Move(part, target);
        }

        /// <summary>Copies a program's file without the archive that may follow it.</summary>
        public static void CopyProgram(string file, string target)
        {
            Payload payload = Find(file);
            using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                Copy(input, output, payload?.Start ?? input.Length);
        }

        static void Copy(Stream input, Stream output, long bytes)
        {
            var buffer = new byte[1 << 16];
            while (bytes > 0)
            {
                int n = input.Read(buffer, 0, (int)Math.Min(buffer.Length, bytes));
                if (n <= 0)
                    throw new EndOfStreamException();
                output.Write(buffer, 0, n);
                bytes -= n;
            }
        }

        /// <summary>
        /// Makes the single download: the program @exe, without an archive of its own, followed by a ZIP
        /// archive of vMac-M's files in @folder. The archive's entries are sorted and carry one fixed date, so
        /// the same files make the same download. Returns how many files it holds.
        /// </summary>
        public static int Pack(string exe, string folder, string output)
        {
            var files = new List<KeyValuePair<string, string>>(); // name in the archive, file
            foreach (string name in RootFiles)
                files.Add(new KeyValuePair<string, string>(name, Path.Combine(folder, name)));
            foreach (string name in DistFiles)
                files.Add(new KeyValuePair<string, string>("dist/" + name, Path.Combine(folder, "dist", name)));
            foreach (string sub in RootFolders)
            {
                string dir = Path.Combine(folder, sub);
                if (!Directory.Exists(dir))
                    throw new SetupException($"{folder} has no folder {sub}: it is not vMac-M's folder, or not all of it.");
                foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    files.Add(new KeyValuePair<string, string>(sub + "/" + file.Substring(dir.Length + 1).Replace('\\', '/'), file));
            }
            foreach (var f in files)
                if (!System.IO.File.Exists(f.Value))
                    throw new SetupException($"{folder} has no {f.Key.Replace('/', '\\')}" +
                                             (f.Key.StartsWith("dist/", StringComparison.Ordinal) ? ". Build it first: build\\Build.cmd" : ": it is not vMac-M's folder, or not all of it."));
            files.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));

            var zip = new MemoryStream();
            using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, true))
                foreach (var f in files)
                {
                    // Archives and pictures are packed already.
                    string extension = Path.GetExtension(f.Key).ToLowerInvariant();
                    bool packed = extension == ".zip" || extension == ".png" || extension == ".jpg" || extension == ".jpeg";
                    ZipArchiveEntry entry = archive.CreateEntry(f.Key, packed ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                    entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using (Stream s = entry.Open())
                    using (var input = new FileStream(f.Value, FileMode.Open, FileAccess.Read, FileShare.Read))
                        input.CopyTo(s);
                }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
            string part = output + ".part";
            CopyProgram(exe, part);
            using (var o = new FileStream(part, FileMode.Append, FileAccess.Write, FileShare.None))
            {
                zip.Position = 0;
                zip.CopyTo(o);
            }
            // The file must read as what it is before it takes the name.
            Payload made = Find(part);
            int count;
            if (made == null)
                throw new SetupException($"Setup could not make {output}: the archive in it does not read.");
            using (ZipArchive archive = made.Open())
                count = archive.Entries.Count;
            if (count != files.Count)
                throw new SetupException($"Setup could not make {output}: its archive holds {count} files, not {files.Count}.");
            Replace(part, output);
            System.IO.File.WriteAllText(output + ".sha256", FileTools.Sha256(output) + " *" + Path.GetFileName(output) + "\n");
            return count;
        }
    }

    /// <summary>A part of a file as a stream of its own: the archive that follows the program.</summary>
    sealed class Slice : Stream
    {
        readonly Stream inner;
        readonly long start, length;
        long position;

        public Slice(Stream inner, long start, long length)
        {
            this.inner = inner;
            this.start = start;
            this.length = length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;

        public override long Position
        {
            get => position;
            set
            {
                if (value < 0)
                    throw new IOException("A position before the start.");
                position = value;
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long left = length - position;
            if (left <= 0)
                return 0;
            inner.Seek(start + position, SeekOrigin.Begin);
            int n = inner.Read(buffer, offset, (int)Math.Min(count, left));
            position += n;
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            Position = origin == SeekOrigin.Begin ? offset : origin == SeekOrigin.Current ? position + offset : length + offset;
            return position;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
