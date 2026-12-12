// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using VMacM.Cli;

namespace VMacM
{
    /// <summary>
    /// vmacmctl and vmacmsrvctl for the shells of WSL. A shell of Linux starts them through the
    /// commands that "vmacmsrvctl wsl install" puts into a distribution (WslSetup.cs). Those say
    /// so in the variable VMACM_WSL, which WSL passes on to programs of Windows. The programs then
    /// take files and folders as paths of Linux, show the paths of Windows they print as paths of
    /// Linux, end their lines with LF where their output goes to a pipe or a file, and stop on
    /// Ctrl+C as they do on Windows.
    ///
    /// How WSL starts a program of Windows decides the rest (seen with WSL 3.0.5). Where input,
    /// output and errors are all a terminal, the program gets a console of its own: Ctrl+C reaches
    /// it as on Windows, and the console's code page is its own to set. Where one of the three is a
    /// pipe or a file, all three are pipes: Ctrl+C ends the program's starter in Linux, upon which
    /// WSL ends the program at once, before it could end what it started in macOS. The command in
    /// the distribution keeps the starter out of the terminal's reach then, and passes the
    /// interrupt on through a named event (Listen).
    /// </summary>
    public static class Wsl
    {
        /// <summary>The variable the command in the distribution sets: fields with the separator between them.</summary>
        public const string Variable = "VMACM_WSL";
        /// <summary>The form of the variable this code reads: its first field.</summary>
        public const string Form = "1";
        public const char Separator = '\x1f';
        /// <summary>"vmacmctl __wsl-interrupt TOKEN": the command in the distribution runs this on Ctrl+C.</summary>
        public const string InterruptCommand = "__wsl-interrupt";

        static bool inputIsTerminal;

        /// <summary>The paths of the distribution whose shell started this program; null where none did.</summary>
        public static WslPaths Current { get; private set; }

        /// <summary>Whether a shell of WSL started this program.</summary>
        public static bool On => Current != null;

        /// <summary>
        /// For the message about an environment variable that is not set: in a shell of WSL, the
        /// variable may be set there and still not reach this program, which WSL gives only the
        /// variables that WSLENV names. Empty on Windows.
        /// </summary>
        public static string VariableHint(string name) =>
            On ? $" In a shell of WSL, a variable reaches vMac-M once WSLENV names it: export WSLENV={name}/w:$WSLENV" : "";

        /// <summary>
        /// Whether this program's input is a pipe or a file. A terminal of Linux is none, also where
        /// WSL hands it over as a pipe: "vmacmctl exec VM COMMAND | grep x" has pipes for all three,
        /// and waits for no input.
        /// </summary>
        public static bool InputRedirected => Console.IsInputRedirected && !inputIsTerminal;

        /// <summary>
        /// Reads what the command in the distribution said, and sets this program up for its shell.
        /// Returns an exit code where the arguments were the interrupt for another program, which
        /// is all this run then does.
        /// </summary>
        public static int? Enter(string[] argv)
        {
            if (argv.Length > 0 && argv[0] == InterruptCommand)
                return Interrupt(argv.Length > 1 ? argv[1] : "");
            string said = Environment.GetEnvironmentVariable(Variable);
            if (string.IsNullOrEmpty(said))
                return null;
            // The programs this one starts are Windows' own again.
            Environment.SetEnvironmentVariable(Variable, null);
            string[] f = said.Split(Separator);
            if (f.Length < 6 || f[0] != Form || f[1].Length == 0)
            {
                Console.Error.WriteLine("The commands of vMac-M in this WSL distribution are of another version. " +
                                        "\"vmacmsrvctl wsl install\" on Windows brings them up to date.");
                return null;
            }
            var asked = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 6; i + 1 < f.Length; i += 2)
                if (f[i].Length > 0 && f[i + 1].Length > 0)
                    asked[f[i]] = f[i + 1];
            Current = new WslPaths(f[1], f[2], f[3], HostOf(asked.Values), asked);
            inputIsTerminal = f[4].IndexOf('0') >= 0;

