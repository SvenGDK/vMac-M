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
using VMacM.Cli;
using VMacM.Xcode;

namespace VMacM.Vmacmctl
{
    /// <summary>
    /// vmacmctl's commands for projects of the Mac: build, test and run them in a VM's Xcode, and the
    /// language server and debugger Visual Studio talks to.
    /// </summary>
    static class XcodeCommands
    {
        public static void Register(Cli.Program p)
        {
            p.Add("xcode-info", "[--vm VM] [--no-start] [-j]", "Shows the Xcodes and the build service of a VM's macOS.", Info)
                .Opt("vm", ValueKind.Vm, "the VM (the only one, or macos)", valueName: "VM")
                .Opt("no-start", help: "fails where the VM is off, instead of starting it")
                .Opt("window", help: "starts a VM that is off with its window")
                .Opt("json", help: "JSON", shortName: "j");

            p.Add("xcode-destinations", "[--vm VM] [--no-start] [-j]", "Lists the simulated devices of Xcode's Simulator, and the devices connected to the Mac.",
                    Destinations)
                .Opt("vm", ValueKind.Vm, "the VM", valueName: "VM")
                .Opt("no-start", help: "fails where the VM is off, instead of starting it")
                .Opt("window", help: "starts a VM that is off with its window")
                .Opt("json", help: "JSON", shortName: "j");

            p.Add("xcode-schemes", "PROJECT [--vm VM] [-j]", "Lists the schemes of an Xcode project, workspace or Swift package.", Schemes_,
                    ValueKind.File)
                .Opt("vm", ValueKind.Vm, "the VM", valueName: "VM")
                .Opt("sync-root", ValueKind.Folder, "the folder whose copy macOS builds from, where the project uses files beside its own folder", valueName: "FOLDER")
                .Opt("sync-exclude", ValueKind.Text, "files the copy leaves out, as a pattern: name/ for folders, * and **", valueName: "PATTERN", repeatable: true)

                .Opt("json", help: "JSON", shortName: "j");

            foreach (string action in new[] { "build", "test", "clean" })
            {
                string what = action == "build" ? "Builds" : action == "test" ? "Builds and tests" : "Cleans";
                Command c = p.Add("xcode-" + action,
                        "PROJECT [--vm VM] [--scheme S] [--configuration C] [--destination D] [--xcode X] [--msbuild] [--verbose] [--log FILE]",
                        $"{what} an Xcode project, workspace or Swift package of Windows in macOS. PROJECT is the .xcodeproj, .xcworkspace, " +
                        "Package.swift or a folder that holds one.",
                        a => Build(a, action), ValueKind.File);
                BuildOptions(c);
                if (action == "test")
                {
                    c.Opt("only", ValueKind.Text, "only these tests: Target/Class/method, or a package's filter", valueName: "TEST", repeatable: true)
                        .Opt("results", ValueKind.File, "writes each test's result as JSON into FILE, while the tests run and whole at their end", valueName: "FILE")
                        .Opt("junit", ValueKind.File, "writes a JUnit XML report into FILE, while the tests run and whole at their end", valueName: "FILE")
                        .Opt("result-bundle", ValueKind.Folder, "brings Xcode's result bundle (.xcresult) to this folder of Windows, while the tests run", valueName: "FOLDER")
                        .Opt("test-diagnostics", help: "lets Xcode collect a device's diagnostics after a failed test, which takes minutes")
                        .Opt("list", help: "lists the tests, runs none");
                }
                if (action != "clean")
                    JobCommands.SigningOpts(c);
            }

            p.Add("xcode-tests", "PROJECT [-j]",
                    "Lists the tests of a project as its sources on Windows declare them, with the file and line of each. It needs no VM and no build.",
                    Tests, ValueKind.File)
                .Opt("json", help: "JSON", shortName: "j");

            Command archive = p.Add("xcode-archive",
                "PROJECT [--vm VM] [--scheme S] [--configuration C] [--destination D] [--method M] [--out FOLDER] [--export-options FILE] [-j]",
                "Archives a scheme in macOS and brings what Xcode exports of it to Windows: an .ipa for a device, the app or an installer " +
                "package for the Mac.", Archive, ValueKind.File);
            BuildOptions(archive);
            archive.Options.First(o => o.Name == "configuration").Help = "Debug or Release (Release)";
            archive.Options.First(o => o.Name == "destination").Help = "mac or generic:PLATFORM, such as generic:iOS (what the scheme's app is for)";
            JobCommands.SigningOpts(archive);
            archive.Opt("method", help: "how Xcode exports the archive (debugging)", choices: XcodeArchive.Methods)
                .Opt("out", ValueKind.Folder, "the folder of Windows the exported files go to (build\\archive in the project's folder)", valueName: "FOLDER")
                .Opt("export-options", ValueKind.File, "a property list of export options of your own, as Xcode's Organizer writes one", valueName: "FILE")
                .Opt("json", help: "the archive and the exported files as JSON, on the last line", shortName: "j");

            Command simulator = p.Add("xcode-simulator",
                "ACTION [DEVICE] [VALUE...] [--vm VM] [--out FILE] [--seconds N] [--codec h264|hevc] [-j]",
                "Works with the simulated devices of Xcode's Simulator: " + string.Join(", ", SimulatorActions) + ".",
                SimulatorCommand, ValueKind.Choice, ValueKind.Text);
            simulator.ArgumentChoices = new[] { SimulatorActions };
            simulator.Opt("vm", ValueKind.Vm, "the VM", valueName: "VM")
                .Opt("window", help: "starts a VM that is off with its window")
                .Opt("xcode", ValueKind.Text, "the Xcode: its path or version", valueName: "X")
                .Opt("out", ValueKind.File, "screenshot, record: the file of Windows the picture or video goes to", valueName: "FILE")
                .Opt("seconds", ValueKind.Number, "record: stops after this many seconds", valueName: "N")
                .Opt("codec", help: "record: the video's codec (h264)", choices: new[] { "h264", "hevc" })
                .Opt("json", help: "list: JSON", shortName: "j");

            p.Add("xcode-log", "[--vm VM] [--destination D] [--process NAME] [--predicate P] [--level default|info|debug]",
                    "Shows the log of macOS, or of a simulated device, as it is written, until Ctrl+C.", LogStream)
                .Opt("vm", ValueKind.Vm, "the VM", valueName: "VM")
                .Opt("window", help: "starts a VM that is off with its window")
                .Opt("xcode", ValueKind.Text, "the Xcode: its path or version", valueName: "X")
                .Opt("destination", ValueKind.Text, "mac or simulator:NAME-OR-ID (mac)", valueName: "D")
                .Opt("process", ValueKind.Text, "only what this program writes", valueName: "NAME")
                .Opt("predicate", ValueKind.Text, "a filter as macOS's log command takes it, such as 'subsystem == \"com.example.app\"'", valueName: "P")
                .Opt("level", help: "how much it shows (default)", choices: new[] { "default", "info", "debug" });

            Command run = p.Add("xcode-run",
                "PROJECT [--vm VM] [--scheme S] [--configuration C] [--destination D] [--no-build] [--env NAME=VALUE] [--cd FOLDER] [--pause] [-- ARG...]",
                "Builds a project and starts what it made: a Mac program here in the console, a Mac app on macOS's screen, an app in a simulated " +
                "or connected device.", Run, ValueKind.File);
            BuildOptions(run);
            run.Opt("no-build", help: "starts what the last build made")
                .Opt("env", ValueKind.Text, "an environment variable for the program", valueName: "NAME=VALUE", repeatable: true)
                .Opt("cd", ValueKind.Folder, "the folder a Mac program runs in, a folder of Windows (the project's folder)", valueName: "FOLDER")
                .Opt("pause", help: "waits for a key before it ends, as a console window of Visual Studio's Start Without Debugging does");

            Command shell = p.Add("xcode-shell", "[--vm VM] [--xcode X] [--cd FOLDER] COMMAND...",
                "Runs a command in macOS as the user at its screen, with Xcode's tools on the PATH, and passes on its input, output and exit code. " +
                "--cd takes a folder of Windows.", Shell);
            shell.Opt("vm", ValueKind.Vm, "the VM", valueName: "VM")
                .Opt("window", help: "starts a VM that is off with its window")
                .Opt("xcode", ValueKind.Text, "the Xcode: its path or version", valueName: "X")
                .Opt("cd", ValueKind.Folder, "the folder it runs in, a folder of Windows", valueName: "FOLDER")
                .RestIsCommand = true;

            p.Add("xcode-sync", "PROJECT [--vm VM] [--back]",
                    "Brings the copy of a project on the Mac's disk up to date, which builds and the debugger work on; --back brings what " +
                    "builds wrote into its source folder back to Windows.", SyncCommand, ValueKind.File)
                .Opt("vm", ValueKind.Vm, "the VM", valueName: "VM")
                .Opt("back", help: "also brings back what builds wrote into the source folder")
                .Opt("sync-root", ValueKind.Folder, "the folder whose copy macOS builds from, where the project uses files beside its own folder", valueName: "FOLDER")
                .Opt("sync-exclude", ValueKind.Text, "files the copy leaves out, as a pattern: name/ for folders, * and **", valueName: "PATTERN", repeatable: true);

            p.Add("xcode-open", "PROJECT [--vm VM] [--xcode X]", "Opens a project of Windows in Xcode, on macOS's screen.", Open, ValueKind.File)
                .Opt("vm", ValueKind.Vm, "the VM", valueName: "VM")
                .Opt("xcode", ValueKind.Text, "the Xcode: its path or version", valueName: "X");

            p.Add("xcode-show", "[--vm VM] [-j]",
                    "Shows the VM the Xcode commands work with: starts it where it is off, with its window, or brings its window up. " +
                    "-j prints its name and state instead.", ShowVm)
                .Opt("vm", ValueKind.Vm, "the VM", valueName: "VM")
                .Opt("json", help: "the VM's name and state as JSON; changes nothing", shortName: "j");

            p.Add("xcode-path", "PATH [--vm VM]", "Shows where a file or folder of Windows is in macOS, and links it for macOS where it isn't yet.",
                    MacPath, ValueKind.File)
                .Opt("vm", ValueKind.Vm, "the VM", valueName: "VM");

            p.Add("xcode-projects", "[--remove NAME] [--prune] [-j]",
                    "Lists the project folders vMac-M linked into macOS's /Volumes/WindowsProjects; --remove unlinks one, --prune those that are gone.",
                    Projects)
                .Opt("remove", ValueKind.Text, "unlinks a project folder (its files stay)", valueName: "NAME")
                .Opt("prune", help: "unlinks the folders that no longer exist")
                .Opt("json", help: "JSON", shortName: "j");

            p.Add("xcode-new", "NAME --template T [--folder F] [--organization ID] [--no-macproj] [-j]",
                    "Makes a new project of the Mac: " + string.Join(", ", Templates.Names) + ".", New, ValueKind.Text)
                .Opt("template", ValueKind.Text, "the kind of project", valueName: "T")
                .Opt("folder", ValueKind.Folder, "where its folder goes (the current folder)", valueName: "F")
                .Opt("organization", ValueKind.Text, "the start of its bundle identifiers (com.example)", valueName: "ID")
                .Opt("no-macproj", help: "no Visual Studio project (.macproj) beside it")
                .Opt("json", help: "what it made, as JSON", shortName: "j");

            Command lsp = p.Add("xcode-lsp", "--project PROJECT... [--vm VM] [--scheme S] [--destination D] [--xcode X] [--log FILE]",
                "Xcode's language server for an editor, on this program's input and output (the Language Server Protocol).", Lsp);
            lsp.Hidden = true;
            lsp.Opt("project", ValueKind.File, "a project the editor has open, as PROJECT, or PROJECT|SCHEME|DESTINATION for its own scheme and destination",
                    valueName: "PROJECT", repeatable: true)
                .Opt("sync-root", ValueKind.Folder, "the folder whose copy macOS builds from, where the project uses files beside its own folder", valueName: "FOLDER")
                .Opt("sync-exclude", ValueKind.Text, "files the copy leaves out, as a pattern: name/ for folders, * and **", valueName: "PATTERN", repeatable: true)
                .Opt("vm", ValueKind.Vm, "the VM", valueName: "VM")
                .Opt("scheme", ValueKind.Text, "the scheme of an Xcode project for the index settings", valueName: "S")
                .Opt("destination", ValueKind.Text, "mac, simulator:NAME or device:ID", valueName: "D")
                .Opt("xcode", ValueKind.Text, "the Xcode: its path or version", valueName: "X")
                .Opt("window", help: "starts a VM that is off with its window")
                .Opt("log", ValueKind.File, "writes every message to FILE", valueName: "FILE");

            Command dap = p.Add("xcode-dap", "[--vm VM] [--xcode X] [--log FILE]",
                "Xcode's debugger for an editor, on this program's input and output (the Debug Adapter Protocol).", Dap);
            dap.Hidden = true;
            dap.Opt("vm", ValueKind.Vm, "the VM", valueName: "VM")
                .Opt("xcode", ValueKind.Text, "the Xcode: its path or version", valueName: "X")
                .Opt("window", help: "starts a VM that is off with its window")
                .Opt("log", ValueKind.File, "writes every message to FILE", valueName: "FILE");

            // They all work through the developer tools: the folder of projects and the build service in macOS.
            foreach (Command c in p.Commands.Where(c => c.Name.StartsWith("xcode-", StringComparison.Ordinal)))
            {
                Func<Args, int> work = c.Run;
                c.Run = args =>
                {
                    DeveloperTools.Require("Xcode in a VM");
                    return work(args);
                };
            }
        }

