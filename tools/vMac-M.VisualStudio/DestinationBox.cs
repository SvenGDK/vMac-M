// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace VMacM.VisualStudio
{
    /// <summary>
    /// The Mac destination box of the vMac-M toolbar: where the startup project of the Mac builds and
    /// runs. It lists this Mac, the simulated devices of Xcode's Simulator and the devices connected to
    /// the Mac, and keeps the choice in the project's .user file (MacDestination), for this person alone.
    /// </summary>
    static class DestinationBox
    {
        sealed class Entry
        {
            public string Value;
            public string Text;
        }

        static readonly Entry[] Always =
        {
            new Entry { Value = "mac", Text = "My Mac" },
            new Entry { Value = "generic:iOS", Text = "Any iOS Device (build only)" },
            new Entry { Value = "generic:iOS Simulator", Text = "Any iOS Simulator Device (build only)" },
        };

        static List<Entry> entries = Always.ToList();
        static string listVm;
        static DateTime listedAt = DateTime.MinValue;
        static bool fetching;

        public static void Register(OleMenuCommandService mcs)
        {
            var box = new OleMenuCommand(OnBox, new CommandID(Guids.CommandSetGuid, CommandIds.Destination));
            box.BeforeQueryStatus += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                box.Enabled = MacProjects.ForDestination() != null;
            };
            mcs.AddCommand(box);
            mcs.AddCommand(new OleMenuCommand(OnList, new CommandID(Guids.CommandSetGuid, CommandIds.DestinationList)));
        }

        static void OnBox(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(e is OleMenuCmdEventArgs args))
                return;
            IVsHierarchy h = MacProjects.ForDestination();
            if (args.InValue != null)
            {
                if (h == null)
                    return;
                string value = ValueOf(Convert.ToString(args.InValue, System.Globalization.CultureInfo.InvariantCulture));
                if (value == null)
                    return;
                if (!MacProjects.SetUserProperty(h, "MacDestination", value))
                    VMacMPackage.Tell("The project did not take the destination.", true);
                return;
            }
            if (args.OutValue != IntPtr.Zero)
            {
                string current = h == null ? "" : TextOf(MacProjects.Property(h, "MacDestination"));
                Marshal.GetNativeVariantForObject(current, args.OutValue);
            }
        }

        static void OnList(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(e is OleMenuCmdEventArgs args) || args.OutValue == IntPtr.Zero)
                return;
            IVsHierarchy h = MacProjects.ForDestination();
            string vm = h == null ? "" : MacProjects.Read(h)?.Vm ?? "";
            Refresh(vm);
            var texts = entries.Select(x => x.Text).ToList();
            // The project's own destination, where the list does not have it (a device that is not connected now)
            string current = h == null ? null : MacProjects.Property(h, "MacDestination");
            if (!string.IsNullOrWhiteSpace(current) && !texts.Contains(TextOf(current)))
                texts.Add(TextOf(current));
            Marshal.GetNativeVariantForObject(texts.ToArray(), args.OutValue);
        }

        /// <summary>Asks macOS for its simulators and devices, in the background, where the list is a minute old or of another VM.</summary>
        public static void Refresh(string vm)
        {
            if (fetching || (vm == listVm && DateTime.UtcNow - listedAt < TimeSpan.FromMinutes(1)))
                return;
            if (Vmac.Vmacmctl == null)
                return;
            fetching = true;
            var args = new List<string> { "xcode-destinations", "--no-start", "-j" };
            if (!string.IsNullOrWhiteSpace(vm))
                args.AddRange(new[] { "--vm", vm });
            Task.Run(async () =>
            {
                var list = Always.ToList();
                try
                {
                    var all = Vmac.List(await Vmac.JsonAsync(args).ConfigureAwait(false)).Select(Vmac.Obj).ToList();
                    var simulators = all.Where(d => d.Str("simulator") == "True" || d.Str("simulator") == "true").ToList();
                    int at = 1;
                    foreach (var d in all.Where(d => !simulators.Contains(d) && d.Str("destination") != "mac"))
                    {
                        string state = d.Str("state");
                        string note = state == "connected" || string.IsNullOrEmpty(state) ? "" : ", " + state;
                        list.Insert(at++, new Entry { Value = "device:" + d.Str("id"), Text = $"{d.Str("name")} ({d.Str("platform")} {d.Str("os")}{note})" });
                    }
                    foreach (var d in simulators.OrderBy(d => d.Str("platform")).ThenBy(d => d.Str("name")).ThenByDescending(d => d.Str("os")))
                    {
                        string name = d.Str("name");
                        bool unique = simulators.Count(o => o.Str("name") == name) == 1;
                        list.Add(new Entry
                        {
                            Value = "simulator:" + (unique ? name : d.Str("id")),
                            Text = $"{name} ({d.Str("platform")} {d.Str("os")} Simulator)",
                        });
                    }
                }
                catch (Exception e) when (e is InvalidOperationException || e is ArgumentException)
                {
                    // The VM is off: the list has what needs no Mac to know.
                }
                finally
                {
                    entries = list;
                    listVm = vm;
                    listedAt = DateTime.UtcNow;
                    fetching = false;
                }
            });
        }

        /// <summary>The value a text of the list stands for; a value typed as such stays.</summary>
        static string ValueOf(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;
            Entry e = entries.FirstOrDefault(x => x.Text == text) ?? Always.FirstOrDefault(x => x.Text == text);
            if (e != null)
                return e.Value;
            text = text.Trim();
            if (text == "mac" || text.StartsWith("simulator:", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("device:", StringComparison.OrdinalIgnoreCase) || text.StartsWith("generic:", StringComparison.OrdinalIgnoreCase))
                return text;
            // A destination the list showed earlier, as TextOf made it
            if (text.EndsWith(" (Simulator)", StringComparison.Ordinal))
                return "simulator:" + text.Substring(0, text.Length - " (Simulator)".Length);
            if (text.EndsWith(" (device)", StringComparison.Ordinal))
                return "device:" + text.Substring(0, text.Length - " (device)".Length);
            return null;
        }

        static string TextOf(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                value = "mac";
            Entry e = entries.FirstOrDefault(x => string.Equals(x.Value, value, StringComparison.OrdinalIgnoreCase));
            if (e != null)
                return e.Text;
            if (value.StartsWith("simulator:", StringComparison.OrdinalIgnoreCase))
            {
                string idOrName = value.Substring("simulator:".Length);
                Entry byId = entries.FirstOrDefault(x => x.Value.EndsWith(":" + idOrName, StringComparison.OrdinalIgnoreCase));
                return byId?.Text ?? idOrName + " (Simulator)";
            }
            if (value.StartsWith("device:", StringComparison.OrdinalIgnoreCase))
                return value.Substring("device:".Length) + " (device)";
            return value;
        }
    }
}
