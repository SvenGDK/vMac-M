// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;

namespace VMacM
{
    /// <summary>
    /// vMac-M's Windows service, vMacService.exe: it starts the VMs set to start with Windows
    /// (autostart start-host) as Windows starts, before anyone signs in, with no window, and shuts
    /// them down as Windows shuts down. Installing and removing it needs administrator rights.
    /// </summary>
    public static class Service
    {
        public const string Name = "vMacM";
        public const string DisplayName = "vMac-M VMs";
        const string Description = "Starts the macOS VMs of vMac-M that are set to start with Windows, with no window, and shuts them down with Windows.";

        public static string Exe => Path.Combine(Paths.Bin, "vMacService.exe");

        public static bool IsInstalled => ServiceController.GetServices().Any(s => string.Equals(s.ServiceName, Name, StringComparison.OrdinalIgnoreCase));

        /// <summary>running, stopped, starting, stopping, or "not installed".</summary>
        public static string State
        {
            get
            {
                if (!IsInstalled)
                    return "not installed";
                using (var sc = new ServiceController(Name))
                {
                    switch (sc.Status)
                    {
                        case ServiceControllerStatus.Running: return "running";
                        case ServiceControllerStatus.Stopped: return "stopped";
                        case ServiceControllerStatus.StartPending: return "starting";
                        case ServiceControllerStatus.StopPending: return "stopping";
                        default: return sc.Status.ToString().ToLowerInvariant();
                    }
                }
            }
        }

        static void NeedAdmin()
        {
            if (!Native.IsElevated())
                throw new VMacException("This needs administrator rights: run it in a terminal you opened as administrator.");
        }

