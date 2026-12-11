// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace VMacM.Xcode
{
    /// <summary>
    /// A copy of a project folder of Windows on the Mac's own disk, which builds, the language
    /// server and the debugger work on. macOS treats shared folders as network volumes: the helpers
    /// Xcode starts through launchd (the asset catalog compiler, the Interface Builder daemon and
    /// others) wait there for a person's consent on screen. On the Mac's own disk nothing waits, and
    /// builds read faster.
    ///
    /// Windows stays the original. Each sync sends what changed since the last one, in one tar
    /// stream, and removes what was removed; a manifest on Windows (in this user's local application
    /// data) holds what the copy has. After a build, files the build wrote into the source folder
    /// come back to Windows, where Windows' copy did not change meanwhile.
    /// </summary>
    public sealed class ProjectMirror
    {
        /// <summary>The folder of Windows that is copied.</summary>
        public string WindowsRoot { get; }
        /// <summary>The copy in macOS.</summary>
        public string MacRoot { get; }
        readonly MacBridge bridge;
        readonly string manifestFile;
        readonly List<Regex> excludes;

        sealed class Manifest
        {
            public string Id;
            public string MacRoot;
            public string WindowsRoot;
            public long Synced;
            /// <summary>Relative path (with /) to its size and last write time (UTC ticks).</summary>
            public Dictionary<string, long[]> Files = new Dictionary<string, long[]>(StringComparer.Ordinal);
        }

        /// <summary>
        /// What every copy leaves out: version control, build output, user state of Xcode and Visual
        /// Studio, and what xcode-archive exported to Windows (build\archive in a project's folder).
        /// </summary>
        public static readonly string[] DefaultExcludes =
        {
            ".git/", ".svn/", ".hg/", ".vs/", ".vmac-m/", ".build/", ".swiftpm/", "DerivedData/", "xcuserdata/", "*.xcuserstate",
            ".DS_Store", "Thumbs.db", "desktop.ini", "/bin/", "/obj/", "build/archive/", "*.macproj.user",
        };

        ProjectMirror(MacBridge bridge, string windowsRoot, string macRoot, IEnumerable<string> extraExcludes)
        {
            this.bridge = bridge;
            WindowsRoot = windowsRoot;
            MacRoot = macRoot;
            manifestFile = ManifestPath(bridge.Vm, windowsRoot);
            excludes = DefaultExcludes.Concat((extraExcludes ?? Enumerable.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()))
                .Select(Glob).ToList();
        }

        static string Key(string windowsRoot)
        {
            using (var sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(windowsRoot.ToUpperInvariant()));
                var sb = new StringBuilder();
                foreach (char c in Path.GetFileName(windowsRoot.TrimEnd('\\')) ?? "Project")
                    sb.Append(char.IsLetterOrDigit(c) && c < 0x80 || c == '-' || c == '_' ? c : '-');
                return (sb.Length > 0 ? sb.ToString() : "Project") + "-" + string.Concat(h.Take(6).Select(b => b.ToString("x2")));
            }
        }

        static string ManifestFolder(Vm vm) =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "vMac-M", "mirror", vm.Name);

        static string ManifestPath(Vm vm, string windowsRoot) => Path.Combine(ManifestFolder(vm), Key(windowsRoot) + ".json");

        /// <summary>The copy of @windowsRoot in the VM; @home is the macOS user's home folder.</summary>
        public static ProjectMirror For(MacBridge bridge, string home, string windowsRoot, IEnumerable<string> extraExcludes = null)
        {
            string root = ProjectFolders.Normalize(windowsRoot);
            if (!Directory.Exists(root))
                throw new VMacException($"The folder {root} does not exist.");
            return new ProjectMirror(bridge, root, $"{home}/Library/Developer/vMac-M/Projects/{Key(root)}", extraExcludes);
        }

        /// <summary>The copies of a VM's projects that vMac-M made: Windows folder and folder in macOS.</summary>
        public static List<(string Windows, string Mac)> Known(Vm vm)
        {
            var list = new List<(string, string)>();
            string dir = ManifestFolder(vm);
            if (!Directory.Exists(dir))
                return list;
            foreach (string f in Directory.GetFiles(dir, "*.json"))
            {
                try
                {
                    var m = Json.Read<Manifest>(File.ReadAllText(f));
                    if (m?.WindowsRoot != null && m.MacRoot != null)
                        list.Add((m.WindowsRoot, m.MacRoot));
                }
                catch (Exception e) when (e is IOException || e is ArgumentException || e is InvalidOperationException)
                {
                }
            }
            return list;
        }

        // ------------------------------------------------------------------ what is copied

        /// <summary>A pattern as a regular expression over the path with /: "name/" a folder anywhere, "/name/" one at the top, * and ** as usual.</summary>
        static Regex Glob(string pattern)
        {
            bool folder = pattern.EndsWith("/", StringComparison.Ordinal);
            bool anchored = pattern.StartsWith("/", StringComparison.Ordinal);
            string p = pattern.Trim('/');
            string body = Regex.Escape(p).Replace(@"\*\*", "\u0001").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]").Replace("\u0001", ".*");
            string prefix = anchored ? "^" : "(^|.*/)";
            string suffix = folder ? "(/.*)?$" : "$";
            return new Regex(prefix + body + suffix, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        bool Excluded(string relative) => excludes.Any(r => r.IsMatch(relative));

        /// <summary>Every file and folder below the root that the copy holds, by relative path with /.</summary>
        void Scan(string dir, string relative, Dictionary<string, FileInfo> files, List<string> folders)
        {
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(dir).EnumerateFileSystemInfos();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Warn($"copying {dir} for macOS: {e.Message}");
                return;
            }
            foreach (FileSystemInfo e in entries)
            {
                string rel = relative.Length == 0 ? e.Name : relative + "/" + e.Name;
                bool isDir = (e.Attributes & FileAttributes.Directory) != 0;
                if (Excluded(isDir ? rel + "/" : rel))
                    continue;
                // Links and junctions inside a project lead elsewhere: their own targets are no part of it.
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                if (isDir)
                {
                    folders.Add(rel);
                    Scan(e.FullName, rel, files, folders);
                }
                else
                {
                    files[rel] = (FileInfo)e;
                }
            }
        }

        Manifest Load()
        {
            try
            {
                if (File.Exists(manifestFile))
                {
                    var m = Json.Read<Manifest>(File.ReadAllText(manifestFile));
                    if (m != null && m.MacRoot == MacRoot && m.Files != null)
                    {
                        m.Files = new Dictionary<string, long[]>(m.Files, StringComparer.Ordinal);
                        return m;
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is InvalidOperationException)
            {
            }
            return new Manifest { Id = Guid.NewGuid().ToString("N"), MacRoot = MacRoot, WindowsRoot = WindowsRoot };
        }

        void Save(Manifest m)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(manifestFile));
            string tmp = manifestFile + ".tmp";
            File.WriteAllText(tmp, Json.Write(m));
            if (File.Exists(manifestFile))
                File.Replace(tmp, manifestFile, null);
            else
                File.Move(tmp, manifestFile);
        }

        // ------------------------------------------------------------------ syncing

        public sealed class SyncResult
        {
            public int Sent;
            public int Removed;
            public List<string> Gone = new List<string>();
            public long Bytes;
            public bool Full;
            public List<string> Changed = new List<string>();
        }

        readonly object gate = new object();

        /// <summary>Brings the copy up to date with Windows' folder.</summary>
        public SyncResult Sync(Action<string> status = null)
        {
            lock (gate)
            {
                Manifest m = Load();
                var result = new SyncResult();
                // The copy in macOS is the one the manifest describes only while its mark matches.
                string mark = bridge.Run(new RemoteCommand("/bin/cat", "--", MacRoot + "/.vmac-m-mirror"), 120000).Text.Trim();
                if (mark != m.Id)
                {
                    m = new Manifest { Id = Guid.NewGuid().ToString("N"), MacRoot = MacRoot, WindowsRoot = WindowsRoot };
                    result.Full = true;
                    bridge.MustRun("Making the project's folder in macOS", MacBridge.Shell(
                        "rm -rf \"$1\" && mkdir -p \"$1/.vmac-m\" && printf '%s' \"$2\" > \"$1/.vmac-m-mirror\" && " +
                        "printf '%s\\n' '*' > \"$1/.vmac-m/.gitignore\"", MacRoot, m.Id));
                }
                var files = new Dictionary<string, FileInfo>(StringComparer.Ordinal);
                var folders = new List<string>();
                Scan(WindowsRoot, "", files, folders);
                var send = files.Where(kv => !m.Files.TryGetValue(kv.Key, out long[] s) || s.Length < 2 ||
                                             s[0] != kv.Value.Length || s[1] != kv.Value.LastWriteTimeUtc.Ticks)
                    .Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
                var gone = m.Files.Keys.Where(k => !files.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
                if (gone.Count > 0)
                {
                    var list = new MemoryStream();
                    foreach (string g in gone)
                    {
                        byte[] b = Encoding.UTF8.GetBytes(g);
                        list.Write(b, 0, b.Length);
                        list.WriteByte(0);
                    }
                    var rm = MacBridge.Shell("cd \"$1\" && xargs -0 rm -f --", MacRoot);
                    RemoteResult r = bridge.Run(rm, 600000, list.ToArray());
                    if (!r.Ok)
                        throw new VMacException($"Removing files from the project's copy in macOS did not work: {r.Errors.Trim()}");
                    foreach (string g in gone)
                        m.Files.Remove(g);
                    result.Removed = gone.Count;
                    result.Gone.AddRange(gone);
                }
                if (send.Count > 0 || result.Full)
                {
                    if (send.Count > 50)
                        status?.Invoke($"Copying {send.Count} files of {Path.GetFileName(WindowsRoot)} to macOS");
                    // The files keep Windows' times: a later change is newer, and Xcode builds it again.
                    var tar = MacBridge.Shell("cd \"$1\" && exec /usr/bin/tar -x -f -", MacRoot);
                    using (RemoteProcess p = bridge.Start(tar))
                    {
                        var errors = new StringBuilder();
                        var drain = p.StandardOutput.CopyToAsync(Stream.Null);
                        var writer = new TarWriter(p.StandardInput);
                        foreach (string folder in folders)
                            writer.AddFolder(folder);
                        foreach (string rel in send)
                        {
                            FileInfo f = files[rel];
                            try
                            {
                                using (var s = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                                {
                                    writer.AddFile(rel, s, f.Length, f.LastWriteTimeUtc, Executable(s));
                                }
                                m.Files[rel] = new[] { f.Length, f.LastWriteTimeUtc.Ticks };
                                result.Bytes += f.Length;
                                result.Changed.Add(rel);
                            }
                            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                            {
                                // A file another program holds or just removed: the next sync takes it.
                                Log.Warn($"copying {f.FullName} to macOS: {e.Message}");
                            }
                        }
                        writer.Finish();
                        p.CloseInput();
                        int code = p.Exited.Result;
                        drain.Wait(10000);
                        if (code != 0)
                            throw new VMacException($"Copying {Path.GetFileName(WindowsRoot)} to macOS did not work (tar ended with {code}).");
                    }
                    result.Sent = result.Changed.Count;
                }
                m.Synced = DateTime.UtcNow.Ticks;
                Save(m);
                // What a build writes after this point is newer than the mark: SyncBack finds it.
                TouchMark();
                if (result.Sent + result.Removed > 0)
                    Log.Info($"{WindowsRoot} -> {bridge.Vm.Name}:{MacRoot}: {result.Sent} sent ({result.Bytes} bytes), {result.Removed} removed" +
                             (result.Full ? ", all of it" : ""));
                return result;
            }
        }

        /// <summary>Whether a file starts with "#!": a script, which needs to be executable in macOS.</summary>
        static bool Executable(Stream s)
        {
            if (s.Length < 2)
                return false;
            int a = s.ReadByte(), b = s.ReadByte();
            s.Position = 0;
            return a == '#' && b == '!';
        }

        /// <summary>
        /// Brings back what a build wrote into the copy's source folder since the last sync: generated
        /// sources, Package.resolved. A file Windows changed meanwhile keeps Windows' version.
        /// </summary>
        public int SyncBack()
        {
            lock (gate)
            {
                Manifest m = Load();
                if (m.Synced == 0)
                    return 0;
                // Files newer than the mark the last sync set, outside the folders the copy leaves out.
                string find = "cd \"$1\" && find . -type f -newer .vmac-m-mirror " +
                              "-not -path './.vmac-m/*' -not -path '*/.build/*' -not -path '*/.swiftpm/*' -not -path '*/xcuserdata/*' " +
                              "-not -path '*/DerivedData/*' -not -name .DS_Store -not -name '*.xcuserstate' -not -name .vmac-m-mirror -print0";
                RemoteResult list = bridge.Run(MacBridge.Shell(find, MacRoot), 300000);
                if (!list.Ok || list.Output.Length == 0)
                {
                    TouchMark();
                    return 0;
                }
                int back = 0;
                foreach (string raw in Encoding.UTF8.GetString(list.Output).Split('\0'))
                {
                    string rel = raw.StartsWith("./", StringComparison.Ordinal) ? raw.Substring(2) : raw;
                    if (rel.Length == 0 || Excluded(rel) || rel.Contains(".."))
                        continue;
                    string win = Path.Combine(WindowsRoot, rel.Replace('/', '\\'));
                    var info = new FileInfo(win);
                    if (info.Exists && m.Files.TryGetValue(rel, out long[] s) && (s[0] != info.Length || s[1] != info.LastWriteTimeUtc.Ticks))
                    {
                        Log.Warn($"{win} changed on Windows and in macOS's copy; Windows' version stays");
                        continue;
                    }
                    RemoteResult content = bridge.Run(new RemoteCommand("/bin/cat", "--", MacRoot + "/" + rel), 300000);
                    if (!content.Ok)
                        continue;
                    if (info.Exists && File.ReadAllBytes(win).SequenceEqual(content.Output))
                        continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(win));
                    File.WriteAllBytes(win, content.Output);
                    info.Refresh();
                    m.Files[rel] = new[] { info.Length, info.LastWriteTimeUtc.Ticks };
                    back++;
                    Log.Info($"{win} came back from macOS's copy");
                }
                Save(m);
                TouchMark();
                return back;
            }
        }

        void TouchMark() => bridge.Run(new RemoteCommand("/usr/bin/touch", "--", MacRoot + "/.vmac-m-mirror"), 60000);

        /// <summary>A file of this user's next to the copy's manifest, for state that belongs to the copy.</summary>
        public string StatePath(string suffix) => manifestFile.Substring(0, manifestFile.Length - 5) + "." + suffix;

        /// <summary>Which copy in macOS the manifest describes: it changes whenever the copy is made anew.</summary>
        public string Generation
        {
            get
            {
                lock (gate)
                    return Load().Id;
            }
        }

        /// <summary>The path in macOS of a file or folder below the Windows root, or null.</summary>
        public string ToMac(string windowsPath)
        {
            string full = Path.GetFullPath(windowsPath);
            if (string.Equals(full.TrimEnd('\\'), WindowsRoot, StringComparison.OrdinalIgnoreCase))
                return MacRoot;
            if (!full.StartsWith(WindowsRoot + "\\", StringComparison.OrdinalIgnoreCase))
                return null;
            return MacRoot + "/" + full.Substring(WindowsRoot.Length + 1).Replace('\\', '/');
        }
    }

    /// <summary>Writes a tar stream (POSIX ustar, with pax headers for long names and exact times), as macOS's tar reads it.</summary>
    public sealed class TarWriter
    {
        readonly Stream output;
        readonly byte[] block = new byte[512];
        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public TarWriter(Stream output) { this.output = output; }

        public void AddFolder(string relative) => Entry(relative + "/", '5', 0, DateTime.UtcNow, Convert.ToInt32("755", 8), null);

        public void AddFile(string relative, Stream content, long length, DateTime modifiedUtc, bool executable)
        {
            Entry(relative, '0', length, modifiedUtc, Convert.ToInt32(executable ? "755" : "644", 8), content);
        }

        void Entry(string name, char type, long size, DateTime mtime, int mode, Stream content)
        {
            byte[] nameBytes = Encoding.UTF8.GetBytes(name);
            double seconds = (mtime - Epoch).TotalSeconds;
            bool ascii = nameBytes.All(b => b < 0x80);
            // A pax header carries the name where ustar can't, and the time to the microsecond.
            var pax = new StringBuilder();
            if (nameBytes.Length > 100 || !ascii)
                pax.Append(Record("path", name));
            pax.Append(Record("mtime", seconds.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture)));
            byte[] paxBytes = Encoding.UTF8.GetBytes(pax.ToString());
            Header("PaxHeader/" + (ascii && nameBytes.Length <= 80 ? name : "entry"), 'x', paxBytes.Length, mtime, Convert.ToInt32("644", 8));
            Write(paxBytes, paxBytes.Length);
            string shortName = nameBytes.Length <= 100 && ascii ? name : name.Length > 0 ? "long-name" : name;
            Header(shortName, type, size, mtime, mode);
            if (content != null)
            {
                var buf = new byte[64 * 1024];
                long left = size;
                while (left > 0)
                {
                    int n = content.Read(buf, 0, (int)Math.Min(buf.Length, left));
                    if (n <= 0)
                    {
                        // The file got shorter while it was read: the entry keeps its size, with zeros.
                        Array.Clear(buf, 0, buf.Length);
                        n = (int)Math.Min(buf.Length, left);
                    }
                    output.Write(buf, 0, n);
                    left -= n;
                }
                Pad(size);
            }
        }

        static string Record(string key, string value)
        {
            string body = " " + key + "=" + value + "\n";
            int len = Encoding.UTF8.GetByteCount(body);
            int total = len + len.ToString().Length;
            if ((total).ToString().Length != len.ToString().Length)
                total = len + total.ToString().Length;
            return total + body;
        }

        void Header(string name, char type, long size, DateTime mtime, int mode)
        {
            Array.Clear(block, 0, 512);
            byte[] n = Encoding.ASCII.GetBytes(name.Length > 100 ? name.Substring(0, 100) : name);
            Buffer.BlockCopy(n, 0, block, 0, n.Length);
            Octal(mode, 100, 8);
            Octal(0, 108, 8);   // uid
            Octal(0, 116, 8);   // gid
            Octal(size, 124, 12);
            Octal((long)Math.Max(0, (mtime - Epoch).TotalSeconds), 136, 12);
            for (int i = 148; i < 156; i++)
                block[i] = (byte)' ';
            block[156] = (byte)type;
            Encoding.ASCII.GetBytes("ustar\0").CopyTo(block, 257);
            block[263] = (byte)'0';
            block[264] = (byte)'0';
            int sum = 0;
            for (int i = 0; i < 512; i++)
                sum += block[i];
            Octal(sum, 148, 7);
            block[155] = (byte)' ';
            output.Write(block, 0, 512);
        }

        void Octal(long value, int offset, int length)
        {
            string s = Convert.ToString(value, 8).PadLeft(length - 1, '0');
            Encoding.ASCII.GetBytes(s).CopyTo(block, offset);
            block[offset + length - 1] = 0;
        }

        void Write(byte[] data, int length)
        {
            output.Write(data, 0, length);
            Pad(length);
        }

        void Pad(long length)
        {
            int rest = (int)(length % 512);
            if (rest != 0)
                output.Write(new byte[512 - rest], 0, 512 - rest);
        }

        public void Finish()
        {
            output.Write(new byte[1024], 0, 1024);
            output.Flush();
        }
    }
}
