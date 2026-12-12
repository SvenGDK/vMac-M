// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VMacM.Xcode
{
    /// <summary>An Xcode in macOS.</summary>
    public sealed class XcodeInstall
    {
        public string Path;
        public string Version;
        public string Build;
        /// <summary>Whether its license is agreed in macOS: xcodebuild and Xcode's tools refuse to run until it is.</summary>
        public bool LicenseAgreed = true;
        /// <summary>Whether its components (as Xcode's first start installs them) are in macOS.</summary>
        public bool FirstLaunchDone = true;
        public string DeveloperDir => Path + "/Contents/Developer";

        public Version ParsedVersion
        {
            get
            {
                string v = (Version ?? "0").Split(' ')[0];
                if (!v.Contains('.'))
                    v += ".0";
                return System.Version.TryParse(v, out Version parsed) ? parsed : new Version(0, 0);
            }
        }
    }

    /// <summary>
    /// What macOS has for building: the user programs run as, the Xcodes in /Applications, the
    /// command line tools, and macOS's own version. vMac-M asks once per start of the VM and keeps
    /// the answer for ten minutes (xcode-env.json in the VM's folder).
    /// </summary>
    public sealed class MacEnvironment
    {
        public string User;
        public string Home;
        public string MacosVersion;
        public string SelectedDeveloperDir;
        public string CommandLineTools;
        public bool DeveloperModeOn;
        public List<XcodeInstall> Xcodes = new List<XcodeInstall>();

        const string Script = @"
echo ""user	$(id -un)""
echo ""home	$HOME""
echo ""macos	$(sw_vers -productVersion) ($(sw_vers -buildVersion))""
echo ""select	$(xcode-select -p 2>/dev/null)""
for app in /Applications/*.app /Applications/*/*.app ""$HOME""/Applications/*.app; do
  [ -f ""$app/Contents/Info.plist"" ] || continue
  id=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' ""$app/Contents/Info.plist"" 2>/dev/null)
  [ ""$id"" = com.apple.dt.Xcode ] || continue
  v=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleShortVersionString' ""$app/Contents/Info.plist"" 2>/dev/null)
  b=$(/usr/libexec/PlistBuddy -c 'Print :ProductBuildVersion' ""$app/Contents/version.plist"" 2>/dev/null)
  l=due; f=due
  DEVELOPER_DIR=""$app/Contents/Developer"" /usr/bin/xcodebuild -license check >/dev/null 2>&1 && l=agreed
  DEVELOPER_DIR=""$app/Contents/Developer"" /usr/bin/xcodebuild -checkFirstLaunchStatus >/dev/null 2>&1 && f=done
  echo ""xcode	$app	$v	$b	$l	$f""
done
[ -x /Library/Developer/CommandLineTools/usr/bin/swift ] && echo ""clt	/Library/Developer/CommandLineTools""
echo ""devtools	$(/usr/sbin/DevToolsSecurity -status 2>&1 | head -1)""
";

        /// <summary>
        /// Waits until the user macOS signs in by itself is at the Mac's screen. A build runs as the user at the
        /// screen: one that came before that user would run as another account, with another home folder.
        /// </summary>
        const string DesktopScript = @"
u=$(/usr/bin/defaults read /Library/Preferences/com.apple.loginwindow autoLoginUser 2>/dev/null)
[ -n ""$u"" ] || { echo none; exit 0; }
i=0
while [ $i -lt 120 ]; do
  [ ""$(/usr/bin/stat -f %Su /dev/console 2>/dev/null)"" = ""$u"" ] && { echo ""in $u""; exit 0; }
  i=$((i+1)); /bin/sleep 2
done
echo ""late $u""
";

        static string CacheFile(Vm vm) => Path.Combine(vm.Dir, "xcode-env.json");

        /// <summary>The form of the answer the file keeps: one of an older vMac-M, which lacks what this one asks, is asked again.</summary>
        const long CacheForm = 3;

        /// <summary>The next query asks macOS again: something it answered changed.</summary>
        public static void Forget(Vm vm)
        {
            try
            {
                File.Delete(CacheFile(vm));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }

        public static MacEnvironment Query(MacBridge bridge, bool fresh = false)
        {
            Vm vm = bridge.Vm;
            if (!fresh)
            {
                try
                {
                    if (File.Exists(CacheFile(vm)) && File.GetLastWriteTimeUtc(CacheFile(vm)) > DateTime.UtcNow.AddMinutes(-10))
                    {
                        var d = Json.Parse(File.ReadAllText(CacheFile(vm)));
                        if (d.Long("qemu") == (vm.Pid ?? -1) && d.Long("form") == CacheForm)
                            return Json.Read<MacEnvironment>(Json.Write(d.Obj("env")));
                    }
                }
                catch (Exception e) when (e is IOException || e is ArgumentException || e is InvalidOperationException)
                {
                }
            }
            // Right after a VM's start macOS may still sign its user in: the desktop comes first.
            string desktop = bridge.MustRun("Waiting for the desktop", MacBridge.Shell(DesktopScript), 300000).Trim();
            if (desktop.StartsWith("late ", StringComparison.Ordinal))
                Log.Warn($"{vm.Name}: {desktop.Substring(5)} is not signed in at the Mac after four minutes; Xcode's tools run without that user's desktop");
            string text = bridge.MustRun("Looking for Xcode", MacBridge.Shell(Script), 120000);
            var env = new MacEnvironment();
            foreach (string line in text.Split('\n'))
            {
                string[] f = line.TrimEnd('\r').Split('\t');
                switch (f[0])
                {
                    case "user": env.User = f.ElementAtOrDefault(1); break;
                    case "home": env.Home = f.ElementAtOrDefault(1); break;
                    case "macos": env.MacosVersion = f.ElementAtOrDefault(1); break;
                    case "select": env.SelectedDeveloperDir = f.ElementAtOrDefault(1); break;
                    case "clt": env.CommandLineTools = f.ElementAtOrDefault(1); break;
                    case "devtools": env.DeveloperModeOn = (f.ElementAtOrDefault(1) ?? "").Contains("enabled"); break;
                    case "xcode":
                        if (f.Length >= 3)
                            env.Xcodes.Add(new XcodeInstall
                            {
                                Path = f[1],
                                Version = f[2],
                                Build = f.ElementAtOrDefault(3),
                                LicenseAgreed = f.ElementAtOrDefault(4) != "due",
                                FirstLaunchDone = f.ElementAtOrDefault(5) != "due",
                            });
                        break;
                }
            }
            env.Xcodes = env.Xcodes.GroupBy(x => x.Path).Select(g => g.First()).OrderByDescending(x => x.ParsedVersion).ToList();
            try
            {
                File.WriteAllText(CacheFile(vm), Json.Write(new Dictionary<string, object> { ["qemu"] = vm.Pid ?? 0, ["form"] = CacheForm, ["env"] = env }));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
            return env;
        }

        /// <summary>
        /// The developer folder builds use: the Xcode @preferred names (its path, or a version such as
        /// 27.2), else the newest Xcode, else the one xcode-select chose, else the command line tools.
        /// </summary>
        public string DeveloperDir(string preferred = null)
        {
            if (!string.IsNullOrWhiteSpace(preferred))
            {
                XcodeInstall named = Xcodes.FirstOrDefault(x => string.Equals(x.Path, preferred.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)) ??
                                     Xcodes.FirstOrDefault(x => x.Version == preferred || (x.Version ?? "").StartsWith(preferred + ".", StringComparison.Ordinal));
                if (named == null)
                    throw new VMacException($"macOS has no Xcode {preferred}. It has: " +
                                            (Xcodes.Count > 0 ? string.Join(", ", Xcodes.Select(x => $"{x.Version} ({x.Path})")) : "none") + ".");
                return named.DeveloperDir;
            }
            if (Xcodes.Count > 0)
                return Xcodes[0].DeveloperDir;
            if (!string.IsNullOrEmpty(SelectedDeveloperDir))
                return SelectedDeveloperDir;
            if (!string.IsNullOrEmpty(CommandLineTools))
                return CommandLineTools;
            throw new VMacException("macOS has neither Xcode nor its command line tools. Install Xcode in macOS: see \"Xcode and your iPhone\" " +
                                    "in vMac-M's README.");
        }

        /// <summary>Whether @developerDir is a whole Xcode, which iOS, simulators and xcodebuild need.</summary>
        public static bool IsXcode(string developerDir) => developerDir != null && developerDir.EndsWith(".app/Contents/Developer", StringComparison.Ordinal);

        /// <summary>A command with Xcode's developer folder set, so xcrun, xcodebuild and swift find their tools.</summary>
        public static RemoteCommand Tool(string developerDir, params string[] argv)
        {
            var c = new RemoteCommand(argv);
            c.Env["DEVELOPER_DIR"] = developerDir;
            return c;
        }
    }
}