        public static void Install()
        {
            NeedAdmin();
            if (!File.Exists(Exe))
                throw new VMacException($"There is no {Exe}. Run Install.cmd again.");
            string command = "\"" + Exe + "\" --data \"" + Paths.Data + "\"";
            IntPtr manager = OpenSCManager(null, null, SC_MANAGER_ALL_ACCESS);
            if (manager == IntPtr.Zero)
                throw new VMacException("Windows does not let vMac-M install its service: " + new Win32Exception().Message);
            try
            {
                IntPtr service = OpenService(manager, Name, SERVICE_ALL_ACCESS);
                if (service != IntPtr.Zero)
                {
                    // installed already: the path may have changed
                    if (!ChangeServiceConfig(service, SERVICE_WIN32_OWN_PROCESS, SERVICE_AUTO_START, SERVICE_ERROR_NORMAL, command, null, IntPtr.Zero, null,
                            null, null, DisplayName))
                        throw new VMacException("Windows does not change vMac-M's service: " + new Win32Exception().Message);
                }
                else
                {
                    service = CreateService(manager, Name, DisplayName, SERVICE_ALL_ACCESS, SERVICE_WIN32_OWN_PROCESS, SERVICE_AUTO_START,
                        SERVICE_ERROR_NORMAL, command, null, IntPtr.Zero, null, null, null);
                    if (service == IntPtr.Zero)
                        throw new VMacException("Windows does not install vMac-M's service: " + new Win32Exception().Message);
                }
                try
                {
                    var description = new ServiceDescription { Description = Description };
                    ChangeServiceConfig2(service, SERVICE_CONFIG_DESCRIPTION, ref description);
                    // macOS needs time to shut down: Windows waits up to 3 minutes for the service.
                    var preshutdown = new ServicePreshutdownInfo { Timeout = 180000 };
                    ChangeServiceConfig2(service, SERVICE_CONFIG_PRESHUTDOWN_INFO, ref preshutdown);
                    // Starts again a minute after it failed.
                    IntPtr actions = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(ScAction)) * 3);
                    try
                    {
                        for (int i = 0; i < 3; i++)
                            Marshal.StructureToPtr(new ScAction { Type = SC_ACTION_RESTART, Delay = 60000 }, actions + i * Marshal.SizeOf(typeof(ScAction)), false);
                        var failure = new ServiceFailureActions { ResetPeriod = 86400, Count = 3, Actions = actions };
                        ChangeServiceConfig2(service, SERVICE_CONFIG_FAILURE_ACTIONS, ref failure);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(actions);
                    }
                }
                finally
                {
                    CloseServiceHandle(service);
                }
            }
            finally
            {
                CloseServiceHandle(manager);
            }
            Log.Info("service installed: " + command);
        }

        public static void Uninstall()
        {
            NeedAdmin();
            if (!IsInstalled)
                return;
            Stop();
            IntPtr manager = OpenSCManager(null, null, SC_MANAGER_ALL_ACCESS);
            if (manager == IntPtr.Zero)
                throw new VMacException("Windows does not let vMac-M remove its service: " + new Win32Exception().Message);
            try
            {
                IntPtr service = OpenService(manager, Name, DELETE);
                if (service == IntPtr.Zero)
                    return;
                try
                {
                    if (!DeleteService(service))
                        throw new VMacException("Windows does not remove vMac-M's service: " + new Win32Exception().Message);
                }
                finally
                {
                    CloseServiceHandle(service);
                }
            }
            finally
            {
                CloseServiceHandle(manager);
            }
            Log.Info("service removed");
        }

        public static void Start()
        {
            if (!IsInstalled)
                throw new VMacException("vMac-M's service is not installed: \"vmacmsrvctl service install\", as administrator.");
            using (var sc = new ServiceController(Name))
            {
                if (sc.Status == ServiceControllerStatus.Running)
                    return;
                try
                {
                    sc.Start();
                }
                catch (InvalidOperationException e)
                {
                    throw new VMacException("Windows does not start vMac-M's service: " + (e.InnerException?.Message ?? e.Message));
                }
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(60));
            }
        }

        /// <summary>Stops the service, which shuts its VMs down first: that may take minutes.</summary>
        public static void Stop()
        {
            if (!IsInstalled)
                return;
            using (var sc = new ServiceController(Name))
            {
                if (sc.Status == ServiceControllerStatus.Stopped)
                    return;
                try
                {
                    sc.Stop();
                }
                catch (InvalidOperationException e)
                {
                    throw new VMacException("Windows does not stop vMac-M's service: " + (e.InnerException?.Message ?? e.Message));
                }
                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromMinutes(10));
            }
        }

        // ------------------------------------------------------------- Windows

        const uint SC_MANAGER_ALL_ACCESS = 0xF003F, SERVICE_ALL_ACCESS = 0xF01FF, DELETE = 0x10000;
        const uint SERVICE_WIN32_OWN_PROCESS = 0x10, SERVICE_AUTO_START = 2, SERVICE_ERROR_NORMAL = 1;
        const int SERVICE_CONFIG_DESCRIPTION = 1, SERVICE_CONFIG_FAILURE_ACTIONS = 2, SERVICE_CONFIG_PRESHUTDOWN_INFO = 7;
        const int SC_ACTION_RESTART = 1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ServiceDescription
        {
            public string Description;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ServicePreshutdownInfo
        {
            public uint Timeout;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ScAction
        {
            public int Type;
            public uint Delay;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ServiceFailureActions
        {
            public uint ResetPeriod;
            public string RebootMessage;
            public string Command;
            public uint Count;
            public IntPtr Actions;
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr OpenSCManager(string machine, string database, uint access);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr OpenService(IntPtr manager, string name, uint access);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CreateService(IntPtr manager, string name, string displayName, uint access, uint type, uint start, uint error,
            string binaryPath, string loadOrderGroup, IntPtr tagId, string dependencies, string account, string password);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool ChangeServiceConfig(IntPtr service, uint type, uint start, uint error, string binaryPath, string loadOrderGroup,
            IntPtr tagId, string dependencies, string account, string password, string displayName);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool ChangeServiceConfig2(IntPtr service, int level, ref ServiceDescription info);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool ChangeServiceConfig2(IntPtr service, int level, ref ServicePreshutdownInfo info);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool ChangeServiceConfig2(IntPtr service, int level, ref ServiceFailureActions info);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool DeleteService(IntPtr service);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool CloseServiceHandle(IntPtr handle);
    }
}