        static void BuildOptions(Command c)
        {
            c.Opt("vm", ValueKind.Vm, "the VM (the only one, or macos); it starts with no window where it is off", valueName: "VM")
                .Opt("window", help: "starts a VM that is off with its window")
                .Opt("scheme", ValueKind.Text, "the scheme (the first one), or a package's product", valueName: "S")
                .Opt("configuration", ValueKind.Text, "Debug or Release (Debug)", valueName: "C")
                .Opt("destination", ValueKind.Text, "mac, simulator:NAME-OR-ID, device:ID or generic:PLATFORM (mac)", valueName: "D")
                .Opt("xcode", ValueKind.Text, "the Xcode: its path or version (the newest)", valueName: "X")
                .Opt("xcode-arg", ValueKind.Text, "one more argument for xcodebuild or swift", valueName: "ARG", repeatable: true)
                .Opt("msbuild", help: "messages in the form of MSBuild and Visual Studio")
                .Opt("verbose", help: "every line the tools print", shortName: "v")
                .Opt("log", ValueKind.File, "writes the tools' whole output to FILE", valueName: "FILE")
                .Opt("sync-root", ValueKind.Folder, "the folder whose copy macOS builds from, where the project uses files beside its own folder", valueName: "FOLDER")
                .Opt("sync-exclude", ValueKind.Text, "files the copy leaves out, as a pattern: name/ for folders, * and **", valueName: "PATTERN", repeatable: true);
        }

        // ------------------------------------------------------------------ the VM and its connection

        /// <summary>Where Visual Studio's extension keeps the VM that projects build in when they name none.</summary>
        public const string DefaultVmValue = "DefaultVm";

        /// <summary>The VM a command works with: --vm, else VMACM_VM, else the default VM, else the only VM, the only running one, or macos.</summary>
        public static Vm PickVm(Args a)
        {
            string name = a.Get("vm") ?? Environment.GetEnvironmentVariable("VMACM_VM");
            if (!string.IsNullOrWhiteSpace(name))
                return Vm.Get(name.Trim());
            // The default VM of Visual Studio's Tools > Options > vMac-M
            if (Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\vMac-M", DefaultVmValue, null) is string chosen &&
                !string.IsNullOrWhiteSpace(chosen) && Vm.Find(chosen.Trim()) is Vm defaultVm)
                return defaultVm;
            List<Vm> all = Vm.All();
            if (all.Count == 1)
                return all[0];
            Vm running = all.Count(v => v.IsRunning) == 1 ? all.First(v => v.IsRunning) : null;
            return running ?? Vm.Find("macos") ??
                   throw new VMacException("Name the VM with --vm: \"vmacmctl list -a\" lists them.");
        }

        sealed class Session
        {
            public Vm Vm;
            public MacBridge Bridge;
            public MacPathMap Map;
            public MacEnvironment Env;
            public string DeveloperDir;
        }

