// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using Microsoft.VisualStudio.Debugger.DebugAdapterHost.Interfaces;

namespace VMacM.VisualStudio.Debugging
{
    /// <summary>
    /// Starts vMac-M's debug adapter for Visual Studio's Debug Adapter Host: vmacmctl xcode-dap, for the
    /// VM and Xcode the launch names. The pkgdef registers it as the engine's AdapterLauncher.
    /// </summary>
    [ComVisible(true)]
    [Guid(Guids.AdapterLauncher)]
    public sealed class AdapterLauncher : IAdapterLauncher
    {
        public void Initialize(IDebugAdapterHostContext context)
        {
        }

        public void UpdateLaunchOptions(IAdapterLaunchInfo launchInfo)
        {
        }

        public ITargetHostProcess LaunchAdapter(IAdapterLaunchInfo launchInfo, ITargetHostInterop targetInterop)
        {
            string vmacmctl = Vmac.Vmacmctl ?? throw new InvalidOperationException(Vmac.NotInstalled);
            var launch = new Dictionary<string, object>();
            if (!string.IsNullOrWhiteSpace(launchInfo.LaunchJson))
                launch = new JavaScriptSerializer().DeserializeObject(launchInfo.LaunchJson) as Dictionary<string, object> ?? launch;
            var args = new List<string> { "xcode-dap" };
            if (launch.Str("vm") is string vm && vm.Length > 0)
                args.AddRange(new[] { "--vm", vm });
            if (launch.Str("xcode") is string xcode && xcode.Length > 0)
                args.AddRange(new[] { "--xcode", xcode });
            if (launch.TryGetValue("window", out object window) && window is bool w && w)
                args.Add("--window");
            // The option's log, else VMACM_DAP_LOG: a file for every message between Visual Studio and the debugger
            string log = launch.Str("log");
            if (string.IsNullOrWhiteSpace(log))
                log = Environment.GetEnvironmentVariable("VMACM_DAP_LOG");
            if (!string.IsNullOrWhiteSpace(log))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(log));
                args.AddRange(new[] { "--log", log });
            }
            return targetInterop.ExecuteCommandAsync(vmacmctl, Vmac.Quote(args));
        }
    }
}
