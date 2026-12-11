// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace VMacMSetup
{
    /// <summary>What Setup checks of a PC before it installs. Tests give it made-up ones.</summary>
    sealed class PcFacts
    {
        /// <summary>Windows' build number: 19041 is Windows 10 version 2004, 22000 the first Windows 11.</summary>
        public int Build;
        /// <summary>Windows for Intel and AMD processors, 64-bit.</summary>
        public bool X64;
        public long MemoryBytes;
        /// <summary>Smart App Control: 0 off, 1 on, 2 in evaluation; -1 where Windows has none.</summary>
        public int SmartAppControl = -1;
        public List<string> GraphicsCards = new List<string>();

        public int MemoryGb => (int)Math.Round(MemoryBytes / (double)(1L << 30));

        public static PcFacts Read()
        {
            var pc = new PcFacts();
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                if (int.TryParse(k?.GetValue("CurrentBuildNumber") as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out int build))
                    pc.Build = build;
            // A program for Intel and AMD processors runs on Windows for ARM too, and sees AMD64 there: Windows itself says what it is.
            string arch = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE");
            pc.X64 = RuntimeInformation.OSArchitecture == Architecture.X64 && string.Equals(arch, "AMD64", StringComparison.OrdinalIgnoreCase);
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf(typeof(MemoryStatus)) };
            if (GlobalMemoryStatusEx(ref memory))
                pc.MemoryBytes = (long)memory.TotalPhys;
            if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\CI\Policy", "VerifiedAndReputablePolicyState", null) is int state)
                pc.SmartAppControl = state;
            try
            {
                using (var cards = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
                    foreach (ManagementBaseObject card in cards.Get())
                        if (card["Name"] is string name && name.Trim().Length > 0 && !pc.GraphicsCards.Contains(name.Trim()))
                            pc.GraphicsCards.Add(name.Trim());
            }
            catch (Exception e) when (e is ManagementException || e is COMException || e is UnauthorizedAccessException)
            {
                // Windows does not say: the line of the graphics card says so.
            }
            return pc;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatus
        {
            public uint Length, MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    }

    /// <summary>The signs beside a line: of a check, a step, or a point of a list.</summary>
    enum Mark { None, Ok, Warn, Fail, Pending, Running, Skipped, Bullet }

    /// <summary>A line of the check of this PC.</summary>
    sealed class CheckLine
    {
        public string Title, Text;
        public Mark Mark;
    }

    /// <summary>Whether this PC can run vMac-M: Test-Computer of scripts\install.ps1, and what the Welcome page shows beside it.</summary>
    static class PcCheck
    {
        public const string NeedsWindows = "This needs a PC with an Intel or AMD processor and Windows 11, or Windows 10 version 2004 or later.";

        /// <summary>Why this PC cannot run macOS, in the words of Install.cmd; null where it can.</summary>
        public static string TestComputer(PcFacts pc)
        {
            if (!pc.X64 || pc.Build < 19041)
                return NeedsWindows;
            if (pc.MemoryGb < 15)
                return $"macOS needs a PC with 16 GB of memory. This one has {pc.MemoryGb} GB.";
            return null;
        }

        const string BlocksUnsigned = "It blocks programs without a signature, as vMac-M's are, and makes no exceptions. " +
                                      "Turn it off in Windows Security > App & browser control > Smart App Control settings.";
        public const string SmartAppControlOn = "Smart App Control is on. " + BlocksUnsigned;

        /// <summary>Why Windows would not let vMac-M's programs start; null where it does.</summary>
        public static string Blocked(PcFacts pc) => pc.SmartAppControl == 1 ? SmartAppControlOn : null;

        /// <summary>The first reason this PC cannot run vMac-M; null where it can.</summary>
        public static string Stopper(PcFacts pc) => TestComputer(pc) ?? Blocked(pc);

        /// <summary>
        /// The lines of the Welcome page. @best is the best place for macOS, with @bestDrive its drive, for a new
        /// installation; an update gives @data, the drive its data folder is on.
        /// </summary>
        public static List<CheckLine> Lines(PcFacts pc, Place best, DriveFacts bestDrive, DriveFacts data = null)
        {
            var lines = new List<CheckLine>();
            bool windows = pc.X64 && pc.Build >= 19041;
            lines.Add(new CheckLine
            {
                Title = "Windows",
                Mark = windows ? Mark.Ok : Mark.Fail,
                Text = windows ? $"Windows {(pc.Build >= 22000 ? "11" : "10")}, build {pc.Build}, for Intel and AMD processors" : NeedsWindows,
            });
            bool memory = pc.MemoryGb >= 15;
            lines.Add(new CheckLine
            {
                Title = "Memory",
                Mark = memory ? Mark.Ok : Mark.Fail,
                Text = memory ? $"{pc.MemoryGb} GB" : $"macOS needs a PC with 16 GB of memory. This one has {pc.MemoryGb} GB.",
            });
            if (data != null)
                lines.Add(new CheckLine
                {
                    Title = "Free room",
                    Mark = data.Free < (5L << 30) ? Mark.Warn : Mark.Ok,
                    Text = $"{Words.Room(data.Free)} on drive {data.Name}, where vMac-M keeps macOS" + (data.Free < (5L << 30) ? ". The drive is nearly full." : ""),
                });
            else if (best == null)
                lines.Add(new CheckLine { Title = "Free room", Mark = Mark.Fail, Text = Places.NoPlace });
            else if (best.Score == 1)
                lines.Add(new CheckLine { Title = "Free room", Mark = Mark.Warn, Text = Places.SlowPlace });
            else
                lines.Add(new CheckLine
                {
                    Title = "Free room",
                    Mark = Mark.Ok,
                    Text = bestDrive != null ? $"{Words.Room(bestDrive.Free)} on drive {bestDrive.Name}" + (bestDrive.Kind == DriveKind.Ssd ? ", an SSD" : "") : "100 GB and more",
                });
            lines.Add(Graphics(pc));
            lines.Add(new CheckLine
            {
                Title = "Smart App Control",
                Mark = pc.SmartAppControl == 1 ? Mark.Fail : pc.SmartAppControl == 2 ? Mark.Warn : Mark.Ok,
                Text = pc.SmartAppControl == 1 ? "On. " + BlocksUnsigned :
                    pc.SmartAppControl == 2 ? "In evaluation: it does not block yet. Once Windows turns it on, vMac-M's programs no longer start, as they have no signature. " +
                                              "Windows Security > App & browser control > Smart App Control settings turns it off." :
                    "Off",
            });
            return lines;
        }

        static CheckLine Graphics(PcFacts pc)
        {
            const string needs = "macOS needs an NVIDIA, AMD or Intel graphics card with its newest driver.";
            var real = pc.GraphicsCards.Where(c => c.IndexOf("Basic Display", StringComparison.OrdinalIgnoreCase) < 0 &&
                                                   c.IndexOf("Basic Render", StringComparison.OrdinalIgnoreCase) < 0).ToList();
            if (pc.GraphicsCards.Count == 0)
                return new CheckLine { Title = "Graphics card", Mark = Mark.Warn, Text = "Windows names none. " + needs };
            if (real.Count == 0)
                return new CheckLine { Title = "Graphics card", Mark = Mark.Warn, Text = "Windows uses its basic display driver. " + needs };
            return new CheckLine { Title = "Graphics card", Mark = Mark.Ok, Text = string.Join(", ", real) };
        }
    }
}
