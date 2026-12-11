// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using VMacM.Cli;

namespace VMacM.Vmacmsrvctl
{
    /// <summary>vmacmsrvctl wsl: vmacmctl and vmacmsrvctl in the Linux distributions of WSL (VMacM.Core\WslSetup.cs).</summary>
    static class WslCommands
    {
        static readonly string[] Actions = { "status", "install", "remove" };

        public static void Register(Cli.Program p)
        {
            Command wsl = p.Add("wsl", "status|install|remove [--distro NAME] [-j]",
                "vmacmctl and vmacmsrvctl in the shells of WSL: install puts them into this PC's Linux distributions, with Tab completion for bash, " +
                "zsh and fish; remove takes them out again; status shows which distributions have them.",
                Handle, ValueKind.Choice);
            wsl.ArgumentChoices = new[] { Actions };
            // The names complete, where WSL has distributions.
            string[] names = WslSetup.Names();
            wsl.Opt("distro", ValueKind.Text, "this distribution alone (install: every WSL 2 distribution with a shell; remove: every distribution)",
                    choices: names.Length > 0 ? names : null, valueName: "NAME")
                .Opt("json", help: "status: JSON", shortName: "j");
        }

        static int Handle(Args a)
        {
            string action = a.Arg(0, "action: status, install or remove");
            if (Array.IndexOf(Actions, action) < 0 || a.Positional.Count > 1)
                throw new UsageException("status, install or remove.");
            if (a.Has("json") && action != "status")
                throw new UsageException("--json goes with status.");
            List<WslDistribution> all = WslSetup.Distributions();
            if (all.Count == 0)
            {
                if (action == "status" && a.Has("json"))
                {
                    Output.Json(new List<object>());
                    return 0;
                }
                if (action == "install")
                    throw new VMacException("This PC has no WSL distribution to put the commands into. \"wsl --install\" sets one up.");
                Console.WriteLine("This PC has no WSL distribution. \"wsl --install\" sets one up.");
                return 0;
            }
            WslDistribution named = a.Get("distro") is string name ? WslSetup.Find(name) : null;
            switch (action)
            {
                case "install": return Install(all, named);
                case "remove": return Remove(all, named);
                default: return Status(named != null ? new List<WslDistribution> { named } : all, a.Has("json"));
            }
        }

        static int Status(List<WslDistribution> distributions, bool json)
        {
            // A distribution of a tool is never started; the others answer for themselves.
            List<WslState> states = distributions.Select(d => d.Owner != null ? new WslState { Distribution = d, Commands = "none" } : WslSetup.Look(d)).ToList();
            if (json)
            {
                Output.Json(states.Select(s => new Dictionary<string, object>
                {
                    ["name"] = s.Distribution.Name,
                    ["default"] = s.Distribution.Default,
                    ["wsl"] = s.Distribution.Version,
                    ["running"] = s.Distribution.Running,
                    ["owner"] = s.Distribution.Owner ?? "",
                    ["commands"] = s.Commands,
                    ["tools"] = s.Tools ?? "",
                    ["shells"] = s.Shells,
                    ["bashCompletion"] = s.BashCompletion,
                    ["problem"] = s.Problem ?? "",
                }).ToList());
                return 0;
            }
            Output.Table(new[] { "NAME", "WSL", "STATE", "SHELLS", "VMACMCTL AND VMACMSRVCTL" }, states.Select(s => (IList<string>)new[]
            {
                s.Distribution.Name + (s.Distribution.Default ? " (default)" : ""),
                s.Distribution.Version.ToString(),
                s.Distribution.Running ? "running" : "stopped",
                s.Shells.Count > 0 ? string.Join(", ", s.Shells) : "-",
                Describe(s),
            }));
            Console.WriteLine();
            Console.WriteLine("vmacmsrvctl wsl install puts the commands into every WSL 2 distribution with a shell, or with --distro NAME into one; " +
                              "vmacmsrvctl wsl remove takes them out again.");
            return 0;
        }

