// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace VMacM
{
    /// <summary>
    /// vMac-M's plugin in the JetBrains IDEs of this Windows user: Rider, IntelliJ IDEA and the other
    /// IDEs of the IntelliJ Platform from version 2026.2 on, and Android Studio. An IDE loads the
    /// plugins in the "plugins" folder of its settings folder as it starts, and the plugin is one
    /// folder there, so nothing of the IDE itself changes and no IDE has to run.
    /// </summary>
    public static class JetBrainsSetup
    {
        /// <summary>The plugin's folder in an IDE's plugins folder, as the plugin's ZIP names it.</summary>
        public const string Folder = "vMac-M.JetBrains";

        /// <summary>In the plugin's folder: the SHA-256 of the ZIP it came from.</summary>
        const string Stamp = "vmac-m.sha256";

        static string Zip => Path.Combine(Paths.Bin, "vMac-M.JetBrains.zip");
        static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        sealed class Ide
        {
            public string Name;
            public string Settings;
            public string Plugins => Path.Combine(Settings, "plugins");
            public string Plugin => Path.Combine(Plugins, Folder);
        }

        // A settings folder is named PRODUCT + VERSION: Rider2026.3, IntelliJIdea2026.3, AndroidStudio2026.2.2.
        static readonly Regex SettingsFolder = new Regex(@"^(?<product>[A-Za-z]+?)(?<year>20\d\d)\.(?<release>\d+)(\.\d+)*$", RegexOptions.CultureInvariant);

        static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "IntelliJIdea", "IntelliJ IDEA" }, { "IdeaIC", "IntelliJ IDEA Community" }, { "PyCharmCE", "PyCharm Community" },
            { "AndroidStudio", "Android Studio" }, { "AndroidStudioPreview", "Android Studio Preview" },
        };

        /// <summary>
        /// The IDEs this Windows user has started at least once, by their settings folders:
        /// %APPDATA%\JetBrains\PRODUCT+VERSION for the IDEs of JetBrains, %APPDATA%\Google\AndroidStudio+VERSION
        /// for Android Studio. An IDE makes the folder at its first start, and "options" in it.
        /// </summary>
        static List<Ide> Ides(string roaming, bool anyVersion)
        {
            var list = new List<Ide>();
            foreach (string vendor in new[] { "JetBrains", "Google" })
            {
                string root = Path.Combine(roaming, vendor);
                if (!Directory.Exists(root))
                    continue;
                foreach (string dir in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    Match m = SettingsFolder.Match(Path.GetFileName(dir));
                    if (!m.Success || !Directory.Exists(Path.Combine(dir, "options")))
                        continue;
                    string product = m.Groups["product"].Value;
                    if (vendor == "Google" && !product.StartsWith("AndroidStudio", StringComparison.OrdinalIgnoreCase))
                        continue;
                    // The window of an IDE that runs on another computer: the plugin belongs into that IDE.
                    if (product.StartsWith("JetBrainsClient", StringComparison.OrdinalIgnoreCase) || product.IndexOf("Gateway", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;
                    int year = int.Parse(m.Groups["year"].Value), release = int.Parse(m.Groups["release"].Value);
                    // The plugin is made for the IntelliJ Platform 2026.2 (build 262) and later.
                    if (!anyVersion && (year < 2026 || (year == 2026 && release < 2)))
                        continue;
                    string name = Names.TryGetValue(product, out string known) ? known : product;
                    list.Add(new Ide { Name = name + " " + Path.GetFileName(dir).Substring(product.Length), Settings = dir });
                }
            }
            return list;
        }

        /// <summary>Whether this Windows user has a JetBrains IDE that takes the plugin.</summary>
        public static bool AnyIde => Ides(Roaming, false).Count > 0;

        /// <summary>
        /// Puts the plugin into each IDE that does not have this vMac-M's yet; says what happened. An
        /// IDE that runs takes it at its next start. One that runs with an older plugin keeps that
        /// until it is closed and this runs again.
        /// </summary>
        public static List<string> Install() => Install(Roaming, Zip);

        internal static List<string> Install(string roaming, string zip)
        {
            var notes = new List<string>();
            if (!File.Exists(zip))
                return notes;
            string hash = Sha256(zip);
            var done = new List<string>();
            foreach (Ide ide in Ides(roaming, false))
            {
                string stamp = Path.Combine(ide.Plugin, Stamp);
                if (File.Exists(stamp) && File.ReadAllText(stamp).Trim() == hash)
                    continue;
                // Unpacked outside the plugins folder first: an IDE that starts meanwhile finds no half plugin.
                string fresh = Path.Combine(ide.Settings, Folder + ".new");
                try
                {
                    DeleteFolder(fresh);
                    ZipFile.ExtractToDirectory(zip, fresh);
                    string unpacked = Path.Combine(fresh, Folder);
                    if (!Directory.Exists(Path.Combine(unpacked, "lib")))
                        throw new InvalidDataException(Path.GetFileName(zip) + " is not vMac-M's plugin");
                    File.WriteAllText(Path.Combine(unpacked, Stamp), hash);
                    Directory.CreateDirectory(ide.Plugins);
                    Remove(ide);
                    Directory.Move(unpacked, ide.Plugin);
                    done.Add(ide.Name);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException)
                {
                    notes.Add($"vMac-M's plugin did not go into {ide.Name}. Close {ide.Name} and run Install.cmd again ({e.Message.Trim()})");
                }
                finally
                {
                    TryDeleteFolder(fresh);
                }
            }
            if (done.Count > 0)
                notes.Add("These IDEs have vMac-M's plugin from their next start: " + string.Join(", ", done) + ".");
            Log.Info("JetBrains plugin: " + (done.Count > 0 ? string.Join(", ", done) : "nothing to do"));
            return notes;
        }

        /// <summary>Takes the plugin out of each IDE that has it; says what went wrong.</summary>
        public static List<string> Uninstall() => Uninstall(Roaming);

        internal static List<string> Uninstall(string roaming)
        {
            var notes = new List<string>();
            foreach (Ide ide in Ides(roaming, true))
            {
                if (!Directory.Exists(ide.Plugin))
                    continue;
                try
                {
                    Remove(ide);
                    Log.Info("JetBrains plugin removed from " + ide.Name);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    notes.Add($"vMac-M's plugin did not leave {ide.Name}. Close {ide.Name} and turn the developer tools off again ({e.Message.Trim()})");
                }
            }
            return notes;
        }

        /// <summary>
        /// Takes the plugin's folder away as a whole or not at all: a running IDE holds the plugin's
        /// files open, and Windows renames no folder with an open file in it.
        /// </summary>
        static void Remove(Ide ide)
        {
            if (!Directory.Exists(ide.Plugin))
                return;
            string old = Path.Combine(ide.Settings, Folder + ".old");
            DeleteFolder(old);
            Directory.Move(ide.Plugin, old);
            TryDeleteFolder(old);
        }

        static void DeleteFolder(string folder)
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }

        static void TryDeleteFolder(string folder)
        {
            try
            {
                DeleteFolder(folder);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // What is left goes with the next installation or removal.
            }
        }

        static string Sha256(string file)
        {
            using (var sha = SHA256.Create())
            using (FileStream s = File.OpenRead(file))
                return string.Concat(sha.ComputeHash(s).Select(b => b.ToString("x2")));
        }
    }
}