        /// <summary>Connects to the VM's build service; a VM that is off starts, with no window unless @window or --window ask for one.</summary>
        static Session Connect(Args a, bool quiet = false, bool window = false)
        {
            Vm vm = PickVm(a);
            Action<string> status = quiet ? (Action<string>)null : s => Console.Error.WriteLine(s + "...");
            var bridge = MacBridge.Open(vm, new BridgeOptions { Status = status, StartVm = !a.Has("no-start"), Headless = !(window || a.Has("window")) });
            var env = MacEnvironment.Query(bridge);
            return new Session
            {
                Vm = vm,
                Bridge = bridge,
                Map = MacPathMap.For(vm),
                Env = env,
                DeveloperDir = env.DeveloperDir(a.Get("xcode")),
            };
        }

        /// <summary>
        /// xcodebuild and Xcode's tools refuse to run until the person agrees to Xcode's license in
        /// macOS, and some ask for Xcode's components, which its first start installs: said here, with
        /// the steps. macOS is asked again first, as the answer vMac-M keeps may be older than the
        /// person's agreement.
        /// </summary>
        static void RequireXcodeReady(Session s)
        {
            XcodeInstall x = s.Env.Xcodes.FirstOrDefault(i => i.DeveloperDir == s.DeveloperDir);
            if (x == null || (x.LicenseAgreed && x.FirstLaunchDone))
                return;
            s.Env = MacEnvironment.Query(s.Bridge, true);
            x = s.Env.Xcodes.FirstOrDefault(i => i.DeveloperDir == s.DeveloperDir);
            if (x == null || (x.LicenseAgreed && x.FirstLaunchDone))
                return;
            if (!x.LicenseAgreed)
                throw new VMacException($"Xcode {x.Version} in {s.Vm.DisplayName} needs its license agreed first. Open Xcode in macOS and agree, or agree " +
                                        $"to Apple's Xcode and SDK license here with \"vmacmctl exec {s.Vm.Name} xcodebuild -license accept\". Then try again.");
            throw new VMacException($"Xcode {x.Version} in {s.Vm.DisplayName} lacks the components its first start installs. Open Xcode in macOS once, or " +
                                    $"install them here with \"vmacmctl exec {s.Vm.Name} xcodebuild -runFirstLaunch\". Then try again.");
        }

        static CancellationToken CtrlC()
        {
            var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (s, e) =>
            {
                if (cts.IsCancellationRequested)
                    return;
                e.Cancel = true;
                Console.Error.WriteLine();
                Console.Error.WriteLine("Stopping the build. Ctrl+C again ends vmacmctl at once.");
                cts.Cancel();
            };
            return cts.Token;
        }

        // ------------------------------------------------------------------ info

