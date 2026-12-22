// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.Linq;

namespace NvidiaTelemetryReducer
{
    internal enum HistoryState
    {
        CanUndo,
        AlreadyOriginal,
        ChangedSince,
        Problem
    }

    internal sealed record HistoryItem(TrackedChange Entry, HistoryState State, string? Why = null)
    {
        public string Target => Entry.Kind == ChangeKind.RegistryValueSet
            ? $@"HKLM\{Entry.RegistrySubKey}\{Entry.RegistryValueName}"
            : Entry.TargetPath ?? "<no path>";
    }

    // What undo would find right now, without touching anything.
    internal sealed record HistoryReport(IReadOnlyList<HistoryItem> Items)
    {
        public int Count(HistoryState state) => Items.Count(i => i.State == state);
    }

    // After updating from a version older than 0.9.0, NVTR offers to undo everything and start clean, once.
    internal static class CleanStart
    {
        private static readonly Version Since = new(0, 9, 0);
        private static readonly Version FirstTracked = new(0, 0, 5);

        // lastVersion is what settings.json says, null if there's no settings.json.
        public static bool ShouldCheck(string? lastVersion, string currentVersion) =>
            Parse(currentVersion) >= Since && !(Parse(lastVersion) >= Since);

        // null when there's nothing worth asking about.
        public static string? Question(HistoryReport report)
        {
            int canUndo = report.Count(HistoryState.CanUndo);
            if (canUndo == 0) return null;

            string text = "You've updated from an older NVTR. It checked the changes the older version made:\n\n" +
                          $"• {canUndo} can be undone";
            int original = report.Count(HistoryState.AlreadyOriginal);
            int changed = report.Count(HistoryState.ChangedSince);
            int problems = report.Count(HistoryState.Problem);
            if (original > 0) text += $"\n• {original} already back to the original";
            if (changed > 0) text += $"\n• {changed} changed since then (a driver update, for example), so they'd be left alone";
            if (problems > 0) text += $"\n• {problems} can't be undone, the Activity Log says why";

            return text + "\n\nDo you want to start clean? NVTR undoes those changes now, and then you can apply your tasks again. " +
                   "It's recommended, but your changes keep working if you say no, and you can undo them later.";
        }

        // 0.0.3 and 0.0.4 didn't keep a list of what they changed.
        public static string? UntrackedNote(string? lastVersion, HistoryReport report)
        {
            if (report.Items.Count > 0 || Parse(lastVersion) is not { } last || last >= FirstTracked) return null;
            return "You've updated from an NVTR version that didn't keep track of its changes, so this one can't undo them. " +
                   "If you applied tasks with it and want the original files back, do a clean install of the NVIDIA driver.\n\n" +
                   "You can also just apply your tasks again, that works fine on top.";
        }

        // Handles v0.0.4b and 1.0.0-rc.1 too.
        internal static Version? Parse(string? version)
        {
            string s = (version ?? "").Trim().TrimStart('v', 'V').Split('-')[0].TrimEnd('a', 'b');
            return Version.TryParse(s, out var parsed) ? parsed : null;
        }
    }
}
