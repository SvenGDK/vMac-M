// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace VMacM
{
    /// <summary>
    /// A vmacfile: the description of a template, as a YAML file. "vmacmctl build" makes the
    /// template of it: macOS from an IPSW or a clone of another template, an account, settings,
    /// Homebrew packages, Xcode, simulator runtimes, a CI runner, files, and scripts of its own.
    /// </summary>
    public sealed class Vmacfile
    {
        public string File;
        public string Name, DisplayName, Description;
        /// <summary>"ipsw", or the template or VM this one starts as a clone of.</summary>
        public string From = "ipsw";
        public bool Linked = true;
        public string Ipsw;
        public int Cpus, MemoryMiB, DiskGiB = 256;
        public string Resolution;
        public bool Template = true;
        public bool Clean = true;

        public sealed class UserSpec
        {
            public string Name, FullName, Password;
            public bool Admin = true, AutoLogin = true;
            public int Line;
        }

        public sealed class SettingsSpec
        {
            public string Timezone, ComputerName;
            public bool? RemoteLogin, ScreenLock, PasswordlessSudo, Spotlight;
        }

        public sealed class BrewSpec
        {
            public List<string> Taps = new List<string>(), Packages = new List<string>(), Casks = new List<string>();
        }

        public sealed class XcodeSpec
        {
            /// <summary>An Xcode .xip file of Windows to unpack into /Applications.</summary>
            public string Xip;
            /// <summary>The app to select where no .xip is unpacked: a path in macOS.</summary>
            public string App;
            public bool AcceptLicense = true, FirstLaunch = true;
            /// <summary>Platforms whose simulator runtime Xcode downloads: iOS, tvOS, watchOS, visionOS.</summary>
            public List<string> Simulators = new List<string>();
            /// <summary>Simulator runtime images (.dmg) of Windows to add.</summary>
            public List<string> Runtimes = new List<string>();
        }

        public sealed class CopySpec
        {
            public string From, To, Owner;
            public int Line;
        }

        public sealed class Step
        {
            public string Name, Script, As;
            public int TimeoutSeconds = 3600;
            public Dictionary<string, string> Env = new Dictionary<string, string>();
            public int Line;
        }

        public UserSpec User;
        public SettingsSpec Settings = new SettingsSpec();
        public Dictionary<string, string> Env = new Dictionary<string, string>();
        public BrewSpec Homebrew;
        public XcodeSpec Xcode;
        /// <summary>The runner software to install: a version, or "latest"; null: none.</summary>
        public string GitHubRunner, GitLabRunner;
        public List<CopySpec> Copies = new List<CopySpec>();
        public List<Step> Steps = new List<Step>();
        public List<string> WarmSimulators = new List<string>();

        public static readonly string[] Platforms = { "iOS", "tvOS", "watchOS", "visionOS" };

        static readonly Regex UserName = new Regex(@"^[a-z_][a-z0-9_-]{0,30}\z");

        /// <summary>Reads and checks a vmacfile. A mistake is named with the file and its line.</summary>
        public static Vmacfile Load(string file)
        {
            if (!System.IO.File.Exists(file))
                throw new VMacException($"There is no file {file}.");
            file = Path.GetFullPath(file);
            try
            {
                return Read(file, Yaml.Parse(System.IO.File.ReadAllText(file)));
            }
            catch (YamlException e)
            {
                throw new VMacException($"{Path.GetFileName(file)}, line {e.Line}: {e.Reason}");
            }
        }

        /// <summary>A path of Windows in the file: whole, or from the folder of the vmacfile.</summary>
        string HostPath(string value, int line, bool folderToo = false)
        {
            string path;
            try
            {
                path = Path.GetFullPath(Path.IsPathRooted(value) ? value : Path.Combine(Path.GetDirectoryName(File), value));
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
                throw new YamlException(line, $"\"{value}\" is no path of a file on Windows.");
            }
            if (!System.IO.File.Exists(path) && !(folderToo && Directory.Exists(path)))
                throw new YamlException(line, $"There is no file {path}.");
            return path;
        }

        /// <summary>16G, 16GB, 16384M or 16384 (MB) as MB; 256G or 256 as GB for @gigabytes.</summary>
        static int Size(YamlNode n, string key, bool gigabytes)
        {
            string s = n.Str(key);
            if (s == null)
                return 0;
            Match m = Regex.Match(s.Trim(), @"^(\d+)\s*([GgMm])?[Bb]?\z");
            if (!m.Success)
                throw new YamlException(n[key].Line, $"\"{key}\" takes a size such as {(gigabytes ? "256G" : "16G")}, not \"{s}\".");
            if (!long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long v) || v > 64L * 1024 * 1024)
                throw new YamlException(n[key].Line, $"\"{key}\": {s} is no size a VM can have.");
            bool g = m.Groups[2].Success ? char.ToUpperInvariant(m.Groups[2].Value[0]) == 'G' : gigabytes;
            long result = gigabytes ? (g ? v : v / 1024) : (g ? v * 1024 : v);
            if (result <= 0 || result > 4 * 1024 * 1024)
                throw new YamlException(n[key].Line, $"\"{key}\": {s} is no size a VM can have.");
            return (int)result;
        }

        static string Secret(string value, int line, string what)
        {
            if (value != null && value.StartsWith("env:", StringComparison.OrdinalIgnoreCase))
            {
                string name = value.Substring(4).Trim();
                return Environment.GetEnvironmentVariable(name) ??
                       throw new YamlException(line, $"The environment variable {name}, which {what} names, is not set." + Wsl.VariableHint(name));
            }
            return value;
        }

        static Vmacfile Read(string file, YamlNode root)
        {
            root.Only("A vmacfile", "name", "display-name", "description", "from", "linked", "ipsw", "cpus", "memory", "disk", "resolution", "template",
                "user", "settings", "env", "homebrew", "xcode", "runner", "copy", "run", "warm", "clean");
            var f = new Vmacfile { File = file };
            f.Name = root.Str("name") ?? throw new YamlException(root.Line, "A vmacfile names its template: \"name: xcode-27\".");
            if (!Vm.ValidName(f.Name) || f.Name.Length > 26)
                throw new YamlException(root["name"].Line, "\"name\" has up to 26 letters (A to Z), digits and hyphens.");
            f.DisplayName = root.Str("display-name");
            f.Description = root.Str("description");
            f.From = root.Str("from", "ipsw");
            f.Linked = root.Bool("linked", true);
            f.Ipsw = root.Str("ipsw");
            bool fromIpsw = string.Equals(f.From, "ipsw", StringComparison.OrdinalIgnoreCase);
            if (fromIpsw)
                f.From = "ipsw";
            if (f.Ipsw != null && !fromIpsw)
                throw new YamlException(root["ipsw"].Line, "\"ipsw\" goes with \"from: ipsw\": a clone of a template installs no macOS.");
            if (string.Equals(f.Ipsw, "latest", StringComparison.OrdinalIgnoreCase))
                f.Ipsw = "latest";
            else if (f.Ipsw != null)
                f.Ipsw = f.HostPath(f.Ipsw, root["ipsw"].Line);
            f.Cpus = root.Int("cpus", 0, 1, 256);
            f.MemoryMiB = Size(root, "memory", false);
            if (f.MemoryMiB != 0 && f.MemoryMiB < 4096)
                throw new YamlException(root["memory"].Line, "macOS needs 4 GB of memory at least.");
            int disk = Size(root, "disk", true);
            if (disk != 0)
            {
                if (!fromIpsw)
                    throw new YamlException(root["disk"].Line, "\"disk\" goes with \"from: ipsw\": a clone has the disk of what it is a clone of.");
                if (disk < 64)
                    throw new YamlException(root["disk"].Line, "macOS and Xcode need a disk of 64 GB at least.");
                f.DiskGiB = disk;
            }
            f.Resolution = root.Str("resolution");
            if (f.Resolution != null && !Regex.IsMatch(f.Resolution, @"^\d{3,5}x\d{3,5}\z"))
                throw new YamlException(root["resolution"].Line, "\"resolution\" is a size such as 1920x1080.");
            f.Template = root.Bool("template", true);
            f.Clean = root.Bool("clean", true);

            if (root.Has("user"))
            {
                YamlNode u = root["user"];
                u.Only("\"user\"", "name", "full-name", "password", "admin", "auto-login");
                var user = new UserSpec { Line = u.Line };
                user.Name = u.Str("name") ?? throw new YamlException(u.Line, "\"user\" needs a \"name\": the account's short name, such as ci.");
                if (!UserName.IsMatch(user.Name) || user.Name == "root")
                    throw new YamlException(u["name"].Line, "A user's name has small letters, digits, - and _, begins with a letter, and is not root.");
                user.FullName = u.Str("full-name", user.Name);
                user.Password = Secret(u.Str("password"), u.Line, "\"password\"") ??
                                throw new YamlException(u.Line, "\"user\" needs a \"password\": the text itself, or env:NAME for an environment variable of Windows.");
                if (user.Password.Length == 0)
                    throw new YamlException(u.Line, "The user's password is empty.");
                user.Admin = u.Bool("admin", true);
                user.AutoLogin = u.Bool("auto-login", true);
                f.User = user;
            }
            else if (fromIpsw)
                throw new YamlException(root.Line, "A macOS installed from an IPSW has no account yet: give the vmacfile a \"user\" with \"name\" and \"password\".");

            if (root.Has("settings"))
            {
                YamlNode s = root["settings"];
                s.Only("\"settings\"", "timezone", "computer-name", "remote-login", "screen-lock", "sudo-without-password", "spotlight");
                f.Settings.Timezone = s.Str("timezone");
                f.Settings.ComputerName = s.Str("computer-name");
                if (s.Has("remote-login"))
                    f.Settings.RemoteLogin = s.Bool("remote-login", false);
                if (s.Has("screen-lock"))
                    f.Settings.ScreenLock = s.Bool("screen-lock", false);
                if (s.Has("sudo-without-password"))
                    f.Settings.PasswordlessSudo = s.Bool("sudo-without-password", false);
                if (s.Has("spotlight"))
                    f.Settings.Spotlight = s.Bool("spotlight", true);
            }

            f.Env = Variables(root, "env");

            if (root.Has("homebrew"))
            {
                YamlNode h = root["homebrew"];
                f.Homebrew = new BrewSpec();
                // "homebrew: true" installs Homebrew alone.
                if (h.IsText)
                {
                    if (!h.AsBool("homebrew"))
                        f.Homebrew = null;
                }
                else if (!h.IsEmpty)
                {
                    h.Only("\"homebrew\"", "taps", "packages", "casks");
                    f.Homebrew.Taps = h.Strings("taps");
                    f.Homebrew.Packages = h.Strings("packages");
                    f.Homebrew.Casks = h.Strings("casks");
                    foreach (string list in new[] { "taps", "packages", "casks" })
                        foreach (string name in h.Strings(list))
                            if (!Regex.IsMatch(name, @"^[A-Za-z0-9][A-Za-z0-9@+._/-]*\z"))
                                throw new YamlException(h[list].Line, $"\"{name}\" is no name of a Homebrew package.");
                }
            }

            if (root.Has("xcode"))
            {
                YamlNode x = root["xcode"];
                x.Only("\"xcode\"", "xip", "app", "accept-license", "first-launch", "simulators", "simulator-runtimes");
                f.Xcode = new XcodeSpec();
                if (x.Str("xip") is string xip)
                {
                    f.Xcode.Xip = f.HostPath(xip, x["xip"].Line);
                    if (!f.Xcode.Xip.EndsWith(".xip", StringComparison.OrdinalIgnoreCase))
                        throw new YamlException(x["xip"].Line, "\"xip\" names an Xcode .xip file, as Apple's developer downloads give it.");
                }
                f.Xcode.App = x.Str("app");
                if (f.Xcode.App != null && !f.Xcode.App.StartsWith("/", StringComparison.Ordinal))
                    throw new YamlException(x["app"].Line, "\"app\" is Xcode's path in macOS, such as /Applications/Xcode.app.");
                f.Xcode.AcceptLicense = x.Bool("accept-license", true);
                f.Xcode.FirstLaunch = x.Bool("first-launch", true);
                foreach (string p in x.Strings("simulators"))
                {
                    string known = Platforms.FirstOrDefault(k => string.Equals(k, p, StringComparison.OrdinalIgnoreCase)) ??
                                   throw new YamlException(x["simulators"].Line, $"\"simulators\" lists platforms: {string.Join(", ", Platforms)}; not \"{p}\".");
                    f.Xcode.Simulators.Add(known);
                }
                foreach (YamlNode r in x.List("simulator-runtimes"))
                {
                    if (!r.IsText)
                        throw new YamlException(r.Line, "\"simulator-runtimes\" lists .dmg files.");
                    f.Xcode.Runtimes.Add(f.HostPath(r.Text, r.Line));
                }
            }

            if (root.Has("runner"))
            {
                YamlNode r = root["runner"];
                r.Only("\"runner\"", "github", "gitlab");
                f.GitHubRunner = RunnerVersion(r, "github");
                f.GitLabRunner = RunnerVersion(r, "gitlab");
            }

            foreach (YamlNode c in root.List("copy"))
            {
                c.Only("An entry of \"copy\"", "from", "to", "owner");
                var copy = new CopySpec { Line = c.Line };
                copy.From = f.HostPath(c.Str("from") ?? throw new YamlException(c.Line, "An entry of \"copy\" needs \"from\": a file or folder of Windows."), c.Line, true);
                copy.To = c.Str("to") ?? throw new YamlException(c.Line, "An entry of \"copy\" needs \"to\": the place in macOS.");
                if (!copy.To.StartsWith("/", StringComparison.Ordinal) && !copy.To.StartsWith("~/", StringComparison.Ordinal))
                    throw new YamlException(c["to"].Line, "\"to\" is a whole path of macOS, or one from the user's home with ~/ before it.");
                copy.Owner = c.Str("owner");
                f.Copies.Add(copy);
            }

            foreach (YamlNode s in root.List("run"))
            {
                var step = new Step { Line = s.Line };
                if (s.IsText)
                    step.Script = s.Text;
                else
                {
                    s.Only("A step of \"run\"", "name", "run", "script", "script-file", "as", "timeout", "env");
                    step.Name = s.Str("name");
                    int given = new[] { "run", "script", "script-file" }.Count(s.Has);
                    if (given != 1)
                        throw new YamlException(s.Line, "A step of \"run\" has one of \"run\" or \"script\" (the commands) or \"script-file\" (a file of Windows).");
                    step.Script = s.Str("run") ?? s.Str("script");
                    if (s.Str("script-file") is string sf)
                        step.Script = System.IO.File.ReadAllText(f.HostPath(sf, s["script-file"].Line));
                    step.As = s.Str("as");
                    if (step.As != null && step.As != "root" && step.As != "user")
                        throw new YamlException(s["as"].Line, "\"as\" takes user (the account of the vmacfile) or root.");
                    step.TimeoutSeconds = s.Int("timeout", 3600, 1, 7 * 86400);
                    step.Env = Variables(s, "env");
                }
                if (string.IsNullOrWhiteSpace(step.Script))
                    throw new YamlException(s.Line, "A step of \"run\" is empty.");
                step.Script = step.Script.Replace("\r\n", "\n");
                f.Steps.Add(step);
            }

            if (root.Has("warm"))
            {
                YamlNode w = root["warm"];
                w.Only("\"warm\"", "simulators");
                f.WarmSimulators = w.Strings("simulators");
            }
            return f;
        }

        static string RunnerVersion(YamlNode r, string key)
        {
            string v = r.Str(key);
            if (v == null)
                return null;
            switch (v.ToLowerInvariant())
            {
                case "true": case "yes": case "on": case "latest": return "latest";
                case "false": case "no": case "off": return null;
            }
            v = v.TrimStart('v', 'V');
            if (!Regex.IsMatch(v, @"^\d+\.\d+\.\d+\z"))
                throw new YamlException(r[key].Line, $"\"{key}\" takes latest or a version such as 2.339.0, not \"{r.Str(key)}\".");
            return v;
        }

        static Dictionary<string, string> Variables(YamlNode parent, string key)
        {
            var d = new Dictionary<string, string>();
            YamlNode n = parent[key];
            if (n == null || n.IsEmpty)
                return d;
            if (!n.IsMap)
                throw new YamlException(n.Line, $"\"{key}\" lists variables as \"NAME: value\" lines.");
            foreach (var p in n.Pairs)
            {
                if (!Regex.IsMatch(p.Key, @"^[A-Za-z_][A-Za-z0-9_]*\z"))
                    throw new YamlException(p.Value.Line, $"\"{p.Key}\" is no name of an environment variable.");
                if (p.Value.IsList || p.Value.IsMap)
                    throw new YamlException(p.Value.Line, $"The variable {p.Key} takes one value.");
                d[p.Key] = Secret(p.Value.Text ?? "", p.Value.Line, "the variable " + p.Key);
            }
            return d;
        }

        /// <summary>What the build will do, one line for each step: for --check, and for the person who reads along.</summary>
        public List<string> Plan()
        {
            var plan = new List<string>();
            plan.Add(From == "ipsw"
                ? $"Install macOS from {(Ipsw == null ? "the IPSW vMac-M downloads (macOS " + Installer.MacosVersion + ")" : Ipsw)}"
                : $"Make a {(Linked ? "linked clone" : "copy")} of {From}");
            if (User != null)
                plan.Add($"Make the account {User.Name}{(User.Admin ? ", an administrator" : "")}{(User.AutoLogin ? ", signed in at each start" : "")}, with no first-run assistant");
            var s = new List<string>();
            if (Settings.Timezone != null) s.Add("time zone " + Settings.Timezone);
            if (Settings.ComputerName != null) s.Add("computer name " + Settings.ComputerName);
            if (Settings.RemoteLogin != null) s.Add("Remote Login " + (Settings.RemoteLogin.Value ? "on" : "off"));
            if (Settings.ScreenLock != null) s.Add("screen lock " + (Settings.ScreenLock.Value ? "on" : "off"));
            if (Settings.PasswordlessSudo != null) s.Add("sudo " + (Settings.PasswordlessSudo.Value ? "without a password" : "with a password"));
            if (Settings.Spotlight != null) s.Add("Spotlight's index " + (Settings.Spotlight.Value ? "on" : "off"));
            if (s.Count > 0)
                plan.Add("Settings: " + string.Join(", ", s));
            if (Xcode != null)
            {
                if (Xcode.Xip != null)
                    plan.Add($"Unpack Xcode from {Xcode.Xip}");
                plan.Add("Xcode: " + string.Join(", ", new[] { "select it", Xcode.AcceptLicense ? "accept its license" : null, Xcode.FirstLaunch ? "run its first launch" : null }.Where(x => x != null)));
                foreach (string p in Xcode.Simulators)
                    plan.Add($"Download the simulator runtime of {p}");
                foreach (string r in Xcode.Runtimes)
                    plan.Add($"Add the simulator runtime {r}");
            }
            if (Homebrew != null)
            {
                var all = Homebrew.Packages.Concat(Homebrew.Casks).ToList();
                plan.Add("Homebrew" + (all.Count > 0 ? ": " + string.Join(", ", all) : ""));
            }
            if (GitHubRunner != null)
                plan.Add($"GitHub Actions runner ({GitHubRunner})");
            if (GitLabRunner != null)
                plan.Add($"GitLab Runner ({GitLabRunner})");
            foreach (CopySpec c in Copies)
                plan.Add($"Copy {c.From} to {c.To}");
            for (int i = 0; i < Steps.Count; i++)
                plan.Add($"Run {(Steps[i].Name ?? "step " + (i + 1))}{(Steps[i].As == "root" ? " as root" : "")}");
            if (WarmSimulators.Count > 0)
                plan.Add("Start once: " + string.Join(", ", WarmSimulators));
            plan.Add(Template ? $"Shut down and seal as the template {Name}" : $"Shut down: the VM {Name}");
            return plan;
        }

        /// <summary>A short mark of a text, which names a step in the build's record: a changed step runs again.</summary>
        public static string Mark(string text)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? "")).Take(4).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }
    }
}
