// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace VMacM
{
    /// <summary>One job: what to run in a clone of a template, and what to bring back.</summary>
    public sealed class JobOptions
    {
        /// <summary>The template, or the shut-down VM, the job's VM is a linked clone of.</summary>
        public string Source;
        /// <summary>A note for the job's VM, such as the build it belongs to.</summary>
        public string Label;
        /// <summary>The command, as a program and its arguments; one word runs in the shell.</summary>
        public List<string> Command = new List<string>();
        /// <summary>Or a script: a file of Windows, or its text.</summary>
        public string ScriptFile;
        public string ScriptText;
        /// <summary>The macOS user the job runs as; null: the user macOS signs in by itself, else root.</summary>
        public string User;
        public Dictionary<string, string> Env = new Dictionary<string, string>();
        /// <summary>The folder of macOS the job runs in; null: the job's own folder.</summary>
        public string Cwd;
        /// <summary>Files and folders of Windows the job starts with, each with its place in macOS (null: the job's folder).</summary>
        public List<KeyValuePair<string, string>> Copies = new List<KeyValuePair<string, string>>();
        /// <summary>What comes back: paths of macOS, with * and ?, from the job's folder where they are not whole paths.</summary>
        public List<string> Artifacts = new List<string>();
        /// <summary>The folder of Windows the artifacts go to.</summary>
        public string Out;
        /// <summary>A folder of Windows the job writes while it runs: macOS has it at the path in VMACM_RESULTS.</summary>
        public string Results;
        public int TimeoutSeconds = 3600;
        public int BootTimeoutSeconds = 600;
        public int Cpus, MemoryMiB;
        /// <summary>never, failed or always: whether the job's VM stays, shut down, after the job.</summary>
        public string Keep = "never";
        public SigningOptions Signing;
        /// <summary>Takes a VM that stands by for the template where there is one (Standby).</summary>
        public bool Standby;
        public Action<string> Status;
        public Action<byte[], int> Output, Errors;
    }

    public sealed class JobResult
    {
        public string Job { get; set; }
        public string Source { get; set; }
        public string User { get; set; }
        public int ExitCode { get; set; } = -1;
        public bool TimedOut { get; set; }
        public bool Kept { get; set; }
        public bool FromStandby { get; set; }
        public double CloneSeconds { get; set; }
        public double BootSeconds { get; set; }
        /// <summary>The job's folder and the files it starts with</summary>
        public double PrepareSeconds { get; set; }
        public double RunSeconds { get; set; }
        public double ArtifactSeconds { get; set; }
        public double TotalSeconds { get; set; }
        public string Out { get; set; }
        public List<string> Artifacts { get; set; } = new List<string>();

        /// <summary>The result as the commands and the control plane print it.</summary>
        public Dictionary<string, object> ToJson() => new Dictionary<string, object>
        {
            ["job"] = Job, ["template"] = Source, ["user"] = User, ["exitCode"] = ExitCode, ["timedOut"] = TimedOut, ["kept"] = Kept,
            ["fromStandby"] = FromStandby,
            ["seconds"] = new Dictionary<string, object>
            {
                ["clone"] = Math.Round(CloneSeconds, 1), ["start"] = Math.Round(BootSeconds, 1), ["prepare"] = Math.Round(PrepareSeconds, 1),
                ["run"] = Math.Round(RunSeconds, 1),
                ["artifacts"] = Math.Round(ArtifactSeconds, 1), ["total"] = Math.Round(TotalSeconds, 1),
            },
            ["out"] = Out, ["artifacts"] = Artifacts.ToArray(),
        };
    }

    /// <summary>
    /// Jobs: each runs in a VM of its own, a linked clone of a template made in under a second,
    /// which is deleted when the job is done. Nothing a job does reaches the template or another
    /// job, so jobs of one template run side by side. The parts are public one by one for the
    /// programs that spread a job over several calls (GitLab's executor, the runners).
    /// </summary>
    public static class Jobs
    {
        /// <summary>The group the Control Center lists job VMs under.</summary>
        public const string Group = "Jobs";
        /// <summary>The share of a job's results folder, as macOS mounts it.</summary>
        public const string ResultsShare = "vmac-results";

        public static bool InSession0
        {
            get
            {
                using (Process self = Process.GetCurrentProcess())
                    return self.SessionId == 0;
            }
        }

        static string NewId()
        {
            var b = new byte[3];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(b);
            return string.Concat(b.Select(x => x.ToString("x2", CultureInfo.InvariantCulture)));
        }

        /// <summary>A template or a shut-down VM by its name: what a job's VM can be a clone of.</summary>
        public static Vm Source(string name)
        {
            Vm source = Vm.Find(name, true) ?? Vm.Find(name);
            if (source == null)
                throw new VMacException($"There is no template or VM named {name}. \"vmacmctl list -t\" lists the templates, \"vmacmctl list -a\" the VMs.");
            if (source.Settings.Job != null)
                throw new VMacException($"{source.DisplayName} is a job's VM itself. Name the template it came from: {source.Settings.Job.Source}.");
            if (!source.IsTemplate && !source.IsReady)
                throw new VMacException($"{source.DisplayName} is not installed yet.");
            if (!source.IsTemplate && source.IsRunning)
                throw new VMacException($"{source.DisplayName} runs. Jobs start from a template, or from a VM that is shut down: " +
                                        $"\"vmacmctl clone {source.Name} --name NAME --linked --template\" makes a template of it once it is off.");
            return source;
        }

        /// <summary>
        /// A new VM for a job: a linked clone of @source with nothing of the desktop in it (no
        /// clipboard, no USB devices, no shortcuts), marked as this program's.
        /// </summary>
        public static Vm Create(Vm source, string kind = "job", int cpus = 0, int memoryMiB = 0, string label = null, CancellationToken cancel = default)
        {
            string name = (kind == "standby" ? "standby-" : "job-") + NewId();
            Vm vm = Clones.LinkedCloneInTurn(source, name, 180, cancel);
            try
            {
                VmSettings s = vm.Settings;
                s.DisplayName = vm.Name;
                s.Description = string.IsNullOrWhiteSpace(label) ? $"A job of {source.DisplayName}" : label.Trim();
                s.Group = Group;
                s.StartupView = "headless";
                s.Autostart = "off";
                s.ShareClipboard = false;
                s.Notifications = "off";
                s.OpenInWindows = false;
                s.DragAndDrop = false;
                s.FileHistoryBackup = false;
                s.RollbackMode = false;
                s.UsbDevices.Clear();
                s.SmartCardReaders.Clear();
                s.Job = JobMark.Mine(kind, source.Name);
                vm.Save();
                var set = new List<string>();
                if (cpus > 0)
                    set.AddRange(new[] { "--cpus", Math.Min(cpus, Environment.ProcessorCount).ToString(CultureInfo.InvariantCulture) });
                if (memoryMiB > 0)
                    set.AddRange(new[] { "--memory", memoryMiB.ToString(CultureInfo.InvariantCulture) + "M" });
                if (set.Count > 0)
                    VmControl.Set(vm, set.ToArray());
                Log.Info($"{vm.Name}: a {kind} of {source.Name}");
                return vm;
            }
            catch
            {
                Destroy(vm);
                throw;
            }
        }

        /// <summary>
        /// Starts a job's VM with no window and waits until macOS answers and, where the job runs
        /// as the user macOS signs in by itself, until that user is signed in. Returns the user
        /// the job runs as: @user, else the one macOS signs in, else root.
        /// </summary>
        public static string Boot(Vm vm, string user, int timeoutSeconds, Action<string> status = null, CancellationToken cancel = default)
        {
            var started = Stopwatch.StartNew();
            cancel.ThrowIfCancellationRequested();
            Launcher.Start(vm, "headless", InSession0, status);
            status?.Invoke($"{vm.DisplayName}: waiting for macOS");
            GuestRun.WaitForMacos(vm, timeoutSeconds, cancel);
            string auto = GuestRun.AutoLoginUser(vm);
            string run = string.IsNullOrEmpty(user) ? auto ?? "root" : user;
            if (run != "root")
            {
                GuestResult known = GuestRun.Run(vm, new GuestCommand("/usr/bin/id", "-u", "--", run), 60, cancel);
                if (known.ExitCode != 0)
                    throw new VMacException($"macOS in {vm.DisplayName} has no user {run}.");
            }
            if (run != "root" && run == auto)
            {
                int left = Math.Max(30, timeoutSeconds - (int)started.Elapsed.TotalSeconds);
                status?.Invoke($"{vm.DisplayName}: waiting until {run} is signed in");
                if (!GuestRun.WaitForUser(vm, run, left, cancel))
                    status?.Invoke($"{run} is not signed in at the Mac after {timeoutSeconds} seconds: the job runs without the user's session.");
            }
            return run;
        }

        /// <summary>The job's own folder in macOS, made for @user: its commands run there by default.</summary>
        public static string Folder(Vm vm, string user, CancellationToken cancel = default)
        {
            string text = GuestRun.Must(vm, "Making the job's folder",
                new GuestCommand("/bin/sh", "-c", "d=\"$HOME/vmac-job\"; /bin/mkdir -p \"$d\" && cd \"$d\" && /bin/pwd -P") { User = user }, 120, cancel);
            string dir = text.Trim().Split('\n').Last().Trim();
            if (!dir.StartsWith("/", StringComparison.Ordinal))
                throw new VMacException($"macOS gave no folder for the job: {text.Trim()}");
            return dir;
        }

        /// <summary>Waits until macOS has the VM's transfer folder, which its tools mount a moment after it started.</summary>
        static void WaitForTransfer(Vm vm, CancellationToken cancel)
        {
            if (!Transfer.Has(vm))
                throw new VMacException($"{vm.DisplayName} has no transfer folder. Start it with this vMac-M once.");
            GuestResult r = GuestRun.Run(vm, GuestCommand.Shell(
                "i=0; while [ $i -lt 240 ]; do [ -d \"$1/in\" ] && [ -d \"$1/out\" ] && exit 0; sleep 0.5; i=$((i + 1)); done; exit 1", Transfer.MacRoot), 180, cancel);
            if (r.ExitCode != 0)
                throw new VMacException($"macOS in {vm.DisplayName} does not show the transfer folder, which carries files between Windows and macOS. " +
                                        $"vMac-M's tools may be missing in it: \"vmacmctl installtools\" puts them in, in the template.");
        }

        /// <summary>
        /// Copies files and folders of Windows into macOS, to @target: a folder where it ends in /
        /// or several come, else the new file's path. They belong to @owner.
        /// </summary>
        public static void CopyIn(Vm vm, IEnumerable<string> sources, string target, string owner, CancellationToken cancel = default)
        {
            List<string> all = sources.Select(Path.GetFullPath).ToList();
            foreach (string s in all)
                if (!File.Exists(s) && !Directory.Exists(s))
                    throw new VMacException($"There is no file {s}.");
            WaitForTransfer(vm, cancel);
            var (batch, macBatch) = Transfer.NewBatch(vm, true);
            try
            {
                List<string> made = Transfer.CopyIn(all, batch, _ => { }, () => cancel.IsCancellationRequested);
                cancel.ThrowIfCancellationRequested();
                const string script =
                    "dst=\"$1\"; owner=\"$2\"; shift 2\n" +
                    "group=$(/usr/bin/id -gn \"$owner\" 2>/dev/null) || { echo \"macOS has no user $owner\" >&2; exit 1; }\n" +
                    "case \"$dst\" in */) /bin/mkdir -p \"$dst\" || exit 1; /usr/sbin/chown \"$owner:$group\" \"$dst\";; esac\n" +
                    "[ $# -gt 1 ] && { /bin/mkdir -p \"$dst\" || exit 1; }\n" +
                    "for f in \"$@\"; do\n" +
                    "  if [ -d \"$dst\" ]; then t=\"${dst%/}/$(/usr/bin/basename \"$f\")\"; else t=\"$dst\"; fi\n" +
                    "  /bin/rm -rf \"$t\" && /bin/cp -Rp \"$f\" \"$t\" || exit 1\n" +
                    "  /usr/sbin/chown -R \"$owner:$group\" \"$t\" || exit 1\n" +
                    "done\n";
                var c = GuestCommand.Shell(script, target, string.IsNullOrEmpty(owner) ? "root" : owner);
                c.Argv.AddRange(made.Select(m => macBatch + "/" + Path.GetFileName(m)));
                GuestResult r = GuestRun.Run(vm, c, 6 * 3600, cancel);
                if (r.TimedOut || r.ExitCode != 0)
                    throw new VMacException($"macOS did not take the files: {r.All}");
            }
            finally
            {
                Transfer.Remove(batch);
            }
        }

        /// <summary>
        /// Copies what @patterns name in macOS into @windowsFolder: whole paths, or paths from
        /// @macFolder, with * and ? in them. Returns the files that arrived, and through @missing
        /// the patterns that matched nothing.
        /// </summary>
        public static List<string> CopyOut(Vm vm, IEnumerable<string> patterns, string macFolder, string windowsFolder, out List<string> missing,
            CancellationToken cancel = default)
        {
            missing = new List<string>();
            var wanted = patterns.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
            var arrived = new List<string>();
            if (wanted.Count == 0)
                return arrived;
            WaitForTransfer(vm, cancel);
            var (batch, macBatch) = Transfer.NewBatch(vm, false);
            try
            {
                // zsh matches a pattern kept in a variable (${~p}) and takes a name with spaces as one word.
                const string script =
                    "setopt NULL_GLOB\n" +
                    "out=$1; cd -- \"$2\" || exit 1; home=$3; shift 3\n" +
                    "for p in \"$@\"; do\n" +
                    "  case $p in \"~\"|\"~/\"*) p=\"$home${p#\\~}\";; esac\n" +
                    "  found=0\n" +
                    "  for f in ${~p}; do\n" +
                    "    [[ -e $f ]] || continue\n" +
                    "    /bin/cp -R -- \"$f\" \"$out/\" || exit 1\n" +
                    "    found=1\n" +
                    "  done\n" +
                    "  (( found )) || print -r -- \"missing: $p\"\n" +
                    "done\n";
                var c = new GuestCommand("/bin/zsh", "-f", "-c", script, "zsh", macBatch, macFolder ?? "/", macFolder ?? "/");
                c.Argv.AddRange(wanted);
                GuestResult r = GuestRun.Run(vm, c, 6 * 3600, cancel);
                if (r.TimedOut || r.ExitCode != 0)
                {
                    string why = r.All;
                    if (why.IndexOf("Operation not permitted", StringComparison.OrdinalIgnoreCase) >= 0)
                        why += ". macOS keeps a person's Desktop, Documents and Downloads from other programs: have the job write elsewhere.";
                    throw new VMacException($"macOS did not give the files: {why}");
                }
                foreach (string line in r.Text.Replace("\r", "").Split('\n'))
                    if (line.StartsWith("missing: ", StringComparison.Ordinal))
                        missing.Add(line.Substring(9));
                Directory.CreateDirectory(windowsFolder);
                foreach (string item in Directory.GetFileSystemEntries(batch))
                {
                    string target = Path.Combine(windowsFolder, Path.GetFileName(item));
                    MoveInto(item, target);
                    if (Directory.Exists(target))
                        arrived.AddRange(Directory.GetFiles(target, "*", SearchOption.AllDirectories));
                    else
                        arrived.Add(target);
                }
            }
            finally
            {
                Transfer.Remove(batch);
            }
            return arrived;
        }

        /// <summary>Moves a file or folder to @target, over what is there; a folder's files go into one that exists.</summary>
        static void MoveInto(string item, string target)
        {
            if (File.Exists(item))
            {
                if (File.Exists(target))
                    File.Delete(target);
                else if (Directory.Exists(target))
                    Directory.Delete(target, true);
                File.Copy(item, target);
                return;
            }
            Directory.CreateDirectory(target);
            foreach (string dir in Directory.GetDirectories(item, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(target, dir.Substring(item.Length).TrimStart('\\')));
            foreach (string file in Directory.GetFiles(item, "*", SearchOption.AllDirectories))
                File.Copy(file, Path.Combine(target, file.Substring(item.Length).TrimStart('\\')), true);
        }

        /// <summary>The command of a job as a program and its arguments: a script goes into macOS first.</summary>
        static List<string> CommandOf(Vm vm, JobOptions o, string user, out string scriptInMac)
        {
            scriptInMac = null;
            string text = o.ScriptText;
            if (o.ScriptFile != null)
            {
                if (!File.Exists(o.ScriptFile))
                    throw new VMacException($"There is no script {o.ScriptFile}.");
                text = File.ReadAllText(o.ScriptFile);
            }
            if (text != null)
            {
                if (o.Command.Count > 0)
                    throw new VMacException("A job runs a script or a command, not both.");
                // Scripts written on Windows: its line ends, and a byte order mark, mean nothing to a shell.
                text = text.Replace("\r\n", "\n").TrimStart('﻿');
                if (!text.EndsWith("\n", StringComparison.Ordinal))
                    text += "\n";
                scriptInMac = "/private/tmp/vmac-m-job-" + Guid.NewGuid().ToString("n") + ".sh";
                using (var qga = new QgaClient(vm, 30000))
                {
                    qga.WriteFile(scriptInMac, new UTF8Encoding(false).GetBytes(text), "0700");
                    if (user != "root")
                        qga.MustShell($"/usr/sbin/chown {QgaClient.ShellQuote(user)} {scriptInMac}", "Handing the script to " + user);
                }
                // A script that names its interpreter runs by it; any other in sh.
                return text.StartsWith("#!", StringComparison.Ordinal) ? new List<string> { scriptInMac } : new List<string> { "/bin/sh", scriptInMac };
            }
            if (o.Command.Count == 0)
                throw new VMacException("Give the job a script (--script FILE) or a command after --.");
            if (o.Command.Count == 1)
                return new List<string> { "/bin/sh", "-c", o.Command[0] };
            var argv = new List<string>();
            if (!o.Command[0].StartsWith("/", StringComparison.Ordinal))
                argv.Add("/usr/bin/env");
            argv.AddRange(o.Command);
            return argv;
        }

        /// <summary>
        /// Turns a job's VM off at once and deletes it. The template it came from keeps its disk
        /// as it is. A VM whose files Windows still holds is tried again for half a minute.
        /// </summary>
        public static void Destroy(Vm vm)
        {
            try
            {
                if (vm.IsRunning)
                    VmControl.Stop(vm, true);
            }
            catch (Exception e) when (e is VMacException || e is IOException)
            {
                Log.Warn($"{vm.Name}: {e.Message}");
            }
            var until = DateTime.UtcNow.AddSeconds(40);
            while (true)
            {
                try
                {
                    if (!Directory.Exists(vm.Dir))
                        return;
                    if (!vm.IsRunning)
                    {
                        Clones.Delete(vm, null, false);
                        return;
                    }
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is UnauthorizedAccessException)
                {
                    if (DateTime.UtcNow > until)
                    {
                        Log.Warn($"{vm.Name}: it could not be deleted: {e.Message}");
                        throw new VMacException($"The job's VM {vm.Name} could not be deleted: {e.Message} \"vmacmctl delete {vm.Name} --yes\" deletes it later.");
                    }
                }
                if (DateTime.UtcNow > until)
                    throw new VMacException($"The job's VM {vm.Name} still runs. \"vmacmctl stop {vm.Name} --kill\" turns it off, \"vmacmctl delete {vm.Name} --yes\" deletes it.");
                Thread.Sleep(500);
            }
        }

        /// <summary>The job VMs, and those that stand by, of every template.</summary>
        public static List<Vm> All() => Vm.All(true).Where(v => v.Settings.Job != null).ToList();

        /// <summary>The VMs of jobs that nothing will finish: a job that was cut off left them.</summary>
        public static List<Vm> Leftovers() => All().Where(IsLeftover).ToList();

        static bool IsLeftover(Vm vm)
        {
            JobMark j = vm.Settings.Job;
            switch (j.Kind)
            {
                case "job":
                    return !j.OwnerRuns;
                case "gitlab":
                    // A job of GitLab Runner's spans several programs, so none of them owns its VM. The VM is of no use once
                    // it stopped, once the job's record is gone, or after a week, the longest one of its scripts runs.
                    try
                    {
                        return !vm.IsRunning || string.IsNullOrEmpty(j.State) || !File.Exists(j.State) ||
                               DateTime.UtcNow - Directory.GetCreationTimeUtc(vm.Dir) > TimeSpan.FromDays(7);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        return false;
                    }
                default:
                    return false;
            }
        }

        /// <summary>Deletes the VMs of jobs that were cut off. Returns how many went.</summary>
        public static int Sweep(Action<string> say = null)
        {
            int gone = 0;
            foreach (Vm vm in Leftovers())
            {
                try
                {
                    Destroy(vm);
                    gone++;
                    say?.Invoke($"{vm.Name}: the VM of a job that was cut off is deleted.");
                }
                catch (VMacException e)
                {
                    say?.Invoke(e.Message);
                }
            }
            return gone;
        }

        /// <summary>
        /// Runs a job from its first step to its last: a clone of the template, its start, the
        /// files it begins with, the script, the artifacts, and the clone's end. The clone goes
        /// also where a step fails or the job is stopped.
        /// </summary>
        public static JobResult Run(JobOptions o, CancellationToken cancel = default)
        {
            if (o.Keep != "never" && o.Keep != "failed" && o.Keep != "always")
                throw new VMacException("--keep takes never, failed or always.");
            var total = Stopwatch.StartNew();
            Vm source = Source(o.Source);
            Sweep(o.Status);
            var result = new JobResult { Source = source.Name };
            var step = Stopwatch.StartNew();
            Vm vm = null;
            string user = null;
            bool keep = o.Keep == "always";
            try
            {
                if (o.Standby)
                {
                    vm = VMacM.Standby.Take(source, o.User, o.Status);
                    if (vm != null)
                    {
                        result.FromStandby = true;
                        user = vm.Settings.Job.User ?? "root";
                    }
                }
                if (vm == null)
                {
                    o.Status?.Invoke($"Making a VM for the job from {source.DisplayName}");
                    vm = Create(source, "job", o.Cpus, o.MemoryMiB, o.Label, cancel);
                    if (o.Results != null)
                    {
                        Directory.CreateDirectory(o.Results);
                        vm.Settings.SharedFolders.RemoveAll(f => string.Equals(f.Name, ResultsShare, StringComparison.OrdinalIgnoreCase));
                        vm.Settings.SharedFolders.Add(new SharedFolder { Name = ResultsShare, Path = Path.GetFullPath(o.Results) });
                        vm.Save();
                    }
                }
                result.Job = vm.Name;
                result.CloneSeconds = step.Elapsed.TotalSeconds;
                step.Restart();
                if (!result.FromStandby)
                    user = Boot(vm, o.User, o.BootTimeoutSeconds, o.Status, cancel);
                result.User = user;
                result.BootSeconds = step.Elapsed.TotalSeconds;
                o.Status?.Invoke($"{vm.DisplayName} is ready after {result.CloneSeconds + result.BootSeconds:0} seconds; the job runs as {user}");

                step.Restart();
                string folder = Folder(vm, user, cancel);
                foreach (var copy in o.Copies)
                {
                    string target = string.IsNullOrEmpty(copy.Value) ? folder + "/" :
                        copy.Value.StartsWith("/", StringComparison.Ordinal) ? copy.Value : folder + "/" + copy.Value;
                    o.Status?.Invoke($"Copying {copy.Key} to {target}");
                    CopyIn(vm, new[] { copy.Key }, target, user, cancel);
                }
                result.PrepareSeconds = step.Elapsed.TotalSeconds;

                step.Restart();
                var command = new GuestCommand { User = user, Cwd = o.Cwd ?? folder };
                command.Env["CI"] = "true";
                command.Env["VMACM_JOB"] = vm.Name;
                command.Env["VMACM_JOB_DIR"] = folder;
                if (o.Results != null)
                    command.Env["VMACM_RESULTS"] = "/Volumes/" + VmControl.ShareTag(ResultsShare);
                Xcode.LiveFolder live = null;
                if (o.Results != null && result.FromStandby)
                {
                    // A VM's shared folders are set at its start, and this one started before the job: the job writes its
                    // results into the VM's transfer folder, and they go on into the results folder every two seconds.
                    WaitForTransfer(vm, cancel);
                    string name = "results-" + NewId();
                    string through = Path.Combine(Transfer.Root(vm), name);
                    Directory.CreateDirectory(through);
                    live = new Xcode.LiveFolder(through, Path.GetFullPath(o.Results));
                    command.Env["VMACM_RESULTS"] = Transfer.MacRoot + "/" + name;
                }
                foreach (var pair in o.Env)
                    command.Env[pair.Key] = pair.Value;
                SigningSession signing = null;
                string script = null;
                try
                {
                    if (o.Signing != null && o.Signing.Any)
                    {
                        signing = SigningSession.Begin(vm, user, o.Signing, cancel);
                        o.Status?.Invoke($"A keychain for this job holds {signing.Summary}");
                        foreach (var pair in signing.Env)
                            command.Env[pair.Key] = pair.Value;
                    }
                    command.Argv.AddRange(CommandOf(vm, o, user, out script));
                    GuestResult r = GuestRun.Run(vm, command, o.TimeoutSeconds, cancel, o.Output, o.Errors);
                    result.TimedOut = r.TimedOut;
                    result.ExitCode = r.TimedOut ? 124 : r.ExitCode;
                }
                finally
                {
                    signing?.Dispose();
                    live?.Dispose();
                    if (script != null && vm.IsRunning)
                    {
                        try
                        {
                            using (var qga = new QgaClient(vm, 15000))
                                qga.Shell($"/bin/rm -f {script}", 30000);
                        }
                        catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
                        {
                        }
                    }
                }
                result.RunSeconds = step.Elapsed.TotalSeconds;

                step.Restart();
                if (o.Artifacts.Count > 0)
                {
                    string outFolder = Path.GetFullPath(o.Out ?? Path.Combine("artifacts", vm.Name));
                    o.Status?.Invoke($"Bringing the artifacts to {outFolder}");
                    result.Artifacts = CopyOut(vm, o.Artifacts, folder, outFolder, out List<string> missing, cancel);
                    result.Out = outFolder;
                    foreach (string m in missing)
                        o.Status?.Invoke($"The job left nothing that matches {m}.");
                }
                result.ArtifactSeconds = step.Elapsed.TotalSeconds;
                if (o.Keep == "failed" && result.ExitCode != 0)
                    keep = true;
            }
            catch (OperationCanceledException)
            {
                keep = false;
                throw;
            }
            finally
            {
                if (vm != null)
                {
                    if (keep)
                    {
                        try
                        {
                            VmControl.Stop(vm, true);
                        }
                        catch (Exception e) when (e is VMacException || e is IOException)
                        {
                            Log.Warn($"{vm.Name}: {e.Message}");
                        }
                        // The job is over: the VM is the person's to look at now, and no cleanup takes it.
                        vm.Reload();
                        vm.Settings.Job.Kind = "kept";
                        vm.Save();
                        result.Kept = true;
                        o.Status?.Invoke($"The job's VM stays: \"vmacmctl start {vm.Name}\" starts it, \"vmacmctl delete {vm.Name} --yes\" deletes it.");
                    }
                    else
                    {
                        try
                        {
                            Destroy(vm);
                        }
                        catch (VMacException e)
                        {
                            o.Status?.Invoke(e.Message);
                        }
                    }
                }
                result.TotalSeconds = total.Elapsed.TotalSeconds;
            }
            Log.Info($"{result.Job}: job of {source.Name} ended with {result.ExitCode} after {result.TotalSeconds:0} s " +
                     $"(clone {result.CloneSeconds:0.0}, start {result.BootSeconds:0}, run {result.RunSeconds:0}, artifacts {result.ArtifactSeconds:0})");
            return result;
        }
    }

    /// <summary>
    /// VMs that stand by for jobs: clones of a template that were started ahead, with the user
    /// signed in and, where asked, simulated devices running, and then paused. A paused VM keeps
    /// its memory on Windows and uses no processor; a job takes one and runs within a second or
    /// two, in place of the minutes a start and a simulator's first start take. The VMs last until a
    /// job takes them, someone removes them, or Windows restarts.
    /// </summary>
    public static class Standby
    {
        static Mutex Turn() => QgaClient.Turn("vMac-M.standby");

        static T InTurn<T>(Func<T> work)
        {
            using (Mutex m = Turn())
            {
                bool owned;
                try
                {
                    owned = m.WaitOne(TimeSpan.FromSeconds(30));
                }
                catch (AbandonedMutexException)
                {
                    owned = true;
                }
                try
                {
                    return work();
                }
                finally
                {
                    if (owned)
                        m.ReleaseMutex();
                }
            }
        }

        /// <summary>The VMs that stand by, of @source or of every template: ready ones, and those still being prepared.</summary>
        public static List<Vm> All(Vm source = null) =>
            Jobs.All().Where(v => v.Settings.Job.Kind == "standby" &&
                                  (source == null || string.Equals(v.Settings.Job.Source, source.Name, StringComparison.OrdinalIgnoreCase))).ToList();

        /// <summary>Since when a standby VM is ready, in UTC with its Z, as every time vMac-M's tools print as JSON; null while it is prepared.</summary>
        public static string ReadySince(JobMark mark) =>
            string.IsNullOrEmpty(mark?.Ready) ? null : mark.Ready.EndsWith("Z", StringComparison.Ordinal) ? mark.Ready : mark.Ready + "Z";

        /// <summary>Whether a standby VM is ready for a job: prepared, running and paused.</summary>
        public static bool IsReady(Vm vm) =>
            vm.Settings.Job?.Kind == "standby" && vm.Settings.Job.Ready != null && vm.IsRunning && VmControl.RunState(vm) == "paused";

        /// <summary>The standby VMs that are of no use: their preparation was cut off, or they stopped.</summary>
        public static List<Vm> Broken() => All().Where(IsBroken).ToList();

        /// <summary>One that was being prepared by a program that ended, or that stopped: of no use any more.</summary>
        static bool IsBroken(Vm vm) =>
            vm.Settings.Job?.Kind == "standby" && (vm.Settings.Job.Ready == null ? !vm.Settings.Job.OwnerRuns : !vm.IsRunning);

        /// <summary>Deletes the standby VMs that are of no use: their preparation was cut off, or they stopped.</summary>
        public static int Sweep(Action<string> say = null)
        {
            int gone = 0;
            foreach (Vm vm in Broken())
            {
                try
                {
                    Jobs.Destroy(vm);
                    gone++;
                    say?.Invoke($"{vm.Name}: a standby VM that stopped is deleted.");
                }
                catch (VMacException e)
                {
                    say?.Invoke(e.Message);
                }
            }
            return gone;
        }

        /// <summary>
        /// $@: the devices, by name or ID; none is fine. Starts each and waits until its system has
        /// started; then waits until macOS has little left to do: a sign-in and a device's first
        /// start go on working for minutes after the desktop and the home screen show, a first
        /// start on an emulated processor for much longer. Little to do: its processors idle for
        /// 75 % or more, three looks in a row. It waits 15 minutes at most, or the seconds in
        /// VMACM_SETTLE_SECONDS, and its last line says whether macOS settled.
        /// </summary>
        public const string BootSimulators =
            // Where the Command Line Tools are the selected developer folder, xcrun finds no simctl: Xcode's own folder is named.
            "case \"$(/usr/bin/xcode-select -p 2>/dev/null)\" in\n" +
            "  *.app/Contents/Developer) ;;\n" +
            "  *) x=$(/bin/ls -dt /Applications/Xcode*.app 2>/dev/null | /usr/bin/head -1); [ -n \"$x\" ] && export DEVELOPER_DIR=\"$x/Contents/Developer\" ;;\n" +
            "esac\n" +
            "for d in \"$@\"; do\n" +
            // An account that never opened Xcode has no devices yet: the device is made, of the type of its name, for the newest system.
            "  /usr/bin/xcrun simctl list devices 2>/dev/null | /usr/bin/grep -q -F -e \"$d (\" -e \"($d)\" ||\n" +
            "    /usr/bin/xcrun simctl create \"$d\" \"$d\" >/dev/null 2>&1\n" +
            "  /usr/bin/xcrun simctl boot \"$d\" 2>/dev/null\n" +
            "  why=$(/usr/bin/xcrun simctl bootstatus \"$d\" -b 2>&1 >/dev/null) || {\n" +
            "    echo \"The simulated device $d did not start: $(echo \"$why\" | /usr/bin/tail -1). xcrun simctl list devicetypes names the devices this Xcode has.\" >&2; exit 1; }\n" +
            "done\n" +
            "start=$(/bin/date +%s); calm=0; idle=0; limit=${VMACM_SETTLE_SECONDS:-900}\n" +
            "while [ $(( $(/bin/date +%s) - start )) -lt \"$limit\" ]; do\n" +
            "  idle=$(/usr/bin/top -l 2 -n 0 -s 2 | /usr/bin/awk '/CPU usage/ { v = $(NF - 1) } END { sub(\"%\", \"\", v); print int(v) }')\n" +
            "  if [ \"${idle:-0}\" -ge 75 ]; then calm=$((calm + 1)); else calm=0; fi\n" +
            "  [ $calm -ge 3 ] && break\n" +
            "  sleep 3\n" +
            "done\n" +
            "if [ $calm -ge 3 ]; then echo \"settled after $(( $(/bin/date +%s) - start )) seconds\"\n" +
            "else echo \"was still at work after $(( $(/bin/date +%s) - start )) seconds, with ${idle:-0} % of its processors idle\"; fi\n";

        /// <summary>
        /// Prepares one standby VM of @source: a clone, started, with @user signed in (null: the
        /// one macOS signs in by itself) and the simulated devices running, then paused.
        /// </summary>
        public static Vm Prepare(Vm source, string user, IEnumerable<string> simulators, int cpus = 0, int memoryMiB = 0, int timeoutSeconds = 1800,
            Action<string> status = null, CancellationToken cancel = default)
        {
            List<string> devices = (simulators ?? new string[0]).Where(d => !string.IsNullOrWhiteSpace(d)).ToList();
            status?.Invoke($"Making a standby VM from {source.DisplayName}");
            Vm vm = Jobs.Create(source, "standby", cpus, memoryMiB, $"Stands by for jobs of {source.DisplayName}", cancel);
            try
            {
                string run = Jobs.Boot(vm, user, Math.Min(timeoutSeconds, 900), status, cancel);
                if (devices.Count > 0 && run == "root")
                    throw new VMacException($"A simulated device runs for a user who is signed in at the Mac. {source.DisplayName} signs no one in by itself: " +
                                            "turn on automatic login in macOS (System Settings > Users & Groups), or build the template with a vmacfile.");
                // Paused while macOS still works off its start, a VM would go on with that work when a job takes it.
                status?.Invoke(devices.Count > 0
                    ? $"{vm.DisplayName}: starting {string.Join(", ", devices)}; a first start takes minutes"
                    : $"{vm.DisplayName}: waiting until macOS has settled after its start");
                var c = GuestCommand.Shell(BootSimulators, devices.ToArray());
                c.User = run == "root" ? null : run;
                GuestResult r = GuestRun.Run(vm, c, timeoutSeconds, cancel);
                if (r.TimedOut || r.ExitCode != 0)
                    throw new VMacException(r.TimedOut ? $"macOS did not settle within {timeoutSeconds} seconds." : r.All);
                status?.Invoke($"{vm.DisplayName}: macOS {r.Text.Trim().Split('\n').Last().Trim()}");
                VmControl.Pause(vm);
                vm.Reload();
                vm.Settings.Job.User = run;
                vm.Settings.Job.Simulators = devices;
                vm.Settings.Job.Ready = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                vm.Save();
                Log.Info($"{vm.Name}: stands by for {source.Name} as {run}{(devices.Count > 0 ? " with " + string.Join(", ", devices) : "")}");
                status?.Invoke($"{vm.DisplayName} stands by, paused.");
                return vm;
            }
            catch
            {
                try
                {
                    Jobs.Destroy(vm);
                }
                catch (VMacException e)
                {
                    Log.Warn(e.Message);
                }
                throw;
            }
        }

        /// <summary>
        /// Takes a ready standby VM of @source for a job, resumes it and sets its clock; null
        /// where none stands by, or none with @user signed in. The VM is a job's from then on.
        /// </summary>
        public static Vm Take(Vm source, string user = null, Action<string> status = null)
        {
            Vm taken = InTurn(() =>
            {
                foreach (Vm vm in All(source).Where(IsReady).OrderBy(v => v.Settings.Job.Ready, StringComparer.Ordinal))
                {
                    if (!string.IsNullOrEmpty(user) && !string.Equals(vm.Settings.Job.User, user, StringComparison.Ordinal))
                        continue;
                    JobMark mine = JobMark.Mine("job", source.Name);
                    mine.User = vm.Settings.Job.User;
                    mine.Simulators = vm.Settings.Job.Simulators;
                    mine.Ready = vm.Settings.Job.Ready;
                    vm.Settings.Job = mine;
                    vm.Settings.Description = $"A job of {source.DisplayName}";
                    vm.Save();
                    return vm;
                }
                return null;
            });
            if (taken == null)
                return null;
            VmControl.Resume(taken);
            try
            {
                GuestRun.SetClock(taken);
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
            {
                Log.Warn($"{taken.Name}: its clock was not set: {e.Message}");
            }
            status?.Invoke($"{taken.DisplayName} stood by for {source.DisplayName} and runs on.");
            Log.Info($"{taken.Name}: taken from standby for a job of {source.Name}");
            return taken;
        }

        /// <summary>
        /// Starts simulated devices once in a template itself, so that every clone made from then on has them prepared:
        /// a device's first start works for minutes (its data is made, its system's files are indexed), and each start
        /// after it takes a fraction of that. The template is a VM for the time this takes, and a template again after
        /// it, also where a step fails. The VMs that stood by for it are from before the change, and go.
        /// </summary>
        public static Vm WarmTemplate(Vm source, string user, IEnumerable<string> devices, Action<string> status = null, CancellationToken cancel = default)
        {
            List<string> names = (devices ?? new string[0]).Where(d => !string.IsNullOrWhiteSpace(d)).ToList();
            if (names.Count == 0)
                throw new VMacException("Name the simulated device to start once: --device \"iPhone 17\". \"vmacmctl xcode-simulator list\" lists a VM's devices.");
            if (source.Settings.Job != null)
                throw new VMacException($"{source.DisplayName} is a job's VM. Name the template it came from.");
            if (!source.IsTemplate && source.IsRunning)
                throw new VMacException($"Shut {source.DisplayName} down first.");
            int stood = Remove(source);
            if (stood > 0)
                status?.Invoke($"{stood} standby {(stood == 1 ? "VM" : "VMs")} of {source.DisplayName} from before {(stood == 1 ? "is" : "are")} deleted.");
            bool template = source.IsTemplate;
            Vm vm = template ? Clones.ConvertToVm(source) : source;
            try
            {
                string run = Jobs.Boot(vm, user, 900, status, cancel);
                status?.Invoke($"{vm.DisplayName}: starting {string.Join(", ", names)} once; a first start takes minutes");
                Provisioner.WarmSimulators(vm, run, names, status, cancel);
                status?.Invoke($"{vm.DisplayName}: shutting macOS down");
                VmControl.Stop(vm, false, 900);
            }
            finally
            {
                try
                {
                    if (vm.IsRunning)
                        VmControl.Stop(vm, true);
                    var until = DateTime.UtcNow.AddSeconds(30);
                    while (vm.IsRunning && DateTime.UtcNow < until)
                        Thread.Sleep(300);
                    if (template)
                        vm = Clones.ConvertToTemplate(vm);
                }
                catch (Exception e) when (e is VMacException || e is IOException)
                {
                    Log.Warn($"{vm.Name}: {e.Message}");
                    status?.Invoke(e.Message);
                }
            }
            Log.Info($"{vm.Name}: {string.Join(", ", names)} started once; clones have them prepared");
            return vm;
        }

        /// <summary>Removes the standby VMs of @source, or all; ones a job has taken are not among them. Returns how many went.</summary>
        public static int Remove(Vm source = null)
        {
            List<Vm> mine = InTurn(() => All(source).Where(v => v.Settings.Job.Ready != null || !v.Settings.Job.OwnerRuns).ToList());
            int gone = 0;
            foreach (Vm vm in mine)
            {
                Jobs.Destroy(vm);
                gone++;
            }
            return gone;
        }
    }
}
