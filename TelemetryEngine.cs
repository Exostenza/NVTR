// Developer: Exostenza | Technical information supplied by: m_h_w
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace NvidiaTelemetryReducer
{
    internal static class AppInfo
    {
        public const string AppName = "NVIDIA App & Driver Telemetry Reducer";
        public const string Version = "1.1.0";
        public const string Developer = "Exostenza";
        public const string InfoCredit = "m_h_w";
        public const string SourceUrl = "https://old.reddit.com/r/nvidia/comments/1ya4riv/game_ready_studio_driver_62147_faqdiscussion/19u49wxxko6w2/";
        public const string Guru3dUrl = "https://forums.guru3d.com/threads/nvidia-telemetry-logging-reducer.462827/";
    }

    internal enum TargetScope
    {
        AfterInstallOnly,
        PreInstallOnly,
        Both
    }

    internal enum PluginCleanupMode
    {
        DisableLoadOnly,
        DeleteDllsOnly,
        Both
    }

    internal enum LogSeverity
    {
        Info,
        Success,
        Warning,
        Error,
        Header
    }

    internal enum ChangeKind
    {
        FileModified,
        FileDeleted,
        RegistryValueSet
    }

    internal sealed class TaskItem
    {
        public string Id { get; init; } = "";
        public string ScopeTag { get; init; } = "";
        public string Name { get; init; } = "";
        public bool Enabled { get; set; }
        public bool RequiresAdmin { get; init; }
        public bool IsPostInstallOnly { get; init; }
        public bool IsPreInstallOnly { get; init; }
    }

    internal sealed class RunOptions
    {
        public TargetScope Scope { get; init; }
        public string PreInstallPath { get; init; } = "";
        public PluginCleanupMode PluginMode { get; init; } = PluginCleanupMode.DisableLoadOnly;
        public List<TaskItem> SelectedTasks { get; init; } = new();
    }

    internal sealed class RunSummary
    {
        public bool LiveSystemModified { get; set; }
        public int TasksExecuted { get; set; }
        public int TasksSkipped { get; set; }
        public int ChangesRecorded { get; set; }
        public int ErrorsOrWarnings { get; set; }
    }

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

    internal sealed class UndoSummary
    {
        public int Restored { get; set; }
        public int AlreadyOriginal { get; set; }
        public int SkippedExternal { get; set; }
        public int Failed { get; set; }
        public bool LiveSystemModified { get; set; }
    }

    internal sealed class TrackedChange
    {
        public long Sequence { get; set; }
        public string SessionId { get; set; } = "";
        public string TimestampLocal { get; set; } = "";
        public string TaskId { get; set; } = "";
        public ChangeKind Kind { get; set; }
        public bool IsLiveSystem { get; set; }

        // File tracking
        public string? TargetPath { get; set; }
        public string? BackupPath { get; set; }
        public string? OriginalSha256 { get; set; }
        public string? AfterSha256 { get; set; }
        public FileAttributes? OriginalAttributes { get; set; }

        // Registry tracking
        public string? RegistrySubKey { get; set; }
        public string? RegistryValueName { get; set; }
        public bool KeyCreated { get; set; }
        public bool ValueExistedBefore { get; set; }
        public string? PreviousValueKind { get; set; }
        public string? PreviousValueData { get; set; }
        public string? NewValueKind { get; set; }
        public string? NewValueData { get; set; }

        // Reversion tracking
        public bool Reverted { get; set; }
        public string? RevertedAtLocal { get; set; }
        public string? Note { get; set; }
    }

    internal sealed class ChangeLedger
    {
        public int SchemaVersion { get; set; } = 1;
        public long NextSequence { get; set; } = 1;
        public List<TrackedChange> Changes { get; set; } = new();
    }

    internal readonly record struct ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut);

    internal sealed class TelemetryEngine
    {
        public static readonly string[] NvidiaServices =
        {
            "NVDisplay.ContainerLocalSystem",
            "NvContainerLocalSystem"
        };

        private const string SystemRestoreRegSubKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
        private const string SystemRestoreFreqValueName = "SystemRestorePointCreationFrequency";

        private static readonly object IoLock = new();
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            WriteIndented = true
        };

        public string SessionId { get; } = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        public string DataRoot { get; }
        public string LogFilePath { get; }
        public string LedgerFilePath { get; }
        public string BackupRoot { get; }
        public string SessionBackup { get; }

        public List<TaskItem> Tasks { get; } = CreateDefaultTasks();

        private bool _liveSystemModified;
        private int _runChangesRecorded;
        private int _runWarningsOrErrors;
        private string _activePreInstallPath = "";
        private TargetScope _activeScope = TargetScope.AfterInstallOnly;
        private PluginCleanupMode _activePluginMode = PluginCleanupMode.DisableLoadOnly;
        private string _activeTaskId = "";

        public TelemetryEngine()
        {
            DataRoot = GetDefaultDataRoot();
            LogFilePath = Path.Combine(DataRoot, "NvidiaTelemetryReducer.log");
            LedgerFilePath = Path.Combine(DataRoot, "changes.json");
            BackupRoot = Path.Combine(DataRoot, "backups");
            SessionBackup = Path.Combine(BackupRoot, SessionId);
            EnsureStorageDirectories();
        }

        public static string GetDefaultDataRoot()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = AppContext.BaseDirectory;
            }
            return Path.Combine(localAppData, "NvidiaTelemetryReducer");
        }

        public static string GetDefaultLogFilePath() => Path.Combine(GetDefaultDataRoot(), "NvidiaTelemetryReducer.log");

        public static string GetDefaultLedgerPath() => Path.Combine(GetDefaultDataRoot(), "changes.json");

        private void EnsureStorageDirectories()
        {
            try
            {
                Directory.CreateDirectory(DataRoot);
                Directory.CreateDirectory(BackupRoot);
            }
            catch { }
        }

        public static void TryAppendCrashLog(string source, Exception ex)
        {
            string detail = FormatExceptionDetails(ex);
            TryAppendRawLogLine($"[ERROR] [UNHANDLED:{source}] {detail}");
        }

        public static void TryAppendRawLogLine(string message)
        {
            try
            {
                string root = GetDefaultDataRoot();
                Directory.CreateDirectory(root);
                string path = Path.Combine(root, "NvidiaTelemetryReducer.log");
                string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                lock (IoLock)
                {
                    File.AppendAllText(path, $"[{stamp}] {message}\r\n", new UTF8Encoding(false));
                }
            }
            catch { }
        }

        public void AppendPersistentLog(string message, LogSeverity severity)
        {
            string tag = severity switch
            {
                LogSeverity.Success => "OK",
                LogSeverity.Warning => "WARN",
                LogSeverity.Error => "ERROR",
                LogSeverity.Header => "HDR",
                _ => "INFO"
            };
            string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            string line = $"[{stamp}] [{tag}] [S:{SessionId}] {message}\r\n";
            try
            {
                lock (IoLock)
                {
                    Directory.CreateDirectory(DataRoot);
                    File.AppendAllText(LogFilePath, line, new UTF8Encoding(false));
                }
            }
            catch { }
        }

        public List<string> ReadRecentLogLines(int maxLines, out bool truncated)
        {
            truncated = false;
            try
            {
                lock (IoLock)
                {
                    if (!File.Exists(LogFilePath))
                    {
                        return new List<string>();
                    }

                    var ring = new Queue<string>(Math.Min(maxLines, 2048));
                    int total = 0;
                    foreach (string line in File.ReadLines(LogFilePath, Encoding.UTF8))
                    {
                        total++;
                        if (ring.Count == maxLines)
                        {
                            ring.Dequeue();
                        }
                        ring.Enqueue(line);
                    }
                    truncated = total > maxLines;
                    return ring.ToList();
                }
            }
            catch (Exception ex)
            {
                return new List<string> { $"[ERROR] Failed to read log file '{LogFilePath}': {FormatExceptionDetails(ex)}" };
            }
        }

        public string ReadFullLogFileText()
        {
            try
            {
                lock (IoLock)
                {
                    if (!File.Exists(LogFilePath)) return "";
                    return File.ReadAllText(LogFilePath, Encoding.UTF8);
                }
            }
            catch (Exception ex)
            {
                return $"[ERROR] Failed to read log file '{LogFilePath}': {FormatExceptionDetails(ex)}";
            }
        }

        public void LogSessionStartupDiagnostics()
        {
            AppendPersistentLog("==================================================================", LogSeverity.Header);
            AppendPersistentLog($"{AppInfo.AppName} v{AppInfo.Version}", LogSeverity.Header);
            AppendPersistentLog($"Developer: {AppInfo.Developer} | Technical information supplied by: {AppInfo.InfoCredit}", LogSeverity.Info);
            AppendPersistentLog($"Source: {AppInfo.SourceUrl}", LogSeverity.Info);
            AppendPersistentLog($"Guru3D Thread: {AppInfo.Guru3dUrl}", LogSeverity.Info);
            AppendPersistentLog($"OS: {GetWindowsVersionSummary()} | Runtime: {RuntimeInformation.FrameworkDescription} | Arch: {RuntimeInformation.ProcessArchitecture}", LogSeverity.Info);
            AppendPersistentLog($"Admin: {IsAdmin()} | DataRoot: {DataRoot} | Culture: {CultureInfo.CurrentCulture.Name}", LogSeverity.Info);
            var counts = GetChangeCounts();
            AppendPersistentLog($"Ledger status: {counts.Pending} pending undo change(s) across {counts.Sessions} session(s), {counts.Reverted} previously reverted.", LogSeverity.Info);
        }

        private static string GetWindowsVersionSummary()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                if (key != null)
                {
                    string displayVer = key.GetValue("DisplayVersion")?.ToString() ?? "";
                    string currentBuild = key.GetValue("CurrentBuild")?.ToString() ?? "";
                    string ubr = key.GetValue("UBR")?.ToString() ?? "";
                    string edition = key.GetValue("EditionID")?.ToString() ?? "";
                    return $"{RuntimeInformation.OSDescription} (Edition={edition}, DisplayVersion={displayVer}, Build={currentBuild}.{ubr})";
                }
            }
            catch { }
            return RuntimeInformation.OSDescription;
        }

        private static string FormatExceptionDetails(Exception ex)
        {
            var sb = new StringBuilder();
            sb.Append($"{ex.GetType().FullName} (HResult=0x{ex.HResult:X8}): {ex.Message}");
            if (ex.InnerException != null)
            {
                sb.Append($" | Inner: {ex.InnerException.GetType().Name} (0x{ex.InnerException.HResult:X8}): {ex.InnerException.Message}");
            }
            if (!string.IsNullOrWhiteSpace(ex.StackTrace))
            {
                string compactStack = ex.StackTrace.Replace("\r", " ").Replace("\n", " | ").Trim();
                sb.Append($" | Stack: {compactStack}");
            }
            return sb.ToString();
        }

        private ChangeLedger LoadLedgerUnlocked()
        {
            try
            {
                if (!File.Exists(LedgerFilePath))
                {
                    return new ChangeLedger();
                }

                string json = File.ReadAllText(LedgerFilePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new ChangeLedger();
                }

                return JsonSerializer.Deserialize<ChangeLedger>(json, JsonOpts) ?? new ChangeLedger();
            }
            catch (Exception ex)
            {
                AppendPersistentLog($"[WARN] Could not parse changes ledger '{LedgerFilePath}': {FormatExceptionDetails(ex)}", LogSeverity.Warning);
                return new ChangeLedger();
            }
        }

        private void SaveLedgerUnlocked(ChangeLedger ledger)
        {
            Directory.CreateDirectory(DataRoot);
            string tmpPath = LedgerFilePath + ".tmp";
            string json = JsonSerializer.Serialize(ledger, JsonOpts);
            File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
            File.Move(tmpPath, LedgerFilePath, overwrite: true);
        }

        private void RecordChange(TrackedChange change)
        {
            lock (IoLock)
            {
                var ledger = LoadLedgerUnlocked();
                change.Sequence = ledger.NextSequence++;
                change.SessionId = SessionId;
                change.TimestampLocal = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                change.TaskId = _activeTaskId;
                ledger.Changes.Add(change);
                SaveLedgerUnlocked(ledger);
            }
            _runChangesRecorded++;
        }

        public (int Pending, int Reverted, int Sessions) GetChangeCounts()
        {
            lock (IoLock)
            {
                var ledger = LoadLedgerUnlocked();
                int pending = 0;
                int reverted = 0;
                var sessions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in ledger.Changes)
                {
                    if (c.Reverted)
                    {
                        reverted++;
                    }
                    else
                    {
                        pending++;
                        sessions.Add(c.SessionId);
                    }
                }
                return (pending, reverted, sessions.Count);
            }
        }

        public static List<TaskItem> CreateDefaultTasks() => new()
        {
            new() { Id = "1",  ScopeTag = "[PRE/POST]",  Name = "CONF files: Replace \"LogLevel\": 1-6 -> 0",                                Enabled = true,  RequiresAdmin = false },
            new() { Id = "2",  ScopeTag = "[PRE/POST]",  Name = "JSON files: Insert \"logLevel\": 0 & replace \"LogLevel\": 1-6 -> 0",       Enabled = true,  RequiresAdmin = false },
            new() { Id = "3",  ScopeTag = "[PRE/POST]",  Name = "NVI files: Replace \"LogLevel\" value=\"1-6\" -> \"0\"",                    Enabled = true,  RequiresAdmin = false },
            new() { Id = "4",  ScopeTag = "[PRE/POST]",  Name = "arguments.txt: Replace -l <1-6> -> -l 0",                                   Enabled = true,  RequiresAdmin = true  },
            new() { Id = "5",  ScopeTag = "[POST-ONLY]", Name = "NVIDIA App MCP Server: Remove McpServerPlugin.dll & NvAppMcpServer.exe",    Enabled = false, RequiresAdmin = true,  IsPostInstallOnly = true },
            new() { Id = "6",  ScopeTag = "[POST-ONLY]", Name = "Driver Telemetry Plugins: DisableLoad reg / delete optional DLLs",          Enabled = false, RequiresAdmin = true,  IsPostInstallOnly = true },
            new() { Id = "7",  ScopeTag = "[PRE-ONLY]",  Name = "INF files: Patch LogLevel, missing Watchdog LogLevel & -r -l # -p",         Enabled = false, RequiresAdmin = false, IsPreInstallOnly = true  },
            new() { Id = "8",  ScopeTag = "[PRE-ONLY]",  Name = "INF inert flags: Set NvSupportNvtopps = 0 & NvSupportTelemetry = 0",        Enabled = false, RequiresAdmin = false, IsPreInstallOnly = true  },
            new() { Id = "9",  ScopeTag = "[POST-ONLY]", Name = "Post-install Registry: NvcDispCorePlugin & Watchdog LogLevel=0",            Enabled = true,  RequiresAdmin = true,  IsPostInstallOnly = true },
            new() { Id = "10", ScopeTag = "[PRE/POST]",  Name = "NvTelemetry.json: Replace prod.otel.kaizen.nvidia.com -> 0.0.0.0",          Enabled = true,  RequiresAdmin = true  }
        };

        public static bool IsAdmin()
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }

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

        public (bool Success, string Output) EnableSystemProtection(Action<string, LogSeverity> log)
        {
            if (!IsAdmin())
            {
                const string msg = "Administrator privileges are required to enable System Protection.";
                log($"[RP] {msg}", LogSeverity.Warning);
                return (false, msg);
            }

            string sysDrive = Environment.GetEnvironmentVariable("SystemDrive");
            if (string.IsNullOrWhiteSpace(sysDrive)) sysDrive = "C:";
            string driveArg = sysDrive.TrimEnd('\\') + "\\";

            log($"[RP] Enabling System Protection on {driveArg}...", LogSeverity.Info);
            string psCmd = "$ErrorActionPreference = 'Stop'; Enable-ComputerRestore -Drive $env:NVTR_SYS_DRIVE";
            var env = new Dictionary<string, string> { ["NVTR_SYS_DRIVE"] = driveArg };
            var res = RunProcessCaptured(GetWindowsPowerShellPath(), $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{psCmd}\"", 60000, env);

            string combined = CombineProcessOutput(res);
            if (!res.TimedOut && res.ExitCode == 0)
            {
                log($"[RP] System Protection enabled on {driveArg}.", LogSeverity.Success);
                return (true, combined);
            }

            log($"[RP] Failed to enable System Protection on {driveArg} (ExitCode={res.ExitCode}, TimedOut={res.TimedOut}): {combined}", LogSeverity.Error);
            return (false, combined);
        }

        public RestorePointResult CreateSystemRestorePoint(Action<string, LogSeverity> log)
        {
            string ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            string description = $"NVIDIA Telemetry Reducer {AppInfo.Version} ({ts})";

            if (!IsAdmin())
            {
                const string msg = "Administrator privileges are required to create a system restore point.";
                log($"[RP] {msg}", LogSeverity.Error);
                return new RestorePointResult { Success = false, Description = description, Timestamp = ts, Message = msg };
            }

            log($"[RP] Creating Windows System Restore Point: \"{description}\"...", LogSeverity.Header);

            bool keyExisted = false;
            bool hadPrevValue = false;
            object? prevValue = null;
            RegistryValueKind prevKind = RegistryValueKind.DWord;
            bool tempOverrideApplied = false;

            try
            {
                using (var existingKey = Registry.LocalMachine.OpenSubKey(SystemRestoreRegSubKey, writable: true))
                {
                    if (existingKey != null)
                    {
                        keyExisted = true;
                        object? val = existingKey.GetValue(SystemRestoreFreqValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                        if (val != null)
                        {
                            hadPrevValue = true;
                            prevValue = val;
                            prevKind = existingKey.GetValueKind(SystemRestoreFreqValueName);
                        }
                        existingKey.SetValue(SystemRestoreFreqValueName, 0, RegistryValueKind.DWord);
                        tempOverrideApplied = true;
                        log($"[RP] Temporarily set {SystemRestoreFreqValueName}=0 (Previous={(hadPrevValue ? prevValue : "<absent>")}).", LogSeverity.Info);
                    }
                    else
                    {
                        using var createdKey = Registry.LocalMachine.CreateSubKey(SystemRestoreRegSubKey, writable: true);
                        if (createdKey != null)
                        {
                            createdKey.SetValue(SystemRestoreFreqValueName, 0, RegistryValueKind.DWord);
                            tempOverrideApplied = true;
                            log($"[RP] Temporarily created {SystemRestoreFreqValueName}=0.", LogSeverity.Info);
                        }
                    }
                }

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

                bool disabled = Regex.IsMatch(
                    combined,
                    @"not enabled|disabled|1058|0x80042302|0x80070422|no volumes|System Protection",
                    RegexOptions.IgnoreCase);

                string errMsg = res.TimedOut
                    ? "Timed out after 180 seconds waiting for Windows to create the restore point."
                    : $"Restore point creation failed (ExitCode={res.ExitCode}).";

                log($"[RP] {errMsg} Details: {combined}", LogSeverity.Error);

                return new RestorePointResult
                {
                    Success = false,
                    ProtectionDisabled = disabled,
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
            finally
            {
                if (tempOverrideApplied)
                {
                    try
                    {
                        using var key = Registry.LocalMachine.OpenSubKey(SystemRestoreRegSubKey, writable: true);
                        if (key != null)
                        {
                            if (hadPrevValue && prevValue != null)
                            {
                                key.SetValue(SystemRestoreFreqValueName, prevValue, prevKind);
                                log($"[RP] Restored {SystemRestoreFreqValueName}={prevValue} ({prevKind}).", LogSeverity.Info);
                            }
                            else
                            {
                                key.DeleteValue(SystemRestoreFreqValueName, throwOnMissingValue: false);
                                log($"[RP] Removed temporary {SystemRestoreFreqValueName} value.", LogSeverity.Info);
                            }
                        }
                        if (!keyExisted)
                        {
                            using var check = Registry.LocalMachine.OpenSubKey(SystemRestoreRegSubKey);
                            if (check != null && check.ValueCount == 0 && check.SubKeyCount == 0)
                            {
                                check.Close();
                                Registry.LocalMachine.DeleteSubKey(SystemRestoreRegSubKey, throwOnMissingSubKey: false);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        log($"[RP] [WARN] Failed to restore {SystemRestoreFreqValueName}: {FormatExceptionDetails(ex)}", LogSeverity.Warning);
                    }
                }
            }
        }

        public UndoSummary UndoAllTrackedChanges(Action<string, LogSeverity> log)
        {
            var summary = new UndoSummary();
            List<TrackedChange> pending;
            lock (IoLock)
            {
                var ledger = LoadLedgerUnlocked();
                pending = ledger.Changes
                    .Where(c => !c.Reverted)
                    .OrderByDescending(c => c.Sequence)
                    .ToList();
            }

            if (pending.Count == 0)
            {
                log("[UNDO] No pending tracked changes found in changes.json.", LogSeverity.Info);
                return summary;
            }

            log($"[UNDO] Starting rollback of {pending.Count} tracked change(s) in reverse chronological order...", LogSeverity.Header);

            foreach (var entry in pending)
            {
                try
                {
                    if (entry.Kind is ChangeKind.FileModified or ChangeKind.FileDeleted)
                    {
                        UndoFileEntry(entry, summary, log);
                    }
                    else if (entry.Kind == ChangeKind.RegistryValueSet)
                    {
                        UndoRegistryEntry(entry, summary, log);
                    }
                }
                catch (Exception ex)
                {
                    summary.Failed++;
                    log($"[UNDO] [ERROR] Seq #{entry.Sequence} ({entry.Kind}) failed: {FormatExceptionDetails(ex)}", LogSeverity.Error);
                }
            }

            log($"[UNDO] Finished. Restored: {summary.Restored}, Already original: {summary.AlreadyOriginal}, Skipped (external change/missing target): {summary.SkippedExternal}, Failed: {summary.Failed}.", LogSeverity.Header);
            return summary;
        }

        private void MarkEntryReverted(long sequence, string note)
        {
            lock (IoLock)
            {
                var ledger = LoadLedgerUnlocked();
                var target = ledger.Changes.FirstOrDefault(c => c.Sequence == sequence);
                if (target != null)
                {
                    target.Reverted = true;
                    target.RevertedAtLocal = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                    target.Note = note;
                    SaveLedgerUnlocked(ledger);
                }
            }
        }

        private void UndoFileEntry(TrackedChange entry, UndoSummary summary, Action<string, LogSeverity> log)
        {
            string target = entry.TargetPath ?? "";
            string backup = entry.BackupPath ?? "";

            if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(backup))
            {
                summary.Failed++;
                log($"[UNDO] [ERROR] Seq #{entry.Sequence} is missing target or backup path.", LogSeverity.Error);
                return;
            }

            if (!File.Exists(backup))
            {
                summary.Failed++;
                log($"[UNDO] [ERROR] Seq #{entry.Sequence} backup file missing: '{backup}' (cannot restore '{target}').", LogSeverity.Error);
                return;
            }

            string? parentDir = Path.GetDirectoryName(target);
            if (entry.Kind == ChangeKind.FileModified && !File.Exists(target))
            {
                if (string.IsNullOrEmpty(parentDir) || !Directory.Exists(parentDir))
                {
                    summary.SkippedExternal++;
                    log($"[UNDO] [WARN] Seq #{entry.Sequence} skipped: '{target}' and its folder no longer exist (driver/app may have been removed or updated).", LogSeverity.Warning);
                    return;
                }
            }

            if (File.Exists(target))
            {
                string currentHash = ComputeFileSha256(target);
                if (!string.IsNullOrEmpty(entry.OriginalSha256) &&
                    string.Equals(currentHash, entry.OriginalSha256, StringComparison.OrdinalIgnoreCase))
                {
                    MarkEntryReverted(entry.Sequence, "Already matched original hash.");
                    summary.AlreadyOriginal++;
                    log($"[UNDO] Seq #{entry.Sequence} already original: '{target}'", LogSeverity.Info);
                    return;
                }

                if (entry.Kind == ChangeKind.FileDeleted)
                {
                    summary.SkippedExternal++;
                    log($"[UNDO] [WARN] Seq #{entry.Sequence} skipped: deleted file '{target}' now exists with different contents (possible driver/app update).", LogSeverity.Warning);
                    return;
                }

                if (!string.IsNullOrEmpty(entry.AfterSha256) &&
                    !string.Equals(currentHash, entry.AfterSha256, StringComparison.OrdinalIgnoreCase))
                {
                    summary.SkippedExternal++;
                    log($"[UNDO] [WARN] Seq #{entry.Sequence} skipped: '{target}' changed externally since session {entry.SessionId} (Current={currentHash[..12]}, ExpectedAfter={entry.AfterSha256[..12]}).", LogSeverity.Warning);
                    return;
                }

                try
                {
                    var attrs = File.GetAttributes(target);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(target, attrs & ~FileAttributes.ReadOnly);
                    }
                }
                catch { }
            }
            else if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            File.Copy(backup, target, overwrite: true);
            if (entry.OriginalAttributes.HasValue)
            {
                try { File.SetAttributes(target, entry.OriginalAttributes.Value); } catch { }
            }

            string restoredHash = ComputeFileSha256(target);
            if (!string.IsNullOrEmpty(entry.OriginalSha256) &&
                !string.Equals(restoredHash, entry.OriginalSha256, StringComparison.OrdinalIgnoreCase))
            {
                summary.Failed++;
                log($"[UNDO] [ERROR] Seq #{entry.Sequence} hash mismatch after restoring '{target}' (Got={restoredHash[..12]}, Expected={entry.OriginalSha256[..12]}).", LogSeverity.Error);
                return;
            }

            MarkEntryReverted(entry.Sequence, "Restored from backup.");
            summary.Restored++;
            if (entry.IsLiveSystem) summary.LiveSystemModified = true;
            log($"[UNDO] Seq #{entry.Sequence} restored '{target}' from session {entry.SessionId}.", LogSeverity.Success);
        }

        private void UndoRegistryEntry(TrackedChange entry, UndoSummary summary, Action<string, LogSeverity> log)
        {
            string subKeyPath = entry.RegistrySubKey ?? "";
            string valueName = entry.RegistryValueName ?? "";

            if (string.IsNullOrWhiteSpace(subKeyPath) || string.IsNullOrWhiteSpace(valueName))
            {
                summary.Failed++;
                log($"[UNDO] [ERROR] Seq #{entry.Sequence} registry record is incomplete.", LogSeverity.Error);
                return;
            }

            using var key = Registry.LocalMachine.OpenSubKey(subKeyPath, writable: true);
            if (key == null)
            {
                if (!entry.ValueExistedBefore)
                {
                    MarkEntryReverted(entry.Sequence, "Key/value already absent.");
                    summary.AlreadyOriginal++;
                    log($"[UNDO] Seq #{entry.Sequence} already absent: HKLM\\{subKeyPath}\\{valueName}", LogSeverity.Info);
                }
                else
                {
                    summary.SkippedExternal++;
                    log($"[UNDO] [WARN] Seq #{entry.Sequence} skipped: HKLM\\{subKeyPath} no longer exists.", LogSeverity.Warning);
                }
                return;
            }

            object? currentVal = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            bool currentExists = currentVal != null;
            string? currentKind = currentExists ? key.GetValueKind(valueName).ToString() : null;
            string? currentData = currentExists ? SerializeRegistryValue(currentVal!, key.GetValueKind(valueName)) : null;

            bool matchesPrev =
                (!entry.ValueExistedBefore && !currentExists) ||
                (entry.ValueExistedBefore && currentExists &&
                 string.Equals(currentKind, entry.PreviousValueKind, StringComparison.OrdinalIgnoreCase) &&
                 string.Equals(currentData, entry.PreviousValueData, StringComparison.Ordinal));

            if (matchesPrev)
            {
                key.Close();
                if (entry.KeyCreated)
                {
                    TryDeleteEmptySubKey(subKeyPath, log);
                }
                MarkEntryReverted(entry.Sequence, "Already matched original registry state.");
                summary.AlreadyOriginal++;
                log($"[UNDO] Seq #{entry.Sequence} already original: HKLM\\{subKeyPath}\\{valueName}", LogSeverity.Info);
                return;
            }

            bool matchesNew =
                currentExists &&
                string.Equals(currentKind, entry.NewValueKind, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(currentData, entry.NewValueData, StringComparison.Ordinal);

            if (!matchesNew)
            {
                summary.SkippedExternal++;
                log($"[UNDO] [WARN] Seq #{entry.Sequence} skipped: HKLM\\{subKeyPath}\\{valueName} changed externally (Current={currentKind}:{currentData}, Expected={entry.NewValueKind}:{entry.NewValueData}).", LogSeverity.Warning);
                return;
            }

            if (!entry.ValueExistedBefore)
            {
                key.DeleteValue(valueName, throwOnMissingValue: false);
                key.Close();
                if (entry.KeyCreated)
                {
                    TryDeleteEmptySubKey(subKeyPath, log);
                }
                MarkEntryReverted(entry.Sequence, "Deleted added registry value.");
                summary.Restored++;
                summary.LiveSystemModified = true;
                log($"[UNDO] Seq #{entry.Sequence} deleted HKLM\\{subKeyPath}\\{valueName}.", LogSeverity.Success);
            }
            else
            {
                var prevKind = Enum.Parse<RegistryValueKind>(entry.PreviousValueKind!, ignoreCase: true);
                object restoredObj = DeserializeRegistryValue(entry.PreviousValueData!, prevKind);
                key.SetValue(valueName, restoredObj, prevKind);
                key.Close();
                MarkEntryReverted(entry.Sequence, $"Restored {prevKind}={entry.PreviousValueData}");
                summary.Restored++;
                summary.LiveSystemModified = true;
                log($"[UNDO] Seq #{entry.Sequence} restored HKLM\\{subKeyPath}\\{valueName} -> ({prevKind}) {entry.PreviousValueData}.", LogSeverity.Success);
            }
        }

        private static void TryDeleteEmptySubKey(string subKeyPath, Action<string, LogSeverity> log)
        {
            try
            {
                using var check = Registry.LocalMachine.OpenSubKey(subKeyPath);
                if (check != null && check.ValueCount == 0 && check.SubKeyCount == 0)
                {
                    check.Close();
                    Registry.LocalMachine.DeleteSubKey(subKeyPath, throwOnMissingSubKey: false);
                    log($"[UNDO] Removed empty created key HKLM\\{subKeyPath}.", LogSeverity.Info);
                }
            }
            catch (Exception ex)
            {
                log($"[UNDO] [WARN] Could not remove empty key HKLM\\{subKeyPath}: {FormatExceptionDetails(ex)}", LogSeverity.Warning);
            }
        }

        private static string SerializeRegistryValue(object value, RegistryValueKind kind) => kind switch
        {
            RegistryValueKind.DWord => Convert.ToInt32(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            RegistryValueKind.QWord => Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            RegistryValueKind.MultiString => JsonSerializer.Serialize(value as string[] ?? Array.Empty<string>()),
            RegistryValueKind.Binary => Convert.ToBase64String(value as byte[] ?? Array.Empty<byte>()),
            _ => value.ToString() ?? ""
        };

        private static object DeserializeRegistryValue(string serialized, RegistryValueKind kind) => kind switch
        {
            RegistryValueKind.DWord => int.Parse(serialized, CultureInfo.InvariantCulture),
            RegistryValueKind.QWord => long.Parse(serialized, CultureInfo.InvariantCulture),
            RegistryValueKind.MultiString => JsonSerializer.Deserialize<string[]>(serialized) ?? Array.Empty<string>(),
            RegistryValueKind.Binary => Convert.FromBase64String(serialized),
            _ => serialized
        };

        private static string ComputeFileSha256(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            return Convert.ToHexString(SHA256.HashData(bytes));
        }

        public static List<string> GetAfterInstallRoots()
        {
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            string[] staticDirs =
            {
                Path.Combine(programData, "NVIDIA Corporation"),
                Path.Combine(programData, "NVIDIA"),
                Path.Combine(localAppData, "NVIDIA Corporation"),
                Path.Combine(localAppData, "NVIDIA"),
                Path.Combine(programFilesX86, "NVIDIA Corporation"),
                Path.Combine(programFiles, "NVIDIA Corporation")
            };

            foreach (string dir in staticDirs)
            {
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                {
                    roots.Add(Path.GetFullPath(dir));
                }
            }

            string driverStore = Path.Combine(windowsDir, @"System32\DriverStore\FileRepository");
            if (Directory.Exists(driverStore))
            {
                try
                {
                    var catSearchOpts = new EnumerationOptions
                    {
                        RecurseSubdirectories = false,
                        IgnoreInaccessible = true,
                        MatchCasing = MatchCasing.CaseInsensitive
                    };

                    foreach (string pkgDir in Directory.EnumerateDirectories(driverStore))
                    {
                        try
                        {
                            if (Directory.EnumerateFiles(pkgDir, "nv_disp.cat", catSearchOpts).Any())
                            {
                                roots.Add(Path.GetFullPath(pkgDir));
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }

            return roots.ToList();
        }

        public static List<string> GetPreInstallDisplayDriverDirs(string preInstallPath)
        {
            var dirs = new List<string>();
            if (string.IsNullOrWhiteSpace(preInstallPath) || !Directory.Exists(preInstallPath))
            {
                return dirs;
            }

            string fullPre = Path.GetFullPath(preInstallPath);
            if (Path.GetFileName(fullPre.TrimEnd('\\')).Equals("Display.Driver", StringComparison.OrdinalIgnoreCase))
            {
                dirs.Add(fullPre);
                return dirs;
            }

            try
            {
                foreach (string sub in Directory.EnumerateDirectories(fullPre, "Display.Driver", SearchOption.AllDirectories))
                {
                    dirs.Add(sub);
                }
            }
            catch { }

            return dirs;
        }

        public static string GetServiceStatus(string serviceName)
        {
            var res = RunProcessCaptured("sc.exe", $"query \"{serviceName}\"", 5000);
            if (!res.StdOut.Contains("SERVICE_NAME:", StringComparison.OrdinalIgnoreCase))
            {
                return "Not Installed";
            }

            var match = Regex.Match(res.StdOut, @"STATE\s*:\s*\d+\s+(\S+)");
            return match.Success ? match.Groups[1].Value : "UNKNOWN";
        }

        public void RestartNvidiaServices(Action<string, LogSeverity> log)
        {
            if (!IsAdmin())
            {
                log("[SVC] Administrator privileges are required to restart Windows services.", LogSeverity.Warning);
                return;
            }

            foreach (string svc in NvidiaServices)
            {
                string current = GetServiceStatus(svc);
                if (current == "Not Installed")
                {
                    log($"[SVC] {svc} is not installed on this system; skipping.", LogSeverity.Info);
                    continue;
                }

                log($"[SVC] Stopping {svc} (current state: {current})...", LogSeverity.Info);
                var stopRes = RunProcessCaptured("sc.exe", $"stop \"{svc}\"", 10000);
                if (stopRes.ExitCode != 0 && !stopRes.StdOut.Contains("NOT_ACTIVE", StringComparison.OrdinalIgnoreCase))
                {
                    log($"[SVC] Stop output for {svc} (ExitCode={stopRes.ExitCode}): {CombineProcessOutput(stopRes)}", LogSeverity.Warning);
                }

                for (int i = 0; i < 15; i++)
                {
                    var qRes = RunProcessCaptured("sc.exe", $"query \"{svc}\"", 5000);
                    if (qRes.StdOut.Contains("STOPPED", StringComparison.OrdinalIgnoreCase)) break;
                    Thread.Sleep(500);
                }

                log($"[SVC] Starting {svc}...", LogSeverity.Info);
                var startRes = RunProcessCaptured("sc.exe", $"start \"{svc}\"", 10000);
                if (startRes.StdOut.Contains("START_PENDING", StringComparison.OrdinalIgnoreCase) ||
                    startRes.StdOut.Contains("RUNNING", StringComparison.OrdinalIgnoreCase))
                {
                    log($"[SVC] {svc} restarted successfully.", LogSeverity.Success);
                }
                else
                {
                    log($"[SVC] Check status of {svc} (ExitCode={startRes.ExitCode}): {CombineProcessOutput(startRes)} (a full reboot may be required).", LogSeverity.Warning);
                }
            }
        }

        public RunSummary Execute(RunOptions options, Action<string, LogSeverity> log)
        {
            _liveSystemModified = false;
            _runChangesRecorded = 0;
            _runWarningsOrErrors = 0;
            _activePreInstallPath = options.PreInstallPath;
            _activeScope = options.Scope;
            _activePluginMode = options.PluginMode;

            Action<string, LogSeverity> trackedLog = (msg, sev) =>
            {
                if (sev is LogSeverity.Warning or LogSeverity.Error)
                {
                    _runWarningsOrErrors++;
                }
                log(msg, sev);
            };

            var summary = new RunSummary();
            var roots = GetActiveRoots();

            trackedLog($"Run started (Scope: {options.Scope}, PluginMode: {options.PluginMode}, PreInstallPath: '{options.PreInstallPath}')", LogSeverity.Header);
            trackedLog($"Target roots ({roots.Count}): {string.Join(" | ", roots)}", LogSeverity.Info);
            trackedLog($"Session backup directory: {SessionBackup}", LogSeverity.Info);
            trackedLog($"Enabled tasks: {string.Join(", ", options.SelectedTasks.Select(t => "#" + t.Id))}", LogSeverity.Info);

            foreach (var t in options.SelectedTasks)
            {
                _activeTaskId = t.Id;
                trackedLog($"--- Running #{t.Id}: {t.Name} ---", LogSeverity.Header);
                try
                {
                    switch (t.Id)
                    {
                        case "1":  RunTask1Conf(roots, trackedLog); summary.TasksExecuted++; break;
                        case "2":  RunTask2Json(roots, trackedLog); summary.TasksExecuted++; break;
                        case "3":  RunTask3Nvi(roots, trackedLog); summary.TasksExecuted++; break;
                        case "4":  RunTask4ArgumentsTxt(roots, trackedLog); summary.TasksExecuted++; break;
                        case "5":  if (RunTask5McpServer(trackedLog)) summary.TasksExecuted++; else summary.TasksSkipped++; break;
                        case "6":  if (RunTask6DriverTelemetryPlugins(trackedLog)) summary.TasksExecuted++; else summary.TasksSkipped++; break;
                        case "7":  if (RunTask7InfPatch(trackedLog)) summary.TasksExecuted++; else summary.TasksSkipped++; break;
                        case "8":  if (RunTask8InfInertFlags(trackedLog)) summary.TasksExecuted++; else summary.TasksSkipped++; break;
                        case "9":  if (RunTask9PostInstallRegistry(trackedLog)) summary.TasksExecuted++; else summary.TasksSkipped++; break;
                        case "10": RunTask10TelemetryEndpoint(roots, trackedLog); summary.TasksExecuted++; break;
                    }
                }
                catch (Exception ex)
                {
                    trackedLog($"[ERROR] Task #{t.Id} threw an unhandled exception: {FormatExceptionDetails(ex)}", LogSeverity.Error);
                    summary.TasksSkipped++;
                }
            }

            _activeTaskId = "";
            summary.LiveSystemModified = _liveSystemModified;
            summary.ChangesRecorded = _runChangesRecorded;
            summary.ErrorsOrWarnings = _runWarningsOrErrors;
            trackedLog($"Completed. Tasks run: {summary.TasksExecuted}, skipped: {summary.TasksSkipped}, tracked changes added: {summary.ChangesRecorded}, warnings/errors: {summary.ErrorsOrWarnings}.", LogSeverity.Header);
            return summary;
        }

        private List<string> GetActiveRoots()
        {
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (_activeScope is TargetScope.PreInstallOnly or TargetScope.Both)
            {
                if (!string.IsNullOrWhiteSpace(_activePreInstallPath) && Directory.Exists(_activePreInstallPath))
                {
                    roots.Add(Path.GetFullPath(_activePreInstallPath));
                }
            }

            if (_activeScope is TargetScope.AfterInstallOnly or TargetScope.Both)
            {
                foreach (string r in GetAfterInstallRoots())
                {
                    roots.Add(r);
                }
            }

            return roots.ToList();
        }

        private bool IsPathUnderAfterInstall(string filePath)
        {
            string full = Path.GetFullPath(filePath);
            if (!string.IsNullOrWhiteSpace(_activePreInstallPath) && Directory.Exists(_activePreInstallPath))
            {
                string preFull = Path.GetFullPath(_activePreInstallPath).TrimEnd('\\') + "\\";
                if (full.StartsWith(preFull, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            return true;
        }

        private string BackupFile(string filePath)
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

            string dest = Path.Combine(SessionBackup, "files", relativeHierarchy);
            string? destDir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            if (!File.Exists(dest))
            {
                File.Copy(fullPath, dest, overwrite: false);
            }
            return dest;
        }

        private void BackupRegistryKey(string hkLmSubKey, Action<string, LogSeverity> log)
        {
            string normalized = hkLmSubKey.TrimStart('\\');
            if (normalized.StartsWith(@"HKEY_LOCAL_MACHINE\", StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized[@"HKEY_LOCAL_MACHINE\".Length..];
            }

            using var testKey = Registry.LocalMachine.OpenSubKey(normalized);
            if (testKey == null) return;

            string regDir = Path.Combine(SessionBackup, "reg");
            Directory.CreateDirectory(regDir);
            string safeName = Regex.Replace(normalized, @"[^A-Za-z0-9_-]", "_") + ".reg";
            string dest = Path.Combine(regDir, safeName);
            if (File.Exists(dest)) return;

            var res = RunProcessCaptured("reg.exe", $"export \"HKEY_LOCAL_MACHINE\\{normalized}\" \"{dest}\" /y", 8000);
            if (res.TimedOut || res.ExitCode != 0)
            {
                log($"[WARN] reg.exe export failed for HKLM\\{normalized} (ExitCode={res.ExitCode}, TimedOut={res.TimedOut}): {CombineProcessOutput(res)}", LogSeverity.Warning);
            }
        }

        private static IEnumerable<string> EnumerateFilesSafe(IEnumerable<string> roots, string searchPattern)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var opts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                MatchCasing = MatchCasing.CaseInsensitive,
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            foreach (string root in roots)
            {
                if (!Directory.Exists(root)) continue;
                IEnumerable<string> matches;
                try
                {
                    matches = Directory.EnumerateFiles(root, searchPattern, opts);
                }
                catch
                {
                    continue;
                }

                foreach (string file in matches)
                {
                    if (seen.Add(file))
                    {
                        yield return file;
                    }
                }
            }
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

            try
            {
                var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
                string decoded = strictUtf8.GetString(bytes);
                encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                return decoded;
            }
            catch (DecoderFallbackException)
            {
                encoding = Encoding.Latin1;
                return encoding.GetString(bytes);
            }
        }

        private bool UpdateTextFileIfChanged(string path, Func<string, string> transform, Action<string, LogSeverity> log, out string? errorDetail)
        {
            errorDetail = null;
            try
            {
                string raw = ReadTextPreservingEncoding(path, out Encoding detectedEncoding);
                string updated = transform(raw);
                if (!string.Equals(raw, updated, StringComparison.Ordinal))
                {
                    var origAttrs = File.GetAttributes(path);
                    string origHash = ComputeFileSha256(path);
                    string backupPath = BackupFile(path);

                    File.WriteAllText(path, updated, detectedEncoding);
                    string afterHash = ComputeFileSha256(path);
                    bool isLive = IsPathUnderAfterInstall(path);
                    if (isLive)
                    {
                        _liveSystemModified = true;
                    }

                    RecordChange(new TrackedChange
                    {
                        Kind = ChangeKind.FileModified,
                        IsLiveSystem = isLive,
                        TargetPath = Path.GetFullPath(path),
                        BackupPath = backupPath,
                        OriginalSha256 = origHash,
                        AfterSha256 = afterHash,
                        OriginalAttributes = origAttrs
                    });
                    return true;
                }
            }
            catch (Exception ex)
            {
                errorDetail = FormatExceptionDetails(ex);
                log($"[WARN] Could not process '{path}': {errorDetail}", LogSeverity.Warning);
            }
            return false;
        }

        private bool TryDeleteFileWithRetry(string path, Action<string, LogSeverity> log)
        {
            try
            {
                var origAttrs = File.GetAttributes(path);
                string origHash = ComputeFileSha256(path);
                string backupPath = BackupFile(path);

                File.Delete(path);
                bool isLive = IsPathUnderAfterInstall(path);
                if (isLive)
                {
                    _liveSystemModified = true;
                }

                RecordChange(new TrackedChange
                {
                    Kind = ChangeKind.FileDeleted,
                    IsLiveSystem = isLive,
                    TargetPath = Path.GetFullPath(path),
                    BackupPath = backupPath,
                    OriginalSha256 = origHash,
                    OriginalAttributes = origAttrs
                });
                return true;
            }
            catch (Exception ex)
            {
                log($"[WARN] Could not delete '{path}': {FormatExceptionDetails(ex)}", LogSeverity.Warning);
                return false;
            }
        }

        private bool SetTrackedRegistryValue(string subKeyPath, string valueName, object newValue, RegistryValueKind newKind, Action<string, LogSeverity> log)
        {
            using var existingKey = Registry.LocalMachine.OpenSubKey(subKeyPath, writable: false);
            bool keyCreated = existingKey == null;
            object? prevObj = null;
            bool valueExisted = false;
            RegistryValueKind prevKind = RegistryValueKind.None;

            if (existingKey != null)
            {
                prevObj = existingKey.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (prevObj != null)
                {
                    valueExisted = true;
                    prevKind = existingKey.GetValueKind(valueName);
                }
            }

            string newData = SerializeRegistryValue(newValue, newKind);
            string? prevData = valueExisted ? SerializeRegistryValue(prevObj!, prevKind) : null;

            if (valueExisted && prevKind == newKind && string.Equals(prevData, newData, StringComparison.Ordinal))
            {
                log($"[REG] Already set: HKLM\\{subKeyPath}\\{valueName} = ({newKind}) {newData}", LogSeverity.Info);
                return false;
            }

            if (!keyCreated)
            {
                BackupRegistryKey(subKeyPath, log);
            }

            using var writeKey = Registry.LocalMachine.CreateSubKey(subKeyPath, writable: true);
            if (writeKey == null)
            {
                log($"[WARN] Could not open or create HKLM\\{subKeyPath}.", LogSeverity.Warning);
                return false;
            }

            writeKey.SetValue(valueName, newValue, newKind);
            _liveSystemModified = true;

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

            proc.WaitForExit();
            return new ProcessResult(proc.ExitCode, stdout.ToString().Trim(), stderr.ToString().Trim(), false);
        }

        private static string CombineProcessOutput(ProcessResult res)
        {
            if (string.IsNullOrWhiteSpace(res.StdErr)) return res.StdOut;
            if (string.IsNullOrWhiteSpace(res.StdOut)) return res.StdErr;
            return $"STDOUT: {res.StdOut} | STDERR: {res.StdErr}";
        }

        private static (int Start, int End) FindEnclosingJsonObjectBounds(string text, int targetPos)
        {
            var stack = new Stack<int>();
            bool inString = false;
            bool escaped = false;

            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (inString)
                {
                    if (escaped)
                    {
                        escaped = false;
                    }
                    else if (ch == '\\')
                    {
                        escaped = true;
                    }
                    else if (ch == '"')
                    {
                        inString = false;
                    }
                    continue;
                }

                if (ch == '"')
                {
                    inString = true;
                }
                else if (ch == '{')
                {
                    stack.Push(i);
                }
                else if (ch == '}' && stack.Count > 0)
                {
                    int start = stack.Pop();
                    if (start <= targetPos && targetPos <= i)
                    {
                        return (start, i);
                    }
                }
            }
            return (-1, -1);
        }

        private static (int Start, int End) FindInfSectionBounds(string text, int targetPos)
        {
            var rxSection = new Regex(@"^\s*\[[^\r\n]+\]", RegexOptions.Multiline);
            int start = 0;
            int end = text.Length;
            foreach (Match m in rxSection.Matches(text))
            {
                if (m.Index <= targetPos)
                {
                    start = m.Index;
                }
                else
                {
                    end = m.Index;
                    break;
                }
            }
            return (start, end);
        }

        private void RunTask1Conf(List<string> roots, Action<string, LogSeverity> log)
        {
            int scanned = 0, changed = 0, failed = 0;
            foreach (string f in EnumerateFilesSafe(roots, "*.conf"))
            {
                scanned++;
                if (UpdateTextFileIfChanged(f, txt =>
                    Regex.Replace(txt, @"(""LogLevel""\s*:\s*)[1-6]\b", "${1}0"), log, out string? err))
                {
                    changed++;
                    log($"[CONF] Updated: {f}", LogSeverity.Success);
                }
                else if (err != null) failed++;
            }
            log($"Summary: {changed} updated, {scanned} scanned, {failed} failed (.CONF).", LogSeverity.Info);
        }

        private void RunTask2Json(List<string> roots, Action<string, LogSeverity> log)
        {
            int scanned = 0, changed = 0, failed = 0;
            var rxInsert = new Regex(
                @"^(?<indent>[ \t]*)""logSizeLimit""\s*:\s*(?<val>\d+)(?<comma>[ \t]*,)?[ \t]*(?<nl>\r?\n)",
                RegexOptions.Multiline);

            foreach (string f in EnumerateFilesSafe(roots, "*.json"))
            {
                scanned++;
                if (UpdateTextFileIfChanged(f, txt =>
                {
                    string outTxt = txt;
                    if (outTxt.Contains("\"logSizeLimit\"", StringComparison.Ordinal))
                    {
                        outTxt = rxInsert.Replace(outTxt, m =>
                        {
                            string indent = m.Groups["indent"].Value;
                            string val = m.Groups["val"].Value;
                            bool hadComma = m.Groups["comma"].Success;
                            string nl = m.Groups["nl"].Value;

                            var (objStart, objEnd) = FindEnclosingJsonObjectBounds(outTxt, m.Index);
                            if (objStart >= 0 && objEnd > objStart)
                            {
                                string objBody = outTxt.Substring(objStart, objEnd - objStart + 1);
                                if (Regex.IsMatch(objBody, @"""logLevel""\s*:", RegexOptions.IgnoreCase))
                                {
                                    return m.Value;
                                }
                            }

                            string newLogLevelComma = hadComma ? "," : "";
                            return $"{indent}\"logSizeLimit\": {val},{nl}{indent}\"logLevel\": 0{newLogLevelComma}{nl}";
                        });
                    }

                    outTxt = Regex.Replace(outTxt, @"(""(?i:logLevel)""\s*:\s*)[1-6]\b", "${1}0");
                    return outTxt;
                }, log, out string? err))
                {
                    changed++;
                    log($"[JSON] Updated: {f}", LogSeverity.Success);
                }
                else if (err != null) failed++;
            }
            log($"Summary: {changed} updated, {scanned} scanned, {failed} failed (.JSON).", LogSeverity.Info);
        }

        private void RunTask3Nvi(List<string> roots, Action<string, LogSeverity> log)
        {
            int scanned = 0, changed = 0, failed = 0;
            foreach (string f in EnumerateFilesSafe(roots, "*.nvi"))
            {
                scanned++;
                if (UpdateTextFileIfChanged(f, txt =>
                    Regex.Replace(txt, @"(""LogLevel""\s+value\s*=\s*"")[1-6]("")", "${1}0${2}"), log, out string? err))
                {
                    changed++;
                    log($"[NVI] Updated: {f}", LogSeverity.Success);
                }
                else if (err != null) failed++;
            }
            log($"Summary: {changed} updated, {scanned} scanned, {failed} failed (.NVI).", LogSeverity.Info);
        }

        private void RunTask4ArgumentsTxt(List<string> roots, Action<string, LogSeverity> log)
        {
            int scanned = 0, changed = 0, failed = 0;
            var rxArgs = new Regex(@"^([ \t]*-l[ \t]*\r?\n[ \t]*)[1-6]([ \t]*\r?)$", RegexOptions.Multiline);

            foreach (string f in EnumerateFilesSafe(roots, "arguments.txt"))
            {
                if (!f.Contains("Display.NvContainer", StringComparison.OrdinalIgnoreCase)) continue;
                scanned++;
                if (UpdateTextFileIfChanged(f, txt => rxArgs.Replace(txt, "${1}0${2}"), log, out string? err))
                {
                    changed++;
                    log($"[ARGS] Updated: {f}", LogSeverity.Success);
                }
                else if (err != null) failed++;
            }
            log($"Summary: {changed} updated, {scanned} matched arguments.txt scanned, {failed} failed.", LogSeverity.Info);
        }

        private bool RunTask5McpServer(Action<string, LogSeverity> log)
        {
            if (_activeScope == TargetScope.PreInstallOnly)
            {
                log("[SKIP] Task 5 applies post-install only.", LogSeverity.Warning);
                return false;
            }

            var postRoots = GetAfterInstallRoots();
            int matched = 0, removed = 0;

            foreach (string f in EnumerateFilesSafe(postRoots, "McpServerPlugin.dll"))
            {
                string parent = Path.GetDirectoryName(f) ?? "";
                if (!parent.EndsWith(@"\Plugins\aiuser", StringComparison.OrdinalIgnoreCase)) continue;
                matched++;
                if (TryDeleteFileWithRetry(f, log))
                {
                    removed++;
                    log($"[MCP] Removed: {f}", LogSeverity.Success);
                }
            }

            foreach (string f in EnumerateFilesSafe(postRoots, "NvAppMcpServer.exe"))
            {
                string parent = Path.GetDirectoryName(f) ?? "";
                if (!parent.EndsWith(@"\McpServer", StringComparison.OrdinalIgnoreCase)) continue;
                matched++;
                if (TryDeleteFileWithRetry(f, log))
                {
                    removed++;
                    log($"[MCP] Removed: {f}", LogSeverity.Success);
                }
            }

            log($"Summary: {removed} removed, {matched} matched MCP file(s).", LogSeverity.Info);
            return true;
        }

        private bool RunTask6DriverTelemetryPlugins(Action<string, LogSeverity> log)
        {
            if (_activeScope == TargetScope.PreInstallOnly)
            {
                log("[SKIP] Task 6 applies post-install only.", LogSeverity.Warning);
                return false;
            }

            string[] baseNames = { "_NvGSTPlugin", "_NvTopps", "_DisplayDriverRAS" };
            const string serviceBase = @"SYSTEM\CurrentControlSet\Services\NVDisplay.ContainerLocalSystem";
            string[] regRoots =
            {
                serviceBase,
                $@"{serviceBase}\Parameters\LocalSystem"
            };

            if (_activePluginMode is PluginCleanupMode.DisableLoadOnly or PluginCleanupMode.Both)
            {
                using var serviceKey = Registry.LocalMachine.OpenSubKey(serviceBase);
                if (serviceKey == null)
                {
                    log($"[WARN] Service key HKLM\\{serviceBase} not found.", LogSeverity.Warning);
                }
                else
                {
                    int regSet = 0;
                    foreach (string regRoot in regRoots)
                    {
                        using var parentKey = Registry.LocalMachine.OpenSubKey(regRoot);
                        if (parentKey == null) continue;

                        foreach (string name in baseNames)
                        {
                            string subKeyPath = $@"{regRoot}\{name}";
                            if (SetTrackedRegistryValue(subKeyPath, "DisableLoad", 1, RegistryValueKind.DWord, log))
                            {
                                regSet++;
                            }
                        }
                    }
                    log($"Summary: {regSet} DisableLoad registry value(s) changed.", LogSeverity.Info);
                }
            }

            if (_activePluginMode is PluginCleanupMode.DeleteDllsOnly or PluginCleanupMode.Both)
            {
                var postRoots = GetAfterInstallRoots();
                int matched = 0, deleted = 0;
                foreach (string name in baseNames)
                {
                    foreach (string f in EnumerateFilesSafe(postRoots, $"{name}.dll"))
                    {
                        matched++;
                        if (TryDeleteFileWithRetry(f, log))
                        {
                            deleted++;
                            log($"[DLL] Removed: {f}", LogSeverity.Success);
                        }
                    }
                }
                log($"Summary: {deleted} removed, {matched} matched optional telemetry DLL(s).", LogSeverity.Info);
            }

            return true;
        }

        private bool RunTask7InfPatch(Action<string, LogSeverity> log)
        {
            if (_activeScope == TargetScope.AfterInstallOnly || string.IsNullOrWhiteSpace(_activePreInstallPath))
            {
                log("[SKIP] Task 7 applies pre-install only. Set a Pre-Install folder first.", LogSeverity.Warning);
                return false;
            }

            var driverDirs = GetPreInstallDisplayDriverDirs(_activePreInstallPath);
            if (driverDirs.Count == 0)
            {
                log($"[WARN] No Display.Driver folder found under '{_activePreInstallPath}'.", LogSeverity.Warning);
                return false;
            }

            int scanned = 0, changed = 0, failed = 0;
            var rxLogFile = new Regex(
                @"^(?<indent>[ \t]*)HKR\s*,\s*""(?<sub>[^""]+)""\s*,\s*LogFile\s*,[^\r\n]+(?<nl>\r?\n)",
                RegexOptions.Multiline | RegexOptions.IgnoreCase);

            foreach (string inf in EnumerateFilesSafe(driverDirs, "*.inf"))
            {
                scanned++;
                if (UpdateTextFileIfChanged(inf, txt =>
                {
                    string outTxt = Regex.Replace(
                        txt,
                        @"(LogLevel\s*,\s*%REG_DWORD%\s*,\s*0x0000000)[1-6]\b",
                        "${1}0",
                        RegexOptions.IgnoreCase);

                    outTxt = Regex.Replace(outTxt, @"(-r\s+-l\s+)[1-6](\s+-p)", "${1}0${2}");

                    outTxt = rxLogFile.Replace(outTxt, m =>
                    {
                        string indent = m.Groups["indent"].Value;
                        string line = m.Value.TrimEnd('\r', '\n');
                        string subk = m.Groups["sub"].Value;
                        string nl = m.Groups["nl"].Value;

                        var (secStart, secEnd) = FindInfSectionBounds(outTxt, m.Index);
                        string sectionBody = outTxt.Substring(secStart, secEnd - secStart);
                        string subPattern = $@"^\s*HKR\s*,\s*""{Regex.Escape(subk)}""\s*,\s*LogLevel\b";

                        if (Regex.IsMatch(sectionBody, subPattern, RegexOptions.Multiline | RegexOptions.IgnoreCase))
                        {
                            return m.Value;
                        }

                        return $"{line}{nl}{indent}HKR,\"{subk}\",LogLevel,%REG_DWORD%,0x00000000{nl}";
                    });

                    return outTxt;
                }, log, out string? err))
                {
                    changed++;
                    log($"[INF] Updated: {inf}", LogSeverity.Success);
                }
                else if (err != null) failed++;
            }

            log($"Summary: {changed} updated, {scanned} scanned, {failed} failed (.INF). NOTE: NV_DISP.CAT must be re-signed for signed driver loading.", LogSeverity.Warning);
            return true;
        }

        private bool RunTask8InfInertFlags(Action<string, LogSeverity> log)
        {
            if (_activeScope == TargetScope.AfterInstallOnly || string.IsNullOrWhiteSpace(_activePreInstallPath))
            {
                log("[SKIP] Task 8 applies pre-install only. Set a Pre-Install folder first.", LogSeverity.Warning);
                return false;
            }

            var driverDirs = GetPreInstallDisplayDriverDirs(_activePreInstallPath);
            if (driverDirs.Count == 0)
            {
                log($"[WARN] No Display.Driver folder found under '{_activePreInstallPath}'.", LogSeverity.Warning);
                return false;
            }

            int scanned = 0, changed = 0, failed = 0;
            foreach (string inf in EnumerateFilesSafe(driverDirs, "*.inf"))
            {
                scanned++;
                if (UpdateTextFileIfChanged(inf, txt =>
                {
                    string outTxt = Regex.Replace(txt, @"^(\s*NvSupportNvtopps\s*=\s*)1\b", "${1}0", RegexOptions.Multiline | RegexOptions.IgnoreCase);
                    outTxt = Regex.Replace(outTxt, @"^(\s*NvSupportTelemetry\s*=\s*)1\b", "${1}0", RegexOptions.Multiline | RegexOptions.IgnoreCase);
                    return outTxt;
                }, log, out string? err))
                {
                    changed++;
                    log($"[INF-FLAG] Updated: {inf}", LogSeverity.Success);
                }
                else if (err != null) failed++;
            }

            log($"Summary: {changed} updated, {scanned} scanned, {failed} failed (.INF).", LogSeverity.Info);
            return true;
        }

        private bool RunTask9PostInstallRegistry(Action<string, LogSeverity> log)
        {
            if (_activeScope == TargetScope.PreInstallOnly)
            {
                log("[SKIP] Task 9 applies post-install only.", LogSeverity.Warning);
                return false;
            }

            const string localSystemBase = @"SYSTEM\CurrentControlSet\Services\NVDisplay.ContainerLocalSystem\Parameters\LocalSystem";
            using var baseKey = Registry.LocalMachine.OpenSubKey(localSystemBase);
            if (baseKey == null)
            {
                log($"[WARN] Registry base HKLM\\{localSystemBase} not found.", LogSeverity.Warning);
                return false;
            }

            int changed = 0;
            string[] subNames = { "NvcDispCorePlugin", "Watchdog" };
            foreach (string name in subNames)
            {
                string subKeyPath = $@"{localSystemBase}\{name}";
                if (SetTrackedRegistryValue(subKeyPath, "LogLevel", 0, RegistryValueKind.DWord, log))
                {
                    changed++;
                }
            }

            string sessionSubKey = $@"{localSystemBase}\Watchdog\Session";
            using var sessionKey = Registry.LocalMachine.OpenSubKey(sessionSubKey, writable: false);
            if (sessionKey != null)
            {
                object? paramVal = sessionKey.GetValue("Parameters", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (paramVal is string currentParams)
                {
                    var paramKind = sessionKey.GetValueKind("Parameters");
                    string updatedParams = Regex.Replace(currentParams, @"(-r\s+-l\s+)[1-6](\s+-p)", "${1}0${2}");
                    if (!string.Equals(currentParams, updatedParams, StringComparison.Ordinal))
                    {
                        if (SetTrackedRegistryValue(sessionSubKey, "Parameters", updatedParams, paramKind, log))
                        {
                            changed++;
                        }
                    }
                    else
                    {
                        log($"[REG] Watchdog\\Session Parameters already clean: {currentParams}", LogSeverity.Info);
                    }
                }
            }

            log($"Summary: {changed} post-install registry value(s) changed.", LogSeverity.Info);
            return true;
        }

        private void RunTask10TelemetryEndpoint(List<string> roots, Action<string, LogSeverity> log)
        {
            int scanned = 0, changed = 0, failed = 0;
            foreach (string f in EnumerateFilesSafe(roots, "NvTelemetry.json"))
            {
                scanned++;
                if (UpdateTextFileIfChanged(f, txt =>
                    Regex.Replace(txt, @"prod\.otel\.kaizen\.nvidia\.com", "0.0.0.0", RegexOptions.IgnoreCase), log, out string? err))
                {
                    changed++;
                    log($"[URL] Updated: {f}", LogSeverity.Success);
                }
                else if (err != null) failed++;
            }
            log($"Summary: {changed} updated, {scanned} scanned, {failed} failed (NvTelemetry.json).", LogSeverity.Info);
        }
    }
}