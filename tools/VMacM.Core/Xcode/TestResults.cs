// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace VMacM.Xcode
{
    /// <summary>A test, as xcodebuild and swift test name it.</summary>
    public sealed class TestCase
    {
        /// <summary>What -only-testing (Xcode) or --filter (packages) takes: Target/Suite/test or Module.Suite/test.</summary>
        public string Id;
        public string Name;
        public string Suite;
        public string Target;
    }

    public sealed class TestResult
    {
        public string Id;
        public string Name;
        public string Suite;
        public string Target;
        /// <summary>passed, failed, skipped or expected-failure.</summary>
        public string Outcome;
        public double Seconds;
        public List<string> Messages = new List<string>();
    }

    public sealed class TestRun
    {
        public List<TestResult> Results = new List<TestResult>();
        public int Passed => Results.Count(r => r.Outcome == "passed" || r.Outcome == "expected-failure");
        public int Failed => Results.Count(r => r.Outcome == "failed");
        public int Skipped => Results.Count(r => r.Outcome == "skipped");

        public string Summary
        {
            get
            {
                if (Results.Count == 0)
                    return "No test results.";
                var lines = new List<string> { $"Tests: {Passed} passed, {Failed} failed, {Skipped} skipped." };
                foreach (TestResult r in Results.Where(r => r.Outcome == "failed"))
                {
                    lines.Add($"  failed: {r.Id}");
                    lines.AddRange(r.Messages.Select(m => "    " + m));
                }
                return string.Join(Environment.NewLine, lines);
            }
        }
    }

    /// <summary>Lists tests and reads their results: from xcresulttool for Xcode, from the xUnit reports of swift test for packages.</summary>
    public static class TestResults
    {
        static bool IsPackageOnMac(BuildRequest r) => r.Project.Kind == MacProjectKind.SwiftPackage && r.Destination.Kind == Destination.Kinds.Mac;

        public static List<TestCase> Enumerate(MacBridge bridge, MacPathMap map, BuildRequest r, string developerDir, string home,
            Action<string> status)
        {
            var list = new List<TestCase>();
            if (IsPackageOnMac(r))
            {
                string scratch = r.Project.DerivedData(home) + "/swiftpm";
                status?.Invoke("Building the tests to list them");
                string text = bridge.MustRun("Listing the tests", MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "swift", "test", "list",
                    "--package-path", r.Project.MacPath, "--scratch-path", scratch), 3600000);
                foreach (string raw in text.Split('\n'))
                {
                    string line = raw.Trim();
                    // HelloTests.HelloTests/testExample (XCTest) or HelloTests.example() (Swift Testing)
                    if (line.Length == 0 || line.StartsWith("[", StringComparison.Ordinal) || line.StartsWith("Build", StringComparison.Ordinal) ||
                        line.Contains(" "))
                        continue;
                    int dot = line.IndexOf('.');
                    if (dot <= 0)
                        continue;
                    string module = line.Substring(0, dot);
                    string rest = line.Substring(dot + 1);
                    int slash = rest.LastIndexOf('/');
                    list.Add(new TestCase
                    {
                        Id = line,
                        Target = module,
                        Suite = slash > 0 ? rest.Substring(0, slash) : "",
                        Name = slash > 0 ? rest.Substring(slash + 1) : rest,
                    });
                }
                return list;
            }
            var enumerate = new BuildRequest
            {
                Project = r.Project,
                Scheme = r.Scheme,
                Configuration = r.Configuration,
                Destination = r.Destination,
                Action = "test",
            };
            // xcodebuild prints its build's output and its summary around the list: the list goes into a file of its own.
            string listFile = $"/tmp/vmac-m-tests-{Guid.NewGuid():N}.json";
            RemoteCommand c = XcodeBuild.Command(enumerate, developerDir, home);
            c.Argv.InsertRange(c.Argv.Count - 1, new[]
            {
                "-enumerate-tests", "-test-enumeration-format", "json", "-test-enumeration-style", "flat", "-test-enumeration-output-path", listFile,
            });
            status?.Invoke("Building the tests to list them");
            string json;
            try
            {
                try
                {
                    bridge.MustRun("Listing the tests", c, 3600000);
                }
                catch (VMacException e) when (e.Message.Contains("is not currently configured for the test action"))
                {
                    // A scheme without a test target: no tests, which is no error.
                    status?.Invoke($"The scheme {r.Scheme} has no tests.");
                    return list;
                }
                json = bridge.MustRun("Reading the list of tests", new RemoteCommand("/bin/cat", "--", listFile), 120000);
            }
            finally
            {
                try
                {
                    bridge.Run(new RemoteCommand("/bin/rm", "-f", "--", listFile), 60000);
                }
                catch (VMacException)
                {
                }
            }
            int start = json.IndexOf('{');
            if (start < 0)
                return list;
            var root = Json.Parse(json.Substring(start));
            foreach (object v in root.List("values"))
            {
                if (!(v is Dictionary<string, object> plan))
                    continue;
                foreach (object t in plan.List("enabledTests"))
                {
                    if (!(t is Dictionary<string, object> test) || !(test.Str("identifier") is string id))
                        continue;
                    string[] parts = id.Split('/');
                    list.Add(new TestCase
                    {
                        Id = id,
                        Target = parts[0],
                        Suite = parts.Length > 2 ? string.Join("/", parts.Skip(1).Take(parts.Length - 2)) : "",
                        Name = parts[parts.Length - 1],
                    });
                }
            }
            return list;
        }

        public static TestRun Read(MacBridge bridge, MacPathMap map, BuildRequest r, string developerDir)
        {
            var run = new TestRun();
            if (!string.IsNullOrEmpty(r.XunitReport))
            {
                string swiftTesting = r.XunitReport.Substring(0, r.XunitReport.Length - 4) + "-swift-testing.xml";
                foreach (string report in new[] { r.XunitReport, swiftTesting })
                {
                    RemoteResult x = bridge.Run(new RemoteCommand("/bin/cat", "--", report), 120000);
                    if (x.Ok && x.Output.Length > 0)
                        ReadXunit(x.Text, run, report == swiftTesting);
                }
                return run;
            }
            if (string.IsNullOrEmpty(r.ResultBundle))
                return run;
            RemoteResult res = bridge.Run(MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "xcresulttool", "get", "test-results", "tests",
                "--path", r.ResultBundle), 300000);
            if (!res.Ok)
                return run;
            var root = Json.Parse(res.Text);
            foreach (object n in root.List("testNodes"))
                Walk(n as Dictionary<string, object>, new List<string>(), run);
            return run;
        }

        /// <summary>
        /// The results of a package's tests on the Mac. swift test writes a report of XCTest's tests only where
        /// they run in parallel, so the tests its reports lack come from what the tests printed, in the order
        /// they ran. The reports have the last word on the tests they hold.
        /// </summary>
        public static TestRun WithPrinted(TestRun reports, TestRun printed)
        {
            var run = new TestRun();
            var left = new List<TestResult>(reports.Results);
            foreach (TestResult p in printed.Results)
            {
                // Swift Testing prints a test's name alone; XCTest prints module, class and name.
                TestResult same = left.FirstOrDefault(x => x.Name == p.Name &&
                    (string.IsNullOrEmpty(p.Target) || x.Target == p.Target) && (string.IsNullOrEmpty(p.Suite) || x.Suite == p.Suite));
                if (same != null)
                {
                    left.Remove(same);
                    if (same.Messages.Count == 0)
                        same.Messages.AddRange(p.Messages);
                    run.Results.Add(same);
                    continue;
                }
                var mine = new TestResult
                {
                    // The identifier swift test takes: Module.Suite/test
                    Id = !string.IsNullOrEmpty(p.Target) && !string.IsNullOrEmpty(p.Suite) ? $"{p.Target}.{p.Suite}/{p.Name}" : p.Id,
                    Name = p.Name, Suite = p.Suite, Target = p.Target, Seconds = p.Seconds,
                    // A test that began and never ended took the run down with it.
                    Outcome = p.Outcome == "running" ? "failed" : p.Outcome,
                };
                mine.Messages.AddRange(p.Messages);
                run.Results.Add(mine);
            }
            run.Results.AddRange(left);
            return run;
        }

        static void Walk(Dictionary<string, object> node, List<string> path, TestRun run)
        {
            if (node == null)
                return;
            string type = node.Str("nodeType") ?? "";
            string name = node.Str("name") ?? "";
            if (type == "Test Case")
            {
                var result = new TestResult
                {
                    Id = node.Str("nodeIdentifier") ?? string.Join("/", path.Concat(new[] { name })),
                    Name = name,
                    Target = path.FirstOrDefault() ?? "",
                    Suite = path.Count > 1 ? string.Join("/", path.Skip(1)) : "",
                    Outcome = Outcome(node.Str("result")),
                    Seconds = Seconds(node),
                };
                // The identifier of Xcode's results is Suite/test, without the target that -only-testing wants. A suite often
                // has the target's name (AppTests/AppTests/testX), so only target and suite together say it is there already.
                string full = result.Target + "/" + (result.Suite.Length > 0 ? result.Suite + "/" : "");
                if (!string.IsNullOrEmpty(result.Target) && !result.Id.StartsWith(full, StringComparison.Ordinal))
                    result.Id = result.Target + "/" + result.Id;
                CollectMessages(node, result.Messages);
                run.Results.Add(result);
                return;
            }
            bool named = type == "Unit test bundle" || type == "UI test bundle" || type == "Test Suite";
            if (named)
                path = path.Concat(new[] { name }).ToList();
            foreach (object c in node.List("children"))
                Walk(c as Dictionary<string, object>, path, run);
        }

        static void CollectMessages(Dictionary<string, object> node, List<string> messages)
        {
            foreach (object c in node.List("children"))
            {
                if (!(c is Dictionary<string, object> child))
                    continue;
                string type = child.Str("nodeType") ?? "";
                if (type == "Failure Message" || type == "Runtime Warning")
                    messages.Add(child.Str("name"));
                else
                    CollectMessages(child, messages);
            }
        }

        static string Outcome(string s)
        {
            switch ((s ?? "").ToLowerInvariant())
            {
                case "passed": return "passed";
                case "failed": return "failed";
                case "skipped": return "skipped";
                case "expected failure": return "expected-failure";
                default: return string.IsNullOrEmpty(s) ? "skipped" : s.ToLowerInvariant();
            }
        }

        static double Seconds(Dictionary<string, object> node)
        {
            if (node.Get("durationInSeconds") != null)
                return node.Num("durationInSeconds");
            string d = node.Str("duration");
            if (string.IsNullOrEmpty(d))
                return 0;
            Match m = Regex.Match(d, @"([\d.,]+)\s*(m?s)");
            if (!m.Success || !double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                return 0;
            return m.Groups[2].Value == "ms" ? v / 1000 : v;
        }

        static void ReadXunit(string xml, TestRun run, bool swiftTesting)
        {
            XDocument doc;
            try
            {
                doc = XDocument.Parse(xml);
            }
            catch (System.Xml.XmlException)
            {
                return;
            }
            foreach (XElement tc in doc.Descendants("testcase"))
            {
                string cls = (string)tc.Attribute("classname") ?? "";
                string name = (string)tc.Attribute("name") ?? "";
                // XCTest: classname Module.Class, name test; Swift Testing: classname Module (or Module.Suite), name function()
                int dot = cls.IndexOf('.');
                string module = dot > 0 ? cls.Substring(0, dot) : cls;
                string suite = dot > 0 ? cls.Substring(dot + 1) : "";
                var result = new TestResult
                {
                    Id = swiftTesting ? (suite.Length > 0 ? $"{module}.{suite}/{name}" : $"{module}.{name}") : $"{cls}/{name}",
                    Name = name,
                    Suite = suite,
                    Target = module,
                    Seconds = double.TryParse((string)tc.Attribute("time"), NumberStyles.Float, CultureInfo.InvariantCulture, out double t) ? t : 0,
                    Outcome = tc.Element("failure") != null || tc.Element("error") != null ? "failed" : tc.Element("skipped") != null ? "skipped" : "passed",
                };
                foreach (XElement f in tc.Elements().Where(e => e.Name == "failure" || e.Name == "error"))
                {
                    string msg = ((string)f.Attribute("message") ?? "").Trim();
                    string body = f.Value.Trim();
                    result.Messages.Add(msg.Length > 0 ? msg : body);
                }
                run.Results.Add(result);
            }
        }
    }
}
