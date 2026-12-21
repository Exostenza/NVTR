// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace NvidiaTelemetryReducer
{
    internal static class StartupDiagnostics
    {
        // Returns where the ledger was parked if this launch found it damaged, so the window can say so.
        public static string? LogSessionStartupDiagnostics()
        {
            var ledger = new LedgerStore(DataPaths.LedgerPath);
            foreach (string line in BuildStartupDiagnostics(DataPaths.DataRoot, ledger))
            {
                LogFile.TryAppendRawLogLine(line);
            }
            return ledger.LastSetAside;
        }

        internal static string FormatLedgerSetAsideWarning(string asidePath, string backupRoot) =>
            $"changes.json couldn't be read, kept as {asidePath}. Undo can't see those changes; backups are still in {backupRoot}.";

        // First thing in nvtr.log every launch, so a pasted log already says what machine and state it came from.
        internal static List<string> BuildStartupDiagnostics(string dataRoot, LedgerStore ledger)
        {
            var lines = new List<string>
            {
                $"=== {AppInfo.AppName} {AppInfo.AppVersion} started ===",
                $"Developers: {AppInfo.Developers} | Technical information: {AppInfo.InfoCredit}",
                $"Source: {AppInfo.GitHubUrl}",
                $"OS: {SystemInfo.ReadWindowsBuildInfo()} | Runtime: {RuntimeInformation.FrameworkDescription} | Arch: {RuntimeInformation.ProcessArchitecture}",
                $"Admin: {Elevation.IsAdmin()} | DataRoot: {dataRoot} | Culture: {CultureInfo.CurrentCulture.Name}"
            };

            try
            {
                var (pending, reverted, sessions) = ledger.Counts();
                lines.Add($"Ledger: {pending} pending change(s) across {sessions} session(s), {reverted} reverted.");
            }
            catch (Exception ex)
            {
                lines.Add($"Ledger: (couldn't read {ledger.Path}: {ex.Message})");
            }

            if (ledger.LastSetAside != null)
            {
                lines.Add("[WARN] " + FormatLedgerSetAsideWarning(ledger.LastSetAside, Path.Combine(dataRoot, "backups")));
            }

            foreach (string driver in SystemInfo.ReadNvidiaDriverInfo())
            {
                lines.Add($"NVIDIA driver: {driver}");
            }
            return lines;
        }
    }
}
