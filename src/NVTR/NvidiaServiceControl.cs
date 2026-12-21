// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.ServiceProcess;

namespace NvidiaTelemetryReducer
{
    internal static class NvidiaServiceControl
    {
        public static readonly string[] NvidiaServices =
        {
            "NVDisplay.ContainerLocalSystem",
            "NvContainerLocalSystem"
        };

        private static readonly TimeSpan ServiceWait = TimeSpan.FromSeconds(10);

        // Every caller gets its own controllers and disposes them. These used to live in one static array that
        // the next caller disposed, so opening the Targets page mid-run killed the controllers the run was using
        // (ObjectDisposedException in the start loop = NVIDIA services left stopped).
        private static List<ServiceController> OpenServices(IEnumerable<string> names)
        {
            var wanted = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            var found = new List<ServiceController>();
            foreach (var svc in ServiceController.GetServices())
            {
                if (wanted.Contains(svc.ServiceName)) found.Add(svc);
                else svc.Dispose();
            }
            return found;
        }

        private static void DisposeAll(List<ServiceController> services)
        {
            foreach (var svc in services)
            {
                try { svc.Dispose(); } catch { }
            }
        }

        public static string GetServiceStatus(string serviceName)
        {
            var services = OpenServices(new[] { serviceName });
            try
            {
                if (services.Count == 0) return "Not Installed";
                services[0].Refresh();
                return services[0].Status.ToString();
            }
            finally
            {
                DisposeAll(services);
            }
        }

        // Returns every service we sent a stop to, even if it hadn't finished stopping yet:
        // it will stop eventually and whoever stopped it has to start it again.
        public static List<string> StopNvidiaServices(Action<string, LogSeverity> log)
        {
            var stoppedNames = new List<string>();
            if (!Elevation.IsAdmin())
            {
                log("Administrator privileges are required to stop Windows services.", LogSeverity.Warning);
                return stoppedNames;
            }

            var services = OpenServices(NvidiaServices);
            try
            {
                foreach (var svc in services)
                {
                    try
                    {
                        svc.Refresh();
                        if (svc.Status == ServiceControllerStatus.Stopped)
                        {
                            log($"[SVC] {svc.ServiceName} is already stopped.", LogSeverity.Info);
                            continue;
                        }

                        log($"[SVC] Stopping {svc.ServiceName} (running services can lock files)...", LogSeverity.Info);
                        svc.Stop();
                        stoppedNames.Add(svc.ServiceName);

                        if (WaitFor(svc, ServiceControllerStatus.Stopped, ServiceWait))
                        {
                            log($"[SVC] {svc.ServiceName} stopped.", LogSeverity.Success);
                        }
                        else
                        {
                            log($"[SVC] {svc.ServiceName} is still {svc.Status}; files it holds may stay locked.", LogSeverity.Warning);
                        }
                    }
                    catch (Exception ex)
                    {
                        log($"[SVC] Failed to stop {svc.ServiceName}: {ex.Message}", LogSeverity.Warning);
                    }
                }
            }
            finally
            {
                DisposeAll(services);
            }

            return stoppedNames;
        }

        // True only if every target service ended up running.
        public static bool StartNvidiaServices(Action<string, LogSeverity> log, IEnumerable<string>? serviceNames = null)
        {
            if (!Elevation.IsAdmin())
            {
                log("Administrator privileges are required to start Windows services.", LogSeverity.Warning);
                return false;
            }

            var services = OpenServices(serviceNames ?? NvidiaServices);
            bool allRunning = true;
            try
            {
                foreach (var svc in services)
                {
                    if (!StartOne(svc, log, "started successfully"))
                    {
                        allRunning = false;
                    }
                }
            }
            finally
            {
                DisposeAll(services);
            }
            return allRunning;
        }

        public static void RestartNvidiaServices(Action<string, LogSeverity> log)
        {
            if (!Elevation.IsAdmin())
            {
                log("Administrator privileges are required to restart Windows services.", LogSeverity.Warning);
                return;
            }

            var services = OpenServices(NvidiaServices);
            try
            {
                foreach (var svc in services)
                {
                    try
                    {
                        svc.Refresh();
                        if (svc.Status != ServiceControllerStatus.Stopped && svc.Status != ServiceControllerStatus.StopPending)
                        {
                            log($"[SVC] Stopping {svc.ServiceName}...", LogSeverity.Info);
                            svc.Stop();
                        }
                    }
                    catch (Exception ex)
                    {
                        log($"[SVC] Error stopping {svc.ServiceName}: {ex.Message}", LogSeverity.Warning);
                    }

                    StartOne(svc, log, "restarted successfully");
                }
            }
            finally
            {
                DisposeAll(services);
            }
        }

        // A service still stopping can't be started yet, so give it extra time to finish first
        // instead of giving up and leaving it stopped for good.
        private static bool StartOne(ServiceController svc, Action<string, LogSeverity> log, string successText)
        {
            try
            {
                svc.Refresh();
                if (svc.Status == ServiceControllerStatus.Running)
                {
                    log($"[SVC] {svc.ServiceName} is already running.", LogSeverity.Info);
                    return true;
                }

                if (svc.Status == ServiceControllerStatus.StopPending &&
                    !WaitFor(svc, ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30)))
                {
                    log($"[SVC] {svc.ServiceName} is still stopping, can't start it yet (a full reboot may be required).", LogSeverity.Warning);
                    return false;
                }

                if (svc.Status != ServiceControllerStatus.StartPending)
                {
                    log($"[SVC] Starting {svc.ServiceName}...", LogSeverity.Info);
                    svc.Start();
                }

                if (WaitFor(svc, ServiceControllerStatus.Running, ServiceWait))
                {
                    log($"[SVC] {svc.ServiceName} {successText}.", LogSeverity.Success);
                    return true;
                }

                log($"[SVC] Check status of {svc.ServiceName} (current: {svc.Status}; a full reboot may be required).", LogSeverity.Warning);
                return false;
            }
            catch (Exception ex)
            {
                log($"[SVC] Failed to start {svc.ServiceName}: {ex.Message}", LogSeverity.Warning);
                return false;
            }
        }

        private static bool WaitFor(ServiceController svc, ServiceControllerStatus status, TimeSpan timeout)
        {
            try
            {
                svc.WaitForStatus(status, timeout);
            }
            catch (System.ServiceProcess.TimeoutException)
            {
                // checked right below
            }
            svc.Refresh();
            return svc.Status == status;
        }
    }
}
