// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using VMacM.Cli;

namespace VMacM.Vmacmctl
{
    /// <summary>
    /// vmacmctl as GitLab Runner's custom executor. GitLab Runner on Windows takes a job and calls
    /// this for each of its parts: "config" says where the job's folders are, "prepare" makes a
    /// VM for the job from a template and starts it, "run" runs each of the job's scripts in
    /// macOS, and "cleanup" deletes the VM. "vmacmsrvctl runner gitlab-config" writes the lines
    /// of GitLab Runner's config.toml that name these calls.
    /// </summary>
    static class GitLabExecutor
    {
        /// <summary>The job's folders in macOS: the same for whichever account the template signs in.</summary>
        const string BuildsDir = "/Users/Shared/gitlab/builds", CacheDir = "/Users/Shared/gitlab/cache";

        public static void Register(Cli.Program p)
        {
            Command c = p.Add("gitlab-executor", "config|prepare|run|cleanup [--template NAME] [--user NAME] [--cpus N] [--memsize MB] [--standby] [SCRIPT STEP]",
                "Serves GitLab Runner's custom executor: each job runs in a new VM, a clone of a template, which goes when the job is done.",
                Run, ValueKind.Text);
            c.Opt("template", ValueKind.Template, "the template the job VMs are clones of; a job's variable VMACM_TEMPLATE names another", valueName: "NAME")
                .Opt("user", ValueKind.Text, "the macOS user the job runs as (the one the template signs in by itself)", valueName: "NAME")
                .Opt("cpus", ValueKind.Number, "processors for each job's VM (the template's)", valueName: "N")
                .Opt("memsize", ValueKind.Number, "memory for each job's VM in MB (the template's)", valueName: "MB")
                .Opt("standby", help: "take a VM that stands by for the template, where one does")
                .Opt("boot-timeout", ValueKind.Number, "seconds macOS may take to start (900)", valueName: "SECONDS");
        }

        static string Env(string name) => Environment.GetEnvironmentVariable(name);

        /// <summary>The exit code GitLab Runner takes as the job's own failure, or as a failure of the system that it may try again.</summary>
        static int BuildFailure => int.TryParse(Env("BUILD_FAILURE_EXIT_CODE"), out int c) ? c : 1;
        static int SystemFailure => int.TryParse(Env("SYSTEM_FAILURE_EXIT_CODE"), out int c) ? c : 2;

        /// <summary>The file that remembers a job's VM between the calls of one job.</summary>
        static string StateFile()
        {
            string job = Env("CUSTOM_ENV_CI_JOB_ID") ?? throw new VMacException("GitLab Runner gave no job (CUSTOM_ENV_CI_JOB_ID): this command is for its custom executor.");
            string name = $"{Env("CUSTOM_ENV_CI_RUNNER_ID") ?? "0"}-{Env("CUSTOM_ENV_CI_PROJECT_ID") ?? "0"}-{job}";
            foreach (char bad in Path.GetInvalidFileNameChars())
                name = name.Replace(bad, '_');
            string dir = Path.Combine(Paths.Data, "run", "gitlab");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, name + ".json");
        }

        static int Run(Args a)
        {
            string stage = a.Arg(0, "part: config, prepare, run or cleanup");
            try
            {
                switch (stage)
                {
                    case "config": return Config();
                    case "prepare": return Prepare(a);
                    case "run": return RunScript(a);
                    case "cleanup": return Cleanup();
                    default: throw new UsageException("gitlab-executor takes config, prepare, run or cleanup.");
                }
            }
            catch (VMacException e)
            {
                Console.Error.WriteLine("vMac-M: " + e.Message);
                return SystemFailure;
            }
            catch (OperationCanceledException)
            {
                return SystemFailure;
            }
        }

        static int Config()
        {
            Output.Json(new Dictionary<string, object>
            {
                ["driver"] = new Dictionary<string, object> { ["name"] = "vMac-M", ["version"] = typeof(Vm).Assembly.GetName().Version.ToString() },
                ["builds_dir"] = BuildsDir,
                ["cache_dir"] = CacheDir,
                ["builds_dir_is_shared"] = false,
                ["shell"] = "bash",
            });
            return 0;
        }

