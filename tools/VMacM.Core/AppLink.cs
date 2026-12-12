// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VMacM
{
    /// <summary>
    /// The pipe through which vmacmctl and a second start of the app reach the running vMac-M app:
    /// one JSON request on a line, one JSON answer on a line. Only the person who runs the app
    /// can open it.
    /// </summary>
    public static class AppLink
    {
        public static string PipeName
        {
            get
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return "vMac-M.app." + id.User.Value;
            }
        }

        public static string AppExe => Path.Combine(Paths.Bin, "vMac-M.exe");

        /// <summary>Whether this process may start the app: it has a desktop.</summary>
        public static bool CanLaunchApp
        {
            get
            {
                using (var self = Process.GetCurrentProcess())
                    return Environment.UserInteractive && self.SessionId != 0 && File.Exists(AppExe);
            }
        }

        /// <summary>The app's answer, or null where no app runs.</summary>
        public static Dictionary<string, object> TrySend(Dictionary<string, object> request, int connectMs = 500, int answerMs = 15000)
        {
            try
            {
                using (var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
                {
                    pipe.Connect(connectMs);
                    byte[] data = Encoding.UTF8.GetBytes(Json.Write(request) + "\n");
                    pipe.Write(data, 0, data.Length);
                    pipe.Flush();
                    var reader = new StreamReader(pipe, new UTF8Encoding(false));
                    Task<string> line = reader.ReadLineAsync();
                    if (!line.Wait(answerMs))
                        throw new VMacException("vMac-M does not answer. Quit it in the notification area and start it again.");
                    return line.Result != null ? Json.Parse(line.Result) : null;
                }
            }
            catch (TimeoutException)
            {
                return null;
            }
            catch (IOException)
            {
                return null;
            }
            catch (AggregateException e) when (e.InnerException is IOException)
            {
                return null;
            }
        }

        /// <summary>
        /// Sends a request to the app; where none runs and @launch, starts it in the notification
        /// area first. Null where no app runs, or none could start.
        /// </summary>
        public static Dictionary<string, object> Send(Dictionary<string, object> request, bool launch)
        {
            Dictionary<string, object> answer = TrySend(request);
            if (answer == null && launch && CanLaunchApp)
            {
                // The app runs on after this process, with no handle of its own: whatever reads this
                // process's output to its end is not held until the app ends.
                LoneProcess.Start(AppExe, new[] { "--tray" }, Paths.Bin).Dispose();
                var until = DateTime.UtcNow.AddSeconds(20);
                while (answer == null && DateTime.UtcNow < until)
                {
                    Thread.Sleep(300);
                    answer = TrySend(request, 1000);
                }
            }
            if (answer != null && answer.Str("error") is string error)
                throw new VMacException(error);
            return answer;
        }

        /// <summary>A server end of the pipe, which only this user can open.</summary>
        public static NamedPipeServerStream Listen()
        {
            var security = new PipeSecurity();
            using (var id = WindowsIdentity.GetCurrent())
                security.AddAccessRule(new PipeAccessRule(id.User, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
            return new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security);
        }
    }

    /// <summary>The start of a VM with its drives, which the app, vmacmctl and the service share.</summary>
    public static class Launcher
    {
        public static readonly string[] Views = { "window", "coherence", "headless" };

        /// <summary>
        /// Starts a VM: its physical drives first, where it has some, then QEMU. A VM in
        /// Coherence starts with its window, which the app then hides.
        /// </summary>
        public static void Start(Vm vm, string view, bool asService = false, Action<string> status = null, bool hidden = false)
        {
            if (vm.IsRunning)
                return;
            DiskWork.CheckStart(vm);
            var o = new StartOptions
            {
                Headless = asService || string.Equals(view, "headless", StringComparison.OrdinalIgnoreCase),
                AsService = asService,
                Hidden = hidden,
            };
            o.DiskSockets = HostDevices.PrepareDisks(vm, status);
            try
            {
                VmControl.Start(vm, o, status);
            }
            catch
            {
                if (o.DiskSockets.Count > 0)
                    HostDevices.ReleaseDisks(vm);
                throw;
            }
            // The USB devices of its list that are plugged in; one that can't come says why in the log.
            if (vm.Settings.UsbDevices.Count > 0)
            {
                foreach (string note in Usb.UsbDevices.ConnectListed(vm, status))
                    Log.Warn($"{vm.Name}: {note}");
            }
        }
    }
}
