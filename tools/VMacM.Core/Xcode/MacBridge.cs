// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace VMacM.Xcode
{
    /// <summary>How the connection to a VM's vmac-xcode comes about.</summary>
    public sealed class BridgeOptions
    {
        /// <summary>Starts the VM where it is off.</summary>
        public bool StartVm = true;
        /// <summary>Starts it with no window, as a build does; else as its settings say.</summary>
        public bool Headless = true;
        /// <summary>How long macOS may take to answer after the start.</summary>
        public int WaitSeconds = 900;
        public Action<string> Status;
    }

    /// <summary>
    /// The connection to vmac-xcode, vMac-M's build and debug service in macOS (guest/xcode.c).
    /// QEMU forwards a port of 127.0.0.1 to the service's port in macOS; the service takes a
    /// connection that brings its token, which only root reads in macOS and vMac-M reads through
    /// macOS's guest agent. Port and token are kept, encrypted for this Windows user, in the VM's
    /// folder (xcode.json), so that each program after the first connects at once.
    /// </summary>
    public sealed class MacBridge
    {
        public const int GuestPort = 7311;
        const string TokenFile = "/var/db/vmac-m/xcode.token";

        int port;
        string token;
        int qemuPid;

        public Vm Vm { get; }

        MacBridge(Vm vm) { Vm = vm; }

        string StateFile => Path.Combine(Vm.Dir, "xcode.json");

        /// <summary>Connects to the VM's vmac-xcode, starting the VM where the options allow.</summary>
        public static MacBridge Open(Vm vm, BridgeOptions options = null)
        {
            options = options ?? new BridgeOptions();
            DeveloperTools.Require("Xcode in a VM");
            if (vm.IsTemplate)
                throw new VMacException($"{vm.DisplayName} is a template. Builds run in a VM: make one from it (vmacmctl clone).");
            if (!vm.IsRunning)
            {
                if (!options.StartVm)
                    throw new VMacException($"{vm.DisplayName} is not running. Start it: vmacmctl start {vm.Name}");
                options.Status?.Invoke($"Starting {vm.DisplayName}");
                // As vmacmctl start does: the VM's physical disks, and no start while a backup copies it.
                string view = options.Headless ? "headless" : (vm.Settings.StartupView ?? "window").ToLowerInvariant();
                if (view == "headless" && !options.Headless)
                    view = "window";
                Launcher.Start(vm, view, false, options.Status);
                if (view != "headless")
                {
                    try
                    {
                        AppLink.Send(new Dictionary<string, object> { ["command"] = "view", ["vm"] = vm.Name, ["view"] = view }, true);
                    }
                    catch (VMacException e)
                    {
                        Log.Info($"{vm.Name}: showing it: {e.Message}");
                    }
                }
            }
            var bridge = new MacBridge(vm);
            if (!bridge.LoadState())
                bridge.Refresh(options, 0, null);
            return bridge;
        }

        /// <summary>Starts a program in macOS. Where the kept port or token no longer work, it finds them again first.</summary>
        public RemoteProcess Start(RemoteCommand command, BridgeOptions options = null)
        {
            if (command.Argv.Count == 0)
                throw new ArgumentException("no program");
            try
            {
                return TryStart(command);
            }
            catch (BridgeRetryException e)
            {
                Log.Info($"{Vm.Name}: vmac-xcode: {e.Message}; finding the port and token again");
            }
            Refresh(options ?? new BridgeOptions(), port, token);
            try
            {
                return TryStart(command);
            }
            catch (BridgeRetryException e)
            {
                throw new VMacException($"vMac-M's build service in macOS does not answer ({e.Message}). Restart macOS, " +
                                        "or see its log in macOS, /var/log/vmac-xcode.log.");
            }
        }

        /// <summary>Runs a program in macOS to its end and returns what it printed.</summary>
        public RemoteResult Run(RemoteCommand command, int timeoutMs = 600000, byte[] input = null)
        {
            var errors = new MemoryStream();
            var previous = command.OnError;
            command.OnError = (b, o, n) =>
            {
                lock (errors)
                    errors.Write(b, o, n);
                previous?.Invoke(b, o, n);
            };
            using (RemoteProcess p = Start(command))
            {
                if (input != null && input.Length > 0)
                    p.StandardInput.Write(input, 0, input.Length);
                p.CloseInput();
                var outBuf = new MemoryStream();
                var copy = p.StandardOutput.CopyToAsync(outBuf);
                bool done = p.Exited.Wait(timeoutMs);
                if (!done)
                {
                    p.Kill();
                    return new RemoteResult { TimedOut = true, ExitCode = -1 };
                }
                copy.Wait(5000);
                lock (errors)
                    return new RemoteResult { ExitCode = p.Exited.Result, Output = outBuf.ToArray(), Errors = Encoding.UTF8.GetString(errors.ToArray()) };
            }
        }

        /// <summary>Runs a shell script in macOS as the user and returns its output; fails with its errors.</summary>
        public string MustRun(string what, RemoteCommand command, int timeoutMs = 600000)
        {
            RemoteResult r = Run(command, timeoutMs);
            if (r.TimedOut)
                throw new VMacException($"{what} took too long in macOS.");
            if (r.ExitCode != 0)
            {
                string detail = (r.Errors + "\n" + r.Text).Trim();
                if (r.ExitCode == int.MinValue)
                    detail = "the connection to macOS broke. " + detail;
                throw new VMacException($"{what} did not work in macOS: {detail}".TrimEnd(' ', ':'));
            }
            return r.Text;
        }

        /// <summary>A shell script for macOS; @args are its $1, $2 and so on.</summary>
        public static RemoteCommand Shell(string script, params string[] args)
        {
            var c = new RemoteCommand("/bin/sh", "-c", script.Replace("\r\n", "\n"), "sh");
            c.Argv.AddRange(args);
            return c;
        }

        sealed class BridgeRetryException : Exception
        {
            public BridgeRetryException(string message) : base(message) { }
        }

        RemoteProcess TryStart(RemoteCommand command)
        {
            if (Vm.Pid != qemuPid)
                throw new BridgeRetryException("the VM started again");
            var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
            try
            {
                var connect = client.ConnectAsync(IPAddress.Loopback, port);
                if (!connect.Wait(10000))
                    throw new BridgeRetryException("no answer on port " + port);
            }
            catch (AggregateException e) when (e.InnerException is SocketException se)
            {
                client.Close();
                throw new BridgeRetryException("port " + port + ": " + se.Message);
            }
            catch (BridgeRetryException)
            {
                client.Close();
                throw;
            }
            NetworkStream net = client.GetStream();
            var request = new Dictionary<string, object>
            {
                ["token"] = token,
                ["argv"] = command.Argv.ToArray(),
                ["env"] = command.Env ?? new Dictionary<string, string>(),
            };
            if (!string.IsNullOrEmpty(command.Cwd))
                request["cwd"] = command.Cwd;
            if (!string.IsNullOrEmpty(command.User))
                request["user"] = command.User;
            byte[] line = Encoding.UTF8.GetBytes(Json.Write(request) + "\n");
            string answerText;
            try
            {
                net.Write(line, 0, line.Length);
                net.ReadTimeout = 60000;
                answerText = ReadLine(net);
                net.ReadTimeout = Timeout.Infinite;
            }
            catch (IOException e)
            {
                client.Close();
                // QEMU takes the connection on its side even where nothing listens in macOS: then it ends at once.
                throw new BridgeRetryException("the service in macOS did not answer: " + e.Message);
            }
            if (answerText == null)
            {
                client.Close();
                throw new BridgeRetryException("the service in macOS closed the connection");
            }
            var answer = Json.Parse(answerText);
            if (!answer.Bool("ok"))
            {
                client.Close();
                string error = answer.Str("error") ?? "no reason given";
                if (error.Contains("token"))
                    throw new BridgeRetryException(error);
                throw new VMacException($"macOS did not start {command.Argv[0]}: {error}.");
            }
            return new RemoteProcess(client, net, answer, command);
        }

        static string ReadLine(Stream s)
        {
            var bytes = new List<byte>(256);
            while (true)
            {
                int b = s.ReadByte();
                if (b < 0)
                    return null;
                if (b == '\n')
                    return Encoding.UTF8.GetString(bytes.ToArray());
                bytes.Add((byte)b);
                if (bytes.Count > 1024 * 1024)
                    throw new IOException("the answer is too long");
            }
        }

        // ------------------------------------------------------------------ port and token

        bool LoadState()
        {
            try
            {
                if (!File.Exists(StateFile))
                    return false;
                var d = Json.Parse(File.ReadAllText(StateFile));
                int pid = (int)d.Long("qemu");
                if (pid == 0 || pid != Vm.Pid)
                    return false;
                byte[] sealedToken = Convert.FromBase64String(d.Str("token") ?? "");
                token = Encoding.UTF8.GetString(ProtectedData.Unprotect(sealedToken, Entropy, DataProtectionScope.CurrentUser));
                port = (int)d.Long("port");
                qemuPid = pid;
                return port > 0 && token.Length == 64;
            }
            catch (Exception e) when (e is IOException || e is FormatException || e is CryptographicException || e is ArgumentException ||
                                      e is InvalidOperationException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }

        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("vMac-M vmac-xcode");

        void SaveState()
        {
            byte[] sealedToken = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);
            var d = new Dictionary<string, object>
            {
                ["qemu"] = qemuPid,
                ["port"] = port,
                ["token"] = Convert.ToBase64String(sealedToken),
            };
            string tmp = StateFile + ".tmp";
            File.WriteAllText(tmp, Json.Write(d));
            if (File.Exists(StateFile))
                File.Replace(tmp, StateFile, null);
            else
                File.Move(tmp, StateFile);
        }

        /// <summary>
        /// Waits until macOS answers, puts vMac-M's tools into it where they are not current, reads
        /// the service's token, and has QEMU forward a port to the service. One program at a time:
        /// where another one did it while this one waited (the kept port or token differ from
        /// @failedPort and @failedToken), its result does.
        /// </summary>
        void Refresh(BridgeOptions options, int failedPort, string failedToken)
        {
            using (Mutex turn = QgaClient.Turn("vMac-M.xcode." + Vm.Name.ToLowerInvariant()))
            {
                bool owned;
                try
                {
                    owned = turn.WaitOne(TimeSpan.FromSeconds(options.WaitSeconds + 60));
                }
                catch (AbandonedMutexException)
                {
                    owned = true;
                }
                if (!owned)
                    throw new VMacException("Another program of vMac-M is connecting to macOS. Try again in a moment.");
                try
                {
                    // Another program may have done it while this one waited.
                    if (LoadState() && (port != failedPort || token != failedToken))
                        return;
                    RefreshNow(options);
                }
                finally
                {
                    turn.ReleaseMutex();
                }
            }
        }

        void RefreshNow(BridgeOptions options)
        {
            int? pid = Vm.Pid;
            if (pid == null)
                throw new VMacException($"{Vm.DisplayName} is not running.");
            options.Status?.Invoke("Waiting for macOS");
            DateTime deadline = DateTime.UtcNow.AddSeconds(options.WaitSeconds);
            QgaClient qga = null;
            while (qga == null)
            {
                try
                {
                    qga = new QgaClient(Vm, 15000);
                }
                catch (Exception e) when (e is VMacException || e is IOException || e is SocketException)
                {
                    if (Vm.Pid == null)
                        throw new VMacException($"{Vm.DisplayName} stopped while vMac-M waited for macOS.");
                    if (DateTime.UtcNow > deadline)
                        throw new VMacException($"macOS in {Vm.DisplayName} did not answer within {options.WaitSeconds / 60} minutes: {e.Message}");
                    Thread.Sleep(2000);
                }
            }
            using (qga)
            {
                if (!GuestTools.IsCurrent(qga))
                {
                    GuestTools.Install(qga, options.Status);
                    Vm.Reload();
                    Vm.Settings.ToolsVersion = GuestTools.BundledVersion;
                    Vm.Save();
                }
                GuestTools.EnsureXcodeService(qga);
                string found = null;
                for (int i = 0; i < 60 && found == null; i++)
                {
                    var r = qga.Shell($"cat {TokenFile} 2>/dev/null", 30000);
                    string t = r.Text.Trim();
                    if (r.ExitCode == 0 && t.Length == 64 && t.All(Uri.IsHexDigit))
                        found = t;
                    else
                        Thread.Sleep(1000);
                }
                token = found ?? throw new VMacException("vMac-M's build service in macOS did not start. " +
                                                         "Its log in macOS is /var/log/vmac-xcode.log.");
            }
            qemuPid = pid.Value;
            Forward(options);
            SaveState();
        }

        /// <summary>Has QEMU forward a free port of 127.0.0.1 to the service in macOS.</summary>
        void Forward(BridgeOptions options)
        {
            string last = null;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                int candidate = FreePort();
                using (var qmp = new QmpClient(Vm.Socket("vmac-qmp")))
                {
                    object r = qmp.Execute("human-monitor-command", new Dictionary<string, object>
                    {
                        ["command-line"] = $"hostfwd_add net0 tcp:127.0.0.1:{candidate}-:{GuestPort}",
                    });
                    string text = (r as string ?? "").Trim();
                    if (text.Length == 0)
                    {
                        port = candidate;
                        Log.Info($"{Vm.Name}: vmac-xcode on 127.0.0.1:{port}");
                        return;
                    }
                    last = text;
                    if (text.IndexOf("netdev", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        text.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0)
                        break;
                }
            }
            throw new VMacException($"QEMU could not forward a port to macOS ({last}). " +
                                    $"The VM needs its network: turn it on in its settings, then start it again.");
        }

        static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return p;
        }
    }
}