        static int Prepare(Args a)
        {
            string file = StateFile();
            string template = Env("CUSTOM_ENV_VMACM_TEMPLATE") ?? a.Get("template") ??
                              throw new VMacException("No template is named: give gitlab-executor --template NAME in config.toml, or the job a variable VMACM_TEMPLATE.");
            Vm source = Jobs.Source(template);
            Jobs.Sweep(text => Console.Error.WriteLine(text));
            CancellationToken cancel = Program.CtrlC();
            string label = $"GitLab job {Env("CUSTOM_ENV_CI_JOB_ID")} of {Env("CUSTOM_ENV_CI_PROJECT_PATH") ?? "project " + Env("CUSTOM_ENV_CI_PROJECT_ID")}";
            Vm vm = null;
            string user = null;
            var started = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (a.Has("standby") && (vm = VMacM.Standby.Take(source, a.Get("user"))) != null)
                    user = vm.Settings.Job.User ?? "root";
                else
                {
                    Console.WriteLine($"vMac-M: making a VM for this job from {source.DisplayName}");
                    vm = Jobs.Create(source, "job", a.Int("cpus", 0, 1, Environment.ProcessorCount), a.Int("memsize", 0, 4096, 1 << 20), label);
                }
                File.WriteAllText(file, Json.Write(new Dictionary<string, object> { ["vm"] = vm.Name }));
                if (user == null)
                    user = Jobs.Boot(vm, a.Get("user"), a.Int("boot-timeout", 900, 30, 7200), null, cancel);
                GuestRun.Must(vm, "Making the job's folders", GuestCommand.Shell(
                    "g=$(/usr/bin/id -gn \"$1\") && /bin/mkdir -p \"$2\" \"$3\" && /usr/sbin/chown -R \"$1:$g\" \"$(/usr/bin/dirname \"$2\")\"", user, BuildsDir, CacheDir), 120, cancel);
                // The job's later calls are other programs. Up to here the VM was this program's; from here on it is the
                // job's, whose record is the file: "cleanup" deletes both, and a sweep takes a VM whose record is gone.
                vm.Reload();
                vm.Settings.Job.Kind = "gitlab";
                vm.Settings.Job.State = file;
                vm.Save();
                File.WriteAllText(file, Json.Write(new Dictionary<string, object> { ["vm"] = vm.Name, ["user"] = user }));
                Console.WriteLine($"vMac-M: {vm.Name} is ready after {started.Elapsed.TotalSeconds:0} seconds; the job runs as {user}");
                return 0;
            }
            catch
            {
                if (vm != null)
                {
                    try
                    {
                        Jobs.Destroy(vm);
                    }
                    catch (VMacException e)
                    {
                        Console.Error.WriteLine("vMac-M: " + e.Message);
                    }
                }
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                }
                throw;
            }
        }

        static (Vm Vm, string User) Remembered()
        {
            string file = StateFile();
            if (!File.Exists(file))
                throw new VMacException("This job has no VM: its \"prepare\" did not run, or did not get through.");
            Dictionary<string, object> d = Json.Parse(File.ReadAllText(file));
            Vm vm = Vm.Find(d.Str("vm")) ?? throw new VMacException($"The job's VM {d.Str("vm")} is gone.");
            return (vm, d.Str("user") ?? "root");
        }

        static int RunScript(Args a)
        {
            string script = a.Positional.Count > 1 ? a.Positional[1] : throw new UsageException("gitlab-executor run takes the script's file and the step's name.");
            string stage = a.Positional.Count > 2 ? a.Positional[2] : "script";
            if (!File.Exists(script))
                throw new VMacException($"GitLab Runner's script {script} is not there.");
            var (vm, user) = Remembered();
            if (!vm.IsRunning)
                throw new VMacException($"The job's VM {vm.Name} no longer runs.");
            // GitLab Runner writes the script for bash; it holds the job's variables, and goes to macOS as a file of the user's.
            string text = File.ReadAllText(script).Replace("\r\n", "\n");
            string inMac = "/private/tmp/vmac-m-gitlab-" + Guid.NewGuid().ToString("n") + ".sh";
            using (var qga = new QgaClient(vm, 30000))
            {
                qga.WriteFile(inMac, new System.Text.UTF8Encoding(false).GetBytes(text), "0700");
                if (user != "root")
                    qga.MustShell($"/usr/sbin/chown {QgaClient.ShellQuote(user)} {inMac}", "Handing the script to " + user);
            }
            var command = new GuestCommand("/bin/bash", inMac) { User = user };
            Stream stdout = Console.OpenStandardOutput(), stderr = Console.OpenStandardError();
            GuestResult r;
            try
            {
                r = GuestRun.Run(vm, command, 7 * 86400, Program.CtrlC(),
                    (b, n) =>
                    {
                        stdout.Write(b, 0, n);
                        stdout.Flush();
                    },
                    (b, n) =>
                    {
                        stderr.Write(b, 0, n);
                        stderr.Flush();
                    });
            }
            finally
            {
                try
                {
                    using (var qga = new QgaClient(vm, 15000))
                        qga.Shell($"/bin/rm -f {inMac}", 30000);
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
                {
                }
            }
            if (r.ExitCode != 0)
            {
                Log.Info($"{vm.Name}: GitLab step {stage} ended with {r.ExitCode}");
                return BuildFailure;
            }
            return 0;
        }

        static int Cleanup()
        {
            string file = StateFile();
            if (!File.Exists(file))
                return 0;
            Dictionary<string, object> d = Json.Parse(File.ReadAllText(file));
            if (Vm.Find(d.Str("vm") ?? "") is Vm vm && vm.Settings.Job != null)
                Jobs.Destroy(vm);
            File.Delete(file);
            return 0;
        }
    }
}
