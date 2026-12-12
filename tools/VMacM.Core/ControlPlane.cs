// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VMacM
{
    /// <summary>The control plane's settings: data\config\api.json.</summary>
    public sealed class ApiSettings
    {
        public bool Enabled { get; set; }
        /// <summary>The TCP port; 0: the pipe alone.</summary>
        public int Port { get; set; } = ControlPlane.DefaultPort;
        public string Address { get; set; } = "127.0.0.1";
        /// <summary>The token a request over TCP brings as "Authorization: Bearer TOKEN".</summary>
        public string Token { get; set; }
        /// <summary>The accounts, beside administrators, that may open the pipe: their SIDs.</summary>
        public List<string> PipeUsers { get; set; } = new List<string>();
        /// <summary>How many jobs run at once; more wait their turn.</summary>
        public int MaxJobs { get; set; } = 2;

        public static string File => Path.Combine(Paths.Config, "api.json");

        public static ApiSettings Load() => Json.Load<ApiSettings>(File);

        public void Save()
        {
            Directory.CreateDirectory(Paths.Config);
            Json.Save(File, this);
        }

        public static string NewToken()
        {
            var b = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(b);
            return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }
    }

    /// <summary>
    /// vMac-M's control plane: an HTTP API for programs that provision VMs, run jobs and read
    /// logs, such as build farms and the plugins of CI servers. It answers on a named pipe,
    /// which Windows lets administrators and the named accounts open, and on a TCP port for
    /// requests that bring the token. vMac-M's service hosts it, or "vmacmsrvctl api run".
    /// </summary>
    public sealed class ControlPlane : IDisposable
    {
        public const string PipeName = "vMac-M.api";
        public const int DefaultPort = 7310;

        /// <summary>A job or a build the control plane runs: its state, its log's file, and the handle that stops it.</summary>
        public sealed class Work
        {
            public string Id, Kind, Template, Label;
            /// <summary>queued, running, succeeded, failed, cancelled</summary>
            public string State = "queued";
            public string Error;
            public DateTime Created = DateTime.UtcNow;
            public DateTime? Started, Ended;
            public JobResult Result;
            public string Made;
            public string LogFile;
            /// <summary>The folders of Windows the job's artifacts go to, and its results while it runs.</summary>
            public string Out, Results;
            public CancellationTokenSource Cancel = new CancellationTokenSource();
            public readonly object Gate = new object();

            public bool Over => State == "succeeded" || State == "failed" || State == "cancelled";

            public Dictionary<string, object> ToJson()
            {
                var d = new Dictionary<string, object>
                {
                    ["id"] = Id, ["kind"] = Kind, ["template"] = Template, ["label"] = Label, ["state"] = State,
                    ["created"] = Stamp(Created), ["started"] = Started == null ? null : Stamp(Started.Value), ["ended"] = Ended == null ? null : Stamp(Ended.Value),
                };
                if (Error != null)
                    d["error"] = Error;
                if (Result != null)
                    d["result"] = Result.ToJson();
                if (Made != null)
                    d["made"] = Made;
                if (Out != null)
                    d["out"] = Out;
                if (Results != null)
                    d["results"] = Results;
                return d;
            }
        }

        /// <summary>How many jobs run at once: a limit that changes while jobs run and wait.</summary>
        sealed class Slots
        {
            readonly object gate = new object();
            int limit, used;

            public Slots(int limit) { this.limit = Math.Max(1, limit); }

            public int Limit
            {
                set
                {
                    lock (gate)
                    {
                        limit = Math.Max(1, value);
                        Monitor.PulseAll(gate);
                    }
                }
            }

            public void Wait(CancellationToken cancel)
            {
                using (cancel.Register(() =>
                {
                    lock (gate)
                        Monitor.PulseAll(gate);
                }))
                    lock (gate)
                    {
                        while (used >= limit)
                        {
                            cancel.ThrowIfCancellationRequested();
                            Monitor.Wait(gate, 1000);
                        }
                        cancel.ThrowIfCancellationRequested();
                        used++;
                    }
            }

            public void Release()
            {
                lock (gate)
                {
                    used--;
                    Monitor.PulseAll(gate);
                }
            }
        }

        volatile ApiSettings settings;
        HttpServer server;
        readonly Dictionary<string, Work> work = new Dictionary<string, Work>();
        readonly Slots slots;
        readonly Func<object> runners;
        int counter;

        static string Stamp(DateTime utc) => utc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        static string LogFolder => Path.Combine(Paths.Logs, "jobs");

        /// <summary>Where a job's artifacts and results go that names no folder for them: data\jobs\ID.</summary>
        public static string JobsFolder => Path.Combine(Paths.Data, "jobs");

        /// <summary>@runners gives the state of the runners where the same program hosts them.</summary>
        public ControlPlane(ApiSettings settings, Func<object> runners = null)
        {
            this.settings = settings;
            this.runners = runners;
            slots = new Slots(settings.MaxJobs);
            server = new HttpServer(Handle);
        }

        public void Start()
        {
            Directory.CreateDirectory(LogFolder);
            Listen();
        }

        /// <summary>
        /// Takes changed settings while jobs run: the token and the number of jobs at once
        /// right away, and the pipe and the port anew where their settings changed. Jobs and their
        /// logs stay; an answer that was being followed ends, and its client asks again.
        /// </summary>
        public void Update(ApiSettings next)
        {
            ApiSettings before = settings;
            Check(next, out IPAddress address);
            bool listens = before.Port != next.Port || !string.Equals(before.Address, next.Address, StringComparison.OrdinalIgnoreCase) ||
                           !(before.PipeUsers ?? new List<string>()).SequenceEqual(next.PipeUsers ?? new List<string>());
            if (!listens)
            {
                settings = next;
                slots.Limit = next.MaxJobs;
                return;
            }
            // The new port is taken first: where another program has it, the control plane stays as it was, old port and all.
            var fresh = new HttpServer(Handle);
            bool samePort = before.Port == next.Port && string.Equals(before.Address, next.Address, StringComparison.OrdinalIgnoreCase);
            try
            {
                if (next.Port > 0 && !samePort)
                    ListenTcp(fresh, address, next.Port);
            }
            catch
            {
                fresh.Dispose();
                throw;
            }
            HttpServer old = server;
            settings = next;
            slots.Limit = next.MaxJobs;
            server = fresh;
            old.Dispose();
            if (next.Port > 0 && samePort)
                ListenTcp(fresh, address, next.Port);
            fresh.ListenPipe(PipeName, Security(next));
            Log.Info($"control plane: listening on the pipe {PipeName}" + (next.Port > 0 ? $" and on {next.Address}:{next.Port}" : ""));
        }

        /// <summary>What must hold of the settings before anything listens.</summary>
        static void Check(ApiSettings s, out IPAddress address)
        {
            address = IPAddress.Loopback;
            if (s.Port <= 0)
                return;
            if (string.IsNullOrEmpty(s.Token))
                throw new VMacException("The control plane has no token for its port: \"vmacmsrvctl api enable\" makes one.");
            if (!IPAddress.TryParse(s.Address ?? "127.0.0.1", out address))
                throw new VMacException($"{s.Address} is no IP address for the control plane to listen on.");
        }

        static void ListenTcp(HttpServer on, IPAddress address, int port)
        {
            try
            {
                on.ListenTcp(address, port);
            }
            catch (System.Net.Sockets.SocketException e)
            {
                throw new VMacException($"The control plane cannot listen on {address}:{port}: {e.Message} \"vmacmsrvctl api enable --port N\" names another port.");
            }
        }

        static PipeSecurity Security(ApiSettings s)
        {
            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
            using (var self = WindowsIdentity.GetCurrent())
                security.AddAccessRule(new PipeAccessRule(self.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            foreach (string sid in s.PipeUsers ?? new List<string>())
            {
                try
                {
                    security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(sid), PipeAccessRights.ReadWrite, AccessControlType.Allow));
                }
                catch (ArgumentException)
                {
                    Log.Warn($"control plane: {sid} in api.json is no account's SID");
                }
            }
            return security;
        }

        /// <summary>The port first, which another program may hold, then the pipe: nothing answers where the settings are wrong.</summary>
        void Listen()
        {
            ApiSettings s = settings;
            Check(s, out IPAddress address);
            if (s.Port > 0)
                ListenTcp(server, address, s.Port);
            server.ListenPipe(PipeName, Security(s));
            Log.Info($"control plane: listening on the pipe {PipeName}" + (s.Port > 0 ? $" and on {s.Address}:{s.Port}" : ""));
        }

        public void Dispose()
        {
            List<Work> running;
            lock (work)
                running = work.Values.Where(w => !w.Over).ToList();
            foreach (Work w in running)
                w.Cancel.Cancel();
            // Jobs that run delete their VMs as they stop.
            var until = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < until && running.Any(w => !w.Over))
                Thread.Sleep(200);
            server.Dispose();
        }

        // ------------------------------------------------------------------ requests

        static bool Same(string a, string b)
        {
            // In the same time whatever the two share, so that the time tells nothing of the token.
            byte[] x = Encoding.UTF8.GetBytes(a ?? ""), y = Encoding.UTF8.GetBytes(b ?? "");
            int diff = x.Length ^ y.Length;
            for (int i = 0; i < x.Length && i < y.Length; i++)
                diff |= x[i] ^ y[i];
            return diff == 0;
        }

        HttpResponse Handle(HttpRequest r, CancellationToken stopping)
        {
            if (!r.ThroughPipe)
            {
                string auth = r.Header("Authorization") ?? "";
                if (!auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) || !Same(auth.Substring(7).Trim(), settings.Token))
                    throw new HttpError(401, "Send the control plane's token as \"Authorization: Bearer TOKEN\". \"vmacmsrvctl api token\" shows it.");
            }
            string[] p = r.Path.Trim('/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0 || p[0] != "v1")
                throw new HttpError(404, "The control plane's paths begin with /v1: /v1/info, /v1/vms, /v1/templates, /v1/jobs, /v1/builds, /v1/runners, /v1/log.");
            string resource = p.Length > 1 ? p[1] : "";
            string id = p.Length > 2 ? p[2] : null;
            string action = p.Length > 3 ? p[3] : null;
            switch (resource)
            {
                case "info" when r.Method == "GET":
                    return HttpResponse.Json(Info());
                case "vms":
                case "templates":
                    return Vms(r, resource == "templates", id, action, stopping);
                case "jobs":
                case "builds":
                    return Works(r, resource == "builds" ? "build" : "job", id, action, p.Length > 4 ? string.Join("/", p.Skip(4)) : null, stopping);
                case "runners" when r.Method == "GET":
                    return HttpResponse.Json(new Dictionary<string, object> { ["runners"] = runners?.Invoke() ?? RunnerHost.StatusFromFile() });
                case "log" when r.Method == "GET":
                    return Follow(Log.File, r, stopping, () => false);
            }
            throw new HttpError(r.Method == "GET" || r.Method == "POST" || r.Method == "DELETE" ? 404 : 405, $"The control plane has no {r.Method} {r.Path}.");
        }

        static Dictionary<string, object> Info()
        {
            var memory = Native.Memory();
            List<Vm> vms = Vm.All(true);
            return new Dictionary<string, object>
            {
                ["version"] = typeof(ControlPlane).Assembly.GetName().Version.ToString(),
                ["dataFolder"] = Paths.Data,
                ["freeBytes"] = Native.FreeSpace(Paths.Data),
                ["processors"] = Environment.ProcessorCount,
                ["memoryBytes"] = (long)memory.TotalPhys,
                ["memoryAvailableBytes"] = (long)memory.AvailPhys,
                ["vms"] = vms.Count(v => v.Settings.Job == null),
                ["running"] = vms.Count(v => v.IsRunning),
                ["templates"] = Vm.Templates().Count,
                ["jobVms"] = vms.Count(v => v.Settings.Job?.Kind == "job"),
                ["standbyVms"] = vms.Count(v => v.Settings.Job?.Kind == "standby"),
                ["toolsForMacos"] = GuestTools.BundledVersion,
            };
        }

        public static Dictionary<string, object> VmJson(Vm vm)
        {
            var d = new Dictionary<string, object>
            {
                ["name"] = vm.Name, ["displayName"] = vm.DisplayName, ["state"] = VmControl.RunState(vm), ["template"] = vm.IsTemplate,
                ["group"] = vm.Settings.Group, ["description"] = vm.Settings.Description, ["cpus"] = vm.Cpus, ["memoryMB"] = vm.MemoryMiB,
                ["folder"] = vm.Dir, ["created"] = vm.Settings.Created, ["createdFrom"] = vm.Settings.CreatedFrom, ["ready"] = vm.IsTemplate || vm.IsReady,
            };
            if (vm.Settings.Job is JobMark j)
                d["job"] = new Dictionary<string, object>
                {
                    ["kind"] = j.Kind, ["template"] = j.Source, ["user"] = j.User, ["simulators"] = j.Simulators.ToArray(), ["readySince"] = Standby.ReadySince(j),
                };
            return d;
        }

        static Vm Named(string name, bool template)
        {
            Vm vm = template ? Vm.Find(name, true) : Vm.Find(name) ?? Vm.Find(name, true);
            return vm ?? throw new HttpError(404, $"There is no {(template ? "template" : "VM")} named {name}.");
        }

        HttpResponse Vms(HttpRequest r, bool templates, string name, string action, CancellationToken stopping)
        {
            if (name == null)
            {
                if (r.Method == "GET")
                {
                    IEnumerable<Vm> list = templates ? Vm.Templates() : Vm.All(true);
                    if (!templates && !r.Flag("jobs"))
                        list = list.Where(v => v.Settings.Job == null);
                    return HttpResponse.Json(new Dictionary<string, object> { [templates ? "templates" : "vms"] = list.Select(VmJson).ToArray() });
                }
                if (r.Method == "POST" && !templates)
                {
                    // A new VM: a clone of a template or of a VM that is shut down.
                    Dictionary<string, object> b = r.Json();
                    string from = b.Str("from") ?? throw new HttpError(400, "Name what to clone: {\"from\": \"TEMPLATE\", \"name\": \"NEW\"}.");
                    string wanted = b.Str("name") ?? throw new HttpError(400, "Name the new VM: {\"from\": \"TEMPLATE\", \"name\": \"NEW\"}.");
                    if (!Vm.ValidName(wanted))
                        throw new HttpError(400, "A VM's name has up to 30 letters (A to Z), digits and hyphens.");
                    if (Vm.Find(wanted) != null || Vm.Find(wanted, true) != null)
                        throw new HttpError(409, $"There is a VM or template named {wanted} already.");
                    Vm source = Jobs.Source(from);
                    Vm made = b.Bool("linked", true) ? Clones.LinkedCloneInTurn(source, wanted, 180) : Clones.Clone(source, wanted, false);
                    var set = new List<string>();
                    if (b.Long("cpus") > 0)
                        set.AddRange(new[] { "--cpus", Math.Min(b.Long("cpus"), Environment.ProcessorCount).ToString(CultureInfo.InvariantCulture) });
                    if (b.Long("memoryMB") > 0)
                        set.AddRange(new[] { "--memory", b.Long("memoryMB").ToString(CultureInfo.InvariantCulture) + "M" });
                    if (set.Count > 0)
                        VmControl.Set(made, set.ToArray());
                    if (b.Bool("template"))
                        made = Clones.ConvertToTemplate(made);
                    return HttpResponse.Json(VmJson(made), 201);
                }
                throw new HttpError(405, $"{r.Path} takes GET{(templates ? "" : " and POST")}.");
            }
            Vm vm = Named(name, templates);
            if (action == null)
            {
                if (r.Method == "GET")
                    return HttpResponse.Json(VmJson(vm));
                if (r.Method == "DELETE")
                {
                    if (vm.IsRunning)
                    {
                        if (!r.Flag("force"))
                            throw new HttpError(409, $"{vm.Name} runs. Stop it first, or add ?force=1 to turn it off and delete it.");
                        VmControl.Stop(vm, true);
                    }
                    Jobs.Destroy(vm);
                    return HttpResponse.Json(new Dictionary<string, object> { ["deleted"] = vm.Name });
                }
                throw new HttpError(405, $"{r.Path} takes GET and DELETE.");
            }
            if (action == "log" && r.Method == "GET")
            {
                string file = Path.Combine(vm.Dir, "logs", r.Query.TryGetValue("of", out string of) && of == "serial" ? "serial.log" : "qemu.log");
                return Follow(file, r, stopping, () => !vm.IsRunning);
            }
            if (r.Method != "POST")
                throw new HttpError(405, $"{r.Path} takes POST.");
            Dictionary<string, object> body = r.Json();
            switch (action)
            {
                case "start":
                    if (vm.IsTemplate)
                        throw new HttpError(409, $"{vm.Name} is a template: clone it (POST /v1/vms), or run a job from it (POST /v1/jobs).");
                    // The control plane's host has no desktop to show a window on.
                    Launcher.Start(vm, "headless", Jobs.InSession0);
                    if (body.Bool("wait"))
                        GuestRun.WaitForMacos(vm, (int)body.Long("timeout", 600), stopping);
                    break;
                case "stop":
                    VmControl.Stop(vm, body.Bool("kill"), (int)body.Long("timeout", 300));
                    break;
                case "restart":
                    VmControl.Restart(vm);
                    break;
                case "pause":
                    VmControl.Pause(vm);
                    break;
                case "resume":
                    VmControl.Resume(vm);
                    try
                    {
                        // Its clock stood still while it was paused. A macOS that has not started yet sets its own.
                        GuestRun.SetClock(vm);
                    }
                    catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
                    {
                        Log.Warn($"{vm.Name}: its clock was not set after the pause: {e.Message}");
                    }
                    break;
                case "exec":
                    return Exec(vm, body);
                default:
                    throw new HttpError(404, $"A VM takes start, stop, restart, pause, resume and exec, not {action}.");
            }
            vm.Reload();
            return HttpResponse.Json(VmJson(vm));
        }

        static Dictionary<string, string> Variables(Dictionary<string, object> body)
        {
            var env = new Dictionary<string, string>();
            if (body.Obj("env") is Dictionary<string, object> given)
                foreach (var pair in given)
                    env[pair.Key] = Convert.ToString(pair.Value, CultureInfo.InvariantCulture) ?? "";
            return env;
        }

        static List<string> Words(Dictionary<string, object> body, string key) =>
            (body.List(key) ?? new List<object>()).Select(x => Convert.ToString(x, CultureInfo.InvariantCulture)).ToList();

        /// <summary>Runs a command in a VM; the answer is a line of JSON for each piece it prints, and one for its end.</summary>
        static HttpResponse Exec(Vm vm, Dictionary<string, object> body)
        {
            if (!vm.IsRunning)
                throw new HttpError(409, $"{vm.Name} is not running.");
            var c = new GuestCommand { User = body.Str("user"), Cwd = body.Str("cwd"), Env = Variables(body) };
            List<string> command = Words(body, "command");
            if (body.Str("script") is string script)
                c.Argv.AddRange(new[] { "/bin/sh", "-c", script.Replace("\r\n", "\n") });
            else if (command.Count == 1)
                c.Argv.AddRange(new[] { "/bin/sh", "-c", command[0] });
            else if (command.Count > 1)
            {
                if (!command[0].StartsWith("/", StringComparison.Ordinal))
                    c.Argv.Add("/usr/bin/env");
                c.Argv.AddRange(command);
            }
            else
                throw new HttpError(400, "Give the command: {\"command\": [\"xcodebuild\", \"-version\"]} or {\"script\": \"...\"}.");
            int timeout = (int)body.Long("timeout", 3600);
            return new HttpResponse
            {
                ContentType = "application/x-ndjson; charset=utf-8",
                Stream = (send, cancel) =>
                {
                    void Line(Dictionary<string, object> d)
                    {
                        byte[] b = Encoding.UTF8.GetBytes(Json.Write(d) + "\n");
                        send(b, b.Length);
                    }
                    // A character of several bytes may come in two pieces: each stream keeps its own decoder.
                    Decoder outDecoder = Encoding.UTF8.GetDecoder(), errDecoder = Encoding.UTF8.GetDecoder();
                    Action<byte[], int> Piece(string name, Decoder decoder) => (b, n) =>
                    {
                        var chars = new char[decoder.GetCharCount(b, 0, n)];
                        int got = decoder.GetChars(b, 0, n, chars, 0);
                        if (got > 0)
                            Line(new Dictionary<string, object> { [name] = new string(chars, 0, got) });
                    };
                    try
                    {
                        GuestResult result = GuestRun.Run(vm, c, timeout, cancel, Piece("stdout", outDecoder), Piece("stderr", errDecoder));
                        Line(new Dictionary<string, object> { ["exitCode"] = result.TimedOut ? 124 : result.ExitCode, ["timedOut"] = result.TimedOut });
                    }
                    catch (VMacException e)
                    {
                        Line(new Dictionary<string, object> { ["error"] = e.Message });
                    }
                    catch (OperationCanceledException)
                    {
                        Line(new Dictionary<string, object> { ["error"] = "The control plane stopped." });
                    }
                },
            };
        }

        /// <summary>
        /// A text file as the answer: its last lines (?lines=N, 200 where not given; 0 for all),
        /// and with ?follow=1 what it gets from then on, until @over says nothing more comes or
        /// the client leaves.
        /// </summary>
        static HttpResponse Follow(string file, HttpRequest r, CancellationToken stopping, Func<bool> over)
        {
            if (!File.Exists(file))
                throw new HttpError(404, "There is no such log yet.");
            int lines = r.Query.TryGetValue("lines", out string l) && int.TryParse(l, out int n) ? Math.Max(0, n) : 200;
            bool follow = r.Flag("follow");
            return new HttpResponse
            {
                ContentType = "text/plain; charset=utf-8",
                Stream = (send, cancel) =>
                {
                    using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (lines > 0)
                            f.Position = TailStart(f, lines);
                        var buffer = new byte[64 * 1024];
                        bool last = false;
                        while (true)
                        {
                            int got = f.Read(buffer, 0, buffer.Length);
                            if (got > 0)
                            {
                                send(buffer, got);
                                continue;
                            }
                            if (!follow || last)
                                break;
                            // One more read after the end is said, for what was written just before it.
                            last = over() || cancel.IsCancellationRequested || stopping.IsCancellationRequested;
                            if (!last)
                                cancel.WaitHandle.WaitOne(300);
                        }
                    }
                },
            };
        }

        /// <summary>Where the last @lines lines of a file begin.</summary>
        static long TailStart(FileStream f, int lines)
        {
            long pos = f.Length;
            var buffer = new byte[64 * 1024];
            int found = 0;
            while (pos > 0)
            {
                int take = (int)Math.Min(buffer.Length, pos);
                pos -= take;
                f.Position = pos;
                int got = f.Read(buffer, 0, take);
                for (int i = got - 1; i >= 0; i--)
                {
                    if (buffer[i] != '\n' || pos + i == f.Length - 1)
                        continue;
                    if (++found >= lines)
                        return pos + i + 1;
                }
            }
            return 0;
        }

        // ------------------------------------------------------------------ jobs and builds

        /// <summary>
        /// A job's artifacts or results: the list of the files with no path after it, else one
        /// file's bytes. Programs on other computers take a job's files this way.
        /// </summary>
        static HttpResponse Files(string folder, string what, string path)
        {
            if (folder == null || !Directory.Exists(folder))
            {
                if (string.IsNullOrEmpty(path))
                    return HttpResponse.Json(new Dictionary<string, object> { ["folder"] = folder, ["files"] = new object[0] });
                throw new HttpError(404, $"The job has no {what} yet.");
            }
            string root = Path.GetFullPath(folder).TrimEnd('\\');
            if (string.IsNullOrEmpty(path))
            {
                var files = new List<object>();
                foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    var info = new FileInfo(file);
                    files.Add(new Dictionary<string, object>
                    {
                        ["path"] = file.Substring(root.Length + 1).Replace('\\', '/'), ["bytes"] = info.Length, ["modified"] = Stamp(info.LastWriteTimeUtc),
                    });
                }
                return HttpResponse.Json(new Dictionary<string, object> { ["folder"] = root, ["files"] = files.ToArray() });
            }
            // The path stays inside the folder: no step up, no drive, no other root.
            string full;
            try
            {
                full = Path.GetFullPath(Path.Combine(root, path.Replace('/', '\\')));
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
                throw new HttpError(400, $"{path} is no path of a file.");
            }
            if (!full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
                throw new HttpError(400, $"{path} leads out of the job's {what}.");
            if (!File.Exists(full))
                throw new HttpError(404, $"The job's {what} hold no file {path}.");
            return new HttpResponse
            {
                ContentType = "application/octet-stream",
                Stream = (send, cancel) =>
                {
                    using (var f = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        var buffer = new byte[256 * 1024];
                        int got;
                        while (!cancel.IsCancellationRequested && (got = f.Read(buffer, 0, buffer.Length)) > 0)
                            send(buffer, got);
                    }
                },
            };
        }

        /// <summary>A folder of this PC that a request names: a whole path, since the control plane's own folder means nothing to its clients.</summary>
        static string Whole(string path, string key)
        {
            if (path == null)
                return null;
            bool whole;
            try
            {
                whole = Path.IsPathRooted(path) && (path.Length > 2 && path[1] == ':' && (path[2] == '\\' || path[2] == '/') || path.StartsWith(@"\\", StringComparison.Ordinal));
            }
            catch (ArgumentException)
            {
                whole = false;
            }
            if (!whole)
                throw new HttpError(400, $"\"{key}\" takes a whole path of this PC, such as C:\\ci\\out.");
            return Path.GetFullPath(path);
        }

        HttpResponse Works(HttpRequest r, string kind, string id, string action, string rest, CancellationToken stopping)
        {
            if (id == null)
            {
                if (r.Method == "GET")
                {
                    List<Work> list;
                    lock (work)
                        list = work.Values.Where(w => w.Kind == kind).OrderByDescending(w => w.Created).ToList();
                    return HttpResponse.Json(new Dictionary<string, object> { [kind + "s"] = list.Select(w => w.ToJson()).ToArray() });
                }
                if (r.Method == "POST")
                    return HttpResponse.Json((kind == "job" ? StartJob(r.Json()) : StartBuild(r.Json())).ToJson(), 202);
                throw new HttpError(405, $"{r.Path} takes GET and POST.");
            }
            Work w;
            lock (work)
                if (!work.TryGetValue(id, out w) || w.Kind != kind)
                    throw new HttpError(404, $"There is no {kind} {id}.");
            if (action == "log" && r.Method == "GET")
                return Follow(w.LogFile, r, stopping, () => w.Over);
            if ((action == "artifacts" || action == "results") && kind == "job" && r.Method == "GET")
                return Files(action == "artifacts" ? w.Out : w.Results, action, rest);
            if (action != null)
                throw new HttpError(404, kind == "job"
                    ? $"A job has a log, artifacts and results: /v1/jobs/{id}/log, /v1/jobs/{id}/artifacts, /v1/jobs/{id}/results."
                    : $"A build has a log: /v1/builds/{id}/log.");
            if (r.Method == "GET")
                return HttpResponse.Json(w.ToJson());
            if (r.Method == "DELETE")
            {
                w.Cancel.Cancel();
                return HttpResponse.Json(w.ToJson(), 202);
            }
            throw new HttpError(405, $"{r.Path} takes GET and DELETE.");
        }

        Work NewWork(string kind, string template, string label)
        {
            var w = new Work
            {
                Kind = kind, Template = template, Label = label,
                Id = (kind == "job" ? "j" : "b") + DateTime.UtcNow.ToString("yyMMddHHmmss", CultureInfo.InvariantCulture) + "-" +
                     Interlocked.Increment(ref counter).ToString(CultureInfo.InvariantCulture),
            };
            w.LogFile = Path.Combine(LogFolder, w.Id + ".log");
            File.WriteAllText(w.LogFile, "");
            lock (work)
            {
                work[w.Id] = w;
                // The record of work that ended long ago goes; its log stays in the logs folder.
                foreach (Work old in work.Values.Where(x => x.Over).OrderByDescending(x => x.Created).Skip(200).ToList())
                    work.Remove(old.Id);
            }
            return w;
        }

        /// <summary>Runs the work in its turn, with what it prints and says in its log.</summary>
        void Run(Work w, Func<Action<string>, Action<byte[], int>, CancellationToken, int> body)
        {
            Task.Run(() =>
            {
                var log = new FileStream(w.LogFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                bool logFails = false;
                void Bytes(byte[] b, int n)
                {
                    lock (w.Gate)
                    {
                        try
                        {
                            log.Write(b, 0, n);
                            log.Flush();
                        }
                        catch (Exception e) when (e is IOException || e is ObjectDisposedException)
                        {
                            // A full disk, for one: the work goes on and ends with its own result; vMac-M's log says once what is missing.
                            if (!logFails)
                                Log.Warn($"control plane: the log of {w.Kind} {w.Id} cannot be written: {e.Message}");
                            logFails = true;
                        }
                    }
                }
                void Say(string text)
                {
                    byte[] b = Encoding.UTF8.GetBytes("# " + text + "\n");
                    Bytes(b, b.Length);
                }
                try
                {
                    try
                    {
                        slots.Wait(w.Cancel.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        w.State = "cancelled";
                        return;
                    }
                    try
                    {
                        w.Started = DateTime.UtcNow;
                        w.State = "running";
                        int code = body(Say, Bytes, w.Cancel.Token);
                        // The log's last line first: whoever follows the log reads it before the state says the work is over.
                        Say($"ended with {code}");
                        w.State = code == 0 ? "succeeded" : "failed";
                    }
                    catch (OperationCanceledException)
                    {
                        Say("stopped");
                        w.State = "cancelled";
                    }
                    catch (VMacException e)
                    {
                        w.Error = e.Message;
                        Say(e.Message);
                        w.State = "failed";
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        Log.Error($"control plane: {w.Kind} {w.Id}", e);
                        w.Error = e.Message;
                        Say(e.Message);
                        w.State = "failed";
                    }
                    finally
                    {
                        slots.Release();
                    }
                }
                finally
                {
                    w.Ended = DateTime.UtcNow;
                    log.Dispose();
                }
            });
        }

        Work StartJob(Dictionary<string, object> b)
        {
            var o = new JobOptions
            {
                Source = b.Str("template") ?? throw new HttpError(400, "Name the template: {\"template\": \"NAME\", \"script\": \"...\"}."),
                Label = b.Str("label"),
                ScriptText = b.Str("script"),
                User = b.Str("user"),
                Cwd = b.Str("cwd"),
                Out = Whole(b.Str("out"), "out"),
                Results = b.Get("results") is string results ? Whole(results, "results") : null,
                TimeoutSeconds = (int)b.Long("timeout", 3600),
                BootTimeoutSeconds = (int)b.Long("bootTimeout", 600),
                Cpus = (int)b.Long("cpus"),
                MemoryMiB = (int)b.Long("memoryMB"),
                Keep = b.Str("keep") ?? "never",
                Standby = b.Bool("standby"),
                Env = Variables(b),
            };
            o.Command.AddRange(Words(b, "command"));
            o.Artifacts.AddRange(Words(b, "artifacts"));
            if (o.ScriptText == null && o.Command.Count == 0)
                throw new HttpError(400, "Give the job a \"script\" (its text) or a \"command\" (a list of words).");
            if (o.ScriptText != null && o.Command.Count > 0)
                throw new HttpError(400, "Give the job a \"script\" or a \"command\", not both.");
            foreach (object copy in b.List("copy") ?? new List<object>())
            {
                if (copy is Dictionary<string, object> c && c.Str("from") != null)
                    o.Copies.Add(new KeyValuePair<string, string>(Whole(c.Str("from"), "from"), c.Str("to")));
                else
                    throw new HttpError(400, "\"copy\" lists objects: {\"from\": \"C:\\\\path\", \"to\": \"folder/in/macOS\"}.");
            }
            if (b.Obj("signing") is Dictionary<string, object> s)
            {
                o.Signing = new SigningOptions();
                foreach (object cert in s.List("certificates") ?? new List<object>())
                {
                    var c = cert as Dictionary<string, object> ?? throw new HttpError(400, "\"certificates\" lists objects: {\"p12\": \"BASE64\", \"password\": \"...\"}.");
                    try
                    {
                        o.Signing.GivenCertificates.Add(new SigningOptions.Certificate
                        {
                            Data = Convert.FromBase64String(c.Str("p12") ?? ""), Password = c.Str("password") ?? "", From = "a certificate of the request",
                        });
                    }
                    catch (FormatException)
                    {
                        throw new HttpError(400, "A certificate's \"p12\" is the .p12 file in Base64.");
                    }
                }
                foreach (object profile in s.List("profiles") ?? new List<object>())
                {
                    try
                    {
                        o.Signing.GivenProfiles.Add(new SigningOptions.Profile { Data = Convert.FromBase64String(Convert.ToString(profile) ?? ""), From = "a profile of the request" });
                    }
                    catch (FormatException)
                    {
                        throw new HttpError(400, "\"profiles\" lists provisioning profiles in Base64.");
                    }
                }
            }
            if (o.Keep != "never" && o.Keep != "failed" && o.Keep != "always")
                throw new HttpError(400, "\"keep\" takes never, failed or always.");
            Vm source = Jobs.Source(o.Source);
            Work w = NewWork("job", source.Name, o.Label);
            // A job that names no folders keeps its files in one of its own, where the artifacts and results requests find them.
            string own = Path.Combine(JobsFolder, w.Id);
            if (o.Out == null)
                o.Out = Path.Combine(own, "artifacts");
            if (o.Results == null && b.Get("results") is bool live && live)
                o.Results = Path.Combine(own, "results");
            w.Out = o.Artifacts.Count > 0 ? o.Out : null;
            w.Results = o.Results;
            Run(w, (say, bytes, cancel) =>
            {
                o.Status = say;
                o.Output = bytes;
                o.Errors = bytes;
                w.Result = Jobs.Run(o, cancel);
                return w.Result.ExitCode;
            });
            return w;
        }

        Work StartBuild(Dictionary<string, object> b)
        {
            string file = b.Str("file");
            if (b.Str("vmacfile") is string text)
            {
                // The vmacfile's text itself: kept beside the logs, where paths in it start from.
                file = Path.Combine(LogFolder, "vmacfile-" + Guid.NewGuid().ToString("n").Substring(0, 8) + ".yaml");
                File.WriteAllText(file, text);
            }
            if (file == null)
                throw new HttpError(400, "Give the vmacfile: {\"file\": \"C:\\\\path\\\\vmacfile.yaml\"}, or its text as \"vmacfile\".");
            Vmacfile f = Vmacfile.Load(file);
            var o = new BuildOptions { Fresh = b.Bool("fresh"), Replace = b.Bool("replace"), Env = Variables(b) };
            if (b.Get("template") != null)
                o.Template = b.Bool("template");
            Work w = NewWork("build", f.Name, b.Str("label"));
            Run(w, (say, bytes, cancel) =>
            {
                o.Status = say;
                o.Output = bytes;
                Vm made = Provisioner.Build(f, o, cancel);
                w.Made = made.Name;
                return 0;
            });
            return w;
        }
    }
}
