// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading;
using VMacM.Cli;

namespace VMacM.Vmacmsrvctl
{
    /// <summary>vmacmsrvctl's commands for build farms: the runners for GitHub Actions and GitLab, and the control plane.</summary>
    static class RunnerCommands
    {
        static readonly string[] RunnerActions = { "add", "set", "remove", "list", "status", "run", "check", "gitlab-config" };
        static readonly string[] ApiActions = { "status", "enable", "disable", "token", "run", "request" };

        public static void Register(Cli.Program p)
        {
            Command runner = p.Add("runner", "add|set|remove|list|status|check|run|gitlab-config [NAME] [OPTIONS]",
                "Runners for CI: a runner watches a repository of GitHub Actions and gives each job that waits a VM of its own, a clone of a template that goes with the job. " +
                "gitlab-config writes the settings with which GitLab Runner does the same.",
                Runner, ValueKind.Text, ValueKind.Text);
            runner.ArgumentChoices = new[] { RunnerActions };
            runner.Opt("repo", ValueKind.Text, "a repository whose jobs it takes, as OWNER/REPO; repeatable with --org", valueName: "OWNER/REPO", repeatable: true)
                .Opt("org", ValueKind.Text, "register the runners with an organization, for the repositories named", valueName: "NAME")
                .Opt("template", ValueKind.Template, "the template each job's VM is a clone of", valueName: "NAME")
                .Opt("vm", ValueKind.Vm, "with --mode persistent: the VM that holds a runner you registered", valueName: "VM")
                .Opt("mode", help: "ephemeral: a new VM for each job (the default); persistent: one VM that rests between jobs", choices: new[] { "ephemeral", "persistent" })
                .Opt("labels", ValueKind.Text, "the runner's labels, comma-separated, which a workflow's runs-on names (self-hosted,macOS,ARM64,vmac-m)", valueName: "LABELS")
                .Opt("max", ValueKind.Number, "how many job VMs run at once (1)", valueName: "N")
                .Opt("user", ValueKind.Text, "the macOS user the runner runs as (the one the template signs in by itself)", valueName: "NAME")
                .Opt("cpus", ValueKind.Number, "processors for each job's VM (the template's)", valueName: "N")
                .Opt("memsize", ValueKind.Number, "memory for each job's VM in MB (the template's)", valueName: "MB")
                .Opt("standby", ValueKind.Number, "how many VMs stand by, started and paused, for the next jobs (0)", valueName: "N")
                .Opt("idle", help: "persistent: what the VM does when no job is left: pause or stop (pause)", choices: new[] { "pause", "stop" })
                .Opt("idle-seconds", ValueKind.Number, "seconds without a job before a runner's VM goes, or a persistent VM rests (300)", valueName: "SECONDS")
                .Opt("poll", ValueKind.Number, "seconds between looks at the queue (20)", valueName: "SECONDS")
                .Opt("runner-folder", ValueKind.Text, "where GitHub's runner lies in macOS, from the user's home (actions-runner)", valueName: "FOLDER")
                .Opt("runner-group", ValueKind.Number, "with --org: the ID of the runner group the runners join (1, the default group)", valueName: "ID")
                .Opt("api-url", ValueKind.Text, "GitHub's API, for GitHub Enterprise Server: https://HOST/api/v3", valueName: "URL")
                .Opt("token-env", ValueKind.Text, "the environment variable that holds the access token", valueName: "NAME")
                .Opt("token-stdin", help: "read the access token from the input")
                .Opt("enabled", ValueKind.OnOff, "set: whether the runner works")
                .Opt("json", help: "list, status: JSON", shortName: "j");

            Command api = p.Add("api", "status|enable|disable|token|run|request [OPTIONS]",
                "The control plane: an HTTP API on a named pipe and a local port, through which other programs make VMs, run jobs and read logs.",
                Api, ValueKind.Text);
            api.ArgumentChoices = new[] { ApiActions };
            api.Opt("port", ValueKind.Number, "enable: the TCP port (" + ControlPlane.DefaultPort + "); 0 for the pipe alone", valueName: "N")
                .Opt("address", ValueKind.Text, "enable: the address the port listens on (127.0.0.1)", valueName: "IP")
                .Opt("max-jobs", ValueKind.Number, "enable: how many jobs run at once (2)", valueName: "N")
                .Opt("new", help: "token: make a new token; the old one stops working")
                .Opt("body", ValueKind.Text, "request: the JSON to send", valueName: "JSON")
                .Opt("body-file", ValueKind.File, "request: a file with the JSON to send", valueName: "FILE")
                .Opt("json", help: "status: JSON", shortName: "j");
        }

