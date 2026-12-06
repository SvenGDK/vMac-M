// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.VisualStudio.ProjectSystem;
using Microsoft.VisualStudio.ProjectSystem.Debug;
using Microsoft.VisualStudio.ProjectSystem.Properties;
using Microsoft.VisualStudio.ProjectSystem.VS.Debug;

namespace VMacM.VisualStudio
{
    /// <summary>
    /// What F5 and Ctrl+F5 do for a project of the Mac. F5 starts Xcode's debugger through vMac-M's
    /// debug adapter (vmacmctl xcode-dap), which runs the program on this Mac, in a simulated device or
    /// on a connected device. Ctrl+F5 runs it through vmacmctl xcode-run in a console window of its own,
    /// which passes on its input and output.
    /// </summary>
    [ExportDebugger(SchemaName)]
    [AppliesTo(MacProjects.Capability)]
    public sealed class MacDebugLaunchProvider : DebugLaunchProviderBase
    {
        /// <summary>The debugger's page of the project's properties (MacDebugger.xaml), and the DebuggerFlavor that picks it.</summary>
        public const string SchemaName = "VMacMDebugger";

        [ImportingConstructor]
        public MacDebugLaunchProvider(ConfiguredProject configuredProject) : base(configuredProject)
        {
        }

        public override Task<bool> CanLaunchAsync(DebugLaunchOptions launchOptions) => Task.FromResult(true);

        public override async Task<IReadOnlyList<IDebugLaunchSettings>> QueryDebugTargetsAsync(DebugLaunchOptions launchOptions)
        {
            IProjectProperties props = ConfiguredProject.Services.ProjectPropertiesProvider.GetCommonProperties();
            async Task<string> P(string name) => ((await props.GetEvaluatedPropertyValueAsync(name).ConfigureAwait(false)) ?? "").Trim();

            string vmacmctl = Vmac.Vmacmctl ?? throw new InvalidOperationException(Vmac.NotInstalled);
            string projectDir = Path.GetDirectoryName(ConfiguredProject.UnconfiguredProject.FullPath);
            string macProject = await P("MacProject");
            if (macProject.Length == 0)
                throw new InvalidOperationException("The project names no Xcode project, workspace or Swift package: set it in the project's properties, on the Mac page.");
            macProject = Path.GetFullPath(Path.Combine(projectDir, macProject));
            string scheme = await P("MacScheme");
            string configuration = await P("MacConfiguration");
            if (configuration.Length == 0)
                configuration = await P("Configuration");
            string destination = await P("MacDestination");
            if (destination.Length == 0)
                destination = "mac";
            string vm = await P("MacVm");
            if (vm.Length == 0)
                vm = VMacMPackage.Instance?.Options.DefaultVm?.Trim() ?? "";
            string xcode = await P("MacXcode");
            string syncRoot = await P("MacSyncRoot");
            syncRoot = syncRoot.Length == 0 ? null : Path.GetFullPath(Path.Combine(projectDir, syncRoot));
            List<string> syncExclude = (await P("MacSyncExclude")).Split(';').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            List<string> arguments = Arguments.Split(await P("MacDebugArguments"));
            Dictionary<string, string> environment = Arguments.Environment(await props.GetEvaluatedPropertyValueAsync("MacDebugEnvironment") ?? "");
            string cwd = await P("MacDebugWorkingDirectory");
            cwd = cwd.Length == 0 ? null : Path.GetFullPath(Path.Combine(projectDir, cwd));
            bool stopOnEntry = string.Equals(await P("MacDebugStopOnEntry"), "true", StringComparison.OrdinalIgnoreCase);
            OptionsPage options = VMacMPackage.Instance?.Options;

            var settings = new DebugLaunchSettings(launchOptions)
            {
                LaunchOperation = DebugLaunchOperation.CreateProcess,
                CurrentDirectory = projectDir,
            };

            if ((launchOptions & DebugLaunchOptions.NoDebug) != 0)
            {
                // Start Without Debugging: vmacmctl runs what the build made, in a console window that stays until a key is pressed.
                var args = new List<string> { "xcode-run", macProject, "--no-build", "--pause", "--configuration", configuration, "--destination", destination };
                if (scheme.Length > 0)
                    args.AddRange(new[] { "--scheme", scheme });
                if (vm.Length > 0)
                    args.AddRange(new[] { "--vm", vm });
                if (xcode.Length > 0)
                    args.AddRange(new[] { "--xcode", xcode });
                if (options?.StartWithWindow == true)
                    args.Add("--window");
                if (syncRoot != null)
                    args.AddRange(new[] { "--sync-root", syncRoot });
                foreach (string x in syncExclude)
                    args.AddRange(new[] { "--sync-exclude", x });
                foreach (var kv in environment)
                    args.AddRange(new[] { "--env", kv.Key + "=" + kv.Value });
                if (cwd != null)
                    args.AddRange(new[] { "--cd", cwd });
                args.Add("--");
                args.AddRange(arguments);
                settings.Executable = vmacmctl;
                settings.Arguments = Vmac.Quote(args);
                settings.LaunchDebugEngineGuid = DebuggerEngines.NativeOnlyEngine;
                return new IDebugLaunchSettings[] { settings };
            }

            var launch = new Dictionary<string, object>
            {
                ["type"] = "vmac-m",
                ["request"] = "launch",
                ["name"] = Path.GetFileNameWithoutExtension(ConfiguredProject.UnconfiguredProject.FullPath),
                ["project"] = macProject,
                ["configuration"] = configuration,
                ["destination"] = destination,
                ["args"] = arguments,
                ["env"] = environment,
                ["stopOnEntry"] = stopOnEntry,
            };
            if (scheme.Length > 0)
                launch["scheme"] = scheme;
            if (vm.Length > 0)
                launch["vm"] = vm;
            if (xcode.Length > 0)
                launch["xcode"] = xcode;
            if (syncRoot != null)
                launch["syncRoot"] = syncRoot;
            if (syncExclude.Count > 0)
                launch["syncExclude"] = syncExclude;
            if (cwd != null)
                launch["cwd"] = cwd;
            if (options?.StartWithWindow == true)
                launch["window"] = true;
            if (options?.DebugAdapterLog == true)
                launch["log"] = Path.Combine(Path.GetTempPath(), "vmac-dap.log");
            settings.Executable = vmacmctl;
            settings.LaunchDebugEngineGuid = Guids.DebugEngineGuid;
            settings.Options = new JavaScriptSerializer().Serialize(launch);
            return new IDebugLaunchSettings[] { settings };
        }
    }

