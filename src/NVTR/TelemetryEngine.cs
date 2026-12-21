// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace NvidiaTelemetryReducer
{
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

    internal sealed class AppSettings
    {
        public string SettingsSchemaVersion { get; set; } = "1";
        public string LastAppVersion { get; set; } = TelemetryEngine.AppVersion;
        public TargetScope Scope { get; set; } = TargetScope.AfterInstallOnly;
        public string PreInstallPath { get; set; } = "";
        public PluginCleanupMode PluginMode { get; set; } = PluginCleanupMode.DisableLoadOnly;
        // Named Keep (not Stop) so the "StopNvTopps": false that 0.0.6 saved for everyone is just ignored.
        public bool KeepNvTopps { get; set; }
        public Dictionary<string, bool> TaskEnabledStates { get; set; } = TelemetryEngine.GetDefaultTaskEnabledMap();
    }

    internal sealed class RunOptions
    {
        public TargetScope Scope { get; init; }
        public string PreInstallPath { get; init; } = "";
        public PluginCleanupMode PluginMode { get; init; } = PluginCleanupMode.DisableLoadOnly;
        public bool StopNvTopps { get; init; } = true;
        public List<TaskItem> SelectedTasks { get; init; } = new();
    }

    internal sealed class RunSummary
    {
        public bool LiveSystemModified { get; set; }
        public bool ServicesRestarted { get; set; }
        public int TasksExecuted { get; set; }
        public int TasksSkipped { get; set; }
    }

    // The thread may still be impersonating SYSTEM/TrustedInstaller. Nothing per-item should swallow this:
    // it has to unwind the whole run (Execute's finally still starts the services again).
    internal sealed class TrustedInstallerRevertException : Exception
    {
        public TrustedInstallerRevertException(string message) : base(message) { }
    }

    internal interface ITrustedInstallerScope : IDisposable
    {
        bool IsActive { get; }
    }

    /// <summary>
    /// Temporarily impersonates NT SERVICE\TrustedInstaller using a two-step
    /// Admin -> SYSTEM (winlogon.exe) -> TrustedInstaller hop so files inside
    /// C:\Windows\System32\DriverStore\FileRepository can be modified or deleted.
    /// </summary>
    internal sealed class TrustedInstallerScope : ITrustedInstallerScope
    {
        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
        private const uint TOKEN_QUERY = 0x0008;
        private const uint TOKEN_DUPLICATE = 0x0002;
        private const uint MAXIMUM_ALLOWED = 0x02000000;
        private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
        private const int SecurityImpersonation = 2;
        private const int TokenImpersonation = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID_AND_ATTRIBUTES
        {
            public LUID Luid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public LUID_AND_ATTRIBUTES Privileges;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(
            IntPtr tokenHandle,
            bool disableAllPrivileges,
            ref TOKEN_PRIVILEGES newState,
            uint bufferLength,
            IntPtr previousState,
            IntPtr returnLength);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DuplicateTokenEx(
            IntPtr existingToken,
            uint desiredAccess,
            IntPtr tokenAttributes,
            int impersonationLevel,
            int tokenType,
            out IntPtr newToken);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool ImpersonateLoggedOnUser(IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool RevertToSelf();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        private IntPtr _tiDupTokenHandle;
        // Two flags on purpose: after Step 1 the thread is already SYSTEM, even though we're not TI yet.
        // Dispose has to revert in that state too, or the thread stays SYSTEM for whatever runs next.
        private bool _revertNeeded;
        private bool _isTrustedInstaller;
        private bool _disposed;
        private Action<string, LogSeverity>? _log;

        public bool IsActive => _isTrustedInstaller;

        private TrustedInstallerScope() { }

        public static TrustedInstallerScope TryEnter(Action<string, LogSeverity> log) =>
            TryEnter(log, FindFirstProcess);

        // One winlogon per session: keep the first, dispose the rest so their handles don't wait for the GC.
        private static Process? FindFirstProcess(string name)
        {
            var all = Process.GetProcessesByName(name);
            for (int i = 1; i < all.Length; i++) all[i].Dispose();
            return all.Length > 0 ? all[0] : null;
        }

        internal static TrustedInstallerScope TryEnter(Action<string, LogSeverity> log, Func<string, Process?> findProcess)
        {
            var scope = new TrustedInstallerScope { _log = log };
            if (!TelemetryEngine.IsAdmin())
            {
                log("[TI] Administrator privileges are required to elevate to TrustedInstaller.", LogSeverity.Warning);
                return scope;
            }

            try
            {
                using (var current = Process.GetCurrentProcess())
                {
                    if (OpenProcessToken(current.Handle, TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out IntPtr procToken))
                    {
                        try { EnablePrivilegeOnToken(procToken, "SeDebugPrivilege"); }
                        finally { CloseHandle(procToken); }
                    }
                }

                EnsureTrustedInstallerServiceRunning();

                // Step 1: Hop to SYSTEM via winlogon.exe and enable SeDebugPrivilege on the SYSTEM token
                // Only DUPLICATE|QUERY on winlogon's own token: admins don't get ADJUST_PRIVILEGES on it
                // (SeDebug opens the process, not the token), so asking for more is Access Denied.
                // The privilege gets enabled on our duplicate instead, which we fully own.
                if (!TryImpersonateProcess(findProcess, "winlogon", TOKEN_DUPLICATE | TOKEN_QUERY,
                        enableDebugOnToken: true, out IntPtr sysDupToken, out string sysError))
                {
                    log($"[TI] Step 1 (SYSTEM) failed: {sysError}", LogSeverity.Warning);
                    return scope;
                }

                scope._revertNeeded = true;
                log("[TI] Step 1 succeeded (impersonating SYSTEM via winlogon).", LogSeverity.Info);

                try
                {
                    // Step 2: While running as SYSTEM with SeDebugPrivilege, duplicate TrustedInstaller with minimal rights
                    if (!TryImpersonateProcess(findProcess, "TrustedInstaller", TOKEN_DUPLICATE,
                            enableDebugOnToken: false, out IntPtr tiDupToken, out string tiError))
                    {
                        log($"[TI] Step 2 (TrustedInstaller) failed: {tiError}", LogSeverity.Warning);
                        scope.Dispose();
                        return scope;
                    }

                    scope._tiDupTokenHandle = tiDupToken;
                    scope._isTrustedInstaller = true;
                }
                finally
                {
                    CloseHandle(sysDupToken);
                }
            }
            catch (Exception ex) when (ex is not TrustedInstallerRevertException)
            {
                log($"[TI] Could not elevate to TrustedInstaller: {ex.Message}", LogSeverity.Warning);
                scope.Dispose();
            }

            return scope;
        }

        private static bool TryImpersonateProcess(
            Func<string, Process?> findProcess,
            string processName,
            uint openTokenAccess,
            bool enableDebugOnToken,
            out IntPtr dupToken,
            out string error)
        {
            dupToken = IntPtr.Zero;
            error = "";

            using var proc = findProcess(processName);
            if (proc == null)
            {
                error = $"{processName} process could not be located.";
                return false;
            }

            IntPtr procHandle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, proc.Id);
            if (procHandle == IntPtr.Zero)
            {
                procHandle = OpenProcess(PROCESS_QUERY_INFORMATION, false, proc.Id);
            }
            if (procHandle == IntPtr.Zero)
            {
                error = $"OpenProcess({processName}) failed (Win32 {Marshal.GetLastWin32Error()}).";
                return false;
            }

            IntPtr tokenHandle = IntPtr.Zero;
            bool impersonating = false;
            try
            {
                if (!OpenProcessToken(procHandle, openTokenAccess, out tokenHandle))
                {
                    error = $"OpenProcessToken({processName}) failed (Win32 {Marshal.GetLastWin32Error()}).";
                    return false;
                }

                if (!DuplicateTokenEx(
                        tokenHandle,
                        MAXIMUM_ALLOWED,
                        IntPtr.Zero,
                        SecurityImpersonation,
                        TokenImpersonation,
                        out dupToken))
                {
                    error = $"DuplicateTokenEx({processName}) failed (Win32 {Marshal.GetLastWin32Error()}).";
                    return false;
                }

                if (enableDebugOnToken)
                {
                    EnablePrivilegeOnToken(dupToken, "SeDebugPrivilege");
                }

                if (!ImpersonateLoggedOnUser(dupToken))
                {
                    error = $"ImpersonateLoggedOnUser({processName}) failed (Win32 {Marshal.GetLastWin32Error()}).";
                    return false;
                }

                impersonating = true;
                return true;
            }
            finally
            {
                // Any way out that isn't a successful impersonation (including a throw) drops the duplicated token.
                if (!impersonating && dupToken != IntPtr.Zero)
                {
                    CloseHandle(dupToken);
                    dupToken = IntPtr.Zero;
                }
                if (tokenHandle != IntPtr.Zero) CloseHandle(tokenHandle);
                CloseHandle(procHandle);
            }
        }

        private static void EnsureTrustedInstallerServiceRunning()
        {
            using var tiSvc = new ServiceController("TrustedInstaller");
            if (tiSvc.Status != ServiceControllerStatus.Running)
            {
                if (tiSvc.Status == ServiceControllerStatus.Stopped)
                {
                    tiSvc.Start();
                }
                tiSvc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
            }
        }

        private static void EnablePrivilegeOnToken(IntPtr token, string privilegeName)
        {
            if (LookupPrivilegeValue(null, privilegeName, out LUID luid))
            {
                var tp = new TOKEN_PRIVILEGES
                {
                    PrivilegeCount = 1,
                    Privileges = new LUID_AND_ATTRIBUTES
                    {
                        Luid = luid,
                        Attributes = SE_PRIVILEGE_ENABLED
                    }
                };
                AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _isTrustedInstaller = false;
            try
            {
                if (_revertNeeded)
                {
                    _revertNeeded = false;
                    if (!RevertToSelf())
                    {
                        int err = Marshal.GetLastWin32Error();
                        string msg = $"[TI] RevertToSelf failed (Win32 {err}), this thread may still be impersonating.";
                        _log?.Invoke(msg, LogSeverity.Error);
                        // Throw instead of carrying on: the run unwinds through Execute's finally and the services start again.
                        throw new TrustedInstallerRevertException(msg);
                    }
                }
            }
            finally
            {
                if (_tiDupTokenHandle != IntPtr.Zero)
                {
                    CloseHandle(_tiDupTokenHandle);
                    _tiDupTokenHandle = IntPtr.Zero;
                }
            }
        }
    }

    internal sealed class TelemetryEngine
    {
        public const string AppName = "NVTR Exostenza Edition™";
        public const string AppVersion = "v0.0.6.1";
        public const string GitHubUrl = "https://github.com/NVTR-Dev/NVTR";
        public const string Developers = "Exostenza and Brian (indep-arg)";
        public const string InfoCredit = "m_w_h";
        public const string Guru3DUrl = "https://forums.guru3d.com/threads/nvidia-telemetry-logging-reducer.462827/";
        public const string SourceCreditUrl = "https://www.reddit.com/r/nvidia/comments/1ya4riv/game_ready_studio_driver_62147_faqdiscussion/19u49wxxko6w2/";

        private const long MaxLogFileBytes = 2 * 1024 * 1024;
        private static readonly object LogLock = new();

        internal static readonly JsonSerializerOptions SettingsJsonOptions = new()
        {
            WriteIndented = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Converters = { new JsonStringEnumConverter() }
        };

        public static readonly string[] NvidiaServices =
        {
            "NVDisplay.ContainerLocalSystem",
            "NvContainerLocalSystem"
        };

        // Process name (no .exe) and what to call it in the UI. These two can keep files locked or write
        // their own settings back over ours when they close, so the guide says to close them first.
        private static readonly (string Process, string Name)[] NvidiaUiApps =
        {
            ("NVIDIA App", "NVIDIA App"),
            ("nvcplui", "NVIDIA Control Panel")
        };

        public static List<string> FindOpenNvidiaApps() => FindOpenNvidiaApps(IsProcessRunning);

        internal static List<string> FindOpenNvidiaApps(Func<string, bool> isRunning) =>
            NvidiaUiApps.Where(app => isRunning(app.Process)).Select(app => app.Name).ToList();

        public static Task<List<string>> WaitForNvidiaAppsToClose(TimeSpan timeout) =>
            WaitForNvidiaAppsToClose(IsProcessRunning, timeout, TimeSpan.FromMilliseconds(500), Task.Delay);

        // NVIDIA App needs a second or two to shut all its processes down after the window closes,
        // so give it a moment before telling the user it's still open.
        internal static async Task<List<string>> WaitForNvidiaAppsToClose(
            Func<string, bool> isRunning, TimeSpan timeout, TimeSpan interval, Func<TimeSpan, Task> delay)
        {
            var open = FindOpenNvidiaApps(isRunning);
            for (var waited = TimeSpan.Zero; open.Count > 0 && waited < timeout; waited += interval)
            {
                await delay(interval);
                open = FindOpenNvidiaApps(isRunning);
            }
            return open;
        }

        private static bool IsProcessRunning(string processName)
        {
            var procs = Process.GetProcessesByName(processName);
            foreach (var p in procs) p.Dispose();
            return procs.Length > 0;
        }

        public string SessionId { get; } = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        public string BackupRoot { get; }
        public string SessionBackup { get; }

        public List<TaskItem> Tasks { get; } = CreateDefaultTasks();

        public LedgerStore Ledger { get; }

        private bool _liveSystemModified;
        private string _activePreInstallPath = "";
        private string? _preInstallRefusal;
        private TargetScope _activeScope = TargetScope.AfterInstallOnly;
        private PluginCleanupMode _activePluginMode = PluginCleanupMode.DisableLoadOnly;
        private bool _activeStopNvTopps;
        private string _activeTaskId = "";

        // The -r -l N -p edit in Watchdog\Session Parameters (and the same line in the .INF). Undo checks forged
        // ledger entries against this exact rule, so both have to use the same one.
        internal const string WatchdogLogLevelPattern = @"(-r\s+-l\s+)[1-6](\s+-p)";
        internal const string WatchdogLogLevelReplacement = "${1}0${2}";

        private readonly Func<Action<string, LogSeverity>, ITrustedInstallerScope> _enterTrustedInstaller;
        private readonly Func<UndoTargets> _undoTargets;
        private readonly string _driverStoreRoot;
        private readonly Func<bool> _isAdmin;

        public TelemetryEngine() : this(DataPaths.BackupRoot, new LedgerStore(DataPaths.LedgerPath)) { }

        internal TelemetryEngine(
            string backupRoot,
            LedgerStore ledger,
            Func<Action<string, LogSeverity>, ITrustedInstallerScope>? enterTrustedInstaller = null,
            Func<UndoTargets>? undoTargets = null,
            string? driverStoreRoot = null,
            Func<bool>? isAdmin = null)
        {
            BackupRoot = backupRoot;
            SessionBackup = Path.Combine(BackupRoot, SessionId);
            Ledger = ledger;
            _enterTrustedInstaller = enterTrustedInstaller ?? TrustedInstallerScope.TryEnter;
            _undoTargets = undoTargets ?? DefaultUndoTargets;
            _driverStoreRoot = Path.GetFullPath(driverStoreRoot ?? Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository"));
            _isAdmin = isAdmin ?? IsAdmin;
        }

        private UndoTargets DefaultUndoTargets()
        {
            // Static NVIDIA folders whether they exist right now or not (undo may need to recreate a deleted file),
            // plus the DriverStore packages that are NVIDIA display drivers today.
            var live = NvidiaStaticDirs()
                .Concat(GetAfterInstallRoots().Where(IsDriverStorePath))
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(Path.GetFullPath)
                .ToList();

            var protectedRoots = new[]
            {
                Environment.SpecialFolder.Windows,
                Environment.SpecialFolder.ProgramFiles,
                Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.CommonApplicationData
            }.Select(Environment.GetFolderPath).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();

            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return new UndoTargets(Path.GetFullPath(BackupRoot), live, protectedRoots,
                string.IsNullOrWhiteSpace(profile) ? null : Path.GetDirectoryName(profile), profile);
        }

        // Why the pre-install folder can't be patched, or null if it can. The data folder is the parent of the backups.
        internal string? WhyPreInstallRefused(string path) =>
            UndoPlanner.WhyPreInstallRootRefused(path, _undoTargets(),
                Path.GetDirectoryName(Path.GetFullPath(BackupRoot)) ?? BackupRoot);

        // Every caller gets its own controllers and disposes them. These used to live in one static array that
        // the next caller disposed, so opening the Targets page mid-run killed the controllers the run was using
        // (ObjectDisposedException in the start loop = NVIDIA services left stopped).
        private static List<ServiceController> OpenServices(IEnumerable<string> names)
        {
            var wanted = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            var found = new List<ServiceController>();
            foreach (var svc in ServiceController.GetServices())
            {
                if (wanted.Contains(svc.ServiceName)) found.Add(svc);
                else svc.Dispose();
            }
            return found;
        }

        private static void DisposeAll(List<ServiceController> services)
        {
            foreach (var svc in services)
            {
                try { svc.Dispose(); } catch { }
            }
        }

        public static string GetAppDataDir() => DataPaths.DataRoot;

        public static string GetSettingsFilePath() => Path.Combine(GetAppDataDir(), "settings.json");

        public static string GetDefaultLogFilePath() => Path.Combine(GetAppDataDir(), "nvtr.log");

        public static Dictionary<string, bool> GetDefaultTaskEnabledMap() => new()
        {
            ["1"]  = true,
            ["2"]  = true,
            ["3"]  = true,
            ["4"]  = true,
            ["5"]  = false,
            ["6"]  = true,  // Default: ON with DisableLoadOnly
            ["7"]  = false,
            ["9"]  = true,
            ["10"] = true
        };

        public static List<TaskItem> CreateDefaultTasks() => new()
        {
            new() { Id = "1",  ScopeTag = "[PRE/POST]",  Name = "CONF files: Replace \"LogLevel\": 1-6 -> 0",                                Enabled = true,  RequiresAdmin = false },
            new() { Id = "2",  ScopeTag = "[PRE/POST]",  Name = "JSON files: Insert \"logLevel\": 0 & replace \"LogLevel\": 1-6 -> 0",       Enabled = true,  RequiresAdmin = false },
            new() { Id = "3",  ScopeTag = "[PRE/POST]",  Name = "NVI files: Replace \"LogLevel\" value=\"1-6\" -> \"0\"",                    Enabled = true,  RequiresAdmin = false },
            new() { Id = "4",  ScopeTag = "[PRE/POST]",  Name = "arguments.txt: Replace -l <1-6> -> -l 0",                                   Enabled = true,  RequiresAdmin = true  },
            new() { Id = "5",  ScopeTag = "[POST-ONLY]", Name = "NVIDIA App MCP Server: Remove McpServerPlugin.dll & NvAppMcpServer.exe",    Enabled = false, RequiresAdmin = true,  IsPostInstallOnly = true },
            new() { Id = "6",  ScopeTag = "[POST-ONLY]", Name = "Driver Telemetry Plugins: DisableLoad reg / delete optional DLLs",          Enabled = true,  RequiresAdmin = true,  IsPostInstallOnly = true },
            new() { Id = "7",  ScopeTag = "[PRE-ONLY]",  Name = "INF files: Patch LogLevel, missing Watchdog LogLevel & -r -l # -p",         Enabled = false, RequiresAdmin = false, IsPreInstallOnly = true  },
            new() { Id = "9",  ScopeTag = "[POST-ONLY]", Name = "Post-install Registry: NvcDispCorePlugin & Watchdog LogLevel=0",            Enabled = true,  RequiresAdmin = true,  IsPostInstallOnly = true },
            new() { Id = "10", ScopeTag = "[PRE/POST]",  Name = "NvTelemetry.json: Replace prod.otel.kaizen.nvidia.com -> 0.0.0.0",          Enabled = true,  RequiresAdmin = true  }
        };

        public static AppSettings LoadSettings(out bool existedOnDisk, out string? warning)
        {
            existedOnDisk = false;
            warning = null;
            string path = GetSettingsFilePath();

            if (!File.Exists(path))
            {
                return new AppSettings();
            }

            existedOnDisk = true;
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, SettingsJsonOptions);
                if (loaded == null)
                {
                    warning = $"Settings file '{path}' was empty; loaded defaults.";
                    TryAppendRawLogLine($"[WARN] {warning}");
                    return new AppSettings();
                }

                var defaults = GetDefaultTaskEnabledMap();
                loaded.TaskEnabledStates ??= new Dictionary<string, bool>();
                foreach (var kv in defaults)
                {
                    if (!loaded.TaskEnabledStates.ContainsKey(kv.Key))
                    {
                        loaded.TaskEnabledStates[kv.Key] = kv.Value;
                    }
                }

                loaded.PreInstallPath ??= "";
                if (!Enum.IsDefined(loaded.Scope))
                {
                    loaded.Scope = TargetScope.AfterInstallOnly;
                }
                if (!Enum.IsDefined(loaded.PluginMode))
                {
                    loaded.PluginMode = PluginCleanupMode.DisableLoadOnly;
                }

                return loaded;
            }
            catch (Exception ex)
            {
                warning = $"Failed to load settings from '{path}': {ex.Message}. Defaults were loaded.";
                TryAppendRawLogLine($"[WARN] {warning}");
                return new AppSettings();
            }
        }

        public static bool SaveSettings(AppSettings settings, out string? error)
        {
            error = null;
            string path = GetSettingsFilePath();
            string tempPath = path + ".tmp";

            try
            {
                string dir = Path.GetDirectoryName(path) ?? GetAppDataDir();
                Directory.CreateDirectory(dir);

                settings.LastAppVersion = AppVersion;
                string json = JsonSerializer.Serialize(settings, SettingsJsonOptions);
                File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tempPath, path, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                error = $"Failed to save settings to '{path}': {ex.Message}";
                TryAppendRawLogLine($"[WARN] {error}");
                try
                {
                    if (File.Exists(tempPath)) File.Delete(tempPath);
                }
                catch { }
                return false;
            }
        }

        public void ApplyTaskStates(Dictionary<string, bool> states)
        {
            var defaults = GetDefaultTaskEnabledMap();
            foreach (var task in Tasks)
            {
                if (states.TryGetValue(task.Id, out bool saved))
                {
                    task.Enabled = saved;
                }
                else if (defaults.TryGetValue(task.Id, out bool def))
                {
                    task.Enabled = def;
                }
            }
        }

        public void ApplyBasicDefaults()
        {
            ApplyTaskStates(GetDefaultTaskEnabledMap());
        }

        public Dictionary<string, bool> SnapshotTaskStates()
        {
            return Tasks.ToDictionary(t => t.Id, t => t.Enabled);
        }

        public static void TryAppendRawLogLine(string message)
        {
            try
            {
                lock (LogLock)
                {
                    string logPath = GetDefaultLogFilePath();
                    string dir = Path.GetDirectoryName(logPath) ?? GetAppDataDir();
                    Directory.CreateDirectory(dir);

                    var info = new FileInfo(logPath);
                    if (info.Exists && info.Length > MaxLogFileBytes)
                    {
                        string oldPath = Path.Combine(dir, "nvtr.old.log");
                        File.Move(logPath, oldPath, overwrite: true);
                    }

                    string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    File.AppendAllText(logPath, $"[{stamp}] {message}{Environment.NewLine}",
                        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                }
            }
            catch
            {
                // Logging must never crash the application.
            }
        }

        public static void TryAppendCrashLog(string source, Exception ex)
        {
            var sb = new StringBuilder();
            sb.AppendLine(CultureInfo.InvariantCulture, $"[ERROR] Unhandled exception in {source}: {ex.GetType().FullName}: {ex.Message}");
            if (!string.IsNullOrWhiteSpace(ex.StackTrace))
            {
                sb.AppendLine(ex.StackTrace);
            }

            Exception? inner = ex.InnerException;
            int depth = 1;
            while (inner != null && depth <= 5)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  Inner[{depth}] {inner.GetType().FullName}: {inner.Message}");
                if (!string.IsNullOrWhiteSpace(inner.StackTrace))
                {
                    sb.AppendLine(inner.StackTrace);
                }
                inner = inner.InnerException;
                depth++;
            }

            TryAppendRawLogLine(sb.ToString().TrimEnd());
        }

        public static string ScrubSensitivePaths(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            string output = input;

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(userProfile))
            {
                output = Regex.Replace(
                    output,
                    Regex.Escape(userProfile.TrimEnd('\\')),
                    @"C:\Users\<USER>",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }

            string userName = Environment.UserName;
            if (!string.IsNullOrWhiteSpace(userName))
            {
                output = Regex.Replace(
                    output,
                    $@"(\\Users\\){Regex.Escape(userName)}(?=[\\/\s""']|$)",
                    "$1<USER>",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }

            return output;
        }

        public string BuildIssueReport(
            TargetScope activeScope,
            string preInstallPath,
            PluginCleanupMode activePluginMode,
            string sessionLogText,
            string userDescription,
            string stepsToReproduce,
            bool scrubUserPaths,
            bool includeSystemSnapshot)
        {
            string MaybeScrub(string s) => scrubUserPaths ? ScrubSensitivePaths(s) : s;

            var sb = new StringBuilder();
            sb.AppendLine("================================================================================");
            sb.AppendLine(CultureInfo.InvariantCulture, $"{AppName} {AppVersion} — Issue Diagnostic Report");
            sb.AppendLine("================================================================================");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Generated (24h):   {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"App Version:       {AppVersion}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"GitHub:            {GitHubUrl}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Guru3D Thread:     {Guru3DUrl}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Username Scrubbed: {(scrubUserPaths ? "YES" : "NO")}");
            sb.AppendLine();

            sb.AppendLine("--- USER REPORT ---");
            sb.AppendLine("What happened:");
            sb.AppendLine(string.IsNullOrWhiteSpace(userDescription) ? "(not provided)" : MaybeScrub(userDescription.Trim()));
            sb.AppendLine();
            sb.AppendLine("Steps to reproduce:");
            sb.AppendLine(string.IsNullOrWhiteSpace(stepsToReproduce) ? "(not provided)" : MaybeScrub(stepsToReproduce.Trim()));
            sb.AppendLine();

            sb.AppendLine("--- ENVIRONMENT ---");
            sb.AppendLine(CultureInfo.InvariantCulture, $"OS VersionString:  {Environment.OSVersion.VersionString}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Windows Details:   {ReadWindowsBuildInfo()}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"64-bit OS / Proc:  {Environment.Is64BitOperatingSystem} / {Environment.Is64BitProcess}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Runtime:           {RuntimeInformation.FrameworkDescription}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Process Arch:      {RuntimeInformation.ProcessArchitecture}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Admin Privileges:  {(IsAdmin() ? "YES" : "NO")}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"App Directory:     {MaybeScrub(AppContext.BaseDirectory)}");
            sb.AppendLine();

            sb.AppendLine("--- ACTIVE CONFIGURATION ---");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Scope:             {activeScope}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"PluginMode (#6):   {activePluginMode}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"PreInstallPath:    {(string.IsNullOrWhiteSpace(preInstallPath) ? "(empty)" : MaybeScrub(preInstallPath))}");
            if (!string.IsNullOrWhiteSpace(preInstallPath))
            {
                bool exists = Directory.Exists(preInstallPath);
                sb.AppendLine(CultureInfo.InvariantCulture, $"PreInstall Exists: {(exists ? "YES" : "NO")}");
                if (exists)
                {
                    var preDirs = GetPreInstallDisplayDriverDirs(preInstallPath);
                    sb.AppendLine(CultureInfo.InvariantCulture, $"Display.Driver #:  {preDirs.Count}");
                }
            }
            sb.AppendLine("Tasks:");
            foreach (var t in Tasks)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  #{t.Id,-2} [{(t.Enabled ? "ON " : "OFF")}] {t.ScopeTag,-11} (Admin:{(t.RequiresAdmin ? "Y" : "N")}) {t.Name}");
            }
            sb.AppendLine();

            string settingsPath = GetSettingsFilePath();
            sb.AppendLine("--- SAVED SETTINGS FILE ---");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Path:   {MaybeScrub(settingsPath)}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Exists: {(File.Exists(settingsPath) ? "YES" : "NO")}");
            if (File.Exists(settingsPath))
            {
                try
                {
                    sb.AppendLine(MaybeScrub(File.ReadAllText(settingsPath, Encoding.UTF8).TrimEnd()));
                }
                catch (Exception ex)
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"(Could not read settings.json: {ex.Message})");
                }
            }
            sb.AppendLine();

            if (includeSystemSnapshot)
            {
                sb.AppendLine("--- NVIDIA SYSTEM SNAPSHOT (READ-ONLY) ---");
                sb.AppendLine("Display Adapters (NVIDIA):");
                foreach (string line in ReadNvidiaDriverInfo())
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"  {line}");
                }

                sb.AppendLine("Services:");
                foreach (string svc in NvidiaServices)
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"  {svc}: {GetServiceStatus(svc)}");
                }

                sb.AppendLine("Detected After-Install Directories:");
                var afterRoots = GetAfterInstallRoots();
                if (afterRoots.Count == 0)
                {
                    sb.AppendLine("  (none found)");
                }
                else
                {
                    foreach (string dir in afterRoots)
                    {
                        sb.AppendLine(CultureInfo.InvariantCulture, $"  - {MaybeScrub(dir)}");
                    }
                }

                sb.AppendLine("NVTR-Managed Registry Values (read-only):");
                foreach (string regLine in ReadManagedRegistrySnapshot())
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"  {regLine}");
                }
                sb.AppendLine();
            }

            sb.AppendLine("--- BACKUP DIRECTORY STATUS ---");
            sb.AppendLine(CultureInfo.InvariantCulture, $"SessionId:         {SessionId}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"SessionBackup:     {MaybeScrub(SessionBackup)}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Session Exists:    {(Directory.Exists(SessionBackup) ? "YES" : "NO")}");
            if (Directory.Exists(SessionBackup))
            {
                string filesDir = Path.Combine(SessionBackup, "files");
                string regDir = Path.Combine(SessionBackup, "reg");
                sb.AppendLine(CultureInfo.InvariantCulture, $"Backed-up Files:   {CountFilesSafe(filesDir)}");
                sb.AppendLine(CultureInfo.InvariantCulture, $"Backed-up Regs:    {CountFilesSafe(regDir)}");
            }
            sb.AppendLine();

            sb.AppendLine("--- CURRENT SESSION ACTIVITY LOG ---");
            sb.AppendLine(string.IsNullOrWhiteSpace(sessionLogText) ? "(empty)" : MaybeScrub(sessionLogText.TrimEnd()));
            sb.AppendLine();

            string logPath = GetDefaultLogFilePath();
            sb.AppendLine(CultureInfo.InvariantCulture, $"--- PERSISTENT LOG FILE TAIL (last 200 lines): {MaybeScrub(logPath)} ---");
            if (File.Exists(logPath))
            {
                try
                {
                    string[] lines = File.ReadAllLines(logPath, Encoding.UTF8);
                    int start = Math.Max(0, lines.Length - 200);
                    if (start > 0)
                    {
                        sb.AppendLine(CultureInfo.InvariantCulture, $"(... omitted {start} earlier line(s) ...)");
                    }
                    for (int i = start; i < lines.Length; i++)
                    {
                        sb.AppendLine(MaybeScrub(lines[i]));
                    }
                }
                catch (Exception ex)
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"(Could not read persistent log file: {ex.Message})");
                }
            }
            else
            {
                sb.AppendLine("(nvtr.log does not exist yet)");
            }

            sb.AppendLine("================================================================================");
            sb.AppendLine("End of NVTR Diagnostic Report");
            sb.AppendLine("================================================================================");
            return sb.ToString();
        }

        private static int CountFilesSafe(string dir)
        {
            if (!Directory.Exists(dir)) return 0;
            try
            {
                return Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Count();
            }
            catch
            {
                return -1;
            }
        }

        // Returns where the ledger was parked if this launch found it damaged, so the window can say so.
        public static string? LogSessionStartupDiagnostics()
        {
            var ledger = new LedgerStore(DataPaths.LedgerPath);
            foreach (string line in BuildStartupDiagnostics(DataPaths.DataRoot, ledger))
            {
                TryAppendRawLogLine(line);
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
                $"=== {AppName} {AppVersion} started ===",
                $"Developers: {Developers} | Technical information: {InfoCredit}",
                $"Source: {GitHubUrl}",
                $"OS: {ReadWindowsBuildInfo()} | Runtime: {RuntimeInformation.FrameworkDescription} | Arch: {RuntimeInformation.ProcessArchitecture}",
                $"Admin: {IsAdmin()} | DataRoot: {dataRoot} | Culture: {CultureInfo.CurrentCulture.Name}"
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

            foreach (string driver in ReadNvidiaDriverInfo())
            {
                lines.Add($"NVIDIA driver: {driver}");
            }
            return lines;
        }

        // Windows 11 still says "Windows 10" in ProductName. Build 22000 is the first 11 build.
        internal static string FixWindowsProductName(string product, string build)
        {
            if (int.TryParse(build, out int b) && b >= 22000 && product.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase))
            {
                return "Windows 11" + product["Windows 10".Length..];
            }
            return product;
        }

        private static string ReadWindowsBuildInfo()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                if (key == null) return "(registry key unavailable)";
                string product = key.GetValue("ProductName")?.ToString() ?? "Windows";
                string displayVer = key.GetValue("DisplayVersion")?.ToString() ?? "";
                string build = key.GetValue("CurrentBuild")?.ToString() ?? "";
                string ubr = key.GetValue("UBR")?.ToString() ?? "";
                return $"{FixWindowsProductName(product, build)} {displayVer} (Build {build}.{ubr})".Trim();
            }
            catch (Exception ex)
            {
                return $"(error: {ex.Message})";
            }
        }

        private static List<string> ReadNvidiaDriverInfo()
        {
            var results = new List<string>();
            const string displayClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
            try
            {
                using var root = Registry.LocalMachine.OpenSubKey(displayClass);
                if (root == null)
                {
                    results.Add("(display adapter class key unavailable)");
                    return results;
                }

                foreach (string subName in root.GetSubKeyNames())
                {
                    if (subName.Length != 4 || !subName.All(char.IsDigit)) continue;
                    using var dev = root.OpenSubKey(subName);
                    if (dev == null) continue;
                    string provider = dev.GetValue("ProviderName")?.ToString() ?? "";
                    if (!provider.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) continue;
                    string desc = dev.GetValue("DriverDesc")?.ToString() ?? "(unknown)";
                    string ver = dev.GetValue("DriverVersion")?.ToString() ?? "(unknown)";
                    string date = dev.GetValue("DriverDate")?.ToString() ?? "(unknown)";
                    results.Add($"{desc} | DriverVersion={ver} | DriverDate={date}");
                }
            }
            catch (Exception ex)
            {
                results.Add($"(error reading display adapter info: {ex.Message})");
            }

            if (results.Count == 0) results.Add("(no NVIDIA display adapter entry found)");
            return results;
        }

        private static List<string> ReadManagedRegistrySnapshot()
        {
            var lines = new List<string>();
            const string svcBase = @"SYSTEM\CurrentControlSet\Services\NVDisplay.ContainerLocalSystem";
            const string localBase = svcBase + @"\Parameters\LocalSystem";

            string[] pluginNames = { "_NvGSTPlugin", "_NvTopps", "_DisplayDriverRAS" };
            foreach (string root in new[] { svcBase, localBase })
            {
                foreach (string name in pluginNames)
                {
                    lines.Add(FormatRegValue($@"{root}\{name}", "DisableLoad"));
                }
            }

            lines.Add(FormatRegValue($@"{localBase}\NvcDispCorePlugin", "LogLevel"));
            lines.Add(FormatRegValue($@"{localBase}\Watchdog", "LogLevel"));
            lines.Add(FormatRegValue($@"{localBase}\Watchdog\Session", "Parameters"));
            return lines;
        }

        private static string FormatRegValue(string subKeyPath, string valueName)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(subKeyPath);
                if (key == null) return $@"HKLM\{subKeyPath} -> (key absent)";
                object? val = key.GetValue(valueName);
                if (val == null) return $@"HKLM\{subKeyPath}\{valueName} -> (value absent)";
                if (val is int i) return $@"HKLM\{subKeyPath}\{valueName} = {i} (0x{i:X8})";
                return $@"HKLM\{subKeyPath}\{valueName} = {val}";
            }
            catch (Exception ex)
            {
                return $@"HKLM\{subKeyPath}\{valueName} -> (error: {ex.Message})";
            }
        }

        public static bool IsAdmin()
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }

        // By prefix against the real DriverStore, both as written and where the path really lands: a path that
        // merely contains "\System32\DriverStore\..." (say, under a user-writable NVIDIA folder), or one whose
        // junction leads into or out of DriverStore, must never get TrustedInstaller rights.
        private bool IsDriverStorePath(string path) =>
            UndoPlanner.IsReallyUnder(path, _driverStoreRoot, PathResolver.FinalPath);

        private static string[] NvidiaStaticDirs()
        {
            string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

            return new[]
            {
                Path.Combine(programData, "NVIDIA Corporation"),
                Path.Combine(programData, "NVIDIA"),
                Path.Combine(localAppData, "NVIDIA Corporation"),
                Path.Combine(localAppData, "NVIDIA"),
                Path.Combine(programFilesX86, "NVIDIA Corporation"),
                Path.Combine(programFiles, "NVIDIA Corporation")
            };
        }

        public static List<string> GetAfterInstallRoots()
        {
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            foreach (string dir in NvidiaStaticDirs())
            {
                // The LocalAppData ones are user-writable. EnumerateFilesSafe already skips junctions below a root,
                // but a root that is itself a junction would send our elevated writes wherever it points.
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) && !DataPaths.IsReparsePoint(dir))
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
            var services = OpenServices(new[] { serviceName });
            try
            {
                if (services.Count == 0) return "Not Installed";
                services[0].Refresh();
                return services[0].Status.ToString();
            }
            finally
            {
                DisposeAll(services);
            }
        }

        // Returns every service we sent a stop to, even if it hadn't finished stopping yet:
        // it will stop eventually and whoever stopped it has to start it again.
        public static List<string> StopNvidiaServices(Action<string, LogSeverity> log)
        {
            var stoppedNames = new List<string>();
            if (!IsAdmin())
            {
                log("Administrator privileges are required to stop Windows services.", LogSeverity.Warning);
                return stoppedNames;
            }

            var services = OpenServices(NvidiaServices);
            try
            {
                foreach (var svc in services)
                {
                    try
                    {
                        svc.Refresh();
                        if (svc.Status == ServiceControllerStatus.Stopped)
                        {
                            log($"[SVC] {svc.ServiceName} is already stopped.", LogSeverity.Info);
                            continue;
                        }

                        log($"[SVC] Stopping {svc.ServiceName} (running services can lock files)...", LogSeverity.Info);
                        svc.Stop();
                        stoppedNames.Add(svc.ServiceName);

                        if (WaitFor(svc, ServiceControllerStatus.Stopped, ServiceWait))
                        {
                            log($"[SVC] {svc.ServiceName} stopped.", LogSeverity.Success);
                        }
                        else
                        {
                            log($"[SVC] {svc.ServiceName} is still {svc.Status}; files it holds may stay locked.", LogSeverity.Warning);
                        }
                    }
                    catch (Exception ex)
                    {
                        log($"[SVC] Failed to stop {svc.ServiceName}: {ex.Message}", LogSeverity.Warning);
                    }
                }
            }
            finally
            {
                DisposeAll(services);
            }

            return stoppedNames;
        }

        // True only if every target service ended up running.
        public static bool StartNvidiaServices(Action<string, LogSeverity> log, IEnumerable<string>? serviceNames = null)
        {
            if (!IsAdmin())
            {
                log("Administrator privileges are required to start Windows services.", LogSeverity.Warning);
                return false;
            }

            var services = OpenServices(serviceNames ?? NvidiaServices);
            bool allRunning = true;
            try
            {
                foreach (var svc in services)
                {
                    if (!StartOne(svc, log, "started successfully"))
                    {
                        allRunning = false;
                    }
                }
            }
            finally
            {
                DisposeAll(services);
            }
            return allRunning;
        }

        public static void RestartNvidiaServices(Action<string, LogSeverity> log)
        {
            if (!IsAdmin())
            {
                log("Administrator privileges are required to restart Windows services.", LogSeverity.Warning);
                return;
            }

            var services = OpenServices(NvidiaServices);
            try
            {
                foreach (var svc in services)
                {
                    try
                    {
                        svc.Refresh();
                        if (svc.Status != ServiceControllerStatus.Stopped && svc.Status != ServiceControllerStatus.StopPending)
                        {
                            log($"[SVC] Stopping {svc.ServiceName}...", LogSeverity.Info);
                            svc.Stop();
                        }
                    }
                    catch (Exception ex)
                    {
                        log($"[SVC] Error stopping {svc.ServiceName}: {ex.Message}", LogSeverity.Warning);
                    }

                    StartOne(svc, log, "restarted successfully");
                }
            }
            finally
            {
                DisposeAll(services);
            }
        }

        private static readonly TimeSpan ServiceWait = TimeSpan.FromSeconds(10);

        // A service still stopping can't be started yet, so give it extra time to finish first
        // instead of giving up and leaving it stopped for good.
        private static bool StartOne(ServiceController svc, Action<string, LogSeverity> log, string successText)
        {
            try
            {
                svc.Refresh();
                if (svc.Status == ServiceControllerStatus.Running)
                {
                    log($"[SVC] {svc.ServiceName} is already running.", LogSeverity.Info);
                    return true;
                }

                if (svc.Status == ServiceControllerStatus.StopPending &&
                    !WaitFor(svc, ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30)))
                {
                    log($"[SVC] {svc.ServiceName} is still stopping, can't start it yet (a full reboot may be required).", LogSeverity.Warning);
                    return false;
                }

                if (svc.Status != ServiceControllerStatus.StartPending)
                {
                    log($"[SVC] Starting {svc.ServiceName}...", LogSeverity.Info);
                    svc.Start();
                }

                if (WaitFor(svc, ServiceControllerStatus.Running, ServiceWait))
                {
                    log($"[SVC] {svc.ServiceName} {successText}.", LogSeverity.Success);
                    return true;
                }

                log($"[SVC] Check status of {svc.ServiceName} (current: {svc.Status}; a full reboot may be required).", LogSeverity.Warning);
                return false;
            }
            catch (Exception ex)
            {
                log($"[SVC] Failed to start {svc.ServiceName}: {ex.Message}", LogSeverity.Warning);
                return false;
            }
        }

        private static bool WaitFor(ServiceController svc, ServiceControllerStatus status, TimeSpan timeout)
        {
            try
            {
                svc.WaitForStatus(status, timeout);
            }
            catch (System.ServiceProcess.TimeoutException)
            {
                // checked right below
            }
            svc.Refresh();
            return svc.Status == status;
        }

        public RunSummary Execute(RunOptions options, Action<string, LogSeverity> log)
        {
            _liveSystemModified = false;
            _activePreInstallPath = options.PreInstallPath;
            _activeScope = options.Scope;
            _activePluginMode = options.PluginMode;
            _activeStopNvTopps = options.StopNvTopps;

            var summary = new RunSummary();

            // Before anything else, so a refused folder never gets as far as stopping a service.
            _preInstallRefusal = null;
            if (_activeScope is TargetScope.PreInstallOnly or TargetScope.Both &&
                !string.IsNullOrWhiteSpace(_activePreInstallPath) && Directory.Exists(_activePreInstallPath))
            {
                _preInstallRefusal = WhyPreInstallRefused(_activePreInstallPath);
                if (_preInstallRefusal != null)
                {
                    log($"[ERROR] Not running: the pre-install folder '{_activePreInstallPath}' was refused, {_preInstallRefusal}.", LogSeverity.Error);
                    return summary;
                }
            }

            var roots = GetActiveRoots();

            log($"Session started — {AppName} {AppVersion} (Scope: {options.Scope}, Task #6 Mode: {options.PluginMode}, _NvTopps: {(options.StopNvTopps ? "stopped" : "kept running")})", LogSeverity.Header);
            log($"Backup directory: {SessionBackup}", LogSeverity.Info);

            bool touchLiveSystem = options.Scope is TargetScope.AfterInstallOnly or TargetScope.Both;
            List<string> stoppedServices = new();

            if (touchLiveSystem && IsAdmin())
            {
                // Running NVIDIA services can lock driver/container files during modification.
                stoppedServices = StopNvidiaServices(log);
            }

            try
            {
                foreach (var t in options.SelectedTasks)
                {
                    log($"--- Running #{t.Id}: {t.Name} ---", LogSeverity.Header);
                    _activeTaskId = t.Id;
                    switch (t.Id)
                    {
                        case "1":  RunTask1Conf(roots, log); summary.TasksExecuted++; break;
                        case "2":  RunTask2Json(roots, log); summary.TasksExecuted++; break;
                        case "3":  RunTask3Nvi(roots, log); summary.TasksExecuted++; break;
                        case "4":  RunTask4ArgumentsTxt(roots, log); summary.TasksExecuted++; break;
                        case "5":  if (RunTask5McpServer(log)) summary.TasksExecuted++; else summary.TasksSkipped++; break;
                        case "6":  if (RunTask6DriverTelemetryPlugins(log)) summary.TasksExecuted++; else summary.TasksSkipped++; break;
                        case "7":  if (RunTask7InfPatch(log)) summary.TasksExecuted++; else summary.TasksSkipped++; break;
                        case "9":  if (RunTask9PostInstallRegistry(log)) summary.TasksExecuted++; else summary.TasksSkipped++; break;
                        case "10": RunTask10TelemetryEndpoint(roots, log); summary.TasksExecuted++; break;
                    }
                }
            }
            finally
            {
                _activeTaskId = "";
                if (stoppedServices.Count > 0)
                {
                    summary.ServicesRestarted = StartNvidiaServices(log, stoppedServices);
                }
            }

            summary.LiveSystemModified = _liveSystemModified;
            log($"Completed. Tasks run: {summary.TasksExecuted}, skipped: {summary.TasksSkipped}. Backups: {SessionBackup}", LogSeverity.Header);
            if (summary.LiveSystemModified)
            {
                log("Heads up: a driver or NVIDIA App update puts these files back. Run NVTR again after updating either.", LogSeverity.Info);
            }
            if (_activeStopNvTopps && _activeScope != TargetScope.PreInstallOnly && options.SelectedTasks.Any(t => t.Id == "6"))
            {
                log("Heads up: with _NvTopps stopped (#6), NVIDIA App's Performance tab takes about 10 seconds to show its numbers. That's expected, it still works.", LogSeverity.Info);
            }
            return summary;
        }

        private List<string> GetActiveRoots()
        {
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (_activeScope is TargetScope.PreInstallOnly or TargetScope.Both)
            {
                if (!string.IsNullOrWhiteSpace(_activePreInstallPath) && Directory.Exists(_activePreInstallPath) &&
                    _preInstallRefusal == null)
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

            string dest = Path.Combine(SessionBackup, "files", relativeHierarchy);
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

            using var testKey = Registry.LocalMachine.OpenSubKey(normalized);
            if (testKey == null) return;

            string regDir = Path.Combine(SessionBackup, "reg");
            Directory.CreateDirectory(regDir);
            string safeName = Regex.Replace(normalized, @"[^A-Za-z0-9_-]", "_") + ".reg";
            string dest = Path.Combine(regDir, safeName);
            if (File.Exists(dest)) return;

            var psi = new ProcessStartInfo
            {
                // Full path on purpose: a bare "reg.exe" is looked up next to our exe first (Downloads, usually),
                // and we're elevated, so a planted reg.exe there would run as admin.
                FileName = Path.Combine(Environment.SystemDirectory, "reg.exe"),
                Arguments = $"export \"HKEY_LOCAL_MACHINE\\{normalized}\" \"{dest}\" /y",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(5000);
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

            encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            return encoding.GetString(bytes);
        }

        private bool UpdateTextFileIfChanged(string path, Func<string, string> transform, Action<string, LogSeverity> log)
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
                        if (IsDriverStorePath(path) && _isAdmin())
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
            bool isLive = IsPathUnderAfterInstall(path);
            if (isLive)
            {
                _liveSystemModified = true;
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

        private bool TryDeleteFileWithRetry(string path, Action<string, LogSeverity> log)
        {
            try
            {
                var origAttrs = File.GetAttributes(path);
                string origHash = Hashing.Sha256File(path);
                string backupPath = BackupFile(path, origHash);

                bool deleted = false;
                try
                {
                    if (IsDriverStorePath(path) && _isAdmin())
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

        public UndoSummary UndoAllTrackedChanges(Action<string, LogSeverity> log)
        {
            bool touchesLiveSystem = Ledger.Load().Changes.Any(c => !c.Reverted && c.IsLiveSystem);
            List<string> stoppedServices = new();
            if (touchesLiveSystem && IsAdmin())
            {
                // Same reason as apply: the containers keep some of these files locked.
                stoppedServices = StopNvidiaServices(log);
            }

            var summary = new UndoSummary();
            try
            {
                summary = UndoEntries(log);
            }
            finally
            {
                if (stoppedServices.Count > 0)
                {
                    summary.ServicesRestarted = StartNvidiaServices(log, stoppedServices);
                }
            }
            return summary;
        }

        internal UndoSummary UndoEntries(Action<string, LogSeverity> log)
        {
            var summary = new UndoSummary();
            var pending = Ledger.Load().Changes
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
            switch (UndoPlanner.ForFile(entry, File.Exists(backup), currentHash))
            {
                case UndoAction.FailMissingBackup:
                    summary.Failed++;
                    log($"[UNDO] [ERROR] #{entry.Sequence} can't restore '{target}': backup file is missing ({backup}).", LogSeverity.Error);
                    return;

                case UndoAction.AlreadyOriginal:
                    Ledger.MarkReverted(entry.Sequence, "Already matched original hash.");
                    summary.AlreadyOriginal++;
                    log($"[UNDO] #{entry.Sequence} already original: {target}", LogSeverity.Info);
                    return;

                case UndoAction.SkipChangedExternally:
                    summary.SkippedExternal++;
                    log(currentHash == null
                        ? $"[UNDO] [WARN] #{entry.Sequence} skipped: '{target}' no longer exists (driver/app removed or updated it)."
                        : $"[UNDO] [WARN] #{entry.Sequence} skipped: '{target}' changed since NVTR wrote it (new driver or edited by hand).",
                        LogSeverity.Warning);
                    return;
            }

            // Only checked here, right before writing: an old entry for a driver package that's gone is a normal
            // skip above, not a forged ledger.
            if (Refused(entry, targets, summary, log)) return;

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

            if (IsDriverStorePath(target))
            {
                using (var ti = _enterTrustedInstaller(log))
                {
                    if (!ti.IsActive)
                    {
                        summary.Failed++;
                        log($"[UNDO] [ERROR] #{entry.Sequence} not restored: couldn't get TrustedInstaller rights for '{target}'.", LogSeverity.Error);
                        return;
                    }
                    RestoreFromBackup(entry, target, backupBytes);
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

            Ledger.MarkReverted(entry.Sequence, "Restored from backup.");
            summary.Restored++;
            if (entry.IsLiveSystem) summary.LiveSystemModified = true;
            log($"[UNDO] #{entry.Sequence} restored '{target}' (session {entry.SessionId}).", LogSeverity.Success);
        }

        private static bool Refused(TrackedChange entry, UndoTargets targets, UndoSummary summary, Action<string, LogSeverity> log)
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
            }
            else
            {
                string? parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            }

            File.WriteAllBytes(target, backupBytes);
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

            string? currentKind = null;
            string? currentData = null;
            using (var key = Registry.LocalMachine.OpenSubKey(subKeyPath, writable: false))
            {
                object? value = key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (value != null)
                {
                    var kind = key!.GetValueKind(valueName);
                    currentKind = kind.ToString();
                    currentData = RegistryValues.Serialize(value, kind);
                }
            }

            string where = $@"HKLM\{subKeyPath}\{valueName}";
            switch (UndoPlanner.ForRegistry(entry, currentKind, currentData))
            {
                case UndoAction.AlreadyOriginal:
                    if (entry.KeyCreated && UndoPlanner.WhyRefused(entry, targets) == null) TryDeleteEmptySubKey(subKeyPath, log);
                    Ledger.MarkReverted(entry.Sequence, "Already matched original registry state.");
                    summary.AlreadyOriginal++;
                    log($"[UNDO] #{entry.Sequence} already original: {where}", LogSeverity.Info);
                    return;

                case UndoAction.SkipChangedExternally:
                    summary.SkippedExternal++;
                    log($"[UNDO] [WARN] #{entry.Sequence} skipped: {where} changed since NVTR wrote it " +
                        $"(now {currentKind ?? "<absent>"}:{currentData}, NVTR wrote {entry.NewValueKind}:{entry.NewValueData}).", LogSeverity.Warning);
                    return;
            }

            if (Refused(entry, targets, summary, log)) return;

            using (var key = Registry.LocalMachine.OpenSubKey(subKeyPath, writable: true))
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
            Ledger.MarkReverted(entry.Sequence, entry.ValueExistedBefore
                ? $"Restored {entry.PreviousValueKind}={entry.PreviousValueData}"
                : "Deleted value NVTR added.");
            summary.Restored++;
            summary.LiveSystemModified = true;
            log(entry.ValueExistedBefore
                ? $"[UNDO] #{entry.Sequence} restored {where} -> ({entry.PreviousValueKind}) {entry.PreviousValueData}"
                : $"[UNDO] #{entry.Sequence} removed {where} (NVTR added it).", LogSeverity.Success);
        }

        internal const string ContainerServiceKey = @"SYSTEM\CurrentControlSet\Services\NVDisplay.ContainerLocalSystem";
        internal const string SessionConfigKey = ContainerServiceKey + @"\Parameters\Session";

        // Where the container reads plugin DisableLoad from. The first two are the guide's. The session container
        // (started by the watchdog with -cfg ...\Parameters\Session) only reads the third one, and on newer drivers
        // that's where _NvGSTPlugin loads from (issue #21).
        internal static readonly string[] PluginRegistryRoots =
        {
            ContainerServiceKey,
            ContainerServiceKey + @"\Parameters\LocalSystem",
            SessionConfigKey
        };

        // A plugin key NVTR created, plus Parameters\Session if that's its parent, since NVTR creates that one too
        // when it's missing. Nothing else above it ever gets touched.
        internal static IEnumerable<string> EmptyKeysToRemove(string subKeyPath)
        {
            yield return subKeyPath;
            int cut = subKeyPath.LastIndexOf('\\');
            if (cut > 0 && string.Equals(subKeyPath[..cut], SessionConfigKey, StringComparison.OrdinalIgnoreCase))
            {
                yield return SessionConfigKey;
            }
        }

        private static void TryDeleteEmptySubKey(string subKeyPath, Action<string, LogSeverity> log)
        {
            foreach (string key in EmptyKeysToRemove(subKeyPath))
            {
                try
                {
                    using (var check = Registry.LocalMachine.OpenSubKey(key))
                    {
                        if (check == null || check.ValueCount > 0 || check.SubKeyCount > 0) return;
                    }
                    Registry.LocalMachine.DeleteSubKey(key, throwOnMissingSubKey: false);
                    log($"[UNDO] Removed empty key NVTR created: HKLM\\{key}", LogSeverity.Info);
                }
                catch (Exception ex)
                {
                    log($"[UNDO] [WARN] Couldn't remove empty key HKLM\\{key}: {ex.Message}", LogSeverity.Warning);
                    return;
                }
            }
        }

        private void RecordChange(TrackedChange change)
        {
            change.SessionId = SessionId;
            change.TimestampLocal = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            change.TaskId = _activeTaskId;
            Ledger.Append(change);
        }

        private bool SetTrackedRegistryValue(string subKeyPath, string valueName, object newValue, RegistryValueKind newKind, Action<string, LogSeverity> log)
        {
            bool keyCreated;
            bool valueExisted = false;
            RegistryValueKind prevKind = RegistryValueKind.None;
            string? prevData = null;

            using (var existingKey = Registry.LocalMachine.OpenSubKey(subKeyPath, writable: false))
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

            using (var writeKey = Registry.LocalMachine.CreateSubKey(subKeyPath, writable: true))
            {
                if (writeKey == null)
                {
                    log($"[WARN] Could not open or create HKLM\\{subKeyPath}.", LogSeverity.Warning);
                    return false;
                }
                writeKey.SetValue(valueName, newValue, newKind);
            }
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

        internal void RunTask1Conf(List<string> roots, Action<string, LogSeverity> log)
        {
            int changed = 0;
            foreach (string f in EnumerateFilesSafe(roots, "*.conf"))
            {
                if (UpdateTextFileIfChanged(f, txt =>
                    Regex.Replace(txt, @"(""LogLevel""\s*:\s*)[1-6]\b", "${1}0"), log))
                {
                    changed++;
                    log($"[CONF] Updated: {f}", LogSeverity.Success);
                }
            }
            log($"Summary: {changed} .CONF file(s) updated.", LogSeverity.Info);
        }

        internal void RunTask2Json(List<string> roots, Action<string, LogSeverity> log)
        {
            int changed = 0;
            var rxInsert = new Regex(
                @"^(?<indent>[ \t]*)""logSizeLimit""\s*:\s*(?<val>\d+)(?<comma>[ \t]*,)?(?<tailComment>[ \t]*)(?<nl>\r?\n)",
                RegexOptions.Multiline);

            foreach (string f in EnumerateFilesSafe(roots, "*.json"))
            {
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

                            int objStart = outTxt.LastIndexOf('{', m.Index);
                            int objEnd = outTxt.IndexOf('}', m.Index + m.Length);
                            if (objStart >= 0 && objEnd > objStart)
                            {
                                string objBody = outTxt.Substring(objStart, objEnd - objStart + 1);
                                if (Regex.IsMatch(objBody, @"""logLevel""\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                                {
                                    return m.Value;
                                }
                            }

                            string newLogLevelComma = hadComma ? "," : "";
                            return $"{indent}\"logSizeLimit\": {val},{nl}{indent}\"logLevel\": 0{newLogLevelComma}{nl}";
                        });
                    }

                    outTxt = Regex.Replace(outTxt, @"(""(?i:logLevel)""\s*:\s*)[1-6]\b", "${1}0", RegexOptions.CultureInvariant);

                    // From the guide (found by u/TRTSC): NVIDIA App's product-config.json uses "level" instead of LogLevel.
                    // Only that file though, "level" means other things in other .json files.
                    if (Path.GetFileName(f).Equals("product-config.json", StringComparison.OrdinalIgnoreCase))
                    {
                        outTxt = Regex.Replace(outTxt, @"(""level""\s*:\s*)""debug""", "${1}\"error\"");
                    }
                    return outTxt;
                }, log))
                {
                    changed++;
                    log($"[JSON] Updated: {f}", LogSeverity.Success);
                }
            }
            log($"Summary: {changed} .JSON file(s) updated.", LogSeverity.Info);
        }

        private void RunTask3Nvi(List<string> roots, Action<string, LogSeverity> log)
        {
            int changed = 0;
            foreach (string f in EnumerateFilesSafe(roots, "*.nvi"))
            {
                if (UpdateTextFileIfChanged(f, txt =>
                    Regex.Replace(txt, @"(""LogLevel""\s+value\s*=\s*"")[1-6]("")", "${1}0${2}"), log))
                {
                    changed++;
                    log($"[NVI] Updated: {f}", LogSeverity.Success);
                }
            }
            log($"Summary: {changed} .NVI file(s) updated.", LogSeverity.Info);
        }

        private void RunTask4ArgumentsTxt(List<string> roots, Action<string, LogSeverity> log)
        {
            int changed = 0;
            var rxArgs = new Regex(@"^([ \t]*-l[ \t]*\r?\n[ \t]*)[1-6]([ \t]*\r?)$", RegexOptions.Multiline);

            foreach (string f in EnumerateFilesSafe(roots, "arguments.txt"))
            {
                if (!f.Contains("Display.NvContainer", StringComparison.OrdinalIgnoreCase)) continue;
                if (UpdateTextFileIfChanged(f, txt => rxArgs.Replace(txt, "${1}0${2}"), log))
                {
                    changed++;
                    log($"[ARGS] Updated: {f}", LogSeverity.Success);
                }
            }
            log($"Summary: {changed} arguments.txt file(s) updated.", LogSeverity.Info);
        }

        private bool RunTask5McpServer(Action<string, LogSeverity> log)
        {
            if (_activeScope == TargetScope.PreInstallOnly)
            {
                log("[SKIP] Task 5 applies post-install only.", LogSeverity.Warning);
                return false;
            }

            var postRoots = GetAfterInstallRoots();
            int removed = 0;

            foreach (string f in EnumerateFilesSafe(postRoots, "McpServerPlugin.dll"))
            {
                string parent = Path.GetDirectoryName(f) ?? "";
                if (parent.EndsWith(@"Plugins\aiuser", StringComparison.OrdinalIgnoreCase) && TryDeleteFileWithRetry(f, log))
                {
                    removed++;
                    log($"[MCP] Removed: {f}", LogSeverity.Success);
                }
            }

            foreach (string f in EnumerateFilesSafe(postRoots, "NvAppMcpServer.exe"))
            {
                string parent = Path.GetDirectoryName(f) ?? "";
                if (parent.EndsWith(@"\McpServer", StringComparison.OrdinalIgnoreCase) && TryDeleteFileWithRetry(f, log))
                {
                    removed++;
                    log($"[MCP] Removed: {f}", LogSeverity.Success);
                }
            }

            log($"Summary: {removed} MCP file(s) removed.", LogSeverity.Info);
            return true;
        }

        // _NvTopps is in the guide, so it's stopped by default. Side effect: NVIDIA App's Performance tab shows
        // N/A for ~10 s before the numbers show up (it still works). Users can keep it running.
        internal static string[] PluginsToStop(bool stopNvTopps) => stopNvTopps
            ? new[] { "_NvGSTPlugin", "_NvTopps", "_DisplayDriverRAS" }
            : new[] { "_NvGSTPlugin", "_DisplayDriverRAS" };

        private bool RunTask6DriverTelemetryPlugins(Action<string, LogSeverity> log)
        {
            if (_activeScope == TargetScope.PreInstallOnly)
            {
                log("[SKIP] Task 6 applies post-install only.", LogSeverity.Warning);
                return false;
            }

            string[] baseNames = PluginsToStop(_activeStopNvTopps);

            if (_activePluginMode is PluginCleanupMode.DisableLoadOnly or PluginCleanupMode.Both)
            {
                using var serviceKey = Registry.LocalMachine.OpenSubKey(ContainerServiceKey);
                if (serviceKey == null)
                {
                    log($"[WARN] Service key HKLM\\{ContainerServiceKey} not found.", LogSeverity.Warning);
                }
                else
                {
                    foreach (string regRoot in PluginRegistryRoots)
                    {
                        // Session isn't there on a stock install, so it gets created; the other two always exist
                        // when the driver is installed, and if they don't something's off, so skip them.
                        using var parentKey = Registry.LocalMachine.OpenSubKey(regRoot);
                        if (parentKey == null && regRoot != SessionConfigKey) continue;

                        foreach (string name in baseNames)
                        {
                            SetTrackedRegistryValue($@"{regRoot}\{name}", "DisableLoad", 1, RegistryValueKind.DWord, log);
                        }
                    }
                }
            }

            if (_activePluginMode is PluginCleanupMode.DeleteDllsOnly or PluginCleanupMode.Both)
            {
                var postRoots = GetAfterInstallRoots();
                int deleted = 0;
                foreach (string name in baseNames)
                {
                    foreach (string f in EnumerateFilesSafe(postRoots, $"{name}.dll"))
                    {
                        if (TryDeleteFileWithRetry(f, log))
                        {
                            deleted++;
                            log($"[DLL] Removed: {f}", LogSeverity.Success);
                        }
                    }
                }
                log($"Summary: {deleted} optional telemetry DLL(s) removed.", LogSeverity.Info);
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

            // The search follows junctions, so a Display.Driver found inside the folder can lead anywhere.
            // Each one gets the same check as the pre-install folder itself.
            driverDirs = driverDirs.Where(dir =>
            {
                string? why = WhyPreInstallRefused(dir);
                if (why != null) log($"[WARN] Skipped '{dir}': {why}.", LogSeverity.Warning);
                return why == null;
            }).ToList();
            if (driverDirs.Count == 0) return false;

            int changed = 0;
            var rxLogFile = new Regex(
                @"^(?<indent>[ \t]*)HKR\s*,\s*""(?<sub>[^""]+)""\s*,\s*LogFile\s*,[^\r\n]+(?<nl>\r?\n)",
                RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            foreach (string inf in EnumerateFilesSafe(driverDirs, "*.inf"))
            {
                if (UpdateTextFileIfChanged(inf, txt =>
                {
                    string outTxt = Regex.Replace(
                        txt,
                        @"(LogLevel\s*,\s*%REG_DWORD%\s*,\s*0x0000000)[1-6]\b",
                        "${1}0",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

                    outTxt = Regex.Replace(outTxt, WatchdogLogLevelPattern, WatchdogLogLevelReplacement);

                    outTxt = rxLogFile.Replace(outTxt, m =>
                    {
                        string indent = m.Groups["indent"].Value;
                        string line = m.Value.TrimEnd('\r', '\n');
                        string subk = m.Groups["sub"].Value;
                        string nl = m.Groups["nl"].Value;

                        int windowStart = Math.Max(0, m.Index - 400);
                        int windowEnd = Math.Min(outTxt.Length, m.Index + m.Length + 400);
                        string localBlock = outTxt.Substring(windowStart, windowEnd - windowStart);
                        string subPattern = $@"^\s*HKR\s*,\s*""{Regex.Escape(subk)}""\s*,\s*LogLevel\b";

                        if (Regex.IsMatch(localBlock, subPattern, RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                        {
                            return m.Value;
                        }

                        return $"{line}{nl}{indent}HKR,\"{subk}\",LogLevel,%REG_DWORD%,0x00000000{nl}";
                    });

                    return outTxt;
                }, log))
                {
                    changed++;
                    log($"[INF] Updated: {inf}", LogSeverity.Success);
                }
            }

            log($"Summary: {changed} .INF file(s) updated. NOTE: NV_DISP.CAT must be re-signed for signed driver loading.", LogSeverity.Warning);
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

            string[] subNames = { "NvcDispCorePlugin", "Watchdog" };
            foreach (string name in subNames)
            {
                SetTrackedRegistryValue($@"{localSystemBase}\{name}", "LogLevel", 0, RegistryValueKind.DWord, log);
            }

            string sessionSubKey = $@"{localSystemBase}\Watchdog\Session";
            string? currentParams = null;
            var paramKind = RegistryValueKind.String;
            using (var sessionKey = Registry.LocalMachine.OpenSubKey(sessionSubKey, writable: false))
            {
                // DoNotExpand matters: if it's REG_EXPAND_SZ we want the raw %vars%, not the expanded paths.
                if (sessionKey?.GetValue("Parameters", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string raw)
                {
                    currentParams = raw;
                    paramKind = sessionKey.GetValueKind("Parameters");
                }
            }

            if (currentParams != null)
            {
                string updatedParams = Regex.Replace(currentParams, WatchdogLogLevelPattern, WatchdogLogLevelReplacement);
                if (!string.Equals(currentParams, updatedParams, StringComparison.Ordinal))
                {
                    SetTrackedRegistryValue(sessionSubKey, "Parameters", updatedParams, paramKind, log);
                }
            }

            return true;
        }

        internal void RunTask10TelemetryEndpoint(List<string> roots, Action<string, LogSeverity> log)
        {
            int changed = 0;
            foreach (string f in EnumerateFilesSafe(roots, "NvTelemetry.json"))
            {
                if (UpdateTextFileIfChanged(f, txt =>
                    Regex.Replace(txt, @"prod\.otel\.kaizen\.nvidia\.com", "0.0.0.0", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), log))
                {
                    changed++;
                    log($"[URL] Updated: {f}", LogSeverity.Success);
                }
            }
            log($"Summary: {changed} NvTelemetry.json file(s) updated.", LogSeverity.Info);
        }
    }
}