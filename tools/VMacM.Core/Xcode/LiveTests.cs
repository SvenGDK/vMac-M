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
using System.Xml.Linq;

namespace VMacM.Xcode
{
    /// <summary>
    /// The tests of a run as they end, read from what xcodebuild and swift test print: XCTest's
    /// "Test Case ... passed" lines and Swift Testing's "Test ... passed after" lines. A build
    /// agent shows them while the run goes on; the result bundle gives the final word at its end.
    /// </summary>
    public sealed class LiveTests
    {
        public readonly TestRun Run = new TestRun();
        /// <summary>Called after a test ended or got a message.</summary>
        public event Action Changed;
        /// <summary>The tests that started and have not ended.</summary>
        public int Running => running.Count;

        readonly Dictionary<string, TestResult> byKey = new Dictionary<string, TestResult>();
        readonly HashSet<string> running = new HashSet<string>();

        // Test Case '-[Module.Suite test]' passed (0.001 seconds).
        static readonly Regex ObjC = new Regex(
            @"^\s*Test Case '-\[(?<suite>\S+) (?<name>[^\]]+)\]' (?<what>started|passed|failed|skipped)(?: \((?<s>[\d.]+) seconds\))?", RegexOptions.Compiled);
        // Test case 'Suite.test()' passed on 'iPhone 17' (0.001 seconds)
        static readonly Regex Swift = new Regex(
            @"^\s*Test [Cc]ase '(?<suite>[^']+?)[./](?<name>[^'./]+)' (?<what>started|passed|failed|skipped)(?: on '[^']*')?(?: \((?<s>[\d.]+) seconds\))?", RegexOptions.Compiled);
        // (a symbol) Test example() passed after 0.001 seconds.   (a symbol) Test "A name" failed after 0.001 seconds with 1 issue.
        static readonly Regex Testing = new Regex(
            @"^\W*Test (?:""(?<name>[^""]+)""|(?<name>[A-Za-z_][^ ]*\(.*?\))) (?<what>started|passed|failed|skipped)(?: after (?<s>[\d.]+) seconds)?", RegexOptions.Compiled);
        // /path/File.swift:12: error: -[Module.Suite test] : XCTAssertEqual failed: ...
        static readonly Regex ObjCMessage = new Regex(@"^(?<file>/.+?):(?<line>\d+): error: -\[(?<suite>\S+) (?<name>[^\]]+)\] : (?<text>.*)$", RegexOptions.Compiled);
        // (a symbol) Test example() recorded an issue at File.swift:12:5: Expectation failed: ...
        static readonly Regex TestingMessage = new Regex(
            @"^\W*Test (?:""(?<name>[^""]+)""|(?<name>[A-Za-z_][^ ]*\(.*?\))) recorded an issue(?: at (?<where>[^:]+:\d+(?::\d+)?))?: (?<text>.*)$", RegexOptions.Compiled);

        TestResult Of(string suite, string name)
        {
            string target = "";
            int dot = suite.IndexOf('.');
            if (dot > 0)
            {
                target = suite.Substring(0, dot);
                suite = suite.Substring(dot + 1);
            }
            string key = target + "/" + suite + "/" + name;
            if (!byKey.TryGetValue(key, out TestResult r))
            {
                r = new TestResult
                {
                    Target = target, Suite = suite, Name = name, Outcome = "running",
                    Id = string.Join("/", new[] { target, suite, name }.Where(p => p.Length > 0)),
                };
                byKey[key] = r;
                Run.Results.Add(r);
            }
            return r;
        }

