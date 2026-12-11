// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace VMacMSetup
{
    /// <summary>A command line Setup cannot follow. The message says what is wrong with it.</summary>
    sealed class UsageException : Exception
    {
        public UsageException(string message) : base(message) { }
    }

    /// <summary>What Setup's command line asks for.</summary>
    sealed class Arguments
    {
        public bool Help, Quiet, Uninstall, DeleteVms, NoVm, DeveloperTools, NoAutostart, NoShortcuts, Portable, NoStart;
        public string Data, Folder, Name, Ipsw, Log, Render, Pack, Out, Resolution;
        /// <summary>0: what suits this PC, which vMac-M's tools decide.</summary>
        public int Cpus, MemoryGiB, DiskGiB;
        /// <summary>The command line as it came, for the log.</summary>
        public string Line = "";

        /// <summary>The names install.ps1 takes for a VM.</summary>
        public const string NamePattern = "^[A-Za-z0-9-]{1,30}$";
        public const string NameRule = "A VM's name has up to 30 letters (A to Z), digits and hyphens.";
        public const string WindowPattern = @"^\d{3,5}x\d{3,5}$";

        // The limits of "vmacmctl create": --cpus 1 to 64, --memsize 4096 MB and more, --disk-size 64 to 4096 GB.
        public const int MinCpus = 1, MaxCpus = 64, MinMemory = 4, MaxMemory = 1024, MinDisk = 64, MaxDisk = 4096, DefaultDisk = 256;

        static readonly HashSet<string> WithValue = new HashSet<string>(StringComparer.Ordinal)
        {
            "data", "folder", "name", "ipsw", "log", "render", "pack", "out", "cpus", "memory", "disk", "window",
        };

        public static Arguments Parse(string[] argv)
        {
            var a = new Arguments { Line = string.Join(" ", argv.Select(w => w.Contains(" ") ? "\"" + w + "\"" : w)) };
            var given = new List<string>();
            for (int i = 0; i < argv.Length; i++)
            {
                string word = argv[i];
                if (word == "/?" || word == "-?")
                {
                    a.Help = true;
                    continue;
                }
                string name = word.StartsWith("--", StringComparison.Ordinal) ? word.Substring(2) :
                    word.StartsWith("/", StringComparison.Ordinal) || word.StartsWith("-", StringComparison.Ordinal) ? word.Substring(1) : null;
                if (string.IsNullOrEmpty(name))
                    throw new UsageException($"Setup does not know what to do with \"{word}\". Its options start with a slash, as in /quiet.");
                // /name=VALUE and /name:VALUE give the value in the same word.
                string value = null;
                int cut = name.IndexOfAny(new[] { '=', ':' });
                if (cut > 0 && WithValue.Contains(name.Substring(0, cut).ToLowerInvariant()))
                {
                    value = name.Substring(cut + 1);
                    name = name.Substring(0, cut);
                }
                name = name.ToLowerInvariant();
                if (WithValue.Contains(name) && value == null)
                {
                    if (i + 1 >= argv.Length)
                        throw new UsageException($"/{name} needs a value after it.");
                    value = argv[++i];
                }
                given.Add(name);
                switch (name)
                {
                    case "help": case "h": a.Help = true; break;
                    case "quiet": a.Quiet = true; break;
                    case "uninstall": a.Uninstall = true; break;
                    case "delete-vms": a.DeleteVms = true; break;
                    case "novm": a.NoVm = true; break;
                    case "developer-tools": a.DeveloperTools = true; break;
                    case "no-autostart": a.NoAutostart = true; break;
                    case "no-shortcuts": a.NoShortcuts = true; break;
                    case "portable": a.Portable = true; break;
                    case "nostart": a.NoStart = true; break;
                    case "data": a.Data = PathOf("data", value); break;
                    case "folder": a.Folder = PathOf("folder", value); break;
                    case "log": a.Log = PathOf("log", value); break;
                    case "render": a.Render = PathOf("render", value); break;
                    case "pack": a.Pack = PathOf("pack", value); break;
                    case "out": a.Out = PathOf("out", value); break;
                    case "name":
                        if (!Regex.IsMatch(value, NamePattern))
                            throw new UsageException(NameRule);
                        a.Name = value;
                        break;
                    case "ipsw":
                        if (string.Equals(value, "latest", StringComparison.OrdinalIgnoreCase))
                            a.Ipsw = "latest";
                        else
                        {
                            a.Ipsw = PathOf("ipsw", value);
                            if (!File.Exists(a.Ipsw))
                                throw new UsageException($"There is no file {a.Ipsw}.");
                        }
                        break;
                    case "cpus": a.Cpus = Number("cpus", value, MinCpus, MaxCpus, "processors"); break;
                    case "memory": a.MemoryGiB = Number("memory", value, MinMemory, MaxMemory, "GB of memory"); break;
                    case "disk": a.DiskGiB = Number("disk", value, MinDisk, MaxDisk, "GB of disk"); break;
                    case "window":
                        if (!Regex.IsMatch(value, WindowPattern))
                            throw new UsageException("/window takes WIDTHxHEIGHT, such as 1920x1080.");
                        a.Resolution = value;
                        break;
                    default:
                        throw new UsageException($"Setup has no option {word}.");
                }
            }
            a.Check(given);
            return a;
        }

        /// <summary>Options that do not go together.</summary>
        void Check(List<string> given)
        {
            string[] forInstall = { "data", "name", "ipsw", "novm", "cpus", "memory", "disk", "window", "developer-tools", "no-autostart", "no-shortcuts", "nostart" };
            string[] forVm = { "name", "ipsw", "cpus", "memory", "disk", "window" };
            if (Pack != null || Render != null)
            {
                string alone = Pack != null ? "pack" : "render";
                string other = given.FirstOrDefault(g => g != alone && g != "out" && g != "log");
                if (other != null || (Out != null && Pack == null))
                    throw new UsageException($"/{alone} takes no other option" + (Pack != null ? " than /out." : "."));
                return;
            }
            if (Out != null)
                throw new UsageException("/out goes with /pack.");
            if (Uninstall)
            {
                string other = given.FirstOrDefault(g => forInstall.Contains(g));
                if (other != null)
                    throw new UsageException($"/{other} does not go with /uninstall.");
            }
            else if (DeleteVms)
                throw new UsageException("/delete-vms goes with /uninstall.");
            if (NoVm)
            {
                string other = given.FirstOrDefault(g => forVm.Contains(g));
                if (other != null)
                    throw new UsageException($"/novm installs no macOS: /{other} does not go with it.");
            }
            if (Portable && DeveloperTools)
                throw new UsageException("The developer tools change Visual Studio and Windows: /developer-tools does not go with /portable.");
        }

        static string PathOf(string option, string value)
        {
            try
            {
                if (value.Trim().Length == 0)
                    throw new ArgumentException();
                return Path.GetFullPath(value.Trim().Trim('"'));
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
                throw new UsageException($"/{option} takes a path. \"{value}\" is none.");
            }
        }

        static int Number(string option, string value, int min, int max, string what)
        {
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < min || n > max)
                throw new UsageException($"/{option} takes the {what}: a whole number from {min} to {max}.");
            return n;
        }

        /// <summary>What /? shows.</summary>
        public static string Usage(string defaultFolder) =>
            "Setup.exe installs, updates and removes vMac-M.\r\n" +
            "\r\n" +
            "Setup.exe                               the wizard; where vMac-M is installed, it updates it\r\n" +
            "Setup.exe /uninstall                    removes vMac-M, in a window\r\n" +
            "Setup.exe /quiet [OPTIONS]              installs or updates without a window\r\n" +
            "Setup.exe /uninstall /quiet [/delete-vms] [/log FILE]\r\n" +
            "\r\n" +
            "Options. The wizard starts with them set:\r\n" +
            "  /data FOLDER         where macOS, the VMs and the programs go (the best drive of this PC)\r\n" +
            $"  /folder FOLDER       where vMac-M's files go, for vMac-M-Setup.exe ({defaultFolder})\r\n" +
            "  /name NAME           the VM's name: up to 30 letters, digits and hyphens (macos)\r\n" +
            $"  /ipsw FILE|latest    macOS from an IPSW file, or the newest one Apple offers (macOS {MacosFacts.Version} from Apple, {MacosFacts.SizeText})\r\n" +
            "  /novm                no macOS now: the programs only\r\n" +
            $"  /cpus N              processors of the VM, {MinCpus} to {MaxCpus} (as many as suit this PC)\r\n" +
            $"  /memory GB           memory of the VM, from {MinMemory} GB (as much as suits this PC)\r\n" +
            $"  /disk GB             the most the VM's disk takes, {MinDisk} to {MaxDisk} GB ({DefaultDisk})\r\n" +
            "  /window WxH          the size of macOS's window, such as 1920x1080 (the largest usual size that fits the screen)\r\n" +
            "  /developer-tools     vMac-M's extension of Visual Studio, and Xcode's build service in the VMs\r\n" +
            "  /no-autostart        vMac-M does not start as you sign in to Windows\r\n" +
            "  /no-shortcuts        no shortcuts for the VM on the desktop and in the Start menu\r\n" +
            "  /portable            change nothing in Windows: no Start menu, no PATH, no entry under Installed apps\r\n" +
            "  /nostart             do not start macOS when done\r\n" +
            "  /delete-vms          with /uninstall: delete the VMs and the downloads of macOS too\r\n" +
            "  /log FILE            the log of this run (%TEMP%\\vMac-M-Setup.log)\r\n" +
            "\r\n" +
            "Setup.exe /pack FOLDER [/out FILE]      makes the single download vMac-M-Setup.exe from vMac-M's folder\r\n" +
            "\r\n" +
            "Exit codes: 0 done, 1 failed (the reason is in the log and on the error output), 2 wrong options,\r\n" +
            "3 this PC cannot run vMac-M.\r\n";
    }
}