        static CancellationToken CtrlC()
        {
            var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (s, e) =>
            {
                if (cts.IsCancellationRequested)
                    return;
                e.Cancel = true;
                cts.Cancel();
            };
            return cts.Token;
        }

        // ------------------------------------------------------------------ runner

        static string ReadToken(Args a, bool required)
        {
            if (a.Get("token-env") is string name)
                return Environment.GetEnvironmentVariable(name) ?? throw new VMacException($"The environment variable {name} is not set." + Wsl.VariableHint(name));
            if (a.Has("token-stdin"))
            {
                string line = Console.In.ReadLine()?.Trim();
                if (string.IsNullOrEmpty(line))
                    throw new VMacException("No token came on the input.");
                return line;
            }
            if (required)
                throw new UsageException("Give the access token: --token-env NAME for an environment variable that holds it, or --token-stdin to pipe it in. " +
                                         "It never stands on the command line.");
            return null;
        }

        static void Fill(RunnerConfig c, Args a)
        {
            if (a.Has("repo"))
                c.Repositories = a.All("repo").ToList();
            if (a.Has("org"))
                c.Organization = a.Get("org");
            if (a.Has("template"))
                c.Template = a.Get("template");
            if (a.Has("vm"))
                c.Vm = a.Get("vm");
            if (a.Has("mode"))
                c.Mode = a.Get("mode");
            else if (a.Has("vm") && !a.Has("template") && c.Template == null)
                c.Mode = "persistent";
            if (a.Has("labels"))
                c.Labels = a.Get("labels").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (a.Has("max"))
                c.Max = a.Int("max", 1, 1, 64);
            if (a.Has("user"))
                c.User = a.Get("user");
            if (a.Has("cpus"))
                c.Cpus = a.Int("cpus", 0, 1, Environment.ProcessorCount);
            if (a.Has("memsize"))
                c.MemoryMB = a.Int("memsize", 0, 4096, 1 << 20);
            if (a.Has("standby"))
                c.Standby = a.Int("standby", 0, 0, 16);
            if (a.Has("idle"))
                c.Idle = a.Get("idle");
            if (a.Has("idle-seconds"))
                c.IdleSeconds = a.Int("idle-seconds", 300, 30, 86400);
            if (a.Has("poll"))
                c.PollSeconds = a.Int("poll", 20, 5, 3600);
            if (a.Has("runner-folder"))
            {
                string folder = a.Get("runner-folder").Trim().Trim('/');
                if (folder.StartsWith("~/", StringComparison.Ordinal))
                    folder = folder.Substring(2);
                if (folder.Length == 0 || folder.Contains(".."))
                    throw new UsageException("--runner-folder names a folder in the user's home, such as actions-runner.");
                c.RunnerFolder = folder;
            }
            if (a.Has("runner-group"))
                c.RunnerGroup = a.Int("runner-group", 1, 1, int.MaxValue);
            if (a.Has("api-url"))
                c.ApiUrl = a.Get("api-url").TrimEnd('/');
            if (a.Switch("enabled") is bool enabled)
                c.Enabled = enabled;
            string token = ReadToken(a, false);
            if (token != null)
                c.Token = RunnerConfig.Protect(token);
        }

