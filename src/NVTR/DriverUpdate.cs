// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.Linq;

namespace NvidiaTelemetryReducer
{
    // A driver update puts NVIDIA's files back, so NVTR offers to apply the same tasks again. It never does it by itself.
    internal static class DriverUpdate
    {
        // Pre-install tasks work on an extracted installer, there's nothing of theirs to redo on the installed driver.
        public static List<TaskItem> TasksToReapply(IEnumerable<TaskItem> tasks) =>
            tasks.Where(t => t.Enabled && !t.IsPreInstallOnly).ToList();

        // null when there's nothing to ask: no earlier run, same driver, or the version couldn't be read.
        public static string? Question(string? lastDriver, string? currentDriver, IReadOnlyList<TaskItem> tasks)
        {
            if (string.IsNullOrWhiteSpace(lastDriver) || string.IsNullOrWhiteSpace(currentDriver)) return null;
            if (lastDriver == currentDriver || tasks.Count == 0) return null;

            return $"Your NVIDIA driver changed since NVTR last ran ({ShortVersion(lastDriver)} to {ShortVersion(currentDriver)}). " +
                   "That usually puts NVIDIA's files back, so NVTR's changes may be gone.\n\n" +
                   $"Apply your selected tasks again? ({string.Join(", ", tasks.Select(t => "#" + t.Id))})\n\n" +
                   "If you say no, NVTR won't ask again until the driver changes.";
        }

        // Windows says 32.0.16.2147, everybody else calls that one 621.47: the last five digits.
        internal static string ShortVersion(string versions) => string.Join(", ", versions.Split(", ").Select(v =>
        {
            string[] parts = v.Split('.');
            if (parts.Length != 4 || !parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit))) return v;
            string digits = parts[2] + parts[3].PadLeft(4, '0');
            return digits.Length < 5 ? v : $"{digits[^5..^2]}.{digits[^2..]}";
        }));
    }
}