        static int Info(Args a)
        {
            Session s = Connect(a, a.Has("json"));
            // An Xcode that waited for its license or components is asked about again: the person may have seen to it since.
            if (s.Env.Xcodes.Any(x => !x.LicenseAgreed || !x.FirstLaunchDone))
                s.Env = MacEnvironment.Query(s.Bridge, true);
            var linked = ProjectFolders.All();
            if (a.Has("json"))
            {
                Output.Json(new Dictionary<string, object>
                {
                    ["vm"] = s.Vm.Name,
                    ["user"] = s.Env.User,
                    ["home"] = s.Env.Home,
                    ["macos"] = s.Env.MacosVersion,
                    ["developerDir"] = s.DeveloperDir,
                    ["selectedDeveloperDir"] = s.Env.SelectedDeveloperDir,
                    ["commandLineTools"] = s.Env.CommandLineTools,
                    ["developerMode"] = s.Env.DeveloperModeOn,
                    ["xcodes"] = s.Env.Xcodes.Select(x => new Dictionary<string, object>
                    {
                        ["path"] = x.Path, ["version"] = x.Version, ["build"] = x.Build,
                        ["licenseAgreed"] = x.LicenseAgreed, ["firstLaunchDone"] = x.FirstLaunchDone,
                    }).ToList(),
                    ["projectFolders"] = s.Map.HasProjects,
                    ["shares"] = s.Map.Roots.Select(r => new Dictionary<string, object> { ["windows"] = r.Windows, ["mac"] = r.Mac, ["project"] = r.Project }).ToList(),
                });
                return 0;
            }
            Console.WriteLine($"VM:              {s.Vm.DisplayName} ({s.Vm.Name})");
            Console.WriteLine($"macOS:           {s.Env.MacosVersion}, builds run as {s.Env.User}");
            Console.WriteLine($"Builds use:      {s.DeveloperDir}");
            foreach (XcodeInstall x in s.Env.Xcodes)
            {
                Console.WriteLine($"Xcode:           {x.Version} ({x.Build}) at {x.Path}");
                if (!x.LicenseAgreed)
                    Console.WriteLine($"                 its license is not agreed yet: open Xcode in macOS, or vmacmctl exec {s.Vm.Name} xcodebuild -license accept");
                else if (!x.FirstLaunchDone)
                    Console.WriteLine($"                 its components are not installed yet: open Xcode in macOS, or vmacmctl exec {s.Vm.Name} xcodebuild -runFirstLaunch");
            }
            if (s.Env.Xcodes.Count == 0)
                Console.WriteLine("Xcode:           none; download it in macOS from developer.apple.com/download/all");
            if (s.Env.CommandLineTools != null)
                Console.WriteLine($"Command line tools: {s.Env.CommandLineTools}");
            Console.WriteLine($"Developer mode:  {(s.Env.DeveloperModeOn ? "on" : "off (vMac-M turns it on for the first debug session)")}");
            Console.WriteLine($"Project folders: {(s.Map.HasProjects ? $"{linked.Count} linked into {ProjectFolders.MacRoot}" : "after the VM's next start")}");
            foreach (var r in s.Map.Roots.Where(r => !r.Project))
                Console.WriteLine($"Shared folder:   {r.Windows} = {r.Mac}");
            return 0;
        }

        static int Destinations(Args a)
        {
            Session s = Connect(a, a.Has("json"));
            RequireXcodeReady(s);
            var sims = Devices.Simulators(s.Bridge, s.DeveloperDir);
            var devices = Devices.Connected(s.Bridge, s.DeveloperDir);
            if (a.Has("json"))
            {
                Output.Json(new[] { new Dictionary<string, object> { ["destination"] = "mac", ["name"] = "My Mac", ["platform"] = "macOS",
                        ["os"] = s.Env.MacosVersion, ["state"] = "ready", ["simulator"] = false } }
                    .Concat(devices.Concat(sims).Select(d => new Dictionary<string, object>
                    {
                        ["destination"] = d.Destination.ToString(), ["id"] = d.Id, ["name"] = d.Name, ["platform"] = d.Platform,
                        ["os"] = d.OsVersion, ["state"] = d.State, ["simulator"] = d.IsSimulator,
                    })).ToList());
                return 0;
            }
            var rows = new List<IList<string>> { new[] { "mac", "My Mac", "macOS " + s.Env.MacosVersion, "ready" } };
            rows.AddRange(devices.Select(d => (IList<string>)new[] { d.Destination.ToString(), d.Name, d.Platform + " " + d.OsVersion, d.State }));
            rows.AddRange(sims.Select(d => (IList<string>)new[] { "simulator:" + d.Id, d.Name, d.Platform + " " + d.OsVersion, d.State }));
            Output.Table(new[] { "DESTINATION", "NAME", "SYSTEM", "STATE" }, rows);
            return 0;
        }

        static int Schemes_(Args a)
        {
            MacProject project = MacProject.Find(a.Arg(0, "PROJECT"));
            Session s = Connect(a, a.Has("json"));
            RequireXcodeReady(s);
            Sync(s, project, a);
            List<string> schemes = Schemes.List(s.Bridge, project, s.DeveloperDir);
            if (a.Has("json"))
                Output.Json(schemes);
            else
                foreach (string scheme in schemes)
                    Console.WriteLine(scheme);
            return 0;
        }

        // ------------------------------------------------------------------ build, test, clean

        /// <summary>Brings the project's copy on the Mac's disk up to date: builds, tests and the debugger work on it.</summary>
        static void Sync(Session s, MacProject project, Args a, bool quiet = false)
        {
            ProjectMirror.SyncResult r = project.Sync(s.Bridge, s.Env.Home, a.Get("sync-root"), quiet ? (Action<string>)null : Console.WriteLine,
                a.All("sync-exclude"));
            s.Map.Add(project.Mirror);
            if (!quiet && (r.Full || r.Sent + r.Removed > 0))
                Console.WriteLine(r.Full
                    ? $"Copied {r.Sent} files of {Path.GetFileName(project.Mirror.WindowsRoot)} to macOS."
                    : $"Brought {r.Sent + r.Removed} changed files to macOS.");
        }

        static BuildRequest Request(Args a, Session s, string action)
        {
            MacProject project = MacProject.Find(a.Arg(0, "PROJECT"));
            RequireXcodeReady(s);
            Sync(s, project, a);
            var r = new BuildRequest
            {
                Project = project,
                Scheme = a.Get("scheme"),
                Configuration = a.Get("configuration") ?? "Debug",
                Destination = Destination.Parse(a.Get("destination")),
                Action = action,
                Xcode = a.Get("xcode"),
                Verbose = a.Has("verbose"),
                TestDiagnostics = action == "test" && a.Has("test-diagnostics"),
            };
            r.ExtraArguments.AddRange(a.All("xcode-arg"));
            r.OnlyTests.AddRange(a.All("only"));
            if (string.IsNullOrEmpty(r.Scheme) && project.Kind != MacProjectKind.SwiftPackage)
                r.Scheme = Schemes.First(s.Bridge, project, s.DeveloperDir);
            if (string.IsNullOrEmpty(r.Scheme) && project.Kind == MacProjectKind.SwiftPackage && r.Destination.Kind != Destination.Kinds.Mac)
                r.Scheme = Schemes.First(s.Bridge, project, s.DeveloperDir);
            // A simulator by its name: xcodebuild takes identifiers alone.
            if (r.Destination.Kind == Destination.Kinds.Simulator)
                r.Destination = Devices.FindSimulator(s.Bridge, s.DeveloperDir, r.Destination.Id).Destination;
            return r;
        }

        static int Build(Args a, string action)
        {
            bool msbuild = a.Has("msbuild");
            // What the command line alone shows to be wrong is said before a VM starts for it.
            if (action == "test" && a.Get("result-bundle") != null && !a.Has("list") &&
                MacProject.Find(a.Arg(0, "PROJECT")).Kind == MacProjectKind.SwiftPackage &&
                Destination.Parse(a.Get("destination")).Kind == Destination.Kinds.Mac)
                throw new UsageException("A Swift package tested on this Mac runs through swift test, which writes no result bundle: " +
                                         "--junit FILE gives its report, or --destination simulator:NAME tests it through Xcode.");
            Session s = Connect(a);
            BuildRequest r = Request(a, s, action);
            if (action == "test" && a.Has("list"))
                return ListTests(s, r, a);
            string resultsFile = a.Get("results");
            string junitFile = a.Get("junit");
            string bundleFolder = a.Get("result-bundle");
            string resultBundle = null;
            LiveTests live = null;
            LiveFolder liveBundle = null;
            string reports = null;
            if (action == "test")
            {
                string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
                if (r.Project.Kind == MacProjectKind.SwiftPackage && r.Destination.Kind == Destination.Kinds.Mac)
                {
                    r.XunitReport = $"{r.Project.DerivedData(s.Env.Home)}/Tests/{stamp}.xml";
                }
                else if (bundleFolder != null)
                {
                    // Xcode writes the bundle into the VM's transfer folder, which is a folder of Windows: its files are
                    // on this PC as Xcode writes them, and go on to the folder asked for while the tests run.
                    if (!Transfer.Has(s.Vm))
                        throw new VMacException($"{s.Vm.DisplayName} has no transfer folder yet: shut it down and start it again.");
                    string id = stamp + "-" + Guid.NewGuid().ToString("n").Substring(0, 6);
                    reports = Path.Combine(Transfer.Root(s.Vm), "reports", id);
                    Directory.CreateDirectory(reports);
                    string name = (r.Scheme ?? r.Project.Name) + ".xcresult";
                    r.ResultBundle = resultBundle = $"{Transfer.MacRoot}/reports/{id}/{name}";
                    string target = bundleFolder.EndsWith(".xcresult", StringComparison.OrdinalIgnoreCase) ? Path.GetFullPath(bundleFolder)
                        : Path.Combine(Path.GetFullPath(bundleFolder), name);
                    if (Directory.Exists(target))
                        Directory.Delete(target, true);
                    liveBundle = new LiveFolder(Path.Combine(reports, name), target);
                }
                else
                    r.ResultBundle = resultBundle = $"{r.Project.DerivedData(s.Env.Home)}/Tests/{stamp}.xcresult";
                s.Bridge.MustRun("Making the results' folder", new RemoteCommand("/bin/mkdir", "-p", r.Project.DerivedData(s.Env.Home) + "/Tests"));
                // The tests as they end: a build agent's page shows them during the run.
                live = new LiveTests();
                if (junitFile != null || resultsFile != null)
                {
                    DateTime written = DateTime.MinValue;
                    string title = r.Scheme ?? r.Project.Name;
                    live.Changed += () =>
                    {
                        if ((DateTime.UtcNow - written).TotalMilliseconds < 500)
                            return;
                        written = DateTime.UtcNow;
                        try
                        {
                            if (junitFile != null)
                                JUnit.Save(junitFile, live.Run, title, false);
                            if (resultsFile != null)
                                File.WriteAllText(resultsFile, Json.Write(live.Run));
                        }
                        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                        {
                        }
                    };
                }
            }
            TextWriter log = null;
            if (a.Get("log") is string logFile)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(logFile)));
                log = new StreamWriter(logFile, false, new UTF8Encoding(false));
            }
            string what = r.Scheme ?? r.Project.Name;
            Console.WriteLine($"{Verb(action)} {what} ({r.Configuration}) for {DestinationName(r.Destination)} in {s.Vm.DisplayName}, with " +
                              $"{s.DeveloperDir.Replace("/Contents/Developer", "")}");
            BuildOutcome o;
            CancellationToken cancel = CtrlC();
            // The certificates of this build alone: in a keychain that goes when the build has ended.
            SigningOptions signing = action == "clean" ? null : JobCommands.SigningOf(a);
            SigningSession keychain = signing != null ? SigningSession.Begin(s.Vm, s.Env.User, signing, cancel) : null;
            if (keychain != null)
                Console.WriteLine($"A keychain for this build holds {keychain.Summary}.");
            try
            {
                o = XcodeBuild.Run(s.Bridge, s.Map, r, s.DeveloperDir, s.Env.Home, Console.WriteLine, log, cancel, live != null ? live.Line : (Action<string>)null);
            }
            finally
            {
                keychain?.Dispose();
                log?.Dispose();
            }
            // Sources a build generates into the project's folder belong on Windows too.
            if (action != "clean")
            {
                int back = r.Project.Mirror.SyncBack();
                if (back > 0)
                    Console.WriteLine($"{back} files the build wrote came back to Windows.");
            }
            if (action == "test")
            {
                TestRun results = TestResults.Read(s.Bridge, s.Map, r, s.DeveloperDir);
                // A package on the Mac: swift test reports XCTest's tests only in what it prints.
                if (!string.IsNullOrEmpty(r.XunitReport))
                    results = TestResults.WithPrinted(results, live.Run);
                // The result bundle has the last word; where a run left none, what the tests printed stands.
                else if (results.Results.Count == 0 && live.Run.Results.Count > 0)
                {
                    results = live.Run;
                    foreach (TestResult unfinished in results.Results.Where(x => x.Outcome == "running"))
                        unfinished.Outcome = "failed";
                }
                Console.WriteLine(results.Summary);
                if (resultsFile != null)
                    File.WriteAllText(resultsFile, Json.Write(results));
                if (junitFile != null)
                {
                    JUnit.Save(junitFile, results, r.Scheme ?? r.Project.Name, true);
                    Console.WriteLine($"JUnit report: {Path.GetFullPath(junitFile)}");
                }
                if (liveBundle != null)
                {
                    liveBundle.Dispose();
                    Console.WriteLine($"Result bundle: {liveBundle.Target} ({liveBundle.Files} files)");
                    try
                    {
                        Directory.Delete(reports, true);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        Log.Warn($"{reports}: {e.Message}");
                    }
                }
            }
            string time = o.Time.TotalSeconds < 90 ? $"{o.Time.TotalSeconds:0.0} s" : $"{o.Time.TotalMinutes:0.0} min";
            if (o.Cancelled)
                Console.WriteLine($"{Verb(action)} stopped after {time}.");
            else
                Console.WriteLine($"{(o.Succeeded ? "Done" : "Failed")} after {time}: {o.Errors} errors, {o.Warnings} warnings.");
            // MSBuild counts the messages; where the tool failed without one, this one says so.
            if (!o.Succeeded && o.Errors == 0 && msbuild && !o.Cancelled)
                Console.WriteLine($"xcodebuild : error : {Verb(action)} {what} failed with exit code {o.ExitCode}. The output above has the reason.");
            return o.Succeeded ? 0 : o.Cancelled ? 130 : 1;
        }

        static string Verb(string action) => action == "test" ? "Testing" : action == "clean" ? "Cleaning" : "Building";

        static string DestinationName(Destination d)
        {
            switch (d.Kind)
            {
                case Destination.Kinds.Simulator: return "the simulator " + d.Id;
                case Destination.Kinds.Device: return "the device " + d.Id;
                case Destination.Kinds.Generic: return "any " + d.Platform + " device";
                default: return "this Mac";
            }
        }

        static int ListTests(Session s, BuildRequest r, Args a)
        {
            List<TestCase> tests = TestResults.Enumerate(s.Bridge, s.Map, r, s.DeveloperDir, s.Env.Home, Console.Error.WriteLine);
            if (a.Get("results") is string file)
                File.WriteAllText(file, Json.Write(tests));
            if (a.Has("json"))
                Output.Json(tests);
            else
                foreach (TestCase t in tests)
                    Console.WriteLine(t.Id);
            return 0;
        }

        // ------------------------------------------------------------------ archive

        static int Archive(Args a)
        {
            bool msbuild = a.Has("msbuild");
            Session s = Connect(a);
            MacProject project = MacProject.Find(a.Arg(0, "PROJECT"));
            RequireXcodeReady(s);
            Sync(s, project, a);
            var r = new BuildRequest
            {
                Project = project,
                Scheme = a.Get("scheme"),
                Configuration = a.Get("configuration") ?? "Release",
                Action = "archive",
                Xcode = a.Get("xcode"),
                Verbose = a.Has("verbose"),
            };
            r.ExtraArguments.AddRange(a.All("xcode-arg"));
            if (string.IsNullOrEmpty(r.Scheme))
                r.Scheme = Schemes.First(s.Bridge, project, s.DeveloperDir);
            r.Destination = a.Get("destination") is string named ? Destination.Parse(named) : XcodeArchive.DestinationOf(s.Bridge, r, s.DeveloperDir, s.Env.Home);
            if (r.Destination.Kind == Destination.Kinds.Simulator || r.Destination.Kind == Destination.Kinds.Device)
                throw new UsageException("an archive is for every device of a platform: --destination generic:iOS, or mac.");
            string method = a.Get("method") ?? "debugging";
            string output = Path.GetFullPath(a.Get("out") ?? Path.Combine(project.WindowsFolder, "build", "archive"));
            string options = a.Get("export-options") is string file ? Path.GetFullPath(file) : null;
            TextWriter log = null;
            if (a.Get("log") is string logFile)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(logFile)));
                log = new StreamWriter(logFile, false, new UTF8Encoding(false));
            }
            Console.WriteLine($"Archiving {r.Scheme} ({r.Configuration}) for {DestinationName(r.Destination)} in {s.Vm.DisplayName}, with " +
                              $"{s.DeveloperDir.Replace("/Contents/Developer", "")}");
            ArchiveOutcome o;
            CancellationToken cancel = CtrlC();
            // The certificates and profiles of this archive alone: in a keychain that goes when it is exported.
            SigningOptions signing = JobCommands.SigningOf(a);
            SigningSession keychain = signing != null ? SigningSession.Begin(s.Vm, s.Env.User, signing, cancel) : null;
            if (keychain != null)
                Console.WriteLine($"A keychain for this archive holds {keychain.Summary}.");
            try
            {
                o = XcodeArchive.Run(s.Bridge, s.Map, r, method, options, output, s.DeveloperDir, s.Env.Home, Console.WriteLine, log, cancel);
            }
            finally
            {
                keychain?.Dispose();
                log?.Dispose();
            }
            foreach (string note in o.Notes)
                Console.WriteLine(note);
            foreach (string made in o.Files)
                Console.WriteLine($"Exported {made} ({Output.Bytes(new FileInfo(made).Length)})");
            BuildOutcome b = o.Build;
            string time = b.Time.TotalSeconds < 90 ? $"{b.Time.TotalSeconds:0.0} s" : $"{b.Time.TotalMinutes:0.0} min";
            if (b.Cancelled)
                Console.WriteLine($"Archiving stopped after {time}.");
            else
                Console.WriteLine($"{(b.Succeeded ? "Done" : "Failed")} after {time}: {b.Errors} errors, {b.Warnings} warnings.");
            if (!b.Succeeded && b.Errors == 0 && msbuild && !b.Cancelled)
                Console.WriteLine($"xcodebuild : error : Archiving {r.Scheme} failed with exit code {b.ExitCode}. The output above has the reason.");
            if (a.Has("json") && b.Succeeded)
                Console.WriteLine(Json.Write(new Dictionary<string, object> { ["archive"] = o.MacArchive, ["files"] = o.Files }));
            return b.Succeeded ? 0 : b.Cancelled ? 130 : 1;
        }

        // ------------------------------------------------------------------ the Simulator

        static readonly string[] SimulatorActions =
        {
            "list", "boot", "shutdown", "erase", "screenshot", "record", "open-url", "install", "uninstall", "launch", "terminate", "push",
            "appearance", "location",
        };

        static int SimulatorCommand(Args a)
        {
            string action = a.Arg(0, "action: " + string.Join(", ", SimulatorActions));
            if (Array.IndexOf(SimulatorActions, action) < 0)
                throw new UsageException($"\"{action}\" is no action. Use one of: {string.Join(", ", SimulatorActions)}.");
            Session s = Connect(a, a.Has("json"));
            RequireXcodeReady(s);
            if (!MacEnvironment.IsXcode(s.DeveloperDir))
                throw new VMacException("The Simulator comes with Xcode, which macOS does not have: it has only the command line tools.");
            Action<string> status = t => Console.Error.WriteLine(t + "...");
            if (action == "list")
            {
                List<AppleDevice> all = Devices.Simulators(s.Bridge, s.DeveloperDir);
                if (a.Has("json"))
                {
                    Output.Json(all.Select(d => new Dictionary<string, object>
                    {
                        ["id"] = d.Id, ["name"] = d.Name, ["platform"] = d.Platform, ["os"] = d.OsVersion, ["state"] = d.State,
                        ["destination"] = d.Destination.ToString(),
                    }).ToList());
                    return 0;
                }
                Output.Table(new[] { "NAME", "SYSTEM", "STATE", "ID" },
                    all.Select(d => (IList<string>)new[] { d.Name, d.Platform + " " + d.OsVersion, d.State, d.Id }));
                return 0;
            }
            AppleDevice sim = Devices.FindSimulator(s.Bridge, s.DeveloperDir, a.Arg(1, "device: its name or identifier, as \"xcode-simulator list\" shows them"));
            string Value(int i, string what) => a.Arg(i, what);
            switch (action)
            {
                case "boot":
                    Simulator.EnsureBooted(s.Bridge, s.DeveloperDir, sim, status);
                    Console.WriteLine($"{sim.Name} runs.");
                    return 0;
                case "shutdown":
                    Simulator.Shutdown(s.Bridge, s.DeveloperDir, sim);
                    Console.WriteLine($"{sim.Name} is off.");
                    return 0;
                case "erase":
                    Simulator.Erase(s.Bridge, s.DeveloperDir, sim);
                    Console.WriteLine($"{sim.Name} is as new: its apps, files and settings are gone.");
                    return 0;
                case "screenshot":
                {
                    Simulator.EnsureBooted(s.Bridge, s.DeveloperDir, sim, status);
                    string file = a.Get("out") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "vMac-M",
                        $"{FileName(sim.Name)} {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png");
                    file = Path.GetFullPath(file);
                    Simulator.Screenshot(s.Bridge, s.DeveloperDir, sim, file);
                    Console.WriteLine(file);
                    return 0;
                }
                case "record":
                    Simulator.EnsureBooted(s.Bridge, s.DeveloperDir, sim, status);
                    return Record(s, sim, a);
                case "open-url":
                    Simulator.EnsureBooted(s.Bridge, s.DeveloperDir, sim, status);
                    Simulator.OpenUrl(s.Bridge, s.DeveloperDir, sim, Value(2, "address to open"));
                    Console.WriteLine($"{sim.Name} opens {a.Positional[2]}.");
                    return 0;
                case "install":
                    Simulator.EnsureBooted(s.Bridge, s.DeveloperDir, sim, status);
                    Simulator.Install(s.Bridge, s.DeveloperDir, sim, Value(2, "app: an .app folder of a build for the Simulator, or a ZIP file of one"));
                    Console.WriteLine($"{sim.Name} has {Path.GetFileName(a.Positional[2].TrimEnd('\\'))}.");
                    return 0;
                case "uninstall":
                    Simulator.EnsureBooted(s.Bridge, s.DeveloperDir, sim, status);
                    Simulator.Uninstall(s.Bridge, s.DeveloperDir, sim, Value(2, "app's bundle identifier"));
                    Console.WriteLine($"{a.Positional[2]} is gone from {sim.Name}.");
                    return 0;
                case "launch":
                {
                    Simulator.EnsureBooted(s.Bridge, s.DeveloperDir, sim, status);
                    string process = Simulator.Launch(s.Bridge, s.DeveloperDir, sim, Value(2, "app's bundle identifier"), a.Positional.Skip(3));
                    Console.WriteLine($"{a.Positional[2]} runs in {sim.Name} as process {process}.");
                    return 0;
                }
                case "terminate":
                    Simulator.EnsureBooted(s.Bridge, s.DeveloperDir, sim, status);
                    Simulator.Terminate(s.Bridge, s.DeveloperDir, sim, Value(2, "app's bundle identifier"));
                    Console.WriteLine($"{a.Positional[2]} ended in {sim.Name}.");
                    return 0;
                case "push":
                {
                    string bundle = Value(2, "app's bundle identifier");
                    string payload = Path.GetFullPath(Value(3, "file with the notification as JSON"));
                    if (!File.Exists(payload))
                        throw new VMacException($"There is no {payload}.");
                    Simulator.EnsureBooted(s.Bridge, s.DeveloperDir, sim, status);
                    Simulator.Push(s.Bridge, s.DeveloperDir, sim, bundle, File.ReadAllBytes(payload));
                    Console.WriteLine($"{sim.Name} got the notification for {bundle}.");
                    return 0;
                }
                case "appearance":
                {
                    string look = Value(2, "appearance: light or dark").ToLowerInvariant();
                    if (look != "light" && look != "dark")
                        throw new UsageException("the appearance is light or dark.");
                    Simulator.EnsureBooted(s.Bridge, s.DeveloperDir, sim, status);
                    Simulator.Appearance(s.Bridge, s.DeveloperDir, sim, look);
                    Console.WriteLine($"{sim.Name} looks {look}.");
                    return 0;
                }
                default: // location
                {
                    string place = Value(2, "place as LATITUDE,LONGITUDE, or clear");
                    bool clear = place.Equals("clear", StringComparison.OrdinalIgnoreCase);
                    string[] parts = place.Split(',');
                    if (!clear && (parts.Length != 2 ||
                                   !double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double lat) ||
                                   !double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double lon) ||
                                   lat < -90 || lat > 90 || lon < -180 || lon > 180))
                        throw new UsageException("the place is LATITUDE,LONGITUDE, such as 52.52,13.405, or clear. One that begins with a minus sign comes after --.");
                    Simulator.EnsureBooted(s.Bridge, s.DeveloperDir, sim, status);
                    Simulator.Location(s.Bridge, s.DeveloperDir, sim, clear ? null : place);
                    Console.WriteLine(clear ? $"{sim.Name} is at no set place." : $"{sim.Name} is at {place}.");
                    return 0;
                }
            }
        }

        /// <summary>A name as a file of Windows may have it.</summary>
        static string FileName(string name) => new string(name.Select(c => Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '-' : c).ToArray());

        /// <summary>
        /// Records the device's screen into a video on Windows: until Ctrl+C, or for --seconds. The
        /// Simulator writes the video in macOS, where the graphics card of the PC encodes it, and the
        /// file comes to Windows once it is whole.
        /// </summary>
        static int Record(Session s, AppleDevice sim, Args a)
        {
            string output = Path.GetFullPath(a.Get("out") ?? throw new UsageException("record needs the video's file: --out FILE.mp4"));
            string ext = Path.GetExtension(output).ToLowerInvariant();
            if (ext != ".mp4" && ext != ".mov")
                throw new UsageException("the video is an .mp4 or .mov file.");
            int seconds = a.Int("seconds", 0, 0, 86400);
            string mac = $"/tmp/vmac-m-record-{Guid.NewGuid():n}{ext}";
            RemoteCommand c = Simulator.RecordCommand(s.DeveloperDir, sim, mac, a.Get("codec") ?? "h264");
            var said = new StringBuilder();
            c.OnError = (b, o, n) =>
            {
                lock (said)
                    said.Append(Encoding.UTF8.GetString(b, o, n));
            };
            try
            {
                using (var stop = new ManualResetEventSlim(false))
                using (RemoteProcess p = s.Bridge.Start(c))
                {
                    p.CloseInput();
                    var drain = p.StandardOutput.CopyToAsync(Stream.Null);
                    Console.CancelKeyPress += (o, e) =>
                    {
                        e.Cancel = true;
                        stop.Set();
                    };
                    // The Simulator says once the first picture is in the video: the time counts from there.
                    bool Recording()
                    {
                        lock (said)
                            return said.ToString().IndexOf("Recording started", StringComparison.Ordinal) >= 0;
                    }
                    for (int i = 0; i < 600 && !Recording() && !p.HasExited && !stop.IsSet; i++)
                        stop.Wait(100);
                    if (Recording())
                        Console.Error.WriteLine(seconds > 0
                            ? $"Recording {sim.Name}'s screen for {seconds} seconds; Ctrl+C ends it sooner."
                            : $"Recording {sim.Name}'s screen; Ctrl+C ends it.");
                    DateTime started = DateTime.UtcNow;
                    while (!p.HasExited && !stop.IsSet && (seconds == 0 || (DateTime.UtcNow - started).TotalSeconds < seconds))
                        stop.Wait(200);
                    if (!p.HasExited)
                        p.Signal(RemoteProcess.Sigint);
                    if (!p.Exited.Wait(180000))
                    {
                        p.Kill();
                        throw new VMacException($"The Simulator did not finish the video of {sim.Name}.");
                    }
                    if (p.Exited.Result != 0)
                    {
                        string why;
                        lock (said)
                            why = said.ToString().Trim();
                        throw new VMacException($"The Simulator did not record {sim.Name}: {why}");
                    }
                }
                long size = MacFiles.Fetch(s.Bridge, mac, output);
                Console.WriteLine(output);
                Console.Error.WriteLine($"The video has {Output.Bytes(size)}.");
                return 0;
            }
            finally
            {
                s.Bridge.Run(new RemoteCommand("/bin/rm", "-f", "--", mac), 30000);
            }
        }

        // ------------------------------------------------------------------ the log

        static int LogStream(Args a)
        {
            Destination d = Destination.Parse(a.Get("destination"));
            if (d.Kind != Destination.Kinds.Mac && d.Kind != Destination.Kinds.Simulator)
                throw new VMacException("xcode-log shows the log of macOS (mac) or of a simulated device (simulator:NAME). An app on a connected " +
                                        "device shows what it prints where \"vmacmctl xcode-run\" starts it.");
            Session s = Connect(a, true);
            AppleDevice sim = null;
            if (d.Kind == Destination.Kinds.Simulator)
            {
                RequireXcodeReady(s);
                sim = Devices.FindSimulator(s.Bridge, s.DeveloperDir, d.Id);
                Simulator.EnsureBooted(s.Bridge, s.DeveloperDir, sim, t => Console.Error.WriteLine(t + "..."));
            }
            return Attach(s.Bridge, Simulator.LogCommand(s.DeveloperDir, sim, a.Get("process"), a.Get("predicate"), a.Get("level")));
        }

        /// <summary>
        /// The tests an editor lists before anything is built: XCTest cases, Swift Testing tests and
        /// Objective-C test methods, read from the project and its source files on Windows.
        /// </summary>
        static int Tests(Args a)
        {
            MacProject project = MacProject.Find(a.Arg(0, "PROJECT"));
            List<SourceTest> tests = SourceTests.Find(project);
            if (a.Has("json"))
            {
                Output.Json(tests.Select(t => new Dictionary<string, object>
                {
                    ["id"] = t.Id, ["target"] = t.Target, ["suite"] = t.Suite, ["name"] = t.Name, ["file"] = t.File ?? "", ["line"] = t.Line,
                }).ToList());
                return 0;
            }
            foreach (SourceTest t in tests)
                Console.WriteLine(t.Id);
            if (tests.Count == 0)
                Console.Error.WriteLine($"{project.Name} declares no tests: they count in a test target of the Xcode project, or in the package's Tests folder.");
            return 0;
        }

        // ------------------------------------------------------------------ run

        static int Run(Args a)
        {
            int code;
            try
            {
                code = RunProduct(a);
            }
            catch (Exception e) when (a.Has("pause") && (e is VMacException || e is UsageException))
            {
                Console.Error.WriteLine(e.Message);
                code = 1;
            }
            if (a.Has("pause"))
                PressAnyKey(code);
            return code;
        }

        /// <summary>Keeps a console window of its own open until a key is pressed, so its last lines stay readable.</summary>
        static void PressAnyKey(int code)
        {
            if (Console.IsInputRedirected)
                return;
            Console.WriteLine();
            Console.Write(code == 0 ? "The program ended. Press any key to close this window." : $"The program ended with exit code {code}. Press any key to close this window.");
            try
            {
                Console.ReadKey(true);
            }
            catch (InvalidOperationException)
            {
            }
        }

        static int RunProduct(Args a)
        {
            Session s = Connect(a);
            BuildRequest r = Request(a, s, "build");
            if (!a.Has("no-build"))
            {
                BuildOutcome o = XcodeBuild.Run(s.Bridge, s.Map, r, s.DeveloperDir, s.Env.Home, Console.WriteLine, null, CtrlC());
                if (!o.Succeeded)
                    return 1;
            }
            BuiltProduct product = Products.Find(s.Bridge, r, s.DeveloperDir, s.Env.Home);
            List<string> args = a.Rest.Count > 0 ? a.Rest : a.Positional.Skip(1).ToList();
            var env = new List<KeyValuePair<string, string>>();
            foreach (string e in a.All("env"))
            {
                int eq = e.IndexOf('=');
                if (eq <= 0)
                    throw new UsageException($"--env takes NAME=VALUE, not {e}");
                env.Add(new KeyValuePair<string, string>(e.Substring(0, eq), e.Substring(eq + 1)));
            }
            string cwd = null;
            if (a.Get("cd") is string folder)
            {
                string full = Path.GetFullPath(folder);
                cwd = r.Project.Mirror?.ToMac(full) ?? s.Map.Ensure(full);
            }
            switch (r.Destination.Kind)
            {
                case Destination.Kinds.Mac when !product.IsApp:
                {
                    var c = new RemoteCommand(product.MacExecutable);
                    c.Argv.AddRange(args);
                    c.Cwd = cwd ?? r.Project.MacFolder;
                    foreach (var kv in env)
                        c.Env[kv.Key] = kv.Value;
                    return Attach(s.Bridge, c);
                }
                case Destination.Kinds.Mac:
                {
                    var c = new RemoteCommand("/usr/bin/open", "-W", "-n");
                    foreach (var kv in env)
                    {
                        c.Argv.Add("--env");
                        c.Argv.Add(kv.Key + "=" + kv.Value);
                    }
                    c.Argv.Add(product.MacBundle);
                    if (args.Count > 0)
                    {
                        c.Argv.Add("--args");
                        c.Argv.AddRange(args);
                    }
                    if (cwd != null)
                        c.Cwd = cwd;
                    Console.WriteLine($"{product.Name} runs on macOS's screen; it ends when you quit it.");
                    return Attach(s.Bridge, c);
                }
                case Destination.Kinds.Simulator:
                {
                    AppleDevice sim = Devices.FindSimulator(s.Bridge, s.DeveloperDir, r.Destination.Id);
                    Devices.Boot(s.Bridge, s.DeveloperDir, sim, Console.WriteLine);
                    s.Bridge.MustRun("Installing the app", MacEnvironment.Tool(s.DeveloperDir, "/usr/bin/xcrun", "simctl", "install", sim.Id, product.MacBundle));
                    var c = MacEnvironment.Tool(s.DeveloperDir, "/usr/bin/xcrun", "simctl", "launch", "--console-pty", "--terminate-running-process",
                        sim.Id, product.BundleId);
                    c.Argv.AddRange(args);
                    foreach (var kv in env)
                        c.Env["SIMCTL_CHILD_" + kv.Key] = kv.Value;
                    Console.WriteLine($"{product.Name} runs in the simulated {sim.Name}; Ctrl+C ends it.");
                    return Attach(s.Bridge, c);
                }
                case Destination.Kinds.Device:
                {
                    s.Bridge.MustRun("Installing the app on the device", MacEnvironment.Tool(s.DeveloperDir, "/usr/bin/xcrun", "devicectl", "device",
                        "install", "app", "--device", r.Destination.Id, product.MacBundle), 1800000);
                    var c = MacEnvironment.Tool(s.DeveloperDir, "/usr/bin/xcrun", "devicectl", "device", "process", "launch", "--console",
                        "--terminate-existing", "--device", r.Destination.Id, product.BundleId);
                    c.Argv.AddRange(args);
                    foreach (var kv in env)
                        c.Env["DEVICECTL_CHILD_" + kv.Key] = kv.Value;
                    return Attach(s.Bridge, c);
                }
                default:
                    throw new VMacException("A program runs on this Mac, in a simulator or on a device: name one with --destination.");
            }
        }

        /// <summary>Runs a program in macOS with this console's input and output; Ctrl+C reaches it.</summary>
        static int Attach(MacBridge bridge, RemoteCommand c)
        {
            var stderr = Console.OpenStandardError();
            c.OnError = (b, o, n) =>
            {
                lock (stderr)
                {
                    stderr.Write(b, o, n);
                    stderr.Flush();
                }
            };
            using (RemoteProcess p = bridge.Start(c))
            {
                Console.CancelKeyPress += (s, e) =>
                {
                    e.Cancel = true;
                    p.Signal(RemoteProcess.Sigint);
                };
                var input = Task.Run(() =>
                {
                    try
                    {
                        using (Stream stdin = Console.OpenStandardInput())
                        {
                            var buf = new byte[4096];
                            int n;
                            while ((n = stdin.Read(buf, 0, buf.Length)) > 0)
                                p.StandardInput.Write(buf, 0, n);
                        }
                        p.CloseInput();
                    }
                    catch (IOException)
                    {
                    }
                });
                using (Stream stdout = Console.OpenStandardOutput())
                    p.StandardOutput.CopyTo(stdout);
                int code = p.Exited.Result;
                return code == int.MinValue ? 1 : code < 0 ? 128 - code : code;
            }
        }

        static int SyncCommand(Args a)
        {
            MacProject project = MacProject.Find(a.Arg(0, "PROJECT"));
            Session s = Connect(a);
            Sync(s, project, a);
            if (a.Has("back"))
            {
                int back = project.Mirror.SyncBack();
                if (back > 0)
                    Console.WriteLine($"{back} files came back from macOS.");
            }
            Console.WriteLine($"{project.Mirror.WindowsRoot} is {project.Mirror.MacRoot} in macOS.");
            return 0;
        }

        static int Shell(Args a)
        {
            List<string> words = a.Rest.Count > 0 ? a.Rest : a.Positional;
            if (words.Count == 0)
                throw new UsageException("name the command to run in macOS");
            Session s = Connect(a, true);
            // One word is a line for the shell; more are a program and its arguments.
            string line = words.Count == 1 ? words[0] : string.Join(" ", words.Select(QgaClient.ShellQuote));
            var c = MacEnvironment.Tool(s.DeveloperDir, "/bin/zsh", "-l", "-c", line);
            if (a.Get("cd") is string folder)
                c.Cwd = s.Map.Ensure(Path.GetFullPath(folder));
            return Attach(s.Bridge, c);
        }

        static int Open(Args a)
        {
            MacProject project = MacProject.Find(a.Arg(0, "PROJECT"));
            // Xcode shows on macOS's screen: a VM that is off starts with its window.
            Session s = Connect(a, false, true);
            // Xcode on macOS's screen works on the folder itself, through the shared folders: what it saves is on Windows at once.
            project.MapShared(s.Map);
            string app = s.DeveloperDir.EndsWith("/Contents/Developer", StringComparison.Ordinal)
                ? s.DeveloperDir.Substring(0, s.DeveloperDir.Length - "/Contents/Developer".Length)
                : throw new VMacException("macOS has no Xcode to open the project in.");
            string target = project.Kind == MacProjectKind.SwiftPackage ? project.MacPath + "/Package.swift" : project.MacPath;
            s.Bridge.MustRun("Opening Xcode", new RemoteCommand("/usr/bin/open", "-a", app, target));
            Console.WriteLine($"Xcode opens {project.Name} on macOS's screen.");
            return 0;
        }

        static int ShowVm(Args a)
        {
            Vm vm = PickVm(a);
            if (a.Has("json"))
            {
                Output.Json(new Dictionary<string, object> { ["name"] = vm.Name, ["display"] = vm.DisplayName, ["status"] = VmControl.RunState(vm) });
                return 0;
            }
            if (!vm.IsRunning)
            {
                string view = (vm.Settings.StartupView ?? "window").ToLowerInvariant();
                if (view == "headless")
                    view = "window";
                Console.Error.WriteLine($"Starting {vm.DisplayName}...");
                Launcher.Start(vm, view, false, s => Console.Error.WriteLine(s + "..."));
                AppLink.Send(new Dictionary<string, object> { ["command"] = "view", ["vm"] = vm.Name, ["view"] = view }, true);
                Console.WriteLine($"{vm.DisplayName} starts.");
                return 0;
            }
            if (AppLink.Send(new Dictionary<string, object> { ["command"] = "view", ["vm"] = vm.Name, ["view"] = "window" }, true) == null)
                throw new VMacException("The vMac-M app does not run, and cannot start here.");
            Console.WriteLine($"{vm.DisplayName} shows in its window.");
            return 0;
        }

        static int MacPath(Args a)
        {
            string path = Path.GetFullPath(a.Arg(0, "PATH"));
            Vm vm = PickVm(a);
            MacPathMap map = MacPathMap.For(vm);
            string folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            map.Ensure(folder);
            Console.WriteLine(map.ToMac(path));
            return 0;
        }

        static int Projects(Args a)
        {
            if (a.Get("remove") is string name)
            {
                if (!ProjectFolders.Unlink(name))
                    throw new VMacException($"There is no linked project folder {name}. \"vmacmctl xcode-projects\" lists them.");
                Console.WriteLine($"{ProjectFolders.MacRoot}/{name} is gone from macOS; its folder on Windows stays.");
                return 0;
            }
            if (a.Has("prune"))
                Console.WriteLine($"Unlinked {ProjectFolders.Prune()} folders that no longer exist.");
            var all = ProjectFolders.All();
            if (a.Has("json"))
            {
                Output.Json(all.Select(e => new Dictionary<string, object> { ["name"] = e.Name, ["windows"] = e.Target, ["mac"] = e.MacPath,
                    ["exists"] = Directory.Exists(e.Target) }).ToList());
                return 0;
            }
            Output.Table(new[] { "NAME", "IN MACOS", "ON WINDOWS" }, all.Select(e => (IList<string>)new[]
                { e.Name, e.MacPath, e.Target + (Directory.Exists(e.Target) ? "" : " (gone)") }));
            return 0;
        }

        static int New(Args a)
        {
            string name = a.Arg(0, "NAME");
            string template = a.Get("template") ?? throw new UsageException("name the kind of project with --template: " + string.Join(", ", Templates.Names));
            string folder = Path.GetFullPath(a.Get("folder") ?? Directory.GetCurrentDirectory());
            var made = Templates.Create(template, name, folder, a.Get("organization") ?? "com.example", !a.Has("no-macproj"));
            if (a.Has("json"))
            {
                Output.Json(made);
                return 0;
            }
            Console.WriteLine($"Made {made.Folder}:");
            foreach (string f in made.Files)
                Console.WriteLine("  " + f);
            return 0;
        }

        // ------------------------------------------------------------------ editors

        static int Lsp(Args a)
        {
            Console.InputEncoding = new UTF8Encoding(false);
            var projects = a.All("project");
            if (projects.Count == 0)
                throw new UsageException("name at least one project with --project");
            Session s = Connect(a, true);
            RequireXcodeReady(s);
            var list = new List<LanguageProject>();
            foreach (string spec in projects)
            {
                // PROJECT[|SCHEME[|DESTINATION]]: each project with its own scheme and destination ("|" is in no path of Windows)
                string[] parts = spec.Split('|');
                MacProject mp = MacProject.Find(parts[0]);
                Sync(s, mp, a, true);
                string scheme = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : a.Get("scheme");
                string destination = parts.Length > 2 && parts[2].Length > 0 ? parts[2] : a.Get("destination");
                var lp = new LanguageProject { Project = mp, Scheme = scheme, Destination = Destination.Parse(destination) };
                if (lp.Destination.Kind == Destination.Kinds.Simulator)
                {
                    try
                    {
                        lp.Destination = Devices.FindSimulator(s.Bridge, s.DeveloperDir, lp.Destination.Id).Destination;
                    }
                    catch (VMacException e)
                    {
                        // The index needs no particular device: any simulator of the platform serves it.
                        Console.Error.WriteLine(e.Message + " Code completion uses any iOS simulator.");
                        lp.Destination = Destination.Parse("generic:iOS Simulator");
                    }
                }
                list.Add(lp);
            }
            TextWriter log = a.Get("log") is string f ? TextWriter.Synchronized(new StreamWriter(f, false, new UTF8Encoding(false))) : null;
            try
            {
                var proxy = new LanguageServerProxy(s.Bridge, s.Map, list, s.DeveloperDir, s.Env.Home, log);
                using (Stream stdin = Console.OpenStandardInput())
                using (Stream stdout = Console.OpenStandardOutput())
                {
                    try
                    {
                        proxy.Run(stdin, stdout, msg => Console.Error.WriteLine(msg), CancellationToken.None).GetAwaiter().GetResult();
                    }
                    catch (Exception e) when (!(e is VMacException))
                    {
                        // An editor shows a language server's or debugger's errors; this one says what went wrong.
                        Log.Error("vmacmctl " + proxy.GetType().Name, e);
                        Console.Error.WriteLine(Log.Describe(e));
                        return 1;
                    }
                }
            }
            finally
            {
                log?.Dispose();
            }
            return 0;
        }

        static int Dap(Args a)
        {
            Session s = Connect(a, true);
            RequireXcodeReady(s);
            TextWriter log = a.Get("log") is string f ? TextWriter.Synchronized(new StreamWriter(f, false, new UTF8Encoding(false))) : null;
            try
            {
                var proxy = new DebugAdapterProxy(s.Bridge, s.Map, s.Env, s.DeveloperDir, log);
                using (Stream stdin = Console.OpenStandardInput())
                using (Stream stdout = Console.OpenStandardOutput())
                {
                    try
                    {
                        proxy.Run(stdin, stdout, CancellationToken.None).GetAwaiter().GetResult();
                    }
                    catch (Exception e) when (!(e is VMacException))
                    {
                        // An editor shows a language server's or debugger's errors; this one says what went wrong.
                        Log.Error("vmacmctl " + proxy.GetType().Name, e);
                        Console.Error.WriteLine(Log.Describe(e));
                        return 1;
                    }
                }
            }
            finally
            {
                log?.Dispose();
            }
            return 0;
        }
    }
}
