// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using VMacM.Cli;
using VMacM.Usb;

namespace VMacM.Vmacmctl
{
    /// <summary>vmacmctl's commands for USB devices of this PC in macOS, through usbipd-win.</summary>
    static class UsbCommands
    {
        public static void Register(Cli.Program p)
        {
            p.Add("usb-list", "[VM] [-j]", "Lists this PC's USB devices: which VM has each, and which no VM can have.", List, ValueKind.Vm)
                .Opt("json", help: "JSON", shortName: "j");
            p.Add("usb-connect", "VM DEVICE [--always]",
                    "Gives a running VM a USB device of this PC: its bus ID, VID:PID or name. Windows can't use it meanwhile.",
                    Connect, ValueKind.Vm, ValueKind.Usb)
                .Opt("always", help: "the VM also takes it at each start, and as it is plugged in");
            p.Add("usb-disconnect", "VM DEVICE [--forget]", "Gives a USB device back to Windows.", Disconnect, ValueKind.Vm, ValueKind.Usb)
                .Opt("forget", help: "the VM no longer takes it at its start");
            p.Add("usb-unshare", "DEVICE", "Ends the sharing of a USB device with vMac-M's VMs: no VM takes it until it is connected again. " +
                    "A device that is kept for macOS, as an iPhone, is Windows' again only then. A device that is not plugged in goes by its name, or by the end of its ID.",
                    Unshare, ValueKind.Usb);
            p.Add("usb-bridge", "VM BUSID", "", Bridge, ValueKind.Vm, ValueKind.Text).Hidden = true;
            // Install.cmd's: every device goes back to Windows before the programs it runs from are replaced.
            p.Add("usb-release", "", "", Release).Hidden = true;
        }

        static string State(UsbDevice d) =>
            d.Vm != null ? "VM " + d.Vm :
            d.Client != null ? "USB/IP client " + d.Client :
            d.Shared ? (d.Kept ? "shared, kept for macOS" : "Windows (shared)") : "Windows";

        static string Note(UsbDevice d) =>
            d.Refusal != null ? "no VM can have it: " + d.Refusal :
            d.Warning != null ? d.Warning.Replace("It is a ", "a ").TrimEnd('.') : "";

        static int List(Args a)
        {
            List<UsbDevice> devices = UsbDevices.List();
            Vm vm = a.Positional.Count > 0 ? Vm.Get(a.Positional[0]) : null;
            if (vm != null)
            {
                var listed = vm.Settings.UsbDevices;
                devices = devices.Where(d => d.Vm == vm.Name || listed.Any(e => string.Equals(e.InstanceId, d.InstanceId, StringComparison.OrdinalIgnoreCase))).ToList();
            }
            if (a.Has("json"))
            {
                Output.Json(devices.Select(d => new Dictionary<string, object>
                {
                    ["busId"] = d.BusId ?? "",
                    ["vidPid"] = d.VidPid,
                    ["name"] = d.Name,
                    ["instanceId"] = d.InstanceId,
                    ["vm"] = d.Vm ?? "",
                    ["shared"] = d.Shared,
                    ["kept"] = d.Kept,
                    ["client"] = d.Client ?? "",
                    ["available"] = d.Refusal == null,
                    ["refusal"] = d.Refusal ?? "",
                    ["warning"] = d.Warning ?? "",
                    ["atStart"] = Vm.All(true).Where(v => v.Settings.UsbDevices.Any(e => string.Equals(e.InstanceId, d.InstanceId, StringComparison.OrdinalIgnoreCase)))
                        .Select(v => v.Name).ToList(),
                }).ToList());
                return 0;
            }
            if (vm != null && devices.Count == 0)
            {
                Console.WriteLine($"{vm.DisplayName} has no USB device of this PC, and takes none at its start. \"vmacmctl usb-list\" lists them all.");
                return 0;
            }
            Output.Table(new[] { "BUS ID", "VID:PID", "NAME", "WHERE", "NOTE" },
                devices.Select(d => (IList<string>)new[] { d.BusId ?? "-", d.VidPid, d.Name, State(d), Note(d) }));
            Console.WriteLine();
            Console.WriteLine("vmacmctl usb-connect VM DEVICE gives a running VM a device; --always also at each start.");
            if (devices.FirstOrDefault(d => d.IdEnd != null) is UsbDevice unplugged)
                Console.WriteLine($"A device that is not plugged in goes by the ID in its name, as in: vmacmctl usb-unshare {unplugged.IdEnd}");
            return 0;
        }

