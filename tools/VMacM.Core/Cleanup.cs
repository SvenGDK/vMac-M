// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace VMacM
{
    /// <summary>Something disk cleanup can delete, and the room it takes.</summary>
    public sealed class CleanupItem
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
        /// <summary>Bytes; -1 where macOS does not tell.</summary>
        public long Bytes { get; set; }
        /// <summary>Deleted unless the person says otherwise: nothing in it is theirs.</summary>
        public bool Recommended { get; set; }
    }

    /// <summary>
    /// Disk cleanup: what vMac-M leaves on Windows (disk layers to merge, bases nothing uses, rollback
    /// leftovers, old logs, downloads), and caches, logs and build data in macOS. What macOS deletes, Windows
    /// gets back too: macOS tells the virtual disk which blocks are free, and the disk's file
    /// shrinks.
    /// </summary>
    public static class Cleanup
    {
        // ------------------------------------------------------------- Windows

        public static List<CleanupItem> MeasureHost()
        {
            var items = new List<CleanupItem>();
            // What merging gives back shows only afterwards: the VM's own disk holds new data as well as data
            // that replaces the base's.
            var mergeable = Images.Mergeable();
            items.Add(new CleanupItem
            {
                Id = "layers", Title = "Disk layers no snapshot or clone needs", Recommended = true,
                Detail = (mergeable.Count == 0 ? "Merged" : string.Join(", ", mergeable.Select(v => v.DisplayName)) + ": merged") +
                    " into the VM's disk, which then shrinks where macOS frees room",
                Bytes = mergeable.Count == 0 ? 0 : -1,
            });
            var bases = Images.UnusedBases();
            items.Add(new CleanupItem
            {
                Id = "bases", Title = "Disk bases no VM uses any longer", Recommended = true,
                Detail = "What deleted linked clones and snapshots read through", Bytes = bases.Sum(Images.BaseBytes),
            });
            items.Add(new CleanupItem
            {
                Id = "rollback", Title = "What VMs in rollback mode wrote", Recommended = true,
                Detail = "Left where such a VM was cut off", Bytes = RollbackFiles().Sum(Size),
            });
            List<Vm> leftovers = JobLeftovers();
            items.Add(new CleanupItem
            {
                Id = "jobs", Title = "What jobs left behind", Recommended = true,
                Detail = (leftovers.Count == 0 ? "VMs" : string.Join(", ", leftovers.Select(v => v.Name)) + ": VMs") +
                         " of jobs whose program ended before it deleted them, and logs, artifacts and results of the control plane's jobs from over 30 days ago",
                Bytes = leftovers.Sum(FolderSize) + OldJobLogs().Sum(Size) + OldJobFolders().Sum(d => FilesIn(d).Sum(Size)),
            });
            items.Add(new CleanupItem
            {
                Id = "logs", Title = "Old logs", Recommended = true,
                Detail = "Earlier logs of QEMU and of each VM's serial console", Bytes = OldLogs().Sum(Size),
            });
            items.Add(new CleanupItem
            {
                Id = "partial", Title = "Unfinished downloads", Recommended = false,
                Detail = "A download goes on from here when it starts again", Bytes = PartialDownloads().Sum(Size),
            });
            items.Add(new CleanupItem
            {
                Id = "installers", Title = "Downloaded macOS installers", Recommended = false,
                Detail = "A new installation of macOS downloads them again", Bytes = Installers().Sum(Size),
            });
            items.Add(new CleanupItem
            {
                Id = "cache", Title = "Graphics caches", Recommended = false,
                Detail = "macOS's shaders as the graphics driver compiled them: each is compiled again at its next use", Bytes = CacheFiles().Sum(Size),
            });
            items.Add(new CleanupItem
            {
                Id = "code", Title = "Translated code", Recommended = false,
                Detail = "What QEMU translated of macOS's programs, kept for VMs that are off and for jobs: translated again as they next run, so each program's first run takes longer once",
                Bytes = Vm.All(true).Where(v => !v.IsRunning).Sum(v => v.CodeBytes()) + SharedCode().Sum(Size),
            });
            return items;
        }

        /// <summary>Deletes what the items name, or merges it; the bytes this freed.</summary>
        public static long CleanHost(IEnumerable<string> ids, Action<string, double> progress = null)
        {
            long freed = 0;
            foreach (string id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                switch (id.ToLowerInvariant())
                {
                    case "layers":
                        foreach (Vm vm in Images.Mergeable())
                        {
                            try
                            {
                                Images.MergeLayers(vm, progress, out long merged);
                                freed += merged;
                            }
                            catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
                            {
                                Log.Warn($"{vm.Name}: its disk did not merge: {e.Message}");
                            }
                        }
                        break;
                    case "bases":
                        freed += Images.RemoveUnusedBases();
                        break;
                    case "rollback":
                        freed += Delete(RollbackFiles());
                        break;
                    case "jobs":
                        foreach (Vm vm in JobLeftovers())
                        {
                            long size = FolderSize(vm);
                            try
                            {
                                Jobs.Destroy(vm);
                                freed += size;
                            }
                            catch (VMacException e)
                            {
                                Log.Warn(e.Message);
                            }
                        }
                        freed += Delete(OldJobLogs());
                        foreach (string folder in OldJobFolders().ToList())
                        {
                            freed += Delete(FilesIn(folder));
                            try
                            {
                                Directory.Delete(Paths.Long(folder), true);
                            }
                            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                            {
                                Log.Warn($"{folder}: {e.Message}");
                            }
                        }
                        break;
                    case "logs":
                        freed += Delete(OldLogs());
                        break;
                    case "partial":
                        freed += Delete(PartialDownloads());
                        break;
                    case "installers":
                        freed += Delete(Installers());
                        break;
                    case "cache":
                        freed += Delete(CacheFiles());
                        break;
                    case "code":
                        // A VM that runs has its file open, and goes on with it.
                        foreach (Vm vm in Vm.All(true).Where(v => !v.IsRunning))
                            freed += vm.DeleteCode();
                        if (SharedCode().Any())
                            freed += Vm.DeleteSharedCode();
                        break;
                    default:
                        throw new VMacException($"Disk cleanup has nothing named {id}.");
                }
            }
            // Sockets of VMs that stopped: they take no room, but QEMU wants them gone.
            string run = Path.Combine(Paths.Data, "run");
            if (Directory.Exists(run))
                foreach (string f in Directory.GetFiles(run, "*.sock"))
                    if (DateTime.Now - File.GetLastWriteTime(f) > TimeSpan.FromDays(1))
                        Delete(new[] { f });
            Log.Info($"disk cleanup on Windows freed {freed / 1_000_000} MB");
            return freed;
        }

        /// <summary>The VMs of jobs that were cut off, and the VMs that stood by and stopped or were never ready.</summary>
        static List<Vm> JobLeftovers()
        {
            try
            {
                return Jobs.Leftovers().Concat(Standby.Broken()).ToList();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is VMacException)
            {
                return new List<Vm>();
            }
        }

        static long FolderSize(Vm vm)
        {
            try
            {
                return Directory.GetFiles(Paths.Long(vm.Dir), "*", SearchOption.AllDirectories).Sum(f => Size(Paths.Short(f)));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return 0;
            }
        }

        static IEnumerable<string> OldJobLogs()
        {
            string dir = Path.Combine(Paths.Logs, "jobs");
            if (!Directory.Exists(dir))
                yield break;
            foreach (string f in Directory.GetFiles(dir))
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TimeSpan.FromDays(30))
                    yield return f;
        }

        /// <summary>The folders the control plane kept jobs' artifacts and results in, where nothing in them changed for 30 days.</summary>
        static IEnumerable<string> OldJobFolders()
        {
            string dir = ControlPlane.JobsFolder;
            if (!Directory.Exists(dir))
                yield break;
            foreach (string d in Directory.GetDirectories(dir))
            {
                DateTime newest = Directory.GetLastWriteTimeUtc(d);
                foreach (string f in FilesIn(d))
                {
                    DateTime t = File.GetLastWriteTimeUtc(f);
                    if (t > newest)
                        newest = t;
                }
                if (DateTime.UtcNow - newest > TimeSpan.FromDays(30))
                    yield return d;
            }
        }

        static IEnumerable<string> FilesIn(string folder)
        {
            try
            {
                return Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return new string[0];
            }
        }

        static long Size(string f)
        {
            long allocated = Native.AllocatedSize(f);
            return allocated >= 0 ? allocated : new FileInfo(f).Length;
        }

        static long Delete(IEnumerable<string> files)
        {
            long freed = 0;
            foreach (string f in files)
            {
                try
                {
                    long size = Size(f);
                    File.SetAttributes(Paths.Long(f), FileAttributes.Normal);
                    File.Delete(Paths.Long(f));
                    freed += size;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Log.Warn($"{f}: {e.Message}");
                }
            }
            return freed;
        }

        static IEnumerable<Vm> StoppedVms() => Vm.All(true).Where(v => !v.IsRunning);

        static IEnumerable<string> RollbackFiles()
        {
            foreach (Vm vm in StoppedVms())
            {
                string dir = VmControl.RollbackFolder(vm);
                if (Directory.Exists(dir))
                    foreach (string f in Directory.GetFiles(dir, "vl.*"))
                        yield return f;
            }
        }

        static IEnumerable<string> OldLogs()
        {
            foreach (Vm vm in Vm.All(true).Concat(Vm.Templates()))
            {
                string dir = Path.Combine(vm.Dir, "logs");
                if (!Directory.Exists(dir))
                    continue;
                // reims-ctl keeps the logs of the last starts as NAME.1.log to NAME.4.log: closed files, of
                // running VMs too, whose logs of this start are NAME.log.
                foreach (string f in Directory.GetFiles(dir, "*.log"))
                {
                    string[] parts = Path.GetFileNameWithoutExtension(f).Split('.');
                    if (parts.Length == 2 && int.TryParse(parts[1], out _))
                        yield return f;
                }
            }
            string old = Path.Combine(Paths.Logs, "vmac-m.1.log");
            if (File.Exists(old))
                yield return old;
        }

        static IEnumerable<string> PartialDownloads()
        {
            foreach (string dir in new[] { Paths.Installers, Paths.Downloads, Media.ToolsFolder })
                if (Directory.Exists(dir))
                    foreach (string f in Directory.GetFiles(dir, "*.part", SearchOption.AllDirectories))
                        yield return f;
        }

        static IEnumerable<string> Installers()
        {
            if (Directory.Exists(Paths.Installers))
                foreach (string f in Directory.GetFiles(Paths.Installers))
                    if (!f.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                        yield return f;
        }

        /// <summary>The translated code that jobs share, while no VM of a job runs: such a VM has one of the files open.</summary>
        static IEnumerable<string> SharedCode() =>
            Vm.All(true).Any(v => v.IsRunning && v.Settings.Job != null) ? Enumerable.Empty<string>() : Vm.SharedCodeFiles();

        static IEnumerable<string> CacheFiles()
        {
            // A running VM uses its caches.
            if (Vm.All(true).Any(v => v.IsRunning) || !Directory.Exists(Paths.Cache))
                return Enumerable.Empty<string>();
            return Directory.GetFiles(Paths.Cache, "*", SearchOption.AllDirectories);
        }

        // --------------------------------------------------------------- macOS

        /// <summary>
        /// A shell function for each part: "list ID" prints, one on each line, the paths to delete.
        /// Paths in a user's Library may hold spaces, never new lines.
        /// </summary>
        const string GuestScript = @"
homes() {
  dscl . -list /Users UniqueID | awk '$2 >= 501 {print $1}' | while IFS= read -r u; do
    h=$(dscl . -read ""/Users/$u"" NFSHomeDirectory 2>/dev/null | sed -n 's/^NFSHomeDirectory: //p')
    [ -n ""$h"" ] && [ -d ""$h"" ] && printf '%s\n' ""$h""
  done
}
each() { for p in ""$@""; do [ -e ""$p"" ] || [ -L ""$p"" ] && printf '%s\n' ""$p""; done; }
list() {
  case ""$1"" in
  caches)
    homes | while IFS= read -r h; do each ""$h""/Library/Caches/*; done
    each /Library/Caches/* ;;
  logs)
    homes | while IFS= read -r h; do each ""$h""/Library/Logs/*; done
    each /Library/Logs/* /private/var/log/*.gz /private/var/log/*.bz2 /private/var/log/asl/*.asl ;;
  xcode)
    homes | while IFS= read -r h; do
      each ""$h""/Library/Developer/Xcode/DerivedData/* ""$h""/Library/Developer/CoreSimulator/Caches/*
    done ;;
  trash)
    homes | while IFS= read -r h; do each ""$h""/.Trash/*; done ;;
  esac
}
size() { list ""$1"" | while IFS= read -r p; do du -skx ""$p"" 2>/dev/null; done | awk '{s += $1} END {print s + 0}'; }
snapshots() { tmutil listlocalsnapshots / 2>/dev/null | grep -c 'com.apple.TimeMachine' ; }
free_kb() { df -k / | awk 'NR == 2 {print $4}'; }
";

        static readonly (string id, string title, string detail, bool recommended)[] GuestParts =
        {
            ("caches", "Caches of apps and of macOS", "Apps make them again as they need them", true),
            ("logs", "Logs and crash reports", "Of every user, and of macOS", true),
            ("xcode", "Xcode's build data and simulator caches", "Xcode builds again what it needs", true),
            ("snapshots", "Time Machine's local snapshots", "macOS's backups of hours ago, on its own disk", true),
            ("trash", "The Trash of every user", "Files in it cannot be put back once it is emptied", false),
        };

        public static List<CleanupItem> MeasureGuest(Vm vm)
        {
            var script = new StringBuilder(GuestScript);
            foreach (var part in GuestParts)
                script.Append(part.id == "snapshots" ? "echo \"snapshots $(snapshots)\"\n" : $"echo \"{part.id} $(size {part.id})\"\n");
            var found = new Dictionary<string, long>();
            using (var qga = new QgaClient(vm, 15000))
            {
                string output = qga.MustShell(script.ToString(), "Measuring what macOS can delete", 15 * 60 * 1000);
                foreach (string line in output.Split('\n'))
                {
                    string[] p = line.Trim().Split(' ');
                    if (p.Length == 2 && long.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long n))
                        found[p[0]] = n;
                }
            }
            return GuestParts.Select(part => new CleanupItem
            {
                Id = part.id,
                Title = part.title,
                Detail = part.id == "snapshots" ? $"{(found.TryGetValue("snapshots", out long c) ? c : 0)} snapshots. " + part.detail : part.detail,
                // macOS does not tell what its snapshots take: unknown where there are some, none where there are none.
                Bytes = part.id == "snapshots" ? (found.TryGetValue("snapshots", out long n) && n > 0 ? -1 : 0) :
                    (found.TryGetValue(part.id, out long kb) ? kb * 1024 : 0),
                Recommended = part.recommended,
            }).ToList();
        }

        /// <summary>Deletes what the items name in macOS; the bytes macOS has free after it, more than before.</summary>
        public static long CleanGuest(Vm vm, IEnumerable<string> ids)
        {
            var script = new StringBuilder(GuestScript);
            script.Append("before=$(free_kb)\n");
            foreach (string id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!GuestParts.Any(p => p.id == id))
                    throw new VMacException($"Disk cleanup has nothing named {id} in macOS.");
                if (id == "snapshots")
                    script.Append("tmutil listlocalsnapshotdates / 2>/dev/null | grep -E '^[0-9]{4}-' | while IFS= read -r d; do tmutil deletelocalsnapshots \"$d\" >/dev/null 2>&1; done\n");
                else
                    script.Append($"list {id} | while IFS= read -r p; do rm -rf \"$p\" 2>/dev/null; done\n");
            }
            // APFS frees the blocks in the background; the count settles within seconds.
            script.Append("sync; sleep 3\necho \"freed $(( $(free_kb) - before ))\"\n");
            string output;
            using (var qga = new QgaClient(vm, 15000))
                output = qga.MustShell(script.ToString(), "Deleting what macOS does not need", 30 * 60 * 1000);
            long freedKb = 0;
            foreach (string line in output.Split('\n'))
                if (line.StartsWith("freed ", StringComparison.Ordinal))
                    long.TryParse(line.Substring(6).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out freedKb);
            Log.Info($"{vm.Name}: disk cleanup in macOS freed {freedKb / 1000} MB");
            return Math.Max(0, freedKb) * 1024;
        }
    }
}
