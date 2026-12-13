// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace VMacM
{
    /// <summary>
    /// vMac-M's tools in macOS: its agent (clipboard, Coherence, Docker's context), which a LaunchAgent
    /// starts in each session at the screen, the app vMac-M Windows, which takes the pictures of
    /// macOS's windows for Coherence as the agent asks for them, a LaunchDaemon that mounts the shared
    /// folders, Docker's relay, which launchd starts for each connection to its socket, and, where the
    /// developer tools are on, the build and debug service for Visual Studio and vmacmctl's xcode
    /// commands (vmac-xcode). vMac-M puts them into macOS through macOS's own guest agent, as root.
    /// </summary>
    public static class GuestTools
    {
        const string Dir = "/Library/Application Support/vMac-M";
        const string AgentPlist = "/Library/LaunchAgents/com.vmac-m.agent.plist";
        const string SharesPlist = "/Library/LaunchDaemons/com.vmac-m.shares.plist";
        const string WindowsPlist = "/Library/LaunchAgents/com.vmac-m.windows.plist";
        const string XcodeService = Dir + "/vmac-xcode";
        /// <summary>The agent's file, the name macOS's permissions and Login Items show.</summary>
        const string AgentName = "vMac-M Agent";
        /// <summary>The app that takes the pictures of macOS's windows, as macOS lists it under Screen Recording, and its program.</summary>
        const string WindowsName = "vMac-M Windows";
        /// <summary>The shared folders' script, as Login Items shows it.</summary>
        const string SharesName = "vMac-M Shared Folders";
        /// <summary>Docker's relay, as Login Items shows it; its LaunchDaemon listens on the socket and starts it for each connection.</summary>
        const string DockerName = "vMac-M Docker";
        const string DockerPlist = "/Library/LaunchDaemons/com.vmac-m.docker.plist";
        /// <summary>The port of vMac-M's Docker bridge on Windows, for the relay; missing where Docker isn't shared.</summary>
        const string DockerPort = Dir + "/docker-port";
        const string XcodeLog = "/var/log/vmac-xcode.log";

        /// <summary>
        /// Starts the build service where it doesn't run, or runs as an earlier version: through macOS's
        /// guest agent, whose programs macOS lets read the folders Windows shares. A service launchd
        /// started (as vMac-M's first version of it did) can't, and gives way.
        /// </summary>
        public static void EnsureXcodeService(QgaClient qga)
        {
            // [s]erve: the pattern matches the service's command line, not the one of the shell that looks for it.
            const string pattern = "'vMac-M/vmac-xcode [s]erve'";
            string check =
                // the oldest: the service itself, not one of its connections
                $"s=$(pgrep -o -f {pattern})\n" +
                // By its path: macOS keeps 16 letters of a program's name, and the agent's has 19.
                "a=$(pgrep -f '/usr/libexec/[A]ppleQEMUGuestAgent' | head -1)\n" +
                "[ -n \"$s\" ] || { echo none; exit 0; }\n" +
                "[ \"$(ps -o ppid= -p $s | tr -d ' ')\" = \"$a\" ] && echo ok || echo other\n";
            string state = qga.Shell(check, 30000).Text.Trim();
            if (state == "ok")
                return;
            // A LaunchDaemon of an earlier version, or a service of the tools before these
            qga.Shell("launchctl bootout system/com.vmac-m.xcode 2>/dev/null; rm -f /Library/LaunchDaemons/com.vmac-m.xcode.plist; " +
                      $"pkill -f {pattern}; sleep 1; pkill -9 -f {pattern}; true", 30000);
            qga.Spawn(XcodeService, new[] { "serve", "--log", XcodeLog });
            // Ready once it listens.
            qga.Shell("for i in $(seq 1 50); do nc -z 127.0.0.1 7311 2>/dev/null && exit 0; sleep 0.2; done; exit 1", 30000);
            Log.Info($"started vmac-xcode in macOS ({state})");
        }

        /// <summary>The version of the tools this vMac-M brings, or null where it brings none.</summary>
        public static string BundledVersion
        {
            get
            {
                string f = Path.Combine(Paths.Guest, "version.txt");
                return File.Exists(f) ? File.ReadAllText(f).Trim() : null;
            }
        }

        /// <summary>The version of the tools in macOS, or null where it has none; and whether vmac-xcode is among them.</summary>
        public static (string Version, bool Xcode) Installed(QgaClient qga)
        {
            var r = qga.Shell($"d={QgaClient.ShellQuote(Dir)}; cat \"$d/version\" 2>/dev/null || exit 1; " +
                              "[ -e \"$d/vmac-xcode\" ] && echo xcode; exit 0", 30000);
            if (r.ExitCode != 0)
                return (null, false);
            string[] lines = r.Text.Replace("\r", "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            return (lines.Length > 0 ? lines[0].Trim() : null, lines.Length > 1 && lines[1].Trim() == "xcode");
        }

        /// <summary>Whether macOS has this vMac-M's tools: with vmac-xcode where the developer tools are on, and without it where not.</summary>
        public static bool IsCurrent(QgaClient qga)
        {
            string bundled = BundledVersion;
            if (bundled == null)
                return true;
            var (version, xcode) = Installed(qga);
            return version == bundled && xcode == DeveloperTools.On;
        }

        /// <summary>
        /// Signs the new agent with the VM's own certificate, and the app vMac-M Windows. macOS keeps
        /// their permissions (Accessibility for the agent, Screen Recording for the app) for their
        /// signatures' requirement, and for a program the linker signed that is the program's hash:
        /// every new build changed it, and macOS dropped the permissions at each update. The tools make
        /// the certificate at their first installation and keep it in a keychain of root's alone, in
        /// macOS; every build it signs satisfies the requirement macOS keeps. Where signing fails, they
        /// keep the linker's signature. The app has the hardened runtime: no other program gets a
        /// library of its own into it, and with it the permission to record the screen.
        /// </summary>
        const string SignAgent = @"(
  set +e
  s=""$d/signing""
  if ! security find-identity -p codesigning ""$s/agent.keychain"" 2>/dev/null | grep -q '""vMac-M Agent""'; then
    rm -rf ""$s""; mkdir -p ""$s""; chmod 700 ""$s""
    openssl rand -hex 24 > ""$s/password""; chmod 600 ""$s/password""
    p=$(cat ""$s/password"")
    openssl req -x509 -newkey rsa:2048 -nodes -days 36500 -subj '/CN=vMac-M Agent' \
      -addext 'extendedKeyUsage=critical,codeSigning' -addext 'keyUsage=critical,digitalSignature' \
      -addext 'basicConstraints=critical,CA:false' -keyout ""$s/key.pem"" -out ""$s/cert.pem"" 2>/dev/null
    openssl pkcs12 -export -inkey ""$s/key.pem"" -in ""$s/cert.pem"" -name 'vMac-M Agent' -out ""$s/id.p12"" -passout ""pass:$p""
    rm -f ""$s/key.pem""
    security create-keychain -p ""$p"" ""$s/agent.keychain""
    security import ""$s/id.p12"" -k ""$s/agent.keychain"" -P ""$p"" -T /usr/bin/codesign >/dev/null
    security set-key-partition-list -S apple-tool:,apple: -s -k ""$p"" ""$s/agent.keychain"" >/dev/null 2>&1
    rm -f ""$s/id.p12""
  fi
  security unlock-keychain -p ""$(cat ""$s/password"")"" ""$s/agent.keychain"" 2>/dev/null
  codesign -f -s 'vMac-M Agent' --keychain ""$s/agent.keychain"" -i com.vmac-m.agent ""$d/vMac-M Agent.new"" 2>/dev/null ||
    echo ""the agent keeps the linker's signature: macOS asks for its permissions again after updates"" >&2
  codesign -f -o runtime -s 'vMac-M Agent' --keychain ""$s/agent.keychain"" -i com.vmac-m.windows ""$d/windows.new/vMac-M Windows.app"" 2>/dev/null ||
    echo ""vMac-M Windows keeps the linker's signature: macOS asks for its permission again after updates"" >&2
  security lock-keychain ""$s/agent.keychain"" 2>/dev/null
  true
)
";

        /// <summary>
        /// load DOMAIN LABEL PLIST: has launchd take a service anew, from its new files. launchd lets go
        /// of a service it boots out a moment after it said so, and refuses the service meanwhile
        /// ("Bootstrap failed: 5: Input/output error"), so this waits until the service is gone and asks
        /// again where launchd still refuses. A service launchd does not take now loads at the next start
        /// of macOS, or sign-in: the installation goes on.
        /// </summary>
        const string Load = @"load() {
  launchctl bootout ""$1/$2"" 2>/dev/null || true
  i=0
  while launchctl print ""$1/$2"" >/dev/null 2>&1 && [ $i -lt 50 ]; do sleep 0.1; i=$((i + 1)); done
  i=0
  until launchctl bootstrap ""$1"" ""$3"" 2>/dev/null; do
    launchctl print ""$1/$2"" >/dev/null 2>&1 && return 0
    i=$((i + 1))
    [ $i -lt 20 ] || { echo ""launchd does not take $2 now: it loads at the next start"" >&2; return 0; }
    sleep 0.25
  done
}
";

        /// <summary>An .icns file, macOS's icon of an app, of a picture of 1024 by 1024 pixels: it holds the PNG as it is ("ic10").</summary>
        static byte[] IconOf(byte[] png)
        {
            var made = new MemoryStream();
            void Part(string name, int length)
            {
                made.Write(Encoding.ASCII.GetBytes(name), 0, 4);
                made.Write(new[] { (byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length }, 0, 4);
            }
            Part("icns", png.Length + 16);
            Part("ic10", png.Length + 8);
            made.Write(png, 0, png.Length);
            return made.ToArray();
        }

        /// <summary>Puts the tools into macOS, or their newer version, and starts them.</summary>
        public static void Install(QgaClient qga, Action<string> status = null)
        {
            string version = BundledVersion ?? throw new VMacException("This vMac-M has no tools for macOS: build them first (build\\Build.cmd).");
            byte[] Read(string name)
            {
                string f = Path.Combine(Paths.Guest, name);
                if (!File.Exists(f))
                    throw new VMacException($"vMac-M's tools for macOS lack {name}. Build them again (build\\Build.cmd).");
                return File.ReadAllBytes(f);
            }
            bool developer = DeveloperTools.On;
            status?.Invoke("Putting vMac-M's tools into macOS");
            qga.MustShell($"mkdir -p {QgaClient.ShellQuote(Dir)} /Library/LaunchAgents /Library/LaunchDaemons", "Making vMac-M's folder");
            // Named as macOS lists them, in its permissions and in Login Items.
            qga.WriteFile(Dir + "/" + AgentName + ".new", Read("vmac-agent"), "0755");
            qga.WriteFile(Dir + "/" + SharesName, Read("mount-shares.sh"), "0755");
            qga.WriteFile(Dir + "/" + DockerName + ".new", Read("vmac-docker"), "0755");
            qga.WriteFile(Dir + "/agent.plist.new", Read("com.vmac-m.agent.plist"), "0644");
            qga.WriteFile(Dir + "/windows.plist.new", Read("com.vmac-m.windows.plist"), "0644");
            string app = $"{Dir}/windows.new/{WindowsName}.app/Contents";
            qga.MustShell($"rm -rf {QgaClient.ShellQuote(Dir + "/windows.new")}; mkdir -p {QgaClient.ShellQuote(app + "/MacOS")} {QgaClient.ShellQuote(app + "/Resources")}", $"Making the app {WindowsName}");
            qga.WriteFile(app + "/Info.plist", Read("windows-Info.plist"), "0644");
            qga.WriteFile($"{app}/MacOS/{WindowsName}", Read("vmac-windows"), "0755");
            // vMac-M's picture, which macOS shows beside the app's name; the app is as good without it.
            string picture = Path.Combine(Paths.Bin, "vmac-m.png");
            if (File.Exists(picture))
                qga.WriteFile(app + "/Resources/vMac-M.icns", IconOf(File.ReadAllBytes(picture)), "0644");
            qga.WriteFile(Dir + "/shares.plist.new", Read("com.vmac-m.shares.plist"), "0644");
            qga.WriteFile(Dir + "/docker.plist.new", Read("com.vmac-m.docker.plist"), "0644");
            // Files of macOS in programs of Windows: the command, and the script of the app that runs it (WindowsOpen.cs).
            qga.WriteFile(Dir + "/vmac-open", Unix(Read("vmac-open")), "0755");
            qga.WriteFile(Dir + "/open-in-windows.applescript", Unix(Read("open-in-windows.applescript")), "0644");
            if (developer)
                qga.WriteFile(Dir + "/vmac-xcode.new", Read("vmac-xcode"), "0755");
            var script = new StringBuilder();
            script.Append("set -e\n");
            script.Append($"d={QgaClient.ShellQuote(Dir)}\n");
            script.Append(SignAgent);
            // A running agent keeps the file it started from: the new one takes its name.
            script.Append($"mv -f \"$d/{AgentName}.new\" \"$d/{AgentName}\"\n");
            script.Append($"rm -rf \"$d/{WindowsName}.app\"; mv \"$d/windows.new/{WindowsName}.app\" \"$d/\"; rm -rf \"$d/windows.new\"\n");
            // The build service of the tools before these ends, with its builds and debug sessions; vMac-M starts the new one.
            script.Append("pkill -f 'vMac-M/vmac-xcode [s]erve' || true\n");
            if (developer)
                script.Append("mv -f \"$d/vmac-xcode.new\" \"$d/vmac-xcode\"\n");
            else
                // Without the developer tools, macOS keeps no build service, nor its token and its log.
                script.Append($"rm -f \"$d/vmac-xcode\" \"$d/vmac-xcode.new\" {XcodeLog}; rm -rf /var/db/vmac-m\n");
            // Connections that run keep the relay they started with.
            script.Append($"mv -f \"$d/{DockerName}.new\" \"$d/{DockerName}\"\n");
            script.Append($"mv -f \"$d/agent.plist.new\" {AgentPlist}\n");
            script.Append($"mv -f \"$d/windows.plist.new\" {WindowsPlist}\n");
            script.Append($"mv -f \"$d/shares.plist.new\" {SharesPlist}\n");
            script.Append($"mv -f \"$d/docker.plist.new\" {DockerPlist}\n");
            // The files of tools before these, under their old names. macOS kept the old agent's
            // permission for its hash: the agent under its new name asks for its own, once.
            script.Append("rm -f \"$d/vmac-agent\" \"$d/vmac-agent.new\" \"$d/vmac-shares\" \"$d/mount-shares.sh\"\n");
            // The folder with what is in it, but for the transfer folder, which Windows shares into it: the files
            // in there are the person's, who writes to them (a copy a Mac app has open, a copy for a program of Windows).
            script.Append("find \"$d\" -xdev ! -path \"$d/Transfer\" -exec chown -h root:wheel {} +\n");
            script.Append($"chown root:wheel {AgentPlist} {WindowsPlist} {SharesPlist} {DockerPlist}\n");
            script.Append(OpenInWindows);
            script.Append($"chmod 644 {AgentPlist} {WindowsPlist} {SharesPlist} {DockerPlist}\n");
            script.Append(Load);
            script.Append($"load system com.vmac-m.shares {SharesPlist}\n");
            script.Append($"load system com.vmac-m.docker {DockerPlist}\n");
            // The person at the screen gets the agent now; everyone else as they sign in. At the
            // login window and in macOS's setup the screen is a system account's, whose session
            // takes no agents: the agent starts there once a person signs in.
            script.Append("u=$(stat -f %u /dev/console)\n");
            script.Append("if [ \"$u\" -ge 501 ] 2>/dev/null; then\n");
            // The app first: the agent's first message starts it.
            script.Append($"  load gui/$u com.vmac-m.windows {WindowsPlist}\n");
            script.Append($"  load gui/$u com.vmac-m.agent {AgentPlist}\n");
            script.Append("fi\n");
            script.Append($"echo {QgaClient.ShellQuote(version)} > \"$d/version\"\n");
            qga.MustShell(script.ToString(), "Starting vMac-M's tools");
            Log.Info($"tools {version} are in macOS");
        }

        /// <summary>
        /// "vmac-open" for Terminal, and the app "Open in Windows" for Finder's Open With and for
        /// files dropped on it: macOS makes the app from vMac-M's script, with its own applet, and
        /// vMac-M names the kind of all files in it, so that Finder offers the app for every file.
        /// The app is made anew only where the script changed, so that macOS keeps what it knows of it.
        /// A Mac without osacompile, or where it fails, keeps the command.
        /// </summary>
        const string OpenInWindows = @"mkdir -p /usr/local/bin
ln -sf ""$d/vmac-open"" /usr/local/bin/vmac-open
app='/Applications/Open in Windows.app'
want=""$d/open-in-windows.want""
{ cat ""$d/open-in-windows.applescript""; echo 'kinds 1'; } > ""$want""
if [ ! -d ""$app"" ] || ! cmp -s ""$want"" ""$d/open-in-windows.made"" 2>/dev/null; then
  rm -rf ""$app""
  if /usr/bin/osacompile -o ""$app"" ""$d/open-in-windows.applescript"" 2>/dev/null; then
    mv -f ""$want"" ""$d/open-in-windows.made""
    # The applet takes every file dropped on it. Finder's Open With lists an app for the kinds of files it names:
    # documents of every sort by their own kinds, and after them the kind all files are of, which Finder offers
    # under Other alone. The app gets a name of its own, by which macOS remembers a person's choice of it.
    info=""$app/Contents/Info.plist""
    /usr/bin/plutil -replace CFBundleDocumentTypes -json '[{""CFBundleTypeName"":""Document"",""CFBundleTypeRole"":""Viewer"",""LSHandlerRank"":""Alternate"",""LSItemContentTypes"":[""public.content"",""public.text"",""public.image"",""public.audiovisual-content"",""com.adobe.pdf"",""public.composite-content"",""public.presentation"",""public.spreadsheet"",""public.database"",""public.archive"",""public.font"",""public.calendar-event"",""public.contact"",""public.message"",""public.3d-content""]},{""CFBundleTypeName"":""File"",""CFBundleTypeRole"":""Viewer"",""LSHandlerRank"":""Alternate"",""LSItemContentTypes"":[""public.data""]}]' ""$info"" &&
      /usr/bin/plutil -replace CFBundleIdentifier -string com.vmac-m.open-in-windows ""$info"" &&
      /usr/bin/plutil -replace LSUIElement -bool true ""$info"" &&
      /usr/bin/codesign --force --sign - ""$app"" 2>/dev/null || true
    # macOS reads an app anew whose time is new; the person at the screen gets it at once.
    touch ""$app""
    register=/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister
    console=$(stat -f %u /dev/console)
    if [ ""$console"" -ge 501 ] 2>/dev/null; then
      launchctl asuser ""$console"" sudo -u ""#$console"" ""$register"" -f ""$app"" 2>/dev/null || true
    fi
  else
    rm -rf ""$app"" ""$d/open-in-windows.made""
    echo 'macOS did not make the app Open in Windows: vmac-open works without it' >&2
  fi
fi
rm -f ""$want""
";

        /// <summary>A script's bytes with the line ends of macOS.</summary>
        static byte[] Unix(byte[] text) => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(text).Replace("\r\n", "\n"));

        /// <summary>
        /// Tells Docker's relay in macOS the port of vMac-M's Docker bridge on Windows, or, with null,
        /// that no bridge listens. The file is root's: no program of macOS points the relay elsewhere.
        /// </summary>
        public static void SetDockerPort(QgaClient qga, int? port)
        {
            string f = QgaClient.ShellQuote(DockerPort);
            qga.MustShell(port.HasValue
                ? $"printf '%d\\n' {port.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)} > {f}.new && " +
                  $"chmod 644 {f}.new && mv -f {f}.new {f}"
                : $"rm -f {f}", "Telling macOS where Docker is", 30000);
        }

        /// <summary>Sets macOS's clock to this PC's: after Windows slept, macOS's stood still.</summary>
        public static void SyncTime(QgaClient qga)
        {
            long ns = (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Ticks * 100;
            qga.Execute("guest-set-time", new Dictionary<string, object> { ["time"] = ns });
        }

        /// <summary>The settings that matter in a VM (macos\settings.sh), as Install.cmd makes them.</summary>
        public static void ApplySettings(QgaClient qga)
        {
            string f = Path.Combine(Paths.Guest, "settings.sh");
            if (File.Exists(f))
                qga.MustShell(File.ReadAllText(f).Replace("\r", ""), "Changing macOS's settings");
        }
    }
}