            // The data folder and vMac-M's folder, where the shell names them as paths of Linux.
            foreach (string name in new[] { "VMACM_DATA", "VMACM_ROOT" })
            {
                string value = Environment.GetEnvironmentVariable(name);
                if (!string.IsNullOrEmpty(value) && value[0] == '/')
                    Environment.SetEnvironmentVariable(name, Current.ToWindows(value));
            }

            bool outPiped = Console.IsOutputRedirected, errorsPiped = Console.IsErrorRedirected;
            if (!outPiped || !errorsPiped || !Console.IsInputRedirected)
            {
                // The console is this program's alone, and a terminal of Linux reads and writes UTF-8:
                // text beyond the PC's own code page shows, and so do the bytes a command passes on.
                try
                {
                    Console.OutputEncoding = new UTF8Encoding(false);
                    Console.InputEncoding = new UTF8Encoding(false);
                }
                catch (IOException)
                {
                }
            }
            Console.SetOut(new WslWriter(Console.Out, outPiped, Current));
            if (errorsPiped)
                Console.SetError(new WslWriter(Console.Error, true, null));
            // A carriage return that still waits for what follows it goes out as the program ends.
            AppDomain.CurrentDomain.ProcessExit += (s, e) =>
            {
                try
                {
                    Console.Out.Flush();
                    Console.Error.Flush();
                }
                catch (Exception x) when (x is IOException || x is ObjectDisposedException)
                {
                }
            };
            EndAsInterrupted();
            if (f[5].Length > 0)
                Listen(f[5]);
            return null;
        }

