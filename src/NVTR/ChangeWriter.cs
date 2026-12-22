// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace NvidiaTelemetryReducer
{
    internal sealed class ChangeWriter
    {
        private readonly string _sessionId;
        private readonly string _sessionBackup;
        private readonly LedgerStore _ledger;
        private readonly Func<Action<string, LogSeverity>, ITrustedInstallerScope> _enterTrustedInstaller;
        private readonly Func<string, bool> _isDriverStorePath;
        private readonly Func<bool> _isAdmin;
        private readonly Func<string, bool> _isLiveSystemPath;
        private readonly RegistryKey _hive;

        public ChangeWriter(
            string sessionId,
            string sessionBackup,
            LedgerStore ledger,
            Func<Action<string, LogSeverity>, ITrustedInstallerScope> enterTrustedInstaller,
            Func<string, bool> isDriverStorePath,
            Func<string, bool> isLiveSystemPath,
            Func<bool> isAdmin,
            RegistryKey hive)
        {
            _sessionId = sessionId;
            _sessionBackup = sessionBackup;
            _ledger = ledger;
            _enterTrustedInstaller = enterTrustedInstaller;
            _isDriverStorePath = isDriverStorePath;
            _isLiveSystemPath = isLiveSystemPath;
            _isAdmin = isAdmin;
            _hive = hive;
        }

        public bool LiveSystemModified { get; private set; }

        // Goes into every ledger entry.
        public string ActiveTaskId { get; set; } = "";

        public RunCounts Counts { get; private set; } = new();

        public void BeginRun()
        {
            LiveSystemModified = false;
            Counts = new RunCounts();
        }

        private string BackupFile(string filePath, byte[] original, string originalSha256)
        {
            string fullPath = Path.GetFullPath(filePath);
            string relativeHierarchy;

            if (fullPath.Length >= 3 && fullPath[1] == ':' && fullPath[2] == '\\')
            {
                char drive = char.ToUpperInvariant(fullPath[0]);
                relativeHierarchy = Path.Combine(drive.ToString(), fullPath[3..]);
            }
            else
            {
                relativeHierarchy = Regex.Replace(fullPath.TrimStart('\\'), @"[\\/:*?""<>|]", "_");
            }

            string dest = Path.Combine(_sessionBackup, "files", relativeHierarchy);
            string? destDir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            // Same file can get changed twice in one run (NvTelemetry.json is hit by #2 and #10).
            // The second change needs a backup of what #2 left, not #2's backup, or undo restores the wrong thing.
            string candidate = dest;
            for (int n = 2; File.Exists(candidate); n++)
            {
                if (string.Equals(Hashing.Sha256File(candidate), originalSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
                candidate = $"{dest}.{n}";
            }

            FileWrites.Create(candidate, original);
            return candidate;
        }

        // Just an extra copy to import by hand. Undo works from the ledger, so failing here doesn't stop anything.
        private void BackupRegistryKey(string subKeyPath, Action<string, LogSeverity> log)
        {
            string normalized = subKeyPath.TrimStart('\\');
            if (normalized.StartsWith(@"HKEY_LOCAL_MACHINE\", StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized[@"HKEY_LOCAL_MACHINE\".Length..];
            }

            using var existingKey = _hive.OpenSubKey(normalized);
            if (existingKey == null) return;

            string regDir = Path.Combine(_sessionBackup, "reg");
            Directory.CreateDirectory(regDir);
            string safeName = Regex.Replace(normalized, @"[^A-Za-z0-9_-]", "_") + ".reg";
            string dest = Path.Combine(regDir, safeName);
            if (File.Exists(dest)) return;

            var psi = new ProcessStartInfo
            {
                // Full path on purpose: a bare "reg.exe" is looked up next to our exe first (Downloads, usually),
                // and we're elevated, so a planted reg.exe there would run as admin.
                FileName = Path.Combine(Environment.SystemDirectory, "reg.exe"),
                Arguments = $"export \"{_hive.Name}\\{normalized}\" \"{dest}\" /y",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            if (proc == null || !proc.WaitForExit(5000) || proc.ExitCode != 0)
            {
                log($"[WARN] Couldn't save the extra .reg copy of HKLM\\{normalized}. Undo doesn't need it.", LogSeverity.Warning);
            }
        }

        internal static string DecodeText(byte[] bytes, out Encoding encoding)
        {
            encoding = DetectEncoding(bytes);
            int bom = encoding.GetPreamble().Length;
            string text = encoding.GetString(bytes, bom, bytes.Length - bom);

            // Not really that encoding (an old ANSI file, say): saving it back would lose the bytes that didn't fit.
            // Latin1 keeps every byte as it is, and everything we look for is plain ASCII anyway.
            if (!EncodeText(text, encoding).AsSpan().SequenceEqual(bytes))
            {
                encoding = Encoding.Latin1;
                text = encoding.GetString(bytes);
            }
            return text;
        }

        private static Encoding DetectEncoding(byte[] bytes)
        {
            if (StartsWith(bytes, [0xFF, 0xFE])) return new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
            if (StartsWith(bytes, [0xFE, 0xFF])) return new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: StartsWith(bytes, [0xEF, 0xBB, 0xBF]));
        }

        private static bool StartsWith(byte[] bytes, ReadOnlySpan<byte> bom) => bytes.AsSpan().StartsWith(bom);

        private static byte[] EncodeText(string text, Encoding encoding) =>
            [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];

        public EditResult EditTextFile(string path, Func<string, string> edit, Func<string, bool> isSet, Action<string, LogSeverity> log)
        {
            try
            {
                byte[] original = File.ReadAllBytes(path);
                string raw = DecodeText(original, out Encoding encoding);
                string updated = edit(raw);
                if (string.Equals(raw, updated, StringComparison.Ordinal))
                {
                    if (!isSet(raw)) return EditResult.NotThere;
                    Counts.AlreadySet++;
                    return EditResult.AlreadySet;
                }

                return Count(ChangeFile(ChangeKind.FileModified, path, original, EncodeText(updated, encoding), log));
            }
            catch (Exception ex) when (ex is not TrustedInstallerRevertException)
            {
                log($"[WARN] Could not process '{path}': {ex.Message}", LogSeverity.Warning);
                return Count(false);
            }
        }

        private EditResult Count(bool changed)
        {
            if (changed) Counts.Changed++;
            else Counts.Failed++;
            return changed ? EditResult.Changed : EditResult.Failed;
        }

        public bool TryDeleteFile(string path, Action<string, LogSeverity> log)
        {
            try
            {
                return Count(ChangeFile(ChangeKind.FileDeleted, path, File.ReadAllBytes(path), null, log)) == EditResult.Changed;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"[WARN] File locked or access denied: {path} ({ex.Message})", LogSeverity.Warning);
                Count(false);
                return false;
            }
        }

        // Backup, then the ledger entry, then the change. In that order a crash at any point leaves something undo
        // understands: an entry whose change never happened just counts as already original.
        // updated == null deletes the file.
        private bool ChangeFile(ChangeKind kind, string path, byte[] original, byte[]? updated, Action<string, LogSeverity> log)
        {
            var attrs = File.GetAttributes(path);
            string originalHash = Hashing.Sha256Bytes(original);
            string backupPath = BackupFile(path, original, originalHash);

            if (!SameHash(Hashing.Sha256File(path), originalHash))
            {
                log($"[WARN] '{path}' changed while NVTR was working on it, so it was left as it was.", LogSeverity.Warning);
                return false;
            }

            var entry = new TrackedChange
            {
                Kind = kind,
                IsLiveSystem = _isLiveSystemPath(path),
                TargetPath = Path.GetFullPath(path),
                BackupPath = backupPath,
                OriginalSha256 = originalHash,
                AfterSha256 = updated == null ? null : Hashing.Sha256Bytes(updated),
                OriginalAttributes = attrs
            };
            try
            {
                RecordChange(entry);
            }
            catch (Exception ex)
            {
                log($"[ERROR] Couldn't save the undo record for '{path}', so it was left as it was: {ex.Message}", LogSeverity.Error);
                return false;
            }

            bool done = false;
            try
            {
                if (_isDriverStorePath(path) && _isAdmin())
                {
                    // Only the change itself runs as TrustedInstaller. Anything we create in here
                    // (backups, the ledger) would end up owned by TI and we couldn't replace it later.
                    bool hadRights = true;
                    try
                    {
                        TrustedInstallerThread.Run(_enterTrustedInstaller, log, active =>
                        {
                            hadRights = active;
                            WriteOrDelete(path, original, updated);
                            done = true;
                        });
                    }
                    finally
                    {
                        if (!hadRights)
                        {
                            log($"[WARN] {(updated == null ? "Deleting" : "Writing")} '{path}' without TrustedInstaller rights, that may fail with Access Denied.", LogSeverity.Warning);
                        }
                    }
                }
                else
                {
                    WriteOrDelete(path, original, updated);
                    done = true;
                }
            }
            catch (Exception ex) when (!done && ex is not TrustedInstallerRevertException)
            {
                DropEntryIfUntouched(entry, log);
                throw;
            }
            finally
            {
                if (done && entry.IsLiveSystem) LiveSystemModified = true;
            }

            if (updated != null && !SameHash(Hashing.Sha256File(path), entry.AfterSha256))
            {
                log($"[ERROR] '{path}' doesn't have what NVTR just wrote, something else changed it.", LogSeverity.Error);
                return false;
            }
            return true;
        }

        private static void WriteOrDelete(string path, byte[] original, byte[]? updated)
        {
            if (updated == null) File.Delete(path);
            else FileWrites.Overwrite(path, updated, original);
        }

        private static bool SameHash(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // The change failed. If the file is still the original there's nothing to undo. If it isn't, the entry stays:
        // it says where the backup is.
        private void DropEntryIfUntouched(TrackedChange entry, Action<string, LogSeverity> log)
        {
            try
            {
                if (SameHash(Hashing.Sha256File(entry.TargetPath!), entry.OriginalSha256))
                {
                    _ledger.Discard(entry.Sequence);
                    return;
                }
                log($"[ERROR] '{entry.TargetPath}' may be half written. The original is in {entry.BackupPath}.", LogSeverity.Error);
            }
            catch (Exception ex)
            {
                // Harmless: undo looks at the file again before doing anything.
                log($"[WARN] Couldn't check '{entry.TargetPath}' after the failure: {ex.Message}", LogSeverity.Warning);
            }
        }

        private void RecordChange(TrackedChange change)
        {
            change.SessionId = _sessionId;
            change.TimestampLocal = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            change.TaskId = ActiveTaskId;
            _ledger.Append(change);
        }

        // One value that can't be written doesn't stop the others.
        public bool SetTrackedRegistryValue(string subKeyPath, string valueName, object newValue, RegistryValueKind newKind, Action<string, LogSeverity> log)
        {
            try
            {
                var result = SetRegistryValue(subKeyPath, valueName, newValue, newKind, log);
                if (result == EditResult.AlreadySet) Counts.AlreadySet++;
                else Count(result == EditResult.Changed);
                return result == EditResult.Changed;
            }
            catch (Exception ex)
            {
                log($"[ERROR] Couldn't set HKLM\\{subKeyPath}\\{valueName}: {ex.Message}", LogSeverity.Error);
                Count(false);
                return false;
            }
        }

        private EditResult SetRegistryValue(string subKeyPath, string valueName, object newValue, RegistryValueKind newKind, Action<string, LogSeverity> log)
        {
            bool keyCreated;
            bool valueExisted = false;
            RegistryValueKind prevKind = RegistryValueKind.None;
            string? prevData = null;

            using (var existingKey = _hive.OpenSubKey(subKeyPath, writable: false))
            {
                keyCreated = existingKey == null;
                object? prevObj = existingKey?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (prevObj != null)
                {
                    valueExisted = true;
                    prevKind = existingKey!.GetValueKind(valueName);
                    prevData = RegistryValues.Serialize(prevObj, prevKind);
                }
            }

            string newData = RegistryValues.Serialize(newValue, newKind);
            if (valueExisted && prevKind == newKind && string.Equals(prevData, newData, StringComparison.Ordinal))
            {
                log($"[REG] Already set: HKLM\\{subKeyPath}\\{valueName} = ({newKind}) {newData}", LogSeverity.Info);
                return EditResult.AlreadySet;
            }

            if (!keyCreated)
            {
                BackupRegistryKey(subKeyPath, log);
            }

            // Entry first, same as files. If it can't be saved this throws and the value stays as it was.
            var entry = new TrackedChange
            {
                Kind = ChangeKind.RegistryValueSet,
                IsLiveSystem = true,
                RegistrySubKey = subKeyPath,
                RegistryValueName = valueName,
                KeyCreated = keyCreated,
                ValueExistedBefore = valueExisted,
                PreviousValueKind = valueExisted ? prevKind.ToString() : null,
                PreviousValueData = prevData,
                NewValueKind = newKind.ToString(),
                NewValueData = newData
            };
            RecordChange(entry);

            try
            {
                using var writeKey = _hive.CreateSubKey(subKeyPath, writable: true);
                if (writeKey == null)
                {
                    _ledger.Discard(entry.Sequence);
                    log($"[WARN] Could not open or create HKLM\\{subKeyPath}.", LogSeverity.Warning);
                    return EditResult.Failed;
                }
                writeKey.SetValue(valueName, newValue, newKind);
            }
            catch
            {
                // If the key got made before it failed, the entry stays so undo can clean it up.
                using var now = _hive.OpenSubKey(subKeyPath);
                if (!keyCreated || now == null) _ledger.Discard(entry.Sequence);
                throw;
            }
            LiveSystemModified = true;

            using (var check = _hive.OpenSubKey(subKeyPath))
            {
                object? now = check?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (now == null || check!.GetValueKind(valueName) != newKind || RegistryValues.Serialize(now, newKind) != newData)
                {
                    log($"[ERROR] HKLM\\{subKeyPath}\\{valueName} doesn't have what NVTR just wrote, something else changed it.", LogSeverity.Error);
                    return EditResult.Failed;
                }
            }

            log($"[REG] HKLM\\{subKeyPath}\\{valueName}: {(valueExisted ? $"({prevKind}) {prevData}" : "<absent>")} -> ({newKind}) {newData}", LogSeverity.Success);
            return EditResult.Changed;
        }
    }
}
