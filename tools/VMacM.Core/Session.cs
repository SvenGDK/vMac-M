// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;

namespace VMacM
{
    /// <summary>
    /// What vMac-M does for a VM while it runs: it waits until macOS answers, sets its clock, keeps
    /// vMac-M's tools in it current, and holds the connection to vMac-M's agent there, for the
    /// clipboard, Coherence and Docker.
    /// </summary>
    public sealed class VmSession : IDisposable
    {
        readonly object agentLock = new object();
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        Thread worker;
        AgentLink agent;
        DockerBridge docker;
        bool dockerPortSet;
        bool coherence;

        public Vm Vm { get; }
        public int Pid { get; }
        /// <summary>What the agent said of itself and macOS's screen, while it is connected.</summary>
        public Dictionary<string, object> Hello { get; private set; }
        /// <summary>Whether this host shares the clipboard: the session's host has a desktop.</summary>
        public bool ClipboardHost { get; set; }
        public bool MacosAnswered { get; private set; }
        public bool Ended { get; private set; }

        public event Action<VmSession> AgentConnected;
        public event Action<VmSession> AgentLost;
        public event Action<VmSession> SessionEnded;
        public event Action<VmSession, AgentMessage, Dictionary<string, object>, byte[]> Message;
        public event Action<VmSession, string> Status;

        public VmSession(Vm vm, int pid)
        {
            Vm = vm;
            Pid = pid;
        }

        public bool AgentReady => Hello != null && agent != null && !agent.IsClosed;

        public void Start()
        {
            worker = new Thread(Work) { IsBackground = true, Name = "session " + Vm.Name };
            worker.Start();
        }

        public bool Coherence
        {
            get => coherence;
            set
            {
                coherence = value;
                SendConfig();
            }
        }

        public void Send(AgentMessage type, object json, params byte[][] parts)
        {
            AgentLink a;
            lock (agentLock)
                a = agent;
            if (a != null && Hello != null)
                a.Send(type, json, parts);
        }

        /// <summary>The folders of Windows that macOS has under /Volumes: the VM's shared folders, and the project folders linked into it.</summary>
        List<string> SharedRoots()
        {
            try
            {
                return Xcode.MacPathMap.For(Vm).Roots.Select(r => r.Mac).Where(m => m.StartsWith("/Volumes/", StringComparison.Ordinal)).Distinct().ToList();
            }
            catch (Exception e) when (e is VMacException || e is IOException)
            {
                return new List<string>();
            }
        }

        public void SendConfig()
        {
            var config = new Dictionary<string, object>
            {
                ["clipboard"] = ClipboardHost && Vm.Settings.ShareClipboard,
                ["coherence"] = coherence,
                // A host with a desktop shows them: the app, not the service.
                ["notifications"] = ClipboardHost && (Vm.Settings.Notifications == "always" ||
                                                      (Vm.Settings.Notifications == "coherence" && coherence)),
                ["dragdrop"] = ClipboardHost && coherence && Vm.Settings.DragAndDrop,
                // Where macOS has the folders Windows shares: a file in one opens in Windows where it is (WindowsOpen.cs).
                ["shares"] = SharedRoots(),
                ["dockerHost"] = docker != null ? docker.GuestHost : "",
            };
            AgentLink a;
            lock (agentLock)
                a = agent;
            a?.Send(AgentMessage.Config, config);
        }

