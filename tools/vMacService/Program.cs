// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace VMacM.ServiceHost
{
    /// <summary>
    /// vMac-M's Windows service. As Windows starts, it starts the VMs set to start-host, each after
    /// its delay, with no window and no sound; it sets macOS's clock after Windows slept, and
    /// shuts its VMs down before Windows shuts down. "--console" runs it in a terminal, for tests.
    /// </summary>
    static class Program
    {
        static int Main(string[] args)
        {
            int dataAt = Array.IndexOf(args, "--data");
            if (dataAt >= 0 && dataAt + 1 < args.Length)
                Paths.Use(args[dataAt + 1]);
            if (args.Contains("--console"))
            {
                Log.Echo = Console.WriteLine;
                var host = new VmService();
                host.Start();
                Console.WriteLine("vMac-M's service runs in this terminal. Ctrl+C shuts its VMs down and ends it.");
                var done = new ManualResetEvent(false);
                Console.CancelKeyPress += (s, e) =>
                {
                    e.Cancel = true;
                    done.Set();
                };
                done.WaitOne();
                host.Stop(TimeSpan.FromMinutes(3), null);
                return 0;
            }
            return Dispatcher.Run(new VmService()) ? 0 : 1;
        }
    }

    sealed class VmService
    {
        readonly CancellationTokenSource stopping = new CancellationTokenSource();
        readonly HashSet<string> mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        SessionManager sessions;
        Task starter;
        ServiceHosts hosts;

        public void Start()
        {
            Log.Info($"service starts; data folder {Paths.Data}");
            // A VM the app shows an app of is the app's for that time (AppLease): macOS's agent takes one program at a time.
            sessions = new SessionManager(false, vm => { lock (mine) return mine.Contains(vm.Name) && !AppLease.Held(vm); });
            starter = Task.Run(StartVms);
            // What jobs that were cut off left, as the service last ended or Windows went down.
            Task.Run(() =>
            {
                try
                {
                    Jobs.Sweep(text => Log.Info(text));
                    Standby.Sweep(text => Log.Info(text));
                }
                catch (Exception e)
                {
                    Log.Error("service: sweeping job VMs", e);
                }
            });
            // The runners and the control plane, as their settings say: both follow changes of the settings.
            hosts = new ServiceHosts(true, true, text => Log.Info(text));
            hosts.Start();
        }

        /// <summary>The VMs set to start with Windows, each after its delay from the service's start.</summary>
        void StartVms()
        {
            var begun = DateTime.UtcNow;
            List<Vm> vms;
            try
            {
                vms = Vm.All().Where(v => v.Settings.Autostart == "service").OrderBy(v => v.Settings.StartupDelay).ToList();
            }
            catch (Exception e)
            {
                Log.Error("service: the VMs cannot be read", e);
                return;
            }
            foreach (Vm vm in vms)
            {
                TimeSpan wait = begun.AddSeconds(vm.Settings.StartupDelay) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero && stopping.Token.WaitHandle.WaitOne(wait))
                    return;
                try
                {
                    if (vm.IsRunning)
                    {
                        Log.Info($"{vm.Name}: runs already; the service leaves it alone");
                        continue;
                    }
                    lock (mine)
                        mine.Add(vm.Name);
                    ServiceMark.Set(vm);
                    Launcher.Start(vm, "headless", true);
                    Log.Info($"{vm.Name}: started by the service");
                }
                catch (Exception e)
                {
                    Log.Error($"{vm.Name}: the service could not start it", e);
                    lock (mine)
                        mine.Remove(vm.Name);
                    ServiceMark.Clear(vm);
                }
            }
        }

        public void Resumed()
        {
            foreach (VmSession s in sessions?.All ?? new List<VmSession>())
                Task.Run(() => s.SyncTimeNow());
        }

        /// <summary>Shuts the service's VMs down, all at once, within @limit.</summary>
        public void Stop(TimeSpan limit, Action<TimeSpan> waitHint)
        {
            stopping.Cancel();
            // The runners' and the control plane's jobs stop first; their VMs are deleted.
            try
            {
                hosts?.Dispose();
            }
            catch (Exception e)
            {
                Log.Error("service: stopping the runners and the control plane", e);
            }
            starter?.Wait(TimeSpan.FromSeconds(30));
            List<Vm> vms;
            lock (mine)
                vms = mine.Select(n => Vm.Find(n)).Where(v => v != null).ToList();
            var until = DateTime.UtcNow + limit;
            var stops = vms.Where(v => v.IsRunning).Select(vm => Task.Run(() =>
            {
                try
                {
                    int seconds = Math.Max(10, (int)(until - DateTime.UtcNow).TotalSeconds - 15);
                    VmControl.Stop(vm, false, seconds);
                }
                catch (Exception e)
                {
                    Log.Error($"{vm.Name}: it did not shut down; the service turns it off", e);
                    try
                    {
                        VmControl.Stop(vm, true);
                    }
                    catch (Exception e2)
                    {
                        Log.Error($"{vm.Name}", e2);
                    }
                }
                finally
                {
                    ServiceMark.Clear(vm);
                }
            })).ToArray();
            while (!Task.WaitAll(stops, 5000))
                waitHint?.Invoke(TimeSpan.FromSeconds(10));
            sessions?.Dispose();
            Log.Info("service stopped");
        }
    }

    /// <summary>
    /// The service's side of Windows' service control manager: it accepts Stop, Preshutdown (which
    /// gives macOS minutes to shut down, as Shutdown would not) and power events.
    /// </summary>
    static class Dispatcher
    {
        const int SERVICE_WIN32_OWN_PROCESS = 0x10;
        const int SERVICE_STOPPED = 1, SERVICE_START_PENDING = 2, SERVICE_STOP_PENDING = 3, SERVICE_RUNNING = 4;
        const int SERVICE_ACCEPT_STOP = 0x1, SERVICE_ACCEPT_POWEREVENT = 0x40, SERVICE_ACCEPT_PRESHUTDOWN = 0x100;
        const int CONTROL_STOP = 1, CONTROL_INTERROGATE = 4, CONTROL_SHUTDOWN = 5, CONTROL_POWEREVENT = 13, CONTROL_PRESHUTDOWN = 15;
        const int PBT_APMRESUMEAUTOMATIC = 0x12;

        [StructLayout(LayoutKind.Sequential)]
        struct ServiceStatus
        {
            public int Type, State, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct TableEntry
        {
            public string Name;
            public ServiceMainProc Proc;
        }

        delegate void ServiceMainProc(int argc, IntPtr argv);
        delegate int HandlerProc(int control, int eventType, IntPtr eventData, IntPtr context);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool StartServiceCtrlDispatcher(TableEntry[] table);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr RegisterServiceCtrlHandlerEx(string name, HandlerProc handler, IntPtr context);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool SetServiceStatus(IntPtr handle, ref ServiceStatus status);

        static VmService service;
        static IntPtr handle;
        static ServiceMainProc mainProc;
        static HandlerProc handlerProc;
        static readonly ManualResetEvent stopRequested = new ManualResetEvent(false);
        static int checkPoint;
        static readonly object gate = new object();

        public static bool Run(VmService s)
        {
            service = s;
            mainProc = ServiceMain;
            handlerProc = Handler;
            var table = new[] { new TableEntry { Name = VMacM.Service.Name, Proc = mainProc }, new TableEntry() };
            if (StartServiceCtrlDispatcher(table))
                return true;
            Console.Error.WriteLine("vMacService runs as Windows' service: \"vmacmsrvctl service install\" installs it. " +
                                    "\"vMacService --console\" runs it in this terminal.");
            return false;
        }

        static void Report(int state, int waitHintMs = 0)
        {
            lock (gate)
            {
                var status = new ServiceStatus
                {
                    Type = SERVICE_WIN32_OWN_PROCESS,
                    State = state,
                    ControlsAccepted = state == SERVICE_RUNNING ? SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_PRESHUTDOWN | SERVICE_ACCEPT_POWEREVENT : 0,
                    CheckPoint = state == SERVICE_RUNNING || state == SERVICE_STOPPED ? 0 : ++checkPoint,
                    WaitHint = waitHintMs,
                };
                SetServiceStatus(handle, ref status);
            }
        }

        static void ServiceMain(int argc, IntPtr argv)
        {
            handle = RegisterServiceCtrlHandlerEx(VMacM.Service.Name, handlerProc, IntPtr.Zero);
            if (handle == IntPtr.Zero)
                return;
            Report(SERVICE_START_PENDING, 30000);
            try
            {
                service.Start();
            }
            catch (Exception e)
            {
                Log.Error("service: it did not start", e);
                Report(SERVICE_STOPPED);
                return;
            }
            Report(SERVICE_RUNNING);
            stopRequested.WaitOne();
            Report(SERVICE_STOP_PENDING, 20000);
            try
            {
                service.Stop(TimeSpan.FromSeconds(170), hint => Report(SERVICE_STOP_PENDING, (int)hint.TotalMilliseconds));
            }
            catch (Exception e)
            {
                Log.Error("service: stopping", e);
            }
            Report(SERVICE_STOPPED);
        }

        static int Handler(int control, int eventType, IntPtr eventData, IntPtr context)
        {
            switch (control)
            {
                case CONTROL_STOP:
                case CONTROL_PRESHUTDOWN:
                case CONTROL_SHUTDOWN:
                    Log.Info(control == CONTROL_STOP ? "service: asked to stop" : "service: Windows shuts down");
                    Report(SERVICE_STOP_PENDING, 20000);
                    stopRequested.Set();
                    return 0;
                case CONTROL_POWEREVENT:
                    if (eventType == PBT_APMRESUMEAUTOMATIC)
                    {
                        Log.Info("service: Windows woke up");
                        service.Resumed();
                    }
                    return 0;
                case CONTROL_INTERROGATE:
                    return 0;
                default:
                    return 120; // ERROR_CALL_NOT_IMPLEMENTED
            }
        }
    }
}
