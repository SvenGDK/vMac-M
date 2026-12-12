// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace VMacM
{
    /// <summary>
    /// What vMac-M's service hosts beside its VMs: the runners and the control plane. Each follows
    /// its settings file: a change by "vmacmsrvctl runner ..." or "vmacmsrvctl api ..." takes
    /// effect within seconds, with no restart of the service. The same hosts run in a terminal
    /// for "vmacmsrvctl runner run" and "vmacmsrvctl api run".
    /// </summary>
    public sealed class ServiceHosts : IDisposable
    {
        readonly bool withRunners, withApi;
        readonly Action<string> say;
        readonly object gate = new object();
        RunnerHost runners;
        ControlPlane api;
        DateTime runnersStamp = DateTime.MinValue, apiStamp = DateTime.MinValue;
        string apiError;
        Timer timer;
        bool disposed;

        public ServiceHosts(bool withRunners, bool withApi, Action<string> say = null)
        {
            this.withRunners = withRunners;
            this.withApi = withApi;
            this.say = say;
        }

        static DateTime Stamp(string file)
        {
            try
            {
                return File.Exists(file) ? File.GetLastWriteTimeUtc(file) : new DateTime(1);
            }
            catch (IOException)
            {
                return new DateTime(1);
            }
        }

        public void Start()
        {
            Apply();
            timer = new Timer(_ => Apply(), null, 5000, 5000);
        }

        public bool ApiRuns => api != null;
        public string ApiError => apiError;
        public int Runners => runners?.Count ?? 0;

        void Apply()
        {
            if (!Monitor.TryEnter(gate))
                return;
            try
            {
                if (disposed)
                    return;
                if (withRunners)
                {
                    DateTime stamp = Stamp(RunnerConfig.File);
                    // New settings wait until no job's VM runs: a job in the middle is not cut off for them. Until then
                    // the runners take no further job, so the wait ends with the jobs at work.
                    if (stamp != runnersStamp && runners != null && runners.Busy)
                    {
                        if (!runners.Draining)
                        {
                            runners.Draining = true;
                            Log.Info("runners: the settings changed; they take effect once the jobs at work are done");
                        }
                    }
                    else if (stamp != runnersStamp)
                    {
                        runnersStamp = stamp;
                        runners?.Dispose();
                        runners = null;
                        List<RunnerConfig> configs = RunnerConfig.Load().Where(c => c.Enabled).ToList();
                        if (configs.Count > 0)
                        {
                            runners = new RunnerHost(configs, say);
                            runners.Start();
                            Log.Info($"runners: {configs.Count} at work ({string.Join(", ", configs.Select(c => c.Name))})");
                        }
                    }
                }
                if (withApi)
                {
                    DateTime stamp = Stamp(ApiSettings.File);
                    if (stamp != apiStamp)
                    {
                        apiStamp = stamp;
                        apiError = null;
                        ApiSettings settings = ApiSettings.Load();
                        try
                        {
                            if (!settings.Enabled)
                            {
                                // Turned off: its jobs stop with it.
                                api?.Dispose();
                                api = null;
                            }
                            else if (api != null)
                            {
                                // A new token, another number of jobs at once, another port: taken while its jobs run on.
                                api.Update(settings);
                                say?.Invoke("The control plane took its changed settings.");
                            }
                            else
                            {
                                var plane = new ControlPlane(settings, () => runners?.Status() ?? RunnerHost.StatusFromFile());
                                try
                                {
                                    plane.Start();
                                }
                                catch
                                {
                                    plane.Dispose();
                                    throw;
                                }
                                api = plane;
                                say?.Invoke("The control plane answers on the pipe " + ControlPlane.PipeName +
                                            (settings.Port > 0 ? $" and on {settings.Address}:{settings.Port}." : "."));
                            }
                        }
                        catch (VMacException e)
                        {
                            apiError = e.Message;
                            Log.Warn("control plane: " + e.Message);
                            say?.Invoke(e.Message);
                        }
                    }
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                Log.Error("service hosts", e);
            }
            finally
            {
                Monitor.Exit(gate);
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                timer?.Dispose();
                runners?.Dispose();
                runners = null;
                api?.Dispose();
                api = null;
            }
        }
    }
}