        void Work()
        {
            try
            {
                if (Vm.Settings.ShareDocker)
                {
                    try
                    {
                        docker = new DockerBridge(Pid);
                    }
                    catch (SocketException e)
                    {
                        Log.Warn($"{Vm.Name}: no Docker bridge: {e.Message}");
                    }
                }
                DateTime nextQga = DateTime.MinValue, nextAgent = DateTime.MinValue, nextPing = DateTime.MinValue;
                while (!stop.WaitOne(500))
                {
                    if (!ProcessAlive())
                        break;
                    if (!MacosAnswered && DateTime.UtcNow >= nextQga)
                    {
                        nextQga = DateTime.UtcNow.AddSeconds(5);
                        TalkToMacos();
                    }
                    else if (MacosAnswered && !dockerPortSet && DateTime.UtcNow >= nextQga)
                    {
                        nextQga = DateTime.UtcNow.AddSeconds(5);
                        SetDockerPort(null);
                    }
                    bool connected;
                    lock (agentLock)
                        connected = agent != null && !agent.IsClosed;
                    if (!connected && DateTime.UtcNow >= nextAgent)
                    {
                        nextAgent = DateTime.UtcNow.AddSeconds(2);
                        ConnectAgent();
                    }
                    if (connected && Hello != null && DateTime.UtcNow >= nextPing)
                    {
                        nextPing = DateTime.UtcNow.AddSeconds(5);
                        Send(AgentMessage.Ping, null);
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error($"{Vm.Name}: the session stopped", e);
            }
            finally
            {
                Ended = true;
                lock (agentLock)
                {
                    agent?.Dispose();
                    agent = null;
                }
                docker?.Dispose();
                docker = null;
                SessionEnded?.Invoke(this);
            }
        }

        bool ProcessAlive()
        {
            try
            {
                using (System.Diagnostics.Process.GetProcessById(Pid))
                    return Native.ProcessRunning(Pid);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>The first answer of macOS's guest agent: the clock, then vMac-M's tools.</summary>
        void TalkToMacos()
        {
            try
            {
                using (var qga = new QgaClient(Vm, 4000))
                {
                    MacosAnswered = true;
                    GuestTools.SyncTime(qga);
                    if (!GuestTools.IsCurrent(qga))
                    {
                        Status?.Invoke(this, "Updating vMac-M's tools in macOS");
                        GuestTools.Install(qga);
                        Vm.Reload();
                        Vm.Settings.ToolsVersion = GuestTools.BundledVersion;
                        Vm.Save();
                    }
                    // The build service, ready before Visual Studio or vmacmctl asks for it
                    if (DeveloperTools.On)
                        GuestTools.EnsureXcodeService(qga);
                    SetDockerPort(qga);
                }
                Log.Info($"{Vm.Name}: macOS answers; its clock and vMac-M's tools are current");
            }
            catch (VMacException e)
            {
                // macOS is still starting, or another program talks to it: the next round asks again.
                if (MacosAnswered)
                    Log.Warn($"{Vm.Name}: {e.Message}");
            }
            catch (Exception e) when (e is IOException || e is SocketException)
            {
            }
        }

        /// <summary>
        /// Tells Docker's relay in macOS this session's bridge, or that it has none: once for each
        /// session, which macOS keeps across its restarts. Until it worked, the next round tries again.
        /// </summary>
        void SetDockerPort(QgaClient open)
        {
            try
            {
                if (open != null)
                    GuestTools.SetDockerPort(open, docker?.Port);
                else
                    using (var qga = new QgaClient(Vm, 4000))
                        GuestTools.SetDockerPort(qga, docker?.Port);
                dockerPortSet = true;
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is SocketException)
            {
                Log.Warn($"{Vm.Name}: Docker's relay in macOS: {e.Message}");
            }
        }

        public void SyncTimeNow()
        {
            if (!MacosAnswered)
                return;
            try
            {
                using (var qga = new QgaClient(Vm, 10000))
                    GuestTools.SyncTime(qga);
                Log.Info($"{Vm.Name}: macOS's clock set after Windows woke up");
            }
            catch (Exception e) when (e is VMacException || e is IOException || e is SocketException)
            {
                Log.Warn($"{Vm.Name}: macOS's clock: {e.Message}");
            }
        }

        void ConnectAgent()
        {
            AgentLink link;
            try
            {
                link = new AgentLink(Vm.Socket("agent"));
            }
            catch (Exception e) when (e is SocketException || e is IOException)
            {
                return;
            }
            link.Received += OnReceived;
            link.Closed += () =>
            {
                bool had = Hello != null;
                Hello = null;
                if (had)
                {
                    Log.Info($"{Vm.Name}: the agent is gone");
                    AgentLost?.Invoke(this);
                }
            };
            lock (agentLock)
                agent = link;
            // The agent answers with its hello, and takes its settings after it.
            link.Send(AgentMessage.Hello, new Dictionary<string, object> { ["version"] = typeof(VmSession).Assembly.GetName().Version.ToString() });
        }

        void OnReceived(AgentMessage type, Dictionary<string, object> json, byte[] data)
        {
            switch (type)
            {
                case AgentMessage.Hello:
                    bool first = Hello == null;
                    // Another process than before: the agent repeats its hello where it has something new to say in it, too.
                    bool anew = !first && json.Long("pid") != Hello.Long("pid");
                    Hello = json;
                    SendConfig();
                    if (first)
                    {
                        Log.Info($"{Vm.Name}: agent {json.Str("version")} of {json.Str("user")}");
                        AgentConnected?.Invoke(this);
                    }
                    else if (anew)
                    {
                        // The agent started anew: who told it anything tells it again.
                        Message?.Invoke(this, type, json, data);
                    }
                    return;
                case AgentMessage.Pong:
                    return;
                case AgentMessage.Log:
                    Log.Info($"{Vm.Name} (macOS): {json.Str("text")}");
                    Status?.Invoke(this, json.Str("text"));
                    break;
            }
            Message?.Invoke(this, type, json, data);
        }

        public void Dispose()
        {
            stop.Set();
            worker?.Join(3000);
        }
    }

    /// <summary>
    /// The mark of the VMs vMac-M's service started: the service holds their sessions, the app
    /// leaves them alone. The mark is the service's process ID in the VM's folder.
    /// </summary>
    public static class ServiceMark
    {
        static string FileOf(Vm vm) => Path.Combine(vm.Dir, "service.pid");

        public static void Set(Vm vm)
        {
            using (var self = System.Diagnostics.Process.GetCurrentProcess())
                File.WriteAllText(FileOf(vm), self.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        public static void Clear(Vm vm)
        {
            try
            {
                if (File.Exists(FileOf(vm)))
                    File.Delete(FileOf(vm));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Log.Warn($"{vm.Name}: {e.Message}");
            }
        }

        public static bool IsSet(Vm vm)
        {
            try
            {
                string f = FileOf(vm);
                if (!File.Exists(f) || !int.TryParse(File.ReadAllText(f).Trim(), out int pid))
                    return false;
                using (var p = System.Diagnostics.Process.GetProcessById(pid))
                    return string.Equals(p.ProcessName, "vMacService", StringComparison.OrdinalIgnoreCase) && Native.ProcessRunning(pid);
            }
            catch (Exception e) when (e is ArgumentException || e is IOException || e is InvalidOperationException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>The sessions of the running VMs: one for each, made as a VM starts.</summary>
    public sealed class SessionManager : IDisposable
    {
        readonly Dictionary<string, VmSession> sessions = new Dictionary<string, VmSession>(StringComparer.OrdinalIgnoreCase);
        readonly Timer timer;
        readonly bool clipboardHost;
        readonly Func<Vm, bool> include;
        int scanning;

        public event Action<VmSession> Added;
        public event Action<VmSession> Removed;

        /// <summary>@include picks the VMs this manager holds sessions of; null: every running VM.</summary>
        public SessionManager(bool clipboardHost, Func<Vm, bool> include = null)
        {
            this.clipboardHost = clipboardHost;
            this.include = include;
            timer = new Timer(_ => Scan(), null, 0, 2000);
        }

        public VmSession this[string name]
        {
            get
            {
                lock (sessions)
                    return sessions.TryGetValue(name, out VmSession s) ? s : null;
            }
        }

        public List<VmSession> All
        {
            get
            {
                lock (sessions)
                    return sessions.Values.ToList();
            }
        }

        public void Scan()
        {
            if (Interlocked.Exchange(ref scanning, 1) == 1)
                return; // the last scan still runs
            try
            {
                ScanNow();
            }
            finally
            {
                Interlocked.Exchange(ref scanning, 0);
            }
        }

        void ScanNow()
        {
            List<Vm> vms;
            try
            {
                vms = Vm.All();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is VMacException)
            {
                return;
            }
            foreach (Vm vm in vms)
            {
                int? pid = vm.Pid;
                if (pid != null && include != null && !include(vm))
                    pid = null; // not this manager's: a session it has ends
                VmSession s;
                lock (sessions)
                    sessions.TryGetValue(vm.Name, out s);
                if (s != null && (s.Ended || s.Pid != pid))
                {
                    lock (sessions)
                        sessions.Remove(vm.Name);
                    s.Dispose();
                    Removed?.Invoke(s);
                    s = null;
                }
                if (s == null && pid != null)
                {
                    s = new VmSession(vm, pid.Value) { ClipboardHost = clipboardHost };
                    lock (sessions)
                        sessions[vm.Name] = s;
                    Added?.Invoke(s);
                    s.Start();
                }
            }
        }

        public void Dispose()
        {
            timer.Dispose();
            foreach (var s in All)
                s.Dispose();
        }
    }
}