        static int Connect(Args a)
        {
            Vm vm = Vm.Get(a.Arg(0, "VM"));
            List<UsbDevice> devices = UsbDevices.List();
            UsbDevice d = UsbDevices.Find(devices, a.Arg(1, "DEVICE"));
            if (d.Warning != null && !a.Has("always"))
                Console.WriteLine(d.Warning);
            if (a.Has("always"))
            {
                if (d.Refusal != null)
                    throw new VMacException($"No VM can have {d.Name}: {d.Refusal}.");
                vm.Reload();
                if (!vm.Settings.UsbDevices.Any(e => string.Equals(e.InstanceId, d.InstanceId, StringComparison.OrdinalIgnoreCase)))
                {
                    // The name alone: the port that tells it apart today is another one tomorrow.
                    vm.Settings.UsbDevices.Add(new UsbDeviceEntry { InstanceId = d.InstanceId, VidPid = d.VidPid, Name = d.BareName ?? d.Name });
                    vm.Save();
                }
                Console.WriteLine($"{vm.DisplayName} takes {d.Name} at each start, and as it is plugged in while the VM runs.");
            }
            if (!vm.IsRunning)
            {
                if (!a.Has("always"))
                    throw new VMacException($"{vm.DisplayName} is not running. Start it, or add --always to give it the device at its next start.");
                UsbDevices.Share(d, s => Console.WriteLine(s + "..."));
                return 0;
            }
            UsbDevices.Connect(vm, d, s => Console.WriteLine(s + "..."));
            Console.WriteLine($"{vm.DisplayName} has {d.Name} now. Windows gets it back with: vmacmctl usb-disconnect {vm.Name} {d.BusId}" +
                (d.Kept ? " (Windows asks for administrator rights then)" : ""));
            return 0;
        }

        static int Disconnect(Args a)
        {
            Vm vm = Vm.Get(a.Arg(0, "VM"));
            string key = a.Arg(1, "DEVICE");
            // This PC's devices, where usbipd-win lists them: their ports, and the names that tell those of one name apart.
            List<UsbDevice> listed = UsbDevices.ListOrNone();
            // One device: of the ones the VM has now, or for --forget alone, of the ones it takes at its start.
            UsbDevice d = UsbDevices.TryFind(UsbDevices.Held(vm, listed), key, $"USB devices of {vm.DisplayName}");
            string forgot = null;
            if (a.Has("forget"))
            {
                vm.Reload();
                List<UsbDeviceEntry> entries = vm.Settings.UsbDevices;
                UsbDeviceEntry entry;
                if (d != null)
                {
                    entry = UsbDevices.EntryOf(entries, d, listed);
                    forgot = entry != null ? d.Name : null;
                }
                else
                {
                    List<UsbDevice> atStart = UsbDevices.AtStart(entries, listed);
                    UsbDevice named = UsbDevices.TryFind(atStart, key, $"USB devices that {vm.DisplayName} takes at its start");
                    entry = named != null ? entries[atStart.IndexOf(named)] : null;
                    forgot = named?.Name;
                }
                if (entry != null)
                {
                    entries.Remove(entry);
                    vm.Save();
                }
            }
            if (d == null)
            {
                if (forgot != null)
                {
                    Console.WriteLine($"{vm.DisplayName} no longer takes {forgot} at its start.");
                    return 0;
                }
                throw new VMacException($"{vm.DisplayName} does not have a USB device {key}. \"vmacmctl usb-list {vm.Name}\" lists its devices.");
            }
            bool back = UsbDevices.GiveBack(vm, d.InstanceId, s => Console.WriteLine(s + "..."));
            Console.WriteLine(back
                ? $"Windows has {d.Name} again." + (forgot != null ? $" {vm.DisplayName} no longer takes it at its start." : "")
                : $"{vm.DisplayName} no longer has {d.Name}. It stays shared, as a VM takes it at its start: Windows' apps can't use it. " +
                  $"\"vmacmctl usb-unshare {d.BusId}\" gives it back to them.");
            return 0;
        }

        static int Unshare(Args a)
        {
            UsbDevice d = UsbDevices.Find(UsbDevices.List(), a.Arg(0, "DEVICE"));
            if (!d.Shared)
            {
                Console.WriteLine($"{d.Name} is not shared: it is Windows'.");
                return 0;
            }
            UsbDevices.Unshare(d, s => Console.WriteLine(s + "..."));
            Console.WriteLine($"Windows has {d.Name} again." +
                (UsbDevices.Listed(d.InstanceId) ? " The VMs that take it at their start share it again the next time it is connected to one from here." : ""));
            return 0;
        }

        static int Bridge(Args a) => UsbDevices.Bridge(a.Arg(0, "VM"), a.Arg(1, "BUSID"));

        static int Release(Args a)
        {
            foreach (Vm vm in Vm.All(true).Where(v => v.IsRunning))
                foreach (UsbDevices.Connection c in UsbDevices.Connections(vm))
                {
                    UsbDevices.Disconnect(vm, c.InstanceId);
                    Console.WriteLine($"{vm.DisplayName} no longer has {c.Name}; vMac-M gives it back to the VM after the update where the VM takes it at its start.");
                }
            return 0;
        }
    }
}
