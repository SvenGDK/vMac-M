// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VMacM
{
    /// <summary>
    /// A runner of vMac-M's for GitHub Actions: it watches a repository's queue and gives each job
    /// that waits for its labels a runner of its own. In the mode "ephemeral" that runner lives in
    /// a new clone of a template, registered for that one job, and the clone goes with the job. In
    /// the mode "persistent" one VM holds a runner a person registered; vMac-M starts or resumes
    /// the VM when jobs wait, and pauses or stops it when none are left.
    /// </summary>
    public sealed class RunnerConfig
    {
        public string Name { get; set; }
        /// <summary>github</summary>
        public string Kind { get; set; } = "github";
        /// <summary>The repositories whose queues it watches, as OWNER/REPO.</summary>
        public List<string> Repositories { get; set; } = new List<string>();
        /// <summary>Set for runners of an organization: they register there, and take jobs of the repositories listed.</summary>
        public string Organization { get; set; }
        /// <summary>GitHub's API; another address for GitHub Enterprise Server (https://HOST/api/v3).</summary>
        public string ApiUrl { get; set; } = "https://api.github.com";
        /// <summary>The token, encrypted by Windows for this PC.</summary>
        public string Token { get; set; }
        public string Mode { get; set; } = "ephemeral";
        public string Template { get; set; }
        /// <summary>persistent: the VM with the runner.</summary>
        public string Vm { get; set; }
        public List<string> Labels { get; set; } = new List<string> { "self-hosted", "macOS", "ARM64", "vmac-m" };
        /// <summary>How many job VMs run at once.</summary>
        public int Max { get; set; } = 1;
        public string User { get; set; }
        public int Cpus { get; set; }
        public int MemoryMB { get; set; }
        /// <summary>How many VMs stand by, started and paused, for the next jobs.</summary>
        public int Standby { get; set; }
        public int PollSeconds { get; set; } = 20;
        /// <summary>ephemeral: seconds a runner waits for a job before its VM goes. persistent: seconds without jobs before the VM rests.</summary>
        public int IdleSeconds { get; set; } = 300;
        /// <summary>persistent: pause (the VM keeps its memory and runs on within a second) or stop.</summary>
        public string Idle { get; set; } = "pause";
        public int RunnerGroup { get; set; } = 1;
        /// <summary>The runner's folder in macOS, from the user's home.</summary>
        public string RunnerFolder { get; set; } = RunnerSoftware.GitHubFolder;
        public bool Enabled { get; set; } = true;

        public static string File => Path.Combine(Paths.Config, "runners.json");

        public sealed class Store
        {
            public List<RunnerConfig> Runners { get; set; } = new List<RunnerConfig>();
        }

        public static List<RunnerConfig> Load() => Json.Load<Store>(File).Runners ?? new List<RunnerConfig>();

        public static void Save(List<RunnerConfig> runners)
        {
            Directory.CreateDirectory(Paths.Config);
            Json.Save(File, new Store { Runners = runners });
        }

        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("vMac-M runner token");

        /// <summary>The token as the file keeps it: encrypted for this PC, so that the service and the person's terminal both read it, and a copy of the file elsewhere does not.</summary>
        public static string Protect(string token) =>
            Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.LocalMachine));

        public string ReadToken()
        {
            if (string.IsNullOrEmpty(Token))
                throw new VMacException($"The runner {Name} has no token. \"vmacmsrvctl runner set {Name} --token-env NAME\" gives it one.");
            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Token), Entropy, DataProtectionScope.LocalMachine));
            }
            catch (Exception e) when (e is CryptographicException || e is FormatException)
            {
                throw new VMacException($"The token of the runner {Name} cannot be read on this PC: it was saved on another one. " +
                                        $"\"vmacmsrvctl runner set {Name} --token-env NAME\" saves it anew.");
            }
        }

        /// <summary>Where the runners register: the organization, or the one repository.</summary>
        [System.Web.Script.Serialization.ScriptIgnore]
        public string Scope => !string.IsNullOrEmpty(Organization) ? "orgs/" + Organization : "repos/" + Repositories.FirstOrDefault();

        public void Check()
        {
            if (string.IsNullOrWhiteSpace(Name) || !System.Text.RegularExpressions.Regex.IsMatch(Name, @"^[A-Za-z0-9][A-Za-z0-9_-]{0,31}\z"))
                throw new VMacException("A runner's name has up to 32 letters, digits, - and _.");
            if (Kind != "github")
                throw new VMacException("vMac-M's runners watch GitHub Actions. For GitLab, GitLab Runner starts the VMs itself: \"vmacmsrvctl runner gitlab-config\" writes its settings.");
            if (Repositories.Count == 0)
                throw new VMacException("Name the repository whose jobs the runner takes: --repo OWNER/REPO.");
            foreach (string r in Repositories)
                if (!System.Text.RegularExpressions.Regex.IsMatch(r, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+\z"))
                    throw new VMacException($"\"{r}\" is no repository: write it as OWNER/REPO.");
            if (string.IsNullOrEmpty(Organization) && Repositories.Count > 1)
                throw new VMacException("A runner of one repository takes that repository's jobs. For several, register it with their organization: --org NAME.");
            if (Mode != "ephemeral" && Mode != "persistent")
                throw new VMacException("A runner's mode is ephemeral (a new VM for each job) or persistent (one VM that rests between jobs).");
            if (Mode == "ephemeral" && string.IsNullOrEmpty(Template))
                throw new VMacException("Name the template the job VMs are clones of: --template NAME.");
            if (Mode == "persistent" && string.IsNullOrEmpty(Vm))
                throw new VMacException("Name the VM that holds the runner: --vm NAME.");
            if (Idle != "pause" && Idle != "stop")
                throw new VMacException("--idle takes pause or stop.");
            if (Labels.Count == 0)
                throw new VMacException("A runner needs a label at least, which a workflow's runs-on names.");
        }
    }

    /// <summary>The part of GitHub's REST API the runners use.</summary>
    public sealed class GitHubApi
    {
        readonly string api, token;
        /// <summary>For each address asked before: the answer's ETag and the answer, which GitHub confirms without counting the request.</summary>
        readonly Dictionary<string, KeyValuePair<string, string>> cache = new Dictionary<string, KeyValuePair<string, string>>();

        public GitHubApi(string api, string token)
        {
            this.api = api.TrimEnd('/');
            this.token = token;
        }

        public sealed class QueuedJob
        {
            public long Id, RunId;
            public string Repository, Name;
            public List<string> Labels = new List<string>();
        }

        string Send(string method, string path, object body = null, bool cached = false)
        {
            var request = (HttpWebRequest)WebRequest.Create(api + path);
            request.Method = method;
            request.UserAgent = "vMac-M/" + typeof(GitHubApi).Assembly.GetName().Version;
            request.Accept = "application/vnd.github+json";
            request.Headers["Authorization"] = "Bearer " + token;
            request.Headers["X-GitHub-Api-Version"] = "2022-11-28";
            request.Timeout = 30000;
            request.ReadWriteTimeout = 30000;
            if (cached && cache.TryGetValue(path, out var known))
                request.Headers["If-None-Match"] = known.Key;
            if (body != null)
            {
                byte[] data = Encoding.UTF8.GetBytes(Json.Write(body));
                request.ContentType = "application/json";
                request.ContentLength = data.Length;
                using (Stream s = request.GetRequestStream())
                    s.Write(data, 0, data.Length);
            }
            try
            {
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream()))
                {
                    string text = reader.ReadToEnd();
                    if (cached && response.Headers["ETag"] is string tag)
                        cache[path] = new KeyValuePair<string, string>(tag, text);
                    return text;
                }
            }
            catch (WebException e) when (e.Response is HttpWebResponse r)
            {
                if (r.StatusCode == HttpStatusCode.NotModified && cache.TryGetValue(path, out var same))
                    return same.Value;
                string detail = "";
                try
                {
                    using (var reader = new StreamReader(r.GetResponseStream()))
                        detail = Json.Parse(reader.ReadToEnd())?.Str("message") ?? "";
                }
                catch (Exception x) when (x is IOException || x is ArgumentException || x is InvalidOperationException)
                {
                }
                int code = (int)r.StatusCode;
                string hint = code == 401 ? " The token is wrong or has expired." :
                    code == 403 || code == 404 ? " The token may lack the right for it: a fine-grained token needs \"Administration: read and write\" and " +
                                                 "\"Actions: read\" on the repository; a classic token needs repo ticked, or admin:org for an organization's runners." : "";
                throw new VMacException($"GitHub answered {method} {path} with {code}{(detail.Length > 0 ? ": " + detail : "")}.{hint}");
            }
            catch (WebException e)
            {
                throw new VMacException($"GitHub does not answer ({api}): {e.Message}");
            }
        }

        /// <summary>The jobs of a repository that wait for a runner whose labels @labels cover.</summary>
        public List<QueuedJob> Queued(string repository, ICollection<string> labels)
        {
            var have = new HashSet<string>(labels, StringComparer.OrdinalIgnoreCase);
            var jobs = new List<QueuedJob>();
            var runs = new HashSet<long>();
            // A run waits as a whole, or runs with some of its jobs still waiting.
            foreach (string status in new[] { "queued", "in_progress" })
            {
                Dictionary<string, object> d = Json.Parse(Send("GET", $"/repos/{repository}/actions/runs?status={status}&per_page=50", null, true));
                foreach (var run in (d.List("workflow_runs") ?? new List<object>()).OfType<Dictionary<string, object>>())
                    runs.Add(run.Long("id"));
            }
            // The answers kept for runs that wait no more go: the store holds what the queue holds, however long the watch lasts.
            string kept = $"/repos/{repository}/actions/runs/";
            foreach (string address in cache.Keys.Where(k => k.StartsWith(kept, StringComparison.Ordinal)).ToList())
            {
                int end = address.IndexOf('/', kept.Length);
                if (end < 0 || !long.TryParse(address.Substring(kept.Length, end - kept.Length), NumberStyles.None, CultureInfo.InvariantCulture, out long id) || !runs.Contains(id))
                    cache.Remove(address);
            }
            foreach (long run in runs)
            {
                Dictionary<string, object> d = Json.Parse(Send("GET", $"/repos/{repository}/actions/runs/{run.ToString(CultureInfo.InvariantCulture)}/jobs?filter=latest&per_page=100", null, true));
                foreach (var job in (d.List("jobs") ?? new List<object>()).OfType<Dictionary<string, object>>())
                {
                    if (job.Str("status") != "queued")
                        continue;
                    List<string> wants = (job.List("labels") ?? new List<object>()).Select(x => Convert.ToString(x, CultureInfo.InvariantCulture)).ToList();
                    if (wants.Count == 0 || !wants.All(have.Contains))
                        continue;
                    jobs.Add(new QueuedJob { Id = job.Long("id"), RunId = run, Repository = repository, Name = job.Str("name"), Labels = wants });
                }
            }
            return jobs;
        }

        /// <summary>Registers a runner for one job. Returns its ID at GitHub and the configuration its program starts with.</summary>
        public KeyValuePair<long, string> JitConfig(string scope, string name, IEnumerable<string> labels, int group)
        {
            Dictionary<string, object> d = Json.Parse(Send("POST", $"/{scope}/actions/runners/generate-jitconfig", new Dictionary<string, object>
            {
                ["name"] = name, ["runner_group_id"] = group, ["labels"] = labels.ToArray(), ["work_folder"] = "_work",
            }));
            string config = d.Str("encoded_jit_config");
            if (string.IsNullOrEmpty(config))
                throw new VMacException("GitHub registered no runner: its answer holds no configuration.");
            return new KeyValuePair<long, string>(d.Obj("runner")?.Long("id") ?? 0, config);
        }

        /// <summary>Whether a registered runner works on a job; null where GitHub no longer knows it (it ran its job and is gone).</summary>
        public bool? Busy(string scope, long id)
        {
            try
            {
                return Json.Parse(Send("GET", $"/{scope}/actions/runners/{id.ToString(CultureInfo.InvariantCulture)}")).Bool("busy");
            }
            catch (VMacException e) when (e.Message.Contains(" with 404"))
            {
                return null;
            }
        }

        public void Remove(string scope, long id)
        {
            try
            {
                Send("DELETE", $"/{scope}/actions/runners/{id.ToString(CultureInfo.InvariantCulture)}");
            }
            catch (VMacException e) when (e.Message.Contains(" with 404"))
            {
                // GitHub removed it already: a runner registered for one job goes once that job is done.
            }
            catch (VMacException e)
            {
                Log.Info($"runner {id}: GitHub did not remove it: {e.Message}");
            }
        }

        /// <summary>Checks the token and the address with one request.</summary>
        public void Probe(string repository) => Send("GET", $"/repos/{repository}/actions/runs?per_page=1");
    }

    /// <summary>The runners at work: one watcher for each, and the VMs of the jobs they took.</summary>
    public sealed class RunnerHost : IDisposable
    {
        sealed class Active
        {
            public string Vm, State = "starting";
            public long RunnerId;
            public DateTime Since = DateTime.UtcNow;
            public CancellationTokenSource Cancel;
            public Task Task;
        }

        sealed class Watcher
        {
            public RunnerConfig Config;
            public GitHubApi Api;
            public readonly List<Active> Vms = new List<Active>();
            public int Queued, Done, Failed;
            /// <summary>Failures in a row, and the time before which no further job VM starts after one.</summary>
            public int FailStreak;
            public DateTime NotBefore;
            /// <summary>Error: what the last look at the queue failed with. LastFailure: why the last job VM did not run its job.</summary>
            public string State = "starting", Error, LastFailure;
            public DateTime LastPoll;
            public DateTime IdleSince = DateTime.UtcNow;
            public Task Loop;
            public Task Filling;
        }

        readonly List<Watcher> watchers = new List<Watcher>();
        readonly CancellationTokenSource stopping = new CancellationTokenSource();
        readonly Action<string> say;
        Timer statusTimer;

        public static string StatusFile => Path.Combine(Paths.Data, "run", "runners.json");

        public RunnerHost(IEnumerable<RunnerConfig> configs, Action<string> say = null)
        {
            this.say = say;
            foreach (RunnerConfig c in configs.Where(c => c.Enabled))
                watchers.Add(new Watcher { Config = c });
        }

        public int Count => watchers.Count;

        /// <summary>Set once the settings changed while jobs run: no further job is taken, and the host is replaced when the last one is done.</summary>
        public volatile bool Draining;

        /// <summary>Whether a job's VM runs for one of the runners.</summary>
        public bool Busy
        {
            get
            {
                foreach (Watcher w in watchers)
                    lock (w.Vms)
                        if (w.Vms.Any(v => v.Task != null && !v.Task.IsCompleted))
                            return true;
                return false;
            }
        }

        void Say(Watcher w, string text)
        {
            Log.Info($"runner {w.Config.Name}: {text}");
            say?.Invoke($"{w.Config.Name}: {text}");
            // What is worth a line is worth showing in "runner status" at once, not at the timer's next turn.
            if (statusTimer != null && !stopping.IsCancellationRequested)
                WriteStatus();
        }

        public void Start()
        {
            // What a host before this one left when it was cut off: the VMs of its jobs, and standby VMs that stopped.
            try
            {
                Jobs.Sweep(text => Log.Info("runners: " + text));
                Standby.Sweep(text => Log.Info("runners: " + text));
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
            {
                Log.Warn("runners: " + e.Message);
            }
            foreach (Watcher w in watchers)
            {
                Watcher mine = w;
                mine.Loop = Task.Run(() => Watch(mine));
            }
            statusTimer = new Timer(_ => WriteStatus(), null, 1000, 5000);
        }

        /// <summary>The runners' state, for "vmacmsrvctl runner status" and the control plane.</summary>
        public List<Dictionary<string, object>> Status()
        {
            var list = new List<Dictionary<string, object>>();
            foreach (Watcher w in watchers)
            {
                List<Active> vms;
                lock (w.Vms)
                    vms = w.Vms.Where(v => v.State != "done").ToList();
                list.Add(new Dictionary<string, object>
                {
                    ["name"] = w.Config.Name, ["kind"] = w.Config.Kind, ["mode"] = w.Config.Mode, ["state"] = w.State, ["error"] = w.Error ?? (w.FailStreak > 0 ? w.LastFailure : null),
                    ["repositories"] = w.Config.Repositories.ToArray(), ["labels"] = w.Config.Labels.ToArray(),
                    ["template"] = w.Config.Template, ["vm"] = w.Config.Vm, ["max"] = w.Config.Max,
                    ["queued"] = w.Queued, ["done"] = w.Done, ["failed"] = w.Failed,
                    ["lastPoll"] = w.LastPoll == default(DateTime) ? null : w.LastPoll.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                    ["vms"] = vms.Select(v => new Dictionary<string, object>
                    {
                        ["vm"] = v.Vm, ["state"] = v.State, ["since"] = v.Since.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                    }).ToArray(),
                });
            }
            return list;
        }

        readonly object statusGate = new object();
        bool statusOver;

        void WriteStatus()
        {
            lock (statusGate)
            {
                if (statusOver)
                    return;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(StatusFile));
                    using (var self = System.Diagnostics.Process.GetCurrentProcess())
                        File.WriteAllText(StatusFile + ".tmp", Json.Write(new Dictionary<string, object>
                        {
                            ["host"] = self.Id, ["written"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), ["runners"] = Status(),
                        }));
                    if (File.Exists(StatusFile))
                        File.Replace(StatusFile + ".tmp", StatusFile, null);
                    else
                        File.Move(StatusFile + ".tmp", StatusFile);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                }
            }
        }

        /// <summary>The state a host of runners last wrote, where one runs; else an empty list.</summary>
        public static object StatusFromFile()
        {
            try
            {
                if (!File.Exists(StatusFile))
                    return new object[0];
                Dictionary<string, object> d = Json.Parse(File.ReadAllText(StatusFile));
                return Native.ProcessRunning((int)d.Long("host")) ? (object)d.List("runners") : new object[0];
            }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is InvalidOperationException)
            {
                return new object[0];
            }
        }

        /// <summary>Whether a host of runners works on this PC: the service, or "vmacmsrvctl runner run".</summary>
        public static bool HostRuns
        {
            get
            {
                try
                {
                    return File.Exists(StatusFile) && Native.ProcessRunning((int)Json.Parse(File.ReadAllText(StatusFile)).Long("host"));
                }
                catch (Exception e) when (e is IOException || e is ArgumentException || e is InvalidOperationException)
                {
                    return false;
                }
            }
        }

        void Watch(Watcher w)
        {
            RunnerConfig c = w.Config;
            try
            {
                c.Check();
                w.Api = new GitHubApi(c.ApiUrl, c.ReadToken());
                if (c.Mode == "ephemeral")
                    Jobs.Source(c.Template);
                else if (Vm.Find(c.Vm) == null)
                    throw new VMacException($"There is no VM named {c.Vm}.");
            }
            catch (VMacException e)
            {
                w.State = "stopped";
                w.Error = e.Message;
                Say(w, e.Message);
                return;
            }
            Say(w, $"watching {string.Join(", ", c.Repositories)} for jobs with the labels {string.Join(", ", c.Labels)}");
            int failures = 0;
            while (!stopping.IsCancellationRequested)
            {
                try
                {
                    var queued = new List<GitHubApi.QueuedJob>();
                    foreach (string repository in c.Repositories)
                        queued.AddRange(w.Api.Queued(repository, c.Labels));
                    w.Queued = queued.Count;
                    w.LastPoll = DateTime.UtcNow;
                    w.State = Draining ? "changing" : "watching";
                    w.Error = null;
                    failures = 0;
                    if (c.Mode == "ephemeral")
                        Ephemeral(w, queued.Count);
                    else
                        Persistent(w, queued.Count);
                }
                catch (VMacException e)
                {
                    w.Error = e.Message;
                    // The same trouble is said once, then at every tenth try.
                    if (failures++ % 10 == 0)
                        Say(w, e.Message);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    w.Error = e.Message;
                    Log.Error($"runner {c.Name}", e);
                }
                if (stopping.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(Math.Max(5, c.PollSeconds) * (failures > 3 ? 6 : 1))))
                    break;
            }
            w.State = "stopped";
        }

        // ------------------------------------------------------------------ ephemeral

        void Ephemeral(Watcher w, int queued)
        {
            RunnerConfig c = w.Config;
            int waiting, active;
            lock (w.Vms)
            {
                w.Vms.RemoveAll(v => v.Task != null && v.Task.IsCompleted);
                active = w.Vms.Count;
                // A VM that starts, or whose runner has no job yet, will take one of the jobs that wait.
                waiting = w.Vms.Count(v => v.State == "starting" || v.State == "waiting");
            }
            if (Draining)
            {
                w.State = "changing";
                return;
            }
            if (DateTime.UtcNow < w.NotBefore)
            {
                w.State = "pausing after a failure";
                return;
            }
            int more = Math.Min(queued - waiting, Math.Max(1, c.Max) - active);
            for (int i = 0; i < more; i++)
            {
                var a = new Active { Cancel = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token) };
                lock (w.Vms)
                    w.Vms.Add(a);
                a.Task = Task.Run(() => RunOne(w, a));
            }
            // VMs that stand by for the next jobs: prepared one at a time, while nothing else needs the processors.
            if (c.Standby > 0 && more <= 0 && (w.Filling == null || w.Filling.IsCompleted))
            {
                Vm source = Jobs.Source(c.Template);
                Standby.Sweep();
                if (Standby.All(source).Count < c.Standby)
                    w.Filling = Task.Run(() =>
                    {
                        try
                        {
                            Standby.Prepare(source, c.User, null, c.Cpus, c.MemoryMB, 1800, text => Log.Info($"runner {c.Name}: {text}"), stopping.Token);
                        }
                        catch (Exception e) when (e is VMacException || e is OperationCanceledException || e is IOException)
                        {
                            Log.Warn($"runner {c.Name}: no standby VM: {e.Message}");
                        }
                    });
            }
        }

        /// <summary>
        /// $1: the runner's folder, $2: the file with the registration, in the VM's transfer
        /// folder. The runner takes one job and ends; its exit code is the script's.
        /// </summary>
        const string StartRunner =
            "cd \"$HOME/$1\" 2>/dev/null || { echo \"There is no GitHub runner in ~/$1: \\\"vmacmctl runner-install\\\" puts one into the template, or the vmacfile's runner: github.\" >&2; exit 127; }\n" +
            "config=$(/bin/cat \"$2\") || exit 1\n" +
            "/bin/rm -f \"$2\"\n" +
            "exec ./run.sh --jitconfig \"$config\"\n";

        void RunOne(Watcher w, Active a)
        {
            RunnerConfig c = w.Config;
            Vm vm = null;
            string batch = null;
            try
            {
                Vm source = Jobs.Source(c.Template);
                string user = null;
                if (c.Standby > 0 && (vm = Standby.Take(source, c.User)) != null)
                    user = vm.Settings.Job.User ?? "root";
                else
                    vm = Jobs.Create(source, "job", c.Cpus, c.MemoryMB, $"A job of the runner {c.Name}", stopping.Token);
                a.Vm = vm.Name;
                Say(w, $"{vm.Name} starts for a job that waits");
                if (user == null)
                    user = Jobs.Boot(vm, c.User, 900, null, a.Cancel.Token);
                if (user == "root")
                    throw new VMacException($"GitHub's runner does not run as root, and {source.DisplayName} signs no one in by itself: name the user with --user.");

                // The registration for this one job goes to macOS through the VM's transfer folder.
                var jit = w.Api.JitConfig(c.Scope, $"vmac-{c.Name}-{vm.Name.Substring(vm.Name.IndexOf('-') + 1)}", c.Labels, c.RunnerGroup);
                a.RunnerId = jit.Key;
                GuestRun.Must(vm, "Waiting for the transfer folder", GuestCommand.Shell(
                    "i=0; while [ $i -lt 240 ]; do [ -d \"$1/in\" ] && exit 0; sleep 0.5; i=$((i + 1)); done; echo 'the transfer folder is not there' >&2; exit 1",
                    Transfer.MacRoot), 180, a.Cancel.Token);
                var made = Transfer.NewBatch(vm, true);
                batch = made.Windows;
                File.WriteAllText(Path.Combine(batch, "registration"), jit.Value);
                a.State = "waiting";
                a.Since = DateTime.UtcNow;

                // While the runner waits and works, a look now and then tells whether it has a job: one that gets none goes.
                var idle = Task.Run(() =>
                {
                    while (!a.Cancel.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(30)))
                    {
                        bool? busy = w.Api.Busy(c.Scope, a.RunnerId);
                        if (busy == true && a.State != "running")
                        {
                            a.State = "running";
                            a.Since = DateTime.UtcNow;
                            Say(w, $"{vm.Name} runs a job");
                        }
                        else if (busy == false && a.State == "waiting" && (DateTime.UtcNow - a.Since).TotalSeconds > Math.Max(60, c.IdleSeconds))
                        {
                            Say(w, $"{vm.Name} got no job in {c.IdleSeconds} seconds and goes");
                            a.State = "idle";
                            a.Cancel.Cancel();
                        }
                    }
                });
                var command = GuestCommand.Shell(StartRunner, c.RunnerFolder, made.Mac + "/registration");
                command.User = user;
                GuestResult r = GuestRun.Run(vm, command, 6 * 86400, a.Cancel.Token);
                if (r.ExitCode == 0)
                {
                    Interlocked.Increment(ref w.Done);
                    w.FailStreak = 0;
                    Say(w, $"{vm.Name} ran its job and goes");
                }
                else
                {
                    string why = r.All.Trim();
                    w.LastFailure = $"The runner in {vm.Name} ended with {r.ExitCode}" + (why.Length > 0 ? ": " + (why.Length > 400 ? why.Substring(why.Length - 400) : why) : ".");
                    Say(w, w.LastFailure);
                    Failure(w);
                    // A runner that ended without its job may never have reached GitHub: its registration goes with it.
                    if (a.RunnerId != 0)
                        w.Api.Remove(c.Scope, a.RunnerId);
                }
            }
            catch (OperationCanceledException)
            {
                // The runner got no job, or the host stops and the VM goes with it: either way GitHub need not keep the registration.
                if (a.RunnerId != 0)
                    w.Api.Remove(c.Scope, a.RunnerId);
            }
            catch (Exception e) when (e is VMacException || e is IOException)
            {
                w.LastFailure = e.Message;
                Say(w, e.Message);
                Failure(w);
                if (a.RunnerId != 0)
                    w.Api.Remove(c.Scope, a.RunnerId);
            }
            finally
            {
                a.Cancel.Cancel();
                if (batch != null)
                    Transfer.Remove(batch);
                if (vm != null)
                {
                    try
                    {
                        Jobs.Destroy(vm);
                    }
                    catch (VMacException e)
                    {
                        Say(w, e.Message);
                    }
                }
                a.State = "done";
            }
        }

        /// <summary>
        /// Counts a job VM that did not get to run its job. A template that cannot run jobs would
        /// have one VM after another made for the same waiting job: each failure in a row doubles
        /// the pause before the next VM, from half a minute up to ten minutes.
        /// </summary>
        void Failure(Watcher w)
        {
            Interlocked.Increment(ref w.Failed);
            int streak = Interlocked.Increment(ref w.FailStreak);
            int pause = (int)Math.Min(600, 30 * Math.Pow(2, Math.Min(streak, 6) - 1));
            w.NotBefore = DateTime.UtcNow.AddSeconds(pause);
            w.State = "pausing after a failure";
            Say(w, $"after {streak} {(streak == 1 ? "failure" : "failures in a row")}, the next job VM starts in {pause} seconds at the earliest");
        }

        // ------------------------------------------------------------------ persistent

        void Persistent(Watcher w, int queued)
        {
            RunnerConfig c = w.Config;
            Vm vm = Vm.Find(c.Vm) ?? throw new VMacException($"There is no VM named {c.Vm}.");
            string state = VmControl.RunState(vm);
            if (queued > 0)
            {
                w.IdleSince = DateTime.UtcNow;
                if (state == "stopped")
                {
                    Say(w, $"{queued} {(queued == 1 ? "job waits" : "jobs wait")}: {vm.DisplayName} starts");
                    Launcher.Start(vm, "headless", Jobs.InSession0);
                }
                else if (state == "paused")
                {
                    Say(w, $"{queued} {(queued == 1 ? "job waits" : "jobs wait")}: {vm.DisplayName} runs on");
                    VmControl.Resume(vm);
                    try
                    {
                        GuestRun.SetClock(vm);
                    }
                    catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
                    {
                        Log.Warn($"{vm.Name}: its clock was not set after the pause: {e.Message}");
                    }
                }
                return;
            }
            if (state != "running")
                return;
            // A job runs where the runner has a worker: then the VM is not idle, whatever the queue says.
            bool working;
            try
            {
                working = GuestRun.Run(vm, GuestCommand.Shell("/usr/bin/pgrep -f 'Runner.Worker' >/dev/null && echo yes; true"), 60, stopping.Token).Text.Contains("yes");
            }
            catch (VMacException)
            {
                return; // macOS still starts
            }
            if (working)
            {
                w.IdleSince = DateTime.UtcNow;
                return;
            }
            if ((DateTime.UtcNow - w.IdleSince).TotalSeconds < Math.Max(30, c.IdleSeconds))
                return;
            if (c.Idle == "stop")
            {
                Say(w, $"no job for {c.IdleSeconds} seconds: {vm.DisplayName} shuts down");
                VmControl.Stop(vm, false, 600);
            }
            else
            {
                Say(w, $"no job for {c.IdleSeconds} seconds: {vm.DisplayName} is paused");
                VmControl.Pause(vm);
            }
        }

        /// <summary>Stops the watchers. Job VMs that run are turned off and deleted; a persistent VM stays as it is.</summary>
        public void Dispose()
        {
            stopping.Cancel();
            statusTimer?.Dispose();
            var all = new List<Task>();
            foreach (Watcher w in watchers)
            {
                if (w.Loop != null)
                    all.Add(w.Loop);
                lock (w.Vms)
                    all.AddRange(w.Vms.Where(v => v.Task != null).Select(v => v.Task));
                if (w.Filling != null)
                    all.Add(w.Filling);
            }
            try
            {
                Task.WaitAll(all.ToArray(), TimeSpan.FromSeconds(90));
            }
            catch (AggregateException)
            {
            }
            try
            {
                // No turn of the timer that still runs writes the file again.
                lock (statusGate)
                {
                    statusOver = true;
                    File.Delete(StatusFile);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
            }
        }
    }
}
