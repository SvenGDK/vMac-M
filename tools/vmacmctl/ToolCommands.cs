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
    /// vmacmctl's commands that move things between Windows and a VM, files and pictures of its screen,
    /// and the one that shows where the time of its graphics requests goes.
    /// </summary>
    static class ToolCommands
    {
        public static void Register(Cli.Program p)
        {
            p.Add("copy", "VM SOURCE... TARGET [--user NAME]",
                    "Copies files and folders between Windows and macOS. Write a path of macOS with mac: before it: " +
                    "\"vmacmctl copy macos C:\\Notes.txt mac:/Users/Shared/\" and \"vmacmctl copy macos mac:/var/log/install.log C:\\Logs\".",
                    Copy, ValueKind.Vm)
                .Opt("user", ValueKind.Text, "to macOS: the user the copies belong to (the one signed in at the Mac)", valueName: "NAME");

            p.Add("screenshot", "VM [--out FILE]",
                    "Saves a picture of a running VM's screen, also while its window is hidden or the VM runs with none.",
                    Screenshot, ValueKind.Vm)
                .Opt("out", ValueKind.File, "the picture's file: .png, .jpg or .bmp (Pictures\\vMac-M\\NAME TIME.png)", valueName: "FILE");

            p.Add("graphics-trace", "VM [--seconds N] [--parts] [-j]",
                    "Times macOS's graphics requests on a running VM and shows where their time goes: " +
                    "from macOS to QEMU, to Reims, to the GPU, and back to macOS. Use macOS meanwhile: the trace times what it draws.",
                    Trace, ValueKind.Vm)
                .Opt("seconds", ValueKind.Number, "how long to time them (5)", valueName: "N")
                .Opt("parts", help: "also every part that was timed: its count, average, usual time, 95 % and longest")
                .Opt("json", help: "JSON", shortName: "j");
        }

        static Vm Running(Args a)
        {
            Vm vm = Vm.Get(a.Arg(0, "VM"));
            if (!vm.IsRunning)
                throw new VMacException($"{vm.DisplayName} is not running. \"vmacmctl start {vm.Name}\" starts it.");
            return vm;
        }

        // ------------------------------------------------------------------ graphics-trace

        static int Trace(Args a)
        {
            Vm vm = Running(a);
            int seconds = a.Int("seconds", 5, GraphicsTrace.LeastSeconds, GraphicsTrace.MostSeconds);
            var cancel = Program.CtrlC();
            if (!a.Has("json"))
                Console.Error.WriteLine($"Timing the graphics requests of {vm.DisplayName} for {seconds} s.");
            GraphicsTrace trace = GraphicsTrace.Measure(vm, seconds, () => cancel.IsCancellationRequested);
            if (a.Has("json"))
            {
                Output.Json(trace.ToJson());
                return 0;
            }
            foreach (string line in trace.Lines(vm.DisplayName))
                Console.WriteLine(line);
            if (a.Has("parts") && trace.Parts.Count > 0)
            {
                Console.WriteLine();
                foreach (string line in trace.PartLines())
                    Console.WriteLine(line);
            }
            return 0;
        }

        // ------------------------------------------------------------------ copy

        const string MacPrefix = "mac:";

        static bool IsMac(string path) => path.StartsWith(MacPrefix, StringComparison.OrdinalIgnoreCase) && path.Length > MacPrefix.Length;

        static int Copy(Args a)
        {
            Vm vm = Running(a);
            List<string> paths = a.Positional.Skip(1).Concat(a.Rest).ToList();
            if (paths.Count < 2)
                throw new UsageException("copy takes what to copy and where to: vmacmctl copy VM SOURCE... TARGET, with mac: before the paths of macOS.");
            string target = paths[paths.Count - 1];
            List<string> sources = paths.Take(paths.Count - 1).ToList();
            bool toMac = IsMac(target);
            if (sources.Any(IsMac) == toMac || sources.Any(IsMac) != sources.All(IsMac))
                throw new UsageException("copy goes one way: from Windows to a mac: path, or from mac: paths to Windows.");
            if (!Transfer.Has(vm))
                throw new VMacException($"{vm.DisplayName} copies files from its next start: shut it down and start it again.");
            string user = a.Get("user") ?? "";
            if (user.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(user, @"^[A-Za-z0-9_][A-Za-z0-9_.-]*$"))
                throw new UsageException($"\"{user}\" is no user name of macOS.");
            return toMac ? CopyToMac(vm, sources, target.Substring(MacPrefix.Length), user) : CopyFromMac(vm, sources.Select(s => s.Substring(MacPrefix.Length)).ToList(), target, user);
        }

        static int CopyToMac(Vm vm, List<string> sources, string target, string user)
        {
            if (!target.StartsWith("/", StringComparison.Ordinal))
                throw new UsageException("Give the place in macOS as a whole path, such as mac:/Users/Shared/.");
            sources = sources.Select(Path.GetFullPath).ToList();
            foreach (string s in sources)
                if (!File.Exists(s) && !Directory.Exists(s))
                    throw new VMacException($"There is no file {s}.");
            var (batch, macBatch) = Transfer.NewBatch(vm, true);
            try
            {
                long all = Transfer.Measure(sources).Bytes;
                var progress = new Output.Progress();
                var cancel = Program.CtrlC();
                List<string> made = Transfer.CopyIn(sources, batch, done => progress.Report("Copying to " + vm.DisplayName, all > 0 ? done * 100.0 / all : -1),
                    () => cancel.IsCancellationRequested);
                progress.Report("Putting the files in place", -1);
                // The files belong to the person at the Mac, unless another user is named; with nobody signed in, to root.
                // Their times are those of the files of Windows; the owner the shared folder shows means nothing in macOS.
                const string script =
                    "dst=\"$1\"; owner=\"$2\"; shift 2\n" +
                    "[ -n \"$owner\" ] || owner=$(/usr/bin/stat -f %Su /dev/console 2>/dev/null)\n" +
                    "[ -n \"$owner\" ] || owner=root\n" +
                    "group=$(/usr/bin/id -gn \"$owner\" 2>/dev/null) || { echo \"macOS has no user $owner\" >&2; exit 1; }\n" +
                    "case \"$dst\" in */) /bin/mkdir -p \"$dst\" || exit 1;; esac\n" +
                    "[ $# -gt 1 ] && { /bin/mkdir -p \"$dst\" || exit 1; }\n" +
                    "for f in \"$@\"; do\n" +
                    "  if [ -d \"$dst\" ]; then t=\"${dst%/}/$(/usr/bin/basename \"$f\")\"; else t=\"$dst\"; fi\n" +
                    "  /bin/rm -rf \"$t\" && /bin/cp -Rp \"$f\" \"$t\" || exit 1\n" +
                    "  /usr/sbin/chown -R \"$owner:$group\" \"$t\" || exit 1\n" +
                    "done\n";
                var args = new List<string> { "-c", script, "sh", target, user };
                args.AddRange(made.Select(m => macBatch + "/" + Path.GetFileName(m)));
                QgaClient.ExecResult r;
                using (var qga = new QgaClient(vm, 15000))
                    r = qga.Exec("/bin/sh", args, null, 6 * 3600 * 1000);
                progress.Done();
                if (r.TimedOut || r.ExitCode != 0)
                    throw new VMacException($"macOS did not take the files: {(r.ErrorText + r.Text).Trim()}");
                Console.WriteLine($"{made.Count} {(made.Count == 1 ? "item" : "items")} ({Output.Bytes(all)}) copied to {target} in {vm.DisplayName}.");
                return 0;
            }
            catch (OperationCanceledException)
            {
                Console.Error.WriteLine("Stopped: nothing was copied to macOS.");
                return 130;
            }
            finally
            {
                Transfer.Remove(batch);
            }
        }

        static int CopyFromMac(Vm vm, List<string> sources, string target, string user)
        {
            foreach (string s in sources)
                if (!s.StartsWith("/", StringComparison.Ordinal) && !s.StartsWith("~", StringComparison.Ordinal))
                    throw new UsageException($"Give {s} as a whole path of macOS, such as mac:/Users/Shared/Notes.txt.");
            target = Path.GetFullPath(target);
            bool folder = sources.Count > 1 || Directory.Exists(target) || target.EndsWith("\\", StringComparison.Ordinal) || target.EndsWith("/", StringComparison.Ordinal);
            var (batch, macBatch) = Transfer.NewBatch(vm, false);
            try
            {
                var progress = new Output.Progress();
                progress.Report("Copying out of " + vm.DisplayName, -1);
                // "~" is the home of the user named, or of the person at the Mac.
                const string script =
                    "out=\"$1\"; user=\"$2\"; shift 2\n" +
                    "[ -n \"$user\" ] || user=$(/usr/bin/stat -f %Su /dev/console 2>/dev/null)\n" +
                    "home=$(/usr/bin/dscl . -read \"/Users/$user\" NFSHomeDirectory 2>/dev/null | /usr/bin/sed 's/^NFSHomeDirectory: //')\n" +
                    "for f in \"$@\"; do\n" +
                    "  case \"$f\" in \"~\"|\"~/\"*) f=\"$home${f#\\~}\";; esac\n" +
                    "  [ -e \"$f\" ] || { echo \"there is no $f\" >&2; exit 1; }\n" +
                    "  /bin/cp -R \"$f\" \"$out/\" || exit 1\n" +
                    "done\n";
                var args = new List<string> { "-c", script, "sh", macBatch, user };
                args.AddRange(sources);
                QgaClient.ExecResult r;
                using (var qga = new QgaClient(vm, 15000))
                    r = qga.Exec("/bin/sh", args, null, 6 * 3600 * 1000);
                if (r.TimedOut || r.ExitCode != 0)
                {
                    progress.Done();
                    string why = (r.ErrorText + r.Text).Trim();
                    if (why.IndexOf("Operation not permitted", StringComparison.OrdinalIgnoreCase) >= 0)
                        why += ". macOS keeps a person's Desktop, Documents and Downloads from other programs: copy the file to /Users/Shared in macOS first.";
                    throw new VMacException($"macOS did not give the files: {why}");
                }
                progress.Report("Putting the files in place", -1);
                if (folder)
                    Directory.CreateDirectory(target);
                else
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                int count = 0;
                long bytes = Transfer.Measure(new[] { batch }).Bytes;
                foreach (string item in Directory.GetFileSystemEntries(batch))
                {
                    // Finder's notes on a folder's look mean nothing to Windows.
                    if (Path.GetFileName(item) == ".DS_Store")
                        continue;
                    string to = folder ? Path.Combine(target, Path.GetFileName(item)) : target;
                    Place(item, to);
                    count++;
                }
                progress.Done();
                Console.WriteLine($"{count} {(count == 1 ? "item" : "items")} ({Output.Bytes(bytes)}) copied from {vm.DisplayName} to {target}.");
                return 0;
            }
            finally
            {
                Transfer.Remove(batch);
            }
        }

        /// <summary>Moves a file or folder out of the transfer folder to its place, over what is there; across drives, as a copy.</summary>
        static void Place(string from, string to)
        {
            bool isFolder = Directory.Exists(from);
            if (isFolder)
            {
                if (File.Exists(to))
                    throw new VMacException($"{to} is a file, and macOS gave a folder of that name.");
                if (!Directory.Exists(to) && string.Equals(Path.GetPathRoot(from), Path.GetPathRoot(to), StringComparison.OrdinalIgnoreCase))
                {
                    Directory.Move(Paths.Long(from), Paths.Long(to));
                    return;
                }
                Directory.CreateDirectory(to);
                foreach (string item in Directory.GetFileSystemEntries(from))
                    if (Path.GetFileName(item) != ".DS_Store")
                        Place(item, Path.Combine(to, Path.GetFileName(item)));
                return;
            }
            if (Directory.Exists(to))
                throw new VMacException($"{to} is a folder, and macOS gave a file of that name.");
            if (File.Exists(to))
            {
                File.SetAttributes(to, File.GetAttributes(to) & ~FileAttributes.ReadOnly);
                File.Delete(to);
            }
            // macOS marks some files read-only, which Windows would keep from being changed or deleted.
            File.SetAttributes(from, File.GetAttributes(from) & ~FileAttributes.ReadOnly);
            if (string.Equals(Path.GetPathRoot(from), Path.GetPathRoot(to), StringComparison.OrdinalIgnoreCase))
                File.Move(Paths.Long(from), Paths.Long(to));
            else
                File.Copy(Paths.Long(from), Paths.Long(to), true);
        }

        // ------------------------------------------------------------------ screenshot

        static int Screenshot(Args a)
        {
            Vm vm = Running(a);
            string file = a.Get("out");
            if (file == null)
                file = ScreenPicture.DefaultFile(vm);
            file = Path.GetFullPath(file);
            if (ScreenPicture.FormatOf(file) == null)
                throw new UsageException("The picture's file ends in .png, .jpg or .bmp.");
            ScreenPicture.Save(vm, file);
            Console.WriteLine(file);
            return 0;
        }
    }
}
