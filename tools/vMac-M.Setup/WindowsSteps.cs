// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace VMacMSetup
{
    /// <summary>vMac-M's entry under Installed apps.</summary>
    sealed class UninstallEntry
    {
        public string DisplayName = "vMac-M", Publisher = "SvenGDK";
        public string DisplayVersion, InstallLocation, DisplayIcon, UninstallString, QuietUninstallString;
        /// <summary>In KB.</summary>
        public int EstimatedSize;
        public int NoModify = 1, NoRepair = 1;

        public static UninstallEntry For(Folders site, long bytes)
        {
            string setup = site.SetupExe;
            return new UninstallEntry
            {
                DisplayVersion = Program.Version,
                InstallLocation = site.Root,
                DisplayIcon = setup + ",0",
                UninstallString = "\"" + setup + "\" /uninstall",
                QuietUninstallString = "\"" + setup + "\" /uninstall /quiet",
                EstimatedSize = (int)Math.Min(int.MaxValue, Math.Max(1, bytes / 1024)),
            };
        }
    }

    /// <summary>
    /// Everything Setup changes in Windows outside vMac-M's own folders: vMac-M in the Start menu, on the PATH
    /// and at sign-in, the developer tools, the service, and the entry under Installed apps. A portable
    /// installation never comes here, and tests put a recorder in its place.
    /// </summary>
    class WindowsSteps
    {
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\vMac-M";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        readonly Machine machine;

        public WindowsSteps(Machine machine) => this.machine = machine;

        /// <summary>Runs one of vMac-M's tools of the folder @bin; the recorder of the tests notes the command instead.</summary>
        protected virtual int Tool(string bin, string tool, string[] args, Action<string> line) =>
            machine.Run(Path.Combine(bin, tool + ".exe"), args, line);

        /// <summary>
        /// vmacmsrvctl setup: vmacmctl and vmacmsrvctl in every terminal, with Tab completion, the app in the
        /// Start menu and, with @autostart, at sign-in.
        /// </summary>
        public int SetUp(string bin, bool autostart, Action<string> line) =>
            Tool(bin, "vmacmsrvctl", autostart ? new[] { "setup" } : new[] { "setup", "--no-autostart" }, line);

        /// <summary>vmacmsrvctl set --developer-tools: Visual Studio's extension, and Xcode's build service in the VMs.</summary>
        public int DeveloperTools(string bin, bool on, Action<string> line) =>
            Tool(bin, "vmacmsrvctl", new[] { "set", "--developer-tools", on ? "on" : "off" }, line);

        /// <summary>vmacmsrvctl service uninstall. The tool asks Windows for administrator rights itself.</summary>
        public int RemoveService(string bin, Action<string> line) =>
            Tool(bin, "vmacmsrvctl", new[] { "service", "uninstall" }, line);

        /// <summary>vmacmsrvctl setup --remove: takes away what SetUp put into Windows.</summary>
        public int TakeDown(string bin, Action<string> line) =>
            Tool(bin, "vmacmsrvctl", new[] { "setup", "--remove" }, line);

        /// <summary>Whether the app starts at sign-in now: an update keeps what the person set.</summary>
        public virtual bool Autostart
        {
            get
            {
                using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey))
                    return run?.GetValue("vMac-M") != null;
            }
        }

        /// <summary>
        /// Whether Windows knows the tools of the folder @bin: they are on the PATH of this user, the app among
        /// them starts at sign-in, or the Start menu's vMac-M leads to it. That is what "vmacmsrvctl setup"
        /// leaves, whoever ran it. "vmacmsrvctl setup --remove" takes vMac-M out of Windows whichever
        /// installation it belongs to, so a removal runs it only where this is true.
        /// </summary>
        public virtual bool IsSetUp(string bin)
        {
            using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey))
                if (run?.GetValue("vMac-M") is string command && command.IndexOf(bin + "\\", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            string shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "vMac-M.lnk");
            if (File.Exists(shortcut) && Words.Inside(TargetOf(shortcut) ?? "", bin))
                return true;
            using (RegistryKey environment = Registry.CurrentUser.OpenSubKey("Environment"))
            {
                string path = environment?.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
                foreach (string part in path.Split(';'))
                    if (part.Trim().Length > 0 && Words.SamePath(Environment.ExpandEnvironmentVariables(part.Trim()), bin))
                        return true;
            }
            return false;
        }

        /// <summary>
        /// Whether the developer tools that Windows knows are the ones of the folder @bin: turning them on writes
        /// that folder into the registry, for Visual Studio's extension and projects of the Mac to find.
        /// </summary>
        public virtual bool DeveloperToolsOf(string bin)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\vMac-M"))
                return key?.GetValue("Bin") is string registered && Words.SamePath(registered, bin);
        }

        /// <summary>The file a shortcut leads to; null where Windows does not tell.</summary>
        internal static string TargetOf(string shortcut)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
                return null;
            object shell = Activator.CreateInstance(shellType);
            try
            {
                object link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { shortcut });
                try
                {
                    return link.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, link, null) as string;
                }
                finally
                {
                    Marshal.FinalReleaseComObject(link);
                }
            }
            catch (Exception e) when (e is TargetInvocationException || e is COMException)
            {
                return null;
            }
            finally
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }

        /// <summary>The folder of the vMac-M that Installed apps lists; null where it lists none.</summary>
        public virtual string InstalledRoot
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(UninstallKey))
                    return key?.GetValue("InstallLocation") as string;
            }
        }

        public virtual void WriteEntry(UninstallEntry e)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                key.SetValue("DisplayName", e.DisplayName);
                key.SetValue("DisplayVersion", e.DisplayVersion);
                key.SetValue("Publisher", e.Publisher);
                key.SetValue("InstallLocation", e.InstallLocation);
                key.SetValue("DisplayIcon", e.DisplayIcon);
                key.SetValue("UninstallString", e.UninstallString);
                key.SetValue("QuietUninstallString", e.QuietUninstallString);
                key.SetValue("EstimatedSize", e.EstimatedSize, RegistryValueKind.DWord);
                key.SetValue("NoModify", e.NoModify, RegistryValueKind.DWord);
                key.SetValue("NoRepair", e.NoRepair, RegistryValueKind.DWord);
            }
        }

        public virtual void RemoveEntry() => Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);

        /// <summary>
        /// Deletes the shortcuts of these VMs on the desktop and in the Start menu, where they start the app of
        /// the folder @bin: once that app is gone, they lead nowhere.
        /// </summary>
        public virtual void RemoveShortcuts(IEnumerable<string> vms, string bin)
        {
            foreach (string vm in vms)
                foreach (var folder in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs })
                {
                    // The names vMac-M gives them (Shortcuts.File in VMacM.Core).
                    string file = Path.Combine(Environment.GetFolderPath(folder), (vm == "macos" ? "macOS" : $"macOS ({vm})") + ".lnk");
                    try
                    {
                        // Another vMac-M's shortcut of the same name stays.
                        if (File.Exists(file) && Words.Inside(TargetOf(file) ?? "", bin))
                            File.Delete(file);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        SetupLog.Write($"{file}: {e.Message}");
                    }
                }
        }
    }
}
