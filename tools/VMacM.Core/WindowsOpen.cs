// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using VMacM.Xcode;

namespace VMacM
{
    /// <summary>
    /// Files of macOS that a program of Windows opens: the app "Open in Windows" in Finder's Open
    /// With, and vmac-open in Terminal. macOS's agent names the files (guest\agent.m, "open in
    /// Windows"). One in a folder Windows shares with the VM opens where it is. Of any other, the
    /// agent makes a copy in the VM's transfer folder, under "windows": that opens here, and the
    /// agent carries back to the file what the program of Windows saves in the copy.
    ///
    /// The agent asks twice. First it names the files: Windows says whether it opens them, and
    /// makes a folder for each copy that has none yet, as macOS's person can write to a folder of
    /// the transfer folder only where Windows made it for them. Then, with the copies there, it
    /// asks again, and the files open.
    ///
    /// macOS asks and Windows does, so Windows opens documents only. A program, a script, a
    /// shortcut or another file whose opening runs something is refused: by Windows' own list of
    /// such types, and by the list here of types that run in programs a PC may have. The copy of
    /// a file that macOS has from the internet carries that mark in Windows too, and Windows'
    /// programs treat it as they treat a download. Nothing opens before the person allowed it for
    /// the VM (VmSettings.OpenInWindows): vMac-M's app asks at the first file.
    /// </summary>
    public static class WindowsOpen
    {
        /// <summary>One file as macOS's agent names it.</summary>
        public sealed class Item
        {
            /// <summary>The file in macOS.</summary>
            public string MacPath = "";
            /// <summary>Its copy below the transfer folder, as "windows/FOLDER/NAME"; empty for a file of a shared folder, and for one that has no copy yet.</summary>
            public string Copy = "";
            public bool Folder;
            /// <summary>The file lies in a folder Windows shares with the VM.</summary>
            public bool Direct;
            /// <summary>macOS has the file from the internet.</summary>
            public bool Downloaded;
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern bool AssocIsDangerous(string assoc);

        /// <summary>Types that run, or mount, or change Windows, beside those Windows itself calls dangerous.</summary>
        static readonly HashSet<string> Runs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".com", ".scr", ".pif", ".bat", ".cmd", ".msi", ".msp", ".mst", ".msix", ".msixbundle", ".appx", ".appxbundle",
            ".appinstaller", ".application", ".appref-ms", ".gadget", ".cpl", ".msc", ".dll", ".ocx", ".sys", ".drv",
            ".lnk", ".url", ".website", ".scf", ".inf", ".reg", ".job", ".diagcab", ".diagpkg", ".settingcontent-ms",
            ".library-ms", ".search-ms", ".searchconnector-ms", ".theme", ".themepack", ".deskthemepack", ".msu",
            ".vbs", ".vbe", ".js", ".jse", ".ws", ".wsf", ".wsc", ".wsh", ".sct", ".hta", ".ps1", ".ps1xml", ".ps2", ".psc1",
            ".psc2", ".psd1", ".psm1", ".pssc", ".cdxml", ".py", ".pyc", ".pyw", ".pyz", ".pyzw", ".rb", ".rbw", ".pl", ".php", ".tcl",
            ".jar", ".jnlp", ".ahk", ".au3", ".xll", ".wll", ".xla", ".xlam", ".ppa", ".ppam",
            ".chm", ".hlp", ".iso", ".img", ".vhd", ".vhdx", ".udl", ".rdp", ".mmc",
        };

        /// <summary>Whether opening a file of this name runs it or what is in it, mounts it, or changes Windows.</summary>
        public static bool RunsWhenOpened(string file)
        {
            string ext = Path.GetExtension(file ?? "");
            if (string.IsNullOrEmpty(ext))
                return false;
            if (Runs.Contains(ext))
                return true;
            try
            {
                return AssocIsDangerous(ext);
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                return false;
            }
        }

        /// <summary>A file's name as macOS has it, for a message.</summary>
        public static string NameOf(string macPath)
        {
            string p = (macPath ?? "").TrimEnd('/');
            int slash = p.LastIndexOf('/');
            return slash >= 0 ? p.Substring(slash + 1) : p;
        }

        /// <summary>A name Windows takes for the copy of a file of macOS: the same, but for what Windows refuses in names.</summary>
        public static string WindowsName(string name)
        {
            var chars = (name ?? "").Select(c => c < ' ' || "\\/:*?\"<>|".IndexOf(c) >= 0 ? '_' : c).ToArray();
            string n = new string(chars).TrimEnd(' ', '.');
            if (n.Length == 0)
                n = "file";
            string stem = n.Split('.')[0].ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" ||
                (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsDigit(stem[3])))
                n = "_" + n;
            return n.Length > 180 ? n.Substring(0, 150) + Path.GetExtension(n) : n;
        }

        static int folders;

        static MacPathMap Map(Vm vm)
        {
            try
            {
                return MacPathMap.For(vm);
            }
            catch (Exception e) when (e is VMacException || e is IOException)
            {
                Log.Warn($"{vm.Name}: open in Windows: {e.Message}");
                return null;
            }
        }

        static string Refusal(string name) =>
            $"{name} is a program, a script or another file that runs when it opens. Windows does not open those for macOS: open it in Windows yourself.";

