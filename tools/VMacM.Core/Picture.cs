// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace VMacM
{
    /// <summary>
    /// How macOS's picture gets to the PC's screens: which graphics adapter draws it where the VM names none, the
    /// colors of macOS's display, and whether a screen refreshes as macOS's pictures come. Each is a setting of the
    /// VM (vmac.json) that its start hands to the graphics library as an environment variable.
    /// </summary>
    public static class Picture
    {
        /// <summary>The adapter that drives the screen the VM's window opens on.</summary>
        public const string MonitorGpu = "monitor";
        /// <summary>The processor's own adapter before a graphics card.</summary>
        public const string SavingGpu = "power-saving";

        /// <summary>The colors of macOS's display: those of the screen, sRGB's, or Display P3's.</summary>
        public static readonly string[] Colors = { "auto", "srgb", "p3" };

        /// <summary>Whether @text names a rule for the adapter, and which; null where it names an adapter or "auto".</summary>
        public static string GpuRule(string text)
        {
            text = (text ?? "").Trim();
            return new[] { MonitorGpu, SavingGpu }.FirstOrDefault(r => r.Equals(text, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// A setting for screens that refresh as the pictures come (G-SYNC, FreeSync, Adaptive-Sync), as it is kept: "auto",
        /// "off", or a range of rates in hertz such as "48-144"; null where @text is none of them.
        /// </summary>
        public static string VariableRefresh(string text)
        {
            text = (text ?? "").Trim().ToLowerInvariant();
            if (text == "auto" || text == "on")
                return "auto";
            if (text == "off")
                return "off";
            string[] rates = text.Split('-');
            return rates.Length == 2 &&
                   int.TryParse(rates[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int low) &&
                   int.TryParse(rates[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int high) &&
                   low >= 1 && low < high && high <= 1000
                ? $"{low.ToString(CultureInfo.InvariantCulture)}-{high.ToString(CultureInfo.InvariantCulture)}"
                : null;
        }

        /// <summary>The file that keeps the screen the VM's window was last on, where its next start opens it.</summary>
        public static string MemoryFile(string vmFolder) => Path.Combine(vmFolder, "window.txt");

        /// <summary>The variables a VM's start sets for its picture, each NAME=VALUE; one with no value is as unset.</summary>
        public static IEnumerable<string> Variables(VmSettings s, string vmFolder)
        {
            yield return "REIMS_VGPU_GPU=" + (GpuRule(s.GpuRule) ?? "");
            string colors = Colors.Contains(s.DisplayColors) ? s.DisplayColors : "auto";
            yield return "REIMS_VGPU_WINDOW_COLORS=" + (colors == "auto" ? "" : colors);
            string variable = VariableRefresh(s.VariableRefresh) ?? "auto";
            yield return "REIMS_VGPU_WINDOW_VARIABLE=" + (variable == "auto" ? "" : variable);
            yield return "REIMS_VGPU_WINDOW_MEMORY=" + MemoryFile(vmFolder);
        }
    }
}
