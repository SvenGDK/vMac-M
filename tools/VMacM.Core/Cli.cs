// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace VMacM.Cli
{
    /// <summary>What a value of an option or argument is, for Tab completion.</summary>
    public enum ValueKind
    {
        None, Text, Number, OnOff, Vm, Template, VmOrTemplate, Archive, Snapshot, Reader, Disk, File, Folder, Choice, Backup, SharedFolder, Usb,
    }

    public sealed class Option
    {
        public string Name;
        public string Short;
        public ValueKind Kind;
        public string[] Choices;
        public string Help;
        public string ValueName;
        public bool Repeatable;
        public bool TakesValue => Kind != ValueKind.None;
    }

    public sealed class Command
    {
        public string Name;
        public string Usage;
        public string Help;
        public bool Hidden;
        /// <summary>What each argument is; the last repeats where the command takes more.</summary>
        public ValueKind[] Arguments = new ValueKind[0];
        public string[][] ArgumentChoices = new string[0][];
        /// <summary>Everything after the arguments the command names goes to it as it is (exec).</summary>
        public bool RestIsCommand;
        public List<Option> Options = new List<Option>();
        public Func<Args, int> Run;

        public Command Opt(string name, ValueKind kind = ValueKind.None, string help = "", string shortName = null, string[] choices = null,
            string valueName = null, bool repeatable = false)
        {
            Options.Add(new Option { Name = name, Short = shortName, Kind = choices != null ? ValueKind.Choice : kind, Choices = choices, Help = help,
                ValueName = valueName ?? (kind == ValueKind.OnOff ? "on|off" : choices != null ? string.Join("|", choices) : "VALUE"), Repeatable = repeatable });
            return this;
        }

        public Option Find(string word)
        {
            if (word.StartsWith("--", StringComparison.Ordinal))
            {
                string n = word.Substring(2);
                int eq = n.IndexOf('=');
                if (eq >= 0)
                    n = n.Substring(0, eq);
                return Options.FirstOrDefault(o => o.Name == n);
            }
            if (word.StartsWith("-", StringComparison.Ordinal) && word.Length == 2)
                return Options.FirstOrDefault(o => o.Short == word.Substring(1));
            return null;
        }
    }

    /// <summary>A command line as a command reads it.</summary>
    public sealed class Args
    {
        public readonly List<string> Positional = new List<string>();
        public readonly Dictionary<string, List<string>> Values = new Dictionary<string, List<string>>();
        /// <summary>The options in the order they were given.</summary>
        public readonly List<string> Order = new List<string>();
        public List<string> Rest = new List<string>();

        public bool Has(string name) => Values.ContainsKey(name);
        public string Get(string name, string fallback = null) => Values.TryGetValue(name, out var v) && v.Count > 0 ? v[v.Count - 1] : fallback;
        public List<string> All(string name) => Values.TryGetValue(name, out var v) ? v : new List<string>();
        public string Arg(int i, string what)
        {
            if (i < Positional.Count)
                return Positional[i];
            throw new UsageException($"Name the {what}.");
        }

        public int Int(string name, int fallback, int min = int.MinValue, int max = int.MaxValue)
        {
            string s = Get(name);
            if (s == null)
                return fallback;
            if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < min || n > max)
                throw new UsageException($"--{name} takes a whole number from {min} to {max}.");
            return n;
        }

        /// <summary>on|off, yes|no, true|false; null where the option is not given.</summary>
        public bool? Switch(string name)
        {
            string s = Get(name);
            if (s == null)
                return null;
            switch (s.ToLowerInvariant())
            {
                case "on": case "yes": case "true": case "1": return true;
                case "off": case "no": case "false": case "0": return false;
                default: throw new UsageException($"--{name} takes on or off.");
            }
        }
    }

    public sealed class UsageException : Exception
    {
        public UsageException(string message) : base(message) { }
    }

    /// <summary>A program of commands: its parser, help and Tab completion.</summary>
    public sealed class Program
    {
        public readonly string Name;
        public readonly string Summary;
        public readonly List<Command> Commands = new List<Command>();

        public Program(string name, string summary)
        {
            Name = name;
            Summary = summary;
        }

        public Command Add(string name, string usage, string help, Func<Args, int> run, params ValueKind[] arguments)
        {
            var c = new Command { Name = name, Usage = usage, Help = help, Run = run, Arguments = arguments };
            Commands.Add(c);
            return c;
        }

        public int Main(string[] argv)
        {
            // Output to a pipe or file is UTF-8, as Visual Studio, MSBuild and scripts read it; a console keeps its own code page.
            if (Console.IsOutputRedirected)
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
            if (Console.IsErrorRedirected)
                Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true });
            // For a shell of WSL: paths of Linux, and lines that end as Linux ends them (Wsl.cs).
            if (Wsl.Enter(argv) is int done)
                return done;
            if (argv.Length > 0 && argv[0] == "__complete")
                return Complete(argv.Skip(1).ToArray());
            if (argv.Length == 0 || argv[0] == "help" || argv[0] == "--help" || argv[0] == "-h" || argv[0] == "/?")
            {
                if (argv.Length > 1)
                    return HelpOf(argv[1]);
                PrintHelp();
                return argv.Length == 0 ? 2 : 0;
            }
            if (argv[0] == "--version" || argv[0] == "-V")
            {
                Console.WriteLine($"{Name} {typeof(Program).Assembly.GetName().Version.ToString(3)}, vMac-M by SvenGDK");
                Console.WriteLine("Copyright (C) 2026 SvenGDK. Free software under the GNU General Public License, version 2 or later.");
                return 0;
            }
            Command cmd = Commands.FirstOrDefault(c => c.Name == argv[0]);
            if (cmd == null)
            {
                Console.Error.WriteLine($"{Name}: there is no command {argv[0]}. \"{Name} help\" lists them.");
                return 2;
            }
            // Under MSBuild (--msbuild) a failure is a message of MSBuild's own form, which fails the build and reaches Visual Studio's Error List.
            bool msbuild = argv.Skip(1).TakeWhile(a => a != "--").Contains("--msbuild");
            try
            {
                if (argv.Skip(1).Any(a => a == "--help" || a == "-h") && !cmd.RestIsCommand)
                    return HelpOf(cmd.Name);
                Args args = Parse(cmd, argv.Skip(1).ToList());
                Wsl.Current?.Arguments(cmd, args);
                return cmd.Run(args);
            }
            catch (UsageException e)
            {
                Fail($"{Name} {cmd.Name}: {e.Message}", msbuild);
                Console.Error.WriteLine($"Usage: {Name} {cmd.Name} {cmd.Usage}");
                return 2;
            }
            catch (VMacException e)
            {
                Fail(e.Message, msbuild);
                return 1;
            }
            catch (OperationCanceledException)
            {
                Fail("Stopped.", msbuild);
                return 1;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.Net.Sockets.SocketException)
            {
                Log.Error($"{Name} {cmd.Name}", e);
                Fail(e.Message, msbuild);
                return 1;
            }
            catch (Exception e) when (msbuild && !(e is OutOfMemoryException))
            {
                Log.Error($"{Name} {cmd.Name}", e);
                Fail(Log.Describe(e), true);
                return 1;
            }
        }

        /// <summary>Says why a command failed; under MSBuild its first line is an error of MSBuild's form.</summary>
        void Fail(string message, bool msbuild)
        {
            if (!msbuild)
            {
                Console.Error.WriteLine(message);
                return;
            }
            string[] lines = (message ?? "").Replace("\r\n", "\n").Split('\n');
            Console.Error.WriteLine($"{Name} : error : {lines[0]}");
            foreach (string line in lines.Skip(1))
                Console.Error.WriteLine(line);
        }

        public static Args Parse(Command cmd, List<string> words)
        {
            var a = new Args();
            for (int i = 0; i < words.Count; i++)
            {
                string w = words[i];
                if (w == "--")
                {
                    // Past "--" no word is an option: the command's own arguments first, then, for a
                    // command that runs another (exec), that command and its arguments.
                    List<string> after = words.Skip(i + 1).ToList();
                    int missing = cmd.RestIsCommand ? Math.Max(0, cmd.Arguments.Length - a.Positional.Count) : after.Count;
                    a.Positional.AddRange(after.Take(missing));
                    if (cmd.RestIsCommand)
                        a.Rest = after.Skip(missing).ToList();
                    break;
                }
                if (cmd.RestIsCommand && a.Positional.Count >= cmd.Arguments.Length && !w.StartsWith("-", StringComparison.Ordinal))
                {
                    a.Rest = words.Skip(i).ToList();
                    break;
                }
                Option o = w.StartsWith("-", StringComparison.Ordinal) && w.Length > 1 && !IsNumber(w) ? cmd.Find(w) : null;
                // A command (exec's) does not begin with a dash: such a word is an option, mistyped where
                // it is none, which would otherwise run as the command.
                if (o == null && w.StartsWith("-", StringComparison.Ordinal) && w.Length > 1 && !IsNumber(w))
                    throw new UsageException($"there is no option {w.Split('=')[0]}." +
                                             (cmd.RestIsCommand ? " A command that begins with - comes after --." : ""));
                if (o == null)
                {
                    a.Positional.Add(w);
                    continue;
                }
                string value = null;
                if (o.TakesValue)
                {
                    int eq = w.IndexOf('=');
                    if (w.StartsWith("--", StringComparison.Ordinal) && eq >= 0)
                        value = w.Substring(eq + 1);
                    else if (i + 1 < words.Count)
                        value = words[++i];
                    else
                        throw new UsageException($"--{o.Name} needs a value: {o.ValueName}.");
                    if (o.Kind == ValueKind.Choice && !o.Choices.Contains(value, StringComparer.OrdinalIgnoreCase))
                        throw new UsageException($"--{o.Name} takes {string.Join(", ", o.Choices)}.");
                }
                else if (w.Contains("="))
                    throw new UsageException($"--{o.Name} takes no value.");
                if (!a.Values.TryGetValue(o.Name, out var list))
                    a.Values[o.Name] = list = new List<string>();
                list.Add(value ?? "on");
                a.Order.Add(o.Name);
            }
            return a;
        }

        static bool IsNumber(string w) => double.TryParse(w, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

        void PrintHelp()
        {
            Console.WriteLine($"{Name}: {Summary}");
            Console.WriteLine();
            int width = Commands.Where(c => !c.Hidden).Max(c => c.Name.Length) + 2;
            foreach (Command c in Commands.Where(c => !c.Hidden))
                Console.WriteLine("  " + c.Name.PadRight(width) + c.Help);
            Console.WriteLine();
            Console.WriteLine($"\"{Name} help COMMAND\" shows a command's options. VMs go by the name of their folder, as \"vmacmctl list -a\" shows it.");
        }

        int HelpOf(string name)
        {
            Command c = Commands.FirstOrDefault(x => x.Name == name);
            if (c == null)
            {
                Console.Error.WriteLine($"{Name}: there is no command {name}.");
                return 2;
            }
            Console.WriteLine($"Usage: {Name} {c.Name} {c.Usage}".TrimEnd());
            Console.WriteLine();
            Console.WriteLine(c.Help);
            if (c.Options.Count > 0)
            {
                Console.WriteLine();
                // Options with no help are for vMac-M's own use.
                var lines = c.Options.Where(o => o.Help.Length > 0)
                    .Select(o => ((o.Short != null ? "-" + o.Short + ", " : "    ") + "--" + o.Name + (o.TakesValue ? " " + o.ValueName : ""), o.Help)).ToList();
                int width = Math.Min(40, lines.Max(l => l.Item1.Length) + 2);
                foreach (var (left, help) in lines)
                    Console.WriteLine("  " + (left.Length >= width ? left + Environment.NewLine + new string(' ', width + 2) : left.PadRight(width)) + help);
            }
            return 0;
        }

        // -------------------------------------------------------- Tab completion

        /// <summary>
        /// __complete w:PARTIAL WORD...: prints, one on each line, what the partial word can
        /// become after the words before it. PowerShell 5.1 drops empty arguments, hence the "w:".
        /// </summary>
        int Complete(string[] argv)
        {
            if (argv.Length == 0 || !argv[0].StartsWith("w:", StringComparison.Ordinal))
                return 2;
            string partial = argv[0].Substring(2);
            var words = argv.Skip(1).ToList();
            IEnumerable<string> candidates;
            try
            {
                candidates = Candidates(words, partial);
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
            {
                candidates = Enumerable.Empty<string>();
            }
            string bare = partial.Trim('"', '\'');
            foreach (string c in candidates.Where(c => c.Trim('"').StartsWith(bare, StringComparison.OrdinalIgnoreCase)).Distinct()
                         .OrderBy(c => c.Trim('"'), StringComparer.OrdinalIgnoreCase))
                // The shells of Linux quote a value themselves, each in its own way.
                Console.WriteLine(Wsl.On ? c.Trim('"') : c);
            return 0;
        }

        IEnumerable<string> Candidates(List<string> words, string partial)
        {
            if (words.Count == 0)
                return Commands.Where(c => !c.Hidden).Select(c => c.Name).Concat(new[] { "help" });
            if (words[0] == "help")
                return words.Count == 1 ? Commands.Where(c => !c.Hidden).Select(c => c.Name) : Enumerable.Empty<string>();
            Command cmd = Commands.FirstOrDefault(c => c.Name == words[0]);
            if (cmd == null)
                return Enumerable.Empty<string>();
            // Which argument or option value comes next
            var used = new HashSet<string>();
            int positional = 0;
            Option pending = null;
            string firstArg = null;
            for (int i = 1; i < words.Count; i++)
            {
                string w = words[i];
                if (pending != null)
                {
                    pending = null;
                    continue;
                }
                Option o = w.StartsWith("-", StringComparison.Ordinal) ? cmd.Find(w) : null;
                if (o != null)
                {
                    used.Add(o.Name);
                    if (o.TakesValue && !w.Contains("="))
                        pending = o;
                    continue;
                }
                if (cmd.RestIsCommand && positional >= cmd.Arguments.Length)
                    return Enumerable.Empty<string>();
                if (positional == 0)
                    firstArg = w;
                positional++;
            }
            if (pending != null)
                return Values(pending.Kind, pending.Choices, firstArg);
            if (partial.StartsWith("-", StringComparison.Ordinal))
            {
                if (partial.StartsWith("--", StringComparison.Ordinal) && partial.Contains("="))
                {
                    int eq = partial.IndexOf('=');
                    Option o = cmd.Find(partial.Substring(0, eq));
                    return o == null ? Enumerable.Empty<string>() :
                        Values(o.Kind, o.Choices, firstArg).Select(v => partial.Substring(0, eq + 1) + v);
                }
                return cmd.Options.Where(o => o.Help.Length > 0 && (o.Repeatable || !used.Contains(o.Name))).Select(o => "--" + o.Name);
            }
            if (cmd.Arguments.Length == 0)
                return Enumerable.Empty<string>();
            int index = Math.Min(positional, cmd.Arguments.Length - 1);
            if (positional >= cmd.Arguments.Length && !cmd.RestIsCommand && cmd.Arguments.Length > 0 && cmd.Arguments[cmd.Arguments.Length - 1] != ValueKind.File)
                return Enumerable.Empty<string>();
            string[] choices = index < cmd.ArgumentChoices.Length ? cmd.ArgumentChoices[index] : null;
            return Values(cmd.Arguments[index], choices, firstArg);
        }

        static IEnumerable<string> Values(ValueKind kind, string[] choices, string firstArg)
        {
            switch (kind)
            {
                case ValueKind.OnOff:
                    return new[] { "on", "off" };
                case ValueKind.Choice:
                    return choices ?? new string[0];
                case ValueKind.Vm:
                    return Vm.All(true).Select(v => v.Name);
                case ValueKind.Template:
                    return Vm.Templates().Select(v => v.Name);
                case ValueKind.VmOrTemplate:
                    return Vm.All(true).Concat(Vm.Templates()).Select(v => v.Name);
                case ValueKind.Archive:
                    return Archives.All().Select(a => a.Name);
                case ValueKind.Backup:
                    return Directory.Exists(Backups.Root) ? Directory.GetDirectories(Backups.Root).Select(Path.GetFileName) : new string[0];
                case ValueKind.Snapshot:
                    {
                        Vm vm = firstArg != null ? Vm.Find(firstArg) : null;
                        return vm != null ? Clones.Snapshots(vm).Select(s => s.Id) : new string[0];
                    }
                case ValueKind.SharedFolder:
                    {
                        Vm vm = firstArg != null ? Vm.Find(firstArg) : null;
                        return vm != null ? vm.Settings.SharedFolders.Select(s => Quote(s.Name)) : new string[0];
                    }
                case ValueKind.Reader:
                    return HostDevices.SmartCardReaders().Select(Quote).Concat(new[] { "*" });
                case ValueKind.Disk:
                    return HostDevices.Disks().Where(d => d.DiskRefusal == null).Select(d => d.Number.ToString(CultureInfo.InvariantCulture));
                case ValueKind.Usb:
                    // Bus IDs of the devices a VM can have, where usbipd-win is installed
                    return Usb.UsbDevices.Usbipd == null ? Enumerable.Empty<string>() :
                        Usb.UsbDevices.List().Where(d => d.Refusal == null && d.BusId != null).Select(d => d.BusId);
                default:
                    return Enumerable.Empty<string>(); // files and folders: the shell completes them
            }
        }

        /// <summary>A value with spaces in quotes, as both PowerShell and cmd read it.</summary>
        static string Quote(string s) => s.IndexOfAny(new[] { ' ', '\t', '\'', ';', '&', '(', ')', ',' }) >= 0 ? "\"" + s.Replace("\"", "") + "\"" : s;
    }

    /// <summary>Tables and JSON for the console.</summary>
    public static class Output
    {
        public static void Table(IList<string> header, IEnumerable<IList<string>> rows, bool printHeader = true)
        {
            var all = rows.Select(r => r.Select(c => c ?? "").ToList()).ToList();
            int n = header.Count;
            var width = new int[n];
            for (int i = 0; i < n; i++)
                width[i] = Math.Max(printHeader ? header[i].Length : 0, all.Count > 0 ? all.Max(r => i < r.Count ? r[i].Length : 0) : 0);
            if (printHeader)
                Console.WriteLine(Line(header, width));
            foreach (var r in all)
                Console.WriteLine(Line(r, width));
        }

        static string Line(IList<string> cells, int[] width)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < width.Length; i++)
            {
                string c = i < cells.Count ? cells[i] : "";
                sb.Append(i == width.Length - 1 ? c : c.PadRight(width[i] + 2));
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>JSON whose characters beyond ASCII are escaped: it reads the same in any code page.</summary>
        public static void Json(object value)
        {
            string json = VMacM.Json.Pretty(VMacM.Json.Write(value));
            var sb = new StringBuilder(json.Length);
            foreach (char c in json)
                sb.Append(c < 0x80 ? c.ToString() : "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture));
            Console.WriteLine(sb.ToString());
        }

        /// <summary>A size as Explorer and Task Manager show it: in units of 1024, called KB, MB, GB and TB.</summary>
        public static string Bytes(long bytes)
        {
            if (bytes < 0)
                return "?";
            if (bytes >= 1L << 40)
                return (bytes / (double)(1L << 40)).ToString("0.0", CultureInfo.InvariantCulture) + " TB";
            if (bytes >= 1L << 30)
                return (bytes / (double)(1L << 30)).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
            if (bytes >= 1L << 20)
                return (bytes / (double)(1L << 20)).ToString("0", CultureInfo.InvariantCulture) + " MB";
            return (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB";
        }

        /// <summary>A progress line that rewrites itself where the output is a console.</summary>
        public sealed class Progress
        {
            readonly object gate = new object();
            readonly bool console = !Console.IsOutputRedirected;
            string last = "", latest = "";
            DateTime shown = DateTime.MinValue;

            public void Report(string text, double percent)
            {
                string line = percent >= 0 ? $"{text}: {Math.Min(100, percent):0}%" : text;
                lock (gate)
                {
                    latest = line;
                    if (line == last)
                        return;
                    // the same step with another percentage: at most ten times a second
                    if ((DateTime.UtcNow - shown).TotalMilliseconds < 100 && TextOf(line) == TextOf(last))
                        return;
                    Show(line);
                }
            }

            void Show(string line)
            {
                if (console)
                {
                    int w = Math.Max(20, Console.BufferWidth - 1);
                    string cut = line.Length > w ? line.Substring(0, w) : line;
                    if (TextOf(line) != TextOf(last) && last.Length > 0)
                        Console.WriteLine();
                    Console.Write("\r" + cut.PadRight(Math.Min(w, Math.Max(cut.Length, last.Length))));
                }
                else if (TextOf(line) != TextOf(last) || Tenth(line) > Tenth(last))
                    // A log gets a line for each step, and for each tenth of a long one such as the download.
                    Console.WriteLine(line);
                else
                    return;
                last = line;
                shown = DateTime.UtcNow;
            }

            /// <summary>The tenth of the way a line's percentage says, or -1.</summary>
            static int Tenth(string line)
            {
                int i = line.LastIndexOf(": ", StringComparison.Ordinal);
                if (i < 0 || !line.EndsWith("%", StringComparison.Ordinal))
                    return -1;
                return int.TryParse(line.Substring(i + 2, line.Length - i - 3), NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) ? p / 10 : -1;
            }

            static string TextOf(string line)
            {
                int i = line.LastIndexOf(": ", StringComparison.Ordinal);
                return i > 0 && line.EndsWith("%", StringComparison.Ordinal) ? line.Substring(0, i) : line;
            }

            /// <summary>Shows the last state, and ends the line.</summary>
            public void Done()
            {
                lock (gate)
                {
                    if (latest.Length > 0 && latest != last)
                        Show(latest);
                    if (console && last.Length > 0)
                        Console.WriteLine();
                    last = latest = "";
                }
            }
        }
    }
}