        static string Describe(WslState s)
        {
            if (s.Distribution.Owner != null)
                return $"none: {s.Distribution.Owner}'s own distribution, which vMac-M leaves as it is";
            if (s.NoShell)
                return "none: it has no shell (/bin/sh), so install leaves it out";
            switch (s.Commands)
            {
                case "current": return "current";
                case "other":
                    return "of another vMac-M" + (string.IsNullOrEmpty(s.Tools) || string.Equals(s.Tools, WslSetup.ToolsFolder, StringComparison.OrdinalIgnoreCase)
                        ? " version" : $" ({s.Tools})") + ": install brings them up to date";
                case "incomplete": return "incomplete: install puts them in again";
                case "none": return s.Distribution.Version == 1 ? "none (WSL 1: install takes it only by --distro)" : "none";
                default: return "unknown: " + s.Problem;
            }
        }

        static int Install(List<WslDistribution> all, WslDistribution named)
        {
            int done = 0, failed = 0;
            foreach (WslDistribution d in named != null ? new List<WslDistribution> { named } : all)
            {
                if (d.Owner != null)
                {
                    if (named != null)
                        throw new VMacException($"{d.Name} is {d.Owner}'s own distribution, which vMac-M leaves as it is.");
                    Console.WriteLine($"{d.Name}: left as it is, as {d.Owner}'s own distribution.");
                    continue;
                }
                if (d.Version == 1 && named == null)
                {
                    Console.WriteLine($"{d.Name}: left out, as a WSL 1 distribution. \"vmacmsrvctl wsl install --distro {d.Name}\" puts the commands into it.");
                    continue;
                }
                WslState s = WslSetup.Install(d);
                // The commands are scripts for /bin/sh: a distribution without it, as one that holds a tool's data alone, is none for them.
                if (s.NoShell && named == null)
                {
                    Console.WriteLine($"{d.Name}: left out, as it has no shell (/bin/sh).");
                    continue;
                }
                if (s.Commands != "current")
                {
                    Console.Error.WriteLine($"{d.Name}: nothing changed. {s.Problem}");
                    failed++;
                    continue;
                }
                done++;
                Console.WriteLine($"{d.Name}: vmacmctl and vmacmsrvctl are in {WslSetup.CommandFolder}, with Tab completion for bash, zsh and fish.");
                if (s.Problem != null)
                {
                    Console.Error.WriteLine($"{d.Name}: {s.Problem}");
                    failed++;
                }
                if (s.Shells.Contains("bash") && !s.BashCompletion)
                    Console.WriteLine($"{d.Name}: bash completes them in its login shells; with the package bash-completion, in every shell.");
                if (!s.Setsid)
                    Console.WriteLine($"{d.Name}: it has no setsid, so Ctrl+C ends a command whose output goes to a pipe at once, " +
                                      "before it ends what it started in macOS. The package util-linux brings setsid.");
                if (d.Version == 1)
                    Console.WriteLine($"{d.Name}: it is a WSL 1 distribution. vMac-M is tested with WSL 2.");
            }
            if (done > 0)
                Console.WriteLine("Shells that are open have the commands at once, and their Tab completion from the next shell on.");
            else if (failed == 0)
                Console.WriteLine("No distribution took the commands: name one with --distro.");
            return failed == 0 ? 0 : 1;
        }

        static int Remove(List<WslDistribution> all, WslDistribution named)
        {
            int failed = 0;
            foreach (WslDistribution d in named != null ? new List<WslDistribution> { named } : all)
            {
                if (d.Owner != null)
                {
                    if (named != null)
                        throw new VMacException($"{d.Name} is {d.Owner}'s own distribution, which vMac-M leaves as it is.");
                    continue;
                }
                WslState s = WslSetup.Remove(d);
                if (s.NoShell)
                    Console.WriteLine($"{d.Name}: it has none of vMac-M's commands.");
                else if (s.Problem != null)
                {
                    Console.Error.WriteLine($"{d.Name}: {s.Problem}");
                    failed++;
                }
                else if (s.Done.Count == 0)
                    Console.WriteLine($"{d.Name}: it has none of vMac-M's commands.");
                else
                    Console.WriteLine($"{d.Name}: vmacmctl, vmacmsrvctl and their Tab completion are gone ({s.Done.Count} files and folders).");
            }
            return failed == 0 ? 0 : 1;
        }
    }
}
