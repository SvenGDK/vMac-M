// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace VMacM
{
    public sealed class BuildOptions
    {
        /// <summary>Discards a build of the same name that stopped, and starts over.</summary>
        public bool Fresh;
        /// <summary>Puts the new template in the place of one of the same name, once it is built.</summary>
        public bool Replace;
        /// <summary>Over the vmacfile's "template": whether the result is a template (true) or a VM (false).</summary>
        public bool? Template;
        /// <summary>Variables for the steps, over those of the vmacfile: secrets of the build agent.</summary>
        public Dictionary<string, string> Env = new Dictionary<string, string>();
        public Action<string> Status;
        /// <summary>What the steps' programs print, as they print it.</summary>
        public Action<byte[], int> Output;
    }

    /// <summary>
    /// Builds a template from a vmacfile. The VM in the making keeps a record of the steps that
    /// are done (build.json in its folder): a build that stopped, at a failed step or by Ctrl+C,
    /// goes on from that step when the same command runs again.
    ///
    /// macOS's own guest agent runs as root from the first start on, before any account exists.
    /// Through it the build makes the account, marks macOS's setup and the account's first-run
    /// assistant as done, and turns automatic login on, so no screen of the Setup Assistant shows.
    /// </summary>
    public static class Provisioner
    {
        sealed class State
        {
            public string Vmacfile { get; set; }
            public string Started { get; set; }
            public List<string> Done { get; set; } = new List<string>();
            /// <summary>The folders of Windows the VM reads the vmacfile's files from, by the share's name.</summary>
            public Dictionary<string, string> Shares { get; set; } = new Dictionary<string, string>();
        }

        const string SharePrefix = "vmac-build-";
        const string BuildSudoers = "/etc/sudoers.d/vmac-m-build";

        /// <summary>The settings of the first-run assistant that macOS 27 keeps for an account that went through it.</summary>
        static readonly string[] SeenScreens =
        {
            "Accessibility", "ActivationLock", "AppStore", "AppearanceSetup", "AppleIntelligence", "ApplePaySetup", "AutoUnlock", "AvatarSetup",
            "CloudSetup", "DisplayTone", "EmergencySOS", "Intelligence", "LockdownMode", "Multitasking", "Privacy", "ScreenTime", "SiriSetup",
            "SoftwareUpdate", "SoftwareUpdateSetup", "SyncSetup", "SyncSetup2", "TermsOfAddress", "TouchIDSetup", "TrueTone", "TrueTonePrivacy",
            "UpdateCompleted", "Wallpaper", "iCloudLoginForStorageServices", "iCloudSecuritySetup",
        };

        /// <summary>
        /// Runs as the new user: the account's record of the first-run assistant, as one that saw
        /// every screen of this macOS keeps it. Without it macOS shows the assistant at the first
        /// sign-in, and waits for clicks.
        /// </summary>
        static string FirstRunDone =>
            "v=$(/usr/bin/sw_vers -productVersion); b=$(/usr/bin/sw_vers -buildVersion); d=com.apple.SetupAssistant\n" +
            // On a Mac's first start macOS takes no settings for a new account for some minutes: the first one is tried until it does.
            "n=0\n" +
            "until /usr/bin/defaults write $d RunNonInteractive -bool true 2>/dev/null; do\n" +
            "  n=$((n + 1))\n" +
            "  [ $n -ge 60 ] && { echo \"macOS takes no settings for the new account: $(/usr/bin/defaults write $d RunNonInteractive -bool true 2>&1 | /usr/bin/tail -1)\" >&2; exit 1; }\n" +
            "  sleep 3\n" +
            "done\n" +
            "set -e\n" +
            "for k in " + string.Join(" ", SeenScreens) + "; do /usr/bin/defaults write $d DidSee$k -bool true; done\n" +
            "for k in LastSeenAgeRangeSelectionProductVersion LastSeenCloudProductVersion LastSeenDiagnosticsProductVersion " +
            "LastSeenGlassTintUpsellProductVersion LastSeenSiriProductVersion LastSeeniOSStorageSummaryVersion " +
            "LastPreLoginTasksPerformedVersion InitialSetupProductVersion; do /usr/bin/defaults write $d $k \"$v\"; done\n" +
            "for k in LastSeenBuddyBuildVersion LastPreLoginTasksPerformedBuild InitialSetupBuildVersion; do /usr/bin/defaults write $d $k \"$b\"; done\n" +
            "/usr/bin/defaults write $d LastPrivacyBundleVersion -int 99\n" +
            "/usr/bin/defaults write $d SkipFirstLoginOptimization -bool true\n" +
            "/usr/bin/defaults write $d MiniBuddyLaunch -bool false\n" +
            "/usr/bin/defaults write $d MiniBuddyShouldLaunchToResumeSetup -bool false\n" +
            "/usr/bin/defaults write $d selectedFDEEscrowType DeclinedFDE\n" +
            // No report dialogs and no screen saver in a VM nobody watches
            "/usr/bin/defaults write com.apple.CrashReporter DialogType none\n" +
            "/usr/bin/defaults -currentHost write com.apple.screensaver idleTime -int 0\n";

        /// <summary>The file of macOS's automatic login: the password, each byte changed by a fixed key, filled up to a multiple of 12 bytes.</summary>
        public static byte[] KcPassword(string password)
        {
            byte[] key = { 0x7D, 0x89, 0x52, 0x23, 0xD2, 0xBC, 0xDD, 0xEA, 0xA3, 0xB9, 0x1F };
            byte[] text = Encoding.UTF8.GetBytes(password);
            var data = new byte[(text.Length / 12 + 1) * 12];
            Array.Copy(text, data, text.Length);
            for (int i = 0; i < data.Length; i++)
                data[i] ^= key[i % key.Length];
            return data;
        }

        static string StateFile(Vm vm) => Path.Combine(vm.Dir, "build.json");

        static State LoadState(Vm vm) => File.Exists(StateFile(vm)) ? Json.Read<State>(File.ReadAllText(StateFile(vm))) : new State();

        static void SaveState(Vm vm, State s) => Json.Save(StateFile(vm), s);

        /// <summary>The VM of a build of @name that stopped before its end, or null.</summary>
        public static Vm Unfinished(string name) =>
            Vm.All(true).FirstOrDefault(v => v.Settings.Job?.Kind == "build" && string.Equals(v.Settings.Job.Source, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Builds the template of @f. Returns it, or the VM where the result is one.</summary>
        public static Vm Build(Vmacfile f, BuildOptions o, CancellationToken cancel = default)
        {
            void Say(string text)
            {
                Log.Info($"build {f.Name}: {text}");
                o.Status?.Invoke(text);
            }

            bool template = o.Template ?? f.Template;
            Vm build = Unfinished(f.Name);
            if (build != null && o.Fresh)
            {
                Say($"Discarding the build of {f.Name} that stopped");
                Jobs.Destroy(build);
                build = null;
            }
            Vm existing = Vm.Find(f.Name) ?? Vm.Find(f.Name, true);
            if (existing != null && build != null && existing.Dir == build.Dir)
                existing = null;
            // An installation of macOS that was cut off: the installer goes on with it under the same name.
            bool halfInstalled = existing != null && !existing.IsTemplate && !existing.IsReady && f.From == "ipsw";
            if (existing != null && !halfInstalled && !o.Replace)
                throw new VMacException($"There is a {(existing.IsTemplate ? "template" : "VM")} named {f.Name} already. " +
                                        "--replace builds a new one and puts it in its place; another \"name\" in the vmacfile builds beside it.");
            if (existing != null && !halfInstalled && existing.IsRunning)
                throw new VMacException($"{existing.DisplayName} runs. Shut it down before a build replaces it.");

            if (build == null)
            {
                string name = existing == null || halfInstalled ? f.Name : Vm.NewName(f.Name + "-new");
                build = Create(f, name, Say, cancel);
                build.Settings.Job = JobMark.Mine("build", f.Name);
                build.Settings.Group = "Builds";
                build.Settings.StartupView = "headless";
                build.Save();
                SaveState(build, new State { Vmacfile = f.File, Started = DateTime.Now.ToString("s", CultureInfo.InvariantCulture), Done = { "create" } });
            }
            else
            {
                Say($"Going on with the build of {f.Name} where it stopped; --fresh starts over");
                // The build is this program's now: no cleanup takes its VM for a leftover.
                build.Settings.Job = JobMark.Mine("build", f.Name);
                build.Save();
            }

            State state = LoadState(build);
            var run = new Run(f, o, build, state, Say, cancel);
            try
            {
                run.All();
            }
            catch
            {
                // The VM shuts down as macOS's menu does, so that its disk is whole for the next try.
                try
                {
                    if (build.IsRunning)
                    {
                        Say("Shutting the VM down; the same command goes on from the step that stopped");
                        VmControl.Stop(build, false, 300);
                    }
                }
                catch (Exception stop) when (stop is VMacException || stop is IOException)
                {
                    try
                    {
                        VmControl.Stop(build, true);
                    }
                    catch (Exception kill) when (kill is VMacException || kill is IOException)
                    {
                        Log.Warn($"{build.Name}: {kill.Message}");
                    }
                }
                throw;
            }
            return Seal(f, build, existing != null && !halfInstalled ? existing : null, template, Say);
        }

        /// <summary>The VM the build works in: macOS from an IPSW, or a clone of another template or VM.</summary>
        static Vm Create(Vmacfile f, string name, Action<string> say, CancellationToken cancel)
        {
            if (f.From == "ipsw")
            {
                say($"Installing macOS in {name}");
                double last = -1;
                return Installer.Install(new InstallOptions
                {
                    Name = name, DisplayName = f.DisplayName, Ipsw = f.Ipsw, Cpus = f.Cpus, MemoryGiB = f.MemoryMiB / 1024, DiskGiB = f.DiskGiB,
                    Resolution = f.Resolution, Shortcuts = false,
                }, (text, percent) =>
                {
                    // One line for each tenth of a long step
                    double tenth = percent < 0 ? -1 : Math.Floor(percent / 10);
                    if (percent < 0 || tenth != last)
                        say(percent < 0 ? text : $"{text}: {percent:0}%");
                    last = tenth;
                }, cancel);
            }
            Vm source = Jobs.Source(f.From);
            say($"Making a {(f.Linked ? "linked clone" : "copy")} of {source.DisplayName}");
            Vm vm = f.Linked ? Clones.LinkedCloneInTurn(source, name, 180, cancel)
                : Clones.Clone(source, name, false, false, (text, percent) => { });
            var set = new List<string>();
            if (f.Cpus > 0)
                set.AddRange(new[] { "--cpus", Math.Min(f.Cpus, Environment.ProcessorCount).ToString(CultureInfo.InvariantCulture) });
            if (f.MemoryMiB > 0)
                set.AddRange(new[] { "--memory", f.MemoryMiB.ToString(CultureInfo.InvariantCulture) + "M" });
            if (f.Resolution != null)
                set.AddRange(new[] { "--resolution", f.Resolution });
            if (set.Count > 0)
                VmControl.Set(vm, set.ToArray());
            return vm;
        }

        /// <summary>The steps between the VM's making and its sealing.</summary>
        sealed class Run
        {
            readonly Vmacfile f;
            readonly BuildOptions o;
            readonly Vm vm;
            readonly State state;
            readonly Action<string> say;
            readonly CancellationToken cancel;
            /// <summary>The account the steps run as: the vmacfile's, else the one macOS signs in by itself, else root.</summary>
            string user;
            int number, count;

            public Run(Vmacfile f, BuildOptions o, Vm vm, State state, Action<string> say, CancellationToken cancel)
            {
                this.f = f;
                this.o = o;
                this.vm = vm;
                this.state = state;
                this.say = say;
                this.cancel = cancel;
            }

            void Step(string key, string title, Action work)
            {
                number++;
                cancel.ThrowIfCancellationRequested();
                if (state.Done.Contains(key))
                {
                    say($"[{number}/{count}] {title}: done before");
                    return;
                }
                say($"[{number}/{count}] {title}");
                work();
                state.Done.Add(key);
                SaveState(vm, state);
            }

            Dictionary<string, string> Variables(Dictionary<string, string> own = null)
            {
                var d = new Dictionary<string, string> { ["CI"] = "true", ["VMACM_BUILD"] = f.Name };
                foreach (var p in f.Env)
                    d[p.Key] = p.Value;
                foreach (var p in o.Env)
                    d[p.Key] = p.Value;
                if (own != null)
                    foreach (var p in own)
                        d[p.Key] = p.Value;
                return d;
            }

            /// <summary>Runs a script in macOS with its output shown as it comes; fails with the step's name where it fails.</summary>
            void Script(string what, string script, string asUser, int timeoutSeconds, Dictionary<string, string> env = null, params string[] args)
            {
                var c = GuestCommand.Shell(script, args);
                c.User = asUser;
                c.Env = Variables(env);
                GuestResult r = GuestRun.Run(vm, c, timeoutSeconds, cancel, o.Output, o.Output);
                if (r.TimedOut)
                    throw new VMacException($"{what} took longer than {timeoutSeconds} seconds and was stopped.");
                if (r.ExitCode != 0)
                    throw new VMacException($"{what} failed with exit code {r.ExitCode}." + (o.Output == null ? " " + r.All : ""));
            }

            string Quiet(string what, string script, string asUser = null, Dictionary<string, string> env = null, params string[] args)
            {
                var c = GuestCommand.Shell(script, args);
                c.User = asUser;
                if (env != null)
                    c.Env = env;
                return GuestRun.Must(vm, what, c, 900, cancel);
            }

            /// <summary>The path in macOS of a file of Windows the vmacfile names: through a read-only share of its folder.</summary>
            string MacPath(string windowsPath)
            {
                string folder = Path.GetDirectoryName(windowsPath);
                string share = state.Shares.FirstOrDefault(p => string.Equals(p.Value, folder, StringComparison.OrdinalIgnoreCase)).Key
                               ?? throw new VMacException($"The build's VM does not have the folder {folder}: run the build again.");
                return "/Volumes/" + VmControl.ShareTag(share) + "/" + Path.GetFileName(windowsPath);
            }

            /// <summary>Shares the folders of the vmacfile's files with the VM, before it starts. Returns whether the list changed.</summary>
            bool PlanShares()
            {
                var files = new List<string>();
                if (f.Xcode?.Xip != null)
                    files.Add(f.Xcode.Xip);
                if (f.Xcode != null)
                    files.AddRange(f.Xcode.Runtimes);
                files.AddRange(f.Copies.Select(c => c.From));
                bool changed = false;
                foreach (string folder in files.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (state.Shares.Values.Contains(folder, StringComparer.OrdinalIgnoreCase))
                        continue;
                    string share = SharePrefix + (state.Shares.Count + 1).ToString(CultureInfo.InvariantCulture);
                    state.Shares[share] = folder;
                    changed = true;
                }
                vm.Reload();
                foreach (var p in state.Shares)
                {
                    if (vm.Settings.SharedFolders.Any(s => s.Name == p.Key && string.Equals(s.Path, p.Value, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    vm.Settings.SharedFolders.RemoveAll(s => s.Name == p.Key);
                    vm.Settings.SharedFolders.Add(new SharedFolder { Name = p.Key, Path = p.Value, ReadOnly = true });
                    changed = true;
                }
                if (changed)
                {
                    vm.Save();
                    SaveState(vm, state);
                }
                return changed;
            }

            void Boot()
            {
                bool shares = PlanShares();
                if (vm.IsRunning && shares)
                {
                    say("The VM starts again with the folders of the vmacfile's files");
                    VmControl.Stop(vm, false, 300);
                }
                if (!vm.IsRunning)
                {
                    Launcher.Start(vm, "headless", Jobs.InSession0, null);
                    say("Waiting for macOS");
                }
                GuestRun.WaitForMacos(vm, 900, cancel);
                // vMac-M's tools: a clone has them; a macOS that was installed got them from the installer.
                using (var qga = new QgaClient(vm, 30000))
                {
                    if (GuestTools.BundledVersion != null && !GuestTools.IsCurrent(qga))
                    {
                        say("Putting vMac-M's tools into macOS");
                        GuestTools.Install(qga);
                        vm.Settings.ToolsVersion = GuestTools.BundledVersion;
                        vm.Save();
                    }
                }
                if (state.Shares.Count > 0)
                {
                    string tags = string.Join(" ", state.Shares.Keys.Select(k => QgaClient.ShellQuote("/Volumes/" + VmControl.ShareTag(k))));
                    GuestResult r = GuestRun.Run(vm, GuestCommand.Shell(
                        $"i=0; while [ $i -lt 180 ]; do ok=1; for d in {tags}; do [ -d \"$d\" ] || ok=0; done; [ $ok = 1 ] && exit 0; sleep 1; i=$((i + 1)); done; exit 1"), 300, cancel);
                    if (r.ExitCode != 0)
                        throw new VMacException("macOS does not show the folders of the vmacfile's files. vMac-M's tools in it mount them: \"vmacmctl installtools\" puts them in again.");
                }
            }

            /// <summary>Restarts macOS and waits until it answers again, and until the user is signed in where macOS signs one in.</summary>
            void Restart(string why)
            {
                say(why);
                string before = Quiet("Reading macOS's start time", "/usr/sbin/sysctl -n kern.boottime").Trim();
                using (var qga = new QgaClient(vm, 30000))
                    qga.Execute("guest-shutdown", new Dictionary<string, object> { ["mode"] = "reboot" });
                var until = DateTime.UtcNow.AddSeconds(900);
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!vm.IsRunning)
                    {
                        // A macOS that powers off where it should restart: start it.
                        Launcher.Start(vm, "headless", Jobs.InSession0, null);
                    }
                    try
                    {
                        string now = Quiet("Reading macOS's start time", "/usr/sbin/sysctl -n kern.boottime").Trim();
                        if (now != before)
                            break;
                    }
                    catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
                    {
                    }
                    if (DateTime.UtcNow > until)
                        throw new VMacException("macOS did not come back from its restart within 15 minutes.");
                    if (cancel.WaitHandle.WaitOne(2000))
                        cancel.ThrowIfCancellationRequested();
                }
                WaitForLogin();
            }

            void WaitForLogin()
            {
                string auto = GuestRun.AutoLoginUser(vm);
                if (auto == null)
                    return;
                say($"Waiting until {auto} is signed in");
                if (!GuestRun.WaitForUser(vm, auto, 900, cancel))
                    throw new VMacException($"macOS does not sign {auto} in by itself. Its screen may show why: \"vmacmctl screenshot {vm.Name}\" saves a picture of it.");
                // A new account's first sign-in works for minutes behind macOS's progress bar before anything shows: its
                // first-run assistant, or the desktop where the account's record keeps the assistant away. The assistant
                // ends by itself within moments where nothing is left for it to show; a page that stays is answered from here.
                var until = DateTime.UtcNow.AddMinutes(20);
                while (true)
                {
                    string state = GuestRun.Run(vm, GuestCommand.Shell(
                        "if /usr/bin/pgrep -x 'Setup Assistant' >/dev/null; then echo assistant\n" +
                        "elif /usr/bin/pgrep -u \"$(/usr/bin/id -u \"$1\")\" -x Dock >/dev/null; then echo desktop\n" +
                        "else echo starting; fi", auto), 120, cancel).Text.Trim();
                    if (state == "desktop")
                        return;
                    if (state == "assistant")
                    {
                        for (int i = 0; i < 5 && FirstRunAssistant.Shows(vm, cancel); i++)
                            if (cancel.WaitHandle.WaitOne(3000))
                                cancel.ThrowIfCancellationRequested();
                        if (FirstRunAssistant.Shows(vm, cancel))
                        {
                            say($"macOS shows its first-run assistant for {auto}: answering its pages");
                            FirstRunAssistant.Finish(vm, say, 900, cancel);
                            say("The first-run assistant has ended");
                        }
                        continue;
                    }
                    if (DateTime.UtcNow > until)
                        throw new VMacException($"macOS signed {auto} in and shows no desktop after 20 minutes. \"vmacmctl screenshot {vm.Name}\" saves a picture of its screen.");
                    if (cancel.WaitHandle.WaitOne(3000))
                        cancel.ThrowIfCancellationRequested();
                }
            }

            public void All()
            {
                bool simulators = f.Xcode != null && (f.Xcode.Simulators.Count > 0 || f.Xcode.Runtimes.Count > 0);
                count = (f.User != null ? 1 : 0) + 1 + (f.Xcode != null ? 1 : 0) + (simulators ? 1 : 0) + (f.Homebrew != null ? 1 : 0) +
                        (f.GitHubRunner != null ? 1 : 0) + (f.GitLabRunner != null ? 1 : 0) + (f.Copies.Count > 0 ? 1 : 0) + f.Steps.Count +
                        (f.WarmSimulators.Count > 0 ? 1 : 0) + (f.Clean ? 1 : 0);
                Boot();

                if (f.User != null)
                    Step("user:" + f.User.Name, $"The account {f.User.Name}", MakeUser);
                user = f.User?.Name ?? GuestRun.AutoLoginUser(vm) ?? "root";
                if (!state.Done.Contains("login"))
                {
                    // An account that macOS signs in by itself is signed in from here on: Xcode's simulators and Homebrew's casks work in its session.
                    if (GuestRun.AutoLoginUser(vm) is string auto && GuestRun.ConsoleUser(vm) != auto)
                        Restart($"Restarting macOS, which signs {auto} in");
                    else
                        WaitForLogin();
                    state.Done.Add("login");
                    SaveState(vm, state);
                }
                else
                    WaitForLogin();

                Step("settings:" + Vmacfile.Mark(Json.Write(f.Settings)), "Settings", ApplySettings);
                if (f.Xcode != null)
                    Step("xcode:" + Vmacfile.Mark((f.Xcode.Xip ?? "") + "|" + (f.Xcode.App ?? "")), f.Xcode.Xip != null ? "Xcode: unpacking " + Path.GetFileName(f.Xcode.Xip) : "Xcode", InstallXcode);
                if (simulators)
                    Step("simulators:" + Vmacfile.Mark(string.Join("|", f.Xcode.Simulators.Concat(f.Xcode.Runtimes))), "Simulator runtimes", InstallSimulators);
                if (f.Homebrew != null)
                    Step("homebrew:" + Vmacfile.Mark(string.Join("|", f.Homebrew.Taps.Concat(f.Homebrew.Packages).Concat(f.Homebrew.Casks))),
                        "Homebrew" + (f.Homebrew.Packages.Count + f.Homebrew.Casks.Count > 0 ? ": " + string.Join(", ", f.Homebrew.Packages.Concat(f.Homebrew.Casks)) : ""), InstallHomebrew);
                if (f.GitHubRunner != null)
                    Step("github-runner:" + f.GitHubRunner, "GitHub Actions runner", () =>
                    {
                        if (user == "root")
                            throw new VMacException("GitHub's runner belongs to an account: give the vmacfile a \"user\", or build from a template that signs one in.");
                        RunnerSoftware.InstallGitHub(vm, user, f.GitHubRunner, say, o.Output, cancel);
                    });
                if (f.GitLabRunner != null)
                    Step("gitlab-runner:" + f.GitLabRunner, "GitLab Runner", () => RunnerSoftware.InstallGitLab(vm, f.GitLabRunner, say, o.Output, cancel));
                if (f.Copies.Count > 0)
                    Step("copy:" + Vmacfile.Mark(string.Join("|", f.Copies.Select(c => c.From + ">" + c.To + ">" + c.Owner))), "Copying files", CopyFiles);
                for (int i = 0; i < f.Steps.Count; i++)
                {
                    Vmacfile.Step s = f.Steps[i];
                    string title = s.Name ?? "Step " + (i + 1).ToString(CultureInfo.InvariantCulture);
                    Step($"run:{i + 1}:" + Vmacfile.Mark(s.Script + "|" + s.As), title, () =>
                        Script(title, s.Script, s.As == "root" ? null : user, s.TimeoutSeconds, s.Env));
                }
                if (f.WarmSimulators.Count > 0)
                    Step("warm:" + Vmacfile.Mark(string.Join("|", f.WarmSimulators)), "Starting once: " + string.Join(", ", f.WarmSimulators), () => WarmSimulators(vm, user, f.WarmSimulators, say, cancel));
                if (f.Clean)
                    Step("clean", "Cleaning up", CleanUp);
            }

            void MakeUser()
            {
                Vmacfile.UserSpec u = f.User;
                var secret = new Dictionary<string, string>
                {
                    ["VMAC_USER"] = u.Name, ["VMAC_FULL"] = u.FullName, ["VMAC_PASSWORD"] = u.Password, ["VMAC_ADMIN"] = u.Admin ? "1" : "0",
                };
                string made = Quiet($"Making the account {u.Name}",
                    "set -e\n" +
                    "if /usr/bin/id -u \"$VMAC_USER\" >/dev/null 2>&1; then echo there; else\n" +
                    "  if [ \"$VMAC_ADMIN\" = 1 ]; then\n" +
                    "    /usr/sbin/sysadminctl -addUser \"$VMAC_USER\" -fullName \"$VMAC_FULL\" -password \"$VMAC_PASSWORD\" -admin >/tmp/vmac-m-adduser.log 2>&1 || true\n" +
                    "  else\n" +
                    "    /usr/sbin/sysadminctl -addUser \"$VMAC_USER\" -fullName \"$VMAC_FULL\" -password \"$VMAC_PASSWORD\" >/tmp/vmac-m-adduser.log 2>&1 || true\n" +
                    "  fi\n" +
                    "  /usr/bin/id -u \"$VMAC_USER\" >/dev/null 2>&1 || { /usr/bin/sed 's/^[0-9: .-]*sysadminctl[^ ]* //' /tmp/vmac-m-adduser.log >&2; exit 1; }\n" +
                    "  echo made\n" +
                    "fi\n" +
                    "/bin/rm -f /tmp/vmac-m-adduser.log\n" +
                    "[ \"$VMAC_ADMIN\" = 1 ] && /usr/sbin/dseditgroup -o edit -a \"$VMAC_USER\" -t user admin\n" +
                    "/usr/sbin/createhomedir -c -u \"$VMAC_USER\" >/dev/null 2>&1 || true\n" +
                    // macOS's own setup, which asks for a country and an account, is done: there is an account.
                    "/usr/bin/touch /var/db/.AppleSetupDone\n", null, secret).Trim();
                say(made.EndsWith("there", StringComparison.Ordinal) ? $"macOS has the account {u.Name} already" : $"macOS has the account {u.Name} now");
                Quiet("Writing the account's record of the first-run assistant", FirstRunDone, u.Name);
                // While the build runs, the account's sudo asks for no password: Homebrew's installer needs that.
                Quiet("Letting the build use sudo",
                    $"printf '%s ALL=(ALL) NOPASSWD: ALL\\n' \"$1\" > {BuildSudoers} && /bin/chmod 0440 {BuildSudoers} && /usr/sbin/visudo -cf {BuildSudoers} >/dev/null",
                    null, null, u.Name);
                if (u.AutoLogin)
                {
                    // The two things macOS's own setting writes: the account's name, and its password in the file the
                    // login window reads. sysadminctl -autologin set names the account and leaves an earlier account's
                    // file as it is (macOS 27.2.1), so the login window would wait for a password.
                    using (var qga = new QgaClient(vm, 30000))
                    {
                        qga.WriteFile("/etc/kcpassword", KcPassword(u.Password), "0600");
                        qga.MustShell("/usr/sbin/chown root:wheel /etc/kcpassword && " +
                                      $"/usr/bin/defaults write /Library/Preferences/com.apple.loginwindow autoLoginUser -string {QgaClient.ShellQuote(u.Name)}",
                            "Turning automatic login on");
                    }
                    say($"macOS signs {u.Name} in at each start");
                }
            }

            void ApplySettings()
            {
                Vmacfile.SettingsSpec s = f.Settings;
                if (s.Timezone != null)
                {
                    string now = Quiet("Setting the time zone",
                        "[ -e \"/var/db/timezone/zoneinfo/$1\" ] || { echo \"macOS knows no time zone $1 (such as Europe/Berlin or UTC)\" >&2; exit 1; }\n" +
                        "/usr/sbin/systemsetup -settimezone \"$1\" >/dev/null 2>&1\n" +
                        "/usr/bin/readlink /etc/localtime | /usr/bin/grep -q \"/$1\\$\" || /bin/ln -sf \"/var/db/timezone/zoneinfo/$1\" /etc/localtime\n" +
                        "/usr/bin/readlink /etc/localtime", null, null, s.Timezone).Trim();
                    say($"Time zone: {now.Substring(now.IndexOf("zoneinfo/", StringComparison.Ordinal) + 9)}");
                }
                if (s.ComputerName != null)
                {
                    string host = new string(s.ComputerName.Select(c => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ? c : '-').ToArray()).Trim('-');
                    Quiet("Setting the computer's name",
                        "/usr/sbin/scutil --set ComputerName \"$1\" && /usr/sbin/scutil --set LocalHostName \"$2\" && /usr/sbin/scutil --set HostName \"$2\"",
                        null, null, s.ComputerName, host.Length > 0 ? host : "mac");
                }
                if (s.RemoteLogin != null)
                {
                    // macOS lets its guest agent switch Remote Login; systemsetup needs Full Disk Access for it.
                    try
                    {
                        using (var qga = new QgaClient(vm, 30000))
                            qga.Execute("apple-guest-set-remote-login", new Dictionary<string, object> { ["enabled"] = s.RemoteLogin.Value });
                    }
                    catch (VMacException)
                    {
                        Quiet("Switching Remote Login", s.RemoteLogin.Value
                            ? "/bin/launchctl enable system/com.openssh.sshd; /bin/launchctl bootstrap system /System/Library/LaunchDaemons/ssh.plist 2>/dev/null; true"
                            : "/bin/launchctl bootout system/com.openssh.sshd 2>/dev/null; /bin/launchctl disable system/com.openssh.sshd; true");
                    }
                    say($"Remote Login: {(s.RemoteLogin.Value ? "on" : "off")}");
                }
                if (s.Spotlight == false)
                    Quiet("Turning Spotlight's index off", "/usr/bin/mdutil -a -i off >/dev/null 2>&1; true");
                else if (s.Spotlight == true)
                    Quiet("Turning Spotlight's index on", "/usr/bin/mdutil -a -i on >/dev/null 2>&1; true");
                if (s.ScreenLock == false && user != "root" && f.User != null)
                {
                    // The lock after the display turned off belongs to the account, and takes its password to change.
                    GuestResult r = GuestRun.Run(vm, new GuestCommand("/bin/sh", "-c", "/usr/sbin/sysadminctl -screenLock off -password \"$VMAC_PASSWORD\" 2>&1")
                    {
                        User = user, Env = new Dictionary<string, string> { ["VMAC_PASSWORD"] = f.User.Password },
                    }, 120, cancel);
                    say(r.ExitCode == 0 ? "Screen lock: off" : "Screen lock: macOS did not turn it off (" + r.All + ")");
                }
                if (s.PasswordlessSudo != null && user != "root")
                {
                    string file = "/etc/sudoers.d/vmac-m-" + user;
                    Quiet("Setting sudo", s.PasswordlessSudo.Value
                        ? $"printf '%s ALL=(ALL) NOPASSWD: ALL\\n' \"$1\" > {file} && /bin/chmod 0440 {file} && /usr/sbin/visudo -cf {file} >/dev/null"
                        : $"/bin/rm -f {file}", null, null, user);
                }
            }

            void InstallXcode()
            {
                Vmacfile.XcodeSpec x = f.Xcode;
                string app = x.App;
                if (x.Xip != null)
                {
                    say("macOS unpacks the archive and checks Apple's signature; that takes a long time in a VM");
                    // xip writes the app into the folder it runs in.
                    Script("Unpacking Xcode",
                        "set -e\ncd /Applications\n/usr/bin/xip --expand \"$1\"\n", null, 12 * 3600, null, MacPath(x.Xip));
                }
                if (app == null)
                {
                    app = Quiet("Finding Xcode", "/bin/ls -dt /Applications/Xcode*.app 2>/dev/null | /usr/bin/head -1").Trim();
                    if (app.Length == 0)
                        throw new VMacException("macOS has no Xcode in /Applications. Give the vmacfile's \"xcode\" an \"xip\" (Apple's download), or build from a template that has Xcode.");
                }
                Quiet("Selecting Xcode", "[ -d \"$1/Contents/Developer\" ] || { echo \"there is no Xcode at $1\" >&2; exit 1; }; /usr/bin/xcode-select -s \"$1/Contents/Developer\"",
                    null, null, app);
                if (x.AcceptLicense)
                    Quiet("Accepting Xcode's license", "/usr/bin/xcodebuild -license accept");
                if (x.FirstLaunch)
                    Script("Xcode's first launch", "/usr/bin/xcodebuild -runFirstLaunch", null, 3600);
                string version = Quiet("Reading Xcode's version", "/usr/bin/xcodebuild -version | /usr/bin/tr '\\n' ' '").Trim();
                say($"{version} at {app}");
            }

            void InstallSimulators()
            {
                if (user == "root")
                    throw new VMacException("Simulator runtimes belong to an account: give the vmacfile a \"user\", or build from a template that signs one in.");
                foreach (string platform in f.Xcode.Simulators)
                {
                    say($"Xcode downloads the simulator runtime of {platform}: several GB");
                    Script($"The download of {platform}'s simulator runtime", "/usr/bin/xcodebuild -downloadPlatform \"$1\"", user, 8 * 3600, null, platform);
                }
                foreach (string dmg in f.Xcode.Runtimes)
                {
                    say($"Adding {Path.GetFileName(dmg)}");
                    Script($"Adding the simulator runtime {Path.GetFileName(dmg)}", "/usr/bin/xcrun simctl runtime add \"$1\"", user, 4 * 3600, null, MacPath(dmg));
                }
                string list = Quiet("Listing the runtimes", "/usr/bin/xcrun simctl list runtimes 2>/dev/null | /usr/bin/grep -c -- ' - ' ; true", user).Trim();
                say($"Simulator runtimes in macOS: {list.Split('\n').Last().Trim()}");
            }

            void InstallHomebrew()
            {
                if (user == "root")
                    throw new VMacException("Homebrew belongs to an account and refuses root: give the vmacfile a \"user\", or build from a template that signs one in.");
                // Homebrew's installer installs Apple's Command Line Tools where they are missing, and macOS then takes them for
                // the developer folder in place of Xcode: xcodebuild and simctl would be gone. Xcode stays selected.
                string selected = Quiet("Reading the selected developer folder", "/usr/bin/xcode-select -p 2>/dev/null; true").Trim();
                Script("Installing Homebrew",
                    "set -e\n" +
                    "if [ ! -x /opt/homebrew/bin/brew ]; then\n" +
                    "  NONINTERACTIVE=1 /bin/bash -c \"$(/usr/bin/curl -fsSL https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh)\"\n" +
                    "fi\n" +
                    // A login shell finds brew from here on, as Homebrew's installer says to set up.
                    "/usr/bin/grep -q 'brew shellenv' \"$HOME/.zprofile\" 2>/dev/null || echo 'eval \"$(/opt/homebrew/bin/brew shellenv)\"' >> \"$HOME/.zprofile\"\n" +
                    "/opt/homebrew/bin/brew --version | /usr/bin/head -1\n", user, 4 * 3600,
                    new Dictionary<string, string> { ["HOMEBREW_NO_ANALYTICS"] = "1" });
                if (!selected.EndsWith(".app/Contents/Developer", StringComparison.Ordinal))
                    selected = Quiet("Finding Xcode", "x=$(/bin/ls -dt /Applications/Xcode*.app 2>/dev/null | /usr/bin/head -1); [ -n \"$x\" ] && echo \"$x/Contents/Developer\"; true").Trim();
                if (selected.EndsWith(".app/Contents/Developer", StringComparison.Ordinal))
                    Quiet("Selecting Xcode again", "[ \"$(/usr/bin/xcode-select -p 2>/dev/null)\" = \"$1\" ] || /usr/bin/xcode-select -s \"$1\"", null, null, selected);
                var env = new Dictionary<string, string>
                {
                    ["HOMEBREW_NO_ANALYTICS"] = "1", ["HOMEBREW_NO_AUTO_UPDATE"] = "1", ["HOMEBREW_NO_INSTALL_CLEANUP"] = "1", ["HOMEBREW_NO_ENV_HINTS"] = "1",
                };
                foreach (string tap in f.Homebrew.Taps)
                    Script("brew tap " + tap, "eval \"$(/opt/homebrew/bin/brew shellenv)\"; brew tap \"$1\"", user, 3600, env, tap);
                if (f.Homebrew.Packages.Count > 0)
                    Script("brew install", "eval \"$(/opt/homebrew/bin/brew shellenv)\"; brew install \"$@\"", user, 6 * 3600, env, f.Homebrew.Packages.ToArray());
                if (f.Homebrew.Casks.Count > 0)
                    Script("brew install --cask", "eval \"$(/opt/homebrew/bin/brew shellenv)\"; brew install --cask \"$@\"", user, 6 * 3600, env, f.Homebrew.Casks.ToArray());
            }

            void CopyFiles()
            {
                foreach (Vmacfile.CopySpec c in f.Copies)
                {
                    string owner = c.Owner ?? user;
                    Quiet($"Copying {c.From}",
                        "src=\"$1\"; dst=\"$2\"; owner=\"$3\"\n" +
                        "home=$(/usr/bin/dscl . -read \"/Users/$owner\" NFSHomeDirectory 2>/dev/null | /usr/bin/sed 's/^NFSHomeDirectory: //')\n" +
                        "case \"$dst\" in \"~/\"*) dst=\"${home:-/var/root}${dst#\\~}\";; esac\n" +
                        "group=$(/usr/bin/id -gn \"$owner\" 2>/dev/null) || { echo \"macOS has no user $owner\" >&2; exit 1; }\n" +
                        "case \"$dst\" in */) /bin/mkdir -p \"$dst\"; dst=\"$dst$(/usr/bin/basename \"$src\")\";; *) /bin/mkdir -p \"$(/usr/bin/dirname \"$dst\")\";; esac\n" +
                        "/bin/rm -rf \"$dst\" && /bin/cp -R \"$src\" \"$dst\" && /usr/sbin/chown -R \"$owner:$group\" \"$dst\"\n",
                        null, null, MacPath(c.From), c.To, owner);
                    say($"{c.From} is at {c.To}");
                }
            }

            void CleanUp()
            {
                if (user != "root")
                    GuestRun.Run(vm, GuestCommand.Shell(
                        "[ -x /opt/homebrew/bin/brew ] && /opt/homebrew/bin/brew cleanup --prune=all -s >/dev/null 2>&1\n" +
                        "/bin/rm -rf \"$HOME/Library/Caches/Homebrew\" \"$HOME/Library/Developer/Xcode/DerivedData\"/* \"$HOME/.Trash\"/* 2>/dev/null; true"), 1800, cancel);
                Quiet("Removing the build's files", "/bin/rm -rf /private/tmp/vmac-m-* /private/var/root/.vmac-m-* 2>/dev/null; true");
            }
        }

        /// <summary>
        /// Starts simulated devices once and shuts them down again: a device's first start
        /// prepares its data for minutes, and each start after it takes a fraction of that.
        /// </summary>
        public static void WarmSimulators(Vm vm, string user, IEnumerable<string> devices, Action<string> say, CancellationToken cancel)
        {
            if (string.IsNullOrEmpty(user) || user == "root")
                throw new VMacException("A simulated device runs for an account that is signed in at the Mac: this macOS signs no one in by itself.");
            // The first start's work is what this step is for: it gets up to 45 minutes to end, where a job's start gets 15.
            var c = GuestCommand.Shell(Standby.BootSimulators +
                                       "/usr/bin/xcrun simctl shutdown all >/dev/null 2>&1; sleep 3; true\n", devices.ToArray());
            c.User = user;
            c.Env["VMACM_SETTLE_SECONDS"] = "2700";
            GuestResult r = GuestRun.Run(vm, c, 4200, cancel);
            if (r.TimedOut || r.ExitCode != 0)
                throw new VMacException(r.TimedOut ? "The simulated devices did not start within 70 minutes." : r.All);
            string last = r.Text.Trim().Split('\n').Last().Trim();
            say?.Invoke(last.StartsWith("settled", StringComparison.Ordinal)
                ? $"The devices started once and are off again; macOS {last}."
                : $"The devices started once and are off again. macOS {last}: what was left of the first start is done at the devices' next start.");
        }

        /// <summary>Shuts the VM down, takes the build's marks off it, and makes it the template, in the place of an earlier one where asked.</summary>
        static Vm Seal(Vmacfile f, Vm build, Vm replaced, bool template, Action<string> say)
        {
            State state = LoadState(build);
            // The build's own sudo rule goes; one the vmacfile asked for stays.
            try
            {
                using (var qga = new QgaClient(build, 30000))
                    qga.Shell($"/bin/rm -f {BuildSudoers}", 30000);
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
            {
                Log.Warn($"{build.Name}: {e.Message}");
            }
            say("Shutting macOS down");
            VmControl.Stop(build, false, 900);
            var until = DateTime.UtcNow.AddSeconds(30);
            while (build.IsRunning && DateTime.UtcNow < until)
                Thread.Sleep(300);

            build.Reload();
            build.Settings.SharedFolders.RemoveAll(s => s.Name.StartsWith(SharePrefix, StringComparison.Ordinal));
            build.Settings.Job = null;
            build.Settings.Group = null;
            build.Settings.StartupView = "window";
            build.Settings.DisplayName = f.DisplayName ?? f.Name;
            build.Settings.Description = f.Description ?? $"Built from {Path.GetFileName(f.File)} on {DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
            build.Save();
            try
            {
                File.Copy(f.File, Path.Combine(build.Dir, "vmacfile.yaml"), true);
                File.Delete(StateFile(build));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Warn($"{build.Name}: {e.Message}");
            }

            if (replaced != null)
            {
                say($"Putting it in the place of the earlier {(replaced.IsTemplate ? "template" : "VM")} {replaced.Name}");
                Clones.Delete(replaced, null, false);
                build = Clones.Rename(build, f.Name);
            }
            if (template)
                build = Clones.ConvertToTemplate(build);
            say(template
                ? $"The template {build.Name} is ready: \"vmacmctl run-job {build.Name} ...\" runs a job in a clone of it, \"vmacmctl clone {build.Name} --name NEW --linked\" makes a VM."
                : $"The VM {build.Name} is ready: \"vmacmctl start {build.Name}\" starts it.");
            return build;
        }
    }
}
