// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Adapter;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Logging;
using Microsoft.Win32;

namespace VMacM.TestAdapter
{
    static class Names
    {
        public const string ExecutorUri = "executor://vmac-m/xcode";
        public const string Extension = ".mactests";
    }

    /// <summary>
    /// A project's test container: the settings vMac-M.Mac.targets wrote on the last build, so the
    /// tests run as that build did (project, scheme, configuration, destination, VM and Xcode).
    /// </summary>
    sealed class Container
    {
        public string Source;
        public string Name;
        public string Project;
        public string ProjectFile;
        public string Scheme;
        public string Configuration;
        public string Destination;
        public string Vm;
        public string Xcode;
        public string SyncRoot;
        public List<string> SyncExclude = new List<string>();

        public string Folder => Path.GetDirectoryName(ProjectFile ?? Project);

        public static Container Read(string source)
        {
            var d = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(source, Encoding.UTF8)) as Dictionary<string, object>
                    ?? throw new InvalidDataException(source + " holds no test container.");
            string S(string key) => d.TryGetValue(key, out object v) && v != null ? Convert.ToString(v).Trim() : "";
            var c = new Container
            {
                Source = source,
                Name = S("name"),
                Project = S("project"),
                ProjectFile = S("projectFile"),
                Scheme = S("scheme"),
                Configuration = S("configuration"),
                Destination = S("destination"),
                Vm = S("vm"),
                Xcode = S("xcode"),
                SyncRoot = S("syncRoot"),
            };
            c.SyncExclude.AddRange(S("syncExclude").Split(';').Select(x => x.Trim()).Where(x => x.Length > 0));
            if (c.Project.Length == 0)
                throw new InvalidDataException(source + " names no project.");
            return c;
        }

