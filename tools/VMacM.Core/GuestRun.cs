// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace VMacM
{
    /// <summary>What to run in macOS: a program, who runs it, where, and with which variables.</summary>
    public sealed class GuestCommand
    {
        public List<string> Argv = new List<string>();
        /// <summary>
        /// The macOS user it runs as: in a login shell (the user's PATH, Homebrew's too), and in the
        /// user's session where the user is signed in at the Mac. Null, empty or "root": root.
        /// </summary>
        public string User;
        /// <summary>The folder it runs in; null: the user's home, or / for root.</summary>
        public string Cwd;
        /// <summary>Variables for the program. They travel in a file only its user reads, never on a command line.</summary>
        public Dictionary<string, string> Env = new Dictionary<string, string>();
        /// <summary>What the program reads; null: nothing.</summary>
        public byte[] Input;

        public GuestCommand() { }

        public GuestCommand(params string[] argv) { Argv.AddRange(argv); }

        /// <summary>A shell script for macOS; @args are its $1, $2 and so on.</summary>
        public static GuestCommand Shell(string script, params string[] args)
        {
            var c = new GuestCommand("/bin/sh", "-c", script.Replace("\r\n", "\n"), "sh");
            c.Argv.AddRange(args);
            return c;
        }

        public bool AsRoot => string.IsNullOrEmpty(User) || User == "root";
    }

    public sealed class GuestResult
    {
        public int ExitCode = -1;
        public bool TimedOut;
        /// <summary>What the program printed, where no one took it while it ran.</summary>
        public byte[] Output = new byte[0];
        public byte[] Errors = new byte[0];
        public string Text => Encoding.UTF8.GetString(Output);
        public string ErrorText => Encoding.UTF8.GetString(Errors);
        /// <summary>Both, errors first, trimmed: for a message.</summary>
        public string All => (ErrorText + "\n" + Text).Trim();
    }

    /// <summary>
    /// Runs programs in macOS through macOS's guest agent, with what they print arriving while they
    /// run. The agent hands back a program's output only at its end, and scrambles megabytes of
    /// it, so the program prints into two files of root's, which this reads on as they grow: the
    /// agent's read stops at a file's end for good, and a seek to where the last read ended opens
    /// it for what came since (macOS 27.2.1, agent 1.4).
    ///
    /// The guest agent is taken only for the moment of each request, so other programs of vMac-M
    /// talk to macOS meanwhile, other runs of this too.
    /// </summary>
    public static class GuestRun
    {
        /// <summary>The most this keeps of a program's output where no one takes it while it runs.</summary>
        const long Kept = 64L * 1024 * 1024;

        static readonly System.Text.RegularExpressions.Regex UserName =
            new System.Text.RegularExpressions.Regex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]*\z");
        static readonly System.Text.RegularExpressions.Regex VariableName =
            new System.Text.RegularExpressions.Regex(@"^[A-Za-z_][A-Za-z0-9_]*\z");

        /// <summary>
        /// sh -c Launch sh FILES USER SCRIPT: runs the script with its output in FILES.out and
        /// FILES.err. For a user, sudo -i gives the user's login shell, and launchctl asuser the
        /// user's session of macOS where the user is signed in (the clipboard, open and the
        /// Simulator work there as in Terminal); a user who is not signed in runs without one.
        /// </summary>
        const string Launch =
            "f=$1; u=$2; s=$3\n" +
            ": > \"$f.out\"; : > \"$f.err\"\n" +
            "if [ -z \"$u\" ] || [ \"$u\" = root ]; then\n" +
            "  exec /bin/sh \"$s\" > \"$f.out\" 2> \"$f.err\"\n" +
            "fi\n" +
            "uid=$(/usr/bin/id -u -- \"$u\" 2>/dev/null) || { echo \"macOS has no user $u\" > \"$f.err\"; /bin/rm -f \"$s\"; exit 127; }\n" +
            "/usr/sbin/chown \"$u\" \"$s\"\n" +
            "if /bin/launchctl print \"gui/$uid\" >/dev/null 2>&1; then\n" +
            "  exec /bin/launchctl asuser \"$uid\" /usr/bin/sudo -u \"$u\" -i -- /bin/sh \"$s\" > \"$f.out\" 2> \"$f.err\"\n" +
            "fi\n" +
            "exec /usr/bin/sudo -u \"$u\" -i -- /bin/sh \"$s\" > \"$f.out\" 2> \"$f.err\"\n";

        /// <summary>The script that sets the variables and the folder and becomes the program. It removes itself as it starts.</summary>
        public static string ScriptOf(GuestCommand c)
        {
            if (c.Argv.Count == 0)
                throw new ArgumentException("no program");
            var sb = new StringBuilder();
            sb.Append("/bin/rm -f \"$0\"\n");
            foreach (var pair in c.Env ?? new Dictionary<string, string>())
            {
                if (!VariableName.IsMatch(pair.Key))
                    throw new VMacException($"\"{pair.Key}\" is no name of an environment variable.");
                sb.Append("export ").Append(pair.Key).Append('=').Append(QgaClient.ShellQuote(pair.Value ?? "")).Append('\n');
            }
            if (!string.IsNullOrEmpty(c.Cwd))
                sb.Append("cd ").Append(QgaClient.ShellQuote(c.Cwd)).Append(" || exit 127\n");
            sb.Append("exec");
            foreach (string a in c.Argv)
                sb.Append(' ').Append(QgaClient.ShellQuote(a));
            sb.Append('\n');
            return sb.ToString();
        }

        sealed class Tail
        {
            public readonly string Path;
            public long Handle = -1, Offset;
            public Tail(string path) { Path = path; }
        }

        /// <summary>Reads what a file got since the last read; false where the agent can't open it yet.</summary>
        static bool ReadOn(QgaClient qga, Tail t, Action<byte[], int> sink)
        {
            if (t.Handle < 0)
            {
                try
                {
                    t.Handle = Convert.ToInt64(qga.Execute("guest-file-open", new Dictionary<string, object> { ["path"] = t.Path, ["mode"] = "r" }),
                        CultureInfo.InvariantCulture);
                }
                catch (VMacException)
                {
                    return false;
                }
            }
            qga.Execute("guest-file-seek", new Dictionary<string, object> { ["handle"] = t.Handle, ["offset"] = t.Offset, ["whence"] = 0 });
            while (true)
            {
                var r = qga.Execute("guest-file-read", new Dictionary<string, object> { ["handle"] = t.Handle, ["count"] = 48 * 1024 }) as Dictionary<string, object>;
                if (!(r.Str("buf-b64") is string b) || b.Length == 0)
                    return true;
                byte[] bytes = Convert.FromBase64String(b);
                if (bytes.Length == 0)
                    return true;
                t.Offset += bytes.Length;
                sink(bytes, bytes.Length);
            }
        }

        static void Close(QgaClient qga, Tail t)
        {
            if (t.Handle < 0)
                return;
            try
            {
                qga.Execute("guest-file-close", new Dictionary<string, object> { ["handle"] = t.Handle });
            }
            catch (VMacException)
            {
            }
            t.Handle = -1;
        }

        /// <summary>Waits for a small program the agent started, so that the agent lets go of its record of it.</summary>
        static void Reap(QgaClient qga, long pid, int tries = 100)
        {
            for (int i = 0; i < tries; i++)
            {
                var s = qga.Execute("guest-exec-status", new Dictionary<string, object> { ["pid"] = pid }) as Dictionary<string, object>;
                if (s.Bool("exited"))
                    return;
                Thread.Sleep(20);
            }
        }

        static void Remove(QgaClient qga, params string[] files)
        {
            try
            {
                var started = qga.Execute("guest-exec", new Dictionary<string, object>
                {
                    ["path"] = "/bin/rm", ["arg"] = new[] { "-f" }.Concat(files).ToArray(), ["capture-output"] = false,
                }) as Dictionary<string, object>;
                Reap(qga, started.Long("pid"));
            }
            catch (VMacException)
            {
            }
        }

        /// <summary>
        /// Runs a program in macOS and waits for its end. @output and @errors get what it prints
        /// while it runs; without them the result holds it. A cancel or the time limit ends the
        /// program in macOS with every program it started.
        /// </summary>
        public static GuestResult Run(Vm vm, GuestCommand c, int timeoutSeconds = 3600, CancellationToken cancel = default,
            Action<byte[], int> output = null, Action<byte[], int> errors = null)
        {
            if (!c.AsRoot && !UserName.IsMatch(c.User))
                throw new VMacException($"\"{c.User}\" is no user name of macOS.");
            string id = Guid.NewGuid().ToString("n");
            string files = "/private/var/root/.vmac-m-run-" + id;
            string script = "/private/tmp/vmac-m-run-" + id + ".sh";
            var result = new GuestResult();
            var keptOut = new MemoryStream();
            var keptErr = new MemoryStream();
            Action<byte[], int> Keep(MemoryStream ms) => (b, n) =>
            {
                if (ms.Length < Kept)
                    ms.Write(b, 0, (int)Math.Min(n, Kept - ms.Length));
            };
            Action<byte[], int> takeOut = output ?? Keep(keptOut);
            Action<byte[], int> takeErr = errors ?? Keep(keptErr);

            long pid;
            using (var qga = new QgaClient(vm, 30000))
            {
                qga.WriteFile(script, Encoding.UTF8.GetBytes(ScriptOf(c)), "0700");
                var a = new Dictionary<string, object>
                {
                    ["path"] = "/bin/sh",
                    ["arg"] = new[] { "-c", Launch, "sh", files, c.AsRoot ? "" : c.User, script },
                    ["capture-output"] = false,
                };
                if (c.Input != null)
                    a["input-data"] = Convert.ToBase64String(c.Input);
                pid = (qga.Execute("guest-exec", a) as Dictionary<string, object>).Long("pid");
            }

            var outTail = new Tail(files + ".out");
            var errTail = new Tail(files + ".err");
            var deadline = DateTime.UtcNow.AddSeconds(Math.Max(1, timeoutSeconds));
            var running = Stopwatch.StartNew();
            try
            {
                Follow();
            }
            catch (Exception e) when (!(e is OperationCanceledException) && !(e is VMacException) && !(e is OutOfMemoryException))
            {
                // Whoever takes the output failed, a closed pipe for one: the program in macOS has no one left to run for.
                try
                {
                    using (var qga = new QgaClient(vm, 10000))
                    {
                        qga.EndProcessTree(pid);
                        Close(qga, outTail);
                        Close(qga, errTail);
                        Remove(qga, files + ".out", files + ".err", script);
                    }
                }
                catch (Exception x) when (x is VMacException || x is IOException || x is System.Net.Sockets.SocketException)
                {
                }
                throw;
            }
            result.Output = keptOut.ToArray();
            result.Errors = keptErr.ToArray();
            return result;

            void Follow()
            {
                while (true)
                {
                    // Quick at first, for commands that end at once; then four looks a second.
                    long ms = running.ElapsedMilliseconds;
                    bool stopped = cancel.WaitHandle.WaitOne(ms < 300 ? 20 : ms < 3000 ? 100 : 250);
                    using (var qga = new QgaClient(vm, 30000))
                    {
                        bool late = DateTime.UtcNow > deadline;
                        if (stopped || late)
                        {
                            qga.EndProcessTree(pid);
                            try
                            {
                                Reap(qga, pid);
                                ReadOn(qga, outTail, takeOut);
                                ReadOn(qga, errTail, takeErr);
                            }
                            catch (VMacException)
                            {
                            }
                            Close(qga, outTail);
                            Close(qga, errTail);
                            Remove(qga, files + ".out", files + ".err", script);
                            cancel.ThrowIfCancellationRequested();
                            result.TimedOut = true;
                            break;
                        }
                        var s = qga.Execute("guest-exec-status", new Dictionary<string, object> { ["pid"] = pid }) as Dictionary<string, object>;
                        bool exited = s.Bool("exited");
                        ReadOn(qga, outTail, takeOut);
                        ReadOn(qga, errTail, takeErr);
                        if (!exited)
                            continue;
                        // The signal that ended it, as a shell would report it.
                        result.ExitCode = s.Get("signal") != null && s.Get("exitcode") == null ? 128 + (int)s.Long("signal") : (int)s.Long("exitcode", -1);
                        Close(qga, outTail);
                        Close(qga, errTail);
                        Remove(qga, files + ".out", files + ".err");
                        break;
                    }
                }
            }
        }

        /// <summary>Runs a program and fails with what it printed where it fails.</summary>
        public static string Must(Vm vm, string what, GuestCommand c, int timeoutSeconds = 600, CancellationToken cancel = default)
        {
            GuestResult r = Run(vm, c, timeoutSeconds, cancel);
            if (r.TimedOut)
                throw new VMacException($"{what} took too long in macOS.");
            if (r.ExitCode != 0)
                throw new VMacException($"{what} did not work in macOS: {r.All}".TrimEnd(' ', ':'));
            return r.Text;
        }

        /// <summary>
        /// Waits until macOS's guest agent answers: macOS has started. It fails where the VM's
        /// QEMU ends first, or the time runs out.
        /// </summary>
        public static void WaitForMacos(Vm vm, int timeoutSeconds, CancellationToken cancel = default)
        {
            var until = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (!vm.IsRunning)
                    throw new VMacException($"{vm.DisplayName} stopped before macOS had started. \"reims-ctl logs {vm.Name}\" shows why.");
                try
                {
                    // One patient question in place of many short ones: nothing connects before macOS's agent
                    // has its channel open, and what did connect waits for its answer.
                    int patience = (int)Math.Max(5000, Math.Min(30000, (until - DateTime.UtcNow).TotalMilliseconds));
                    using (var qga = new QgaClient(vm, patience, cancel))
                        qga.Execute("guest-ping", null, 15000);
                    return;
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is System.Net.Sockets.SocketException)
                {
                    if (DateTime.UtcNow > until)
                        throw new VMacException($"macOS in {vm.DisplayName} does not answer within {timeoutSeconds} seconds. \"reims-ctl logs {vm.Name}\" shows why.");
                    if (cancel.WaitHandle.WaitOne(1000))
                        cancel.ThrowIfCancellationRequested();
                }
            }
        }

        /// <summary>The user macOS signs in by itself at its start, or null where it signs in no one.</summary>
        public static string AutoLoginUser(Vm vm)
        {
            GuestResult r = Run(vm, GuestCommand.Shell("/usr/bin/defaults read /Library/Preferences/com.apple.loginwindow autoLoginUser 2>/dev/null; true"), 60);
            string user = r.Text.Trim();
            return user.Length > 0 && UserName.IsMatch(user) ? user : null;
        }

        /// <summary>The user at the Mac's screen, or null where no one is signed in there.</summary>
        public static string ConsoleUser(Vm vm)
        {
            GuestResult r = Run(vm, GuestCommand.Shell("/usr/bin/stat -f %Su /dev/console 2>/dev/null; true"), 60);
            string user = r.Text.Trim();
            // At the login window the console is root's or the window server's.
            return user.Length == 0 || user == "root" || user.StartsWith("_", StringComparison.Ordinal) ? null : user;
        }

        /// <summary>Waits until @user is signed in at the Mac's screen: false where the time runs out first.</summary>
        public static bool WaitForUser(Vm vm, string user, int timeoutSeconds, CancellationToken cancel = default)
        {
            var until = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                if (!vm.IsRunning)
                    throw new VMacException($"{vm.DisplayName} stopped.");
                string now = null;
                try
                {
                    now = ConsoleUser(vm);
                }
                catch (VMacException)
                {
                }
                if (string.Equals(now, user, StringComparison.Ordinal))
                    return true;
                if (DateTime.UtcNow > until)
                    return false;
                if (cancel.WaitHandle.WaitOne(1500))
                    cancel.ThrowIfCancellationRequested();
            }
        }

        /// <summary>Sets macOS's clock to this PC's: after a pause it stands where the pause began.</summary>
        public static void SetClock(Vm vm)
        {
            using (var qga = new QgaClient(vm, 15000))
            {
                long ns = (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Ticks * 100;
                qga.Execute("guest-set-time", new Dictionary<string, object> { ["time"] = ns });
            }
        }
    }
}
