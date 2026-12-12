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
    /// vmacmctl's commands for build agents: a job in a VM of its own that goes when the job is
    /// done, the VMs that stand by for jobs, and the signing options several commands share.
    /// </summary>
    static class JobCommands
    {
        public static void Register(Cli.Program p)
        {
            Command run = p.Add("run-job", "TEMPLATE [OPTIONS] [--script FILE | COMMAND [ARG...]]",
                "Runs a script or command in a new VM, a linked clone of a template or shut-down VM, brings its artifacts to Windows " +
                "and deletes the VM. Jobs of one template run side by side. The exit code is the job's.",
                RunJob, ValueKind.VmOrTemplate);
            run.Opt("script", ValueKind.File, "a script file of Windows to run in macOS, in place of a command", valueName: "FILE")
                .Opt("user", ValueKind.Text, "the macOS user the job runs as (the one macOS signs in by itself, else root)", valueName: "NAME")
                .Opt("env", ValueKind.Text, "an environment variable for the job; repeatable", valueName: "NAME=VALUE", repeatable: true)
                .Opt("pass-env", ValueKind.Text, "pass a variable of this terminal on to the job, such as a secret of the build agent; repeatable", valueName: "NAME", repeatable: true)
                .Opt("cd", ValueKind.Text, "the folder of macOS the job runs in (its own folder, ~/vmac-job)", valueName: "FOLDER")
                .Opt("copy", ValueKind.Text, "a file or folder of Windows the job starts with, and where in macOS it goes (the job's folder); repeatable",
                    valueName: "PATH[=MACPATH]", repeatable: true)
                .Opt("artifact", ValueKind.Text, "a file or folder of macOS to bring back, with * and ? where wanted; repeatable", valueName: "MACPATH", repeatable: true)
                .Opt("out", ValueKind.Folder, "the folder of Windows the artifacts go to (artifacts\\JOB)", valueName: "FOLDER")
                .Opt("results", ValueKind.Folder, "a folder of Windows the job writes while it runs: macOS has it at $VMACM_RESULTS", valueName: "FOLDER")
                .Opt("timeout", ValueKind.Number, "seconds before the job is stopped (3600)", valueName: "SECONDS")
                .Opt("boot-timeout", ValueKind.Number, "seconds macOS may take to start (600)", valueName: "SECONDS")
                .Opt("cpus", ValueKind.Number, "processors for the job's VM (the template's)", valueName: "N")
                .Opt("memsize", ValueKind.Number, "memory for the job's VM in MB (the template's)", valueName: "MB")
                .Opt("keep", help: "keep the job's VM, shut down, to look at it: never, where the job failed, or always (never)",
                    choices: new[] { "never", "failed", "always" })
                .Opt("standby", help: "take a VM that stands by for the template, where one does (vmacmctl standby)")
                .Opt("label", ValueKind.Text, "a note for the job's VM, such as the build's number", valueName: "TEXT")
                .Opt("quiet", help: "no lines about the job's steps", shortName: "q")
                .Opt("json", help: "the job's result as JSON, on the last line", shortName: "j");
            SigningOpts(run);
            run.RestIsCommand = true;

            p.Add("standby", "TEMPLATE [--count N] [--simulator DEVICE]... [--user NAME] [--cpus N] [--memsize MB]",
                    "Prepares VMs that stand by for jobs of a template: started, signed in, with simulated devices running, and paused. " +
                    "\"vmacmctl run-job TEMPLATE --standby\" takes one and runs within seconds.",
                    StandbyPrepare, ValueKind.VmOrTemplate)
                .Opt("count", ValueKind.Number, "how many should stand by (1)", valueName: "N")
                .Opt("simulator", ValueKind.Text, "a simulated device that runs in each, by name or ID; repeatable", valueName: "DEVICE", repeatable: true)
                .Opt("user", ValueKind.Text, "the macOS user that is signed in (the one macOS signs in by itself)", valueName: "NAME")
                .Opt("cpus", ValueKind.Number, "processors for each (the template's)", valueName: "N")
                .Opt("memsize", ValueKind.Number, "memory for each in MB (the template's)", valueName: "MB");

            p.Add("standby-list", "[-j]", "Lists the VMs that stand by for jobs.", StandbyList)
                .Opt("json", help: "JSON", shortName: "j");

            p.Add("standby-remove", "[TEMPLATE]", "Turns off and deletes the VMs that stand by: a template's, or all.", StandbyRemove, ValueKind.VmOrTemplate);

            p.Add("simulator-warm", "TEMPLATE --device DEVICE... [--user NAME] [--standby N] [--cpus N] [--memsize MB]",
                    "Starts simulated devices once inside a template, so that its clones start them in a fraction of the first start's minutes. " +
                    "With --standby, VMs stand by with the devices running: a job's UI tests begin within seconds.",
                    SimulatorWarm, ValueKind.VmOrTemplate)
                .Opt("device", ValueKind.Text, "a simulated device, by name or ID; repeatable", valueName: "DEVICE", repeatable: true)
                .Opt("user", ValueKind.Text, "the macOS user whose devices they are (the one macOS signs in by itself)", valueName: "NAME")
                .Opt("standby", ValueKind.Number, "how many VMs stand by afterwards, with the devices running (0)", valueName: "N")
                .Opt("cpus", ValueKind.Number, "processors for each standby VM (the template's)", valueName: "N")
                .Opt("memsize", ValueKind.Number, "memory for each standby VM in MB (the template's)", valueName: "MB");

            p.Add("build", "[-f FILE] [--check] [--fresh] [--replace] [--template on|off] [--env NAME=VALUE]... [--pass-env NAME]...",
                    "Builds a template from a vmacfile: macOS from an IPSW or a clone, an account, settings, Xcode, simulator runtimes, " +
                    "Homebrew packages, a CI runner and scripts of its own. A build that stopped goes on from its step when the command runs again.",
                    Build)
                .Opt("file", ValueKind.File, "the vmacfile (vmacfile.yaml in this folder)", "f", valueName: "FILE")
                .Opt("check", help: "read the vmacfile and list the steps, and build nothing")
                .Opt("fresh", help: "discard a build of this name that stopped, and start over")
                .Opt("replace", help: "put the new template in the place of one of the same name, once it is built")
                .Opt("template", ValueKind.OnOff, "seal the result as a template (on), or leave a VM (off); the vmacfile's \"template\" where not given")
                .Opt("env", ValueKind.Text, "an environment variable for the steps; repeatable", valueName: "NAME=VALUE", repeatable: true)
                .Opt("pass-env", ValueKind.Text, "pass a variable of this terminal on to the steps; repeatable", valueName: "NAME", repeatable: true)
                .Opt("json", help: "the result as JSON, on the last line", shortName: "j");

            p.Add("runner-install", "VM github|gitlab [--version VERSION] [--user NAME]",
                    "Puts the runner program of GitHub Actions or GitLab into a running VM: macOS downloads it and checks it against its maker's SHA-256 sum.",
                    RunnerInstall, ValueKind.Vm, ValueKind.Text)
                .Opt("version", ValueKind.Text, "the version, such as 2.339.0 (the newest)", valueName: "VERSION")
                .Opt("user", ValueKind.Text, "github: the macOS user it belongs to (the one signed in at the Mac)", valueName: "NAME");
        }

        // ------------------------------------------------------------------ simulator-warm

        /// <summary>
        /// A word beyond those a command takes is a mistake more often than not: a device's name
        /// written without quotes, for one.
        /// </summary>
        internal static void NoMore(Args a, int count)
        {
            if (a.Positional.Count > count)
                throw new UsageException($"\"{a.Positional[count]}\" is a word too many. A value with spaces goes in quotes: --device \"iPhone 17\".");
        }

        static int SimulatorWarm(Args a)
        {
            NoMore(a, 1);
            string name = a.Arg(0, "TEMPLATE");
            Vm source = Vm.Find(name, true) ?? Vm.Find(name) ?? throw new VMacException($"There is no template or VM named {name}.");
            List<string> devices = a.All("device");
            int standby = a.Int("standby", 0, 0, 16);
            CancellationToken cancel = Program.CtrlC();
            var started = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                Vm warm = VMacM.Standby.WarmTemplate(source, a.Get("user"), devices, text => Console.Error.WriteLine(text), cancel);
                Console.WriteLine($"{warm.DisplayName} has {string.Join(", ", devices)} prepared after {(int)started.Elapsed.TotalMinutes} min {started.Elapsed.Seconds} s: " +
                                  "its clones start them without the first start's work.");
                for (int i = 0; i < standby; i++)
                    VMacM.Standby.Prepare(warm, a.Get("user"), devices, a.Int("cpus", 0, 1, Environment.ProcessorCount), a.Int("memsize", 0, 4096, 1 << 20), 1800,
                        text => Console.Error.WriteLine(text), cancel);
                if (standby > 0)
                    Console.WriteLine($"{standby} {(standby == 1 ? "VM stands" : "VMs stand")} by with {(devices.Count == 1 ? "the device" : "the devices")} running: " +
                                      $"\"vmacmctl run-job {warm.Name} --standby\" takes one.");
                return 0;
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Stopped.");
                return 130;
            }
        }

        // ------------------------------------------------------------------ build

        static int Build(Args a)
        {
            NoMore(a, 0);
            string file = a.Get("file") ?? "vmacfile.yaml";
            if (!File.Exists(file) && !a.Has("file"))
                throw new VMacException("There is no vmacfile.yaml in this folder. -f FILE names another; docs\\GUIDE.md shows what one holds.");
            Vmacfile f = Vmacfile.Load(file);
            if (a.Has("check"))
            {
                Console.WriteLine($"{Path.GetFileName(f.File)} builds the {(a.Switch("template") ?? f.Template ? "template" : "VM")} {f.Name}:");
                int n = 0;
                foreach (string line in f.Plan())
                    Console.WriteLine($"{++n,3}. {line}");
                return 0;
            }
            var o = new BuildOptions { Fresh = a.Has("fresh"), Replace = a.Has("replace"), Template = a.Switch("template") };
            foreach (string e in a.All("env"))
            {
                var pair = VariableOf(e);
                o.Env[pair.Key] = pair.Value;
            }
            foreach (string name in a.All("pass-env"))
                o.Env[name] = Environment.GetEnvironmentVariable(name) ??
                              throw new VMacException($"The environment variable {name}, which --pass-env names, is not set here." + Wsl.VariableHint(name));
            var started = System.Diagnostics.Stopwatch.StartNew();
            o.Status = text => Console.WriteLine(text);
            Stream stdout = Console.OpenStandardOutput();
            o.Output = (b, n) =>
            {
                stdout.Write(b, 0, n);
                stdout.Flush();
            };
            Vm made;
            try
            {
                made = Provisioner.Build(f, o, Program.CtrlC());
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Stopped. The same command goes on with the build from the step that stopped; --fresh starts over.");
                return 130;
            }
            catch (VMacException e)
            {
                Console.Error.WriteLine(e.Message);
                Console.Error.WriteLine("The build stopped. Once the reason is gone, the same command goes on from this step; --fresh starts over.");
                return 1;
            }
            Console.WriteLine($"Built in {(int)started.Elapsed.TotalMinutes} min {started.Elapsed.Seconds} s.");
            if (a.Has("json"))
                Output.Json(new Dictionary<string, object>
                {
                    ["name"] = made.Name, ["template"] = made.IsTemplate, ["folder"] = made.Dir, ["seconds"] = Math.Round(started.Elapsed.TotalSeconds),
                });
            return 0;
        }

        static int RunnerInstall(Args a)
        {
            NoMore(a, 2);
            Vm vm = Vm.Get(a.Arg(0, "VM"));
            if (!vm.IsRunning)
                throw new VMacException($"{vm.DisplayName} is not running. \"vmacmctl start {vm.Name}\" starts it.");
            string kind = a.Arg(1, "github or gitlab").ToLowerInvariant();
            CancellationToken cancel = Program.CtrlC();
            try
            {
                if (kind == "github")
                {
                    string user = a.Get("user") ?? GuestRun.ConsoleUser(vm) ?? GuestRun.AutoLoginUser(vm) ??
                                  throw new VMacException("No one is signed in at the Mac: name the user the runner belongs to with --user.");
                    string version = RunnerSoftware.InstallGitHub(vm, user, a.Get("version"), text => Console.Error.WriteLine(text), null, cancel);
                    Console.WriteLine($"GitHub Actions runner {version} is in {vm.DisplayName}, in ~{user}/{RunnerSoftware.GitHubFolder}.");
                }
                else if (kind == "gitlab")
                {
                    string version = RunnerSoftware.InstallGitLab(vm, a.Get("version"), text => Console.Error.WriteLine(text), null, cancel);
                    Console.WriteLine($"GitLab Runner {version} is in {vm.DisplayName}, at {RunnerSoftware.GitLabProgram}.");
                }
                else
                    throw new UsageException("runner-install takes github or gitlab after the VM.");
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Stopped.");
                return 130;
            }
            return 0;
        }

        // ------------------------------------------------------------------ signing

        /// <summary>The signing options, the same for every command that builds or runs something in macOS.</summary>
        public static Command SigningOpts(Command c) =>
            c.Opt("keychain-cert", ValueKind.Text,
                    "a signing certificate for this run alone, in a keychain made for it and deleted after it: a .p12 file, the name of an " +
                    "environment variable with the file in Base64, or auto for VMACM_CERTIFICATE; repeatable", valueName: "FILE|NAME|auto", repeatable: true)
                .Opt("keychain-cert-password", ValueKind.Text,
                    "the name of the environment variable with the certificates' password (NAME_PASSWORD after a certificate's variable, else P12_PASSWORD)",
                    valueName: "NAME")
                .Opt("provisioning-profile", ValueKind.Text,
                    "a provisioning profile for this run alone: a file, or the name of an environment variable with it in Base64; repeatable",
                    valueName: "FILE|NAME", repeatable: true);

        /// <summary>The signing options of a command line, or null where it has none.</summary>
        public static SigningOptions SigningOf(Args a)
        {
            var o = new SigningOptions { Password = a.Get("keychain-cert-password") };
            o.Certificates.AddRange(a.All("keychain-cert"));
            o.Profiles.AddRange(a.All("provisioning-profile"));
            if (!o.Any)
            {
                if (o.Password != null)
                    throw new UsageException("--keychain-cert-password goes with --keychain-cert.");
                return null;
            }
            return o;
        }

        // ------------------------------------------------------------------ run-job

        static KeyValuePair<string, string> VariableOf(string text)
        {
            int eq = text.IndexOf('=');
            if (eq <= 0)
                throw new UsageException($"--env takes NAME=VALUE, not \"{text}\".");
            return new KeyValuePair<string, string>(text.Substring(0, eq), text.Substring(eq + 1));
        }

        /// <summary>PATH or PATH=MACPATH: a path of Windows may hold a colon and none holds an equals sign after its drive.</summary>
        static KeyValuePair<string, string> CopyOf(string text)
        {
            int eq = text.LastIndexOf('=');
            if (eq > 0 && !File.Exists(text) && !Directory.Exists(text))
                return new KeyValuePair<string, string>(text.Substring(0, eq), text.Substring(eq + 1));
            return new KeyValuePair<string, string>(text, null);
        }

        static int RunJob(Args a)
        {
            var o = new JobOptions
            {
                Source = a.Arg(0, "TEMPLATE"),
                Label = a.Get("label"),
                ScriptFile = a.Get("script"),
                User = a.Get("user"),
                Cwd = a.Get("cd"),
                Out = a.Get("out"),
                Results = a.Get("results"),
                TimeoutSeconds = a.Int("timeout", 3600, 1, 7 * 86400),
                BootTimeoutSeconds = a.Int("boot-timeout", 600, 30, 7200),
                Cpus = a.Int("cpus", 0, 1, Environment.ProcessorCount),
                MemoryMiB = a.Int("memsize", 0, 4096, 1 << 20),
                Keep = a.Get("keep", "never"),
                Standby = a.Has("standby"),
                Signing = SigningOf(a),
            };
            o.Command.AddRange(a.Rest);
            if (o.ScriptFile != null && o.Command.Count > 0)
                throw new UsageException("Give the job a script (--script FILE) or a command, not both.");
            if (o.ScriptFile == null && o.Command.Count == 0)
                throw new UsageException("Give the job a script (--script FILE) or a command: vmacmctl run-job TEMPLATE xcodebuild -version");
            foreach (string e in a.All("env"))
            {
                var pair = VariableOf(e);
                o.Env[pair.Key] = pair.Value;
            }
            foreach (string name in a.All("pass-env"))
                o.Env[name] = Environment.GetEnvironmentVariable(name) ??
                              throw new VMacException($"The environment variable {name}, which --pass-env names, is not set here." + Wsl.VariableHint(name));
            o.Copies.AddRange(a.All("copy").Select(CopyOf));
            o.Artifacts.AddRange(a.All("artifact"));
            if (o.Out != null && o.Artifacts.Count == 0)
                throw new UsageException("--out goes with --artifact, which names what to bring back.");

            bool quiet = a.Has("quiet");
            if (!quiet)
                o.Status = text => Console.Error.WriteLine(text);
            // What the job prints, as it prints it.
            Stream stdout = Console.OpenStandardOutput(), stderr = Console.OpenStandardError();
            o.Output = (b, n) =>
            {
                stdout.Write(b, 0, n);
                stdout.Flush();
            };
            o.Errors = (b, n) =>
            {
                stderr.Write(b, 0, n);
                stderr.Flush();
            };
            JobResult r;
            try
            {
                r = Jobs.Run(o, Program.CtrlC());
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Stopped: the job ended in macOS, and its VM is deleted.");
                return 130;
            }
            if (r.TimedOut)
                Console.Error.WriteLine($"The job ran longer than {o.TimeoutSeconds} seconds and was stopped.");
            if (!quiet)
            {
                string artifacts = o.Artifacts.Count == 0 ? "" : $", {r.Artifacts.Count} {(r.Artifacts.Count == 1 ? "file" : "files")} in {r.Out}";
                Console.Error.WriteLine($"The job ended with {r.ExitCode} after {r.TotalSeconds:0} seconds " +
                                        $"({(r.FromStandby ? "standby" : $"start {r.CloneSeconds + r.BootSeconds:0}")}, run {r.RunSeconds:0}){artifacts}.");
            }
            if (a.Has("json"))
                Output.Json(r.ToJson());
            return r.ExitCode;
        }

        // ------------------------------------------------------------------ standby

        static int StandbyPrepare(Args a)
        {
            NoMore(a, 1);
            Vm source = Jobs.Source(a.Arg(0, "TEMPLATE"));
            int count = a.Int("count", 1, 1, 16);
            List<string> devices = a.All("simulator");
            string user = a.Get("user");
            CancellationToken cancel = Program.CtrlC();
            VMacM.Standby.Sweep(text => Console.Error.WriteLine(text));
            try
            {
                int made = 0;
                while (true)
                {
                    // Ones that fit: the same user, and every device asked for.
                    int ready = VMacM.Standby.All(source).Count(v => VMacM.Standby.IsReady(v) &&
                        (user == null || v.Settings.Job.User == user) && devices.All(d => v.Settings.Job.Simulators.Contains(d)));
                    if (ready >= count)
                        break;
                    VMacM.Standby.Prepare(source, user, devices, a.Int("cpus", 0, 1, Environment.ProcessorCount), a.Int("memsize", 0, 4096, 1 << 20), 1800,
                        text => Console.Error.WriteLine(text), cancel);
                    made++;
                }
                Console.WriteLine(made == 0
                    ? $"{count} {(count == 1 ? "VM stands" : "VMs stand")} by for {source.DisplayName} already."
                    : $"{count} {(count == 1 ? "VM stands" : "VMs stand")} by for {source.DisplayName}: \"vmacmctl run-job {source.Name} --standby\" takes one.");
                return 0;
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Stopped: the VM that was being prepared is deleted.");
                return 130;
            }
        }

        static int StandbyList(Args a)
        {
            NoMore(a, 0);
            var rows = new List<Dictionary<string, object>>();
            foreach (Vm vm in VMacM.Standby.All().OrderBy(v => v.Settings.Job.Source).ThenBy(v => v.Name))
            {
                JobMark j = vm.Settings.Job;
                string state = VMacM.Standby.IsReady(vm) ? "ready" : j.Ready == null && j.OwnerRuns ? "preparing" : "stopped";
                rows.Add(new Dictionary<string, object>
                {
                    ["name"] = vm.Name, ["template"] = j.Source, ["state"] = state, ["user"] = j.User ?? "",
                    ["simulators"] = j.Simulators.ToArray(), ["ready"] = VMacM.Standby.ReadySince(j) ?? "", ["memoryMB"] = vm.MemoryMiB, ["cpus"] = vm.Cpus,
                });
            }
            if (a.Has("json"))
            {
                Output.Json(rows);
                return 0;
            }
            if (rows.Count == 0)
            {
                Console.WriteLine("No VM stands by. \"vmacmctl standby TEMPLATE\" prepares one.");
                return 0;
            }
            Output.Table(new[] { "NAME", "TEMPLATE", "STATE", "USER", "SIMULATORS", "MEMORY", "READY SINCE" },
                rows.Select(r => (IList<string>)new[]
                {
                    (string)r["name"], (string)r["template"], (string)r["state"], (string)r["user"], string.Join(", ", (string[])r["simulators"]),
                    ((long)r["memoryMB"] / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " GB", Since((string)r["ready"]),
                }));
            return 0;
        }

        static string Since(string utc)
        {
            if (!DateTime.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime t))
                return "";
            TimeSpan age = DateTime.UtcNow - t;
            return age.TotalMinutes < 1 ? "just now" : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} min" :
                age.TotalDays < 1 ? $"{(int)age.TotalHours} h {age.Minutes} min" : $"{(int)age.TotalDays} d";
        }

        static int StandbyRemove(Args a)
        {
            NoMore(a, 1);
            Vm source = a.Positional.Count > 0 ? Vm.Find(a.Positional[0], true) ?? Vm.Find(a.Positional[0]) ??
                                                 throw new VMacException($"There is no template or VM named {a.Positional[0]}.") : null;
            int gone = VMacM.Standby.Remove(source);
            Console.WriteLine(gone == 0 ? "No VM stood by." : $"{gone} standby {(gone == 1 ? "VM is" : "VMs are")} turned off and deleted.");
            return 0;
        }
    }
}
