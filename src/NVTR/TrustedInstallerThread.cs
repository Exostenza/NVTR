// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace NvidiaTelemetryReducer
{
    // Impersonation belongs to a thread, and pool threads get reused. So each change that needs TrustedInstaller gets
    // a thread of its own: if Windows doesn't let go of the rights, they're gone when that thread ends.
    internal static class TrustedInstallerThread
    {
        // work gets whether it really has the rights. Whatever it throws comes out of here.
        public static void Run(Func<Action<string, LogSeverity>, ITrustedInstallerScope> enter,
            Action<string, LogSeverity> log, Action<bool> work)
        {
            // Kept for later: written from in there, nvtr.log would be written as SYSTEM.
            var lines = new List<(string Message, LogSeverity Severity)>();
            Exception? failure = null;

            var thread = new Thread(() =>
            {
                try
                {
                    var scope = enter((message, severity) => lines.Add((message, severity)));
                    try { work(scope.IsActive); }
                    catch (Exception ex) { failure = ex; }
                    scope.Dispose();
                }
                catch (Exception ex)
                {
                    // Both can fail, and the first one is usually the one that explains it.
                    if (failure != null) lines.Add(($"[TI] Before that: {failure.Message}", LogSeverity.Error));
                    failure = ex;
                }
            })
            { Name = "TrustedInstaller" };
            thread.Start();
            thread.Join();

            foreach (var (message, severity) in lines) log(message, severity);
            if (failure != null) ExceptionDispatchInfo.Throw(failure);
        }
    }
}
