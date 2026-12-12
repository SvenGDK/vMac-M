// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VMacM.Cli;

namespace VMacM.Vmacmctl
{
    /// <summary>
    /// vmacmctl's commands for what Windows and macOS share on the desktop: files of Windows opened in
    /// Mac apps, the Mac apps Windows offers under "Open with", and the keyboard shortcuts of Coherence.
    /// </summary>
    static class CoherenceCommands
    {
        public static void Register(Cli.Program p)
        {
            p.Add("open", "VM [--app APP] FILE...",
                    "Opens files of Windows in macOS: in a Mac app, or each in the app macOS has for it. A file in a shared folder opens " +
                    "where it lies; what the app saves of any other file reaches the file of Windows too. A VM that is off starts first.",
                    Open, ValueKind.Vm)
                .Opt("app", ValueKind.Text, "the Mac app: its name, such as TextEdit, or its bundle ID", valueName: "APP");

            p.Add("launch-app", "VM APP",
                "Opens one Mac app on the Windows desktop, and nothing else of the VM: a VM that is off starts with no window, and one that runs " +
                "with none, also in vMac-M's service, shows the app's windows alone. Once the app's last window is closed, the VM runs on with no window.",
                LaunchApp, ValueKind.Vm, ValueKind.Text);

            p.Add("open-with", "VM [--apps] [--refresh] [--add APP [--types \"EXT...\"] [--no-shortcut]] [--remove APP] [--remove-all] [-j]",
                    "Lists the Mac apps Windows offers under \"Open with\", or changes them. --apps lists the apps macOS has, with the kinds of " +
                    "files each opens.",
                    OpenWithCommand, ValueKind.Vm)
                .Opt("apps", help: "the apps macOS has")
                .Opt("refresh", help: "reads the apps from macOS anew; the VM must run")
                .Opt("add", ValueKind.Text, "have Windows offer a Mac app: its name or bundle ID", valueName: "APP", repeatable: true)
                .Opt("types", ValueKind.Text, "with --add: the file name extensions to offer it for, such as \"txt md\"; none: those the app names",
                    valueName: "EXT...")
                .Opt("no-shortcut", help: "with --add: no shortcut of the app in the Start menu")
                .Opt("remove", ValueKind.Text, "offer a Mac app no longer", valueName: "APP", repeatable: true)
                .Opt("remove-all", help: "offer none of the VM's apps any longer")
                .Opt("json", help: "JSON", shortName: "j");

            p.Add("keymap", "[--add FROM=TO [--app APP] [--note TEXT]] [--remove FROM [--app APP]] [--reset] [-j]",
                    "Lists the shortcuts of the \"windows\" keymap, which gives macOS's windows the shortcuts of Windows in Coherence, or changes " +
                    "your own rules. \"vmacmctl set VM --keymap windows|mac\" chooses a VM's keymap.",
                    KeymapCommand)
                .Opt("add", ValueKind.Text, "a rule of your own: a shortcut of Windows and what macOS gets, such as Ctrl+Shift+Z=Cmd+Shift+Z; " +
                                            "FROM= passes the keys on as they are", valueName: "FROM=TO", repeatable: true)
                .Opt("app", ValueKind.Text, "the rule is one app's alone: its bundle ID, or terminals", valueName: "APP")
                .Opt("note", ValueKind.Text, "what the rule is for", valueName: "TEXT")
                .Opt("remove", ValueKind.Text, "takes away a rule of your own", valueName: "FROM", repeatable: true)
                .Opt("reset", help: "takes away all rules of your own")
                .Opt("json", help: "JSON", shortName: "j");
        }

        // ------------------------------------------------------------------ open

        static int Open(Args a)
        {
            Vm vm = Vm.Get(a.Arg(0, "VM"));
            List<string> files = a.Positional.Skip(1).Concat(a.Rest).Select(f => Path.GetFullPath(f)).ToList();
            string bundle = a.Has("app") ? AppOf(vm, a.Get("app")).Bundle : "-";
            if (files.Count == 0 && bundle == "-")
                throw new VMacException("Name the files to open: vmacmctl open VM [--app APP] FILE...");
            foreach (string f in files)
                if (!File.Exists(f) && !Directory.Exists(f))
                    throw new VMacException($"There is no file {f}.");
            var request = new Dictionary<string, object> { ["command"] = "open", ["vm"] = vm.Name, ["bundle"] = bundle, ["files"] = files.ToArray() };
            if (AppLink.Send(request, true) == null)
                throw new VMacException("The vMac-M app does not run, and cannot start here: it opens the files and keeps them in step with macOS.");
            string what = files.Count == 0 ? "the app" : files.Count == 1 ? Path.GetFileName(files[0]) : files.Count + " files";
            Console.WriteLine(vm.IsRunning ? $"{vm.DisplayName} opens {what}." : $"{vm.DisplayName} starts, and opens {what} once someone is signed in.");
            return 0;
        }

