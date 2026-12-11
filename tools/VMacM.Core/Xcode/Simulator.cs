// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace VMacM.Xcode
{
    /// <summary>
    /// The simulated devices of Xcode's Simulator, driven from Windows through simctl: start and
    /// stop them, take pictures and videos of their screens, install and start apps, open
    /// addresses, send test notifications, and set what a test needs of them.
    /// </summary>
    public static class Simulator
    {
        static RemoteCommand Simctl(string developerDir, params string[] args) =>
            MacEnvironment.Tool(developerDir, new[] { "/usr/bin/xcrun", "simctl" }.Concat(args).ToArray());

        static void Must(MacBridge bridge, string what, RemoteCommand c, int timeoutMs = 600000)
        {
            RemoteResult r = bridge.Run(c, timeoutMs);
            if (r.TimedOut)
                throw new VMacException($"{what} took too long in macOS.");
            if (!r.Ok)
                throw new VMacException($"{what} did not work: {(r.Errors + " " + r.Text).Trim()}");
        }

        /// <summary>
        /// Runs a command of simctl that asks the device for something. A device that started a
        /// moment ago is busy with its own start for minutes on an emulated processor, and simctl
        /// gives up on it after about 45 seconds ("Operation timed out"): the command runs up to
        /// three times then, with a pause between, before it counts as failed.
        /// </summary>
        static RemoteResult Ask(MacBridge bridge, RemoteCommand c, int timeoutMs, byte[] input = null)
        {
            RemoteResult r = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (attempt > 0)
                    System.Threading.Thread.Sleep(5000);
                r = bridge.Run(c, timeoutMs, input);
                if (r.Ok || r.TimedOut || (r.Errors + r.Text).IndexOf("timed out", StringComparison.OrdinalIgnoreCase) < 0)
                    break;
            }
            return r;
        }

        static string Why(RemoteResult r, AppleDevice sim) =>
            r.TimedOut || (r.Errors + r.Text).IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0
                ? $"{sim.Name} did not answer in time. It is slow for some minutes after its start: try again then."
                : (r.Errors + " " + r.Text).Trim();

        /// <summary>Starts the device where it is off; most of what follows needs it running.</summary>
        public static void EnsureBooted(MacBridge bridge, string developerDir, AppleDevice sim, Action<string> status) =>
            Devices.Boot(bridge, developerDir, sim, status);

        /// <summary>Shuts the device down; one that is off stays as it is.</summary>
        public static void Shutdown(MacBridge bridge, string developerDir, AppleDevice sim)
        {
            RemoteResult r = bridge.Run(Simctl(developerDir, "shutdown", sim.Id), 300000);
            if (!r.Ok && r.Errors.IndexOf("current state: Shutdown", StringComparison.Ordinal) < 0)
                throw new VMacException($"The Simulator could not shut {sim.Name} down: {r.Errors.Trim()}");
            sim.State = "Shutdown";
        }

        /// <summary>Erases the device's contents and settings, as a new device has them. It shuts down first.</summary>
        public static void Erase(MacBridge bridge, string developerDir, AppleDevice sim)
        {
            Shutdown(bridge, developerDir, sim);
            Must(bridge, $"Erasing {sim.Name}", Simctl(developerDir, "erase", sim.Id));
        }

        /// <summary>A picture of the device's screen as a PNG file on Windows.</summary>
        public static void Screenshot(MacBridge bridge, string developerDir, AppleDevice sim, string windowsFile)
        {
            string mac = $"/tmp/vmac-m-screenshot-{Guid.NewGuid():n}.png";
            try
            {
                Must(bridge, $"Taking a picture of {sim.Name}'s screen", Simctl(developerDir, "io", sim.Id, "screenshot", "--type=png", mac), 120000);
                MacFiles.Fetch(bridge, mac, windowsFile);
            }
            finally
            {
                bridge.Run(new RemoteCommand("/bin/rm", "-f", "--", mac), 30000);
            }
        }

        /// <summary>
        /// The command that records the device's screen into a file of macOS until it gets an
        /// interrupt (Ctrl+C), which ends the file properly. @codec is h264 or hevc.
        /// </summary>
        public static RemoteCommand RecordCommand(string developerDir, AppleDevice sim, string macFile, string codec) =>
            Simctl(developerDir, "io", sim.Id, "recordVideo", "--codec=" + codec, "--force", macFile);

        public static void OpenUrl(MacBridge bridge, string developerDir, AppleDevice sim, string url)
        {
            RemoteResult r = Ask(bridge, Simctl(developerDir, "openurl", sim.Id, url), 120000);
            if (!r.Ok)
                throw new VMacException($"Opening {url} in {sim.Name} did not work: {Why(r, sim)}");
        }

        /// <summary>Installs an app of Windows in the device: an .app folder built for the Simulator, or a ZIP file of one.</summary>
        public static void Install(MacBridge bridge, string developerDir, AppleDevice sim, string windowsApp)
        {
            string source = Path.GetFullPath(windowsApp).TrimEnd('\\');
            string ext = Path.GetExtension(source).ToLowerInvariant();
            bool bundle = Directory.Exists(source) && ext == ".app";
            bool packed = File.Exists(source) && (ext == ".zip" || ext == ".ipa");
            if (!bundle && !packed)
                throw new VMacException($"{source} is no app for the Simulator: name an .app folder that a build for the Simulator made, or a ZIP file of one.");
            string folder = $"/tmp/vmac-m-install-{Guid.NewGuid():n}";
            try
            {
                string mac = MacFiles.Send(bridge, source, folder);
                if (packed)
                {
                    // The app in the archive: at its top, or in an .ipa's Payload folder.
                    string found = bridge.MustRun("Unpacking the app", MacBridge.Shell(
                        "cd \"$1\" && /usr/bin/ditto -x -k \"$2\" unpacked && for a in unpacked/*.app unpacked/Payload/*.app; do [ -d \"$a\" ] && { echo \"$1/$a\"; exit 0; }; done; exit 3",
                        folder, mac), 600000).Trim();
                    mac = found;
                }
                Must(bridge, $"Installing {Path.GetFileName(source)} in {sim.Name}", Simctl(developerDir, "install", sim.Id, mac));
            }
            finally
            {
                bridge.Run(new RemoteCommand("/bin/rm", "-rf", "--", folder), 60000);
            }
        }

        public static void Uninstall(MacBridge bridge, string developerDir, AppleDevice sim, string bundleId) =>
            Must(bridge, $"Removing {bundleId} from {sim.Name}", Simctl(developerDir, "uninstall", sim.Id, bundleId), 120000);

        /// <summary>Starts an installed app; returns the process's number in macOS.</summary>
        public static string Launch(MacBridge bridge, string developerDir, AppleDevice sim, string bundleId, IEnumerable<string> arguments)
        {
            RemoteResult r = Ask(bridge, Simctl(developerDir, new[] { "launch", sim.Id, bundleId }.Concat(arguments).ToArray()), 300000);
            if (!r.Ok)
                throw new VMacException($"{sim.Name} did not start {bundleId}: {Why(r, sim)}");
            // "com.example.App: 12345"
            string said = r.Text.Trim();
            int colon = said.LastIndexOf(':');
            return colon >= 0 ? said.Substring(colon + 1).Trim() : said;
        }

        public static void Terminate(MacBridge bridge, string developerDir, AppleDevice sim, string bundleId) =>
            Must(bridge, $"Ending {bundleId} in {sim.Name}", Simctl(developerDir, "terminate", sim.Id, bundleId), 120000);

        /// <summary>Sends an app a test notification: @payload is the JSON a push service would deliver ({"aps": ...}).</summary>
        public static void Push(MacBridge bridge, string developerDir, AppleDevice sim, string bundleId, byte[] payload)
        {
            // The notification goes through a file in macOS: simctl reads one from its input only to the input's end, which it waits for.
            string text = System.Text.Encoding.UTF8.GetString(payload ?? new byte[0]);
            if (text.Length > 0 && text[0] == '\uFEFF')
                text = text.Substring(1);
            try
            {
                if (!Json.Parse(text).ContainsKey("aps"))
                    throw new VMacException("The notification's file has no \"aps\" entry: a notification is JSON such as {\"aps\":{\"alert\":\"Hello\"}}.");
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is NullReferenceException)
            {
                throw new VMacException("The notification's file holds no JSON: a notification is JSON such as {\"aps\":{\"alert\":\"Hello\"}}.");
            }
            RemoteCommand c = MacBridge.Shell(
                "f=$(/usr/bin/mktemp -t vmac-push) || exit 1; printf '%s' \"$1\" > \"$f\" && /usr/bin/xcrun simctl push \"$2\" \"$3\" \"$f\"; r=$?; /bin/rm -f \"$f\"; exit $r",
                text, sim.Id, bundleId);
            c.Env["DEVELOPER_DIR"] = developerDir;
            RemoteResult r = Ask(bridge, c, 180000);
            // simctl ends with 0 also where it could not read the notification: what it says tells.
            if (!r.Ok || r.Errors.IndexOf("An error was encountered", StringComparison.Ordinal) >= 0)
                throw new VMacException($"{sim.Name} did not take the notification for {bundleId}: {Why(r, sim)}");
        }

        /// <summary>The device's look: light or dark.</summary>
        public static void Appearance(MacBridge bridge, string developerDir, AppleDevice sim, string look) =>
            Must(bridge, $"Setting {sim.Name}'s appearance", Simctl(developerDir, "ui", sim.Id, "appearance", look), 120000);

        /// <summary>Where the device believes it is: "LATITUDE,LONGITUDE", or null for nowhere set.</summary>
        public static void Location(MacBridge bridge, string developerDir, AppleDevice sim, string place)
        {
            RemoteCommand c = place == null ? Simctl(developerDir, "location", sim.Id, "clear") : Simctl(developerDir, "location", sim.Id, "set", place);
            Must(bridge, $"Setting {sim.Name}'s location", c, 120000);
        }

        /// <summary>
        /// The command that streams a log until it is interrupted: macOS's own (@sim null), or a
        /// simulated device's. @process names one program; @predicate is a filter in the form
        /// macOS's log command takes; @level is default, info or debug.
        /// </summary>
        public static RemoteCommand LogCommand(string developerDir, AppleDevice sim, string process, string predicate, string level)
        {
            var args = new List<string> { "stream", "--style", "compact", "--level", level ?? "default" };
            if (!string.IsNullOrEmpty(process))
                args.AddRange(new[] { "--process", process });
            if (!string.IsNullOrEmpty(predicate))
                args.AddRange(new[] { "--predicate", predicate });
            return sim == null
                ? new RemoteCommand(new[] { "/usr/bin/log" }.Concat(args).ToArray())
                : Simctl(developerDir, new[] { "spawn", sim.Id, "log" }.Concat(args).ToArray());
        }
    }
}
