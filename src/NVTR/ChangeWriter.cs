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
        private readonly Func<string, bool> _isPathUnderAfterInstall;
        private readonly RegistryKey _hive;

        public ChangeWriter(
            string sessionId,
            string sessionBackup,
            LedgerStore ledger,
            Func<Action<string, LogSeverity>, ITrustedInstallerScope> enterTrustedInstaller,
            Func<string, bool> isDriverStorePath,
            Func<string, bool> isPathUnderAfterInstall,
            Func<bool> isAdmin,
            RegistryKey hive)
        {
            _sessionId = sessionId;
            _sessionBackup = sessionBackup;
            _ledger = ledger;
            _enterTrustedInstaller = enterTrustedInstaller;
            _isDriverStorePath = isDriverStorePath;
            _isPathUnderAfterInstall = isPathUnderAfterInstall;
            _isAdmin = isAdmin;
            _hive = hive;
        }

        public bool LiveSystemModified { get; private set; }

        // Goes into every ledger entry.
        public string ActiveTaskId { get; set; } = "";

        public void BeginRun() => LiveSystemModified = false;

        private string BackupFile(string filePath, string originalSha256)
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

            File.Copy(fullPath, candidate, overwrite: false);
            return candidate;
        }

        private void BackupRegistryKey(string hkLmSubKey)
        {
            string normalized = hkLmSubKey.TrimStart('\\');
            if (normalized.StartsWith(@"HKEY_LOCAL_MACHINE\", StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized[@"HKEY_LOCAL_MACHINE\".Length..];
            }

            using var testKey = _hive.OpenSubKey(normalized);
            if (testKey == null) return;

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
            proc?.WaitForExit(5000);
        }

        private static string ReadTextPreservingEncoding(string path, out Encoding encoding)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                encoding = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
                return encoding.GetString(bytes, 2, bytes.Length - 2);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                encoding = new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
                return encoding.GetString(bytes, 2, bytes.Length - 2);
            }
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
                return encoding.GetString(bytes, 3, bytes.Length - 3);
            }

            encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            return encoding.GetString(bytes);
        }

        public bool UpdateTextFileIfChanged(string path, Func<string, string> transform, Action<string, LogSeverity> log)
        {
            try
            {
                string raw = ReadTextPreservingEncoding(path, out Encoding detectedEncoding);
                string updated = transform(raw);
                if (!string.Equals(raw, updated, StringComparison.Ordinal))
                {
                    var origAttrs = File.GetAttributes(path);
                    string origHash = Hashing.Sha256File(path);
                    string backupPath = BackupFile(path, origHash);

                    bool written = false;
                    try
                    {
                        if (_isDriverStorePath(path) && _isAdmin())
                        {
                            // Only the write itself runs as TrustedInstaller. Anything we create in here
                            // (backups, the ledger) would end up owned by TI and we couldn't replace it later.
                            using (var ti = _enterTrustedInstaller(log))
                            {
                                if (!ti.IsActive)
                                {
                                    log($"[WARN] Writing '{path}' without TrustedInstaller rights may fail with Access Denied.", LogSeverity.Warning);
                                }
                                File.WriteAllText(path, updated, detectedEncoding);
                                written = true;
                            }
                        }
                        else
                        {
                            File.WriteAllText(path, updated, detectedEncoding);
                            written = true;
                        }
                    }
                    catch (TrustedInstallerRevertException) when (written)
                    {
                        // The write landed and then the revert failed: the run stops, but the change has to be tracked.
                        TryRecordFileChange(ChangeKind.FileModified, path, backupPath, origHash, origAttrs, log);
                        throw;
                    }

                    RecordFileChange(ChangeKind.FileModified, path, backupPath, origHash, origAttrs);
                    return true;
                }
            }
            catch (Exception ex) when (ex is not TrustedInstallerRevertException)
            {
                log($"[WARN] Could not process '{path}': {ex.Message}", LogSeverity.Warning);
            }
            return false;
        }

        private void RecordFileChange(ChangeKind kind, string path, string backupPath, string origHash, FileAttributes origAttrs)
        {
            bool isLive = _isPathUnderAfterInstall(path);
            if (isLive)
            {
                LiveSystemModified = true;
            }

            RecordChange(new TrackedChange
            {
                Kind = kind,
                IsLiveSystem = isLive,
                TargetPath = Path.GetFullPath(path),
                BackupPath = backupPath,
                OriginalSha256 = origHash,
                AfterSha256 = kind == ChangeKind.FileModified ? Hashing.Sha256File(path) : null,
                OriginalAttributes = origAttrs
            });
        }

        // For the path where an exception is already on its way out: a failed ledger write mustn't hide it.
        private void TryRecordFileChange(ChangeKind kind, string path, string backupPath, string origHash,
            FileAttributes origAttrs, Action<string, LogSeverity> log)
        {
            try
            {
                RecordFileChange(kind, path, backupPath, origHash, origAttrs);
            }
            catch (Exception ex)
            {
                log($"[ERROR] '{path}' was changed but the ledger entry couldn't be written: {ex.Message}", LogSeverity.Error);
            }
        }

        public bool TryDeleteFileWithRetry(string path, Action<string, LogSeverity> log)
        {
            try
            {
                var origAttrs = File.GetAttributes(path);
                string origHash = Hashing.Sha256File(path);
                string backupPath = BackupFile(path, origHash);

                bool deleted = false;
                try
                {
                    if (_isDriverStorePath(path) && _isAdmin())
                    {
                        using (var ti = _enterTrustedInstaller(log))
                        {
                            if (!ti.IsActive)
                            {
                                log($"[WARN] Deleting '{path}' without TrustedInstaller rights may fail with Access Denied.", LogSeverity.Warning);
                            }
                            File.Delete(path);
                            deleted = true;
                        }
                    }
                    else
                    {
                        File.Delete(path);
                        deleted = true;
                    }
                }
                catch (TrustedInstallerRevertException) when (deleted)
                {
                    TryRecordFileChange(ChangeKind.FileDeleted, path, backupPath, origHash, origAttrs, log);
                    throw;
                }

                RecordFileChange(ChangeKind.FileDeleted, path, backupPath, origHash, origAttrs);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"[WARN] File locked or access denied: {path} ({ex.Message})", LogSeverity.Warning);
                return false;
            }
        }

        private void RecordChange(TrackedChange change)
        {
            change.SessionId = _sessionId;
            change.TimestampLocal = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            change.TaskId = ActiveTaskId;
            _ledger.Append(change);
        }

        public bool SetTrackedRegistryValue(string subKeyPath, string valueName, object newValue, RegistryValueKind newKind, Action<string, LogSeverity> log)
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
                return false;
            }

            if (!keyCreated)
            {
                BackupRegistryKey(subKeyPath);
            }

            using (var writeKey = _hive.CreateSubKey(subKeyPath, writable: true))
            {
                if (writeKey == null)
                {
                    log($"[WARN] Could not open or create HKLM\\{subKeyPath}.", LogSeverity.Warning);
                    return false;
                }
                writeKey.SetValue(valueName, newValue, newKind);
            }
            LiveSystemModified = true;

            RecordChange(new TrackedChange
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
            });

            log($"[REG] HKLM\\{subKeyPath}\\{valueName}: {(valueExisted ? $"({prevKind}) {prevData}" : "<absent>")} -> ({newKind}) {newData}", LogSeverity.Success);
            return true;
        }
    }
}
