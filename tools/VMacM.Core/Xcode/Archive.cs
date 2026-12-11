// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace VMacM.Xcode
{
    /// <summary>What an archive made: the archive in macOS, and the files it exported to Windows.</summary>
    public sealed class ArchiveOutcome
    {
        public BuildOutcome Build;
        /// <summary>The .xcarchive in macOS; Xcode's Organizer lists it.</summary>
        public string MacArchive;
        /// <summary>The exported files, on Windows: an .ipa, a zipped .app, a .pkg.</summary>
        public List<string> Files = new List<string>();
        /// <summary>What to know of the export, such as the way it was packed.</summary>
        public List<string> Notes = new List<string>();
    }

    /// <summary>
    /// Archives a scheme in macOS (xcodebuild archive) and brings what Xcode exports of the archive
    /// to Windows (xcodebuild -exportArchive): an .ipa for a device, the app or an installer package
    /// for the Mac. The archive stays in macOS, where Xcode's Organizer finds it.
    /// </summary>
    public static class XcodeArchive
    {
        /// <summary>The ways Xcode exports an archive, as its export options name them.</summary>
        public static readonly string[] Methods =
        {
            "debugging", "release-testing", "app-store-connect", "enterprise", "developer-id", "mac-application",
        };

        /// <summary>
        /// Archives @r's scheme and exports the archive by @method into @outFolder on Windows.
        /// @exportOptions names a property list of export options on Windows, where the person has
        /// one; without it the options are the method alone, with Xcode's signing of the archive.
        /// </summary>
        public static ArchiveOutcome Run(MacBridge bridge, MacPathMap map, BuildRequest r, string method, string exportOptions, string outFolder,
            string developerDir, string home, Action<string> onLine, TextWriter rawLog = null, CancellationToken cancel = default)
        {
            if (!MacEnvironment.IsXcode(developerDir))
                throw new VMacException("An archive needs Xcode in macOS; it has only the command line tools.");
            if (Array.IndexOf(Methods, method) < 0)
                throw new VMacException($"\"{method}\" is no way to export an archive. Use one of: {string.Join(", ", Methods)}.");
            if (exportOptions != null && !File.Exists(exportOptions))
                throw new VMacException($"There is no {exportOptions}.");
            string folder = $"{r.Project.DerivedData(home)}/Archives";
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string name = Safe(r.Scheme ?? r.Project.Name);
            var outcome = new ArchiveOutcome { MacArchive = $"{folder}/{name}-{stamp}.xcarchive" };
            string exported = $"{folder}/{name}-{stamp}-export";

            var archive = new BuildRequest
            {
                Project = r.Project, Scheme = r.Scheme, Configuration = r.Configuration, Destination = r.Destination,
                Action = "archive", Xcode = r.Xcode, Verbose = r.Verbose,
            };
            archive.ExtraArguments.AddRange(r.ExtraArguments);
            archive.ExtraArguments.AddRange(new[] { "-archivePath", outcome.MacArchive });
            outcome.Build = XcodeBuild.Run(bridge, map, archive, developerDir, home, onLine, rawLog, cancel);
            if (!outcome.Build.Succeeded)
                return outcome;

            // The export's options: the person's own, or the method alone.
            string options = $"{folder}/{name}-{stamp}-options.plist";
            byte[] plist = exportOptions != null
                ? File.ReadAllBytes(exportOptions)
                : Encoding.UTF8.GetBytes(
                    "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                    "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n" +
                    $"<plist version=\"1.0\"><dict><key>method</key><string>{method}</string></dict></plist>\n");
            RemoteResult wrote = bridge.Run(MacBridge.Shell("/bin/cat > \"$1\"", options), 60000, plist);
            if (!wrote.Ok)
                throw new VMacException($"macOS did not take the export options: {wrote.Errors.Trim()}");

            RemoteCommand export = MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "xcodebuild", "-exportArchive",
                "-archivePath", outcome.MacArchive, "-exportPath", exported, "-exportOptionsPlist", options);
            if (r.Destination.Kind != Destination.Kinds.Mac)
                export.Argv.Add("-allowProvisioningUpdates");
            export.Cwd = r.Project.MacFolder;
            onLine($"Exporting the archive ({method})");
            // What the export says is held back until it is clear whether the app goes out as the archive holds
            // it: an export that could not sign is no error then, and its lines would count as one in an editor.
            var said = new List<string>();
            BuildOutcome exportOutcome = XcodeBuild.RunCommand(bridge, map, export, r.Verbose, said.Add, rawLog, cancel);
            outcome.Build.Diagnostics.AddRange(exportOutcome.Diagnostics);
            outcome.Build.Time += exportOutcome.Time;
            outcome.Build.Cancelled = exportOutcome.Cancelled;
            if (exportOutcome.Cancelled)
            {
                said.ForEach(onLine);
                return outcome;
            }
            if (exportOutcome.Succeeded)
            {
                said.ForEach(onLine);
            }
            else
            {
                // Xcode signs an export anew, which takes an Apple Account in Xcode or a profile the
                // options name. An archive for debugging is signed as it was built: its app goes into
                // an .ipa (or a ZIP file, for the Mac) as it is, which a device with that profile takes.
                if (method != "debugging" && method != "mac-application")
                {
                    said.ForEach(onLine);
                    outcome.Build.ExitCode = exportOutcome.ExitCode;
                    return outcome;
                }
                outcome.Build.Diagnostics.RemoveAll(d => exportOutcome.Diagnostics.Contains(d));
                bool mac = r.Destination.Kind == Destination.Kinds.Mac ||
                           r.Destination.Kind == Destination.Kinds.Generic && string.Equals(r.Destination.Platform, "macOS", StringComparison.OrdinalIgnoreCase);
                string pack = mac
                    ? "cd \"$1/Products/Applications\" && for a in *.app; do [ -d \"$a\" ] || exit 3; /usr/bin/ditto -c -k --keepParent \"$a\" \"$2/${a%.app}.zip\"; done"
                    : "cd \"$1/Products/Applications\" && for a in *.app; do [ -d \"$a\" ] || exit 3; t=$(/usr/bin/mktemp -d) && /bin/mkdir \"$t/Payload\" && " +
                      "/bin/cp -R \"$a\" \"$t/Payload/\" && (cd \"$t\" && /usr/bin/zip -q -r -y \"$2/${a%.app}.ipa\" Payload) && /bin/rm -rf \"$t\"; done";
                RemoteResult packed = bridge.Run(MacBridge.Shell("/bin/mkdir -p \"$2\" && " + pack, outcome.MacArchive, exported), 1800000);
                if (!packed.Ok)
                {
                    said.ForEach(onLine);
                    outcome.Build.ExitCode = exportOutcome.ExitCode;
                    outcome.Build.Diagnostics.AddRange(exportOutcome.Diagnostics);
                    return outcome;
                }
                string why = exportOutcome.Diagnostics.Where(d => d.Severity == "error").Select(d => d.Message).FirstOrDefault();
                outcome.Notes.Add((mac
                    ? "Xcode did not sign the export anew, so the app is packed as the archive holds it"
                    : "Xcode did not sign the export anew, so the app is packed into the .ipa as the archive holds it, with the signature of the build") +
                    (why != null ? $" (Xcode said: {why.Trim().TrimEnd('.')})." : "."));
            }

            Directory.CreateDirectory(outFolder);
            foreach ((string file, long size) in MacFiles.List(bridge, exported))
            {
                if (size >= 0 && !IsProduct(file))
                    continue;
                string mac = exported + "/" + file;
                string windows = Path.Combine(outFolder, file);
                if (size < 0)
                {
                    // A bundle is a folder: it comes as a ZIP file, which keeps its links and the marks of its programs.
                    if (!file.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                        continue;
                    mac = exported + "/" + file.Substring(0, file.Length - 4) + ".zip";
                    windows = Path.Combine(outFolder, file.Substring(0, file.Length - 4) + ".zip");
                    bridge.MustRun("Packing the app", MacBridge.Shell("cd \"$1\" && /usr/bin/ditto -c -k --keepParent \"$2\" \"$3\"", exported, file, mac), 1800000);
                }
                MacFiles.Fetch(bridge, mac, windows);
                if (!outcome.Files.Contains(windows))
                    outcome.Files.Add(windows);
            }
            if (outcome.Files.Count == 0)
            {
                outcome.Build.ExitCode = 1;
                outcome.Notes.Add("The export made no file to bring to Windows.");
            }
            return outcome;
        }

        /// <summary>
        /// What a scheme is archived for where nobody says: the platform its app builds for, as
        /// xcodebuild's build settings name it, and this Mac for a Mac app.
        /// </summary>
        public static Destination DestinationOf(MacBridge bridge, BuildRequest r, string developerDir, string home)
        {
            RemoteCommand c = XcodeBuild.Command(new BuildRequest
            {
                Project = r.Project, Scheme = r.Scheme, Configuration = r.Configuration, Destination = Destination.Mac, Action = "-showBuildSettings",
            }, developerDir, home);
            // The scheme's own platform: no destination is named.
            int at = c.Argv.IndexOf("-destination");
            if (at >= 0)
                c.Argv.RemoveRange(at, 2);
            c.Argv.Insert(c.Argv.Count - 1, "-json");
            c.Argv.Remove("-hideShellScriptEnvironment");
            RemoteResult result = bridge.Run(c, 600000);
            int start = result.Text.IndexOf('[');
            if (!result.Ok || start < 0)
                return Destination.Mac;
            var targets = (Json.ParseAny(result.Text.Substring(start)) as System.Collections.IEnumerable)?.Cast<object>()
                .OfType<Dictionary<string, object>>().Select(t => t.Obj("buildSettings")).Where(b => b != null).ToList() ?? new List<Dictionary<string, object>>();
            Dictionary<string, object> app = targets.FirstOrDefault(b => (b.Str("PRODUCT_TYPE") ?? "").StartsWith("com.apple.product-type.application", StringComparison.Ordinal)) ??
                                             targets.FirstOrDefault();
            switch (app?.Str("PLATFORM_NAME"))
            {
                case "iphoneos":
                case "iphonesimulator":
                    return new Destination { Kind = Destination.Kinds.Generic, Platform = "iOS" };
                case "appletvos":
                case "appletvsimulator":
                    return new Destination { Kind = Destination.Kinds.Generic, Platform = "tvOS" };
                case "watchos":
                case "watchsimulator":
                    return new Destination { Kind = Destination.Kinds.Generic, Platform = "watchOS" };
                case "xros":
                case "xrsimulator":
                    return new Destination { Kind = Destination.Kinds.Generic, Platform = "visionOS" };
                default:
                    return Destination.Mac;
            }
        }

        /// <summary>What an export makes that a person installs or uploads; Xcode's own notes of the export stay in macOS.</summary>
        static bool IsProduct(string file)
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            return ext == ".ipa" || ext == ".pkg" || ext == ".zip" || ext == ".dmg";
        }

        static string Safe(string name) => new string(name.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '_').ToArray());
    }
}
