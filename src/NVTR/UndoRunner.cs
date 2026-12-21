// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace NvidiaTelemetryReducer
{
    internal sealed class UndoRunner
    {
        private readonly LedgerStore _ledger;
        private readonly Func<Action<string, LogSeverity>, ITrustedInstallerScope> _enterTrustedInstaller;
        private readonly Func<UndoTargets> _undoTargets;
        private readonly Func<string, bool> _isDriverStorePath;
        private readonly RegistryKey _hive;

        public UndoRunner(
            LedgerStore ledger,
            Func<Action<string, LogSeverity>, ITrustedInstallerScope> enterTrustedInstaller,
            Func<UndoTargets> undoTargets,
            Func<string, bool> isDriverStorePath,
            RegistryKey hive)
        {
            _ledger = ledger;
            _enterTrustedInstaller = enterTrustedInstaller;
            _undoTargets = undoTargets;
            _isDriverStorePath = isDriverStorePath;
            _hive = hive;
        }

        public UndoSummary UndoEntries(Action<string, LogSeverity> log)
        {
            var summary = new UndoSummary();
            var pending = _ledger.Load().Changes
                .Where(c => !c.Reverted)
                .OrderByDescending(c => c.Sequence)
                .ToList();

            if (pending.Count == 0)
            {
                log("[UNDO] Nothing to undo, every tracked change is already reverted.", LogSeverity.Info);
                return summary;
            }

            log($"[UNDO] Rolling back {pending.Count} tracked change(s), newest first...", LogSeverity.Header);

            var targets = _undoTargets();
            foreach (var entry in pending)
            {
                try
                {
                    if (entry.Kind is ChangeKind.FileModified or ChangeKind.FileDeleted)
                    {
                        UndoFileEntry(entry, targets, summary, log);
                    }
                    else if (entry.Kind == ChangeKind.RegistryValueSet)
                    {
                        UndoRegistryEntry(entry, targets, summary, log);
                    }
                    else
                    {
                        summary.Failed++;
                        log($"[UNDO] [ERROR] #{entry.Sequence} is a kind of change this version doesn't know ({entry.Kind}). Left as is.", LogSeverity.Error);
                    }
                }
                catch (Exception ex) when (ex is not TrustedInstallerRevertException)
                {
                    summary.Failed++;
                    log($"[UNDO] [ERROR] #{entry.Sequence} ({entry.Kind}) failed: {ex.Message}", LogSeverity.Error);
                }
            }

            log($"[UNDO] Done. Restored: {summary.Restored}, already original: {summary.AlreadyOriginal}, " +
                $"skipped (changed since NVTR wrote them): {summary.SkippedExternal}, failed: {summary.Failed}.", LogSeverity.Header);
            return summary;
        }

        // Goes through the same steps as undo, newest first, but only looks. Something NVTR changed twice has to be
        // seen the way the newer entry's undo would leave it, so that's kept here instead of read again.
        public HistoryReport CheckEntries()
        {
            var targets = _undoTargets();
            var files = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            var values = new Dictionary<string, (string? Kind, string? Data)>(StringComparer.OrdinalIgnoreCase);
            var items = new List<HistoryItem>();

            foreach (var entry in _ledger.Load().Changes.Where(c => !c.Reverted).OrderByDescending(c => c.Sequence))
            {
                try
                {
                    items.Add(entry.Kind switch
                    {
                        ChangeKind.FileModified or ChangeKind.FileDeleted => CheckFile(entry, targets, files),
                        ChangeKind.RegistryValueSet => CheckRegistry(entry, targets, values),
                        _ => new HistoryItem(entry, HistoryState.Problem, "unknown change kind")
                    });
                }
                catch (Exception ex)
                {
                    items.Add(new HistoryItem(entry, HistoryState.Problem, ex.Message));
                }
            }
            return new HistoryReport(items);
        }

        private static HistoryItem CheckFile(TrackedChange entry, UndoTargets targets, Dictionary<string, string?> files)
        {
            string target = entry.TargetPath ?? "";
            string backup = entry.BackupPath ?? "";
            if (target.Length == 0 || backup.Length == 0) return new HistoryItem(entry, HistoryState.Problem, "the record is incomplete");

            if (!files.TryGetValue(target, out string? hash)) hash = File.Exists(target) ? Hashing.Sha256File(target) : null;

            var action = UndoPlanner.ForFile(entry, File.Exists(backup), hash, FolderExists(target));
            if (action == UndoAction.FailMissingBackup) return new HistoryItem(entry, HistoryState.Problem, "the backup is missing");
            if (action != UndoAction.Restore) return NothingToUndo(entry, action);

            string? why = UndoPlanner.WhyRefused(entry, targets) ?? UndoPlanner.WhyFinalTargetRefused(entry, targets, PathResolver.FinalPath);
            if (why == null && !string.Equals(Hashing.Sha256File(backup), entry.OriginalSha256, StringComparison.OrdinalIgnoreCase))
            {
                why = "the backup is damaged";
            }
            if (why != null) return new HistoryItem(entry, HistoryState.Problem, why);

            files[target] = entry.OriginalSha256;
            return new HistoryItem(entry, HistoryState.CanUndo);
        }

        private HistoryItem CheckRegistry(TrackedChange entry, UndoTargets targets, Dictionary<string, (string? Kind, string? Data)> values)
        {
            string subKeyPath = entry.RegistrySubKey ?? "";
            string valueName = entry.RegistryValueName ?? "";
            if (subKeyPath.Length == 0 || valueName.Length == 0) return new HistoryItem(entry, HistoryState.Problem, "the record is incomplete");

            string id = subKeyPath + "\\" + valueName;
            if (!values.TryGetValue(id, out var current)) current = ReadRegistry(subKeyPath, valueName);

            var action = UndoPlanner.ForRegistry(entry, current.Kind, current.Data);
            if (action != UndoAction.Restore) return NothingToUndo(entry, action);
            if (UndoPlanner.WhyRefused(entry, targets) is { } why) return new HistoryItem(entry, HistoryState.Problem, why);

            if (entry.ValueExistedBefore)
            {
                // Throws if the old value can't be read back, same as undo would.
                RegistryValues.Deserialize(entry.PreviousValueData!, Enum.Parse<RegistryValueKind>(entry.PreviousValueKind!, ignoreCase: true));
            }
            values[id] = entry.ValueExistedBefore ? (entry.PreviousValueKind, entry.PreviousValueData) : (null, null);
            return new HistoryItem(entry, HistoryState.CanUndo);
        }

        private static HistoryItem NothingToUndo(TrackedChange entry, UndoAction action) =>
            new(entry, action == UndoAction.AlreadyOriginal ? HistoryState.AlreadyOriginal : HistoryState.ChangedSince);

        private (string? Kind, string? Data) ReadRegistry(string subKeyPath, string valueName)
        {
            using var key = _hive.OpenSubKey(subKeyPath, writable: false);
            object? value = key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value == null) return (null, null);
            var kind = key!.GetValueKind(valueName);
            return (kind.ToString(), RegistryValues.Serialize(value, kind));
        }

        private void UndoFileEntry(TrackedChange entry, UndoTargets targets, UndoSummary summary, Action<string, LogSeverity> log)
        {
            string target = entry.TargetPath ?? "";
            string backup = entry.BackupPath ?? "";
            if (target.Length == 0 || backup.Length == 0)
            {
                summary.Failed++;
                log($"[UNDO] [ERROR] #{entry.Sequence} has no target or backup path in the ledger.", LogSeverity.Error);
                return;
            }

            string? currentHash = File.Exists(target) ? Hashing.Sha256File(target) : null;
            switch (UndoPlanner.ForFile(entry, File.Exists(backup), currentHash, FolderExists(target)))
            {
                case UndoAction.FailMissingBackup:
                    summary.Failed++;
                    log($"[UNDO] [ERROR] #{entry.Sequence} can't restore '{target}': backup file is missing ({backup}).", LogSeverity.Error);
                    return;

                case UndoAction.AlreadyOriginal:
                    _ledger.MarkReverted(entry.Sequence, "Already matched original hash.");
                    summary.AlreadyOriginal++;
                    log($"[UNDO] #{entry.Sequence} already original: {target}", LogSeverity.Info);
                    return;

                case UndoAction.SkipChangedExternally:
                    summary.SkippedExternal++;
                    log(!FolderExists(target)
                        ? $"[UNDO] [WARN] #{entry.Sequence} skipped: the folder of '{target}' is gone (driver or app uninstalled)."
                        : currentHash == null
                        ? $"[UNDO] [WARN] #{entry.Sequence} skipped: '{target}' no longer exists (driver/app removed or updated it)."
                        : $"[UNDO] [WARN] #{entry.Sequence} skipped: '{target}' changed since NVTR wrote it (new driver or edited by hand).",
                        LogSeverity.Warning);
                    return;
            }

            // Only checked here, right before writing: an old entry for a driver package that's gone is a normal
            // skip above, not a forged ledger.
            if (RefuseIfUntrusted(entry, targets, summary, log)) return;

            // Links on the way are fine (OneDrive, a junction to another drive); where the write really lands is what counts.
            string? whyFinal = UndoPlanner.WhyFinalTargetRefused(entry, targets, PathResolver.FinalPath);
            if (whyFinal != null)
            {
                summary.Failed++;
                log($"[UNDO] [ERROR] #{entry.Sequence} refused: {whyFinal} ('{target}'). Left as is.", LogSeverity.Error);
                return;
            }

            // Read the backup once and check those bytes, then write the same bytes: it can't be swapped in between,
            // and nothing wrong ever reaches the target (or TrustedInstaller) in the first place.
            byte[] backupBytes = File.ReadAllBytes(backup);
            if (!string.Equals(Hashing.Sha256Bytes(backupBytes), entry.OriginalSha256, StringComparison.OrdinalIgnoreCase))
            {
                summary.Failed++;
                log($"[UNDO] [ERROR] #{entry.Sequence} backup doesn't match what NVTR saved, left as is: '{target}' ({backup}).", LogSeverity.Error);
                return;
            }

            if (_isDriverStorePath(target))
            {
                bool hadRights = false;
                TrustedInstallerThread.Run(_enterTrustedInstaller, log, active =>
                {
                    hadRights = active;
                    if (active) RestoreFromBackup(entry, target, backupBytes);
                });
                if (!hadRights)
                {
                    summary.Failed++;
                    log($"[UNDO] [ERROR] #{entry.Sequence} not restored: couldn't get TrustedInstaller rights for '{target}'.", LogSeverity.Error);
                    return;
                }
            }
            else
            {
                RestoreFromBackup(entry, target, backupBytes);
            }

            // Ledger write and the re-hash stay outside the TI scope, same as apply.
            string restoredHash = Hashing.Sha256File(target);
            if (!string.Equals(restoredHash, entry.OriginalSha256, StringComparison.OrdinalIgnoreCase))
            {
                summary.Failed++;
                log($"[UNDO] [ERROR] #{entry.Sequence} restored '{target}' but its hash doesn't match the original.", LogSeverity.Error);
                return;
            }

            _ledger.MarkReverted(entry.Sequence, "Restored from backup.");
            summary.Restored++;
            if (entry.IsLiveSystem) summary.LiveSystemModified = true;
            log($"[UNDO] #{entry.Sequence} restored '{target}' (session {entry.SessionId}).", LogSeverity.Success);
        }

        private static bool FolderExists(string target) => Directory.Exists(Path.GetDirectoryName(target));

        private static bool RefuseIfUntrusted(TrackedChange entry, UndoTargets targets, UndoSummary summary, Action<string, LogSeverity> log)
        {
            string? why = UndoPlanner.WhyRefused(entry, targets);
            if (why == null) return false;

            summary.Failed++;
            log($"[UNDO] [ERROR] #{entry.Sequence} refused: {why}. NVTR wouldn't have written this, " +
                "so changes.json may have been edited by something else. Left as is.", LogSeverity.Error);
            return true;
        }

        private static void RestoreFromBackup(TrackedChange entry, string target, byte[] backupBytes)
        {
            if (File.Exists(target))
            {
                var attrs = File.GetAttributes(target);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                {
                    File.SetAttributes(target, attrs & ~FileAttributes.ReadOnly);
                }
                FileWrites.Overwrite(target, backupBytes, File.ReadAllBytes(target));
            }
            else
            {
                FileWrites.Create(target, backupBytes);
            }

            if (entry.OriginalAttributes.HasValue)
            {
                try { File.SetAttributes(target, entry.OriginalAttributes.Value); } catch { }
            }
        }

        private void UndoRegistryEntry(TrackedChange entry, UndoTargets targets, UndoSummary summary, Action<string, LogSeverity> log)
        {
            string subKeyPath = entry.RegistrySubKey ?? "";
            string valueName = entry.RegistryValueName ?? "";
            if (subKeyPath.Length == 0 || valueName.Length == 0)
            {
                summary.Failed++;
                log($"[UNDO] [ERROR] #{entry.Sequence} registry record is incomplete.", LogSeverity.Error);
                return;
            }

            var (currentKind, currentData) = ReadRegistry(subKeyPath, valueName);
            string where = $@"HKLM\{subKeyPath}\{valueName}";
            switch (UndoPlanner.ForRegistry(entry, currentKind, currentData))
            {
                case UndoAction.AlreadyOriginal:
                    if (entry.KeyCreated && UndoPlanner.WhyRefused(entry, targets) == null) TryDeleteEmptySubKey(subKeyPath, log);
                    _ledger.MarkReverted(entry.Sequence, "Already matched original registry state.");
                    summary.AlreadyOriginal++;
                    log($"[UNDO] #{entry.Sequence} already original: {where}", LogSeverity.Info);
                    return;

                case UndoAction.SkipChangedExternally:
                    summary.SkippedExternal++;
                    log($"[UNDO] [WARN] #{entry.Sequence} skipped: {where} changed since NVTR wrote it " +
                        $"(now {currentKind ?? "<absent>"}:{currentData}, NVTR wrote {entry.NewValueKind}:{entry.NewValueData}).", LogSeverity.Warning);
                    return;
            }

            if (RefuseIfUntrusted(entry, targets, summary, log)) return;

            using (var key = _hive.OpenSubKey(subKeyPath, writable: true))
            {
                if (key == null)
                {
                    summary.Failed++;
                    log($"[UNDO] [ERROR] #{entry.Sequence} couldn't open HKLM\\{subKeyPath} for writing.", LogSeverity.Error);
                    return;
                }

                if (entry.ValueExistedBefore)
                {
                    var prevKind = Enum.Parse<RegistryValueKind>(entry.PreviousValueKind!, ignoreCase: true);
                    key.SetValue(valueName, RegistryValues.Deserialize(entry.PreviousValueData!, prevKind), prevKind);
                }
                else
                {
                    key.DeleteValue(valueName, throwOnMissingValue: false);
                }
            }

            if (entry.KeyCreated) TryDeleteEmptySubKey(subKeyPath, log);
            _ledger.MarkReverted(entry.Sequence, entry.ValueExistedBefore
                ? $"Restored {entry.PreviousValueKind}={entry.PreviousValueData}"
                : "Deleted value NVTR added.");
            summary.Restored++;
            summary.LiveSystemModified = true;
            log(entry.ValueExistedBefore
                ? $"[UNDO] #{entry.Sequence} restored {where} -> ({entry.PreviousValueKind}) {entry.PreviousValueData}"
                : $"[UNDO] #{entry.Sequence} removed {where} (NVTR added it).", LogSeverity.Success);
        }

        private void TryDeleteEmptySubKey(string subKeyPath, Action<string, LogSeverity> log)
        {
            foreach (string key in PluginRegistry.EmptyKeysToRemove(subKeyPath))
            {
                try
                {
                    using (var check = _hive.OpenSubKey(key))
                    {
                        if (check == null || check.ValueCount > 0 || check.SubKeyCount > 0) return;
                    }
                    _hive.DeleteSubKey(key, throwOnMissingSubKey: false);
                    log($"[UNDO] Removed empty key NVTR created: HKLM\\{key}", LogSeverity.Info);
                }
                catch (Exception ex)
                {
                    log($"[UNDO] [WARN] Couldn't remove empty key HKLM\\{key}: {ex.Message}", LogSeverity.Warning);
                    return;
                }
            }
        }
    }
}
