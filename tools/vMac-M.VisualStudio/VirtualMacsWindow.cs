// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace VMacM.VisualStudio
{
    /// <summary>The Virtual Macs tool window (View > Other Windows > Virtual Macs).</summary>
    [Guid(Guids.ToolWindow)]
    public sealed class VirtualMacsWindow : ToolWindowPane
    {
        public VirtualMacsWindow() : base(null)
        {
            Caption = "Virtual Macs";
            BitmapImageMoniker = KnownMonikers.VirtualMachineGroup;
            Content = new VirtualMacsControl();
        }

        public static void Show(AsyncPackage package)
        {
            package.JoinableTaskFactory.RunAsync(async () =>
            {
                ToolWindowPane window = await package.ShowToolWindowAsync(typeof(VirtualMacsWindow), 0, true, package.DisposalToken);
                if (window?.Frame is IVsWindowFrame frame)
                {
                    await package.JoinableTaskFactory.SwitchToMainThreadAsync();
                    frame.Show();
                }
            }).FileAndForget("vMacM/VirtualMacs/Show");
        }
    }
}
