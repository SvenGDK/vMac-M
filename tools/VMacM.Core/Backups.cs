// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VMacM
{
    public sealed class BackupManifest
    {
        public int Version { get; set; } = 1;
        public string Name { get; set; }
        public string DisplayName { get; set; }
        public string Saved { get; set; }
        public long Size { get; set; }
        public int ChunkSize { get; set; }
        /// <summary>Each piece's SHA-256, by its number; a piece of zeros has none.</summary>
        public Dictionary<string, string> Chunks { get; set; } = new Dictionary<string, string>();
    }

    /// <summary>
    /// Backups that Windows' File History keeps. File History copies a file whole as it changes:
    /// a disk of 256 GB would be copied whole at each backup. vMac-M keeps a copy of the VM in
    /// pieces of 64 MB instead, compressed, and writes only the pieces whose data changed; File
    /// History, which backs up every library, keeps this folder through the library "vMac-M Backups".
    /// </summary>
    public static class Backups
    {
        public const int ChunkSize = 64 * 1024 * 1024;
        const string LibraryName = "vMac-M Backups";

        public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "vMac-M Backups");

        public static string Root
        {
            get
            {
                var s = Json.Load<GlobalSettings>(Paths.Settings);
                return string.IsNullOrWhiteSpace(s.BackupFolder) ? DefaultRoot : s.BackupFolder;
            }
        }

        public static string FolderOf(Vm vm) => Path.Combine(Root, vm.Name);

        /// <summary>Whether File History is turned on, with a drive to keep its copies on.</summary>
        public static bool FileHistoryOn
        {
            get
            {
                string config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Microsoft", "Windows", "FileHistory", "Configuration");
                return Directory.Exists(config) && Directory.GetFiles(config, "Config*.xml").Length > 0;
            }
        }

        /// <summary>
        /// The library "vMac-M Backups" with the backup folder in it: File History backs up every
        /// library, and Explorer shows it under Libraries.
        /// </summary>
        public static void EnsureLibrary(string root)
        {
            Directory.CreateDirectory(root);
            string libraries = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Libraries");
            Directory.CreateDirectory(libraries);
            string file = Path.Combine(libraries, LibraryName + ".library-ms");
            if (File.Exists(file) && File.ReadAllText(file).IndexOf(root, StringComparison.OrdinalIgnoreCase) >= 0)
                return;
            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n" +
                "<libraryDescription xmlns=\"http://schemas.microsoft.com/windows/2009/library\">\r\n" +
                "  <name>" + LibraryName + "</name>\r\n" +
                "  <version>1</version>\r\n" +
                "  <isLibraryPinned>true</isLibraryPinned>\r\n" +
                "  <iconReference>imageres.dll,-1002</iconReference>\r\n" +
                "  <searchConnectorDescriptionList>\r\n" +
                "    <searchConnectorDescription>\r\n" +
                "      <isDefaultSaveLocation>true</isDefaultSaveLocation>\r\n" +
                "      <isSupported>false</isSupported>\r\n" +
                "      <simpleLocation>\r\n" +
                "        <url>" + System.Security.SecurityElement.Escape(root) + "</url>\r\n" +
                "      </simpleLocation>\r\n" +
                "    </searchConnectorDescription>\r\n" +
                "  </searchConnectorDescriptionList>\r\n" +
                "</libraryDescription>\r\n";
            File.WriteAllText(file, xml, new UTF8Encoding(false));
            Log.Info($"library {LibraryName} holds {root}");
        }

        /// <summary>Tells File History to back up now, where it is on.</summary>
        public static bool RunFileHistory()
        {
            string fh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "FhManagew.exe");
            if (!File.Exists(fh) || !FileHistoryOn)
                return false;
            LoneProcess.Start(fh, new[] { "-backupnow" }, Path.GetDirectoryName(fh)).Dispose();
            return true;
        }

        /// <summary>Whether a backup of the VM runs now, in any program of vMac-M.</summary>
        public static bool IsRunning(Vm vm) => DiskWork.IsRunning(vm, DiskWork.Backup);

        /// <summary>Brings the VM's copy in the backup folder up to date.</summary>
        public static string Backup(Vm vm, Action<string, double> progress = null, CancellationToken cancel = default) =>
            // While it runs, the VM does not start: its disk must stay as it is.
            DiskWork.Run(vm, DiskWork.Backup, $"A backup of {vm.DisplayName} runs already.", () => BackupNow(vm, progress, cancel));

        static string BackupNow(Vm vm, Action<string, double> progress, CancellationToken cancel)
        {
            if (vm.IsRunning)
                throw new VMacException($"Shut {vm.DisplayName} down first: a backup of a running Mac would not be whole.");
            string root = Root;
            EnsureLibrary(root);
            string dir = FolderOf(vm);
            string files = Path.Combine(dir, "files");
            string chunks = Path.Combine(dir, "disk");
            Directory.CreateDirectory(files);
            Directory.CreateDirectory(chunks);
            File.WriteAllText(Path.Combine(dir, "README.txt"),
                "A backup of the VM " + vm.DisplayName + " that vMac-M keeps for Windows' File History.\r\n" +
                "To make a VM of it again: vmacmctl restore \"" + dir + "\"\r\n" +
                "or in vMac-M's Control Center: File > Restore from a backup.\r\n", Encoding.UTF8);

            // The small files, as they are
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string f in Directory.GetFiles(Paths.Long(vm.Dir)))
            {
                string n = Path.GetFileName(f);
                if (n.EndsWith(".sock", StringComparison.OrdinalIgnoreCase) || n == "qemu.pid" || Vm.IsCodeFile(n) ||
                    string.Equals(Path.GetFullPath(Paths.Short(f)), Path.GetFullPath(vm.DiskFile), StringComparison.OrdinalIgnoreCase))
                    continue;
                string target = Path.Combine(files, n);
                keep.Add(n);
                if (!File.Exists(Paths.Long(target)) || !SameFile(f, Paths.Long(target)))
                    File.Copy(f, Paths.Long(target), true);
            }
            foreach (string f in Directory.GetFiles(Paths.Long(files)))
                if (!keep.Contains(Path.GetFileName(f)))
                    File.Delete(f);

            // The disk: a qcow2 one and what it reads through become one raw image first.
            string source = vm.DiskFile;
            string flat = null;
            if (Images.IsQcow2(source))
            {
                flat = Path.Combine(Paths.Data, "backup-" + vm.Name + ".img");
                if (File.Exists(flat))
                    File.Delete(flat);
                Images.Convert(source, flat, "raw", false, p => progress?.Invoke("Reading the disk", p * 0.3));
                source = flat;
            }
            try
            {
                WriteChunks(vm, source, chunks, progress, flat != null ? 30 : 0, cancel);
            }
            finally
            {
                if (flat != null && File.Exists(flat))
                    File.Delete(flat);
            }
            vm.Reload();
            vm.Settings.LastBackup = DateTime.Now.ToString("s", CultureInfo.InvariantCulture);
            vm.Save();
            bool fh = RunFileHistory();
            Log.Info($"{vm.Name}: backup in {dir}{(fh ? ", File History runs" : ", File History is off")}");
            return dir;
        }

        static bool SameFile(string a, string b)
        {
            var fa = new FileInfo(a);
            var fb = new FileInfo(b);
            return fa.Length == fb.Length && fa.LastWriteTimeUtc == fb.LastWriteTimeUtc;
        }

        static void WriteChunks(Vm vm, string disk, string dir, Action<string, double> progress, double start, CancellationToken cancel)
        {
            string manifestFile = Path.Combine(dir, "manifest.json");
            var old = File.Exists(manifestFile) ? Json.Load<BackupManifest>(manifestFile) : new BackupManifest();
            var manifest = new BackupManifest
            {
                Name = vm.Name,
                DisplayName = vm.DisplayName,
                Saved = DateTime.Now.ToString("s", CultureInfo.InvariantCulture),
                ChunkSize = ChunkSize,
            };
            using (var f = new FileStream(Paths.Long(disk), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
            {
                manifest.Size = f.Length;
                long count = (f.Length + ChunkSize - 1) / ChunkSize;
                // Pieces with data: the drive knows where a sparse disk holds none.
                var ranges = Images.AllocatedRanges(f.SafeFileHandle, f.Length);
                var withData = new SortedSet<long>();
                foreach (var r in ranges)
                    for (long i = r.Offset / ChunkSize; i <= (r.Offset + r.Length - 1) / ChunkSize && i < count; i++)
                        withData.Add(i);
                var results = new ConcurrentDictionary<long, string>();
                // Up to 8 pieces at once: 512 MB of memory at most.
                using (var slots = new SemaphoreSlim(Math.Max(1, Math.Min(8, Environment.ProcessorCount - 1))))
                {
                    var tasks = new List<Task>();
                    long done = 0;
                    foreach (long index in withData)
                    {
                        cancel.ThrowIfCancellationRequested();
                        var buf = new byte[(int)Math.Min(ChunkSize, f.Length - index * ChunkSize)];
                        f.Position = index * ChunkSize;
                        int got = 0;
                        while (got < buf.Length)
                        {
                            int n = f.Read(buf, got, buf.Length - got);
                            if (n <= 0)
                                break;
                            got += n;
                        }
                        slots.Wait(cancel);
                        long i = index;
                        tasks.Add(Task.Run(() =>
                        {
                            try
                            {
                                string hash = StoreChunk(dir, i, buf, old);
                                if (hash != null)
                                    results[i] = hash;
                            }
                            finally
                            {
                                slots.Release();
                                long d = Interlocked.Increment(ref done);
                                progress?.Invoke("Saving the disk", start + (100 - start) * d / Math.Max(1, withData.Count));
                            }
                        }, cancel));
                    }
                    Task.WaitAll(tasks.ToArray());
                }
                foreach (var kv in results)
                    manifest.Chunks[kv.Key.ToString("x8")] = kv.Value;
            }
            // Pieces that hold zeros now, or lie past the end
            foreach (string file in Directory.GetFiles(dir, "*.gz"))
                if (!manifest.Chunks.ContainsKey(Path.GetFileNameWithoutExtension(file)))
                    File.Delete(file);
            Json.Save(manifestFile, manifest);
        }

        /// <summary>Writes a piece where its data changed: its hash, or null for zeros.</summary>
        static string StoreChunk(string dir, long index, byte[] data, BackupManifest old)
        {
            if (Images.AllZero(data, data.Length))
                return null;
            string name = index.ToString("x8");
            string hash;
            using (var sha = SHA256.Create())
                hash = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
            string file = Path.Combine(dir, name + ".gz");
            if (old.Chunks.TryGetValue(name, out string was) && was == hash && File.Exists(file))
                return hash; // unchanged: File History has it
            string tmp = file + ".tmp";
            using (var o = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            using (var gz = new GZipStream(o, CompressionLevel.Fastest))
                gz.Write(data, 0, data.Length);
            if (File.Exists(file))
                File.Delete(file);
            File.Move(tmp, file);
            return hash;
        }

        /// <summary>Makes a VM of a backup folder, such as one File History gave back.</summary>
        public static Vm Restore(string backupDir, string displayName = null, Action<string, double> progress = null)
        {
            string files = Path.Combine(backupDir, "files");
            string chunks = Path.Combine(backupDir, "disk");
            string manifestFile = Path.Combine(chunks, "manifest.json");
            if (!File.Exists(manifestFile) || !File.Exists(Path.Combine(files, "vm.toml")))
                throw new VMacException($"{backupDir} is no backup of vMac-M's: it lacks disk\\manifest.json or files\\vm.toml.");
            var manifest = Json.Load<BackupManifest>(manifestFile);
            string display = string.IsNullOrWhiteSpace(displayName) ? manifest.DisplayName ?? manifest.Name : displayName;
            string name = Vm.NewName(Vm.Find(manifest.Name) == null && Archives.Find(manifest.Name) == null && displayName == null ? manifest.Name : display);
            string dir = Path.Combine(Paths.Vms, name);
            long free = Native.FreeSpace(Paths.Data);
            long need = manifest.Chunks.Count * (long)manifest.ChunkSize;
            if (free >= 0 && free < need)
                throw new VMacException($"The VM needs up to {need >> 30} GB, and the drive has {free >> 30} GB free.");
            Directory.CreateDirectory(dir);
            try
            {
                // vm.toml comes last: until the disk is whole, the folder is no VM that starts, nor an installation to go on with.
                foreach (string f in Directory.GetFiles(Paths.Long(files)))
                {
                    string n = Path.GetFileName(f);
                    if (n != "vm.toml" && n != "ready.txt")
                        File.Copy(f, Paths.Long(Path.Combine(dir, n)));
                }
                string disk = Path.Combine(dir, "disk.img");
                using (var o = new FileStream(Paths.Long(disk), FileMode.CreateNew, FileAccess.ReadWrite))
                {
                    Native.DeviceIoControl(o.SafeFileHandle, Native.FSCTL_SET_SPARSE, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
                    o.SetLength(manifest.Size);
                    int n = 0;
                    var buf = new byte[manifest.ChunkSize];
                    foreach (var kv in manifest.Chunks.OrderBy(k => k.Key, StringComparer.Ordinal))
                    {
                        long index = long.Parse(kv.Key, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                        string file = Path.Combine(chunks, kv.Key + ".gz");
                        if (!File.Exists(file))
                            throw new VMacException($"The backup lacks {file}: File History may not have given it back.");
                        int got = 0;
                        using (var gz = new GZipStream(File.OpenRead(file), CompressionMode.Decompress))
                            while (got < buf.Length)
                            {
                                int r = gz.Read(buf, got, buf.Length - got);
                                if (r <= 0)
                                    break;
                                got += r;
                            }
                        string hash;
                        using (var sha = SHA256.Create())
                            hash = BitConverter.ToString(sha.ComputeHash(buf, 0, got)).Replace("-", "").ToLowerInvariant();
                        if (hash != kv.Value)
                            throw new VMacException($"{file} is damaged: its data is not what the backup saved.");
                        o.Position = index * manifest.ChunkSize;
                        o.Write(buf, 0, got);
                        progress?.Invoke("Restoring the disk", 100.0 * ++n / manifest.Chunks.Count);
                    }
                    o.Flush(true);
                }
                var settings = Json.Load<VmSettings>(Path.Combine(dir, "vmac.json"));
                settings.DisplayName = display;
                Json.Save(Path.Combine(dir, "vmac.json"), settings);
                File.WriteAllText(Path.Combine(dir, "ready.txt"), "Restored from a backup.");
                TomlDocument toml = TomlDocument.Load(Path.Combine(files, "vm.toml"));
                toml.Set("", "name", name);
                toml.Set("", "disk", "disk.img");
                toml.Set("", "disk_format", "raw");
                toml.Save(Path.Combine(dir, "vm.toml"));
            }
            catch
            {
                Clones.TryDeleteFolder(dir);
                throw;
            }
            Reims.UpdateVmList();
            Log.Info($"{name}: restored from {backupDir}");
            return Vm.Open(dir);
        }
    }

    /// <summary>vMac-M's settings that are not a VM's: data\vmac-m.json.</summary>
    public sealed class GlobalSettings
    {
        public string BackupFolder { get; set; }
        public bool StartWithWindows { get; set; }
        public bool CoherenceMenuBar { get; set; } = true;
        /// <summary>
        /// Coherence shows macOS's menu bar all the time, also while no window of macOS is in front or open:
        /// Finder's menus, the Apple menu and Spotlight stay in reach. Windows keeps its own windows below it.
        /// </summary>
        public bool CoherenceMenuBarAlways { get; set; }
        public string ControlCenterView { get; set; } = "tiles";
        /// <summary>Visual Studio's extension and Xcode in the VMs (DeveloperTools); null until decided.</summary>
        public bool? DeveloperTools { get; set; }
        /// <summary>vMac-M installed usbipd-win, and turned off the rule of Windows' firewall that lets the local network reach it.</summary>
        public bool UsbipdByVMacM { get; set; }
        /// <summary>Setup asked for administrator rights once to remove what the first iPhone connection left in Windows (OldIphoneTool).</summary>
        public bool OldIphoneToolAsked { get; set; }
        /// <summary>
        /// The Windows account ("S-1-...") that vMac-M gave the right to lock pages in memory (LargePages). A session
        /// that began before does not hold the right yet, and Windows tells only administrators who has it.
        /// </summary>
        public string LargePagesGivenTo { get; set; }
    }
}
