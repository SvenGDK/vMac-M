// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace VMacM.Xcode
{
    /// <summary>
    /// Xcode's debugger, LLDB, in macOS, through its Debug Adapter Protocol server (lldb-dap), for
    /// Visual Studio on Windows. It starts what a project built: a Mac program or app under the
    /// debugger, an app in a simulated device (installed, started and attached), or an app on a
    /// connected device (installed through devicectl and attached through LLDB's device support),
    /// and passes the messages on with source paths in each system's form.
    ///
    /// A launch request carries vMac-M's own fields: project (an Xcode project, workspace or package
    /// folder of Windows), scheme, configuration, destination (mac, simulator:NAME-OR-ID, device:ID),
    /// xcode, args, env, cwd and stopOnEntry. An attach request carries pid or processName (and
    /// waitFor) with the same destination.
    /// </summary>
    public sealed class DebugAdapterProxy
    {
        readonly MacBridge bridge;
        readonly MacPathMap map;
        readonly PathTranslator paths;
        readonly MacEnvironment env;
        readonly string developerDir;
        readonly TextWriter log;
        readonly List<RemoteProcess> helpers = new List<RemoteProcess>();
        RpcWriter toServer;
        RpcWriter toClient;
        int outSeq = 1_000_000;
        // What the session started, to end it as the session ends
        AppleDevice simulator;
        string deviceId;
        string bundleId;
        int remotePid;
        // Requests whose command the proxy changed (launch became attach): their responses get the original name back.
        readonly Dictionary<string, string> renamed = new Dictionary<string, string>();
        // The client asked to pause: the next stop is that pause.
        volatile bool pauseRequested;

        public DebugAdapterProxy(MacBridge bridge, MacPathMap map, MacEnvironment env, string developerDir, TextWriter log = null)
        {
            this.bridge = bridge;
            this.map = map;
            paths = new PathTranslator(map, bridge);
            this.env = env;
            this.developerDir = developerDir;
            this.log = log;
        }

        public async Task Run(Stream fromClient, Stream toClientStream, CancellationToken cancel)
        {
            if (!MacEnvironment.IsXcode(developerDir))
                throw new VMacException("Debugging needs Xcode in macOS, which brings lldb-dap.");
            var command = MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "lldb-dap");
            command.OnError = (b, o, n) => Log("[lldb-dap] " + Encoding.UTF8.GetString(b, o, n));
            using (RemoteProcess server = bridge.Start(command))
            {
                toServer = new RpcWriter(server.StandardInput);
                toClient = new RpcWriter(toClientStream);
                var serverReader = new RpcReader(server.StandardOutput);
                var clientReader = new RpcReader(fromClient);
                using (var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                {
                    Task up = Pump(clientReader, ClientToServer, stop.Token);
                    Task down = Pump(serverReader, ServerToClient, stop.Token);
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
            EndSession();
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
                    Log("handling a message: " + e);
                }
            }
        }

        void Log(string text)
        {
            if (log == null)
                return;
            lock (log)
            {
                log.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {(text.Length > 4000 ? text.Substring(0, 4000) + "..." : text)}");
                log.Flush();
            }
        }

        /// <summary>Whether a value is the path of a source file: Source.path, wherever a Source object is.</summary>
        static bool IsSourcePath(string parent, string key) => key == "path" && (parent == "source" || parent == "sources");

        string ToMacPaths(string json) => JsonStrings.RewriteValues(json, (parent, key, value) =>
            IsSourcePath(parent, key) && value.Length > 2 && (value[1] == ':' || value.StartsWith("\\\\", StringComparison.Ordinal))
                ? paths.ToMac(value)
                : null);

        /// <summary>
        /// Paths of macOS in a message as Windows has them: the project's files in their folders of
        /// Windows; other source files (headers of the SDK, generated sources) as copies in the mirror.
        /// The paths of libraries in module events stay macOS's.
        /// </summary>
        string ToWindowsPaths(string json, List<string> mirrored) => JsonStrings.RewriteValues(json, (parent, key, value) =>
        {
            if (!IsSourcePath(parent, key) || value.Length < 2 || value[0] != '/')
                return null;
            // dyld`start and the like: a frame with no source file, whose disassembly lldb-dap gives by reference
            if (value.IndexOf('`') >= 0)
                return map.ToWindows(value);
            string win = paths.ToWindows(value, true);
            if (win != null && map.ToWindows(value) == null)
                mirrored.Add(value);
            return win;
        });

        async Task ClientToServer(string json)
        {
            Log("-> " + json);
            Rpc.TopLevel(json, out string seq, out string command);
            var msg = Json.Parse(json);
            if (msg.Str("type") == "request")
            {
                switch (command)
                {
                    case "initialize":
                    {
                        var args = msg.Obj("arguments") ?? new Dictionary<string, object>();
                        // Programs run in macOS, not in a terminal of Windows.
                        args["supportsRunInTerminalRequest"] = false;
                        args["supportsStartDebuggingRequest"] = false;
                        args["pathFormat"] = "path";
                        msg["arguments"] = args;
                        await Send(Json.Write(msg)).ConfigureAwait(false);
                        return;
                    }
                    case "launch":
                    case "attach":
                    {
                        string translated;
                        try
                        {
                            translated = await Task.Run(() => PrepareStart(msg, command)).ConfigureAwait(false);
                        }
                        catch (VMacException e)
                        {
                            await Respond(msg, false, e.Message).ConfigureAwait(false);
                            return;
                        }
                        await Send(translated).ConfigureAwait(false);
                        return;
                    }
                    case "disconnect":
                    case "terminate":
                    {
                        var args = msg.Obj("arguments");
                        bool end = command == "terminate" || args == null || args.Bool("terminateDebuggee", true);
                        // LLDB ends the process it has first; what the session started in a simulator or on a device
                        // is ended after, in the background: a stopped process takes no signal until LLDB lets it go.
                        await Send(ToMacPaths(json)).ConfigureAwait(false);
                        if (end)
                            _ = Task.Run(() => EndDebuggee());
                        return;
                    }
                    case "pause":
                        // lldb-dap reports the SIGSTOP of a pause as an exception; the stop it brings is reported as a pause.
                        pauseRequested = true;
                        break;
                }
            }
            await Send(ToMacPaths(json)).ConfigureAwait(false);
        }

        async Task Send(string json)
        {
            Log("=> " + json);
            await toServer.Write(json).ConfigureAwait(false);
        }

        async Task ServerToClient(string json)
        {
            Log("<- " + json);
            Rpc.TopLevel(json, out string seq, out string command);
            var mirrored = new List<string>();
            json = ToWindowsPaths(json, mirrored);
            if (mirrored.Count > 0)
                paths.FetchLater(mirrored);
            if (pauseRequested && command == null && json.Contains("\"stopped\""))
            {
                var stop = Json.Parse(json);
                var body = stop.Obj("body");
                if (stop.Str("event") == "stopped" && body != null)
                {
                    pauseRequested = false;
                    string why = (body.Str("description") ?? "") + " " + (body.Str("text") ?? "");
                    if (body.Str("reason") == "exception" && why.Contains("SIGSTOP"))
                    {
                        body["reason"] = "pause";
                        body.Remove("description");
                        body.Remove("text");
                        json = Json.Write(stop);
                    }
                }
            }
            if (json.Contains("\"type\":\"response\"") || json.Contains("\"type\": \"response\""))
            {
                var msg = Json.Parse(json);
                string requestSeq = msg.Get("request_seq")?.ToString();
                string original;
                lock (renamed)
                {
                    if (requestSeq != null && renamed.TryGetValue(requestSeq, out original))
                        renamed.Remove(requestSeq);
                    else
                        original = null;
                }
                if (original != null)
                {
                    msg["command"] = original;
                    json = Json.Write(msg);
                }
            }
            await toClient.Write(json).ConfigureAwait(false);
        }

        async Task Respond(Dictionary<string, object> request, bool success, string message)
        {
            var r = new Dictionary<string, object>
            {
                ["seq"] = Interlocked.Increment(ref outSeq),
                ["type"] = "response",
                ["request_seq"] = request.Get("seq"),
                ["command"] = request.Str("command"),
                ["success"] = success,
            };
            if (!success)
            {
                r["message"] = message;
                r["body"] = new Dictionary<string, object>
                {
                    ["error"] = new Dictionary<string, object> { ["id"] = 1, ["format"] = message, ["showUser"] = true },
                };
            }
            await toClient.Write(Json.Write(r)).ConfigureAwait(false);
        }

        /// <summary>Tells Visual Studio's debug console what happens: builds, starts and installs take a while.</summary>
        void Say(string text, string category = "console")
        {
            var e = new Dictionary<string, object>
            {
                ["seq"] = Interlocked.Increment(ref outSeq),
                ["type"] = "event",
                ["event"] = "output",
                ["body"] = new Dictionary<string, object> { ["category"] = category, ["output"] = text.EndsWith("\n") ? text : text + "\n" },
            };
            try
            {
                toClient.Write(Json.Write(e)).Wait();
            }
            catch (AggregateException)
            {
            }
        }

        // ------------------------------------------------------------------ starting the program

        /// <summary>Turns Visual Studio's launch or attach request into lldb-dap's, after what it needs first.</summary>
        string PrepareStart(Dictionary<string, object> msg, string command)
        {
            var a = msg.Obj("arguments") ?? new Dictionary<string, object>();
            Destination dest = Destination.Parse(a.Str("destination"));
            string seq = msg.Get("seq")?.ToString();
            var outArgs = new Dictionary<string, object>();
            // What Visual Studio and lldb-dap both know passes on.
            foreach (string k in new[] { "stopOnEntry", "initCommands", "preRunCommands", "postRunCommands", "stopCommands", "exitCommands",
                         "terminateCommands", "sourceMap", "debuggerRoot", "timeout", "__restart" })
                if (a.ContainsKey(k))
                    outArgs[k] = a[k];
            EnsureDeveloperMode();

            if (command == "attach")
            {
                if (dest.Kind == Destination.Kinds.Device)
                    throw new VMacException("Attaching to a process on a device needs its process ID and the app's project: start it from Visual Studio instead.");
                if (a.Get("pid") != null)
                    outArgs["pid"] = a.Long("pid");
                if (a.Str("processName") is string name)
                {
                    outArgs["program"] = name;
                    outArgs["waitFor"] = a.Bool("waitFor");
                }
                if (dest.Kind == Destination.Kinds.Simulator)
                {
                    simulator = Devices.FindSimulator(bridge, developerDir, dest.Id);
                    outArgs["initCommands"] = new[] { "platform select ios-simulator", "platform connect " + simulator.Id };
                }
                return Request(msg, "attach", outArgs, null);
            }

            string projectPath = a.Str("project") ?? throw new VMacException("The launch has no project.");
            MacProject project = MacProject.Find(projectPath);
            // xcodebuild takes a simulator by its identifier alone, as the build had it
            if (dest.Kind == Destination.Kinds.Simulator)
            {
                simulator = Devices.FindSimulator(bridge, developerDir, dest.Id);
                dest = simulator.Destination;
            }
            Say($"Bringing {project.Name} up to date in macOS");
            // The same copy as the build's: its sync root and the files it leaves out
            var excludes = a.List("syncExclude").Select(o => o?.ToString()).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            project.Sync(bridge, env.Home, a.Str("syncRoot"), s => Say(s), excludes.Count > 0 ? excludes : null);
            map.Add(project.Mirror);
            var request = new BuildRequest
            {
                Project = project,
                Scheme = a.Str("scheme"),
                Configuration = a.Str("configuration") ?? "Debug",
                Destination = dest,
                Xcode = a.Str("xcode"),
            };
            if (string.IsNullOrEmpty(request.Scheme) && project.Kind != MacProjectKind.SwiftPackage)
                request.Scheme = Schemes.First(bridge, project, developerDir);
            Say($"Finding what {request.Scheme ?? project.Name} built");
            BuiltProduct product = Products.Find(bridge, request, developerDir, env.Home);
            var args = a.List("args").Select(o => o?.ToString() ?? "").ToArray();
            var environment = (a.Obj("env") ?? new Dictionary<string, object>()).Select(kv => kv.Key + "=" + kv.Value).ToArray();
            string cwd = a.Str("cwd");
            string macCwd = string.IsNullOrEmpty(cwd) ? null : paths.ToMac(cwd);

            switch (dest.Kind)
            {
                case Destination.Kinds.Mac:
                {
                    if (!product.IsApp && product.Platform != "macosx" && product.Platform != null)
                        throw new VMacException($"{product.Name} is built for {product.Platform}, not for this Mac.");
                    outArgs["program"] = product.MacExecutable;
                    outArgs["args"] = args;
                    outArgs["env"] = environment;
                    outArgs["cwd"] = macCwd ?? (product.IsApp ? env.Home : project.MacFolder);
                    Say($"Starting {product.Name} in macOS");
                    return Request(msg, "launch", outArgs, seq);
                }
                case Destination.Kinds.Simulator:
                {
                    if (!product.IsForSimulator || product.MacBundle == null)
                        throw new VMacException($"{product.Name} is no app built for a simulator. Build it for the simulator first.");
                    Devices.Boot(bridge, developerDir, simulator, s => Say(s));
                    Say($"Installing {product.Name} in the simulated {simulator.Name}");
                    bridge.MustRun("Installing the app in the Simulator",
                        MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "simctl", "install", simulator.Id, product.MacBundle), 900000);
                    bundleId = product.BundleId;
                    string outFile = $"/tmp/vmac-m-{simulator.Id}-{bundleId}.out";
                    string errFile = $"/tmp/vmac-m-{simulator.Id}-{bundleId}.err";
                    var launch = MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "simctl", "launch", "--wait-for-debugger",
                        "--terminate-running-process", "--stdout=" + outFile, "--stderr=" + errFile, simulator.Id, bundleId);
                    launch.Argv.AddRange(args);
                    foreach (var kv in (a.Obj("env") ?? new Dictionary<string, object>()))
                        launch.Env["SIMCTL_CHILD_" + kv.Key] = kv.Value?.ToString() ?? "";
                    Say($"Starting {product.Name} in the simulated {simulator.Name}");
                    string started = bridge.MustRun("Starting the app in the Simulator", launch, 300000);
                    Match m = Regex.Match(started, @":\s*(\d+)\s*$", RegexOptions.Multiline);
                    if (!m.Success)
                        throw new VMacException("The Simulator did not say which process it started: " + started.Trim());
                    remotePid = int.Parse(m.Groups[1].Value);
                    Follow(outFile, "stdout");
                    Follow(errFile, "stderr");
                    outArgs["pid"] = remotePid;
                    outArgs["initCommands"] = new[] { "platform select ios-simulator", "platform connect " + simulator.Id };
                    return Request(msg, "attach", outArgs, seq);
                }
                case Destination.Kinds.Device:
                {
                    if (!product.IsForDevice || product.MacBundle == null)
                        throw new VMacException($"{product.Name} is no app built for a device. Build it for the device first.");
                    deviceId = dest.Id;
                    bundleId = product.BundleId;
                    Say($"Installing {product.Name} on the device");
                    bridge.MustRun("Installing the app on the device", MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "devicectl", "device",
                        "install", "app", "--device", deviceId, product.MacBundle), 1800000);
                    Say($"Starting {product.Name} on the device");
                    string script = $"f=$(mktemp -t vmac-launch); DEVELOPER_DIR={QgaClient.ShellQuote(developerDir)} xcrun devicectl device process launch " +
                                    $"--device {QgaClient.ShellQuote(deviceId)} --start-stopped --terminate-existing --quiet --json-output \"$f\" " +
                                    $"{QgaClient.ShellQuote(bundleId)} {string.Join(" ", args.Select(QgaClient.ShellQuote))} >/dev/null && cat \"$f\"; r=$?; rm -f \"$f\"; exit $r";
                    var launch = MacBridge.Shell(script);
                    foreach (var kv in (a.Obj("env") ?? new Dictionary<string, object>()))
                        launch.Env["DEVICECTL_CHILD_" + kv.Key] = kv.Value?.ToString() ?? "";
                    string json = bridge.MustRun("Starting the app on the device", launch, 600000);
                    var result = Json.Parse(json.Substring(Math.Max(0, json.IndexOf('{'))));
                    long pid = result.Obj("result")?.Obj("process")?.Long("processIdentifier") ?? 0;
                    if (pid <= 0)
                        throw new VMacException("The device did not say which process it started.");
                    remotePid = (int)pid;
                    outArgs["attachCommands"] = new[] { "device select " + deviceId, "device process attach -p " + pid };
                    outArgs["program"] = product.MacExecutable;
                    return Request(msg, "attach", outArgs, seq);
                }
                default:
                    throw new VMacException("A program runs on this Mac, in a simulator or on a device: \"generic\" names none of them.");
            }
        }

        string Request(Dictionary<string, object> original, string command, Dictionary<string, object> args, string seq)
        {
            string originalCommand = original.Str("command");
            if (seq != null && originalCommand != command)
            {
                lock (renamed)
                    renamed[seq] = originalCommand;
            }
            var r = new Dictionary<string, object>
            {
                ["seq"] = original.Get("seq"),
                ["type"] = "request",
                ["command"] = command,
                ["arguments"] = args,
            };
            return Json.Write(r);
        }

        /// <summary>Passes on what an app in the Simulator prints, from the files simctl writes it into.</summary>
        void Follow(string macFile, string category)
        {
            var tail = new RemoteCommand("/bin/sh", "-c", "touch \"$1\"; exec tail -n +1 -F \"$1\" 2>/dev/null", "sh", macFile);
            RemoteProcess p;
            try
            {
                p = bridge.Start(tail);
            }
            catch (VMacException e)
            {
                Log("following " + macFile + ": " + e.Message);
                return;
            }
            p.CloseInput();
            lock (helpers)
                helpers.Add(p);
            Task.Run(async () =>
            {
                var buf = new byte[16384];
                var decoder = Encoding.UTF8.GetDecoder();
                var chars = new char[16384 * 2];
                while (true)
                {
                    int n = await p.StandardOutput.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                    if (n <= 0)
                        break;
                    int c = decoder.GetChars(buf, 0, n, chars, 0);
                    if (c > 0)
                        Say(new string(chars, 0, c), category);
                }
            });
        }

        /// <summary>
        /// The debugger attaches only where macOS's developer mode lets it without a password: vMac-M
        /// turns it on once, through macOS's guest agent, and puts the user into the _developer group.
        /// </summary>
        void EnsureDeveloperMode()
        {
            if (env.DeveloperModeOn)
                return;
            Say("Turning on macOS's developer mode, so the debugger needs no password");
            using (var qga = new QgaClient(bridge.Vm, 60000))
            {
                qga.MustShell("/usr/sbin/DevToolsSecurity -enable >/dev/null 2>&1 || true\n" +
                              $"/usr/sbin/dseditgroup -o edit -a {QgaClient.ShellQuote(env.User)} -t user _developer\n",
                    "Turning on the developer mode");
            }
            env.DeveloperModeOn = true;
            MacEnvironment.Forget(bridge.Vm);
        }

        /// <summary>Ends what the session started in a simulator or on a device.</summary>
        void EndDebuggee()
        {
            try
            {
                if (simulator != null && bundleId != null)
                    bridge.Run(MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "simctl", "terminate", simulator.Id, bundleId), 60000);
                else if (deviceId != null && remotePid > 0)
                    bridge.Run(MacEnvironment.Tool(developerDir, "/usr/bin/xcrun", "devicectl", "device", "process", "terminate",
                        "--device", deviceId, "--pid", remotePid.ToString()), 60000);
            }
            catch (VMacException e)
            {
                Log("ending the app: " + e.Message);
            }
        }

        void EndSession()
        {
            lock (helpers)
            {
                foreach (RemoteProcess p in helpers)
                    p.Dispose();
                helpers.Clear();
            }
        }
    }
}
