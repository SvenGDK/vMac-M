// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace VMacM
{
    /// <summary>The address of a Unix socket, which .NET Framework has none of its own for.</summary>
    public sealed class UnixEndPoint : EndPoint
    {
        readonly byte[] path;

        public UnixEndPoint(string path) { this.path = Encoding.UTF8.GetBytes(path); }

        public override AddressFamily AddressFamily => AddressFamily.Unix;

        public override SocketAddress Serialize()
        {
            var address = new SocketAddress(AddressFamily.Unix, path.Length + 3);
            for (int i = 0; i < path.Length; i++)
                address[i + 2] = path[i];
            return address;
        }

        public override EndPoint Create(SocketAddress address) => this;

        public static Socket Connect(string path, int timeoutMs = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (true)
            {
                var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    s.Connect(new UnixEndPoint(path));
                    return s;
                }
                catch (SocketException) when (DateTime.UtcNow < deadline)
                {
                    s.Dispose();
                    Thread.Sleep(200);
                }
                catch
                {
                    s.Dispose();
                    throw;
                }
            }
        }
    }

    /// <summary>QEMU's machine protocol (QMP), on vMac-M's own monitor of a VM.</summary>
    public sealed class QmpClient : IDisposable
    {
        readonly Socket socket;
        readonly NetworkStream stream;
        readonly object writeLock = new object();
        readonly ConcurrentDictionary<long, TaskSlot> pending = new ConcurrentDictionary<long, TaskSlot>();
        long nextId;
        volatile bool closed;

        sealed class TaskSlot
        {
            public readonly ManualResetEventSlim Done = new ManualResetEventSlim();
            public Dictionary<string, object> Reply;
        }

        /// <summary>QEMU's events, such as SHUTDOWN, on the reader's thread.</summary>
        public event Action<string, Dictionary<string, object>> Event;
        public event Action Closed;

        public QmpClient(string path, int timeoutMs = 5000)
        {
            socket = UnixEndPoint.Connect(path, timeoutMs);
            stream = new NetworkStream(socket, true);
            var reader = new StreamReader(stream, new UTF8Encoding(false));
            stream.ReadTimeout = timeoutMs;
            string greeting = reader.ReadLine();
            if (greeting == null || !greeting.Contains("\"QMP\""))
                throw new VMacException("QEMU did not greet vMac-M on its monitor.");
            stream.ReadTimeout = Timeout.Infinite;
            var thread = new Thread(() => ReadLoop(reader)) { IsBackground = true, Name = "QMP reader" };
            thread.Start();
            Execute("qmp_capabilities");
        }

        void ReadLoop(StreamReader reader)
        {
            try
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    Dictionary<string, object> msg;
                    try
                    {
                        msg = Json.Parse(line);
                    }
                    catch (Exception e) when (e is ArgumentException || e is InvalidOperationException)
                    {
                        continue;
                    }
                    if (msg.ContainsKey("event"))
                    {
                        Event?.Invoke(msg.Str("event"), msg.Obj("data"));
                        continue;
                    }
                    if (msg.Get("id") is object id && pending.TryRemove(Convert.ToInt64(id), out TaskSlot slot))
                    {
                        slot.Reply = msg;
                        slot.Done.Set();
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                closed = true;
                foreach (var slot in pending.Values)
                    slot.Done.Set();
                Closed?.Invoke();
            }
        }

        public bool IsClosed => closed;

        /// <summary>Runs a command and returns its answer's "return".</summary>
        public object Execute(string command, object arguments = null, int timeoutMs = 15000)
        {
            long id = Interlocked.Increment(ref nextId);
            var slot = new TaskSlot();
            pending[id] = slot;
            var msg = new Dictionary<string, object> { ["execute"] = command, ["id"] = id };
            if (arguments != null)
                msg["arguments"] = arguments;
            Send(msg);
            if (!slot.Done.Wait(timeoutMs) || slot.Reply == null)
            {
                pending.TryRemove(id, out _);
                throw new VMacException(closed ? "QEMU closed its monitor: the VM has stopped." : $"QEMU did not answer {command}.");
            }
            if (slot.Reply.Obj("error") is Dictionary<string, object> err)
                throw new VMacException($"QEMU refused {command}: {err.Str("desc")}");
            return slot.Reply.Get("return");
        }

        /// <summary>Sends a command without waiting for its answer, as input events go.</summary>
        public void Post(string command, object arguments)
        {
            long id = Interlocked.Increment(ref nextId);
            var msg = new Dictionary<string, object> { ["execute"] = command, ["id"] = -id };
            if (arguments != null)
                msg["arguments"] = arguments;
            Send(msg);
        }

        void Send(Dictionary<string, object> msg)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(Json.Write(msg) + "\n");
            lock (writeLock)
            {
                if (closed)
                    throw new VMacException("QEMU closed its monitor: the VM has stopped.");
                try
                {
                    stream.Write(bytes, 0, bytes.Length);
                }
                catch (IOException e)
                {
                    closed = true;
                    throw new VMacException("QEMU closed its monitor: the VM has stopped.", e);
                }
            }
        }

        public void Dispose()
        {
            closed = true;
            try
            {
                socket.Shutdown(SocketShutdown.Both);
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            stream.Dispose();
        }
    }

    /// <summary>
    /// macOS's own QEMU guest agent: it runs commands as root and reads and writes files. One
    /// program talks to it at a time; a named mutex keeps vMac-M's programs in turn.
    /// </summary>
    public sealed class QgaClient : IDisposable
    {
        Socket socket;
        NetworkStream stream;
        StreamReader reader;
        readonly Mutex turn;
        bool owned;

        /// <summary>The longest wait for an answer on one connection, before another connection takes its place.</summary>
        const int RoundMs = 20000;
        const string NoAnswer = "macOS does not answer vMac-M: it has not started yet, or it hangs.";
        /// <summary>When macOS last answered this program, by VM: right after an answer, QEMU is not asked first.</summary>
        static readonly ConcurrentDictionary<string, DateTime> answered = new ConcurrentDictionary<string, DateTime>();

        /// <summary>
        /// Connects to macOS's guest agent and waits up to @syncTimeoutMs for its first answer.
        ///
        /// QEMU takes one program at a time on this channel, and learns that one has gone only
        /// once macOS's agent reads: until then the next waits in a queue of one, and Windows
        /// refuses the one after it with an error about buffer space. So no program connects
        /// while macOS starts: QEMU says when macOS's agent has the channel open, and the first
        /// program to connect then gets its answer at once. A connection that gets no answer for
        /// twenty seconds gives way to a new one, which QEMU serves as soon as the agent reads.
        /// </summary>
        public QgaClient(Vm vm, int syncTimeoutMs = 60000, CancellationToken cancel = default)
        {
            string key = vm.Name.ToLowerInvariant();
            if (!(answered.TryGetValue(key, out DateTime last) && (DateTime.UtcNow - last).TotalSeconds < 10))
                WaitForChannel(vm, DateTime.UtcNow.AddMilliseconds(syncTimeoutMs), cancel);
            turn = Turn("vMac-M.qga." + key);
            try
            {
                var turnUntil = DateTime.UtcNow.AddMilliseconds(Math.Max(syncTimeoutMs, 30000));
                while (!owned)
                {
                    cancel.ThrowIfCancellationRequested();
                    try
                    {
                        owned = turn.WaitOne(250);
                    }
                    catch (AbandonedMutexException)
                    {
                        owned = true;
                    }
                    if (!owned && DateTime.UtcNow >= turnUntil)
                        throw new VMacException("Another program of vMac-M is talking to macOS. Try again in a moment.");
                }
                var until = DateTime.UtcNow.AddMilliseconds(syncTimeoutMs);
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (!vm.IsRunning)
                        throw new VMacException(NoAnswer);
                    int left = (int)Math.Max(0, (until - DateTime.UtcNow).TotalMilliseconds);
                    bool answer = false;
                    Exception why = null;
                    try
                    {
                        socket = UnixEndPoint.Connect(vm.Socket("qga"), Math.Max(500, Math.Min(5000, left)));
                        stream = new NetworkStream(socket, true);
                        reader = new StreamReader(stream, new UTF8Encoding(false));
                        answer = Sync(Math.Min(RoundMs, Math.Max(500, left)), cancel);
                    }
                    catch (Exception e) when (e is SocketException || e is IOException)
                    {
                        // The place and the queue are taken by programs that left, or the connection broke.
                        why = e;
                    }
                    if (answer)
                        break;
                    Close();
                    if (DateTime.UtcNow >= until)
                        throw new VMacException(NoAnswer, why);
                    if (cancel.WaitHandle.WaitOne(500))
                        cancel.ThrowIfCancellationRequested();
                }
                answered[key] = DateTime.UtcNow;
            }
            catch
            {
                Close();
                Release();
                throw;
            }
        }

        /// <summary>
        /// Whether macOS has its guest agent's channel open, as QEMU says: true once macOS's
        /// agent runs, false while macOS starts or shuts down, null where QEMU does not say.
        /// </summary>
        public static bool? ChannelOpen(Vm vm)
        {
            try
            {
                using (var qmp = new QmpClient(vm.Socket("vmac-qmp"), 3000))
                    if (qmp.Execute("query-chardev", null, 5000) is System.Collections.IEnumerable list)
                        foreach (object o in list)
                            if (o is Dictionary<string, object> c && c.Str("label") == "vmacqga")
                                return c.Get("frontend-open") as bool?;
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is SocketException || e is ObjectDisposedException)
            {
            }
            return null;
        }

        /// <summary>Waits, with no connection to the channel, until macOS's agent has it open.</summary>
        static void WaitForChannel(Vm vm, DateTime until, CancellationToken cancel)
        {
            int unknown = 0;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                bool? open = vm.IsRunning ? ChannelOpen(vm) : null;
                // Where QEMU does not say, the connection itself shows it, as before.
                if (open == true || (open == null && ++unknown >= 2))
                    return;
                if (open == false)
                    unknown = 0;
                if (DateTime.UtcNow >= until)
                {
                    if (open == false)
                        throw new VMacException(NoAnswer);
                    return;
                }
                if (cancel.WaitHandle.WaitOne(open == false ? 500 : 200))
                    cancel.ThrowIfCancellationRequested();
            }
        }

        void Close()
        {
            try
            {
                reader?.Dispose();
                stream?.Dispose();
                socket?.Dispose();
            }
            catch (Exception e) when (e is IOException || e is SocketException || e is ObjectDisposedException)
            {
            }
            reader = null;
            stream = null;
            socket = null;
        }

        /// <summary>
        /// A mutex that every session's programs share, the service's too, where Windows lets this
        /// one make it; else this session's.
        /// </summary>
        internal static Mutex Turn(string name)
        {
            // The service's, which every user may take: Windows lets a user's program open a
            // global mutex, but rarely make one.
            if (Mutex.TryOpenExisting(@"Global\" + name, System.Security.AccessControl.MutexRights.Synchronize |
                                      System.Security.AccessControl.MutexRights.Modify, out Mutex existing))
                return existing;
            try
            {
                var security = new System.Security.AccessControl.MutexSecurity();
                security.AddAccessRule(new System.Security.AccessControl.MutexAccessRule(
                    new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.AuthenticatedUserSid, null),
                    System.Security.AccessControl.MutexRights.Synchronize | System.Security.AccessControl.MutexRights.Modify,
                    System.Security.AccessControl.AccessControlType.Allow));
                security.AddAccessRule(new System.Security.AccessControl.MutexAccessRule(
                    new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null),
                    System.Security.AccessControl.MutexRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
                return new Mutex(false, @"Global\" + name, out _, security);
            }
            catch (UnauthorizedAccessException)
            {
                return new Mutex(false, @"Local\" + name);
            }
        }

        /// <summary>
        /// Waits on this connection until macOS answers, after the answers to what was asked
        /// before. False: no answer within @timeoutMs, or QEMU closed the connection.
        /// </summary>
        bool Sync(int timeoutMs, CancellationToken cancel)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            long id = new Random().Next(1, int.MaxValue);
            while (true)
            {
                if (DateTime.UtcNow > deadline)
                    return false;
                cancel.ThrowIfCancellationRequested();
                id++;
                Write(new Dictionary<string, object> { ["execute"] = "guest-sync", ["arguments"] = new Dictionary<string, object> { ["id"] = id } });
                stream.ReadTimeout = (int)Math.Max(250, Math.Min(3000, (deadline - DateTime.UtcNow).TotalMilliseconds));
                try
                {
                    while (true)
                    {
                        string line = reader.ReadLine();
                        if (line == null)
                            return false;
                        line = line.Trim('ÿ', ' ', '\t');
                        if (line.Length == 0)
                            continue;
                        Dictionary<string, object> r;
                        try
                        {
                            r = Json.Parse(line);
                        }
                        catch (Exception e) when (e is ArgumentException || e is InvalidOperationException)
                        {
                            // The rest of an answer that a program before this one did not wait for.
                            continue;
                        }
                        if (IsNumber(r.Get("return"), id))
                            return true;
                    }
                }
                catch (IOException)
                {
                    // no answer yet: ask again
                }
            }
        }

        /// <summary>
        /// Whether an answer is the number asked back. Any other answer is one to what a program
        /// before this one asked and did not wait for: a number of its own, a list, a set of values.
        /// </summary>
        static bool IsNumber(object answer, long number)
        {
            switch (answer)
            {
                case int i: return i == number;
                case long l: return l == number;
                case decimal m: return m == number;
                case double d: return d == number;
                default: return false;
            }
        }

        void Write(Dictionary<string, object> msg)
        {
            byte[] b = Encoding.UTF8.GetBytes(Json.Write(msg) + "\n");
            stream.Write(b, 0, b.Length);
        }

        public object Execute(string command, object arguments = null, int timeoutMs = 60000)
        {
            var msg = new Dictionary<string, object> { ["execute"] = command };
            if (arguments != null)
                msg["arguments"] = arguments;
            Write(msg);
            if (command == "guest-shutdown")
                return null; // macOS answers nothing: it shuts down.
            stream.ReadTimeout = timeoutMs;
            while (true)
            {
                string line;
                try
                {
                    line = reader.ReadLine();
                }
                catch (IOException)
                {
                    throw new VMacException($"macOS did not answer {command}.");
                }
                if (line == null)
                    throw new VMacException("macOS's agent closed the connection.");
                line = line.Trim('ÿ', ' ', '\t');
                if (line.Length == 0)
                    continue;
                Dictionary<string, object> r;
                try
                {
                    r = Json.Parse(line);
                }
                catch (Exception e) when (e is ArgumentException || e is InvalidOperationException)
                {
                    throw new VMacException($"macOS answered {command} with something vMac-M cannot read.", e);
                }
                if (r.Obj("error") is Dictionary<string, object> err)
                    throw new VMacException($"macOS refused {command}: {err.Str("desc")}");
                return r.Get("return");
            }
        }

        public sealed class ExecResult
        {
            public int ExitCode = -1;
            public byte[] Output = new byte[0];
            public byte[] Errors = new byte[0];
            public bool TimedOut;
            /// <summary>The program printed more than MaxOutput: Output or Errors end there.</summary>
            public bool Cut;
            public string Text => Encoding.UTF8.GetString(Output);
            public string ErrorText => Encoding.UTF8.GetString(Errors);
        }

        /// <summary>The most a program's output or its errors may be: what fits one array.</summary>
        public const long MaxOutput = 1L << 30;

        /// <summary>
        /// macOS's guest agent hands back what a program printed once the program ended. Of a program
        /// that prints megabytes quickly it hands back pieces of 4 KiB in another order and leaves
        /// some out (measured on macOS 27.2.1 with numbered lines: from 3 MB on, as a build's log
        /// or a file through cat). So the program prints into two files in root's own folder
        /// instead. A shell runs it so: $0 is the files' path without its ending, and what follows
        /// is the program and its arguments. Output and errors of one piece each at most come back
        /// with the agent's answer, each written once, and their files go at once; for more, the
        /// shell says the files' path alone, and the agent reads them back piece by piece, in order.
        ///
        /// The shell is zsh, which stats, reads, writes and removes files itself (its modules files,
        /// stat and system), and holds any byte in a variable: starting a program takes macOS 20 ms
        /// here, and this way none starts but the one asked for. Without the modules, sh's programs do it.
        /// </summary>
        const string IntoFiles =
            "if zmodload zsh/files zsh/stat zsh/system 2>/dev/null; then\n" +
            "  \"$@\" > \"$0.out\" 2> \"$0.err\"; c=$?\n" +
            "  zstat -A s +size -- \"$0.out\" \"$0.err\" 2>/dev/null\n" +
            "  if (( ${s[1]:-9999} <= 4096 && ${s[2]:-9999} <= 4096 )); then\n" +
            "    if (( s[1] > 0 )); then sysread -s 4096 b < \"$0.out\"; syswrite -- \"$b\"; fi\n" +
            "    if (( s[2] > 0 )); then sysread -s 4096 b < \"$0.err\"; syswrite -o 2 -- \"$b\"; fi\n" +
            "    rm -f -- \"$0.out\" \"$0.err\"\n" +
            "  else\n" +
            "    syswrite -o 2 -- \"$0\"\n" +
            "  fi\n" +
            "  exit $c\n" +
            "fi\n" +
            "exec /bin/sh -c '\n" +
            "\"$@\" > \"$0.out\" 2> \"$0.err\"; c=$?\n" +
            "set -- $(/usr/bin/stat -f %z \"$0.out\" \"$0.err\" 2>/dev/null)\n" +
            "if [ \"${1:-9999}\" -le 4096 ] && [ \"${2:-9999}\" -le 4096 ]; then\n" +
            "  [ \"$1\" -gt 0 ] && /bin/cat \"$0.out\"\n" +
            "  [ \"$2\" -gt 0 ] && /bin/cat \"$0.err\" >&2\n" +
            "  /bin/rm -f \"$0.out\" \"$0.err\"\n" +
            "else\n" +
            "  printf %s \"$0\" >&2\n" +
            "fi\n" +
            "exit $c' \"$0\" \"$@\"\n";

        /// <summary>
        /// How long to wait before the next look at a program that runs since @elapsedMs: 15 ms in its
        /// first 300 ms, in which most commands end, then a quarter of the time it has run, half a second at most.
        /// </summary>
        static int NextWait(long elapsedMs) => elapsedMs < 300 ? 15 : (int)Math.Min(500, elapsedMs / 4);

        /// <summary>The request that runs a program with its output in the files of @files.</summary>
        static Dictionary<string, object> ExecRequest(string path, IEnumerable<string> args, byte[] input, out string files)
        {
            files = "/private/var/root/.vmac-m-exec-" + Guid.NewGuid().ToString("n");
            // -f: none of zsh's startup files, which are the user's to write
            var all = new List<string> { "-f", "-c", IntoFiles, files, path };
            all.AddRange(args);
            var a = new Dictionary<string, object> { ["path"] = "/bin/zsh", ["arg"] = all.ToArray(), ["capture-output"] = true };
            if (input != null)
                a["input-data"] = Convert.ToBase64String(input);
            return a;
        }

        /// <summary>
        /// The result of a program that ended: what came with the agent's answer, or, where the
        /// shell names the program's files instead, what they hold; the files go then.
        /// </summary>
        ExecResult Collect(Dictionary<string, object> status, string files)
        {
            var r = new ExecResult { ExitCode = (int)status.Long("exitcode", -1) };
            if (status.Str("out-data") is string o)
                r.Output = Convert.FromBase64String(o);
            if (status.Str("err-data") is string e)
                r.Errors = Convert.FromBase64String(e);
            if (r.Output.Length == 0 && Encoding.UTF8.GetString(r.Errors) == files)
            {
                r.Output = TakeFile(files + ".out", ref r.Cut);
                r.Errors = TakeFile(files + ".err", ref r.Cut);
                RemoveFiles(files);
            }
            return r;
        }

        byte[] TakeFile(string remote, ref bool cut)
        {
            try
            {
                return ReadFile(remote, MaxOutput, ref cut);
            }
            catch (VMacException)
            {
                return new byte[0]; // the shell could not make it
            }
        }

        /// <summary>Removes a program's output files, which it may not have made.</summary>
        void RemoveFiles(string files)
        {
            try
            {
                var started = Execute("guest-exec", new Dictionary<string, object>
                {
                    ["path"] = "/bin/rm", ["arg"] = new[] { "-f", files + ".out", files + ".err" }, ["capture-output"] = false,
                }) as Dictionary<string, object>;
                long pid = started.Long("pid");
                // The agent keeps its record of a program until it was asked for the program's end.
                for (int i = 0; i < 100; i++)
                {
                    var s = Execute("guest-exec-status", new Dictionary<string, object> { ["pid"] = pid }) as Dictionary<string, object>;
                    if (s.Bool("exited"))
                        return;
                    Thread.Sleep(20);
                }
            }
            catch (VMacException)
            {
            }
        }

        /// <summary>Runs a program in macOS as root and waits for it.</summary>
        public ExecResult Exec(string path, IEnumerable<string> args, byte[] input = null, int timeoutMs = 600000,
            Action<ExecResult> progress = null)
        {
            var started = Execute("guest-exec", ExecRequest(path, args, input, out string files)) as Dictionary<string, object>;
            long pid = started.Long("pid");
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            var running = Stopwatch.StartNew();
            while (true)
            {
                Thread.Sleep(NextWait(running.ElapsedMilliseconds));
                var s = Execute("guest-exec-status", new Dictionary<string, object> { ["pid"] = pid }) as Dictionary<string, object>;
                if (s.Bool("exited"))
                    return Collect(s, files);
                if (DateTime.UtcNow > deadline)
                {
                    EndProcessTree(pid);
                    RemoveFiles(files);
                    return new ExecResult { TimedOut = true };
                }
            }
        }

        /// <summary>
        /// Ends a program guest-exec started, and every program it started: they stop first, so that
        /// none starts another meanwhile, then get SIGTERM, and SIGKILL where they still run 2 seconds
        /// later. The guest agent's own signal reaches the first program alone, and a shell's or
        /// sudo's programs ran on without it.
        /// </summary>
        public void EndProcessTree(long pid)
        {
            string script =
                $"p={pid.ToString(System.Globalization.CultureInfo.InvariantCulture)}\n" +
                "tree() { echo \"$1\"; for c in $(/usr/bin/pgrep -P \"$1\"); do tree \"$c\"; done; }\n" +
                "all=\n" +
                "for i in 1 2 3; do n=$(tree $p); kill -STOP $n 2>/dev/null; all=\"$all $n\"; done\n" +
                "kill -TERM $all 2>/dev/null; kill -CONT $all 2>/dev/null\n" +
                "for i in $(seq 1 20); do\n" +
                "  left=; for q in $all; do kill -0 $q 2>/dev/null && left=\"$left $q\"; done\n" +
                "  [ -z \"$left\" ] && exit 0\n" +
                "  sleep 0.1\n" +
                "done\n" +
                "kill -KILL $left 2>/dev/null; true\n";
            try
            {
                var started = Execute("guest-exec", new Dictionary<string, object>
                {
                    ["path"] = "/bin/sh", ["arg"] = new[] { "-c", script }, ["capture-output"] = true,
                }) as Dictionary<string, object>;
                long helper = started.Long("pid");
                var deadline = DateTime.UtcNow.AddSeconds(15);
                while (DateTime.UtcNow < deadline)
                {
                    Thread.Sleep(100);
                    var s = Execute("guest-exec-status", new Dictionary<string, object> { ["pid"] = helper }) as Dictionary<string, object>;
                    if (s.Bool("exited"))
                        return;
                }
            }
            catch (VMacException)
            {
            }
            try
            {
                Execute("apple-guest-signal-pid", new Dictionary<string, object> { ["pid"] = pid, ["signal"] = 9 });
            }
            catch (VMacException)
            {
            }
        }

        /// <summary>
        /// Runs a program in macOS as root and waits for it, with the guest agent taken only for the
        /// moment of each request: other programs of vMac-M talk to macOS meanwhile, other runs of
        /// this too, as a build agent's commands do. A cancel ends the program in macOS.
        /// </summary>
        public static ExecResult ExecShared(Vm vm, string path, IEnumerable<string> args, byte[] input = null, int timeoutMs = 600000,
            CancellationToken cancel = default)
        {
            Dictionary<string, object> a = ExecRequest(path, args, input, out string files);
            long pid;
            using (var qga = new QgaClient(vm, 15000))
                pid = (qga.Execute("guest-exec", a) as Dictionary<string, object>).Long("pid");
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            var running = Stopwatch.StartNew();
            while (true)
            {
                bool stopped = cancel.WaitHandle.WaitOne(NextWait(running.ElapsedMilliseconds));
                using (var qga = new QgaClient(vm, 15000))
                {
                    if (stopped || DateTime.UtcNow > deadline)
                    {
                        qga.EndProcessTree(pid);
                        qga.RemoveFiles(files);
                        cancel.ThrowIfCancellationRequested();
                        return new ExecResult { TimedOut = true };
                    }
                    var s = qga.Execute("guest-exec-status", new Dictionary<string, object> { ["pid"] = pid }) as Dictionary<string, object>;
                    if (s.Bool("exited"))
                        return qga.Collect(s, files);
                }
            }
        }

        /// <summary>Starts a program in macOS as root and leaves it running, under the guest agent.</summary>
        public long Spawn(string path, IEnumerable<string> args)
        {
            var a = new Dictionary<string, object> { ["path"] = path, ["arg"] = args.ToArray(), ["capture-output"] = false };
            var started = Execute("guest-exec", a) as Dictionary<string, object>;
            return started.Long("pid");
        }

        /// <summary>Runs a shell script in macOS as root.</summary>
        public ExecResult Shell(string script, int timeoutMs = 600000, byte[] input = null) =>
            Exec("/bin/sh", new[] { "-c", script.Replace("\r\n", "\n") }, input, timeoutMs);

        /// <summary>Runs a shell script and fails with its errors where it fails.</summary>
        public string MustShell(string script, string what, int timeoutMs = 600000)
        {
            ExecResult r = Shell(script, timeoutMs);
            if (r.TimedOut)
                throw new VMacException($"{what} took too long in macOS.");
            if (r.ExitCode != 0)
                throw new VMacException($"{what} did not work in macOS: {(r.ErrorText + r.Text).Trim()}");
            return r.Text;
        }

        /// <summary>Writes a file in macOS, as root, in pieces the agent takes in one message each.</summary>
        public void WriteFile(string remote, byte[] data, string mode = "0644", Action<long> progress = null)
        {
            var h = Convert.ToInt64(Execute("guest-file-open", new Dictionary<string, object> { ["path"] = remote, ["mode"] = "w" }));
            try
            {
                const int chunk = 48 * 1024;
                for (int off = 0; off < data.Length; off += chunk)
                {
                    int n = Math.Min(chunk, data.Length - off);
                    var w = Execute("guest-file-write", new Dictionary<string, object>
                    {
                        ["handle"] = h,
                        ["buf-b64"] = Convert.ToBase64String(data, off, n),
                    }) as Dictionary<string, object>;
                    if (w.Long("count") != n)
                        throw new VMacException($"macOS wrote less of {remote} than vMac-M gave it.");
                    progress?.Invoke(off + n);
                }
            }
            finally
            {
                Execute("guest-file-close", new Dictionary<string, object> { ["handle"] = h });
            }
            MustShell($"chmod {mode} {ShellQuote(remote)}", "Setting the permissions of " + remote);
        }

        public byte[] ReadFile(string remote, long limit = 64 * 1024 * 1024)
        {
            bool cut = false;
            return ReadFile(remote, limit, ref cut);
        }

        /// <summary>Reads a file of macOS, up to @limit bytes; @cut becomes true where the file has more.</summary>
        public byte[] ReadFile(string remote, long limit, ref bool cut)
        {
            var h = Convert.ToInt64(Execute("guest-file-open", new Dictionary<string, object> { ["path"] = remote, ["mode"] = "r" }));
            var ms = new MemoryStream();
            try
            {
                while (true)
                {
                    if (ms.Length >= limit)
                    {
                        cut = true;
                        break;
                    }
                    long want = Math.Min(48 * 1024, limit - ms.Length);
                    var r = Execute("guest-file-read", new Dictionary<string, object> { ["handle"] = h, ["count"] = want }) as Dictionary<string, object>;
                    if (r.Str("buf-b64") is string b && b.Length > 0)
                    {
                        byte[] bytes = Convert.FromBase64String(b);
                        ms.Write(bytes, 0, bytes.Length);
                    }
                    if (r.Bool("eof"))
                        break;
                }
            }
            finally
            {
                Execute("guest-file-close", new Dictionary<string, object> { ["handle"] = h });
            }
            return ms.ToArray();
        }

        /// <summary>A text for a POSIX shell, in single quotes.</summary>
        public static string ShellQuote(string s) => "'" + s.Replace("'", "'\\''") + "'";

        void Release()
        {
            if (owned)
            {
                try
                {
                    turn.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                }
                owned = false;
            }
            turn.Dispose();
        }

        public void Dispose()
        {
            try
            {
                socket?.Shutdown(SocketShutdown.Both);
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            stream?.Dispose();
            Release();
        }
    }

    /// <summary>The messages vMac-M and its agent in macOS exchange (guest/agent.m).</summary>
    public enum AgentMessage : ushort
    {
        Hello = 1, Config = 2, Clipboard = 3, Windows = 4, IconRequest = 5, Icon = 6, Cursor = 7, Activate = 8,
        Open = 9, Log = 10, Ping = 11, Pong = 12, Permissions = 13, Close = 14, Frame = 15, QuitApp = 16,
        Minimize = 17, Notifications = 18, NotificationAction = 19, Drop = 20, Dropped = 21, Drag = 22, Export = 23, Exported = 24, Dropping = 25,
        OpenInWindows = 26, OpenedInWindows = 27, Note = 28,
        // Which windows of macOS have a surface on Windows for a picture of their own, and the answer: whether macOS's side takes such pictures.
        WindowPictures = 29,
        // The frames of the windows that moved since the last list, while a person drags one.
        WindowsMoved = 30,
    }

    /// <summary>The connection to vMac-M's agent in macOS, through the VM's serial port.</summary>
    public sealed class AgentLink : IDisposable
    {
        const uint Magic = 0x43414D56; // "VMAC"
        readonly Socket socket;
        readonly NetworkStream stream;
        readonly object writeLock = new object();
        volatile bool closed;

        public event Action<AgentMessage, Dictionary<string, object>, byte[]> Received;
        public event Action Closed;

        public AgentLink(string path)
        {
            socket = UnixEndPoint.Connect(path, 5000);
            stream = new NetworkStream(socket, true);
            new Thread(ReadLoop) { IsBackground = true, Name = "agent reader" }.Start();
        }

        public bool IsClosed => closed;

        void ReadLoop()
        {
            var header = new byte[12];
            try
            {
                while (true)
                {
                    ReadExact(header, 4);
                    while (BitConverter.ToUInt32(header, 0) != Magic)
                    {
                        // Not ours: slide by a byte until a frame starts.
                        Buffer.BlockCopy(header, 1, header, 0, 3);
                        ReadExact(header, 1, 3);
                    }
                    // the payload's length (4 bytes), the type (2) and 2 bytes that are zero
                    ReadExact(header, 4, 8);
                    uint len = BitConverter.ToUInt32(header, 4);
                    var type = (AgentMessage)BitConverter.ToUInt16(header, 8);
                    if (len < 4 || len > 320u * 1024 * 1024)
                        throw new InvalidDataException($"a frame of {len} bytes");
                    var payload = new byte[len];
                    ReadExact(payload, (int)len);
                    uint jsonLen = BitConverter.ToUInt32(payload, 0);
                    if (jsonLen > len - 4)
                        throw new InvalidDataException($"a frame of {len} bytes with {jsonLen} bytes of JSON");
                    var json = jsonLen > 0 ? Json.Parse(Encoding.UTF8.GetString(payload, 4, (int)jsonLen)) : new Dictionary<string, object>();
                    int dataLen = (int)(len - 4 - jsonLen);
                    var data = new byte[dataLen];
                    Buffer.BlockCopy(payload, 4 + (int)jsonLen, data, 0, dataLen);
                    try
                    {
                        Received?.Invoke(type, json, data);
                    }
                    catch (Exception e)
                    {
                        Log.Error($"handling the agent's message {type}", e);
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception e) when (e is InvalidDataException || e is ArgumentException || e is OverflowException || e is InvalidOperationException)
            {
                // What came is no frame of the agent's: the link starts again.
                Log.Warn("the agent's link: " + e.Message);
            }
            finally
            {
                closed = true;
                try
                {
                    socket.Shutdown(SocketShutdown.Both);
                }
                catch (Exception e) when (e is SocketException || e is ObjectDisposedException)
                {
                }
                Closed?.Invoke();
            }
        }

        void ReadExact(byte[] buf, int count) => ReadExact(buf, 0, count);

        void ReadExact(byte[] buf, int offset, int count)
        {
            while (count > 0)
            {
                int n = stream.Read(buf, offset, count);
                if (n <= 0)
                    throw new IOException("closed");
                offset += n;
                count -= n;
            }
        }

        public void Send(AgentMessage type, object json, params byte[][] parts)
        {
            byte[] j = json != null ? Encoding.UTF8.GetBytes(Json.Write(json)) : new byte[0];
            long total = 4 + j.Length + parts.Sum(p => (long)(p?.Length ?? 0));
            if (total > 320L * 1024 * 1024)
                throw new VMacException("That is too much for the connection to macOS at once.");
            var header = new byte[16];
            BitConverter.GetBytes(Magic).CopyTo(header, 0);
            BitConverter.GetBytes((uint)total).CopyTo(header, 4);
            BitConverter.GetBytes((ushort)type).CopyTo(header, 8);
            BitConverter.GetBytes((uint)j.Length).CopyTo(header, 12);
            lock (writeLock)
            {
                if (closed)
                    return;
                try
                {
                    stream.Write(header, 0, header.Length);
                    stream.Write(j, 0, j.Length);
                    foreach (byte[] p in parts)
                        if (p != null && p.Length > 0)
                            stream.Write(p, 0, p.Length);
                    stream.Flush();
                }
                catch (IOException)
                {
                    closed = true;
                }
                catch (ObjectDisposedException)
                {
                    closed = true;
                }
            }
        }

        public void Dispose()
        {
            closed = true;
            try
            {
                socket.Shutdown(SocketShutdown.Both);
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            stream.Dispose();
        }
    }
}