        /// <summary>
        /// Looks at what macOS asks to open, before anything is copied: throws a VMacException
        /// with the reason, in words for the person in macOS, where Windows does not open one of
        /// the files. Returns the places of the copies that have none yet, as the agent names
        /// them ("windows/FOLDER/NAME"), each in a new folder; the folder's name begins with its
        /// time, by which the agent takes away one that nobody uses any more.
        /// </summary>
        public static List<string> Places(Vm vm, IList<Item> items)
        {
            MacPathMap map = Map(vm);
            foreach (Item item in items)
            {
                string name = NameOf(item.MacPath);
                if (item.Direct)
                {
                    string place = Place(vm, map, item);
                    bool folder = place != null && Directory.Exists(place);
                    if (place == null || !(folder || File.Exists(Paths.Long(place))))
                        throw new VMacException($"Windows does not find {name} in the folders it shares with this Mac.");
                    if (!folder && RunsWhenOpened(place))
                        throw new VMacException(Refusal(name));
                }
                else
                {
                    if (!Transfer.Has(vm))
                        throw new VMacException($"{vm.DisplayName} gives files to Windows from its next start: shut it down and start it again.");
                    if (item.Folder)
                        throw new VMacException($"{name} is a folder Windows does not share with this Mac.");
                    if (RunsWhenOpened(WindowsName(name)))
                        throw new VMacException(Refusal(name));
                }
            }
            var places = new List<string>();
            foreach (Item item in items.Where(i => !i.Direct && string.IsNullOrEmpty(i.Copy)))
            {
                string folder = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" +
                                Interlocked.Increment(ref folders).ToString(System.Globalization.CultureInfo.InvariantCulture);
                Directory.CreateDirectory(Path.Combine(Transfer.Root(vm), "windows", folder));
                places.Add("windows/" + folder + "/" + WindowsName(NameOf(item.MacPath)));
            }
            return places;
        }

        /// <summary>Where Windows has a file macOS names: in a shared folder, or as its copy in the transfer folder; null where it has it nowhere.</summary>
        public static string Place(Vm vm, MacPathMap map, Item item)
        {
            if (!item.Direct)
            {
                if (string.IsNullOrEmpty(item.Copy))
                    return null;
                // Below "windows" of the VM's transfer folder, and nowhere else.
                string root = Path.Combine(Transfer.Root(vm), "windows");
                string rest = item.Copy.Replace('/', '\\');
                if (rest.IndexOfAny(new[] { ':', '*', '?', '"', '<', '>', '|' }) >= 0)
                    return null;
                string full;
                try
                {
                    full = Path.GetFullPath(Path.Combine(Transfer.Root(vm), rest));
                }
                catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
                {
                    return null;
                }
                return full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) ? full : null;
            }
            // A shared folder, or a project folder linked into the VM: macOS has both under /Volumes.
            if (item.MacPath.StartsWith("/Volumes/", StringComparison.Ordinal))
                return map?.ToWindows(item.MacPath);
            return Transfer.ToWindows(vm, item.MacPath);
        }

        /// <summary>
        /// Opens the files in Windows: each with the program Windows has for its type, or, with
        /// @choose, with the one the person picks. Throws a VMacException that says why, in words
        /// for the person in macOS, where one of them does not open; none opens then.
        /// </summary>
        public static void Open(Vm vm, IList<Item> items, bool choose)
        {
            MacPathMap map = Map(vm);
            var places = new List<string>();
            foreach (Item item in items)
            {
                string name = NameOf(item.MacPath);
                string place = Place(vm, map, item);
                bool folder = place != null && Directory.Exists(place);
                if (place == null || !(folder || File.Exists(Paths.Long(place))))
                    throw new VMacException(item.Direct
                        ? $"Windows does not find {name} in the folders it shares with this Mac."
                        : $"The copy of {name} did not reach Windows.");
                if (!folder && RunsWhenOpened(place))
                    throw new VMacException(Refusal(name));
                places.Add(place);
            }
            for (int i = 0; i < places.Count; i++)
            {
                if (!items[i].Direct && items[i].Downloaded)
                    MarkAsDownload(places[i]);
                Start(places[i], choose && !Directory.Exists(places[i]), NameOf(items[i].MacPath));
            }
            // How many, never which: names of the person's files stay out of the log.
            Log.Info($"{vm.Name}: Windows opened {places.Count} {(places.Count == 1 ? "file" : "files")} of macOS");
        }

        static void Start(string file, bool choose, string name)
        {
            try
            {
                if (!choose)
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
                        return;
                    }
                    catch (Win32Exception e) when (e.NativeErrorCode == 1155)
                    {
                        // ERROR_NO_ASSOCIATION: Windows has no program for the type, and asks for one.
                    }
                }
                // Windows' own question "How do you want to open this file?". The path follows as it is, without quotes.
                Process.Start(new ProcessStartInfo("rundll32.exe", "shell32.dll,OpenAs_RunDLL " + file) { UseShellExecute = false })?.Dispose();
            }
            catch (Win32Exception e)
            {
                throw new VMacException($"Windows did not open {name}: {e.Message}");
            }
        }

        /// <summary>Marks a file as one from the internet, as a browser of Windows marks its downloads.</summary>
        static void MarkAsDownload(string file)
        {
            try
            {
                File.WriteAllText(Paths.Long(file) + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            {
                // A drive that keeps no such mark: FAT and exFAT.
                Log.Info("open in Windows: the mark of a download could not be set: " + e.Message);
            }
        }
    }
}
