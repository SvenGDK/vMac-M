// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace VMacM.Xcode
{
    /// <summary>A compiler's or linker's message about a place in a file.</summary>
    public sealed class Diagnostic
    {
        /// <summary>The file in Windows; null where macOS named a file Windows doesn't have, or none.</summary>
        public string File;
        /// <summary>The file as macOS named it.</summary>
        public string MacFile;
        public int Line;
        public int Column;
        /// <summary>error, warning or note.</summary>
        public string Severity;
        public string Message;

        /// <summary>The message as MSBuild and Visual Studio's Error List read it.</summary>
        public string ToMsBuild()
        {
            string where = File ?? MacFile;
            string sev = Severity == "error" ? "error" : "warning";
            if (string.IsNullOrEmpty(where))
                return $"xcodebuild : {sev} : {Message}";
            string pos = Line > 0 ? Column > 0 ? $"({Line},{Column})" : $"({Line})" : "";
            return $"{where}{pos}: {sev} : {Message}";
        }

        public override string ToString()
        {
            string where = File ?? MacFile;
            if (string.IsNullOrEmpty(where))
                return $"{Severity}: {Message}";
            return $"{where}:{Line}{(Column > 0 ? ":" + Column : "")}: {Severity}: {Message}";
        }
    }

    /// <summary>What to build, test or clean, and for where.</summary>
    public sealed class BuildRequest
    {
        public MacProject Project;
        /// <summary>The scheme; for a package the product, or none for all of them.</summary>
        public string Scheme;
        public string Configuration = "Debug";
        public Destination Destination = Destination.Mac;
        /// <summary>build, clean, test, build-for-testing, test-without-building, analyze or archive.</summary>
        public string Action = "build";
        /// <summary>The Xcode to use (its path or version); null: the newest.</summary>
        public string Xcode;
        public List<string> ExtraArguments = new List<string>();
        /// <summary>For tests: only these (Target/Class/method for Xcode, a filter for packages).</summary>
        public List<string> OnlyTests = new List<string>();
        /// <summary>For tests in an Xcode project: where xcodebuild writes the result bundle, a path of macOS.</summary>
        public string ResultBundle;
        /// <summary>For tests of a package: where swift test writes its xUnit report, a path of macOS.</summary>
        public string XunitReport;
        /// <summary>
        /// For tests: Xcode collects the diagnostics of a simulated or real device after a test that failed.
        /// Off by default: on an emulated processor that takes ten minutes and more for each run.
        /// </summary>
        public bool TestDiagnostics;
        /// <summary>Every line of the tool's output goes out, not the short form.</summary>
        public bool Verbose;
    }

    public sealed class BuildOutcome
    {
        public int ExitCode;
        public bool Cancelled;
        public List<Diagnostic> Diagnostics = new List<Diagnostic>();
        public int Errors => Diagnostics.Count(d => d.Severity == "error");
        public int Warnings => Diagnostics.Count(d => d.Severity == "warning");
        public bool Succeeded => ExitCode == 0 && !Cancelled;
        public TimeSpan Time;
    }

    /// <summary>
    /// Builds, tests and cleans projects of the Mac in macOS: xcodebuild for Xcode projects and
    /// workspaces, and for packages built for a device or simulator; swift build and swift test
    /// for packages built for this Mac. It passes the tool's output on in a short form, the
    /// compilers' messages with the files of Windows they are about.
    /// </summary>
    public static class XcodeBuild
    {
        static readonly Regex FileDiagnostic = new Regex(
            @"^(?<file>/[^:]+?):(?<line>\d+)(?::(?<col>\d+))?:\s*(?<sev>fatal error|error|warning|note|remark):\s*(?<msg>.*)$",
            RegexOptions.Compiled);
        static readonly Regex FileOnlyDiagnostic = new Regex(@"^(?<file>/[^:]+?):\s*(?<sev>error|warning):\s*(?<msg>.*)$", RegexOptions.Compiled);
        /// <summary>A message about code a macro wrote (#expect, #Preview): the note after it says where the macro is.</summary>
        static readonly Regex MacroDiagnostic = new Regex(
            @"^macro expansion (?<macro>[^:]+):(?<line>\d+):(?<col>\d+):\s*(?<sev>fatal error|error|warning):\s*(?<msg>.*)$", RegexOptions.Compiled);
        static readonly Regex ToolDiagnostic = new Regex(
            @"^(?:(?:xcodebuild|ld|clang|swift-frontend|swift-build|swift-test|swift-driver|error|warning)(?::\s*|\s+))?(?<sev>error|warning):\s*(?<msg>.+)$",
            RegexOptions.Compiled);
        static readonly Regex TaskLine = new Regex(
            @"^(?<task>[A-Z][A-Za-z]+(?:\\ [A-Za-z]+)*)(?:\s(?<rest>.*?))?(?:\s\(in target '(?<target>[^']+)' from project '[^']+'\))?$",
            RegexOptions.Compiled);
        /// <summary>Lines the short form keeps: results, and Swift Package Manager's and the test tools' progress.</summary>
        static readonly Regex KeepLine = new Regex(
            @"^(\*\* .+ \*\*$|Test (Suite|Case) '|Testing (started|failed)|Test session results|Failing tests:|Executed \d+ test|" +
            @"\[\d+/\d+\] |Building for |Build complete|Build of |Fetching |Cloning |Resolving |Resolved source packages|Computing version|" +
            @"Creating working copy|Working copy of |Updating |Downloading |Downloaded |Compiling plugin|Linking |Write |Emitting |Planning build|" +
            @"Resolve Package Graph|Restarting after|[◇↳✔✘⚠ℹ︎•])",
            RegexOptions.Compiled);

        /// <summary>The command line of a request, and the folder it runs in, as paths of macOS.</summary>
        public static RemoteCommand Command(BuildRequest r, string developerDir, string home)
        {
            MacProject p = r.Project;
            string dd = p.DerivedData(home);
            bool package = p.Kind == MacProjectKind.SwiftPackage;
            bool swiftpm = package && r.Destination.Kind == Destination.Kinds.Mac && r.Action != "archive" && r.Action != "analyze";
            RemoteCommand c;
            if (swiftpm)
            {
                string config = string.Equals(r.Configuration, "Release", StringComparison.OrdinalIgnoreCase) ? "release" : "debug";
                string scratch = dd + "/swiftpm";
                switch (r.Action)
                {
                    case "clean":
                        c = MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "swift", "package", "clean", "--package-path", p.MacPath,
                            "--scratch-path", scratch);
                        break;
                    case "test":
                    case "test-without-building":
                        c = MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "swift", "test", "--package-path", p.MacPath,
                            "--scratch-path", scratch, "-c", config);
                        if (r.Action == "test-without-building")
                            c.Argv.Add("--skip-build");
                        if (!string.IsNullOrEmpty(r.XunitReport))
                            c.Argv.AddRange(new[] { "--xunit-output", r.XunitReport });
                        // --filter takes a regular expression: a test's identifier (Module.Suite/test()) as it is
                        foreach (string t in r.OnlyTests)
                            c.Argv.AddRange(new[] { "--filter", IsPattern(t) ? t : System.Text.RegularExpressions.Regex.Escape(t) });
                        break;
                    case "build-for-testing":
                        c = MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "swift", "build", "--package-path", p.MacPath,
                            "--scratch-path", scratch, "-c", config, "--build-tests");
                        break;
                    default:
                        c = MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "swift", "build", "--package-path", p.MacPath,
                            "--scratch-path", scratch, "-c", config);
                        if (!string.IsNullOrEmpty(r.Scheme))
                            c.Argv.AddRange(new[] { "--product", r.Scheme });
                        break;
                }
                c.Cwd = p.MacPath;
            }
            else
            {
                if (!MacEnvironment.IsXcode(developerDir))
                    throw new VMacException("Building Xcode projects, and for devices and simulators, needs Xcode in macOS; it has only " +
                                            "the command line tools.");
                c = MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "xcodebuild");
                if (p.Kind == MacProjectKind.XcodeProject)
                    c.Argv.AddRange(new[] { "-project", p.MacPath });
                else if (p.Kind == MacProjectKind.XcodeWorkspace)
                    c.Argv.AddRange(new[] { "-workspace", p.MacPath });
                if (!string.IsNullOrEmpty(r.Scheme))
                    c.Argv.AddRange(new[] { "-scheme", r.Scheme });
                else if (package)
                    throw new VMacException("A package built for a device or simulator needs its scheme: the package's name, or one of its products.");
                c.Argv.AddRange(new[] { "-configuration", r.Configuration ?? "Debug" });
                c.Argv.AddRange(new[] { "-destination", XcodeDestination(r.Destination) });
                // Xcode's own DerivedData: every project shares the modules of the SDK it precompiled, and Xcode
                // in macOS finds what these builds made.
                // As on a build server: packages' macros and plugins run without a question in Xcode's window.
                c.Argv.AddRange(new[] { "-skipMacroValidation", "-skipPackagePluginValidation", "-hideShellScriptEnvironment" });
                if (r.Destination.Kind == Destination.Kinds.Device || r.Destination.Kind == Destination.Kinds.Generic)
                    c.Argv.Add("-allowProvisioningUpdates");
                if (!string.IsNullOrEmpty(r.ResultBundle) && r.Action.StartsWith("test", StringComparison.Ordinal))
                    c.Argv.AddRange(new[] { "-resultBundlePath", r.ResultBundle });
                if (r.Action.StartsWith("test", StringComparison.Ordinal) && !r.TestDiagnostics && !r.ExtraArguments.Contains("-collect-test-diagnostics"))
                    c.Argv.AddRange(new[] { "-collect-test-diagnostics", "never" });
                foreach (string t in r.OnlyTests)
                    c.Argv.Add("-only-testing:" + t);
                c.Argv.AddRange(r.ExtraArguments);
                c.Argv.Add(r.Action);
                c.Cwd = p.MacFolder;
            }
            if (swiftpm)
                c.Argv.AddRange(r.ExtraArguments);
            return c;
        }

        /// <summary>The -destination of xcodebuild.</summary>
        public static string XcodeDestination(Destination d)
        {
            switch (d.Kind)
            {
                case Destination.Kinds.Simulator:
                case Destination.Kinds.Device:
                    return "id=" + d.Id;
                case Destination.Kinds.Generic:
                    return "generic/platform=" + (d.Platform ?? "iOS");
                default:
                    return "platform=macOS,arch=arm64";
            }
        }

        /// <summary>
        /// Runs @r in macOS. Each line goes to @onLine in its short form, or as it is with Verbose;
        /// every line of it goes to @rawLog where given. Cancelling asks the tool to stop, as Ctrl+C
        /// does, and ends it 20 seconds later.
        /// </summary>
        /// <summary>A filter of swift test the person wrote as a regular expression, which stays as it is; an identifier is escaped.</summary>
        static bool IsPattern(string filter) => filter.IndexOfAny(new[] { '*', '+', '?', '[', ']', '{', '}', '^', '$', '|', '\\' }) >= 0;

        public static BuildOutcome Run(MacBridge bridge, MacPathMap map, BuildRequest r, string developerDir, string home,
            Action<string> onLine, TextWriter rawLog = null, CancellationToken cancel = default, Action<string> onRawLine = null) =>
            RunCommand(bridge, map, Command(r, developerDir, home), r.Verbose, onLine, rawLog, cancel, onRawLine);

        /// <summary>
        /// Runs a command of xcodebuild or swift in macOS as Run does a request: its lines in their
        /// short form, the compilers' messages with the files of Windows they are about.
        /// </summary>
        public static BuildOutcome RunCommand(MacBridge bridge, MacPathMap map, RemoteCommand cmd, bool verbose,
            Action<string> onLine, TextWriter rawLog = null, CancellationToken cancel = default, Action<string> onRawLine = null)
        {
            var started = DateTime.UtcNow;
            var outcome = new BuildOutcome();
            var seen = new HashSet<string>();
            var parser = new OutputParser(map, verbose, onLine, d =>
            {
                if (seen.Add(d.Severity + "|" + d.MacFile + "|" + d.Line + "|" + d.Column + "|" + d.Message))
                    outcome.Diagnostics.Add(d);
            });
            var errLines = new LineSplitter(line =>
            {
                rawLog?.WriteLine(line);
                onRawLine?.Invoke(line);
                parser.Line(line);
            });
            cmd.OnError = (b, o, n) =>
            {
                lock (parser)
                    errLines.Add(b, o, n);
            };
            rawLog?.WriteLine("$ " + string.Join(" ", cmd.Argv.Select(QgaClient.ShellQuote)));
            using (RemoteProcess p = bridge.Start(cmd))
            {
                p.CloseInput();
                int signalled = 0;
                DateTime signalTime = DateTime.MaxValue;
                using (cancel.Register(() =>
                {
                    if (Interlocked.Exchange(ref signalled, 1) == 0)
                    {
                        signalTime = DateTime.UtcNow;
                        p.Signal(RemoteProcess.Sigint);
                    }
                }))
                {
                    var outLines = new LineSplitter(line =>
                    {
                        rawLog?.WriteLine(line);
                        onRawLine?.Invoke(line);
                        parser.Line(line);
                    });
                    var buf = new byte[65536];
                    var read = p.StandardOutput.ReadAsync(buf, 0, buf.Length);
                    while (true)
                    {
                        if (read.Wait(500))
                        {
                            int n = read.Result;
                            if (n <= 0)
                                break;
                            lock (parser)
                                outLines.Add(buf, 0, n);
                            read = p.StandardOutput.ReadAsync(buf, 0, buf.Length);
                        }
                        else if (signalled == 1 && DateTime.UtcNow - signalTime > TimeSpan.FromSeconds(20))
                        {
                            p.Kill();
                        }
                    }
                    lock (parser)
                    {
                        outLines.Flush();
                        errLines.Flush();
                        parser.Finish();
                    }
                }
                p.Exited.Wait();
                outcome.ExitCode = p.Exited.Result;
                outcome.Cancelled = signalled == 1;
            }
            outcome.Time = DateTime.UtcNow - started;
            if (outcome.ExitCode == int.MinValue && !outcome.Cancelled)
                throw new VMacException("The connection to macOS broke during the build. Is the VM still running?");
            return outcome;
        }

        /// <summary>Splits bytes into lines of UTF-8, as they come in pieces.</summary>
        sealed class LineSplitter
        {
            readonly Action<string> onLine;
            readonly MemoryStream pending = new MemoryStream();

            public LineSplitter(Action<string> onLine) { this.onLine = onLine; }

            public void Add(byte[] b, int offset, int count)
            {
                int start = offset;
                for (int i = offset; i < offset + count; i++)
                {
                    if (b[i] != '\n')
                        continue;
                    pending.Write(b, start, i - start);
                    Emit();
                    start = i + 1;
                }
                pending.Write(b, start, offset + count - start);
            }

            void Emit()
            {
                string line = Encoding.UTF8.GetString(pending.GetBuffer(), 0, (int)pending.Length).TrimEnd('\r');
                pending.SetLength(0);
                onLine(line);
            }

            public void Flush()
            {
                if (pending.Length > 0)
                    Emit();
            }
        }

        /// <summary>Reads the tools' output: their messages about files, and their steps for the short form.</summary>
        sealed class OutputParser
        {
            readonly MacPathMap map;
            readonly bool verbose;
            readonly Action<string> onLine;
            readonly Action<Diagnostic> onDiagnostic;
            string lastShort;        // the short form's last step: xcodebuild names some twice
            bool inFailedList;       // the list of failed commands at the end
            Diagnostic undefinedSymbols;
            Diagnostic inMacro;      // a message about a macro's code, which waits for the place of the macro
            int inMacroLines;

            public OutputParser(MacPathMap map, bool verbose, Action<string> onLine, Action<Diagnostic> onDiagnostic)
            {
                this.map = map;
                this.verbose = verbose;
                this.onLine = onLine ?? (_ => { });
                this.onDiagnostic = onDiagnostic;
            }

            public void Line(string line)
            {
                if (inMacro != null)
                {
                    Match note = FileDiagnostic.Match(line);
                    if (note.Success)
                    {
                        // The macro's place in the source: the message belongs there.
                        inMacro.MacFile = note.Groups["file"].Value;
                        inMacro.File = map?.ToWindows(inMacro.MacFile);
                        inMacro.Line = int.Parse(note.Groups["line"].Value, CultureInfo.InvariantCulture);
                        inMacro.Column = note.Groups["col"].Success ? int.Parse(note.Groups["col"].Value, CultureInfo.InvariantCulture) : 0;
                        FlushMacro();
                        if (note.Groups["sev"].Value == "note")
                            return;
                    }
                    else if (++inMacroLines > 40)
                    {
                        FlushMacro();
                    }
                    else if (!verbose)
                    {
                        return; // the macro's code, shown with the message
                    }
                }
                Match mm = MacroDiagnostic.Match(line);
                if (mm.Success)
                {
                    inMacro = new Diagnostic
                    {
                        Severity = mm.Groups["sev"].Value == "fatal error" ? "error" : mm.Groups["sev"].Value,
                        Message = MapPaths(mm.Groups["msg"].Value) + " (in " + mm.Groups["macro"].Value.Trim() + ")",
                    };
                    inMacroLines = 0;
                    if (verbose)
                        onLine(line);
                    return;
                }
                if (verbose)
                {
                    Diagnostic dv = Parse(line);
                    if (dv != null)
                    {
                        onDiagnostic(dv);
                        onLine(dv.Severity == "note" ? "    " + dv : dv.ToMsBuild());
                    }
                    else
                    {
                        onLine(MapPaths(line));
                    }
                    return;
                }
                if (line.Length == 0)
                {
                    return;
                }
                if (undefinedSymbols != null)
                {
                    if (line.StartsWith("  ", StringComparison.Ordinal) && !line.StartsWith("ld:", StringComparison.Ordinal))
                    {
                        undefinedSymbols.Message += " " + line.Trim();
                        return;
                    }
                    onDiagnostic(undefinedSymbols);
                    onLine(undefinedSymbols.ToMsBuild());
                    undefinedSymbols = null;
                }
                if (line.StartsWith("Undefined symbols for architecture", StringComparison.Ordinal))
                {
                    undefinedSymbols = new Diagnostic { Severity = "error", Message = line.TrimEnd(':') + ":" };
                    return;
                }
                Diagnostic d = Parse(line);
                if (d != null)
                {
                    if (d.Severity == "note" || d.Severity == "remark")
                    {
                        // xcodebuild's notes about its own work say nothing about the code
                        if (d.MacFile != null)
                        {
                            onDiagnostic(d);
                            onLine("    " + d);
                        }
                        return;
                    }
                    onDiagnostic(d);
                    onLine(d.ToMsBuild());
                    return;
                }
                bool indented = line.StartsWith(" ", StringComparison.Ordinal) || line.StartsWith("\t", StringComparison.Ordinal);
                if (inFailedList)
                {
                    if (indented || line.StartsWith("(", StringComparison.Ordinal))
                    {
                        onLine("    " + MapPaths(line.Trim()));
                        return;
                    }
                    inFailedList = false;
                }
                if (line.StartsWith("The following build commands failed:", StringComparison.Ordinal) ||
                    line.StartsWith("Failing tests:", StringComparison.Ordinal) || line.StartsWith("Resolved source packages:", StringComparison.Ordinal))
                {
                    inFailedList = true;
                    onLine(line);
                    return;
                }
                if (indented)
                    return; // a step's folder, environment and command line: the log has them
                if (KeepLine.IsMatch(line))
                {
                    onLine(MapPaths(line));
                    return;
                }
                Match m = TaskLine.Match(line);
                if (m.Success)
                {
                    string shortForm = Short(m.Groups["task"].Value, m.Groups["rest"].Value, m.Groups["target"].Value);
                    if (!string.IsNullOrEmpty(shortForm) && shortForm != lastShort)
                        onLine(shortForm);
                    lastShort = shortForm;
                }
                // Anything else is xcodebuild's own bookkeeping, which the log keeps.
            }

            void FlushMacro()
            {
                Diagnostic d = inMacro;
                inMacro = null;
                onDiagnostic(d);
                onLine(d.ToMsBuild());
            }

            public void Finish()
            {
                if (inMacro != null)
                    FlushMacro();
                if (undefinedSymbols != null)
                {
                    onDiagnostic(undefinedSymbols);
                    onLine(undefinedSymbols.ToMsBuild());
                    undefinedSymbols = null;
                }
            }

            Diagnostic Parse(string line)
            {
                Match m = FileDiagnostic.Match(line);
                if (m.Success)
                {
                    string sev = m.Groups["sev"].Value == "fatal error" ? "error" : m.Groups["sev"].Value;
                    string mac = m.Groups["file"].Value;
                    return new Diagnostic
                    {
                        MacFile = mac,
                        File = map?.ToWindows(mac),
                        Line = int.Parse(m.Groups["line"].Value, CultureInfo.InvariantCulture),
                        Column = m.Groups["col"].Success ? int.Parse(m.Groups["col"].Value, CultureInfo.InvariantCulture) : 0,
                        Severity = sev,
                        Message = MapPaths(m.Groups["msg"].Value),
                    };
                }
                m = FileOnlyDiagnostic.Match(line);
                if (m.Success)
                {
                    string mac = m.Groups["file"].Value;
                    return new Diagnostic
                    {
                        MacFile = mac,
                        File = map?.ToWindows(mac),
                        Severity = m.Groups["sev"].Value,
                        Message = MapPaths(m.Groups["msg"].Value),
                    };
                }
                m = ToolDiagnostic.Match(line);
                if (m.Success && !line.StartsWith(" ", StringComparison.Ordinal))
                    return new Diagnostic { Severity = m.Groups["sev"].Value, Message = MapPaths(m.Groups["msg"].Value) };
                if (line.StartsWith("clang: error:", StringComparison.Ordinal) || line.StartsWith("ld: ", StringComparison.Ordinal) &&
                    line.Contains("error"))
                    return new Diagnostic { Severity = "error", Message = MapPaths(line) };
                return null;
            }

            /// <summary>Paths of macOS in a line, as Windows has those files.</summary>
            string MapPaths(string line) => map == null ? line : map.MapText(line);

            /// <summary>A step of xcodebuild in a line, or "" for steps not worth a line, or null where it is no step.</summary>
            static string Short(string task, string rest, string target)
            {
                string t = string.IsNullOrEmpty(target) ? "" : target + ": ";
                string FileName(string s)
                {
                    s = (s ?? "").Replace("\\ ", "\u0001");
                    string[] parts = s.Split(' ');
                    string path = parts.FirstOrDefault(x => x.StartsWith("/", StringComparison.Ordinal)) ?? "";
                    return Path.GetFileName(path.Replace("\u0001", " "));
                }
                rest = rest ?? "";
                switch (task)
                {
                    case "CompileSwift":
                    {
                        string file = FileName(rest);
                        return file.Length > 0 ? t + "compiling " + file : "";
                    }
                    case "SwiftCompile":
                    {
                        // SwiftCompile normal arm64 Compiling\ A.swift,\ B.swift /path/A.swift /path/B.swift
                        int i = rest.IndexOf("Compiling\\ ", StringComparison.Ordinal);
                        if (i >= 0)
                        {
                            string names = rest.Substring(i + 11);
                            int end = names.IndexOf(" /", StringComparison.Ordinal);
                            if (end > 0)
                                names = names.Substring(0, end);
                            return t + "compiling " + names.Replace("\\ ", " ").Replace("\\,", ",");
                        }
                        string file = FileName(rest);
                        return t + "compiling " + (file.Length > 0 ? file : "Swift");
                    }
                    case "SwiftEmitModule":
                        return t + "the module's interface";
                    case "CompileC":
                    {
                        // CompileC /path/obj.o /path/source.m normal arm64 objective-c ...
                        string[] parts = rest.Replace("\\ ", "\u0001").Split(' ');
                        return t + "compiling " + (parts.Length > 1 ? Path.GetFileName(parts[1].Replace("\u0001", " ")) : rest);
                    }
                    case "Ld":
                        return t + "linking " + FileName(rest);
                    case "CodeSign":
                        return t + "signing " + FileName(rest);
                    case "CompileAssetCatalog":
                    case "CompileAssetCatalogVariant":
                        return t + "asset catalog";
                    case "CompileStoryboard":
                    case "CompileXIB":
                        return t + "compiling " + FileName(rest);
                    case "LinkStoryboards":
                        return t + "storyboards";
                    case "ProcessInfoPlistFile":
                        return t + "Info.plist";
                    case "CopySwiftLibs":
                    case "GenerateDSYMFile":
                        return t + (task == "GenerateDSYMFile" ? "debug symbols" : "Swift libraries");
                    case "PhaseScriptExecution":
                        return t + "script " + rest.Split(new[] { " /" }, StringSplitOptions.None)[0].Replace("\\ ", " ");
                    case "ProcessXCFramework":
                    case "CpResource":
                    case "CopyStringsFile":
                    case "CompileMetalFile":
                    case "MetalLink":
                    case "Libtool":
                        return t + task + " " + FileName(rest);
                    case "SwiftDriver":
                    case "SwiftDriverJobDiscovery":
                    case "SwiftMergeGeneratedHeaders":
                    case "WriteAuxiliaryFile":
                    case "MkDir":
                    case "CreateBuildDirectory":
                    case "Touch":
                    case "RegisterWithLaunchServices":
                    case "Validate":
                    case "ValidateEmbeddedBinary":
                    case "ProcessProductPackaging":
                    case "ProcessProductPackagingDER":
                    case "ExtractAppIntentsMetadata":
                    case "AppIntentsSSUTraining":
                    case "ScanDependencies":
                    case "ComputePackagePrebuildTargetDependencyGraph":
                    case "CreateUniversalBinary":
                    case "GenerateAssetSymbols":
                    case "SymLink":
                    case "Copy":
                    case "Ditto":
                    case "ClangStatCache":
                    case "PrecompileModule":
                    case "SwiftExplicitDependencyCompileModuleFromInterface":
                    case "SwiftExplicitDependencyGeneratePcm":
                    case "SwiftGeneratePch":
                    case "ConstructStubExecutorLinkFileList":
                    case "ProcessPCH":
                        return "";
                    default:
                        return null;
                }
            }
        }
    }
}