    /// <summary>The program's arguments and environment as the debugger's page has them.</summary>
    public static class Arguments
    {
        /// <summary>Splits arguments as a shell does: spaces separate them, quotes and backslashes keep them together.</summary>
        public static List<string> Split(string line)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(line))
                return list;
            var sb = new StringBuilder();
            bool inWord = false;
            char quote = '\0';
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (quote == '\'')
                {
                    if (c == '\'')
                        quote = '\0';
                    else
                        sb.Append(c);
                    continue;
                }
                if (c == '\\' && i + 1 < line.Length && (quote == '\0' || line[i + 1] == '"' || line[i + 1] == '\\'))
                {
                    sb.Append(line[++i]);
                    inWord = true;
                    continue;
                }
                if (quote == '"')
                {
                    if (c == '"')
                        quote = '\0';
                    else
                        sb.Append(c);
                    continue;
                }
                if (c == '"' || c == '\'')
                {
                    quote = c;
                    inWord = true;
                    continue;
                }
                if (char.IsWhiteSpace(c))
                {
                    if (inWord)
                    {
                        list.Add(sb.ToString());
                        sb.Clear();
                        inWord = false;
                    }
                    continue;
                }
                sb.Append(c);
                inWord = true;
            }
            if (inWord)
                list.Add(sb.ToString());
            return list;
        }

        /// <summary>NAME=VALUE pairs, one per line or separated by semicolons.</summary>
        public static Dictionary<string, string> Environment(string text)
        {
            var env = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string raw in (text ?? "").Split(new[] { '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string entry = raw.Trim();
                int eq = entry.IndexOf('=');
                if (eq <= 0)
                    continue;
                env[entry.Substring(0, eq).Trim()] = entry.Substring(eq + 1);
            }
            return env;
        }
    }
}
