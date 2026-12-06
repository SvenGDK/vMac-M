// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace VMacM.TestAdapter
{
    /// <summary>A test as its sources declare it, with the identifier xcodebuild or swift test takes.</summary>
    sealed class FoundTest
    {
        public string Id;
        public string Target;
        public string Suite;
        public string Name;
        public string File;
        public int Line;
    }

    /// <summary>
    /// Finds the tests of an Xcode project, workspace or Swift package in its sources, on Windows: the
    /// test targets and their files from the project (project.pbxproj) or the package's Tests folder,
    /// then XCTest cases, Swift Testing tests and Objective-C test methods in the files. Listing this
    /// way needs no build and leaves the VM's simulators alone, which xcodebuild's listing would use.
    /// </summary>
    static class StaticTests
    {
        public static List<FoundTest> Find(string project)
        {
            var tests = new List<FoundTest>();
            string full = Path.GetFullPath(project);
            if (full.EndsWith(".xcworkspace", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string member in WorkspaceMembers(full))
                    tests.AddRange(Find(member));
                return tests;
            }
            if (full.EndsWith(".xcodeproj", StringComparison.OrdinalIgnoreCase))
                return FromXcodeProject(full);
            string folder = Directory.Exists(full) ? full : Path.GetDirectoryName(full);
            if (File.Exists(Path.Combine(folder, "Package.swift")))
                return FromPackage(folder);
            var proj = Directory.GetDirectories(folder, "*.xcodeproj").FirstOrDefault();
            return proj != null ? FromXcodeProject(proj) : tests;
        }

        // ------------------------------------------------------------------ workspaces

        static IEnumerable<string> WorkspaceMembers(string workspace)
        {
            string data = Path.Combine(workspace, "contents.xcworkspacedata");
            if (!File.Exists(data))
                yield break;
            string dir = Path.GetDirectoryName(workspace);
            XDocument doc;
            try
            {
                doc = XDocument.Load(data);
            }
            catch (System.Xml.XmlException)
            {
                yield break;
            }
            foreach (XElement e in doc.Descendants("FileRef"))
            {
                string location = (string)e.Attribute("location") ?? "";
                int colon = location.IndexOf(':');
                string path = colon >= 0 ? location.Substring(colon + 1) : location;
                if (path.Length == 0 || location.StartsWith("self:", StringComparison.Ordinal))
                    continue;
                string member = location.StartsWith("absolute:", StringComparison.Ordinal) ? path : Path.Combine(dir, path.Replace('/', '\\'));
                if (member.EndsWith(".xcodeproj", StringComparison.OrdinalIgnoreCase) && Directory.Exists(member))
                    yield return member;
                else if (Directory.Exists(member) && File.Exists(Path.Combine(member, "Package.swift")))
                    yield return member;
            }
        }

        // ------------------------------------------------------------------ Swift packages

        /// <summary>A package's test targets are the folders of Tests; swift test names a test Module.Suite/test.</summary>
        static List<FoundTest> FromPackage(string folder)
        {
            var tests = new List<FoundTest>();
            string root = Path.Combine(folder, "Tests");
            if (!Directory.Exists(root))
                return tests;
            foreach (string moduleDir in Directory.GetDirectories(root))
            {
                string module = Path.GetFileName(moduleDir);
                List<string> files = SourceFiles(moduleDir).ToList();
                HashSet<string> testTypes = TestTypes(files.Concat(Headers(moduleDir)));
                foreach (string file in files)
                    foreach (Declared d in Scan(file, testTypes))
                        tests.Add(new FoundTest
                        {
                            Target = module,
                            Suite = d.Suite,
                            Name = d.Name,
                            File = file,
                            Line = d.Line,
                            Id = d.Suite.Length > 0 ? $"{module}.{d.Suite}/{d.Name}" : $"{module}.{d.Name}",
                        });
            }
            return tests;
        }

        // ------------------------------------------------------------------ Xcode projects

        /// <summary>The unit and UI test targets of a project, with their files; xcodebuild names a test Target/Suite/test.</summary>
        static List<FoundTest> FromXcodeProject(string xcodeproj)
        {
            var tests = new List<FoundTest>();
            string pbx = Path.Combine(xcodeproj, "project.pbxproj");
            if (!File.Exists(pbx))
                return tests;
            Dictionary<string, object> root;
            try
            {
                root = new PlistReader(File.ReadAllText(pbx, Encoding.UTF8)).ReadRoot() as Dictionary<string, object>;
            }
            catch (FormatException)
            {
                return tests;
            }
            if (root == null || !(root.TryGetValue("objects", out object o) && o is Dictionary<string, object> objects))
                return tests;
            string projectDir = Path.GetDirectoryName(xcodeproj);
            var paths = new GroupPaths(objects, projectDir);
            if (root.TryGetValue("rootObject", out object rootId) && Obj(objects, rootId as string) is Dictionary<string, object> proj &&
                proj.TryGetValue("mainGroup", out object main))
                paths.Walk(main as string, projectDir);

            foreach (var kv in objects)
            {
                if (!(kv.Value is Dictionary<string, object> t) || Str(t, "isa") != "PBXNativeTarget")
                    continue;
                string type = Str(t, "productType") ?? "";
                if (type != "com.apple.product-type.bundle.unit-test" && type != "com.apple.product-type.bundle.ui-testing")
                    continue;
                string target = Str(t, "name") ?? "";
                var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // Folders Xcode keeps in step with the disk: every source file in them, but for the target's exceptions
                foreach (string g in List(t, "fileSystemSynchronizedGroups"))
                {
                    string dir = paths.Of(g);
                    if (dir == null || !Directory.Exists(dir))
                        continue;
                    var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (Obj(objects, g) is Dictionary<string, object> group)
                        foreach (string ex in List(group, "exceptions"))
                            if (Obj(objects, ex) is Dictionary<string, object> set && Str(set, "target") == kv.Key)
                                foreach (string m in List(set, "membershipExceptions"))
                                    excluded.Add(Path.GetFullPath(Path.Combine(dir, m.Replace('/', '\\'))));
                    foreach (string f in SourceFiles(dir))
                        if (!excluded.Contains(f))
                            files.Add(f);
                }
                // Files the target's Sources phase names
                foreach (string phaseId in List(t, "buildPhases"))
                {
                    if (!(Obj(objects, phaseId) is Dictionary<string, object> phase) || Str(phase, "isa") != "PBXSourcesBuildPhase")
                        continue;
                    foreach (string bf in List(phase, "files"))
                        if (Obj(objects, bf) is Dictionary<string, object> buildFile && paths.Of(Str(buildFile, "fileRef")) is string f && File.Exists(f))
                            files.Add(f);
                }
                HashSet<string> testTypes = TestTypes(files.Concat(files.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase)
                    .SelectMany(d => Headers(d, false))));
                foreach (string file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    foreach (Declared d in Scan(file, testTypes))
                        tests.Add(new FoundTest
                        {
                            Target = target,
                            Suite = d.Suite,
                            Name = d.Name,
                            File = file,
                            Line = d.Line,
                            Id = d.Suite.Length > 0 ? $"{target}/{d.Suite}/{d.Name}" : $"{target}/{d.Name}",
                        });
            }
            return tests;
        }

        /// <summary>Where each group and file of a project is on disk, from the project's main group down.</summary>
        sealed class GroupPaths
        {
            readonly Dictionary<string, object> objects;
            readonly string projectDir;
            readonly Dictionary<string, string> resolved = new Dictionary<string, string>();

            public GroupPaths(Dictionary<string, object> objects, string projectDir)
            {
                this.objects = objects;
                this.projectDir = projectDir;
            }

            public string Of(string id) => id != null && resolved.TryGetValue(id, out string p) ? p : null;

            public void Walk(string id, string parentDir)
            {
                if (id == null || !(Obj(objects, id) is Dictionary<string, object> node))
                    return;
                string path = Str(node, "path");
                string tree = Str(node, "sourceTree") ?? "<group>";
                string here;
                switch (tree)
                {
                    case "<group>": here = path == null ? parentDir : Path.Combine(parentDir, path.Replace('/', '\\')); break;
                    case "SOURCE_ROOT": here = path == null ? projectDir : Path.Combine(projectDir, path.Replace('/', '\\')); break;
                    case "<absolute>": here = path; break;
                    default: return; // SDK and build products: no file of the project
                }
                if (here == null)
                    return;
                try
                {
                    here = Path.GetFullPath(here);
                }
                catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
                {
                    return;
                }
                resolved[id] = here;
                foreach (string child in List(node, "children"))
                    Walk(child, here);
            }
        }

        // ------------------------------------------------------------------ sources

        static IEnumerable<string> SourceFiles(string dir)
        {
            IEnumerable<string> all;
            try
            {
                all = Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories).ToList();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                yield break;
            }
            foreach (string f in all)
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext == ".swift" || ext == ".m" || ext == ".mm")
                    yield return Path.GetFullPath(f);
            }
        }

        sealed class Declared
        {
            public string Suite = "";
            public string Name;
            public int Line;
        }

        static readonly Regex TypeDecl = new Regex(
            @"^\s*(?:@\w+(?:\([^)]*\))?\s+)*(?:(?:public|internal|private|fileprivate|open|final|package|nonisolated)\s+)*(class|struct|enum|actor|extension)\s+(\w+)(?:\s*:\s*([\w.]+))?");
        static readonly Regex SwiftFunc = new Regex(@"\bfunc\s+(`?\w+`?)\s*\(([^)]*)\)");
        static readonly Regex ObjcInterface = new Regex(@"^\s*@interface\s+(\w+)\s*:\s*(\w+)");
        static readonly Regex ObjcImplementation = new Regex(@"^\s*@implementation\s+(\w+)");
        static readonly Regex ObjcTest = new Regex(@"^\s*-\s*\(\s*void\s*\)\s*(test\w*)\s*(?:\{|$)");

        /// <summary>The tests of one file: XCTest methods (test..., no arguments), Swift Testing's @Test, Objective-C's - (void)test.</summary>
        /// <summary>
        /// The classes that derive from XCTestCase, directly or through other classes of the files, in
        /// Swift (class A: B) and in Objective-C (@interface A : B), so that a test class may inherit from
        /// a base class of the target's own.
        /// </summary>
        static HashSet<string> TestTypes(IEnumerable<string> files)
        {
            var parents = new Dictionary<string, string>();
            foreach (string file in files)
            {
                string[] lines;
                try
                {
                    lines = File.ReadAllLines(file);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    continue;
                }
                bool inBlockComment = false;
                foreach (string raw in lines)
                {
                    string line = Code(raw, ref inBlockComment);
                    Match m = TypeDecl.Match(line);
                    if (m.Success && m.Groups[1].Value == "class" && m.Groups[3].Success)
                        parents[m.Groups[2].Value] = m.Groups[3].Value.Split('.').Last();
                    Match o = ObjcInterface.Match(line);
                    if (o.Success)
                        parents[o.Groups[1].Value] = o.Groups[2].Value;
                }
            }
            var tests = new HashSet<string> { "XCTestCase" };
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (var kv in parents)
                    if (!tests.Contains(kv.Key) && tests.Contains(kv.Value))
                        grew = tests.Add(kv.Key) || grew;
            }
            return tests;
        }

        static IEnumerable<string> Headers(string dir, bool recursive = true)
        {
            try
            {
                return Directory.EnumerateFiles(dir, "*.h", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).ToList();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return Enumerable.Empty<string>();
            }
        }

        static List<Declared> Scan(string file, HashSet<string> testTypes)
        {
            var found = new List<Declared>();
            string[] lines;
            try
            {
                lines = File.ReadAllLines(file);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return found;
            }
            if (file.EndsWith(".swift", StringComparison.OrdinalIgnoreCase))
                ScanSwift(lines, found, testTypes);
            else
                ScanObjc(lines, found, testTypes);
            return found;
        }

        static void ScanSwift(string[] lines, List<Declared> found, HashSet<string> xctestTypes)
        {
            // The types the code is in, by the depth of braces where each began
            var types = new List<(string Name, int Depth, bool XCTest)>();
            int depth = 0;
            bool inBlockComment = false;
            bool testAttribute = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = Code(lines[i], ref inBlockComment);
                Match type = TypeDecl.Match(line);
                if (type.Success)
                {
                    string kind = type.Groups[1].Value;
                    string name = type.Groups[2].Value;
                    string parent = type.Groups[3].Success ? type.Groups[3].Value.Split('.').Last() : "";
                    bool xc = kind == "class" ? xctestTypes.Contains(name) || xctestTypes.Contains(parent)
                        : kind == "extension" && xctestTypes.Contains(name);
                    // Its members are one brace deeper, whether its brace is on this line or the next
                    types.Add((name, depth + 1, xc));
                }
                if (Regex.IsMatch(line, @"@Test\b") && !Regex.IsMatch(line, @"@Test\w"))
                    testAttribute = true;
                Match func = SwiftFunc.Match(line);
                if (func.Success)
                {
                    string name = func.Groups[1].Value.Trim('`');
                    bool hasArguments = func.Groups[2].Value.Trim().Length > 0;
                    var enclosing = types.Count > 0 && types.Last().Depth == depth ? types.Last() : (Name: (string)null, Depth: 0, XCTest: false);
                    bool isStatic = Regex.IsMatch(line, @"\b(static|class)\s+func\b");
                    if (testAttribute)
                    {
                        found.Add(new Declared { Suite = SuitePath(types, depth), Name = name + "()", Line = i + 1 });
                    }
                    else if (enclosing.Name != null && enclosing.XCTest && !isStatic && !hasArguments && name.StartsWith("test", StringComparison.Ordinal) &&
                             !Regex.IsMatch(line, @"\bprivate\b"))
                    {
                        found.Add(new Declared { Suite = enclosing.Name, Name = name, Line = i + 1 });
                    }
                    testAttribute = false;
                }
                foreach (char c in line)
                {
                    if (c == '{')
                        depth++;
                    else if (c == '}')
                    {
                        depth--;
                        while (types.Count > 0 && types.Last().Depth > depth)
                            types.RemoveAt(types.Count - 1);
                    }
                }
            }
        }

        /// <summary>Swift Testing names a test by the types it is in, outermost first: Outer/Inner.</summary>
        static string SuitePath(List<(string Name, int Depth, bool XCTest)> types, int depth) =>
            string.Join("/", types.Where(t => t.Depth <= depth).Select(t => t.Name));

        static void ScanObjc(string[] lines, List<Declared> found, HashSet<string> testClasses)
        {
            bool inBlockComment = false;
            var code = lines.Select(l => Code(l, ref inBlockComment)).ToArray();
            string current = null;
            for (int i = 0; i < code.Length; i++)
            {
                Match impl = ObjcImplementation.Match(code[i]);
                if (impl.Success)
                {
                    current = impl.Groups[1].Value;
                    continue;
                }
                if (Regex.IsMatch(code[i], @"^\s*@end\b"))
                {
                    current = null;
                    continue;
                }
                Match t = ObjcTest.Match(code[i]);
                if (t.Success && current != null && testClasses.Contains(current))
                    found.Add(new Declared { Suite = current, Name = t.Groups[1].Value, Line = i + 1 });
            }
        }

        /// <summary>A line without its comments and the contents of its strings, which hold no code.</summary>
        static string Code(string line, ref bool inBlockComment)
        {
            var sb = new StringBuilder(line.Length);
            bool inString = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                char next = i + 1 < line.Length ? line[i + 1] : '\0';
                if (inBlockComment)
                {
                    if (c == '*' && next == '/')
                    {
                        inBlockComment = false;
                        i++;
                    }
                    continue;
                }
                if (inString)
                {
                    if (c == '\\')
                        i++;
                    else if (c == '"')
                    {
                        inString = false;
                        sb.Append('"');
                    }
                    continue;
                }
                if (c == '/' && next == '/')
                    break;
                if (c == '/' && next == '*')
                {
                    inBlockComment = true;
                    i++;
                    continue;
                }
                if (c == '"')
                    inString = true;
                sb.Append(c);
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ helpers

        static object Obj(Dictionary<string, object> objects, string id) => id != null && objects.TryGetValue(id, out object o) ? o : null;

        static string Str(Dictionary<string, object> d, string key) => d.TryGetValue(key, out object v) ? v as string : null;

        static IEnumerable<string> List(Dictionary<string, object> d, string key) =>
            d.TryGetValue(key, out object v) && v is List<object> list ? list.OfType<string>() : Enumerable.Empty<string>();
    }

    /// <summary>Reads Xcode's project.pbxproj: an old-style property list of dictionaries, arrays and strings.</summary>
    sealed class PlistReader
    {
        readonly string s;
        int i;

        public PlistReader(string text)
        {
            s = text;
        }

        public object ReadRoot()
        {
            object v = Value();
            Skip();
            return v;
        }

        void Skip()
        {
            while (i < s.Length)
            {
                if (char.IsWhiteSpace(s[i]))
                    i++;
                else if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '*')
                {
                    int end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? s.Length : end + 2;
                }
                else if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '/')
                {
                    int end = s.IndexOf('\n', i);
                    i = end < 0 ? s.Length : end + 1;
                }
                else
                    break;
            }
        }

        object Value()
        {
            Skip();
            if (i >= s.Length)
                throw new FormatException("The project ends early.");
            switch (s[i])
            {
                case '{':
                {
                    i++;
                    var d = new Dictionary<string, object>();
                    while (true)
                    {
                        Skip();
                        if (i < s.Length && s[i] == '}')
                        {
                            i++;
                            return d;
                        }
                        string key = Text();
                        Expect('=');
                        d[key] = Value();
                        Expect(';');
                    }
                }
                case '(':
                {
                    i++;
                    var list = new List<object>();
                    while (true)
                    {
                        Skip();
                        if (i < s.Length && s[i] == ')')
                        {
                            i++;
                            return list;
                        }
                        list.Add(Value());
                        Skip();
                        if (i < s.Length && s[i] == ',')
                            i++;
                    }
                }
                default:
                    return Text();
            }
        }

        void Expect(char c)
        {
            Skip();
            if (i >= s.Length || s[i] != c)
                throw new FormatException($"The project lacks '{c}' at {i}.");
            i++;
        }

        string Text()
        {
            Skip();
            if (i >= s.Length)
                throw new FormatException("The project ends early.");
            if (s[i] == '"')
            {
                var sb = new StringBuilder();
                i++;
                while (i < s.Length && s[i] != '"')
                {
                    if (s[i] == '\\' && i + 1 < s.Length)
                    {
                        i++;
                        switch (s[i])
                        {
                            case 'n': sb.Append('\n'); break;
                            case 't': sb.Append('\t'); break;
                            default: sb.Append(s[i]); break;
                        }
                    }
                    else
                        sb.Append(s[i]);
                    i++;
                }
                i++;
                return sb.ToString();
            }
            int start = i;
            while (i < s.Length && (char.IsLetterOrDigit(s[i]) || "_$+/:.-<>".IndexOf(s[i]) >= 0))
                i++;
            if (i == start)
                throw new FormatException($"The project has an unexpected '{s[i]}' at {i}.");
            return s.Substring(start, i - start);
        }
    }
}