        // ------------------------------------------------------------------ launch-app

        static int LaunchApp(Args a)
        {
            if (a.Positional.Count > 2)
                throw new UsageException($"\"{a.Positional[2]}\" is a word too many. An app's name with spaces goes in quotes: \"Activity Monitor\".");
            Vm vm = Vm.Get(a.Arg(0, "VM"));
            string text = a.Arg(1, "the app's name or bundle ID");
            // The app as vMac-M knows it; a name it has not read yet goes to macOS as it is, which knows its own apps.
            string app;
            try
            {
                app = AppOf(vm, text).Bundle;
            }
            catch (VMacException) when (OpenWith.KnownApps(vm).Count == 0)
            {
                app = text.Trim();
            }
            var request = new Dictionary<string, object> { ["command"] = "launch", ["vm"] = vm.Name, ["bundle"] = app, ["appOnly"] = true };
            if (AppLink.Send(request, true) == null)
                throw new VMacException("The vMac-M app does not run, and cannot start here: it shows the app's windows on the desktop. Run this at your desktop.");
            Console.WriteLine(vm.IsRunning
                ? $"{vm.DisplayName} opens {text}; its windows show on the Windows desktop."
                : $"{vm.DisplayName} starts with its window off the screen and opens {text} once macOS has started and someone is signed in.");
            return 0;
        }

        /// <summary>A Mac app by its bundle ID or its name: among those Windows offers, then among those macOS is known to have.</summary>
        static MacApp AppOf(Vm vm, string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0)
                throw new VMacException("Name the app: its name, such as TextEdit, or its bundle ID.");
            List<MacApp> known = OpenWith.KnownApps(vm);
            foreach (OpenWithEntry e in OpenWith.Registered(vm))
                if (!known.Any(k => k.Bundle.Equals(e.Bundle, StringComparison.OrdinalIgnoreCase)))
                    known.Add(new MacApp { Bundle = e.Bundle, Name = e.Name, Extensions = e.Extensions });
            MacApp app = known.FirstOrDefault(k => k.Bundle.Equals(text, StringComparison.OrdinalIgnoreCase))
                         ?? known.FirstOrDefault(k => k.Name.Equals(text, StringComparison.OrdinalIgnoreCase));
            if (app != null)
                return app;
            List<MacApp> close = known.Where(k => k.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (close.Count == 1)
                return close[0];
            // A bundle ID vMac-M has not seen is taken as it is: macOS knows whether it has the app.
            if (text.Contains(".") && !text.Contains(" "))
                return new MacApp { Bundle = text, Name = text.Substring(text.LastIndexOf('.') + 1) };
            if (close.Count > 1)
                throw new VMacException($"\"{text}\" fits more than one app: {string.Join(", ", close.Select(c => c.Name))}.");
            throw new VMacException(known.Count == 0
                ? $"vMac-M has not read {vm.DisplayName}'s apps yet: \"vmacmctl open-with {vm.Name} --apps --refresh\" does, with the VM running. Or give the bundle ID."
                : $"{vm.DisplayName} has no app named {text}. \"vmacmctl open-with {vm.Name} --apps\" lists them.");
        }

        // ------------------------------------------------------------------ open-with

