// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace VMacMSetup
{
    enum DriveKind { Unknown, Ssd, Hdd }

    /// <summary>What Setup needs to know of a drive.</summary>
    sealed class DriveFacts
    {
        public char Letter;
        public bool Ready;
        /// <summary>A drive built into this PC or plugged in as a disk, which Windows calls fixed: not a USB stick, a network drive or a disc.</summary>
        public bool Fixed;
        /// <summary>NTFS, ReFS, exFAT ...</summary>
        public string Format = "";
        public long Free, Total;
        public DriveKind Kind;

        public string Name => char.ToUpperInvariant(Letter) + ":";

        /// <summary>"C:  412 GB free of 931 GB, NTFS, SSD"</summary>
        public string Describe()
        {
            string kind = Kind == DriveKind.Ssd ? ", SSD" : Kind == DriveKind.Hdd ? ", hard disk" : "";
            return Ready ? $"{Name}  {Words.Room(Free)} free of {Words.Room(Total)}, {Format}{kind}" : $"{Name}  not ready";
        }
    }

    /// <summary>The drives of a PC. Tests give Setup made-up ones.</summary>
    interface IDrives
    {
        /// <summary>The drive of a letter; null where there is none.</summary>
        DriveFacts Get(char letter);
        /// <summary>The fixed drives that are ready.</summary>
        List<DriveFacts> Fixed();
    }

    /// <summary>The drives of this PC, as Windows describes them now.</summary>
    sealed class PcDrives : IDrives
    {
        readonly Dictionary<char, DriveKind> kinds;

        public PcDrives() => kinds = ReadKinds();

        public DriveFacts Get(char letter)
        {
            letter = char.ToUpperInvariant(letter);
            try
            {
                var d = new DriveInfo(letter + ":\\");
                var f = new DriveFacts { Letter = letter, Ready = d.IsReady, Fixed = d.DriveType == DriveType.Fixed };
                if (d.DriveType == DriveType.NoRootDirectory)
                    return null;
                if (f.Ready)
                {
                    f.Format = d.DriveFormat;
                    f.Free = d.AvailableFreeSpace;
                    f.Total = d.TotalSize;
                }
                f.Kind = kinds.TryGetValue(letter, out DriveKind k) ? k : DriveKind.Unknown;
                return f;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            {
                return null;
            }
        }

        public List<DriveFacts> Fixed()
        {
            var list = new List<DriveFacts>();
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed)
                    continue;
                DriveFacts f = Get(d.Name[0]);
                if (f != null && f.Ready)
                    list.Add(f);
            }
            return list;
        }

        /// <summary>
        /// Whether each drive letter is on an SSD or a hard disk: what Get-Partition and Get-PhysicalDisk
        /// tell install.ps1, asked of the same part of Windows. A drive Windows says nothing about counts as fast, as there.
        /// </summary>
        static Dictionary<char, DriveKind> ReadKinds()
        {
            var kinds = new Dictionary<char, DriveKind>();
            try
            {
                var storage = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
                var media = new Dictionary<string, int>(StringComparer.Ordinal);
                using (var disks = new ManagementObjectSearcher(storage, new ObjectQuery("SELECT DeviceId, MediaType FROM MSFT_PhysicalDisk")))
                    foreach (ManagementBaseObject d in disks.Get())
                        media[Convert.ToString(d["DeviceId"])] = Convert.ToInt32(d["MediaType"] ?? 0);
                using (var partitions = new ManagementObjectSearcher(storage, new ObjectQuery("SELECT DiskNumber, DriveLetter FROM MSFT_Partition")))
                    foreach (ManagementBaseObject p in partitions.Get())
                    {
                        char letter = p["DriveLetter"] == null ? '\0' : Convert.ToChar(p["DriveLetter"]);
                        if (!char.IsLetter(letter))
                            continue;
                        media.TryGetValue(Convert.ToString(p["DiskNumber"]), out int type);
                        kinds[char.ToUpperInvariant(letter)] = type == 3 ? DriveKind.Hdd : type == 4 ? DriveKind.Ssd : DriveKind.Unknown;
                    }
            }
            catch (Exception e) when (e is ManagementException || e is COMException || e is UnauthorizedAccessException || e is InvalidCastException || e is FormatException)
            {
                // Windows does not say: every drive counts as fast.
            }
            return kinds;
        }
    }

    /// <summary>How good a folder is for macOS, with the reason where it cannot be there.</summary>
    sealed class Verdict
    {
        /// <summary>2: on a fast drive. 1: on a hard disk. 0: it cannot be there.</summary>
        public int Score;
        /// <summary>Why it cannot be there, or what speaks against it.</summary>
        public string Reason;
        public DriveFacts Drive;
        public bool Usable => Score > 0;
    }

    /// <summary>A folder Setup proposes for macOS.</summary>
    sealed class Place
    {
        public string Folder;
        public int Score;
    }

    /// <summary>Where macOS can go: the rules of Measure-Folder in scripts\install.ps1, and its choice of the best place.</summary>
    static class Places
    {
        /// <summary>100 GB: the download, the disk of the VM, and a copy of it until macOS has started for the first time.</summary>
        public const long Needed = 100L << 30;
        public const string NoPlace = "macOS needs a drive with NTFS and 100 GB of free space. It gives half of that back once it is set up.";
        public const string SlowPlace = "This PC has no SSD with 100 GB of free space. macOS is slow on a hard disk.";

        /// <summary>The folders of OneDrive on this PC: what is in them goes to the cloud.</summary>
        public static List<string> Clouds() =>
            new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }.Select(Environment.GetEnvironmentVariable)
                .Where(c => !string.IsNullOrEmpty(c)).ToList();

        /// <summary>A folder as Setup keeps it: its full path, without a backslash at its end.</summary>
        public static string Normal(string folder)
        {
            folder = (folder ?? "").Trim().Trim('"').Replace('/', '\\');
            if (!Regex.IsMatch(folder, @"^[A-Za-z]:\\"))
                return folder;
            try
            {
                return Words.Trim(Path.GetFullPath(folder));
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
                return folder;
            }
        }

        /// <summary>Measure-Folder: 2 for a folder on a fast drive, 1 on a slow one, 0 where macOS cannot be, with the reason.</summary>
        public static Verdict Measure(string folder, IDrives drives, IEnumerable<string> clouds)
        {
            var v = new Verdict();
            folder = folder ?? "";
            if (!Regex.IsMatch(folder, @"^[A-Za-z]:\\"))
            {
                v.Reason = "Name a folder with its drive, as in C:\\vMac-M.";
                return v;
            }
            // QEMU needs a plain path.
            if (!Regex.IsMatch(folder, @"^[A-Za-z]:[\x20-\x7e]+$"))
            {
                v.Reason = "QEMU reads plain paths only: the letters A to Z, digits, spaces and common signs. This path has other letters.";
                return v;
            }
            if (folder.Length > 72)
            {
                v.Reason = "The path is too long for QEMU, which takes 72 characters. This one has " + folder.Length + ".";
                return v;
            }
            if (Regex.IsMatch(folder, "[,;%!\"\\[\\]]"))
            {
                v.Reason = "The path has one of the signs , ; % ! \" [ ], which QEMU cannot read.";
                return v;
            }
            foreach (string cloud in clouds ?? new string[0])
                if (!string.IsNullOrEmpty(cloud) && (folder + "\\").StartsWith(cloud + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    v.Reason = "The folder is in OneDrive, which would upload all of macOS.";
                    return v;
                }
            DriveFacts drive = drives.Get(folder[0]);
            v.Drive = drive;
            if (drive == null || !drive.Ready)
            {
                v.Reason = $"This PC has no drive {char.ToUpperInvariant(folder[0])}: that is ready.";
                return v;
            }
            if (!string.Equals(drive.Format, "NTFS", StringComparison.OrdinalIgnoreCase) && !string.Equals(drive.Format, "ReFS", StringComparison.OrdinalIgnoreCase))
            {
                v.Reason = $"Drive {drive.Name} is formatted with {drive.Format}. macOS needs NTFS or ReFS.";
                return v;
            }
            if (drive.Free < Needed)
            {
                v.Reason = $"Drive {drive.Name} has {Words.Room(drive.Free)} free. macOS needs 100 GB while it installs, and gives half of that back once it is set up.";
                return v;
            }
            if (drive.Kind == DriveKind.Hdd)
            {
                v.Score = 1;
                v.Reason = $"Drive {drive.Name} is a hard disk: macOS is slow on it.";
            }
            else
                v.Score = 2;
            return v;
        }

        /// <summary>
        /// A folder someone chose by hand must be new, empty, or a data folder of vMac-M: Setup's removal deletes
        /// what is in it by name, and a folder of other files is no place for a dozen folders of vMac-M.
        /// </summary>
        public static string Foreign(string folder)
        {
            try
            {
                if (!Directory.Exists(folder))
                    return null;
                var names = Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).ToList();
                if (names.Count == 0 || names.Any(n => Folders.DataNames.Contains(n)))
                    return null;
                return "The folder holds other files. Name an empty folder or a new one, such as " + Path.Combine(folder, "vMac-M") + ".";
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return "Windows does not let Setup read this folder: " + e.Message;
            }
        }

        /// <summary>The folders install.ps1 considers, in its order: data in vMac-M's folder, then vMac-M on each fixed drive, the system drive first, then the ones with the most room.</summary>
        public static List<string> Candidates(string root, IDrives drives, string systemDrive)
        {
            var list = new List<string>();
            if (!string.IsNullOrEmpty(root))
                list.Add(Path.Combine(root, "data"));
            char system = string.IsNullOrEmpty(systemDrive) ? 'C' : char.ToUpperInvariant(systemDrive[0]);
            foreach (DriveFacts d in drives.Fixed().OrderBy(d => char.ToUpperInvariant(d.Letter) != system).ThenByDescending(d => d.Free))
                list.Add(d.Name + "\\vMac-M");
            return list;
        }

        /// <summary>The best of the candidates: the first with the highest score. Null where macOS fits nowhere.</summary>
        public static Place Best(string root, IDrives drives, IEnumerable<string> clouds, string systemDrive)
        {
            Place best = null;
            var cloudList = (clouds ?? new string[0]).ToList();
            foreach (string folder in Candidates(root, drives, systemDrive))
            {
                int score = Measure(folder, drives, cloudList).Score;
                if (score > (best?.Score ?? 0))
                    best = new Place { Folder = folder, Score = score };
            }
            return best;
        }

        /// <summary>
        /// Why vMac-M's own files cannot go into a folder, for the single download; null where they can. With
        /// data in it as macOS's folder, the path must stay within what QEMU reads.
        /// </summary>
        public static string RootProblem(string folder, IDrives drives, long bytes, bool look = true)
        {
            if (!Regex.IsMatch(folder ?? "", @"^[A-Za-z]:\\"))
                return "Name a folder with its drive, as in C:\\vMac-M.";
            if (!Regex.IsMatch(folder, @"^[A-Za-z]:[\x20-\x7e]+$"))
                return "The path must be plain: the letters A to Z, digits, spaces and common signs. This one has other letters.";
            if (Regex.IsMatch(folder, "[,;%!\"\\[\\]&^]"))
                return "The path has one of the signs , ; % ! \" [ ] & ^. Name a folder without them.";
            if (folder.Length > 60)
                return "The path is too long: it may have 60 characters. This one has " + folder.Length + ".";
            DriveFacts drive = drives.Get(folder[0]);
            if (drive == null || !drive.Ready)
                return $"This PC has no drive {char.ToUpperInvariant(folder[0])}: that is ready.";
            if (drive.Free < bytes + (64L << 20))
                return $"Drive {drive.Name} has {Words.Bytes(drive.Free)} free. vMac-M's files take {Words.Bytes(bytes)}.";
            if (!look)
                return null;
            try
            {
                if (File.Exists(folder))
                    return "This is a file, not a folder.";
                // A removal that kept the VMs leaves the data folder, or data.txt with its place: vMac-M comes back into such a folder.
                if (Directory.Exists(folder) && !Folders.IsRoot(folder) &&
                    Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).Any(n => !n.Equals("data", StringComparison.OrdinalIgnoreCase) && !n.Equals("data.txt", StringComparison.OrdinalIgnoreCase)))
                    return "The folder holds other files. Name an empty folder or a new one, such as " + Path.Combine(folder, "vMac-M") + ".";
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return "Windows does not let Setup read this folder: " + e.Message;
            }
            return null;
        }
    }
}
