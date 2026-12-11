// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace VMacM
{
    /// <summary>A graphics adapter of this PC that a VM's macOS can draw with.</summary>
    public sealed class HostGpu
    {
        /// <summary>Its number in reims-ctl's list, from 1.</summary>
        public int Number;
        public string Name = "";
        /// <summary>Vendor and device, such as 10de:2702.</summary>
        public string Id = "";
    }

    /// <summary>
    /// The graphics adapters of this PC, and the one a VM uses. With no choice a VM takes the only
    /// adapter or, of several, a separate graphics card before the processor's own. On a PC with
    /// both, the choice decides which one draws macOS's screen and codes its video.
    /// </summary>
    public static class HostGpus
    {
        static readonly Regex Line = new Regex(@"^\s*(\d+)\.\s+(.+?)\s+\[([0-9a-fA-F]{4}:[0-9a-fA-F]{4})\]", RegexOptions.CultureInvariant);

        /// <summary>The adapters as reims-ctl lists them.</summary>
        public static List<HostGpu> All()
        {
            var list = new List<HostGpu>();
            RunResult r = Reims.Run("gpus");
            foreach (string line in r.Output.Replace("\r", "").Split('\n'))
            {
                Match m = Line.Match(line);
                if (m.Success)
                    list.Add(new HostGpu { Number = int.Parse(m.Groups[1].Value), Name = m.Groups[2].Value.Trim(), Id = m.Groups[3].Value.ToLowerInvariant() });
            }
            return list;
        }

        /// <summary>The adapter a VM is set to: its vendor and device, or its name; null where the VM takes its pick.</summary>
        public static string Chosen(Vm vm)
        {
            string value = vm.Config.GetString("gpu", "select");
            return string.IsNullOrWhiteSpace(value) || value.Equals("auto", StringComparison.OrdinalIgnoreCase) ? null : value.Trim();
        }

        /// <summary>The adapter of the list that a VM's setting names; null where it names none of them.</summary>
        public static HostGpu Of(Vm vm, List<HostGpu> all)
        {
            string chosen = Chosen(vm);
            if (chosen == null)
                return null;
            return all.FirstOrDefault(g => g.Id.Equals(chosen, StringComparison.OrdinalIgnoreCase))
                   ?? all.FirstOrDefault(g => g.Name.Equals(chosen, StringComparison.OrdinalIgnoreCase))
                   ?? all.FirstOrDefault(g => g.Name.IndexOf(chosen, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>
        /// Sets a VM's adapter from its next start: "auto", or an adapter by its number, its vendor
        /// and device, or a part of its name that only one adapter has.
        /// </summary>
        public static HostGpu Choose(Vm vm, string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0 || text.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                VmControl.Set(vm, "--gpu", "auto");
                return null;
            }
            List<HostGpu> all = All();
            List<HostGpu> fits = all.Where(g => g.Number.ToString() == text || g.Id.Equals(text, StringComparison.OrdinalIgnoreCase) ||
                                                g.Name.Equals(text, StringComparison.OrdinalIgnoreCase)).ToList();
            if (fits.Count == 0)
                fits = all.Where(g => g.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (fits.Count == 0)
                throw new VMacException($"This PC has no graphics adapter \"{text}\". It has: {string.Join(", ", all.Select(g => $"{g.Number}: {g.Name}"))}.");
            if (fits.Count > 1)
                throw new VMacException($"\"{text}\" fits more than one graphics adapter: {string.Join(", ", fits.Select(g => $"{g.Number}: {g.Name}"))}. Give its number.");
            VmControl.Set(vm, "--gpu", fits[0].Number.ToString());
            return fits[0];
        }
    }
}