        /// <summary>\\wsl.localhost or \\wsl$: the name the distribution itself gave its files, else the one this Windows has.</summary>
        static string HostOf(IEnumerable<string> windowsPaths)
        {
            foreach (string p in windowsPaths)
            {
                if (p.StartsWith(@"\\wsl.localhost\", StringComparison.OrdinalIgnoreCase))
                    return "wsl.localhost";
                if (p.StartsWith(@"\\wsl$\", StringComparison.OrdinalIgnoreCase))
                    return "wsl$";
            }
            try
            {
                string here = Environment.CurrentDirectory;
                if (here.StartsWith(@"\\wsl$\", StringComparison.OrdinalIgnoreCase))
                    return "wsl$";
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
            return null;
        }

        // ------------------------------------------------------------------ Ctrl+C

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GenerateConsoleCtrlEvent(uint ctrlEvent, uint processGroup);

        delegate bool ConsoleCtrlHandler(uint ctrlEvent);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetConsoleCtrlHandler(ConsoleCtrlHandler handler, bool add);

        [DllImport("kernel32.dll")]
        static extern void ExitProcess(uint exitCode);

        /// <summary>Windows calls it for as long as the program runs: it must not be collected.</summary>
        static ConsoleCtrlHandler unhandled;

        /// <summary>
        /// Where no part of the program takes a Ctrl+C, Windows ends the program with a code of its
        /// own (0xC000013A), of which a shell of Linux reads the last byte: 58, which says nothing
        /// there. Such a program ends with 130 here, which every shell of Linux reads as "Ctrl+C
        /// stopped it". Windows asks the handlers of a program the last one first: this one is set
        /// before any other, so it comes where none of the others took the key.
        /// </summary>
        static void EndAsInterrupted()
        {
            unhandled = ctrlEvent =>
            {
                // 0 is Ctrl+C, 1 Ctrl+Break; a closed window, a logoff and a shutdown stay Windows' own.
                if (ctrlEvent > 1)
                    return false;
                ExitProcess(130);
                return true;
            };
            SetConsoleCtrlHandler(unhandled, true);
        }

        /// <summary>The event's name: the token's letters, digits, dots and hyphens.</summary>
        static string EventName(string token)
        {
            var sb = new StringBuilder(@"Local\vMac-M.wsl.");
            foreach (char c in token)
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '.' || c == '_')
                    sb.Append(c);
            return sb.Length > 200 ? sb.ToString(0, 200) : sb.ToString();
        }

        /// <summary>
        /// Waits for the interrupt of the command in the distribution, and passes it on as the Ctrl+C
        /// of this program's console: every part of the program that handles Ctrl+C then does what
        /// it does on Windows.
        /// </summary>
        static void Listen(string token)
        {
            EventWaitHandle interrupt;
            try
            {
                interrupt = new EventWaitHandle(false, EventResetMode.AutoReset, EventName(token));
            }
            catch (Exception e) when (e is UnauthorizedAccessException || e is IOException || e is WaitHandleCannotBeOpenedException)
            {
                return;
            }
            new Thread(() =>
            {
                while (true)
                {
                    interrupt.WaitOne();
                    // Without a console there is no Ctrl+C to send: the program ends as one that Ctrl+C stopped.
                    if (!GenerateConsoleCtrlEvent(0, 0))
                        Environment.Exit(130);
                }
            }) { IsBackground = true, Name = "WSL interrupt" }.Start();
        }

        static int Interrupt(string token)
        {
            try
            {
                using (EventWaitHandle interrupt = EventWaitHandle.OpenExisting(EventName(token)))
                    interrupt.Set();
                return 0;
            }
            catch (Exception e) when (e is WaitHandleCannotBeOpenedException || e is UnauthorizedAccessException || e is IOException)
            {
                return 1; // the program has ended, or never listened
            }
        }

        // ------------------------------------------------------------------ the Linux file system

        /// <summary>
        /// Splits a path of Windows that leads into a WSL distribution (\\wsl.localhost\NAME\... or
        /// \\wsl$\NAME\...) into the distribution's name and the path there. False for any other path.
        /// </summary>
        public static bool InDistribution(string windowsPath, out string distribution, out string linuxPath)
        {
            distribution = linuxPath = null;
            string p = WslPaths.Plain(windowsPath ?? "");
            foreach (string host in new[] { @"\\wsl.localhost\", @"\\wsl$\" })
            {
                if (!p.StartsWith(host, StringComparison.OrdinalIgnoreCase))
                    continue;
                int end = p.IndexOf('\\', host.Length);
                distribution = end < 0 ? p.Substring(host.Length) : p.Substring(host.Length, end - host.Length);
                if (distribution.Length == 0)
                    return false;
                linuxPath = end < 0 ? "/" : WslPaths.Unescape(p.Substring(end).Replace('\\', '/'));
                return true;
            }
            return false;
        }

        /// <summary>
        /// Why a folder in a distribution's own file system can't be a shared folder of macOS, and
        /// what to do; null for any other folder. macOS reaches such a folder through a link in
        /// Windows' file system, which leads to drives of this PC alone.
        /// </summary>
        public static string SharedFolderRefusal(string windowsFolder)
        {
            if (!InDistribution(windowsFolder, out string distribution, out string linux))
                return null;
            bool own = Current != null && string.Equals(distribution, Current.Distribution, StringComparison.OrdinalIgnoreCase);
            string shown = own ? linux : windowsFolder;
            string example = Current != null ? Current.MountRoot + "c/Projects" : @"C:\Projects";
            return $"{shown} is in the Linux file system of {distribution}, which vMac-M can't pass on to macOS as a folder. " +
                   "Builds, tests and runs work from there: macOS gets a copy of the project. For Xcode on macOS's screen and for --cd, " +
                   $"put the folder on a drive of Windows, such as {example}.";
        }
    }

    /// <summary>
    /// The paths of a WSL distribution and of Windows, each as the other names it.
    ///
    /// From Linux to Windows: a path below the folder of a mounted drive is that drive's
    /// (/mnt/c/Projects is C:\Projects); any other absolute path is in the distribution's own file
    /// system, which Windows reaches as \\wsl.localhost\NAME\...; a relative path and a path of
    /// Windows stay as they are, and Windows reads them against the folder WSL started the program
    /// in. The command in the distribution asks wslpath about each argument that begins with a
    /// slash, and what wslpath said comes first: it knows links and mounts in other places.
    ///
    /// From Windows to Linux: the files of the distribution itself, and of the drives it has
    /// mounted. Paths of other drives and of the network have no name in Linux, and stay.
    /// </summary>
    public sealed class WslPaths
    {
        public string Distribution { get; }
        /// <summary>Where the distribution mounts Windows' drives, with its last slash: /mnt/ unless its wsl.conf says otherwise.</summary>
        public string MountRoot { get; }
        /// <summary>The letters of the drives it has mounted there, in lower case.</summary>
        public string Drives { get; }
        /// <summary>wsl.localhost or wsl$: the name under which Windows has the distributions' files.</summary>
        public string Host { get; }

        readonly Dictionary<string, string> asked;

        /// <param name="asked">Paths of Linux with the paths of Windows that wslpath gave for them.</param>
        public WslPaths(string distribution, string mountRoot, string drives, string host = null, IDictionary<string, string> asked = null)
        {
            Distribution = distribution;
            MountRoot = string.IsNullOrEmpty(mountRoot) || mountRoot[0] != '/' ? "/mnt/" : mountRoot.EndsWith("/", StringComparison.Ordinal) ? mountRoot : mountRoot + "/";
            Drives = (drives ?? "").ToLowerInvariant();
            // Windows 11 names the files \\wsl.localhost; Windows 10 knows \\wsl$ in every version.
            Host = host ?? (Environment.OSVersion.Version.Build >= 22000 ? "wsl.localhost" : "wsl$");
            this.asked = asked != null ? new Dictionary<string, string>(asked, StringComparer.Ordinal) : new Dictionary<string, string>(StringComparer.Ordinal);
        }

        // ------------------------------------------------------------------ from Linux to Windows

        /// <summary>The path of Windows for a path a shell of Linux gave. Relative paths and paths of Windows stay.</summary>
        public string ToWindows(string path)
        {
            if (string.IsNullOrEmpty(path) || path[0] != '/')
                return path;
            return asked.TryGetValue(path, out string known) ? known : ByRule(path);
        }

        string ByRule(string path)
        {
            // Linux reads several slashes as one.
            var sb = new StringBuilder(path.Length);
            foreach (char c in path)
                if (c != '/' || sb.Length == 0 || sb[sb.Length - 1] != '/')
                    sb.Append(c);
            string p = sb.ToString();
            if (p.StartsWith(MountRoot, StringComparison.Ordinal) && p.Length > MountRoot.Length)
            {
                char letter = p[MountRoot.Length];
                int end = MountRoot.Length + 1;
                if (letter >= 'a' && letter <= 'z' && Drives.IndexOf(letter) >= 0 && (p.Length == end || p[end] == '/'))
                    return char.ToUpperInvariant(letter) + ":\\" + Escape(p.Length > end ? p.Substring(end + 1) : "").Replace('/', '\\');
            }
            return @"\\" + Host + @"\" + Distribution + Escape(p).Replace('/', '\\');
        }

        /// <summary>
        /// A name of Linux as Windows shows it: each character Windows refuses in a name becomes
        /// the private character WSL gives it (U+F000 and the character's number).
        /// </summary>
        static string Escape(string linux)
        {
            StringBuilder sb = null;
            for (int i = 0; i < linux.Length; i++)
            {
                char c = linux[i];
                if (c >= 0x20 && "\\:*?\"<>|".IndexOf(c) < 0)
                {
                    sb?.Append(c);
                    continue;
                }
                if (sb == null)
                    sb = new StringBuilder(linux, 0, i, linux.Length + 8);
                sb.Append((char)(0xF000 + c));
            }
            return sb?.ToString() ?? linux;
        }

        /// <summary>The other way: for a path whose separators are slashes already, so that a backslash in a name of Linux stays one.</summary>
        internal static string Unescape(string windows)
        {
            StringBuilder sb = null;
            for (int i = 0; i < windows.Length; i++)
            {
                char c = windows[i];
                char plain = (char)(c - 0xF000);
                if (c > 0xF000 && c < 0xF080 && (plain < 0x20 || "\\:*?\"<>|".IndexOf(plain) >= 0))
                {
                    if (sb == null)
                        sb = new StringBuilder(windows, 0, i, windows.Length);
                    sb.Append(plain);
                    continue;
                }
                sb?.Append(c);
            }
            return sb?.ToString() ?? windows;
        }

        /// <summary>
        /// Gives a command its files and folders as paths of Windows: the values of its options and
        /// arguments that the command line declares as files or folders. What a command passes on
        /// to macOS stays.
        /// </summary>
        public void Arguments(Command cmd, Args a)
        {
            foreach (Option o in cmd.Options)
            {
                if (!a.Values.TryGetValue(o.Name, out List<string> values))
                    continue;
                if (o.Name == "keychain-cert" || o.Name == "provisioning-profile")
                {
                    // A file, or the name of a variable: a name begins with no slash, and stays.
                    for (int i = 0; i < values.Count; i++)
                        values[i] = ToWindows(values[i]);
                    continue;
                }
                if (cmd.Name == "run-job" && o.Name == "copy")
                {
                    // PATH, or PATH=MACPATH: what follows the last = is a path of macOS, unless the whole names a file.
                    for (int i = 0; i < values.Count; i++)
                    {
                        string whole = ToWindows(values[i]);
                        int eq = values[i].LastIndexOf('=');
                        values[i] = eq <= 0 || File.Exists(whole) || Directory.Exists(whole) ? whole : ToWindows(values[i].Substring(0, eq)) + values[i].Substring(eq);
                    }
                    continue;
                }
                if (!IsPath(o.Kind))
                    continue;
                // xcode-lsp names each project as PROJECT, or PROJECT|SCHEME|DESTINATION.
                bool withScheme = cmd.Name == "xcode-lsp" && o.Name == "project";
                for (int i = 0; i < values.Count; i++)
                {
                    int bar = withScheme ? values[i].IndexOf('|') : -1;
                    values[i] = bar < 0 ? ToWindows(values[i]) : ToWindows(values[i].Substring(0, bar)) + values[i].Substring(bar);
                }
            }
            for (int i = 0; i < a.Positional.Count; i++)
                if (IsPath(KindOf(cmd, a, i)))
                    a.Positional[i] = ToWindows(a.Positional[i]);
        }

        /// <summary>A backup goes by its name or by a folder: a name begins with no slash, and stays.</summary>
        static bool IsPath(ValueKind kind) => kind == ValueKind.File || kind == ValueKind.Folder || kind == ValueKind.Backup;

        static ValueKind KindOf(Command cmd, Args a, int index)
        {
            if (cmd.RestIsCommand && index >= cmd.Arguments.Length)
                return ValueKind.None;
            // The Simulator's actions take a file among their values: the app of install, the notification of push.
            if (cmd.Name == "xcode-simulator" && a.Positional.Count > 0 &&
                ((a.Positional[0] == "install" && index == 2) || (a.Positional[0] == "push" && index == 3)))
                return ValueKind.File;
            if (index < cmd.Arguments.Length)
                return cmd.Arguments[index];
            // Values beyond the ones a command names are of the last one's kind only where its usage
            // repeats it ("FILE..."); the others are a program's own arguments, as xcode-run's.
            if (cmd.Arguments.Length == 0)
                return ValueKind.None;
            string[] words = (cmd.Usage ?? "").Split(' ');
            return words.Length >= cmd.Arguments.Length && words[cmd.Arguments.Length - 1].EndsWith("...", StringComparison.Ordinal)
                ? cmd.Arguments[cmd.Arguments.Length - 1]
                : ValueKind.None;
        }

        // ------------------------------------------------------------------ from Windows to Linux

        /// <summary>The path without Windows' long-form prefix.</summary>
        internal static string Plain(string path)
        {
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                return @"\\" + path.Substring(8);
            return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path.Substring(4) : path;
        }

        /// <summary>
        /// The path of Linux for an absolute path of Windows, or null where the distribution has no
        /// name for it: a drive it has not mounted, a folder of the network, another distribution.
        /// </summary>
        public string ToLinux(string path)
        {
            if (string.IsNullOrEmpty(path))
                return null;
            string p = Plain(path);
            if (Wsl.InDistribution(p, out string distribution, out string linux))
                return string.Equals(distribution, Distribution, StringComparison.OrdinalIgnoreCase) ? linux : null;
            if (p.Length < 2 || p[1] != ':' || !IsLetter(p[0]) || (p.Length > 2 && p[2] != '\\'))
                return null;
            char letter = char.ToLowerInvariant(p[0]);
            if (Drives.IndexOf(letter) < 0)
                return null;
            return MountRoot + letter + Unescape(p.Substring(2).Replace('\\', '/'));
        }

        static bool IsLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

        /// <summary>Whether a text has the form of one absolute path of Windows, and holds nothing a path can't.</summary>
        static bool IsOnePath(string s)
        {
            s = Plain(s);
            bool drive = s.Length >= 3 && IsLetter(s[0]) && s[1] == ':' && s[2] == '\\';
            bool network = s.Length >= 5 && s[0] == '\\' && s[1] == '\\' && s[2] != '\\';
            if (!drive && !network)
                return false;
            for (int i = 2; i < s.Length; i++)
                if (s[i] < 0x20 || ":*?\"<>|/".IndexOf(s[i]) >= 0)
                    return false;
            return true;
        }

        /// <summary>"C:\App\File.swift(12,5): error : ..." and "C:\App\File.swift: warning : ...", as builds print the compilers' messages.</summary>
        static readonly Regex BuildMessage = new Regex(
            @"^\s*(?<path>(?:[A-Za-z]:\\|\\\\)[^:*?""<>|/]*?)(?:\(\d+(?:,\d+)?\))?: (?:error|warning) : ", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        /// <summary>"C:\App\File.swift:12:5: note: ...", as the compilers themselves name a place.</summary>
        static readonly Regex CompilerPlace = new Regex(
            @"^\s*(?<path>(?:[A-Za-z]:\\|\\\\)[^:*?""<>|/]*):\d+(?::\d+)?: ", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>
        /// A line of output with its paths of Windows as paths of Linux, in the three places where a
        /// path's start and end are certain: a line that is a path alone; a path at the start of a
        /// line, before the place in the file a build's message is about; and a text of JSON that
        /// is a path. A path in the middle of a sentence stays: where it ends is a guess.
        /// </summary>
        public string Line(string line)
        {
            // Each of them holds a drive's colon and backslash, or the two backslashes of the network.
            if (line.Length < 3 || (line.IndexOf(":\\", StringComparison.Ordinal) < 0 && line.IndexOf("\\\\", StringComparison.Ordinal) < 0))
                return line;
            int start = 0, end = line.Length;
            while (start < end && (line[start] == ' ' || line[start] == '\t'))
                start++;
            while (end > start && (line[end - 1] == ' ' || line[end - 1] == '\t' || line[end - 1] == '\r'))
                end--;
            string body = line.Substring(start, end - start);
            if (IsOnePath(body))
            {
                string linux = ToLinux(body);
                return linux == null ? line : line.Substring(0, start) + linux + line.Substring(end);
            }
            Match m = BuildMessage.Match(line);
            if (!m.Success)
                m = CompilerPlace.Match(line);
            if (m.Success)
            {
                Group path = m.Groups["path"];
                string linux = ToLinux(path.Value);
                return linux == null ? line : line.Substring(0, path.Index) + linux + line.Substring(path.Index + path.Length);
            }
            return line.IndexOf('"') >= 0 ? JsonTexts(line) : line;
        }

        /// <summary>The texts of JSON in a line that are a path of Windows, as paths of Linux; every other character stays.</summary>
        string JsonTexts(string line)
        {
            StringBuilder sb = null;
            int copied = 0, i = 0, n = line.Length;
            while (i < n)
            {
                if (line[i] != '"')
                {
                    i++;
                    continue;
                }
                int open = i++;
                while (i < n && line[i] != '"')
                    i += line[i] == '\\' ? 2 : 1;
                if (i >= n)
                    break; // no closing quote: no text of JSON
                int close = i++;
                // A path of Windows in JSON begins with a drive's letter or with a backslash, and holds backslashes.
                char first = open + 1 < close ? line[open + 1] : ' ';
                if ((first != '\\' && !IsLetter(first)) || line.IndexOf('\\', open + 1, close - open - 1) < 0)
                    continue;
                string text = JsonDecode(line, open + 1, close);
                if (text == null || !IsOnePath(text))
                    continue;
                string linux = ToLinux(text);
                if (linux == null)
                    continue;
                if (sb == null)
                    sb = new StringBuilder(n);
                sb.Append(line, copied, open - copied);
                JsonEncode(sb, linux);
                copied = close + 1;
            }
            if (sb == null)
                return line;
            return sb.Append(line, copied, n - copied).ToString();
        }

        /// <summary>A text of JSON without its escapes; null where it holds a backslash that is none of JSON's: a path in a sentence, not JSON.</summary>
        static string JsonDecode(string s, int from, int to)
        {
            var sb = new StringBuilder(to - from);
            for (int i = from; i < to; i++)
            {
                char c = s[i];
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }
                if (++i >= to)
                    return null;
                switch (s[i])
                {
                    case '\\': sb.Append('\\'); break;
                    case '"': sb.Append('"'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 >= to || !int.TryParse(s.Substring(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int code))
                            return null;
                        sb.Append((char)code);
                        i += 4;
                        break;
                    default:
                        return null;
                }
            }
            return sb.ToString();
        }

        /// <summary>A text as JSON in ASCII, as vMac-M's JSON output is: it reads the same in any code page.</summary>
        static void JsonEncode(StringBuilder sb, string text)
        {
            sb.Append('"');
            foreach (char c in text)
            {
                if (c == '"' || c == '\\')
                    sb.Append('\\').Append(c);
                else if (c < 0x20 || c >= 0x7f)
                    sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else
                    sb.Append(c);
            }
            sb.Append('"');
        }
    }

    /// <summary>
    /// What a program writes for a shell of WSL: its lines end with LF where they go to a pipe or
    /// a file, as the tools of Linux expect them ("$(vmacmctl list -j)", "| grep"), and each whole
    /// line shows its paths of Windows as paths of Linux (WslPaths.Line). A line written in pieces,
    /// as a question or a progress line is, goes out piece by piece as it is. Bytes a command
    /// passes on (exec, xcode-run, xcode-shell, the language server, the debugger) take another
    /// way, the program's output stream itself, and stay byte for byte.
    /// </summary>
    public sealed class WslWriter : TextWriter
    {
        readonly TextWriter inner;
        readonly bool lf;
        readonly WslPaths paths;
        bool inLine;        // part of the current line is out already: the rest follows as it is
        bool heldReturn;    // a carriage return at the end of what was written, which a line feed may follow

        /// <param name="lf">Lines end with LF, whatever the program wrote.</param>
        /// <param name="paths">Whole lines show their paths as this distribution has them; null: they stay.</param>
        public WslWriter(TextWriter inner, bool lf, WslPaths paths)
        {
            this.inner = inner;
            this.lf = lf;
            this.paths = paths;
            if (lf)
                CoreNewLine = new[] { '\n' };
        }

        public override Encoding Encoding => inner.Encoding;

        public override void Write(char value) => Put(value.ToString());

        public override void Write(char[] buffer, int index, int count) => Put(new string(buffer, index, count));

        public override void Write(string value)
        {
            if (!string.IsNullOrEmpty(value))
                Put(value);
        }

        void Put(string text)
        {
            if (heldReturn)
            {
                text = "\r" + text;
                heldReturn = false;
            }
            int from = 0;
            while (from < text.Length)
            {
                int feed = text.IndexOf('\n', from);
                if (feed < 0)
                    break;
                bool crlf = feed > from && text[feed - 1] == '\r';
                string line = text.Substring(from, (crlf ? feed - 1 : feed) - from);
                if (paths != null && !inLine)
                    line = paths.Line(line);
                inner.Write(line);
                inner.Write(lf || !crlf ? "\n" : "\r\n");
                inLine = false;
                from = feed + 1;
            }
            if (from >= text.Length)
                return;
            // The start of a line whose end comes later, or never: a question, a progress line.
            string rest = text.Substring(from);
            if (lf && rest[rest.Length - 1] == '\r')
            {
                heldReturn = true;
                rest = rest.Substring(0, rest.Length - 1);
            }
            if (rest.Length > 0)
            {
                inner.Write(rest);
                inLine = true;
            }
        }

        public override void Flush()
        {
            if (heldReturn)
            {
                heldReturn = false;
                inner.Write('\r');
                inLine = true;
            }
            inner.Flush();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Flush();
                inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
