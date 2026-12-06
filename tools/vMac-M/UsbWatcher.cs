// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using VMacM.Usb;

namespace VMacM.App
{
    /// <summary>
    /// Hears Windows tell of USB devices that arrive, and gives each running VM the devices of its
    /// list that just came: plugged in, or back from another VM or computer.
    /// </summary>
    sealed class UsbWatcher : NativeWindow, IDisposable
    {
        const int WM_DEVICECHANGE = 0x0219, DBT_DEVICEARRIVAL = 0x8000, DBT_DEVTYP_DEVICEINTERFACE = 5;
        // GUID_DEVINTERFACE_USB_DEVICE
        static readonly Guid UsbDevice = new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED");

        [StructLayout(LayoutKind.Sequential)]
        struct DevBroadcastDeviceInterface
        {
            public int Size;
            public int DeviceType;
            public int Reserved;
            public Guid ClassGuid;
            public short Name;
        }

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr RegisterDeviceNotification(IntPtr recipient, ref DevBroadcastDeviceInterface filter, int flags);

        [DllImport("user32.dll")]
        static extern bool UnregisterDeviceNotification(IntPtr handle);

        readonly AppHost host;
        readonly System.Windows.Forms.Timer settle = new System.Windows.Forms.Timer { Interval = 3000 };
        IntPtr registration;
        int busy;

        public UsbWatcher(AppHost host)
        {
            this.host = host;
            CreateHandle(new CreateParams { Parent = (IntPtr)(-3) }); // a message-only window: it gets the notifications it registers for
            var filter = new DevBroadcastDeviceInterface
            {
                Size = Marshal.SizeOf(typeof(DevBroadcastDeviceInterface)),
                DeviceType = DBT_DEVTYP_DEVICEINTERFACE,
                ClassGuid = UsbDevice,
            };
            registration = RegisterDeviceNotification(Handle, ref filter, 0);
            if (registration == IntPtr.Zero)
                Log.Warn("USB: Windows does not tell vMac-M of new devices");
            // Arrivals come in bursts, as usbipd-win takes a device or gives it back: one look after they settle.
            settle.Tick += (s, e) =>
            {
                settle.Stop();
                ConnectListed();
            };
            // VMs that ran on while the app was away, as Install.cmd updated it, get their devices again.
            settle.Start();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_DEVICECHANGE && m.WParam.ToInt64() == DBT_DEVICEARRIVAL)
            {
                settle.Stop();
                settle.Start();
            }
            base.WndProc(ref m);
        }

        void ConnectListed()
        {
            if (UsbDevices.Usbipd == null || Interlocked.Exchange(ref busy, 1) == 1)
                return;
            var vms = host.Sessions.All.Select(s => s.Vm).Where(v => v.IsRunning && v.Settings.UsbDevices.Count > 0).ToList();
            if (vms.Count == 0)
            {
                busy = 0;
                return;
            }
            var t = new Thread(() =>
            {
                try
                {
                    foreach (Vm vm in vms)
                    {
                        vm.Reload();
                        foreach (string note in UsbDevices.ConnectListed(vm))
                            Log.Warn($"{vm.Name}: {note}");
                    }
                }
                catch (Exception e) when (e is VMacException || e is System.IO.IOException)
                {
                    Log.Warn("USB: " + e.Message);
                }
                finally
                {
                    busy = 0;
                }
            }) { IsBackground = true, Name = "USB arrivals" };
            t.Start();
        }

        public void Dispose()
        {
            settle.Dispose();
            if (registration != IntPtr.Zero)
                UnregisterDeviceNotification(registration);
            registration = IntPtr.Zero;
            DestroyHandle();
        }
    }
}
