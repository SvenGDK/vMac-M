// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace VMacMSetup
{
    /// <summary>
    /// The folders of an installation: vMac-M's folder (the root, with Install.cmd and dist) and the data
    /// folder with the programs and the VMs, which is data in the root or the folder data.txt names.
    /// </summary>
    sealed class Folders
    {
        public readonly string Root, Data;

        public Folders(string root, string data)
        {
            Root = Words.Trim(root);
            Data = Words.Trim(data);
        }

        public string Programs => Path.Combine(Data, "programs");
        public string Bin => Path.Combine(Data, "bin");
        public string Vms => Path.Combine(Data, "vms");
        public string Installers => Path.Combine(Data, "installers");
        public string Dist => Path.Combine(Root, "dist");
        public string Pointer => Path.Combine(Root, "data.txt");
        public string AppExe => Path.Combine(Bin, "vMac-M.exe");
        public string SetupExe => Path.Combine(Root, "Setup.exe");
        public string Guide => Path.Combine(Root, "docs", "GUIDE.md");

        /// <summary>Setup changed nothing in Windows for this installation, and keeps it so at each update and at its removal.</summary>
        public string PortableMarker => Path.Combine(Data, "portable.txt");
        /// <summary>The files Setup unpacked into the root from the single download: its removal deletes these, and no others.</summary>
        public string FileList => Path.Combine(Root, FileListName);
        public const string FileListName = "setup-files.txt";
        /// <summary>The VM a run of Setup was to install, with its hardware, until it is ready: the next run goes on with it.</summary>
        public string Answers => Path.Combine(Data, "setup.txt");

        /// <summary>vMac-M's tools are unpacked: Setup updates this installation.</summary>
        public bool Installed => File.Exists(Path.Combine(Bin, "version.txt"));
        public bool Portable => File.Exists(PortableMarker);
        public bool MadeBySetup => File.Exists(FileList);

        /// <summary>What vMac-M keeps in a data folder that is a VM or a download of macOS: the removal leaves these unless asked.</summary>
        public static readonly string[] VmFolders = { "vms", "templates", "bases", "archives", "installers" };

        /// <summary>What else vMac-M and Setup put into a data folder: the programs and what they keep to work.</summary>
        public static readonly string[] ProgramNames =
        {
            "programs", "programs.new", "programs.old", "bin", "bin.new", "bin.old", "ambrosia", "config", "cache", "logs", "run",
            "downloads", "media", "usb", "iphone", "projects", "graphics-test", "root.txt", "setup.txt",
        };

        /// <summary>vMac-M's settings on this PC.</summary>
        public const string SettingsName = "vmac-m.json";

        /// <summary>
        /// What stays in a data folder as long as VMs do, and goes with the last of them: vMac-M's settings, which a
        /// later installation in the same folder reads, and the mark of a portable installation.
        /// </summary>
        public static readonly string[] KeptWithVms = { SettingsName, SettingsName + ".tmp", "portable.txt" };

        /// <summary>Every name of a data folder that is vMac-M's.</summary>
        public static readonly HashSet<string> DataNames = new HashSet<string>(
            VmFolders.Concat(ProgramNames).Concat(KeptWithVms), StringComparer.OrdinalIgnoreCase);

        /// <summary>Whether a folder is vMac-M's: it holds Install.cmd and the script it runs.</summary>
        public static bool IsRoot(string folder) =>
            !string.IsNullOrEmpty(folder) && File.Exists(Path.Combine(folder, "Install.cmd")) &&
            File.Exists(Path.Combine(folder, "scripts", "install.ps1"));

        /// <summary>The data folder of a root, as scripts\common.ps1 finds it.</summary>
        public static string DataOf(string root)
        {
            string pointer = Path.Combine(root, "data.txt");
            if (File.Exists(pointer))
            {
                string named = File.ReadAllText(pointer).Trim();
                if (named.Length > 0)
                    return Words.Trim(named);
            }
            return Path.Combine(root, "data");
        }

        public static Folders Of(string root) => new Folders(root, DataOf(root));

        /// <summary>
        /// Whether the place of the data folder is settled, as install.ps1 holds it: data.txt names it, or data
        /// in the root has an installation in it. A data folder with a log alone decides nothing.
        /// </summary>
        public static bool Decided(string root)
        {
            string data = Path.Combine(root, "data");
            return File.Exists(Path.Combine(root, "data.txt")) || Directory.Exists(Path.Combine(data, "programs")) ||
                   Directory.Exists(Path.Combine(data, "bin")) || Directory.Exists(Path.Combine(data, "vms"));
        }

        /// <summary>The VMs of the data folder by their folder names; with @ready, whether each one's installation finished.</summary>
        public List<KeyValuePair<string, bool>> VmNames()
        {
            var list = new List<KeyValuePair<string, bool>>();
            if (!Directory.Exists(Vms))
                return list;
            foreach (string dir in Directory.GetDirectories(Vms).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                list.Add(new KeyValuePair<string, bool>(Path.GetFileName(dir), File.Exists(Path.Combine(dir, "ready.txt"))));
            return list;
        }

        public VmFound FindVm(string name)
        {
            string dir = Path.Combine(Vms, name);
            return File.Exists(Path.Combine(dir, "ready.txt")) ? VmFound.Ready :
                File.Exists(Path.Combine(dir, "vm.toml")) ? VmFound.Unfinished : VmFound.None;
        }

        /// <summary>Whether macOS is downloaded already: the IPSW file vMac-M's tools would fetch lies in the installers folder.</summary>
        public bool Downloaded => MacosFacts.FileName != null && File.Exists(Path.Combine(Installers, MacosFacts.FileName));

        /// <summary>The bytes of the unfinished download of macOS; 0 where there is none.</summary>
        public long DownloadedPart
        {
            get
            {
                if (MacosFacts.FileName == null)
                    return 0;
                var part = new FileInfo(Path.Combine(Installers, MacosFacts.FileName + ".part"));
                return part.Exists ? part.Length : 0;
            }
        }

        /// <summary>
        /// Writes reims-ctl's list of where the VMs are anew, as Update-VmList of scripts\common.ps1 does:
        /// the folder may have been moved.
        /// </summary>
        public void UpdateVmList()
        {
            string config = Path.Combine(Data, "config");
            Directory.CreateDirectory(config);
            Directory.CreateDirectory(Vms);
            var blocks = Directory.GetDirectories(Vms).OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                .Where(d => File.Exists(Path.Combine(d, "vm.toml")))
                .Select(d => "[[vm]]\nname = \"" + Path.GetFileName(d) + "\"\ndir = \"" + d.Replace("\\", "\\\\") + "\"\n");
            File.WriteAllText(Path.Combine(config, "vms.toml"), string.Join("\n", blocks));
        }
    }

    enum VmFound { None, Unfinished, Ready }

    /// <summary>Where Setup runs from: beside vMac-M's files, or as the single download that brings them.</summary>
    sealed class Origin
    {
        /// <summary>This program's file.</summary>
        public string Exe;
        /// <summary>vMac-M's folder, where Setup.exe lies in it; null for the single download.</summary>
        public string Root;
        /// <summary>vMac-M's files at the end of this program's file, for the single download; else null.</summary>
        public Payload Payload;

        public static Origin Find()
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            string folder = Path.GetDirectoryName(exe);
            var o = new Origin { Exe = exe };
            if (Folders.IsRoot(folder))
                o.Root = Words.Trim(folder);
            else
                o.Payload = Payload.Find(exe);
            return o;
        }

        public const string Lost = "Setup.exe belongs into vMac-M's folder, beside Install.cmd and the dist folder. " +
                                   "Download vMac-M again, or take vMac-M-Setup.exe, which brings its files with it.";

        /// <summary>The LICENSE file's text, from the root or from the single download.</summary>
        public string License(string root)
        {
            try
            {
                string file = Path.Combine(root ?? "", "LICENSE");
                if (!string.IsNullOrEmpty(root) && File.Exists(file))
                    return File.ReadAllText(file, Encoding.UTF8);
                return Payload?.ReadText("LICENSE");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// The VM a run of Setup installs and its hardware, kept in the data folder until the VM is ready. A run that
    /// was stopped goes on with the same answers: the wizard of an update has no page that asks for them.
    /// </summary>
    static class Answers
    {
        public static void Save(Folders site, Choices c)
        {
            var lines = new List<string>
            {
                "name=" + c.Name,
                "ipsw=" + (c.Ipsw ?? ""),
                "cpus=" + c.Cpus.ToString(CultureInfo.InvariantCulture),
                "memory=" + c.MemoryGiB.ToString(CultureInfo.InvariantCulture),
                "disk=" + c.DiskGiB.ToString(CultureInfo.InvariantCulture),
                "window=" + (c.Resolution ?? ""),
                "shortcuts=" + (c.Shortcuts ? "1" : "0"),
                "start=" + (c.StartMacos ? "1" : "0"),
            };
            File.WriteAllLines(site.Answers, lines);
        }

        /// <summary>Puts the answers of a stopped run into @c; false where there are none.</summary>
        public static bool Load(Folders site, Choices c)
        {
            if (!File.Exists(site.Answers))
                return false;
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in File.ReadAllLines(site.Answers))
            {
                int eq = line.IndexOf('=');
                if (eq > 0)
                    values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
            if (!values.TryGetValue("name", out string name) || !Regex.IsMatch(name, Arguments.NamePattern))
                return false;
            c.Name = name;
            c.Ipsw = values.TryGetValue("ipsw", out string ipsw) && ipsw.Length > 0 ? ipsw : null;
            c.Cpus = Int(values, "cpus");
            c.MemoryGiB = Int(values, "memory");
            c.DiskGiB = Int(values, "disk");
            c.Resolution = values.TryGetValue("window", out string window) && Regex.IsMatch(window, Arguments.WindowPattern) ? window : null;
            c.Shortcuts = !values.TryGetValue("shortcuts", out string s) || s != "0";
            c.StartMacos = !values.TryGetValue("start", out string t) || t != "0";
            return true;
        }

        public static void Delete(Folders site)
        {
            if (File.Exists(site.Answers))
                File.Delete(site.Answers);
        }

        static int Int(Dictionary<string, string> values, string key) =>
            values.TryGetValue(key, out string v) && int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;
    }
}
