// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace NvidiaTelemetryReducer
{
    internal sealed class RestorePointResult
    {
        public bool Success { get; init; }
        public bool ProtectionDisabled { get; init; }
        public string Description { get; init; } = "";
        public string? SequenceNumber { get; init; }
        public string Timestamp { get; init; } = "";
        public string Message { get; init; } = "";
        public string Diagnostics { get; init; } = "";
    }

    internal readonly record struct ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut);

    internal static class RestorePoint
    {
        private const string SystemRestoreRegSubKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
        private const string SystemRestoreFreqValueName = "SystemRestorePointCreationFrequency";

        public static RestorePointResult Create(Action<string, LogSeverity> log)
        {
            string ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            string description = $"NVIDIA Telemetry Reducer {TelemetryEngine.AppVersion} ({ts})";

            if (!TelemetryEngine.IsAdmin())
            {
                const string msg = "Administrator privileges are required to create a system restore point.";
                log($"[RP] {msg}", LogSeverity.Error);
                return new RestorePointResult { Success = false, Description = description, Timestamp = ts, Message = msg };
            }

            log($"[RP] Creating Windows System Restore Point: \"{description}\"...", LogSeverity.Header);

            try
            {
                // Windows silently skips a restore point if another one was made in the last 24h.
                // Drop the limit to 0 just for this call and put it back right after.
                using var frequency = RestoreFrequencyOverride.Apply(Registry.LocalMachine, SystemRestoreRegSubKey, SystemRestoreFreqValueName, log);

                // The description goes in through an env var so nothing in it can break out of the -Command string.
                string psScript =
                    "$ErrorActionPreference = 'Stop'; " +
                    "$WarningPreference = 'Stop'; " +
                    "Checkpoint-Computer -Description $env:NVTR_RP_DESC -RestorePointType 'MODIFY_SETTINGS'; " +
                    "try { " +
                    "$rp = Get-ComputerRestorePoint | Where-Object { $_.Description -eq $env:NVTR_RP_DESC } | Sort-Object SequenceNumber -Descending | Select-Object -First 1; " +
                    "if ($null -ne $rp) { Write-Output ('NVTR_RP_SEQ=' + $rp.SequenceNumber) } " +
                    "} catch { Write-Output ('NVTR_RP_LOOKUP_WARN=' + $_.Exception.Message) }";

                var env = new Dictionary<string, string> { ["NVTR_RP_DESC"] = description };
                var res = RunProcessCaptured(
                    GetWindowsPowerShellPath(),
                    $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{psScript}\"",
                    180000,
                    env);

                string combined = CombineProcessOutput(res);

                if (!res.TimedOut && res.ExitCode == 0)
                {
                    string? seq = null;
                    var seqMatch = Regex.Match(res.StdOut, @"NVTR_RP_SEQ=(\d+)");
                    if (seqMatch.Success)
                    {
                        seq = seqMatch.Groups[1].Value;
                    }
                    var warnMatch = Regex.Match(res.StdOut, @"NVTR_RP_LOOKUP_WARN=(.+)");
                    if (warnMatch.Success)
                    {
                        log($"[RP] Restore point created, but sequence lookup warned: {warnMatch.Groups[1].Value.Trim()}", LogSeverity.Warning);
                    }

                    string okMsg = seq != null
                        ? $"Created restore point #{seq} at {ts}."
                        : $"Created restore point at {ts}.";
                    log($"[RP] {okMsg} Description: \"{description}\"", LogSeverity.Success);

                    return new RestorePointResult
                    {
                        Success = true,
                        Description = description,
                        SequenceNumber = seq,
                        Timestamp = ts,
                        Message = okMsg,
                        Diagnostics = combined
                    };
                }

                string errMsg = res.TimedOut
                    ? "Timed out after 180 seconds waiting for Windows to create the restore point."
                    : $"Restore point creation failed (ExitCode={res.ExitCode}).";

                log($"[RP] {errMsg} Details: {combined}", LogSeverity.Error);

                return new RestorePointResult
                {
                    Success = false,
                    ProtectionDisabled = LooksLikeProtectionDisabled(combined),
                    Description = description,
                    Timestamp = ts,
                    Message = errMsg,
                    Diagnostics = combined
                };
            }
            catch (Exception ex)
            {
                string detail = FormatExceptionDetails(ex);
                log($"[RP] Exception creating restore point: {detail}", LogSeverity.Error);
                return new RestorePointResult
                {
                    Success = false,
                    Description = description,
                    Timestamp = ts,
                    Message = ex.Message,
                    Diagnostics = detail
                };
            }
        }

        internal static bool LooksLikeProtectionDisabled(string output) =>
            Regex.IsMatch(
                output,
                @"not enabled|disabled|1058|0x80042302|0x80070422|no volumes|System Protection",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static void OpenSystemProtectionDialog()
        {
            string sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string exe = Path.Combine(sysDir, "SystemPropertiesProtection.exe");
            Process.Start(new ProcessStartInfo
            {
                FileName = File.Exists(exe) ? exe : "SystemPropertiesProtection.exe",
                UseShellExecute = true
            });
        }

        private static string GetWindowsPowerShellPath()
        {
            string sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string psPath = Path.Combine(sysDir, @"WindowsPowerShell\v1.0\powershell.exe");
            return File.Exists(psPath) ? psPath : "powershell.exe";
        }

        private static ProcessResult RunProcessCaptured(string fileName, string arguments, int timeoutMs, Dictionary<string, string>? envVars = null)
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            if (envVars != null)
            {
                foreach (var kv in envVars)
                {
                    psi.Environment[kv.Key] = kv.Value;
                }
            }

            using var proc = new Process { StartInfo = psi };
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var outLock = new object();

            proc.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null)
                {
                    lock (outLock) stdout.AppendLine(e.Data);
                }
            };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null)
                {
                    lock (outLock) stderr.AppendLine(e.Data);
                }
            };

            proc.Start();
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            bool exited = proc.WaitForExit(timeoutMs);
            if (!exited)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return new ProcessResult(-1, stdout.ToString().Trim(), stderr.ToString().Trim(), true);
            }

            // Second wait flushes the async stdout/stderr handlers, the timed one doesn't.
            proc.WaitForExit();
            return new ProcessResult(proc.ExitCode, stdout.ToString().Trim(), stderr.ToString().Trim(), false);
        }

        private static string CombineProcessOutput(ProcessResult res)
        {
            if (string.IsNullOrWhiteSpace(res.StdErr)) return res.StdOut;
            if (string.IsNullOrWhiteSpace(res.StdOut)) return res.StdErr;
            return $"STDOUT: {res.StdOut} | STDERR: {res.StdErr}";
        }

        private static string FormatExceptionDetails(Exception ex)
        {
            var sb = new StringBuilder();
            sb.Append(CultureInfo.InvariantCulture, $"{ex.GetType().FullName} (HResult=0x{ex.HResult:X8}): {ex.Message}");
            if (ex.InnerException != null)
            {
                sb.Append(CultureInfo.InvariantCulture, $" | Inner: {ex.InnerException.GetType().Name} (0x{ex.InnerException.HResult:X8}): {ex.InnerException.Message}");
            }
            if (!string.IsNullOrWhiteSpace(ex.StackTrace))
            {
                string compactStack = ex.StackTrace.Replace("\r", " ").Replace("\n", " | ").Trim();
                sb.Append(CultureInfo.InvariantCulture, $" | Stack: {compactStack}");
            }
            return sb.ToString();
        }
    }

    // Sets a registry value to 0 for as long as it's alive and leaves things exactly as they were on Dispose:
    // same value and kind if it existed, value gone if it didn't, key gone if we had to create it.
    internal sealed class RestoreFrequencyOverride : IDisposable
    {
        private readonly RegistryKey _root;
        private readonly string _subKey;
        private readonly string _valueName;
        private readonly Action<string, LogSeverity> _log;
        private bool _applied;
        private bool _keyExisted;
        private object? _prevValue;
        private RegistryValueKind _prevKind = RegistryValueKind.DWord;

        private RestoreFrequencyOverride(RegistryKey root, string subKey, string valueName, Action<string, LogSeverity> log)
        {
            _root = root;
            _subKey = subKey;
            _valueName = valueName;
            _log = log;
        }

        public static RestoreFrequencyOverride Apply(RegistryKey root, string subKey, string valueName, Action<string, LogSeverity> log)
        {
            var o = new RestoreFrequencyOverride(root, subKey, valueName, log);

            using (var existingKey = root.OpenSubKey(subKey, writable: true))
            {
                if (existingKey != null)
                {
                    o._keyExisted = true;
                    object? val = existingKey.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (val != null)
                    {
                        o._prevValue = val;
                        o._prevKind = existingKey.GetValueKind(valueName);
                    }
                    existingKey.SetValue(valueName, 0, RegistryValueKind.DWord);
                    o._applied = true;
                    log($"[RP] Temporarily set {valueName}=0 (Previous={o._prevValue ?? "<absent>"}).", LogSeverity.Info);
                }
                else
                {
                    using var createdKey = root.CreateSubKey(subKey, writable: true);
                    if (createdKey != null)
                    {
                        createdKey.SetValue(valueName, 0, RegistryValueKind.DWord);
                        o._applied = true;
                        log($"[RP] Temporarily created {valueName}=0.", LogSeverity.Info);
                    }
                }
            }

            return o;
        }

        public void Dispose()
        {
            if (!_applied) return;
            _applied = false;

            try
            {
                using (var key = _root.OpenSubKey(_subKey, writable: true))
                {
                    if (key != null)
                    {
                        if (_prevValue != null)
                        {
                            key.SetValue(_valueName, _prevValue, _prevKind);
                            _log($"[RP] Restored {_valueName}={_prevValue} ({_prevKind}).", LogSeverity.Info);
                        }
                        else
                        {
                            key.DeleteValue(_valueName, throwOnMissingValue: false);
                            _log($"[RP] Removed temporary {_valueName} value.", LogSeverity.Info);
                        }
                    }
                }

                if (!_keyExisted)
                {
                    using (var check = _root.OpenSubKey(_subKey))
                    {
                        if (check == null || check.ValueCount > 0 || check.SubKeyCount > 0) return;
                    }
                    _root.DeleteSubKey(_subKey, throwOnMissingSubKey: false);
                }
            }
            catch (Exception ex)
            {
                _log($"[RP] [WARN] Failed to restore {_valueName}: {ex.Message}", LogSeverity.Warning);
            }
        }
    }
}