        static RunnerConfig Find(List<RunnerConfig> all, string name) =>
            all.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)) ??
            throw new VMacException($"There is no runner named {name}. \"vmacmsrvctl runner list\" lists them.");

        static string Where(RunnerConfig c) => c.Mode == "persistent" ? "the VM " + c.Vm : "clones of " + c.Template;

        static void SayHost()
        {
            Console.WriteLine(RunnerHost.HostRuns || Service.State == "running"
                ? "vMac-M's service takes the change within seconds."
                : "The runners work while vMac-M's service runs (vmacmsrvctl service install), or in a terminal: vmacmsrvctl runner run");
        }

        /// <summary>
        /// A word beyond those a command takes is a mistake more often than not: a list written with
        /// spaces, or with commas in PowerShell, which splits it into words.
        /// </summary>
        static void NoMore(Args a, int count)
        {
            if (a.Positional.Count > count)
                throw new UsageException($"\"{a.Positional[count]}\" is a word too many. A value with spaces goes in quotes, and so does a list with commas " +
                                         "in PowerShell: --labels \"self-hosted,macOS\".");
        }

        static int Runner(Args a)
        {
            string action = a.Arg(0, "action: " + string.Join(", ", RunnerActions));
            NoMore(a, action == "add" || action == "set" || action == "remove" || action == "check" ? 2 : 1);
            List<RunnerConfig> all = RunnerConfig.Load();
            switch (action)
            {
                case "add":
                {
                    string name = a.Arg(1, "the runner's name");
                    if (all.Any(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)))
                        throw new VMacException($"There is a runner named {name} already: \"vmacmsrvctl runner set {name} ...\" changes it.");
                    var c = new RunnerConfig { Name = name };
                    Fill(c, a);
                    if (c.Token == null)
                        ReadToken(a, true);
                    c.Check();
                    if (c.Mode == "ephemeral")
                        Jobs.Source(c.Template);
                    else if (Vm.Find(c.Vm) == null)
                        throw new VMacException($"There is no VM named {c.Vm}.");
                    // One request tells whether the token and the repository are right, before the runner is kept.
                    new GitHubApi(c.ApiUrl, c.ReadToken()).Probe(c.Repositories[0]);
                    all.Add(c);
                    RunnerConfig.Save(all);
                    Console.WriteLine($"The runner {c.Name} takes jobs of {string.Join(", ", c.Repositories)} with runs-on: [{string.Join(", ", c.Labels)}], in {Where(c)}.");
                    SayHost();
                    return 0;
                }
                case "set":
                {
                    RunnerConfig c = Find(all, a.Arg(1, "the runner's name"));
                    Fill(c, a);
                    c.Check();
                    RunnerConfig.Save(all);
                    Console.WriteLine($"The runner {c.Name} is changed.");
                    SayHost();
                    return 0;
                }
                case "remove":
                {
                    RunnerConfig c = Find(all, a.Arg(1, "the runner's name"));
                    all.Remove(c);
                    RunnerConfig.Save(all);
                    Console.WriteLine($"The runner {c.Name} is removed. Job VMs of it that still run finish their jobs.");
                    return 0;
                }
                case "list":
                    if (a.Has("json"))
                    {
                        Output.Json(all.Select(c => new Dictionary<string, object>
                        {
                            ["name"] = c.Name, ["kind"] = c.Kind, ["mode"] = c.Mode, ["repositories"] = c.Repositories.ToArray(), ["organization"] = c.Organization,
                            ["template"] = c.Template, ["vm"] = c.Vm, ["labels"] = c.Labels.ToArray(), ["max"] = c.Max, ["standby"] = c.Standby,
                            ["user"] = c.User, ["cpus"] = c.Cpus, ["memoryMB"] = c.MemoryMB, ["idle"] = c.Idle, ["idleSeconds"] = c.IdleSeconds,
                            ["pollSeconds"] = c.PollSeconds, ["apiUrl"] = c.ApiUrl, ["runnerFolder"] = c.RunnerFolder, ["runnerGroup"] = c.RunnerGroup,
                            ["enabled"] = c.Enabled, ["hasToken"] = !string.IsNullOrEmpty(c.Token),
                        }).ToArray());
                        return 0;
                    }
                    if (all.Count == 0)
                    {
                        Console.WriteLine("No runner is set up. \"vmacmsrvctl runner add NAME --repo OWNER/REPO --template TEMPLATE --token-env NAME\" adds one.");
                        return 0;
                    }
                    Output.Table(new[] { "NAME", "REPOSITORIES", "MODE", "RUNS IN", "LABELS", "MAX", "ENABLED" },
                        all.Select(c => (IList<string>)new[]
                        {
                            c.Name, string.Join(", ", c.Repositories), c.Mode, c.Mode == "persistent" ? c.Vm : c.Template, string.Join(",", c.Labels),
                            c.Max.ToString(CultureInfo.InvariantCulture), c.Enabled ? "yes" : "no",
                        }));
                    return 0;
                case "status":
                    return RunnerStatus(a);
                case "check":
                {
                    RunnerConfig c = Find(all, a.Arg(1, "the runner's name"));
                    c.Check();
                    var api = new GitHubApi(c.ApiUrl, c.ReadToken());
                    foreach (string repository in c.Repositories)
                    {
                        List<GitHubApi.QueuedJob> queued = api.Queued(repository, c.Labels);
                        Console.WriteLine($"{repository}: GitHub answers; {queued.Count} {(queued.Count == 1 ? "job waits" : "jobs wait")} for these labels.");
                    }
                    if (c.Mode == "ephemeral")
                        Console.WriteLine($"Template: {Jobs.Source(c.Template).DisplayName}.");
                    else
                        Console.WriteLine($"VM: {(Vm.Find(c.Vm) ?? throw new VMacException($"There is no VM named {c.Vm}.")).DisplayName}, {VmControl.RunState(Vm.Find(c.Vm))}.");
                    return 0;
                }
                case "run":
                {
                    if (RunnerHost.HostRuns)
                        throw new VMacException("The runners work already: in vMac-M's service, or in another terminal.");
                    if (all.Count(c => c.Enabled) == 0)
                        throw new VMacException("No runner is set up. \"vmacmsrvctl runner add ...\" adds one.");
                    Log.Echo = Console.WriteLine;
                    using (var hosts = new ServiceHosts(true, false))
                    {
                        hosts.Start();
                        Console.WriteLine("The runners work in this terminal. Ctrl+C ends them; job VMs that run are deleted.");
                        CtrlC().WaitHandle.WaitOne();
                        Console.WriteLine("Stopping the runners.");
                    }
                    return 0;
                }
                case "gitlab-config":
                    return GitLabConfig(a);
                default:
                    throw new UsageException("runner takes " + string.Join(", ", RunnerActions) + ".");
            }
        }

        /// <summary>A time of the status file, which is in UTC, as this PC's clock shows it.</summary>
        static string Local(string utc) =>
            DateTime.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime t)
                ? t.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)
                : utc;

        static int RunnerStatus(Args a)
        {
            object state = RunnerHost.StatusFromFile();
            var list = (state as IEnumerable<object> ?? new object[0]).OfType<Dictionary<string, object>>().ToList();
            if (a.Has("json"))
            {
                Output.Json(new Dictionary<string, object> { ["hostRuns"] = RunnerHost.HostRuns, ["runners"] = list.ToArray() });
                return 0;
            }
            if (!RunnerHost.HostRuns)
            {
                Console.WriteLine("The runners do not work now: vMac-M's service is not running, and no \"vmacmsrvctl runner run\".");
                return 0;
            }
            if (list.Count == 0)
            {
                Console.WriteLine("No runner is at work.");
                return 0;
            }
            foreach (var r in list)
            {
                var vms = (r.List("vms") ?? new List<object>()).OfType<Dictionary<string, object>>().ToList();
                Console.WriteLine($"{r.Str("name")}: {r.Str("state")}; {r.Long("queued")} waiting, {vms.Count} of {r.Long("max")} VMs, {r.Long("done")} jobs done, {r.Long("failed")} failed" +
                                  (r.Str("lastPoll") != null ? $"; last look at {Local(r.Str("lastPoll"))}" : ""));
                foreach (var vm in vms)
                    Console.WriteLine($"  {vm.Str("vm") ?? "(being made)"}: {vm.Str("state")} since {Local(vm.Str("since"))}");
                if (r.Str("error") != null)
                    Console.WriteLine("  " + r.Str("error"));
            }
            return 0;
        }

        /// <summary>The part of GitLab Runner's config.toml that has each job run in a VM of vMac-M's.</summary>
        static int GitLabConfig(Args a)
        {
            string template = a.Get("template") ?? throw new UsageException("Name the template the job VMs are clones of: --template NAME.");
            Jobs.Source(template);
            string exe = Path.Combine(Paths.Bin, "vmacmctl.exe").Replace("\\", "\\\\");
            var prepare = new List<string> { "gitlab-executor", "prepare", "--template", template };
            if (a.Get("user") != null)
                prepare.AddRange(new[] { "--user", a.Get("user") });
            if (a.Has("cpus"))
                prepare.AddRange(new[] { "--cpus", a.Int("cpus", 0, 1, Environment.ProcessorCount).ToString(CultureInfo.InvariantCulture) });
            if (a.Has("memsize"))
                prepare.AddRange(new[] { "--memsize", a.Int("memsize", 0, 4096, 1 << 20).ToString(CultureInfo.InvariantCulture) });
            if (a.Int("standby", 0, 0, 16) > 0)
                prepare.Add("--standby");
            string Words(IEnumerable<string> words) => "[" + string.Join(", ", words.Select(w => "\"" + w.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"")) + "]";
            var sb = new StringBuilder();
            sb.AppendLine("# For GitLab Runner on this PC: put these lines into the [[runners]] section that");
            sb.AppendLine("# \"gitlab-runner register\" wrote in config.toml, in place of its executor line.");
            sb.AppendLine("  executor = \"custom\"");
            sb.AppendLine("  shell = \"bash\"");
            sb.AppendLine("  builds_dir = \"/Users/Shared/gitlab/builds\"");
            sb.AppendLine("  cache_dir = \"/Users/Shared/gitlab/cache\"");
            sb.AppendLine("  [runners.custom]");
            sb.AppendLine($"    config_exec = \"{exe}\"");
            sb.AppendLine($"    config_args = {Words(new[] { "gitlab-executor", "config" })}");
            sb.AppendLine($"    prepare_exec = \"{exe}\"");
            sb.AppendLine($"    prepare_args = {Words(prepare)}");
            sb.AppendLine("    prepare_exec_timeout = 1800");
            sb.AppendLine($"    run_exec = \"{exe}\"");
            sb.AppendLine($"    run_args = {Words(new[] { "gitlab-executor", "run" })}");
            sb.AppendLine($"    cleanup_exec = \"{exe}\"");
            sb.AppendLine($"    cleanup_args = {Words(new[] { "gitlab-executor", "cleanup" })}");
            sb.AppendLine("    cleanup_exec_timeout = 300");
            Console.Write(sb.ToString());
            return 0;
        }

        // ------------------------------------------------------------------ api

        static HttpPipeClient.Answer Ask(string method, string path, byte[] body = null, Action<byte[], int> chunk = null, CancellationToken cancel = default) =>
            HttpPipeClient.Send(ControlPlane.PipeName, method, path, body, chunk, 3000, cancel);

        static bool Answers()
        {
            try
            {
                return Ask("GET", "/v1/info").Status == 200;
            }
            catch (VMacException)
            {
                return false;
            }
        }

        static int Api(Args a)
        {
            string action = a.Arg(0, "action: " + string.Join(", ", ApiActions));
            NoMore(a, action == "request" ? 3 : 1);
            ApiSettings s = ApiSettings.Load();
            switch (action)
            {
                case "status":
                {
                    bool answers = Answers();
                    if (a.Has("json"))
                    {
                        Output.Json(new Dictionary<string, object>
                        {
                            ["enabled"] = s.Enabled, ["answers"] = answers, ["pipe"] = @"\\.\pipe\" + ControlPlane.PipeName,
                            ["address"] = s.Port > 0 ? s.Address : null, ["port"] = s.Port, ["maxJobs"] = s.MaxJobs,
                        });
                        return 0;
                    }
                    Console.WriteLine($"Control plane:  {(s.Enabled ? "on" : "off")}{(answers ? ", answering" : s.Enabled ? ", not answering: vMac-M's service is not running (vmacmsrvctl service install), and no \"vmacmsrvctl api run\"" : "")}");
                    Console.WriteLine($"Pipe:           \\\\.\\pipe\\{ControlPlane.PipeName}");
                    Console.WriteLine($"Port:           {(s.Port > 0 ? $"http://{s.Address}:{s.Port}, with the token (vmacmsrvctl api token)" : "none")}");
                    Console.WriteLine($"Jobs at once:   {s.MaxJobs}");
                    return 0;
                }
                case "enable":
                {
                    s.Enabled = true;
                    if (a.Has("port"))
                        s.Port = a.Int("port", ControlPlane.DefaultPort, 0, 65535);
                    if (a.Has("address"))
                    {
                        if (!System.Net.IPAddress.TryParse(a.Get("address"), out _))
                            throw new UsageException($"{a.Get("address")} is no IP address.");
                        s.Address = a.Get("address");
                    }
                    if (a.Has("max-jobs"))
                        s.MaxJobs = a.Int("max-jobs", 2, 1, 64);
                    if (string.IsNullOrEmpty(s.Token))
                        s.Token = ApiSettings.NewToken();
                    // The account that turns it on may open the pipe, also where the service hosts it.
                    using (var self = WindowsIdentity.GetCurrent())
                        if (!s.PipeUsers.Contains(self.User.Value))
                            s.PipeUsers.Add(self.User.Value);
                    s.Save();
                    Console.WriteLine($"The control plane is on: the pipe \\\\.\\pipe\\{ControlPlane.PipeName}" +
                                      (s.Port > 0 ? $", and http://{s.Address}:{s.Port} with the token of \"vmacmsrvctl api token\"." : "."));
                    if (s.Port > 0 && s.Address != "127.0.0.1" && s.Address != "::1")
                        Console.WriteLine("The port carries plain HTTP: keep it to a network you trust, or put a TLS proxy before it.");
                    Console.WriteLine(Service.State == "running" || Answers()
                        ? "vMac-M's service takes the change within seconds."
                        : "It answers while vMac-M's service runs (vmacmsrvctl service install), or in a terminal: vmacmsrvctl api run");
                    return 0;
                }
                case "disable":
                    s.Enabled = false;
                    s.Save();
                    Console.WriteLine("The control plane is off. Jobs it runs stop, and their VMs are deleted.");
                    return 0;
                case "token":
                    if (a.Has("new") || string.IsNullOrEmpty(s.Token))
                    {
                        s.Token = ApiSettings.NewToken();
                        s.Save();
                    }
                    Console.WriteLine(s.Token);
                    return 0;
                case "run":
                {
                    if (!s.Enabled)
                        throw new VMacException("The control plane is off: \"vmacmsrvctl api enable\" turns it on.");
                    if (Answers())
                        throw new VMacException("The control plane answers already: in vMac-M's service, or in another terminal.");
                    Log.Echo = Console.WriteLine;
                    using (var hosts = new ServiceHosts(false, true, text => Console.WriteLine(text)))
                    {
                        hosts.Start();
                        if (!hosts.ApiRuns)
                            throw new VMacException(hosts.ApiError ?? "The control plane did not start.");
                        Console.WriteLine("The control plane runs in this terminal. Ctrl+C ends it; its jobs stop, and their VMs are deleted.");
                        CtrlC().WaitHandle.WaitOne();
                        Console.WriteLine("Stopping the control plane.");
                    }
                    return 0;
                }
                case "request":
                {
                    string method = (a.Positional.Count > 1 ? a.Positional[1] : throw new UsageException("api request takes a method and a path: vmacmsrvctl api request GET /v1/vms")).ToUpperInvariant();
                    string path = a.Positional.Count > 2 ? a.Positional[2] : throw new UsageException("api request takes a method and a path: vmacmsrvctl api request GET /v1/vms");
                    byte[] body = a.Get("body-file") != null ? File.ReadAllBytes(a.Get("body-file")) : a.Get("body") != null ? Encoding.UTF8.GetBytes(a.Get("body")) : null;
                    using (Stream stdout = Console.OpenStandardOutput())
                    {
                        HttpPipeClient.Answer answer = Ask(method, path, body, (b, n) =>
                        {
                            stdout.Write(b, 0, n);
                            stdout.Flush();
                        }, CtrlC());
                        stdout.Write(answer.Body, 0, answer.Body.Length);
                        stdout.Flush();
                        return answer.Status >= 200 && answer.Status < 300 ? 0 : 1;
                    }
                }
                default:
                    throw new UsageException("api takes " + string.Join(", ", ApiActions) + ".");
            }
        }
    }
}