        /// <summary>vmacmctl's options for this project, as its build had them.</summary>
        public List<string> Options()
        {
            var a = new List<string>();
            void Add(string option, string value)
            {
                if (!string.IsNullOrEmpty(value))
                    a.AddRange(new[] { option, value });
            }
            Add("--scheme", Scheme);
            Add("--configuration", Configuration);
            Add("--destination", Destination);
            Add("--vm", Vm);
            Add("--xcode", Xcode);
            Add("--sync-root", SyncRoot);
            foreach (string x in SyncExclude)
                Add("--sync-exclude", x);
            return a;
        }
    }

    /// <summary>vMac-M's vmacmctl.exe, as the extension finds it: vMac-M's registration, else the PATH.</summary>
    static class Vmacmctl
    {
        public static string Path
        {
            get
            {
                if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\vMac-M", "Bin", null) is string bin && File.Exists(System.IO.Path.Combine(bin, "vmacmctl.exe")))
                    return System.IO.Path.Combine(bin, "vmacmctl.exe");
                foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                {
                    try
                    {
                        string p = System.IO.Path.Combine(dir.Trim().Trim('"'), "vmacmctl.exe");
                        if (dir.Trim().Length > 0 && File.Exists(p))
                            return p;
                    }
                    catch (ArgumentException)
                    {
                    }
                }
                throw new InvalidOperationException("vMac-M's developer tools are not set up for this Windows user: run Install.cmd -DeveloperTools of vMac-M, or turn them on in vMac-M's Control Center, Settings > Developer tools.");
            }
        }

        static string Quote(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
                return a;
            var sb = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in a)
            {
                if (c == '\\')
                {
                    slashes++;
                    continue;
                }
                if (c == '"')
                {
                    sb.Append('\\', slashes * 2 + 1).Append('"');
                    slashes = 0;
                    continue;
                }
                sb.Append('\\', slashes).Append(c);
                slashes = 0;
            }
            return sb.Append('\\', slashes * 2).Append('"').ToString();
        }

        /// <summary>Runs vmacmctl to its end, with each line it prints to @onLine; a cancel ends it.</summary>
        public static int Run(IEnumerable<string> args, Action<string> onLine, CancellationToken cancel)
        {
            var info = new ProcessStartInfo(Path, string.Join(" ", args.Select(Quote)))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            using (var p = new Process { StartInfo = info })
            {
                p.OutputDataReceived += (s, e) =>
                {
                    if (e.Data != null)
                        onLine(e.Data);
                };
                p.ErrorDataReceived += (s, e) =>
                {
                    if (e.Data != null)
                        onLine(e.Data);
                };
                p.Start();
                p.StandardInput.Close();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                using (cancel.Register(() =>
                {
                    try
                    {
                        if (!p.HasExited)
                            p.Kill();
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }))
                {
                    p.WaitForExit();
                }
                return p.ExitCode;
            }
        }
    }

    /// <summary>The tests of a container: listed by vmacmctl, placed in the project's sources for Go To Test.</summary>
    static class Tests
    {
        /// <summary>
        /// Test Explorer's grouping of a test: its target, then its suite. The test's own name is its
        /// identifier of Xcode, which runs it (-only-testing), so that nothing else has to travel with it.
        /// </summary>
        public static readonly TestProperty HierarchyProperty =
            TestProperty.Register("TestCase.Hierarchy", "Hierarchy", typeof(string[]), TestPropertyAttributes.Immutable, typeof(TestCase));

        public static readonly Uri Executor = new Uri(Names.ExecutorUri);

        /// <summary>
        /// The tests of a container, from the project's sources (StaticTests): no build, and the VM's
        /// simulators stay free for a debug session that runs at the same time.
        /// </summary>
        public static List<TestCase> Discover(string source, IMessageLogger logger, CancellationToken cancel)
        {
            Container c = Container.Read(source);
            var list = StaticTests.Find(c.Project).Select(t => Make(source, t)).ToList();
            logger?.SendMessage(TestMessageLevel.Informational, $"vMac-M: {list.Count} test{(list.Count == 1 ? "" : "s")} in {c.Name}");
            return list;
        }

        /// <summary>A test case of Test Explorer, named by its identifier of Xcode and grouped by target and suite.</summary>
        static TestCase Make(string source, FoundTest t)
        {
            var tc = new TestCase(t.Id, Executor, source) { DisplayName = t.Name, CodeFilePath = t.File, LineNumber = t.Line };
            // Test Explorer's four levels: container (the project, which Test Explorer knows), namespace, class, test group
            string group = string.IsNullOrEmpty(t.Suite) ? t.Target : t.Suite.Replace('/', '.');
            tc.SetPropertyValue(HierarchyProperty, new[] { null, string.IsNullOrEmpty(t.Target) ? "Tests" : t.Target, group, t.Name });
            return tc;
        }

        /// <summary>A key that matches a listed test to its result, whatever the parentheses of either.</summary>
        public static string Key(string id) => Regex.Replace((id ?? "").Trim(), @"\(\)$|\(\)(?=/)", "").ToLowerInvariant();
    }

    [FileExtension(Names.Extension)]
    [DefaultExecutorUri(Names.ExecutorUri)]
    public sealed class Discoverer : ITestDiscoverer
    {
        public void DiscoverTests(IEnumerable<string> sources, IDiscoveryContext discoveryContext, IMessageLogger logger, ITestCaseDiscoverySink discoverySink)
        {
            foreach (string source in sources)
            {
                try
                {
                    foreach (TestCase tc in Tests.Discover(source, logger, CancellationToken.None))
                        discoverySink.SendTestCase(tc);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException || e is InvalidOperationException || e is ArgumentException ||
                                          e is System.ComponentModel.Win32Exception)
                {
                    logger.SendMessage(TestMessageLevel.Error, $"vMac-M: {source}: {e.Message}");
                }
            }
        }
    }

    [ExtensionUri(Names.ExecutorUri)]
    public sealed class Executor : ITestExecutor
    {
        readonly CancellationTokenSource cancel = new CancellationTokenSource();

        public void Cancel() => cancel.Cancel();

        public void RunTests(IEnumerable<string> sources, IRunContext runContext, IFrameworkHandle frameworkHandle)
        {
            foreach (string source in sources)
            {
                if (cancel.IsCancellationRequested)
                    return;
                try
                {
                    Run(source, Tests.Discover(source, frameworkHandle, cancel.Token), true, runContext, frameworkHandle);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException || e is InvalidOperationException || e is ArgumentException ||
                                          e is System.ComponentModel.Win32Exception)
                {
                    frameworkHandle.SendMessage(TestMessageLevel.Error, $"vMac-M: {source}: {e.Message}");
                }
            }
        }

        public void RunTests(IEnumerable<TestCase> tests, IRunContext runContext, IFrameworkHandle frameworkHandle)
        {
            foreach (var group in tests.GroupBy(t => t.Source, StringComparer.OrdinalIgnoreCase))
            {
                if (cancel.IsCancellationRequested)
                    return;
                try
                {
                    Run(group.Key, group.ToList(), false, runContext, frameworkHandle);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException || e is InvalidOperationException || e is ArgumentException ||
                                          e is System.ComponentModel.Win32Exception)
                {
                    frameworkHandle.SendMessage(TestMessageLevel.Error, $"vMac-M: {group.Key}: {e.Message}");
                }
            }
        }

        void Run(string source, List<TestCase> tests, bool all, IRunContext context, IFrameworkHandle handle)
        {
            if (tests.Count == 0)
                return;
            Container c = Container.Read(source);
            if (context.IsBeingDebugged)
                handle.SendMessage(TestMessageLevel.Warning,
                    "vMac-M: tests of the Mac run without Visual Studio's debugger from Test Explorer; debug them with F5 on the project instead.");
            string file = Path.Combine(Path.GetTempPath(), "vmac-results-" + Guid.NewGuid().ToString("N") + ".json");
            var started = DateTimeOffset.Now;
            foreach (TestCase t in tests)
                handle.RecordStart(t);
            var args = new List<string> { "xcode-test", c.Project, "--results", file };
            args.AddRange(c.Options());
            if (!all)
                foreach (TestCase t in tests)
                    args.AddRange(new[] { "--only", t.FullyQualifiedName });
            var output = new StringBuilder();
            int code;
            try
            {
                code = Vmacmctl.Run(args, line =>
                {
                    output.AppendLine(line);
                    handle.SendMessage(TestMessageLevel.Informational, line);
                }, cancel.Token);
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                foreach (TestCase t in tests)
                    End(handle, t, TestOutcome.Failed, "vMac-M's vmacmctl.exe did not start: " + e.Message, TimeSpan.Zero, started);
                return;
            }
            var results = new Dictionary<string, Dictionary<string, object>>();
            if (File.Exists(file))
            {
                try
                {
                    var run = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(File.ReadAllText(file)) as Dictionary<string, object>;
                    if (run != null && run.TryGetValue("Results", out object list) && list is object[] items)
                        foreach (object o in items)
                            if (o is Dictionary<string, object> r && r.TryGetValue("Id", out object id) && id is string s)
                                results[Tests.Key(s)] = r;
                }
                finally
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch (IOException)
                    {
                    }
                }
            }
            foreach (TestCase t in tests)
            {
                if (!results.TryGetValue(Tests.Key(t.FullyQualifiedName), out Dictionary<string, object> r))
                {
                    string why = cancel.IsCancellationRequested ? "The run was stopped."
                        : code == 0 ? "xcodebuild reported no result for this test."
                        : $"The test run failed before this test (exit code {code}):{Environment.NewLine}{Tail(output.ToString(), 40)}";
                    End(handle, t, cancel.IsCancellationRequested ? TestOutcome.None : TestOutcome.Skipped, why, TimeSpan.Zero, started);
                    continue;
                }
                string outcome = r.TryGetValue("Outcome", out object oc) ? oc as string ?? "" : "";
                double seconds = r.TryGetValue("Seconds", out object sec) && sec != null ? Convert.ToDouble(sec, System.Globalization.CultureInfo.InvariantCulture) : 0;
                var messages = (r.TryGetValue("Messages", out object m) ? m as object[] : null)?.Select(x => x?.ToString() ?? "").ToList() ?? new List<string>();
                TestOutcome result;
                switch (outcome)
                {
                    case "passed":
                    case "expected-failure":
                        result = TestOutcome.Passed;
                        break;
                    case "failed":
                        result = TestOutcome.Failed;
                        break;
                    case "skipped":
                        result = TestOutcome.Skipped;
                        break;
                    default:
                        result = TestOutcome.None;
                        break;
                }
                End(handle, t, result, string.Join(Environment.NewLine, messages), TimeSpan.FromSeconds(seconds), started);
            }
        }

        static void End(IFrameworkHandle handle, TestCase t, TestOutcome outcome, string message, TimeSpan duration, DateTimeOffset started)
        {
            var r = new TestResult(t)
            {
                Outcome = outcome,
                Duration = duration,
                StartTime = started,
                EndTime = started + duration,
                ComputerName = "macOS (vMac-M)",
            };
            if (!string.IsNullOrEmpty(message))
            {
                r.ErrorMessage = message;
                // "File.swift:12: message": the place of a failure, which Test Explorer links to
                Match at = Regex.Match(message, @"(?m)^(?<file>[^:\r\n]+\.(swift|m|mm)):(?<line>\d+)");
                if (at.Success)
                    r.ErrorStackTrace = $"at {t.DisplayName} in {at.Groups["file"].Value}:line {at.Groups["line"].Value}";
            }
            handle.RecordEnd(t, outcome);
            handle.RecordResult(r);
        }

        static string Tail(string text, int lines)
        {
            string[] all = text.Replace("\r\n", "\n").Split('\n');
            return string.Join(Environment.NewLine, all.Skip(Math.Max(0, all.Length - lines)));
        }
    }
}
