// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VMacM.Xcode
{
    /// <summary>A project the language server works on, with what its index settings need.</summary>
    public sealed class LanguageProject
    {
        public MacProject Project;
        /// <summary>For Xcode projects: the scheme whose targets the index settings come from; null: the first one.</summary>
        public string Scheme;
        public Destination Destination = Destination.Mac;
    }

    /// <summary>
    /// Xcode's language server, sourcekit-lsp, in macOS, for an editor on Windows: completion,
    /// quick info, go to definition, references, rename, refactorings, diagnostics and formatting
    /// for Swift, C, Objective-C and C++, across languages, as Xcode has them. It passes the
    /// messages on with the files' paths in each system's form. Xcode projects get their compiler
    /// settings for each file from xcodebuild, as Xcode's own index does (.vmac-m\compile_commands.json
    /// in the project's folder); Swift packages from Swift Package Manager.
    /// </summary>
    public sealed class LanguageServerProxy
    {
        readonly MacBridge bridge;
        readonly PathTranslator paths;
        readonly List<LanguageProject> projects;
        readonly string developerDir;
        readonly string home;
        readonly TextWriter log;
        readonly Dictionary<string, string> pendingMethods = new Dictionary<string, string>();
        RpcWriter toServer;
        RpcWriter toClient;

        static readonly HashSet<string> NavigationMethods = new HashSet<string>
        {
            "textDocument/definition", "textDocument/declaration", "textDocument/typeDefinition", "textDocument/implementation",
            "textDocument/references", "workspace/symbol", "callHierarchy/incomingCalls", "callHierarchy/outgoingCalls",
            "textDocument/prepareCallHierarchy", "typeHierarchy/supertypes", "typeHierarchy/subtypes",
        };

        public LanguageServerProxy(MacBridge bridge, MacPathMap map, List<LanguageProject> projects, string developerDir, string home,
            TextWriter log = null)
        {
            this.bridge = bridge;
            paths = new PathTranslator(map, bridge);
            this.projects = projects;
            this.developerDir = developerDir;
            this.home = home;
            this.log = log;
        }

        /// <summary>Serves the editor on @fromClient and @toClientStream until either side ends.</summary>
        public async Task Run(Stream fromClient, Stream toClientStream, Action<string> status, CancellationToken cancel)
        {
            foreach (LanguageProject lp in projects.Where(p => p.Project.Kind != MacProjectKind.SwiftPackage))
            {
                try
                {
                    CompilationDatabase.Ensure(bridge, lp, developerDir, home, status, false);
                }
                catch (VMacException e)
                {
                    status?.Invoke($"{lp.Project.Name}: no compiler settings from xcodebuild yet ({e.Message}); the language server " +
                                   "guesses them until a build succeeds");
                }
            }
            var command = MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "sourcekit-lsp",
                "--compilation-db-search-path", CompilationDatabase.Folder);
            command.Cwd = projects.Count > 0 ? projects[0].Project.MacFolder : null;
            command.OnError = (b, o, n) => log?.Write("[server] " + Encoding.UTF8.GetString(b, o, n));
            using (RemoteProcess server = bridge.Start(command))
            {
                toServer = new RpcWriter(server.StandardInput);
                toClient = new RpcWriter(toClientStream);
                var serverReader = new RpcReader(server.StandardOutput);
                var clientReader = new RpcReader(fromClient);
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                using (var watchers = new MirrorWatchers(projects.Select(p => p.Project.Mirror).Where(m => m != null).Distinct(), Changed, status))
                {
                    Task up = Pump(clientReader, ClientToServer, stop.Token);
                    Task down = Pump(serverReader, ServerToClient, stop.Token);
                    Task refresh = Task.Run(() => RefreshDatabases(status), stop.Token);
                    await Task.WhenAny(up, down).ConfigureAwait(false);
                    stop.Cancel();
                    server.Kill();
                    try
                    {
                        await Task.WhenAll(up, down).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is OperationCanceledException || e is IOException || e is ObjectDisposedException)
                    {
                    }
                }
            }
        }

        /// <summary>
        /// Files of a project changed on Windows and reached its copy in macOS: the server reads them
        /// again (files the editor has open it already has as the editor sends them).
        /// </summary>
        void Changed(ProjectMirror mirror, ProjectMirror.SyncResult r)
        {
            var changes = new List<string>();
            foreach (string rel in r.Changed)
                changes.Add("{\"uri\":" + JsonStrings.Quote(PathTranslator.MacUri(mirror.MacRoot + "/" + rel)) + ",\"type\":2}");
            foreach (string rel in r.Gone)
                changes.Add("{\"uri\":" + JsonStrings.Quote(PathTranslator.MacUri(mirror.MacRoot + "/" + rel)) + ",\"type\":3}");
            if (changes.Count == 0 || toServer == null)
                return;
            string note = "{\"jsonrpc\":\"2.0\",\"method\":\"workspace/didChangeWatchedFiles\",\"params\":{\"changes\":[" +
                          string.Join(",", changes) + "]}}";
            Log("->", note);
            try
            {
                toServer.Write(note).Wait();
            }
            catch (AggregateException)
            {
            }
            // A changed project file changes the compiler settings.
            if (r.Changed.Any(c => c.EndsWith("project.pbxproj", StringComparison.OrdinalIgnoreCase)))
                Task.Run(() => RefreshDatabases(null));
        }

        /// <summary>Passes messages on until the stream ends; a message that fails is logged, and the session goes on.</summary>
        async Task Pump(RpcReader reader, Func<string, Task> handle, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                string msg = await reader.Read(ct).ConfigureAwait(false);
                if (msg == null)
                    return;
                try
                {
                    await handle(msg).ConfigureAwait(false);
                }
                catch (Exception e) when (!(e is IOException || e is ObjectDisposedException || e is OperationCanceledException))
                {
                    VMacM.Log.Error("vMac-M's proxy of " + GetType().Name, e);
                    Log("!!", "handling a message: " + e);
                }
            }
        }

        void Log(string direction, string json)
        {
            if (log == null)
                return;
            lock (log)
            {
                log.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {direction} {(json.Length > 4000 ? json.Substring(0, 4000) + "..." : json)}");
                log.Flush();
            }
        }

        static bool MayBeWindowsPath(char c) => c == 'f' || c == 'F' || char.IsLetter(c) || c == '\\';
        static bool MayBeMacPath(char c) => c == 'f' || c == '/';

        async Task ClientToServer(string json)
        {
            Rpc.TopLevel(json, out string id, out string method);
            if (method != null && id != null)
            {
                lock (pendingMethods)
                    pendingMethods[id] = method;
            }
            if (method == "initialize")
                json = RewriteInitialize(json);
            json = JsonStrings.Rewrite(json, s =>
            {
                if (PathTranslator.IsFileUri(s))
                    return paths.UriToMac(s);
                return null;
            }, MayBeWindowsPath);
            Log("->", json);
            await toServer.Write(json).ConfigureAwait(false);
        }

        async Task ServerToClient(string json)
        {
            Rpc.TopLevel(json, out string id, out string method);
            string request = null;
            if (method == null && id != null)
            {
                lock (pendingMethods)
                {
                    if (pendingMethods.TryGetValue(id, out request))
                        pendingMethods.Remove(id);
                }
            }
            var mirrored = new List<string>();
            json = JsonStrings.Rewrite(json, s =>
            {
                if (s.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                    return paths.UriToWindows(s, true, mirrored);
                return null;
            }, MayBeMacPath);
            if (mirrored.Count > 0)
            {
                // Visual Studio opens what a navigation returns at once: the copies have to be there first.
                if (request != null && NavigationMethods.Contains(request))
                    paths.Fetch(mirrored);
                else
                    paths.FetchLater(mirrored);
            }
            Log("<-", json);
            await toClient.Write(json).ConfigureAwait(false);
        }

        /// <summary>The editor's initialize request, with macOS's folders of the projects and vMac-M's options.</summary>
        string RewriteInitialize(string json)
        {
            var msg = Json.Parse(json);
            var p = msg.Obj("params") ?? new Dictionary<string, object>();
            msg["params"] = p;
            var folders = projects.Select(lp => lp.Project.MacFolder).Distinct().ToList();
            if (folders.Count > 0)
            {
                p["rootUri"] = PathTranslator.MacUri(folders[0]);
                p["rootPath"] = folders[0];
                p["workspaceFolders"] = folders.Select(f => new Dictionary<string, object>
                {
                    ["uri"] = PathTranslator.MacUri(f),
                    ["name"] = f.Substring(f.LastIndexOf('/') + 1),
                }).ToArray();
            }
            var options = p.Obj("initializationOptions") ?? new Dictionary<string, object>();
            p["initializationOptions"] = options;
            options["backgroundIndexing"] = true;
            var packages = projects.Where(lp => lp.Project.Kind == MacProjectKind.SwiftPackage).ToList();
            if (packages.Count == 1)
            {
                // The package's index builds go to macOS's disk, not into the folder Windows shares.
                options["swiftPM"] = new Dictionary<string, object>
                {
                    ["scratchPath"] = packages[0].Project.DerivedData(home) + "/sourcekit-lsp",
                };
            }
            options["compilationDatabase"] = new Dictionary<string, object> { ["searchPaths"] = new[] { CompilationDatabase.Folder } };
            return Json.Write(msg);
        }

        /// <summary>Makes the Xcode projects' compiler settings current, and tells the server where they changed.</summary>
        void RefreshDatabases(Action<string> status)
        {
            foreach (LanguageProject lp in projects.Where(p => p.Project.Kind != MacProjectKind.SwiftPackage))
            {
                try
                {
                    if (!CompilationDatabase.Ensure(bridge, lp, developerDir, home, status, true))
                        continue;
                    string uri = PathTranslator.MacUri(lp.Project.MacFolder + "/" + CompilationDatabase.Folder + "/compile_commands.json");
                    string note = "{\"jsonrpc\":\"2.0\",\"method\":\"workspace/didChangeWatchedFiles\",\"params\":{\"changes\":[{\"uri\":" +
                                  JsonStrings.Quote(uri) + ",\"type\":2}]}}";
                    Log("->", note);
                    toServer?.Write(note).Wait();
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is AggregateException)
                {
                    status?.Invoke($"{lp.Project.Name}: {e.Message}");
                }
            }
        }
    }

    /// <summary>
    /// Watches the project folders of Windows and brings their copies in macOS up to date half a
    /// second after the last change, one sync at a time per folder.
    /// </summary>
    public sealed class MirrorWatchers : IDisposable
    {
        readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
        readonly Dictionary<ProjectMirror, Timer> timers = new Dictionary<ProjectMirror, Timer>();

        public MirrorWatchers(IEnumerable<ProjectMirror> mirrors, Action<ProjectMirror, ProjectMirror.SyncResult> changed, Action<string> status)
        {
            foreach (ProjectMirror m in mirrors)
            {
                ProjectMirror mirror = m;
                var timer = new Timer(_ =>
                {
                    try
                    {
                        ProjectMirror.SyncResult r = mirror.Sync();
                        if (r.Changed.Count + r.Gone.Count > 0)
                            changed(mirror, r);
                    }
                    catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
                    {
                        status?.Invoke($"{Path.GetFileName(mirror.WindowsRoot)}: {e.Message}");
                    }
                }, null, Timeout.Infinite, Timeout.Infinite);
                timers[mirror] = timer;
                var w = new FileSystemWatcher(mirror.WindowsRoot)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    InternalBufferSize = 64 * 1024,
                };
                FileSystemEventHandler soon = (s, e) => timer.Change(500, Timeout.Infinite);
                w.Changed += soon;
                w.Created += soon;
                w.Deleted += soon;
                w.Renamed += (s, e) => timer.Change(500, Timeout.Infinite);
                // Too many changes at once: a sync finds them all anyway.
                w.Error += (s, e) => timer.Change(500, Timeout.Infinite);
                w.EnableRaisingEvents = true;
                watchers.Add(w);
            }
        }

        public void Dispose()
        {
            foreach (FileSystemWatcher w in watchers)
                w.Dispose();
            foreach (Timer t in timers.Values)
                t.Dispose();
        }
    }

    /// <summary>The compiler settings of each file of an Xcode project, as Xcode's index uses them.</summary>
    public static class CompilationDatabase
    {
        /// <summary>The folder in the copy of the project's folder in macOS that holds them.</summary>
        public const string Folder = ".vmac-m";

        /// <summary>
        /// Writes .vmac-m/compile_commands.json into the project's copy in macOS, from xcodebuild
        /// -showBuildSettingsForIndex: where it is missing, or where @refresh and the project changed
        /// since. Returns whether it wrote it.
        /// </summary>
        public static bool Ensure(MacBridge bridge, LanguageProject lp, string developerDir, string home, Action<string> status, bool refresh)
        {
            MacProject p = lp.Project;
            ProjectMirror mirror = p.Mirror ?? throw new InvalidOperationException("the project has no copy in macOS yet");
            string stampFile = mirror.StatePath("compile-commands");
            string generation = mirror.Generation;
            string stamp = Stamp(p) + "|" + lp.Scheme + "|" + lp.Destination + "|" + developerDir + "|" + generation;
            string old = File.Exists(stampFile) ? File.ReadAllText(stampFile) : null;
            if (old == stamp)
                return false;
            // At the start, settings of this copy, even of an older state of the project, beat none.
            if (!refresh && old != null && old.EndsWith("|" + generation, StringComparison.Ordinal))
                return false;
            if (!MacEnvironment.IsXcode(developerDir))
                throw new VMacException("Xcode projects need Xcode in macOS");
            string scheme = lp.Scheme ?? Schemes.First(bridge, p, developerDir);
            status?.Invoke($"{p.Name}: reading the compiler settings of each file from xcodebuild");
            RemoteCommand c = XcodeBuild.Command(new BuildRequest
            {
                Project = p,
                Scheme = scheme,
                Destination = lp.Destination,
                Action = "-showBuildSettingsForIndex",
            }, developerDir, home);
            c.Argv.Insert(c.Argv.Count - 1, "-json");
            c.Argv.Remove("-hideShellScriptEnvironment");
            string json = bridge.MustRun("Reading the index settings", c, 900000);
            int start = json.IndexOf('{');
            var targets = Json.Parse(start >= 0 ? json.Substring(start) : "{}");
            string toolchain = developerDir + "/Toolchains/XcodeDefault.xctoolchain/usr/bin/";
            var entries = new List<Dictionary<string, object>>();
            var seen = new HashSet<string>();
            foreach (var target in targets.Values.OfType<Dictionary<string, object>>())
            {
                foreach (var kv in target)
                {
                    if (!(kv.Value is Dictionary<string, object> f) || !seen.Add(kv.Key))
                        continue;
                    List<object> swift = f.List("swiftASTCommandArguments");
                    List<object> clang = f.List("clangASTCommandArguments");
                    var args = new List<string>();
                    if (swift.Count > 0)
                    {
                        args.Add(toolchain + "swiftc");
                        args.AddRange(swift.Select(a => a.ToString()));
                    }
                    else if (clang.Count > 0)
                    {
                        args.Add(toolchain + "clang");
                        args.AddRange(clang.Select(a => a.ToString()));
                        if (!args.Contains(kv.Key))
                            args.Add(kv.Key);
                    }
                    else
                    {
                        continue;
                    }
                    entries.Add(new Dictionary<string, object>
                    {
                        ["directory"] = p.MacFolder,
                        ["file"] = kv.Key,
                        ["arguments"] = args.ToArray(),
                    });
                }
            }
            string macDir = p.MacFolder + "/" + Folder;
            RemoteResult w = bridge.Run(MacBridge.Shell(
                "mkdir -p \"$1\" && cat > \"$1/compile_commands.json.tmp\" && mv -f \"$1/compile_commands.json.tmp\" \"$1/compile_commands.json\"", macDir),
                120000, Encoding.UTF8.GetBytes(Json.Write(entries)));
            if (!w.Ok)
                throw new VMacException("Writing the compiler settings into macOS did not work: " + w.Errors.Trim());
            Directory.CreateDirectory(Path.GetDirectoryName(stampFile));
            File.WriteAllText(stampFile, stamp);
            status?.Invoke($"{p.Name}: compiler settings of {entries.Count} files");
            return true;
        }

        static string Stamp(MacProject p)
        {
            try
            {
                var files = p.Kind == MacProjectKind.XcodeProject
                    ? new[] { Path.Combine(p.WindowsPath, "project.pbxproj") }
                    : Directory.GetFiles(p.WindowsFolder, "project.pbxproj", SearchOption.AllDirectories);
                return string.Join(",", files.Select(f => File.GetLastWriteTimeUtc(f).Ticks));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return "";
            }
        }
    }

    /// <summary>The schemes of Xcode projects and workspaces, from xcodebuild -list.</summary>
    public static class Schemes
    {
        public static List<string> List(MacBridge bridge, MacProject p, string developerDir)
        {
            if (p.Kind == MacProjectKind.SwiftPackage)
            {
                RemoteCommand c = MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "xcodebuild", "-list", "-json");
                c.Cwd = p.MacPath;
                return Parse(bridge.MustRun("Listing the package's schemes", c, 600000), "workspace");
            }
            RemoteCommand x = MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "xcodebuild", "-list", "-json",
                p.Kind == MacProjectKind.XcodeProject ? "-project" : "-workspace", p.MacPath);
            x.Cwd = p.MacFolder;
            return Parse(bridge.MustRun("Listing the schemes", x, 600000), p.Kind == MacProjectKind.XcodeProject ? "project" : "workspace");
        }

        static List<string> Parse(string json, string key)
        {
            int start = json.IndexOf('{');
            var d = Json.Parse(start >= 0 ? json.Substring(start) : "{}");
            var holder = d.Obj(key) ?? d.Obj("project") ?? d.Obj("workspace");
            return holder?.List("schemes").Select(o => o.ToString()).ToList() ?? new List<string>();
        }

        public static string First(MacBridge bridge, MacProject p, string developerDir) =>
            List(bridge, p, developerDir).FirstOrDefault() ?? throw new VMacException($"{p.Name} has no scheme. Open it in Xcode once, or give one.");
    }

    public static class Rpc
    {
        /// <summary>The "id" (as its JSON text) and "method" of a message's top level, read without parsing the rest.</summary>
        public static void TopLevel(string json, out string id, out string method)
        {
            id = null;
            method = null;
            int i = json.IndexOf('{');
            if (i < 0)
                return;
            i++;
            int n = json.Length;
            while (i < n)
            {
                while (i < n && (char.IsWhiteSpace(json[i]) || json[i] == ','))
                    i++;
                if (i >= n || json[i] == '}')
                    return;
                if (json[i] != '"')
                    return;
                int keyEnd = SkipString(json, i);
                string key = json.Substring(i + 1, keyEnd - i - 2);
                i = keyEnd;
                while (i < n && (char.IsWhiteSpace(json[i]) || json[i] == ':'))
                    i++;
                int valueStart = i;
                i = SkipValue(json, i);
                string raw = json.Substring(valueStart, i - valueStart).Trim();
                if (key == "id")
                    id = raw;
                else if (key == "method" && raw.Length >= 2 && raw[0] == '"')
                    method = raw.Substring(1, raw.Length - 2);
                else if (key == "command" && raw.Length >= 2 && raw[0] == '"' && method == null)
                    method = raw.Substring(1, raw.Length - 2);
            }
        }

        static int SkipString(string s, int i)
        {
            i++;
            while (i < s.Length)
            {
                if (s[i] == '\\')
                    i += 2;
                else if (s[i] == '"')
                    return i + 1;
                else
                    i++;
            }
            return s.Length;
        }

        static int SkipValue(string s, int i)
        {
            if (i >= s.Length)
                return i;
            char c = s[i];
            if (c == '"')
                return SkipString(s, i);
            if (c == '{' || c == '[')
            {
                int depth = 0;
                while (i < s.Length)
                {
                    char d = s[i];
                    if (d == '"')
                    {
                        i = SkipString(s, i);
                        continue;
                    }
                    if (d == '{' || d == '[')
                        depth++;
                    else if (d == '}' || d == ']')
                    {
                        depth--;
                        if (depth == 0)
                            return i + 1;
                    }
                    i++;
                }
                return i;
            }
            while (i < s.Length && s[i] != ',' && s[i] != '}')
                i++;
            return i;
        }
    }
}
