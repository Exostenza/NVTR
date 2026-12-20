// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace NvidiaTelemetryReducer
{
    // Where undo is allowed to act. LiveRoots: NVIDIA's own folders plus the NVIDIA DriverStore packages.
    // ProtectedRoots: system folders a pre-install entry must never point into.
    internal sealed record UndoTargets(string BackupRoot, IReadOnlyList<string> LiveRoots, IReadOnlyList<string> ProtectedRoots);
    internal enum UndoAction
    {
        Restore,
        AlreadyOriginal,
        SkipChangedExternally,
        FailMissingBackup
    }

    // Decides what undo does with one ledger entry, given what's on disk/in the registry right now.
    // The rule: only put things back if they're still exactly how NVTR left them.
    internal static class UndoPlanner
    {
        public static UndoAction ForFile(TrackedChange c, bool backupExists, string? currentSha256)
        {
            if (!backupExists) return UndoAction.FailMissingBackup;
            if (currentSha256 != null && SameHash(currentSha256, c.OriginalSha256)) return UndoAction.AlreadyOriginal;

            if (c.Kind == ChangeKind.FileDeleted)
            {
                return currentSha256 == null ? UndoAction.Restore : UndoAction.SkipChangedExternally;
            }

            // A file we modified that's gone now: the driver/app removed it, putting an old copy back isn't our call.
            if (currentSha256 == null) return UndoAction.SkipChangedExternally;

            return SameHash(currentSha256, c.AfterSha256) ? UndoAction.Restore : UndoAction.SkipChangedExternally;
        }

        // currentKind == null means the value (or its whole key) isn't there.
        public static UndoAction ForRegistry(TrackedChange c, string? currentKind, string? currentData)
        {
            bool matchesPrevious = c.ValueExistedBefore
                ? SameValue(currentKind, currentData, c.PreviousValueKind, c.PreviousValueData)
                : currentKind == null;
            if (matchesPrevious) return UndoAction.AlreadyOriginal;

            return SameValue(currentKind, currentData, c.NewValueKind, c.NewValueData)
                ? UndoAction.Restore
                : UndoAction.SkipChangedExternally;
        }

        // changes.json lives where any process of the user can edit it, and undo runs elevated (TrustedInstaller
        // for DriverStore). So no field of an entry is taken on trust, IsLiveSystem included: an entry has to look
        // like something NVTR itself could have written. Returns why it's refused, or null if it's fine.
        public static string? WhyRefused(TrackedChange c, UndoTargets t) => c.Kind switch
        {
            ChangeKind.FileModified or ChangeKind.FileDeleted => WhyFileRefused(c, t),
            ChangeKind.RegistryValueSet => WhyRegistryRefused(c),
            _ => "unknown change kind"
        };

        // Apply patches everything under the pre-install folder elevated, and undo refuses system folders and
        // anything behind a reparse point. So apply has to refuse the same places, or it changes files undo
        // can't put back. Returns why the folder is refused, or null if it's fine.
        public static string? WhyPreInstallRootRefused(string path, UndoTargets targets, string dataRoot)
        {
            string full;
            try
            {
                full = Path.GetFullPath(path);
            }
            catch
            {
                return "not a valid path";
            }

            if (!IsPlainFullPath(full)) return "not a plain drive path";
            if (string.Equals(Path.GetPathRoot(full), full, StringComparison.OrdinalIgnoreCase)) return "it's a whole drive";

            string folder = full.TrimEnd('\\');

            if (targets.ProtectedRoots.Any(r => IsSameOrUnder(folder, r))) return "it's a system folder";
            if (targets.LiveRoots.Any(r => IsSameOrUnder(folder, r))) return "it's inside an installed NVIDIA folder";
            if (targets.LiveRoots.Any(r => IsSameOrUnder(r, folder))) return "it contains an installed NVIDIA folder";
            if (IsSameOrUnder(folder, dataRoot)) return "it's NVTR's own data folder";
            if (IsSameOrUnder(dataRoot, folder)) return "it contains NVTR's own data folder";

            try
            {
                if (Directory.Exists(folder) && DataPaths.IsReparsePoint(folder)) return "it's a junction or link";
            }
            catch
            {
                return "can't tell if it's a junction or link";
            }
            if (HasReparsePointOnPath(folder)) return "a folder on its path is a junction or link";

            return null;
        }

        private static bool IsSameOrUnder(string path, string root)
        {
            string p = path.TrimEnd('\\');
            string r = root.TrimEnd('\\');
            return string.Equals(p, r, StringComparison.OrdinalIgnoreCase) || IsUnder(p, r);
        }

        private static readonly string[] LiveFileNames =
        {
            "arguments.txt", "McpServerPlugin.dll", "NvAppMcpServer.exe",
            "_NvGSTPlugin.dll", "_NvTopps.dll", "_DisplayDriverRAS.dll"
        };

        private static readonly string[] EditedExtensions = { ".conf", ".json", ".nvi" };

        private static string? WhyFileRefused(TrackedChange c, UndoTargets t)
        {
            if (!IsPlainFullPath(c.TargetPath)) return "target isn't a plain full path";
            if (!IsPlainFullPath(c.BackupPath)) return "backup isn't a plain full path";
            if (!IsUnder(c.BackupPath!, t.BackupRoot)) return "backup isn't in NVTR's backup folder";

            string target = c.TargetPath!;
            string name = Path.GetFileName(target);
            bool editedType = EditedExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase) ||
                              name.Equals("arguments.txt", StringComparison.OrdinalIgnoreCase);

            if (c.IsLiveSystem)
            {
                if (!t.LiveRoots.Any(r => IsUnder(target, r))) return "target isn't in an NVIDIA folder";
                if (!editedType && !LiveFileNames.Contains(name, StringComparer.OrdinalIgnoreCase)) return "NVTR never touches this file type";
                return null;
            }

            if (t.ProtectedRoots.Any(r => IsUnder(target, r))) return "pre-install target is in a system folder";
            if (!editedType && !name.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)) return "NVTR never touches this file type";
            return null;
        }

        private const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\NVDisplay.ContainerLocalSystem";

        private static string? WhyRegistryRefused(TrackedChange c)
        {
            string subKey = (c.RegistrySubKey ?? "").Trim('\\');
            if (!subKey.Equals(ServiceKey, StringComparison.OrdinalIgnoreCase) &&
                !subKey.StartsWith(ServiceKey + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return "registry key isn't under the NVIDIA display container service";
            }

            switch (c.RegistryValueName)
            {
                case "DisableLoad" when c.NewValueData == "1":
                case "LogLevel" when c.NewValueData == "0":
                    return null;

                // The only edit NVTR makes to Parameters is the -l digit, so the old value has to turn into the
                // new one under that exact rule. Otherwise a forged entry could "restore" extra arguments.
                case "Parameters" when c.ValueExistedBefore && c.PreviousValueData != null &&
                    Regex.Replace(c.PreviousValueData, TelemetryEngine.WatchdogLogLevelPattern, TelemetryEngine.WatchdogLogLevelReplacement) == c.NewValueData:
                    return null;

                default:
                    return "registry value isn't one NVTR writes";
            }
        }

        // NVTR always records Path.GetFullPath output of a normal X:\ path, so anything relative, with .., or in
        // \\.\, \\?\ or UNC form (\\localhost\C$\Windows dodges every prefix check) didn't come from us.
        private static bool IsPlainFullPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length < 3 ||
                !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\') return false;
            try
            {
                return string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsUnder(string path, string root) =>
            path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

        // A junction anywhere above the target sends the write somewhere the path doesn't say, and the
        // LocalAppData NVIDIA folders (or an extracted driver folder) are the user's to plant one in.
        // Folders that don't exist yet are fine: undo may have to recreate them.
        internal static bool HasReparsePointOnPath(string fullPath)
        {
            // The file itself can be a symlink too, and a write would go through it.
            try
            {
                if (File.Exists(fullPath) && DataPaths.IsReparsePoint(fullPath)) return true;
            }
            catch
            {
                return true;
            }

            for (var dir = Directory.GetParent(fullPath); dir != null; dir = dir.Parent)
            {
                try
                {
                    if (Directory.Exists(dir.FullName) && DataPaths.IsReparsePoint(dir.FullName)) return true;
                }
                catch
                {
                    // Can't tell, so don't write through it.
                    return true;
                }
            }
            return false;
        }

        private static bool SameHash(string a, string? b) =>
            b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static bool SameValue(string? kind, string? data, string? expectedKind, string? expectedData) =>
            kind != null &&
            string.Equals(kind, expectedKind, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(data, expectedData, StringComparison.Ordinal);
    }
}