        static int OpenWithCommand(Args a)
        {
            Vm vm = Vm.Get(a.Arg(0, "VM"));
            bool changed = false;
            if (a.Has("refresh"))
            {
                if (!vm.IsRunning)
                    throw new VMacException($"{vm.DisplayName} is not running: macOS tells its apps while it runs. \"vmacmctl start {vm.Name}\" starts it.");
                List<MacApp> read = OpenWith.ReadApps(vm);
                if (!a.Has("json"))
                    Console.Error.WriteLine($"{vm.DisplayName} has {read.Count} apps.");
            }
            if (a.Has("remove-all"))
            {
                int n = OpenWith.Registered(vm).Count;
                OpenWith.RemoveAll(vm);
                Console.WriteLine(n == 0 ? $"Windows offered no app of {vm.DisplayName}." : $"Windows offers {n} app{(n == 1 ? "" : "s")} of {vm.DisplayName} no longer.");
                changed = true;
            }
            foreach (string name in a.All("remove"))
            {
                MacApp app = AppOf(vm, name);
                if (!OpenWith.Remove(vm, app.Bundle))
                    throw new VMacException($"Windows does not offer {app.Name} of {vm.DisplayName}.");
                Console.WriteLine($"Windows offers {OpenWith.DisplayName(vm, app.Name)} no longer.");
                changed = true;
            }
            List<string> adds = a.All("add");
            if (a.Has("types") && adds.Count != 1)
                throw new VMacException("--types goes with one --add: the extensions are that app's.");
            foreach (string name in adds)
            {
                MacApp app = AppOf(vm, name);
                List<string> types = a.Has("types")
                    ? OpenWith.Clean(a.Get("types").Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                    : app.Extensions;
                string icon = Path.Combine(Paths.Cache, "icons", vm.Name, app.Bundle + ".ico");
                OpenWithEntry e = OpenWith.Add(vm, app.Bundle, app.Name, types, File.Exists(icon) ? icon : null, !a.Has("no-shortcut"));
                Console.WriteLine($"Windows offers {OpenWith.DisplayName(vm, e.Name)} under \"Open with\" for " +
                                  (e.Extensions.Count == 0 ? "every file, under \"Choose another app\"" : string.Join(", ", e.Extensions.Select(x => "." + x))) +
                                  (e.Shortcut ? ", and in the Start menu." : "."));
                changed = true;
            }
            if (changed)
            {
                // The app gives an offered app its icon, which macOS tells it.
                AppLink.TrySend(new Dictionary<string, object> { ["command"] = "refresh", ["vm"] = vm.Name }, 200);
                return 0;
            }
            if (a.Has("apps"))
                return ListApps(vm, a.Has("json"));
            List<OpenWithEntry> offered = OpenWith.Registered(vm);
            if (a.Has("json"))
            {
                Console.WriteLine(Json.Pretty(Json.Write(offered.Select(e => new Dictionary<string, object>
                {
                    ["bundle"] = e.Bundle, ["name"] = e.Name, ["shownAs"] = OpenWith.DisplayName(vm, e.Name), ["extensions"] = e.Extensions,
                    ["program"] = Path.Combine(OpenWith.Folder(vm), e.Exe), ["shortcut"] = e.Shortcut ? OpenWith.ShortcutFile(vm, e) : null,
                }).ToList())));
                return 0;
            }
            if (offered.Count == 0)
            {
                Console.WriteLine($"Windows offers no app of {vm.DisplayName} under \"Open with\". \"vmacmctl open-with {vm.Name} --add APP\" adds one; --apps lists the apps.");
                return 0;
            }
            Output.Table(new[] { "APP", "BUNDLE ID", "FILES" }, offered.Select(e => (IList<string>)new[]
            {
                OpenWith.DisplayName(vm, e.Name), e.Bundle, e.Extensions.Count == 0 ? "every file" : string.Join(" ", e.Extensions),
            }));
            return 0;
        }

        static int ListApps(Vm vm, bool json)
        {
            List<MacApp> apps = OpenWith.KnownApps(vm);
            if (apps.Count == 0)
            {
                if (!vm.IsRunning)
                    throw new VMacException($"vMac-M has not read {vm.DisplayName}'s apps yet, and reads them while it runs: \"vmacmctl start {vm.Name}\" starts it.");
                apps = OpenWith.ReadApps(vm);
            }
            var offered = new HashSet<string>(OpenWith.Registered(vm).Select(e => e.Bundle), StringComparer.OrdinalIgnoreCase);
            if (json)
            {
                Console.WriteLine(Json.Pretty(Json.Write(apps.Select(x => new Dictionary<string, object>
                {
                    ["bundle"] = x.Bundle, ["name"] = x.Name, ["path"] = x.Path, ["extensions"] = x.Extensions, ["anyFile"] = x.Any,
                    ["offered"] = offered.Contains(x.Bundle),
                }).ToList())));
                return 0;
            }
            Output.Table(new[] { "APP", "BUNDLE ID", "OFFERED", "FILES" }, apps.Select(x => (IList<string>)new[]
            {
                x.Name, x.Bundle, offered.Contains(x.Bundle) ? "yes" : "",
                x.Extensions.Count == 0 ? (x.Any ? "every file" : "") : string.Join(" ", x.Extensions.Take(14)) + (x.Extensions.Count > 14 ? " ..." : ""),
            }));
            return 0;
        }

        // ------------------------------------------------------------------ keymap

        static int KeymapCommand(Args a)
        {
            List<KeyRule> own = Keymap.Custom();
            bool changed = false;
            string app = a.Has("app") ? a.Get("app").Trim() : null;
            if (app != null && app.Length == 0)
                app = null;
            if (a.Has("reset"))
            {
                Console.WriteLine(own.Count == 0 ? "There are no rules of your own." : $"{own.Count} rule{(own.Count == 1 ? "" : "s")} of your own taken away.");
                own.Clear();
                changed = true;
            }
            foreach (string from in a.All("remove"))
            {
                KeyChord chord = KeyChord.Parse(from);
                int n = own.RemoveAll(r => r.From.Equals(chord) && (app == null || string.Equals(r.App, app, StringComparison.OrdinalIgnoreCase)));
                if (n == 0)
                    throw new VMacException($"There is no rule of your own for {chord}{(app == null ? "" : " in " + app)}. \"vmacmctl keymap\" lists the rules.");
                Console.WriteLine($"The rule for {chord} is taken away.");
                changed = true;
            }
            foreach (string rule in a.All("add"))
            {
                int eq = rule.IndexOf('=');
                if (eq <= 0)
                    throw new VMacException($"\"{rule}\" is no rule: write the shortcut of Windows, =, and what macOS gets, such as Ctrl+Shift+Z=Cmd+Shift+Z.");
                var made = new KeyRule
                {
                    From = KeyChord.Parse(rule.Substring(0, eq)),
                    To = string.IsNullOrWhiteSpace(rule.Substring(eq + 1)) ? null : KeyChord.Parse(rule.Substring(eq + 1)),
                    App = app,
                    Note = a.Get("note", ""),
                    Custom = true,
                };
                if (made.From.Key == Keymap.AnyKey || made.From.Key == Keymap.Click)
                    throw new VMacException("A rule of your own names one key.");
                // A new rule for a shortcut takes the place of the old.
                own.RemoveAll(r => r.From.Equals(made.From) && string.Equals(r.App, made.App, StringComparison.OrdinalIgnoreCase));
                own.Insert(0, made);
                Console.WriteLine(made.To == null
                    ? $"{made.From} goes to macOS as it is{(app == null ? "" : " in " + app)}."
                    : $"{made.From} is {made.To.ToString(true)} in macOS{(app == null ? "" : ", in " + app)}.");
                changed = true;
            }
            if (changed)
            {
                Keymap.SaveCustom(own);
                // VMs in Coherence take the rules at once.
                AppLink.TrySend(new Dictionary<string, object> { ["command"] = "refresh" }, 200);
                return 0;
            }
            List<KeyRule> rules = Keymap.Rules(Keymap.Windows);
            if (a.Has("json"))
            {
                Console.WriteLine(Json.Pretty(Json.Write(rules.Select(r => new Dictionary<string, object>
                {
                    ["from"] = r.From.ToString(false), ["to"] = r.To?.ToString(true) ?? "", ["app"] = r.App ?? "", ["note"] = r.Note ?? "", ["own"] = r.Custom,
                }).ToList())));
                return 0;
            }
            Output.Table(new[] { "IN WINDOWS", "IN MACOS", "WHERE", "FOR" }, rules.Select(r => (IList<string>)new[]
            {
                r.From.ToString(false), r.To == null ? "the same keys" : r.To.ToString(true),
                r.App == null ? "every app" : r.App == Keymap.Terminals ? "terminal apps" : r.App, (r.Custom ? "(yours) " : "") + (r.Note ?? ""),
            }));
            Console.WriteLine();
            Console.WriteLine($"The first rule that fits a shortcut is taken. Your own rules are in {Keymap.File}.");
            return 0;
        }
    }
}
