// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace VMacM.Xcode
{
    /// <summary>A simulated device of Xcode's Simulator, or a real device connected to the Mac.</summary>
    public sealed class AppleDevice
    {
        public string Id;
        public string Name;
        /// <summary>iOS, watchOS, tvOS, visionOS.</summary>
        public string Platform;
        public string OsVersion;
        /// <summary>Booted, Shutdown and the like for simulators; connected, available or unavailable for devices.</summary>
        public string State;
        public bool IsSimulator;

        public Destination Destination => new Destination
        {
            Kind = IsSimulator ? Destination.Kinds.Simulator : Destination.Kinds.Device,
            Id = Id,
        };

        public override string ToString() => $"{Name} ({Platform} {OsVersion}{(IsSimulator ? ", simulator" : "")})";
    }

    /// <summary>The Simulator's devices and the connected devices, from simctl and devicectl.</summary>
    public static class Devices
    {
        public static List<AppleDevice> Simulators(MacBridge bridge, string developerDir)
        {
            var list = new List<AppleDevice>();
            if (!MacEnvironment.IsXcode(developerDir))
                return list;
            string runtimesJson = bridge.MustRun("Listing the Simulator's runtimes",
                MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "simctl", "list", "-j", "runtimes"), 180000);
            var runtimes = new Dictionary<string, (string Platform, string Version)>();
            foreach (object o in Json.Parse(runtimesJson).List("runtimes"))
            {
                if (o is Dictionary<string, object> rt && rt.Str("identifier") is string id)
                    runtimes[id] = (rt.Str("platform") ?? PlatformOf(rt.Str("name")), rt.Str("version"));
            }
            string devicesJson = bridge.MustRun("Listing the Simulator's devices",
                MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "simctl", "list", "-j", "devices", "available"), 180000);
            var devices = Json.Parse(devicesJson).Obj("devices") ?? new Dictionary<string, object>();
            foreach (var kv in devices)
            {
                runtimes.TryGetValue(kv.Key, out var rt);
                foreach (object o in (kv.Value as System.Collections.IEnumerable)?.Cast<object>() ?? Enumerable.Empty<object>())
                {
                    if (!(o is Dictionary<string, object> d) || !d.Bool("isAvailable", true))
                        continue;
                    list.Add(new AppleDevice
                    {
                        Id = d.Str("udid"),
                        Name = d.Str("name"),
                        Platform = rt.Platform ?? PlatformOf(kv.Key),
                        OsVersion = rt.Version ?? VersionOf(kv.Key),
                        State = d.Str("state"),
                        IsSimulator = true,
                    });
                }
            }
            return list.OrderBy(d => d.Platform).ThenByDescending(d => ParseVersion(d.OsVersion)).ThenBy(d => d.Name).ToList();
        }

        static string PlatformOf(string runtime)
        {
            string r = runtime ?? "";
            if (r.Contains("watchOS"))
                return "watchOS";
            if (r.Contains("tvOS"))
                return "tvOS";
            if (r.Contains("xrOS") || r.Contains("visionOS"))
                return "visionOS";
            return "iOS";
        }

        static string VersionOf(string runtime)
        {
            // com.apple.CoreSimulator.SimRuntime.iOS-27-2
            string r = runtime ?? "";
            int dash = r.IndexOf('-');
            return dash < 0 ? "" : r.Substring(dash + 1).Replace('-', '.');
        }

        /// <summary>The real devices macOS knows: connected by USB, or paired before.</summary>
        public static List<AppleDevice> Connected(MacBridge bridge, string developerDir)
        {
            var list = new List<AppleDevice>();
            if (!MacEnvironment.IsXcode(developerDir))
                return list;
            RemoteResult r = bridge.Run(MacBridge.Shell(
                $"f=$(mktemp -t vmac-devices); DEVELOPER_DIR='{developerDir}' xcrun devicectl list devices --quiet --json-output \"$f\" >/dev/null 2>&1; " +
                "cat \"$f\"; rm -f \"$f\""), 180000);
            if (!r.Ok || r.Output.Length == 0)
                return list;
            var root = Json.Parse(r.Text);
            foreach (object o in root.Obj("result").List("devices"))
            {
                if (!(o is Dictionary<string, object> d))
                    continue;
                // devicectl's "properties" (Xcode 26 and later), else its older fields
                var p = d.Obj("properties");
                var hw = p.Obj("hardware") ?? d.Obj("hardwareProperties");
                var oldHw = d.Obj("hardwareProperties");
                var oldProps = d.Obj("deviceProperties");
                var conn = p.Obj("connection");
                var oldConn = d.Obj("connectionProperties");
                // devicectl lists the Simulator's devices too; they are destinations of their own (simulator:ID).
                string reality = hw.Str("reality") ?? oldHw.Str("reality");
                if (reality == "simulated" || d.Str("visibilityClass") == "simulators" ||
                    (oldProps.Str("provider") ?? "").IndexOf("CoreSimulator", StringComparison.Ordinal) >= 0)
                    continue;
                string pairing = conn.Str("pairingState") ?? oldConn.Str("pairingState") ?? "";
                string state = conn.Str("state") ?? oldConn.Str("tunnelState") ?? "";
                string transport = conn.Str("transportType") ?? oldConn.Str("transportType") ?? "";
                list.Add(new AppleDevice
                {
                    Id = hw.Str("udid") ?? oldHw.Str("udid") ?? d.Str("identifier"),
                    Name = p.Obj("state").Str("name") ?? oldProps.Str("name") ?? hw.Str("marketingName") ?? oldHw.Str("marketingName"),
                    Platform = hw.Str("platform") ?? oldHw.Str("platform") ?? "iOS",
                    OsVersion = p.Obj("software").Obj("osVersionNumber").Str("stringValue") ?? oldProps.Str("osVersionNumber"),
                    State = pairing != "paired" ? "not paired" : state == "connected" || transport == "wired" ? "connected" : state.Length > 0 ? state : "unavailable",
                    IsSimulator = false,
                });
            }
            return list;
        }

        /// <summary>A simulator by its identifier or name: where names repeat, the newest system's.</summary>
        public static AppleDevice FindSimulator(MacBridge bridge, string developerDir, string idOrName)
        {
            var all = Simulators(bridge, developerDir);
            AppleDevice d = all.FirstOrDefault(s => string.Equals(s.Id, idOrName, StringComparison.OrdinalIgnoreCase)) ??
                            all.Where(s => string.Equals(s.Name, idOrName, StringComparison.OrdinalIgnoreCase))
                               .OrderByDescending(s => ParseVersion(s.OsVersion)).FirstOrDefault();
            if (d == null)
                throw new VMacException($"The Simulator has no device \"{idOrName}\". \"vmacmctl xcode-destinations\" lists them.");
            return d;
        }

        static Version ParseVersion(string v) => System.Version.TryParse((v ?? "0") + (v != null && v.Contains('.') ? "" : ".0"), out Version x) ? x : new Version(0, 0);

        /// <summary>Starts a simulated device and waits until it has started.</summary>
        public static void Boot(MacBridge bridge, string developerDir, AppleDevice sim, Action<string> status)
        {
            if (sim.State == "Booted")
                return;
            status?.Invoke($"Starting the simulated {sim.Name}; the first start takes a few minutes");
            RemoteResult boot = bridge.Run(MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "simctl", "boot", sim.Id), 600000);
            if (!boot.Ok && !boot.Errors.Contains("current state: Booted"))
                throw new VMacException($"The Simulator could not start {sim.Name}: {boot.Errors.Trim()}");
            // Shows the device in the Simulator app, where someone is signed in to macOS.
            bridge.Run(MacEnvironment.Tool(developerDir, "/usr/bin/open", "-g", "-a", "Simulator", "--args", "-CurrentDeviceUDID", sim.Id), 60000);
            RemoteResult ready = bridge.Run(MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "simctl", "bootstatus", sim.Id, "-b"), 1800000);
            if (!ready.Ok)
                throw new VMacException($"The simulated {sim.Name} did not finish starting: {ready.Errors.Trim()}");
            sim.State = "Booted";
        }
    }
}
