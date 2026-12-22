// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace NvidiaTelemetryReducer
{
    internal static class NvidiaApps
    {
        // Process name (no .exe) and what to call it in the UI. These two can keep files locked or write
        // their own settings back over ours when they close, so the guide says to close them first.
        private static readonly (string Process, string Name)[] NvidiaUiApps =
        {
            ("NVIDIA App", "NVIDIA App"),
            ("nvcplui", "NVIDIA Control Panel")
        };

        public static List<string> FindOpenNvidiaApps() => FindOpenNvidiaApps(IsProcessRunning);

        internal static List<string> FindOpenNvidiaApps(Func<string, bool> isRunning) =>
            NvidiaUiApps.Where(app => isRunning(app.Process)).Select(app => app.Name).ToList();

        public static Task<List<string>> WaitForNvidiaAppsToClose(TimeSpan timeout) =>
            WaitForNvidiaAppsToClose(IsProcessRunning, timeout, TimeSpan.FromMilliseconds(500), Task.Delay);

        // NVIDIA App needs a second or two to shut all its processes down after the window closes,
        // so give it a moment before telling the user it's still open.
        internal static async Task<List<string>> WaitForNvidiaAppsToClose(
            Func<string, bool> isRunning, TimeSpan timeout, TimeSpan interval, Func<TimeSpan, Task> delay)
        {
            var open = FindOpenNvidiaApps(isRunning);
            for (var waited = TimeSpan.Zero; open.Count > 0 && waited < timeout; waited += interval)
            {
                await delay(interval);
                open = FindOpenNvidiaApps(isRunning);
            }
            return open;
        }

        private static bool IsProcessRunning(string processName)
        {
            var procs = Process.GetProcessesByName(processName);
            foreach (var p in procs) p.Dispose();
            return procs.Length > 0;
        }
    }
}