        /// <summary>Takes a line of the tools' output.</summary>
        public void Line(string line)
        {
            if (line == null || line.Length < 12 || line.IndexOf("Test", StringComparison.Ordinal) < 0 && line.IndexOf("error:", StringComparison.Ordinal) < 0)
                return;
            Match m = ObjC.Match(line);
            if (!m.Success)
                m = Swift.Match(line);
            bool testing = false;
            if (!m.Success)
            {
                m = Testing.Match(line);
                testing = m.Success;
            }
            if (m.Success)
            {
                TestResult r = Of(testing ? "" : m.Groups["suite"].Value, m.Groups["name"].Value);
                string what = m.Groups["what"].Value;
                if (what == "started")
                {
                    running.Add(r.Id);
                    return;
                }
                running.Remove(r.Id);
                r.Outcome = what;
                if (m.Groups["s"].Success && double.TryParse(m.Groups["s"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
                    r.Seconds = seconds;
                Changed?.Invoke();
                return;
            }
            m = ObjCMessage.Match(line);
            if (m.Success)
            {
                Of(m.Groups["suite"].Value, m.Groups["name"].Value).Messages.Add(
                    $"{Path.GetFileName(m.Groups["file"].Value)}:{m.Groups["line"].Value}: {m.Groups["text"].Value}");
                Changed?.Invoke();
                return;
            }
            m = TestingMessage.Match(line);
            if (m.Success)
            {
                Of("", m.Groups["name"].Value).Messages.Add((m.Groups["where"].Success ? m.Groups["where"].Value + ": " : "") + m.Groups["text"].Value);
                Changed?.Invoke();
            }
        }
    }

    /// <summary>Test results as a JUnit XML report, the form CI servers read.</summary>
    public static class JUnit
    {
        /// <summary>A text as XML 1.0 takes it: without the control characters it has no place for.</summary>
        static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text))
                return "";
            // What XML cannot hold is left out: control characters, and half of a pair of surrogates (a name cut in the middle).
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                        sb.Append(c).Append(text[++i]);
                }
                else if (char.IsLowSurrogate(c))
                    continue;
                else if (c == '\t' || c == '\n' || c == '\r' || (c >= 0x20 && c != 0xFFFE && c != 0xFFFF))
                    sb.Append(c);
            }
            return sb.ToString();
        }

        static string Time(double seconds) => seconds.ToString("0.###", CultureInfo.InvariantCulture);

        /// <summary>The report of @run. Tests that still run are left out; @finished says whether the run is over.</summary>
        public static XDocument Document(TestRun run, string name, bool finished)
        {
            List<TestResult> done = run.Results.Where(r => r.Outcome != "running").ToList();
            var root = new XElement("testsuites",
                new XAttribute("name", Clean(name ?? "Tests")),
                new XAttribute("tests", done.Count),
                new XAttribute("failures", done.Count(r => r.Outcome == "failed")),
                new XAttribute("skipped", done.Count(r => r.Outcome == "skipped")),
                new XAttribute("time", Time(done.Sum(r => r.Seconds))));
            if (!finished)
                root.Add(new XAttribute("incomplete", "true"));
            foreach (var group in done.GroupBy(r => string.Join(".", new[] { r.Target, r.Suite }.Where(p => !string.IsNullOrEmpty(p)))))
            {
                string className = group.Key.Length > 0 ? group.Key : name ?? "Tests";
                var suite = new XElement("testsuite",
                    new XAttribute("name", Clean(className)),
                    new XAttribute("tests", group.Count()),
                    new XAttribute("failures", group.Count(r => r.Outcome == "failed")),
                    new XAttribute("skipped", group.Count(r => r.Outcome == "skipped")),
                    new XAttribute("time", Time(group.Sum(r => r.Seconds))));
                foreach (TestResult r in group)
                {
                    var test = new XElement("testcase",
                        new XAttribute("classname", Clean(className)),
                        new XAttribute("name", Clean(r.Name)),
                        new XAttribute("time", Time(r.Seconds)));
                    if (r.Outcome == "failed")
                        test.Add(new XElement("failure",
                            new XAttribute("message", Clean(r.Messages.FirstOrDefault() ?? "failed")),
                            Clean(string.Join("\n", r.Messages))));
                    else if (r.Outcome == "skipped")
                        test.Add(new XElement("skipped", r.Messages.Count > 0 ? new XAttribute("message", Clean(r.Messages[0])) : null));
                    suite.Add(test);
                }
                root.Add(suite);
            }
            return new XDocument(new XDeclaration("1.0", "UTF-8", null), root);
        }

        /// <summary>Writes the report whole: a reader never finds half a file.</summary>
        public static void Save(string file, TestRun run, string name, bool finished)
        {
            string full = Path.GetFullPath(file);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            string temp = full + ".tmp";
            try
            {
                using (var w = new StreamWriter(temp, false, new UTF8Encoding(false)))
                    Document(run, name, finished).Save(w);
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(full))
                            File.Replace(temp, full, null);
                        else
                            File.Move(temp, full);
                        return;
                    }
                    catch (IOException) when (attempt < 10)
                    {
                        System.Threading.Thread.Sleep(50); // a build agent reads it just now
                    }
                }
            }
            finally
            {
                // Nothing half-written stays beside the report.
                try
                {
                    File.Delete(temp);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                }
            }
        }
    }

    /// <summary>
    /// Brings what macOS writes into a folder of the VM's transfer folder to a folder of Windows
    /// while it is written: new and changed files, every two seconds, and all of it at the end.
    /// What macOS deletes there goes on Windows too, so the folder of Windows is the one of
    /// macOS, not everything that ever was in it. Test results arrive on Windows during the run
    /// that way.
    /// </summary>
    public sealed class LiveFolder : IDisposable
    {
        readonly string from, to;
        readonly System.Threading.Timer timer;
        readonly Dictionary<string, KeyValuePair<long, DateTime>> seen = new Dictionary<string, KeyValuePair<long, DateTime>>(StringComparer.OrdinalIgnoreCase);
        /// <summary>The folders this made at the target: only they go again once they hold nothing.</summary>
        readonly HashSet<string> made = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly object gate = new object();
        public int Files { get; private set; }
        /// <summary>The folder of Windows the files arrive in.</summary>
        public string Target => to;

        public LiveFolder(string from, string to)
        {
            this.from = from;
            this.to = to;
            Directory.CreateDirectory(to);
            timer = new System.Threading.Timer(_ => Sync(false), null, 2000, 2000);
        }

        void Sync(bool last)
        {
            if (!System.Threading.Monitor.TryEnter(gate, last ? 30000 : 0))
                return;
            try
            {
                if (!Directory.Exists(from))
                    return;
                // The whole list first: a list that broke off says nothing about what is gone.
                List<string> now = Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).ToList();
                var there = new HashSet<string>(now, StringComparer.OrdinalIgnoreCase);
                foreach (string gone in seen.Keys.Where(k => !there.Contains(k)).ToList())
                {
                    try
                    {
                        string old = Path.Combine(to, gone.Substring(from.Length).TrimStart('\\'));
                        Writable(old);
                        File.Delete(old);
                        seen.Remove(gone);
                        Files--;
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        // A program on Windows reads it just now: the next round deletes it.
                    }
                }
                foreach (string file in now)
                {
                    try
                    {
                        var info = new FileInfo(file);
                        var mark = new KeyValuePair<long, DateTime>(info.Length, info.LastWriteTimeUtc);
                        if (seen.TryGetValue(file, out var before) && before.Key == mark.Key && before.Value == mark.Value)
                            continue;
                        string target = Path.Combine(to, file.Substring(from.Length).TrimStart('\\'));
                        string folder = Path.GetDirectoryName(target);
                        for (string d = folder; d.Length > to.Length && !Directory.Exists(d); d = Path.GetDirectoryName(d))
                            made.Add(d);
                        Directory.CreateDirectory(folder);
                        // A file macOS may not write is read-only on Windows: its copy is a plain file, which a
                        // later round can replace and delete.
                        Writable(target);
                        File.Copy(file, target, true);
                        Writable(target);
                        if (!seen.ContainsKey(file))
                            Files++;
                        seen[file] = mark;
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        // macOS writes it just now: the next round takes it.
                    }
                }
                if (last)
                    RemoveEmptyFolders();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
            finally
            {
                System.Threading.Monitor.Exit(gate);
            }
        }

        static void Writable(string file)
        {
            if (File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
        }

        /// <summary>
        /// The folders this made that hold nothing any more, from the innermost outwards. A folder the target
        /// had before stays, empty or not.
        /// </summary>
        void RemoveEmptyFolders()
        {
            foreach (string dir in made.OrderByDescending(d => d.Length).ToList())
            {
                try
                {
                    if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                    {
                        Directory.Delete(dir);
                        made.Remove(dir);
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                }
            }
        }

        /// <summary>The last round: everything that is there now.</summary>
        public void Dispose()
        {
            timer.Dispose();
            Sync(true);
        }
    }
}
