// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace VMacM
{
    /// <summary>A Linux distribution of WSL, as Windows lists it.</summary>
    public sealed class WslDistribution
    {
        public string Name;
        /// <summary>1 or 2: WSL 2 runs the distribution in WSL's own VM, WSL 1 on Windows' kernel.</summary>
        public int Version;
        /// <summary>The one "wsl" starts where none is named.</summary>
        public bool Default;
        public bool Running;
        /// <summary>The tool whose own distribution it is, as Docker Desktop's: vMac-M leaves those as they are. Null for a person's.</summary>
        public string Owner;
    }

    /// <summary>What a look into a distribution found of vMac-M's commands.</summary>
    public sealed class WslState
    {
        public WslDistribution Distribution;
        /// <summary>
        /// current: the commands of this vMac-M, whole. other: those of another version or folder of
        /// vMac-M. incomplete: some of their files are gone, or the programs of Windows they start.
        /// none: there are none. unknown: the distribution did not answer (Problem says why).
        /// </summary>
        public string Commands = "unknown";
        public string Problem;
        /// <summary>The distribution has no /bin/sh: the commands are scripts for it, so it has none and takes none.</summary>
        public bool NoShell;
        /// <summary>The folder of Windows whose programs the commands in the distribution start.</summary>
        public string Tools;
        /// <summary>The shells it has, of bash, zsh and fish.</summary>
        public List<string> Shells = new List<string>();
        /// <summary>Whether bash loads completions by itself there: the bash-completion package.</summary>
        public bool BashCompletion;
        /// <summary>Whether it has setsid, with which a command whose output goes to a pipe stops on Ctrl+C as on Windows.</summary>
        public bool Setsid;
        /// <summary>Whether it starts programs of Windows (WSL's interop).</summary>
        public bool Interop;
        /// <summary>The folder of this vMac-M's programs as the distribution names it; null where it does not have the drive.</summary>
        public string Bin;
        /// <summary>Where it mounts Windows' drives, as /mnt/.</summary>
        public string MountRoot;
        public List<string> Files = new List<string>();
        public List<string> Folders = new List<string>();
        /// <summary>Files at the places of vMac-M's that are another program's or the person's own.</summary>
        public List<string> Foreign = new List<string>();
        /// <summary>What an install or a remove did, a line each.</summary>
        public List<string> Done = new List<string>();
    }

    /// <summary>
    /// vMac-M's commands in the Linux distributions of WSL: "vmacmsrvctl wsl install" puts into a
    /// distribution the commands vmacmctl and vmacmsrvctl, small scripts that start the programs
    /// of this vMac-M on Windows (Wsl.cs says what they tell them), and their Tab completion for
    /// bash, zsh and fish, which asks the programs as PowerShell's does (Setup.cs). A list of what
    /// it put there stays in the distribution, and "vmacmsrvctl wsl remove" takes out exactly that.
    ///
    /// Everything runs as root through "wsl.exe -d NAME -u root", which asks for no password, as a
    /// script for /bin/sh on its input. The distributions of tools, as Docker Desktop's, are never
    /// started.
    /// </summary>
    public static class WslSetup
    {
        public const string CommandFolder = "/usr/local/bin";
        const string BashFolder = "/usr/local/share/bash-completion/completions";
        const string ProfileFile = "/etc/profile.d/vmac-m.sh";
        const string ZshFile = "/usr/local/share/zsh/site-functions/_vmacmctl";
        const string FishFolder = "/etc/fish/completions";
        const string OwnFolder = "/usr/local/share/vmac-m";
        public const string Manifest = OwnFolder + "/manifest";
        /// <summary>Every file of vMac-M's begins with this, which tells them from a file of the same name that is not.</summary>
        const string Mark = "vMac-M by SvenGDK";
        const string Header = "# " + Mark + ". Copyright (C) 2026 SvenGDK. SPDX-License-Identifier: GPL-2.0-or-later\n";
        static readonly string[] Tools = { "vmacmctl", "vmacmsrvctl" };

        /// <summary>The folder of this vMac-M's programs: the commands in a distribution start these.</summary>
        public static string ToolsFolder => Path.GetDirectoryName(typeof(WslSetup).Assembly.Location);

        public static string WslExe => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wsl.exe");

        // ------------------------------------------------------------------ the distributions

        const string Lxss = @"Software\Microsoft\Windows\CurrentVersion\Lxss";

        /// <summary>The distributions' names alone, as Windows' registry has them: for Tab completion, which starts nothing.</summary>
        public static string[] Names()
        {
            var names = new List<string>();
            try
            {
                using (RegistryKey lxss = Registry.CurrentUser.OpenSubKey(Lxss))
                {
                    foreach (string id in lxss?.GetSubKeyNames() ?? new string[0])
                        using (RegistryKey key = lxss.OpenSubKey(id))
                            if (key?.GetValue("DistributionName") is string name && name.Length > 0)
                                names.Add(name);
                }
            }
            catch (Exception e) when (e is System.Security.SecurityException || e is UnauthorizedAccessException || e is IOException)
            {
            }
            return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        /// <summary>
        /// The distributions of this user, the default one first, then by name. Empty where WSL is not
        /// set up. Which of them run is a question to wsl.exe, which <paramref name="running"/> leaves out.
        /// </summary>
        public static List<WslDistribution> Distributions(bool running = true)
        {
            var list = new List<WslDistribution>();
            using (RegistryKey lxss = Registry.CurrentUser.OpenSubKey(Lxss))
            {
                if (lxss == null)
                    return list;
                string defaultId = lxss.GetValue("DefaultDistribution") as string;
                foreach (string id in lxss.GetSubKeyNames())
                {
                    using (RegistryKey key = lxss.OpenSubKey(id))
                    {
                        // State 1 is a distribution that is there whole; others are being set up or removed.
                        if (!(key?.GetValue("DistributionName") is string name) || name.Length == 0 || !(key.GetValue("State") is int state) || state != 1)
                            continue;
                        list.Add(new WslDistribution
                        {
                            Name = name,
                            Version = key.GetValue("Version") is int v && v == 1 ? 1 : 2,
                            Default = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase),
                            Owner = OwnerOf(name, key.GetValue("BasePath") as string ?? ""),
                        });
                    }
                }
            }
            if (running && list.Count > 0 && File.Exists(WslExe))
            {
                // The names of the running ones, a line each; where none runs, wsl.exe says so in a sentence, which is no name.
                Ran r = RunWsl(new[] { "--list", "--running", "--quiet" }, null, 30000);
                var names = new HashSet<string>(r.Output.Split('\n').Select(l => l.Trim()), StringComparer.OrdinalIgnoreCase);
                foreach (WslDistribution d in list)
                    d.Running = names.Contains(d.Name);
            }
            return list.OrderByDescending(d => d.Default).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>The tool a distribution belongs to, by its name or the folder its disk is in; null for a person's own.</summary>
        static string OwnerOf(string name, string basePath)
        {
            string n = name.ToLowerInvariant(), b = basePath.ToLowerInvariant();
            if (n.StartsWith("docker-desktop", StringComparison.Ordinal) || b.Contains(@"\docker\wsl"))
                return "Docker Desktop";
            if (n.StartsWith("rancher-desktop", StringComparison.Ordinal) || b.Contains(@"\rancher-desktop\"))
                return "Rancher Desktop";
            if (n.StartsWith("podman-", StringComparison.Ordinal) || b.Contains(@"\containers\podman\"))
                return "Podman";
            return null;
        }

        /// <summary>The distribution of that name, or an error that lists the ones there are.</summary>
        public static WslDistribution Find(string name)
        {
            List<WslDistribution> all = Distributions();
            return all.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)) ??
                   throw new VMacException(all.Count == 0
                       ? "This PC has no WSL distribution. \"wsl --install\" sets one up."
                       : $"There is no WSL distribution named {name}. There are: {string.Join(", ", all.Select(d => d.Name))}.");
        }

        // ------------------------------------------------------------------ wsl.exe

        sealed class Ran
        {
            public int ExitCode;
            public string Output = "", Errors = "";
            public bool TimedOut;
        }

        /// <summary>wsl.exe writes UTF-16 by itself, UTF-8 where WSL_UTF8 asks for it, and passes on what Linux' programs write as it is.</summary>
        static string Decode(byte[] bytes)
        {
            int zeros = 0;
            for (int i = 1; i < bytes.Length; i += 2)
                if (bytes[i] == 0)
                    zeros++;
            string text = bytes.Length >= 2 && zeros * 4 >= bytes.Length ? Encoding.Unicode.GetString(bytes) : new UTF8Encoding(false).GetString(bytes);
            return text.Replace("\r\n", "\n").TrimStart('\uFEFF');
        }

        static Ran RunWsl(IEnumerable<string> args, string input, int timeoutMs)
        {
            var start = new ProcessStartInfo(WslExe, Run.Join(args))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                // A folder every distribution can be started in, whatever folder this program runs in.
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System),
            };
            start.EnvironmentVariables["WSL_UTF8"] = "1";
            var ran = new Ran();
            using (var p = new Process { StartInfo = start })
            {
                try
                {
                    p.Start();
                }
                catch (System.ComponentModel.Win32Exception e)
                {
                    ran.ExitCode = -1;
                    ran.Errors = "Windows did not start wsl.exe: " + e.Message;
                    return ran;
                }
                var output = new MemoryStream();
                var errors = new MemoryStream();
                Task copyOutput = p.StandardOutput.BaseStream.CopyToAsync(output);
                Task copyErrors = p.StandardError.BaseStream.CopyToAsync(errors);
                try
                {
                    if (input != null)
                    {
                        byte[] bytes = new UTF8Encoding(false).GetBytes(input);
                        p.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                    }
                    p.StandardInput.Close();
                }
                catch (IOException)
                {
                    // wsl.exe ended before it read the script: its errors say why
                }
                if (!p.WaitForExit(timeoutMs))
                {
                    ran.TimedOut = true;
                    try
                    {
                        p.Kill();
                    }
                    catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception)
                    {
                    }
                    p.WaitForExit(5000);
                }
                try
                {
                    Task.WaitAll(new[] { copyOutput, copyErrors }, 5000);
                }
                catch (AggregateException)
                {
                    // a pipe that broke as wsl.exe was ended: what came before counts
                }
                ran.ExitCode = ran.TimedOut ? -1 : p.ExitCode;
                ran.Output = Decode(output.ToArray());
                ran.Errors = Decode(errors.ToArray());
            }
            return ran;
        }

        /// <summary>
        /// Whether what WSL said of a start means that the distribution has no /bin/sh, as the ones
        /// that hold a tool's data alone. WSL's own words for it, in every language of Windows:
        /// "... execvpe(/bin/sh) failed: No such file or directory".
        /// </summary>
        public static bool SaysNoShell(string errors) =>
            errors != null && errors.IndexOf("execvpe(/bin/sh) failed: No such file", StringComparison.Ordinal) >= 0;

        static List<KeyValuePair<string, string>> RunScript(WslDistribution d, string script, out string problem) => RunScript(d, script, out problem, out _);

        /// <summary>Runs a script for /bin/sh in a distribution, as root. What it says comes back as "key=value" lines.</summary>
        static List<KeyValuePair<string, string>> RunScript(WslDistribution d, string script, out string problem, out bool noShell)
        {
            problem = null;
            noShell = false;
            var said = new List<KeyValuePair<string, string>>();
            if (!File.Exists(WslExe))
            {
                problem = "Windows has no wsl.exe: \"wsl --install\" sets WSL up.";
                return said;
            }
            // The empty first line takes the byte order mark that .NET writes ahead of a program's input
            // where the console's code page is UTF-8: the shell finds no command of that name, and goes on.
            Ran r = RunWsl(new[] { "-d", d.Name, "-u", "root", "-e", "/bin/sh", "-s" }, "\n" + script.Replace("\r\n", "\n"), 180000);
            foreach (string line in r.Output.Split('\n'))
            {
                int eq = line.IndexOf('=');
                if (eq > 0)
                    said.Add(new KeyValuePair<string, string>(line.Substring(0, eq), line.Substring(eq + 1)));
            }
            if (r.TimedOut)
                problem = $"{d.Name} did not answer within 3 minutes.";
            else if (!said.Any(kv => kv.Key == "sh") && SaysNoShell(r.Errors + r.Output))
            {
                noShell = true;
                problem = $"{d.Name} has no /bin/sh, the shell that vMac-M's commands run in.";
            }
            else if (!said.Any(kv => kv.Key == "sh"))
                problem = $"{d.Name} did not run /bin/sh as root" + (Clean(r.Errors + " " + r.Output) is string why && why.Length > 0 ? ": " + why : ".");
            else if (said.FirstOrDefault(kv => kv.Key == "error").Value is string error)
                problem = error;
            return said;
        }

        /// <summary>What wsl.exe or a script said, in one line.</summary>
        static string Clean(string text) => string.Join(" ", text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l.IndexOf('=') < 0)).Trim();

        // ------------------------------------------------------------------ what goes into a distribution

        /// <summary>A text for a POSIX shell, in single quotes.</summary>
        static string Sh(string s) => "'" + s.Replace("'", "'\\''") + "'";

        /// <summary>
        /// The command of a program in a distribution: the script that starts the program of
        /// Windows at @exe (a path of Linux) and tells it what Wsl.Enter reads.
        /// </summary>
        public static string Command(string tool, string exe, string mountRoot, string distribution) => (
            "#!/bin/sh\n" + Header +
            "# @TOOL@ of vMac-M on Windows, for the shells of this WSL distribution. It starts the program of\n" +
            "# Windows and tells it that a shell of Linux asks: the program then takes and shows paths of Linux\n" +
            "# and ends its lines as Linux does. \"vmacmsrvctl wsl install\" on Windows wrote this file, and\n" +
            "# \"vmacmsrvctl wsl remove\" takes it away.\n" +
            "exe=@EXE@\n" +
            "root=@ROOT@\n" +
            "distro=${WSL_DISTRO_NAME:-@DISTRO@}\n" +
            "if [ ! -f \"$exe\" ]; then\n" +
            "    printf '%s\\n' \"@TOOL@: there is no $exe: vMac-M moved, or this distribution lacks the drive. On Windows, \\\"vmacmsrvctl wsl install\\\" puts the command in again.\" >&2\n" +
            "    exit 127\n" +
            "fi\n" +
            "\n" +
            "# What the program is told, with the character 31 between the parts, which no name or path\n" +
            "# holds: the distribution, where it mounts Windows' drives and which ones, and which of input,\n" +
            "# output and errors are a terminal.\n" +
            "us='@US@'\n" +
            "# The drives are the ones mounted there, by their letters: a folder of that name alone is none.\n" +
            "drives=\n" +
            "if [ -r /proc/self/mounts ]; then\n" +
            "    while read -r from at rest; do\n" +
            "        case $at in \"$root\"[a-z]) drives=$drives${at#\"$root\"} ;; esac\n" +
            "    done </proc/self/mounts\n" +
            "else\n" +
            "    for d in a b c d e f g h i j k l m n o p q r s t u v w x y z; do\n" +
            "        [ -d \"$root$d\" ] && drives=$drives$d\n" +
            "    done\n" +
            "fi\n" +
            "info=1$us$distro$us$root$us$drives\n" +
            "tty=\n" +
            "[ -t 0 ] && tty=0\n" +
            "[ -t 1 ] && tty=${tty}1\n" +
            "[ -t 2 ] && tty=${tty}2\n" +
            "info=$info$us$tty\n" +
            "\n" +
            "# WSL passes these variables on to the program; what the shell's own WSLENV names stays.\n" +
            "WSLENV=VMACM_WSL/w:VMACM_VM/w:VMACM_DATA/w:VMACM_ROOT/w${WSLENV:+:$WSLENV}\n" +
            "# And the variables the command line names: a secret for a job (--pass-env NAME), a runner's token\n" +
            "# (--token-env NAME), a signing certificate and its password (--keychain-cert NAME, with NAME_PASSWORD\n" +
            "# and P12_PASSWORD; \"auto\" for VMACM_CERTIFICATE and the ones beside it).\n" +
            "prev=\n" +
            "for a in \"$@\"; do\n" +
            "    name=\n" +
            "    case $prev in\n" +
            "        --pass-env|--token-env|--keychain-cert|--keychain-cert-password|--provisioning-profile) name=$a ;;\n" +
            "    esac\n" +
            "    case $a in\n" +
            "        --pass-env=*|--token-env=*|--keychain-cert=*|--keychain-cert-password=*|--provisioning-profile=*) name=${a#*=} ;;\n" +
            "    esac\n" +
            "    prev=$a\n" +
            "    name=${name#env:}\n" +
            "    case $name in\n" +
            "        ''|*[!A-Za-z0-9_]*|[0-9]*) continue ;;\n" +
            "        auto)\n" +
            "            WSLENV=$WSLENV:VMACM_CERTIFICATE/w:VMACM_CERTIFICATE_PASSWORD/w:VMACM_PROVISIONING_PROFILE/w:P12_PASSWORD/w\n" +
            "            for n in 2 3 4 5 6 7 8 9; do\n" +
            "                WSLENV=$WSLENV:VMACM_CERTIFICATE_$n/w:VMACM_CERTIFICATE_${n}_PASSWORD/w:VMACM_PROVISIONING_PROFILE_$n/w\n" +
            "            done ;;\n" +
            "        *) WSLENV=$WSLENV:$name/w:${name}_PASSWORD/w:P12_PASSWORD/w ;;\n" +
            "    esac\n" +
            "done\n" +
            "export WSLENV VMACM_WSL\n" +
            "\n" +
            "# Tab completion asks the program what fits: nothing more is needed for that. The program gets\n" +
            "# no input: WSL would hand it the keys typed in the terminal meanwhile, and the shell would miss them.\n" +
            "if [ \"${1-}\" = __complete ]; then\n" +
            "    VMACM_WSL=$info$us\n" +
            "    exec \"$exe\" \"$@\" </dev/null\n" +
            "fi\n" +
            "\n" +
            "# For each argument that begins with a slash, the path of Windows this distribution gives it:\n" +
            "# the program takes it where the argument is a file or a folder.\n" +
            "paths=\n" +
            "for a in \"$@\" \"${VMACM_DATA-}\" \"${VMACM_ROOT-}\"; do\n" +
            "    case $a in\n" +
            "        --*=/*) a=${a#*=} ;;\n" +
            "        /*) ;;\n" +
            "        *) continue ;;\n" +
            "    esac\n" +
            "    case $a in *\"$us\"*) continue ;; esac\n" +
            "    if w=$(wslpath -w \"$a\" 2>/dev/null) && [ -n \"$w\" ]; then\n" +
            "        paths=$paths$us$a$us$w\n" +
            "    fi\n" +
            "    # A project with its scheme (PROJECT|SCHEME): the project alone too.\n" +
            "    case $a in *'|'*)\n" +
            "        a=${a%%|*}\n" +
            "        if w=$(wslpath -w \"$a\" 2>/dev/null) && [ -n \"$w\" ]; then\n" +
            "            paths=$paths$us$a$us$w\n" +
            "        fi ;;\n" +
            "    esac\n" +
            "done\n" +
            "\n" +
            "if [ \"$tty\" = 012 ]; then\n" +
            "    # All three are a terminal: WSL gives the program a console of its own, and Ctrl+C reaches it\n" +
            "    # as on Windows. Where Ctrl+C stopped it (130), this script ends as one that Ctrl+C stopped, so\n" +
            "    # that a loop of the shell ends too.\n" +
            "    VMACM_WSL=$info$us$paths\n" +
            "    \"$exe\" \"$@\"\n" +
            "    code=$?\n" +
            "    if [ \"$code\" -eq 130 ]; then\n" +
            "        trap - INT\n" +
            "        kill -INT \"$$\"\n" +
            "    fi\n" +
            "    exit \"$code\"\n" +
            "fi\n" +
            "\n" +
            "# One of them is a pipe or a file. WSL then ends the program at once when Ctrl+C ends its starter\n" +
            "# here, before the program could end what it started in macOS. So the starter runs out of the\n" +
            "# terminal's reach (setsid), and this script passes each interrupt on as the program's own\n" +
            "# Ctrl+C: the program does with it what it does on Windows. Ctrl+\\ ends it at once.\n" +
            "token=\n" +
            "[ -r /proc/sys/kernel/random/uuid ] && read -r token </proc/sys/kernel/random/uuid\n" +
            "token=$distro.$$.$token\n" +
            "VMACM_WSL=$info$us$token$paths\n" +
            "pid=\n" +
            "hits=0\n" +
            "last=0\n" +
            "seen=\n" +
            "early=\n" +
            "killed=\n" +
            "# The time in hundredths of a second, into t: the kernel's count since its start, or the clock's seconds.\n" +
            "moment() {\n" +
            "    t=\n" +
            "    [ -r /proc/uptime ] && read -r t rest </proc/uptime\n" +
            "    case $t in\n" +
            "        *.??) t=${t%.*}${t#*.} ;;\n" +
            "        *) t=$(date +%s)00 ;;\n" +
            "    esac\n" +
            "    # A number that begins with 0 would count as an octal one.\n" +
            "    while :; do case $t in 0?*) t=${t#0} ;; *) break ;; esac; done\n" +
            "}\n" +
            "interrupt() {\n" +
            "    seen=1\n" +
            "    # An interrupt that comes before the program is started waits for it.\n" +
            "    if [ -z \"$pid\" ]; then\n" +
            "        early=1\n" +
            "        return\n" +
            "    fi\n" +
            "    # Programs such as \"timeout\" send one interrupt twice in a row: the second of the two is the same one.\n" +
            "    moment\n" +
            "    if [ \"$hits\" -gt 0 ] && [ $((t - last)) -lt 30 ]; then\n" +
            "        return\n" +
            "    fi\n" +
            "    hits=$((hits + 1))\n" +
            "    # A program that does not listen yet has started nothing: it ends at once.\n" +
            "    \"$exe\" __wsl-interrupt \"$token\" </dev/null >/dev/null 2>&1 || { killed=1; kill -KILL \"$pid\" 2>/dev/null; }\n" +
            "    moment\n" +
            "    last=$t\n" +
            "}\n" +
            "# The traps are set before the program starts: an interrupt in between would end this script\n" +
            "# alone, and leave the program running behind the shell's back.\n" +
            "trap interrupt INT TERM\n" +
            "trap '[ -n \"$pid\" ] && kill -KILL \"$pid\" 2>/dev/null; exit 129' HUP\n" +
            "trap '[ -n \"$pid\" ] && kill -KILL \"$pid\" 2>/dev/null; exit 131' QUIT\n" +
            "# The program keeps this script's input, also as a program started in the background; a closed one is\n" +
            "# empty. (The look at it is a shell of its own: one that fails there ends, and this one goes on.)\n" +
            "if ( exec 3<&0 ) 2>/dev/null; then exec 3<&0; else exec 3</dev/null; fi\n" +
            "if command -v setsid >/dev/null 2>&1; then\n" +
            "    setsid \"$exe\" \"$@\" <&3 3<&- &\n" +
            "else\n" +
            "    \"$exe\" \"$@\" <&3 3<&- &\n" +
            "fi\n" +
            "pid=$!\n" +
            "exec 3<&-\n" +
            "[ -n \"$early\" ] && interrupt\n" +
            "# \"wait\" returns early for a signal this script handles: it waits again while the program runs.\n" +
            "# What the shell says of a starter it ended itself (\"Killed\") is left out.\n" +
            "while :; do\n" +
            "    seen=\n" +
            "    wait \"$pid\" 2>/dev/null\n" +
            "    code=$?\n" +
            "    [ -n \"$seen\" ] && kill -0 \"$pid\" 2>/dev/null || break\n" +
            "done\n" +
            "# The program stopped for the interrupt (130), or this script ended it (137): then this script\n" +
            "# ends as one that Ctrl+C stopped, so that a loop of the shell ends too.\n" +
            "if [ \"$hits\" -gt 0 ] && { [ \"$code\" -eq 130 ] || { [ -n \"$killed\" ] && [ \"$code\" -eq 137 ]; }; }; then\n" +
            "    trap - INT\n" +
            "    kill -INT \"$$\"\n" +
            "fi\n" +
            "exit \"$code\"\n")
            .Replace("@TOOL@", tool).Replace("@EXE@", Sh(exe)).Replace("@ROOT@", Sh(mountRoot)).Replace("@DISTRO@", Sh(distribution))
            .Replace("@US@", Wsl.Separator.ToString());

        /// <summary>Tab completion for bash: one function for both programs, which asks the one on the line.</summary>
        public static string BashCompletion() =>
            Header +
            "# Tab completion for vMac-M's vmacmctl and vmacmsrvctl in bash. The programs say what fits where the cursor is.\n" +
            "_vmac_m_complete() {\n" +
            "    local tool=vmacmctl\n" +
            "    [[ ${COMP_WORDS[0]##*/} == vmacmsrvctl* ]] && tool=vmacmsrvctl\n" +
            "    # The words up to the cursor as the shell would pass them on, without their quotes. Bash's\n" +
            "    # own list splits them at = and : too, which the programs' words hold.\n" +
            "    local line=${COMP_LINE:0:COMP_POINT}\n" +
            "    local -a words=()\n" +
            "    local word='' quote='' open='' c\n" +
            "    local -i i n=${#line} begin=0\n" +
            "    for ((i = 0; i < n; i++)); do\n" +
            "        c=${line:i:1}\n" +
            "        if [[ $quote == \"'\" ]]; then\n" +
            "            if [[ $c == \"'\" ]]; then quote=''; else word+=$c; fi\n" +
            "        elif [[ $quote == '\"' ]]; then\n" +
            "            if [[ $c == '\"' ]]; then\n" +
            "                quote=''\n" +
            "            elif [[ $c == '\\' && ${line:i+1:1} == [\\\"\\\\\\$\\`] ]]; then\n" +
            "                i+=1\n" +
            "                word+=${line:i:1}\n" +
            "            else\n" +
            "                word+=$c\n" +
            "            fi\n" +
            "        elif [[ $c == \"'\" || $c == '\"' ]]; then\n" +
            "            quote=$c\n" +
            "            open=1\n" +
            "        elif [[ $c == '\\' && i+1 -lt n ]]; then\n" +
            "            i+=1\n" +
            "            word+=${line:i:1}\n" +
            "            open=1\n" +
            "        elif [[ $c == [[:space:]] ]]; then\n" +
            "            if [[ -n $open ]]; then words+=(\"$word\"); fi\n" +
            "            word=''\n" +
            "            open=''\n" +
            "            begin=i+1\n" +
            "        else\n" +
            "            word+=$c\n" +
            "            open=1\n" +
            "        fi\n" +
            "    done\n" +
            "    # words[0] is the program itself; word is the one at the cursor, which may be empty.\n" +
            "    local -a found=()\n" +
            "    mapfile -t found < <(" + CommandFolder + "/$tool __complete \"w:$word\" \"${words[@]:1}\" 2>/dev/null)\n" +
            "    # Bash puts in what it takes for the word at the cursor, and that starts after the last = or :\n" +
            "    # of the programs' word. The part before it stays as it is typed.\n" +
            "    local cur=${COMP_WORDS[COMP_CWORD]-} typed=${line:begin} before='' f\n" +
            "    [[ $cur == [=:@] ]] && cur=''\n" +
            "    if [[ -n $typed && $typed != *[\\'\\\"\\\\]* && ${#cur} -lt ${#typed} && $typed == *\"$cur\" ]]; then\n" +
            "        before=${typed:0:${#typed}-${#cur}}\n" +
            "    fi\n" +
            "    COMPREPLY=()\n" +
            "    for f in \"${found[@]}\"; do\n" +
            "        f=${f%$'\\r'}\n" +
            "        [[ -n $f ]] || continue\n" +
            "        if [[ -n $before && $f == \"$before\"* ]]; then f=${f:${#before}}; fi\n" +
            "        printf -v f '%q' \"$f\"\n" +
            "        COMPREPLY+=(\"$f\")\n" +
            "    done\n" +
            "}\n" +
            "# Where the programs name nothing, a file or a folder fits: bash completes those itself.\n" +
            "complete -o default -o bashdefault -F _vmac_m_complete vmacmctl vmacmsrvctl\n";

        /// <summary>For the login shells of bash: where the bash-completion package is not there, nothing else loads the completion.</summary>
        public static string ProfileScript() =>
            Header +
            "# Tab completion for vMac-M's vmacmctl and vmacmsrvctl in the login shells of bash. Where the\n" +
            "# bash-completion package is on, bash loads it by itself too, in every shell.\n" +
            "if [ -n \"${BASH_VERSION-}\" ] && [ -n \"${PS1-}\" ] && [ -r " + BashFolder + "/vmacmctl ]; then\n" +
            "    . " + BashFolder + "/vmacmctl\n" +
            "fi\n";

        /// <summary>Tab completion for zsh: a completion function for both programs, which zsh's compinit finds in its site-functions.</summary>
        public static string ZshCompletion() =>
            "#compdef vmacmctl vmacmsrvctl\n" + Header +
            "# Tab completion for vMac-M's vmacmctl and vmacmsrvctl in zsh. The programs say what fits where the cursor is.\n" +
            "\n" +
            "local tool=vmacmctl word\n" +
            "local -a before found\n" +
            "[[ ${service:-${words[1]}} == *vmacmsrvctl* ]] && tool=vmacmsrvctl\n" +
            "# The words before the cursor's, and the cursor's word up to the cursor, without their quotes.\n" +
            "for word in \"${(@)words[2,CURRENT-1]}\"; do\n" +
            "    before+=(\"${(Q)word}\")\n" +
            "done\n" +
            "found=(\"${(@f)$(" + CommandFolder + "/$tool __complete \"w:${(Q)PREFIX}\" \"${before[@]}\" 2>/dev/null)}\")\n" +
            "found=(\"${(@)found%$'\\r'}\")\n" +
            "found=(${found:#})\n" +
            "if (( ${#found} )); then\n" +
            "    # The programs match without regard to case: so does zsh here.\n" +
            "    compadd -M 'm:{a-zA-Z}={A-Za-z}' -a found\n" +
            "else\n" +
            "    # Where the programs name nothing, a file or a folder fits.\n" +
            "    _files\n" +
            "fi\n";

        /// <summary>Tab completion for fish, for one program: fish loads the file of a command's name.</summary>
        public static string FishCompletion(string tool) => (
            Header +
            "# Tab completion for vMac-M's @TOOL@ in fish. The program says what fits where the cursor is.\n" +
            "function __@TOOL@_complete\n" +
            "    # The words before the cursor's, and the cursor's word up to the cursor. fish 4 names the first\n" +
            "    # -x, earlier versions -o.\n" +
            "    set -l words (commandline -xpc 2>/dev/null; or commandline -opc)\n" +
            "    set -l partial (commandline -ct)\n" +
            "    # The word as it is meant, without the backslashes it is typed with. One whose quote is still\n" +
            "    # open stays as it is: the program takes the quote off.\n" +
            "    set -l plain (string unescape -- \"$partial\" 2>/dev/null); or set plain \"$partial\"\n" +
            "    # The words after the program's own name, which may follow another word, as after sudo.\n" +
            "    while set -q words[1]\n" +
            "        set -l first $words[1]\n" +
            "        set -e words[1]\n" +
            "        if string match -q -r '(^|/)@TOOL@$' -- $first\n" +
            "            break\n" +
            "        end\n" +
            "    end\n" +
            "    set -l found (" + CommandFolder + "/@TOOL@ __complete \"w:$plain\" $words 2>/dev/null | string trim -r -c \\r)\n" +
            "    if set -q found[1]\n" +
            "        printf '%s\\n' $found\n" +
            "    else\n" +
            "        # Where the program names nothing, a file or a folder fits.\n" +
            "        __fish_complete_path \"$partial\"\n" +
            "    end\n" +
            "end\n" +
            "complete -c @TOOL@ -f -a '(__@TOOL@_complete)'\n").Replace("@TOOL@", tool);

        sealed class Item
        {
            public string Path;
            public string Content;
            /// <summary>For a link: what it leads to, beside it.</summary>
            public string LinkTo;
            public bool Executable;
        }

        /// <summary>The files of an installation, with their contents for a distribution.</summary>
        static List<Item> Items(string bin, string mountRoot, string distribution)
        {
            var items = new List<Item>();
            foreach (string tool in Tools)
                items.Add(new Item { Path = CommandFolder + "/" + tool, Content = Command(tool, bin + "/" + tool + ".exe", mountRoot, distribution), Executable = true });
            items.Add(new Item { Path = BashFolder + "/vmacmctl", Content = BashCompletion() });
            // bash-completion loads the file of a command's name: the one file serves both.
            items.Add(new Item { Path = BashFolder + "/vmacmsrvctl", LinkTo = "vmacmctl" });
            items.Add(new Item { Path = ProfileFile, Content = ProfileScript() });
            items.Add(new Item { Path = ZshFile, Content = ZshCompletion() });
            foreach (string tool in Tools)
                items.Add(new Item { Path = FishFolder + "/" + tool + ".fish", Content = FishCompletion(tool) });
            return items;
        }

        /// <summary>
        /// What tells this vMac-M's commands from another's: its folder, and every line of what it
        /// would put into a distribution. A distribution keeps the stamp of what it got.
        /// </summary>
        public static string Stamp
        {
            get
            {
                var all = new StringBuilder(ToolsFolder.ToLowerInvariant()).Append('\n');
                foreach (Item item in Items("BIN", "ROOT", "NAME"))
                    all.Append(item.Path).Append('\n').Append(item.Content ?? item.LinkTo).Append('\n');
                using (var sha = SHA256.Create())
                    return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(all.ToString())).Take(8).Select(b => b.ToString("x2")));
            }
        }

        // ------------------------------------------------------------------ which distributions have them

        /// <summary>
        /// The names of the distributions this vMac-M put its commands into, in its data folder:
        /// Install.cmd brings those up to date (Refresh), and a removal of vMac-M takes the commands
        /// out of them (RemoveEverywhere), without a look into every distribution of the PC.
        /// </summary>
        sealed class Record
        {
            public List<string> Distributions { get; set; } = new List<string>();
        }

        static List<string> Recorded()
        {
            try
            {
                return Json.Load<Record>(Path.Combine(Paths.Data, "wsl.json")).Distributions ?? new List<string>();
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is InvalidOperationException)
            {
                return new List<string>(); // no data folder, or a file that is no list: nothing is known
            }
        }

        static void Note(string name, bool has)
        {
            try
            {
                List<string> names = Recorded();
                int before = names.Count;
                names.RemoveAll(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
                if (has)
                    names.Add(name);
                else if (names.Count == before)
                    return;
                Json.Save(Path.Combine(Paths.Data, "wsl.json"), new Record { Distributions = names });
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
            {
                // The programs run from a folder that is no installation: there is no data folder to keep the list in.
            }
        }

        /// <summary>
        /// Brings the commands up to date in the distributions that got them from this vMac-M, where
        /// they are another version's now, as after an update of vMac-M. Says what it did and what
        /// did not work. A distribution that is gone, or has the commands no longer, leaves the list.
        /// </summary>
        public static List<string> Refresh()
        {
            var notes = new List<string>();
            List<string> names = Recorded();
            if (names.Count == 0)
                return notes;
            List<WslDistribution> all = Distributions();
            foreach (string name in names)
            {
                WslDistribution d = all.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
                if (d == null || d.Owner != null)
                {
                    Note(name, false);
                    continue;
                }
                WslState s = Look(d);
                // The commands are gone, or another vMac-M of this PC put its own there since: they are not this one's to change.
                if (s.NoShell || (s.Problem == null && (s.Commands == "none" || !OfThisFolder(s))))
                {
                    Note(name, false);
                    continue;
                }
                if (s.Problem == null && (s.Commands == "other" || s.Commands == "incomplete"))
                {
                    s = Install(d);
                    if (s.Commands == "current")
                        notes.Add($"vmacmctl and vmacmsrvctl in the WSL distribution {d.Name} are up to date.");
                }
                if (s.Problem != null)
                    notes.Add($"vmacmctl and vmacmsrvctl in the WSL distribution {d.Name} stay as they are: {s.Problem} \"vmacmsrvctl wsl install --distro {d.Name}\" tries again.");
            }
            return notes;
        }

        /// <summary>Takes the commands out of every distribution that got them from this vMac-M. Says where that did not work.</summary>
        public static List<string> RemoveEverywhere()
        {
            var notes = new List<string>();
            List<string> names = Recorded();
            if (names.Count == 0)
                return notes;
            List<WslDistribution> all = Distributions();
            foreach (string name in names)
            {
                WslDistribution d = all.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
                if (d == null || d.Owner != null)
                {
                    Note(name, false);
                    continue;
                }
                WslState s = Look(d);
                if (s.NoShell || (s.Problem == null && !OfThisFolder(s)))
                {
                    Note(name, false);
                    continue;
                }
                if (s.Problem == null)
                    s = Remove(d);
                if (s.Problem != null)
                    notes.Add($"vmacmctl and vmacmsrvctl stay in the WSL distribution {d.Name}: {s.Problem} \"vmacmsrvctl wsl remove --distro {d.Name}\" tries again.");
            }
            return notes;
        }

        /// <summary>
        /// Whether the commands in a distribution are this vMac-M's to change: they start the programs
        /// of this folder, or those of a folder that has the programs no longer, as after vMac-M
        /// moved. Those of another vMac-M that is still there are not.
        /// </summary>
        static bool OfThisFolder(WslState s)
        {
            if (string.IsNullOrEmpty(s.Tools) || string.Equals(s.Tools, ToolsFolder, StringComparison.OrdinalIgnoreCase))
                return true;
            try
            {
                return !File.Exists(Path.Combine(s.Tools, "vmacmsrvctl.exe"));
            }
            catch (ArgumentException)
            {
                return true; // the list names no folder at all: no vMac-M is there
            }
        }

        /// <summary>
        /// A sentence for setup's notes where this PC has Linux distributions of WSL 2 and this
        /// vMac-M put its commands into none: how to. Null otherwise. It asks Windows' registry
        /// alone, and starts nothing.
        /// </summary>
        public static string Hint()
        {
            try
            {
                if (Recorded().Count > 0 || !Distributions(false).Any(d => d.Owner == null && d.Version == 2))
                    return null;
            }
            catch (Exception e) when (e is System.Security.SecurityException || e is UnauthorizedAccessException || e is IOException)
            {
                return null;
            }
            return "This PC has Linux distributions of WSL: \"vmacmsrvctl wsl install\" puts vmacmctl and vmacmsrvctl into them.";
        }

        // ------------------------------------------------------------------ looking, installing, removing

        /// <summary>The start of each script: how it answers, and how it tells a file of vMac-M's.</summary>
        static string ScriptStart() =>
            "say() { printf '%s=%s\\n' \"$1\" \"$2\"; }\n" +
            "say sh 1\n" +
            "ours() {\n" +
            "    if [ -L \"$1\" ]; then [ \"$(readlink \"$1\")\" = vmacmctl ]; return; fi\n" +
            "    [ -f \"$1\" ] || return 1\n" +
            "    l1= l2= l3=\n" +
            "    { read -r l1; read -r l2; read -r l3; } < \"$1\" 2>/dev/null\n" +
            "    case \"$l1$l2$l3\" in *'" + Mark + "'*) return 0 ;; esac\n" +
            "    return 1\n" +
            "}\n" +
            "manifest=" + Sh(Manifest) + "\n";

        static string LookScript()
        {
            var sb = new StringBuilder(ScriptStart());
            sb.Append("bin=$(wslpath -u ").Append(Sh(ToolsFolder)).Append(" 2>/dev/null) || bin=\n");
            sb.Append("say bin \"$bin\"\n");
            sb.Append("drive=$(wslpath -u ").Append(Sh(Path.GetPathRoot(ToolsFolder))).Append(" 2>/dev/null) || drive=\n");
            sb.Append("say drive \"$drive\"\n");
            sb.Append("[ -n \"$bin\" ] && [ -f \"$bin/vmacmctl.exe\" ] && [ -f \"$bin/vmacmsrvctl.exe\" ] && say exe 1\n");
            sb.Append("for f in /proc/sys/fs/binfmt_misc/WSLInterop /proc/sys/fs/binfmt_misc/WSLInterop-late; do\n");
            sb.Append("    state=; [ -r \"$f\" ] && read -r state < \"$f\"\n");
            sb.Append("    [ \"$state\" = enabled ] && say interop 1\n");
            sb.Append("done\n");
            sb.Append("for s in bash zsh fish; do command -v \"$s\" >/dev/null 2>&1 && say shell \"$s\"; done\n");
            sb.Append("{ [ -r /usr/share/bash-completion/bash_completion ] || [ -r /etc/bash_completion ]; } && say bashcompletion 1\n");
            sb.Append("command -v setsid >/dev/null 2>&1 && say setsid 1\n");
            sb.Append("if [ -f \"$manifest\" ]; then\n");
            sb.Append("    say manifest 1\n");
            sb.Append("    while IFS= read -r line; do\n");
            sb.Append("        case $line in\n");
            sb.Append("            stamp=*|tools=*|dir=*) say listed \"$line\" ;;\n");
            sb.Append("            file=*) say listed \"$line\"; p=${line#file=}; [ -e \"$p\" ] || [ -L \"$p\" ] || say gone \"$p\" ;;\n");
            sb.Append("        esac\n");
            sb.Append("    done < \"$manifest\"\n");
            sb.Append("fi\n");
            sb.Append("for p in");
            foreach (Item item in Items("BIN", "ROOT", "NAME"))
                sb.Append(' ').Append(Sh(item.Path));
            sb.Append("; do\n");
            sb.Append("    if [ -e \"$p\" ] || [ -L \"$p\" ]; then\n");
            sb.Append("        if ours \"$p\"; then say ours \"$p\"; else say foreign \"$p\"; fi\n");
            sb.Append("    fi\n");
            sb.Append("done\n");
            return sb.ToString();
        }

        /// <summary>Looks into a distribution: its shells, and what it has of vMac-M's commands. It starts a distribution that is off.</summary>
        public static WslState Look(WslDistribution d)
        {
            var state = new WslState { Distribution = d };
            if (d.Owner != null)
            {
                state.Problem = $"{d.Name} is {d.Owner}'s own distribution, which vMac-M leaves as it is.";
                return state;
            }
            var said = RunScript(d, LookScript(), out state.Problem, out state.NoShell);
            if (state.NoShell)
                state.Commands = "none";
            if (state.Problem != null)
                return state;
            string Value(string key) => said.FirstOrDefault(kv => kv.Key == key).Value;
            state.Bin = string.IsNullOrEmpty(Value("bin")) || Value("exe") == null ? null : Value("bin").TrimEnd('/');
            // "/mnt/c/" for the drive C: without the letter, it is where the distribution mounts the drives.
            string drive = (Value("drive") ?? "").TrimEnd('/');
            state.MountRoot = drive.Length >= 2 ? drive.Substring(0, drive.Length - 1) : "/mnt/";
            state.Interop = Value("interop") != null;
            state.BashCompletion = Value("bashcompletion") != null;
            state.Setsid = Value("setsid") != null;
            state.Shells = said.Where(kv => kv.Key == "shell").Select(kv => kv.Value).ToList();
            string stamp = null;
            foreach (string listed in said.Where(kv => kv.Key == "listed").Select(kv => kv.Value))
            {
                if (listed.StartsWith("stamp=", StringComparison.Ordinal))
                    stamp = listed.Substring(6);
                else if (listed.StartsWith("tools=", StringComparison.Ordinal))
                    state.Tools = listed.Substring(6);
                else if (listed.StartsWith("file=", StringComparison.Ordinal))
                    state.Files.Add(listed.Substring(5));
                else if (listed.StartsWith("dir=", StringComparison.Ordinal))
                    state.Folders.Add(listed.Substring(4));
            }
            var ours = said.Where(kv => kv.Key == "ours").Select(kv => kv.Value).ToList();
            state.Foreign = said.Where(kv => kv.Key == "foreign").Select(kv => kv.Value).Where(p => !state.Files.Contains(p)).ToList();
            bool listedAll = Value("manifest") != null;
            if (!listedAll)
            {
                // Files of vMac-M's without their list: what an installation that broke off left.
                state.Files.AddRange(ours);
                state.Commands = ours.Count > 0 ? "incomplete" : "none";
            }
            else if (said.Any(kv => kv.Key == "gone") || (stamp == Stamp && state.Bin == null))
                state.Commands = "incomplete";
            else
                state.Commands = stamp == Stamp ? "current" : "other";
            return state;
        }

        /// <summary>The folders above a file, from the first one that may be missing down to the file's own.</summary>
        static IEnumerable<string> FoldersFor(string file)
        {
            string[] parts = file.Split('/');
            // "/usr" and "/etc" are there in every distribution.
            for (int i = 3; i < parts.Length; i++)
                yield return string.Join("/", parts.Take(i));
        }

        /// <summary>
        /// Puts the commands and their Tab completion into a distribution, in place of the ones of
        /// an earlier installation. Nothing changes where a file at one of their places is not
        /// vMac-M's, or where the distribution can't start the programs.
        /// </summary>
        public static WslState Install(WslDistribution d)
        {
            WslState before = Look(d);
            if (before.Problem != null)
                return before;
            if (before.Bin == null)
            {
                before.Problem = $"{d.Name} does not have vMac-M's folder {ToolsFolder}: it mounts the drives of Windows only where " +
                                 "[automount] is on in its /etc/wsl.conf. Turn that on, run \"wsl --terminate " + d.Name + "\", and install again.";
                return before;
            }
            if (!before.Interop)
            {
                before.Problem = $"{d.Name} does not start programs of Windows: its [interop] is off in /etc/wsl.conf, or its binfmt_misc entry " +
                                 "WSLInterop is gone. vMac-M's commands start its programs of Windows, so they need it.";
                return before;
            }
            if (before.Foreign.Count > 0)
            {
                before.Problem = $"{d.Name} has {string.Join(", ", before.Foreign)}, which vMac-M did not put there, so it stays. " +
                                 "Rename it, then install again.";
                return before;
            }
            List<Item> items = Items(before.Bin, before.MountRoot, d.Name);
            var sb = new StringBuilder(ScriptStart());
            // What this run made goes again where a later step fails.
            sb.Append("new=\nmade=\n");
            sb.Append("fail() {\n");
            sb.Append("    rm -f \"$manifest.vmac-m-new\"");
            foreach (Item item in items)
                sb.Append(' ').Append(Sh(item.Path + ".vmac-m-new"));
            sb.Append('\n');
            sb.Append("    printf '%s' \"$new\" | while IFS= read -r p; do [ -n \"$p\" ] && rm -f \"$p\"; done\n");
            sb.Append("    back=; old=$IFS; IFS='\n'; for p in $made; do back=\"$p\n$back\"; done; IFS=$old\n");
            sb.Append("    printf '%s' \"$back\" | while IFS= read -r p; do [ -n \"$p\" ] && rmdir \"$p\" 2>/dev/null; done\n");
            sb.Append("    say error \"$1\"\n");
            sb.Append("    exit 1\n");
            sb.Append("}\n");
            sb.Append("need() {\n");
            sb.Append("    [ -d \"$1\" ] && return 0\n");
            sb.Append("    mkdir \"$1\" 2>/dev/null && chmod 755 \"$1\" || fail \"").Append(d.Name).Append(" did not let root make the folder $1.\"\n");
            sb.Append("    made=\"$made$1\n\"\n");
            sb.Append("}\n");
            // The folders an earlier installation made stay in the list: a remove takes them too.
            sb.Append("kept=\n");
            sb.Append("if [ -f \"$manifest\" ]; then\n");
            sb.Append("    while IFS= read -r line; do case $line in dir=*) kept=\"$kept$line\n\" ;; esac; done < \"$manifest\"\n");
            sb.Append("fi\n");
            var folders = new List<string>();
            foreach (string folder in items.Select(i => i.Path).Concat(new[] { Manifest }).SelectMany(FoldersFor))
                if (!folders.Contains(folder))
                    folders.Add(folder);
            foreach (string folder in folders)
                sb.Append("need ").Append(Sh(folder)).Append('\n');
            int n = 0;
            foreach (Item item in items)
            {
                string path = Sh(item.Path), part = Sh(item.Path + ".vmac-m-new");
                sb.Append("[ -e ").Append(path).Append(" ] || [ -L ").Append(path).Append(" ] || new=\"$new\"").Append(Sh(item.Path + "\n")).Append('\n');
                if (item.LinkTo != null)
                {
                    sb.Append("ln -sf ").Append(Sh(item.LinkTo)).Append(' ').Append(part).Append(" && mv -f ").Append(part).Append(' ').Append(path)
                      .Append(" || fail \"").Append(d.Name).Append(" did not let root write ").Append(item.Path).Append(".\"\n");
                    continue;
                }
                string end = "VMAC_M_END_OF_FILE_" + (++n);
                sb.Append("cat > ").Append(part).Append(" <<'").Append(end).Append("' || fail \"").Append(d.Name).Append(" did not let root write ")
                  .Append(item.Path).Append(".\"\n");
                sb.Append(item.Content);
                sb.Append(end).Append('\n');
                sb.Append("chmod ").Append(item.Executable ? "755" : "644").Append(' ').Append(part).Append(" && mv -f ").Append(part).Append(' ').Append(path)
                  .Append(" || fail \"").Append(d.Name).Append(" did not let root write ").Append(item.Path).Append(".\"\n");
            }
            // The list of it all, for remove and status.
            sb.Append("{\n");
            sb.Append("    printf '%s\\n' ").Append(Sh("# " + Mark + ". What \"vmacmsrvctl wsl install\" put into this distribution: \"vmacmsrvctl wsl remove\" takes out these files,")).Append('\n');
            sb.Append("    printf '%s\\n' ").Append(Sh("# and of these folders the ones that are empty then.")).Append('\n');
            sb.Append("    printf '%s\\n' ").Append(Sh("stamp=" + Stamp)).Append('\n');
            sb.Append("    printf '%s\\n' ").Append(Sh("tools=" + ToolsFolder)).Append('\n');
            foreach (Item item in items)
                sb.Append("    printf '%s\\n' ").Append(Sh("file=" + item.Path)).Append('\n');
            sb.Append("    printf '%s' \"$kept\"\n");
            sb.Append("    old=$IFS; IFS='\n'; for p in $made; do case \"$kept\" in *\"dir=$p\n\"*) ;; *) printf '%s\\n' \"dir=$p\" ;; esac; done; IFS=$old\n");
            sb.Append("} > \"$manifest.vmac-m-new\" && chmod 644 \"$manifest.vmac-m-new\" && mv -f \"$manifest.vmac-m-new\" \"$manifest\" || fail \"")
              .Append(d.Name).Append(" did not let root write ").Append(Manifest).Append(".\"\n");
            // The proof that it works: the program of Windows answers through the new command.
            sb.Append("if ").Append(Sh(CommandFolder + "/vmacmsrvctl")).Append(" --version >/dev/null 2>&1 </dev/null; then say runs 1; else say runs 0; fi\n");
            sb.Append("say done 1\n");

            // The list in the data folder names the distribution before the first file goes in: an installation
            // that breaks off, as by Ctrl+C, leaves files that a removal of vMac-M then still finds.
            Note(d.Name, true);
            var said = RunScript(d, sb.ToString(), out string problem);
            WslState after = Look(d);
            if (after.Problem == null && after.Commands == "none")
                Note(d.Name, false);
            if (problem != null)
            {
                after.Problem = problem;
                return after;
            }
            if (!said.Any(kv => kv.Key == "done"))
            {
                after.Problem = $"The installation in {d.Name} broke off.";
                return after;
            }
            if (said.FirstOrDefault(kv => kv.Key == "runs").Value != "1")
                after.Problem = $"The commands are in {d.Name}, but vmacmsrvctl did not start from there: the distribution does not start programs of Windows now. " +
                                "\"wsl --shutdown\" and a new start of the distribution bring that back.";
            return after;
        }

        /// <summary>Takes out of a distribution what an install put in: the files of its list, and the folders it made where they are empty then.</summary>
        public static WslState Remove(WslDistribution d)
        {
            WslState before = Look(d);
            if (before.Problem == null && before.Commands == "none")
                Note(d.Name, false);
            if (before.Problem != null || before.Commands == "none")
                return before;
            var sb = new StringBuilder(ScriptStart());
            sb.Append("dirs=\n");
            sb.Append("gone() { if [ -e \"$1\" ] || [ -L \"$1\" ]; then rm -f \"$1\" && say removed \"$1\" || say stays \"$1\"; fi; }\n");
            sb.Append("if [ -f \"$manifest\" ]; then\n");
            sb.Append("    while IFS= read -r line; do\n");
            sb.Append("        case $line in\n");
            sb.Append("            file=*) gone \"${line#file=}\" ;;\n");
            sb.Append("            dir=*) dirs=\"${line#dir=}\n$dirs\" ;;\n");
            sb.Append("        esac\n");
            sb.Append("    done < \"$manifest\"\n");
            sb.Append("    gone \"$manifest\"\n");
            sb.Append("else\n");
            // No list: the files that carry vMac-M's mark, at the places an install writes to.
            sb.Append("    for p in");
            foreach (Item item in Items("BIN", "ROOT", "NAME"))
                sb.Append(' ').Append(Sh(item.Path));
            sb.Append("; do ours \"$p\" && gone \"$p\"; done\n");
            sb.Append("fi\n");
            // The folders, the deepest first: one that holds something else stays.
            sb.Append("printf '%s' \"$dirs\" | while IFS= read -r p; do\n");
            sb.Append("    [ -n \"$p\" ] && [ -d \"$p\" ] && { rmdir \"$p\" 2>/dev/null && say removed \"$p\" || say stays \"$p\"; }\n");
            sb.Append("done\n");
            sb.Append("say done 1\n");
            var said = RunScript(d, sb.ToString(), out string problem);
            WslState after = Look(d);
            after.Done = said.Where(kv => kv.Key == "removed").Select(kv => kv.Value).ToList();
            if (after.Problem == null && after.Commands == "none")
                Note(d.Name, false);
            if (problem != null)
                after.Problem = problem;
            else if (after.Problem == null && after.Commands != "none")
                after.Problem = $"{d.Name} did not let root remove {string.Join(", ", after.Files)}.";
            return after;
        }
    }
}
