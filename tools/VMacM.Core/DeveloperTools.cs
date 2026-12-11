// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using Microsoft.Win32;

namespace VMacM
{
    /// <summary>
    /// vMac-M's developer tools, which it sets up only on request: its extension in Visual Studio
    /// with the registration the extensions and projects of the Mac read (VisualStudioSetup), its
    /// extension in Visual Studio Code (VisualStudioCodeSetup), its plugin in the JetBrains IDEs
    /// and Android Studio (JetBrainsSetup), the folder of projects each VM gets
    /// (Xcode\ProjectFolders.cs), and vmac-xcode, the build and debug service in macOS that the
    /// editors and vmacmctl's xcode commands work through.
    /// </summary>
    public static class DeveloperTools
    {
        /// <summary>What to do where a developer tool is asked for while they are off.</summary>
        public const string TurnOn = "Turn on vMac-M's developer tools first: Settings > Developer tools in the Control Center, " +
                                     "or vmacmsrvctl set --developer-tools on";

        /// <summary>Whether they are on.</summary>
        public static bool On => Json.Load<GlobalSettings>(Paths.Settings).DeveloperTools == true;

        /// <summary>
        /// Decides once, for an installation from before the setting existed: vMac-M set up Visual
        /// Studio for every user then, and one that has its registration keeps the developer tools.
        /// </summary>
        public static void Decide()
        {
            var g = Json.Load<GlobalSettings>(Paths.Settings);
            if (g.DeveloperTools != null)
                return;
            bool before;
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(VisualStudioSetup.Key))
                before = key != null;
            g.DeveloperTools = before;
            Json.Save(Paths.Settings, g);
            Log.Info("developer tools: " + (before ? "on, as an earlier vMac-M set them up" : "off"));
        }

        /// <summary>Throws where they are off, with what to do.</summary>
        public static void Require(string what)
        {
            if (!On)
                throw new VMacException($"{what} is one of vMac-M's developer tools, which are off. {TurnOn}.");
        }

        /// <summary>
        /// Turns them on: the registration, the extension in each Visual Studio 2022 and 2026, and
        /// the build service in each running VM. VMs that are off get the service as they start, and
        /// the folder of projects at their next start. Says what happened.
        /// </summary>
        public static List<string> Enable(Action<string> status = null)
        {
            var g = Json.Load<GlobalSettings>(Paths.Settings);
            g.DeveloperTools = true;
            Json.Save(Paths.Settings, g);
            var notes = new List<string>();
            VisualStudioSetup.Register();
            status?.Invoke("Putting vMac-M's extension into Visual Studio");
            notes.AddRange(VisualStudioSetup.Install());
            status?.Invoke("Putting vMac-M's extension into Visual Studio Code");
            notes.AddRange(VisualStudioCodeSetup.Install());
            status?.Invoke("Putting vMac-M's plugin into the JetBrains IDEs");
            notes.AddRange(JetBrainsSetup.Install());
            if (!VisualStudioSetup.AnyVisualStudio && !VisualStudioCodeSetup.Any && !JetBrainsSetup.AnyIde)
                notes.Add("This PC has no Visual Studio 2022 (17.14 or later) or 2026, no Visual Studio Code and no JetBrains IDE or Android Studio " +
                          "from 2026.2 on: the extension goes into one as you run Setup or Install.cmd after installing it. vmacmctl's xcode commands work as they are.");
            notes.AddRange(UpdateRunningVms(status));
            if (Vm.All().Any(v => v.IsRunning))
                notes.Add("VMs that run now get the folder of Visual Studio's projects at their next start.");
            Log.Info("developer tools: on");
            return notes;
        }

        /// <summary>Turns them off: the extension leaves Visual Studio, and the build service each running VM.</summary>
        public static List<string> Disable(Action<string> status = null)
        {
            var g = Json.Load<GlobalSettings>(Paths.Settings);
            g.DeveloperTools = false;
            Json.Save(Paths.Settings, g);
            var notes = new List<string>();
            status?.Invoke("Taking vMac-M's extension out of Visual Studio");
            notes.AddRange(VisualStudioSetup.Uninstall());
            status?.Invoke("Taking vMac-M's extension out of Visual Studio Code");
            notes.AddRange(VisualStudioCodeSetup.Uninstall());
            status?.Invoke("Taking vMac-M's plugin out of the JetBrains IDEs");
            notes.AddRange(JetBrainsSetup.Uninstall());
            VisualStudioSetup.Unregister();
            notes.AddRange(UpdateRunningVms(status));
            Log.Info("developer tools: off");
            return notes;
        }

        /// <summary>
        /// Puts the build service into the running VMs, or takes it out, as the setting now says. A VM
        /// whose macOS does not answer yet gets it at its next check, as its session starts.
        /// </summary>
        static IEnumerable<string> UpdateRunningVms(Action<string> status)
        {
            var notes = new List<string>();
            foreach (Vm vm in Vm.All().Where(v => v.IsRunning))
            {
                try
                {
                    using (var qga = new QgaClient(vm, 5000))
                    {
                        if (GuestTools.IsCurrent(qga))
                            continue;
                        status?.Invoke($"Updating vMac-M's tools in {vm.DisplayName}");
                        GuestTools.Install(qga, status);
                        if (On)
                            GuestTools.EnsureXcodeService(qga);
                        vm.Reload();
                        vm.Settings.ToolsVersion = GuestTools.BundledVersion;
                        vm.Save();
                    }
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is SocketException)
                {
                    notes.Add($"{vm.DisplayName}: macOS does not answer yet; vMac-M updates its tools as it does ({e.Message}).");
                }
            }
            return notes;
        }
    }
}
