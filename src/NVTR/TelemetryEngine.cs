// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace NvidiaTelemetryReducer
{
    internal sealed class TelemetryEngine
    {
        public string SessionId { get; } = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        public string BackupRoot { get; }
        public string SessionBackup { get; }

        public List<TaskItem> Tasks { get; } = TaskCatalog.CreateDefaultTasks();

        public LedgerStore Ledger { get; }

        internal ChangeWriter Writer { get; }

        private string _activePreInstallPath = "";
        private string? _preInstallRefusal;
        private TargetScope _activeScope = TargetScope.AfterInstallOnly;
        private PluginCleanupMode _activePluginMode = PluginCleanupMode.DisableLoadOnly;
        private bool _activeStopNvTopps;

        private readonly Func<UndoTargets> _undoTargets;
        private readonly string _driverStoreRoot;
        private readonly RegistryKey _hive;
        private readonly UndoRunner _undo;

        public TelemetryEngine() : this(DataPaths.BackupRoot, new LedgerStore(DataPaths.LedgerPath)) { }

        internal TelemetryEngine(
            string backupRoot,
            LedgerStore ledger,
            Func<Action<string, LogSeverity>, ITrustedInstallerScope>? enterTrustedInstaller = null,
            Func<UndoTargets>? undoTargets = null,
            string? driverStoreRoot = null,
            Func<bool>? isAdmin = null,
            RegistryKey? hive = null)
        {
            BackupRoot = backupRoot;
            SessionBackup = Path.Combine(BackupRoot, SessionId);
            Ledger = ledger;
            _undoTargets = undoTargets ?? DefaultUndoTargets;
            _driverStoreRoot = Path.GetFullPath(driverStoreRoot ?? Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository"));
            _hive = hive ?? Registry.LocalMachine;
            var enterTi = enterTrustedInstaller ?? TrustedInstallerScope.TryEnter;
            Writer = new ChangeWriter(SessionId, SessionBackup, Ledger, enterTi,
                IsDriverStorePath, IsLiveSystemPath, isAdmin ?? Elevation.IsAdmin, _hive);
            _undo = new UndoRunner(Ledger, enterTi, _undoTargets, IsDriverStorePath, _hive);
        }

        private UndoTargets DefaultUndoTargets()
        {
            // Static NVIDIA folders whether they exist right now or not (undo may need to recreate a deleted file),
            // plus the DriverStore packages that are NVIDIA display drivers today.
            var live = NvidiaPaths.NvidiaStaticDirs()
                .Concat(NvidiaPaths.GetAfterInstallRoots().Where(IsDriverStorePath))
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

        public void ApplyTaskStates(Dictionary<string, bool> states)
        {
            var defaults = TaskCatalog.GetDefaultTaskEnabledMap();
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
            ApplyTaskStates(TaskCatalog.GetDefaultTaskEnabledMap());
        }

        public Dictionary<string, bool> SnapshotTaskStates()
        {
            return Tasks.ToDictionary(t => t.Id, t => t.Enabled);
        }

        // By prefix against the real DriverStore, both as written and where the path really lands: a path that
        // merely contains "\System32\DriverStore\..." (say, under a user-writable NVIDIA folder), or one whose
        // junction leads into or out of DriverStore, must never get TrustedInstaller rights.
        private bool IsDriverStorePath(string path) =>
            UndoPlanner.IsReallyUnder(path, _driverStoreRoot, PathResolver.FinalPath);

        public RunSummary Execute(RunOptions options, Action<string, LogSeverity> log)
        {
            Writer.BeginRun();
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

            // Also before anything gets touched: if the ledger can't be used, none of this run could be undone.
            Ledger.Load();

            var roots = GetActiveRoots();

            log($"Session started — {AppInfo.AppName} {AppInfo.AppVersion} (Scope: {options.Scope}, Task #6 Mode: {options.PluginMode}, _NvTopps: {(options.StopNvTopps ? "stopped" : "kept running")})", LogSeverity.Header);
            log($"Backup directory: {SessionBackup}", LogSeverity.Info);

            bool touchLiveSystem = options.Scope is TargetScope.AfterInstallOnly or TargetScope.Both;
            List<string> stoppedServices = new();

            if (touchLiveSystem && Elevation.IsAdmin())
            {
                // Running NVIDIA services can lock driver/container files during modification.
                stoppedServices = NvidiaServiceControl.StopNvidiaServices(log);
            }

            try
            {
                foreach (var t in options.SelectedTasks)
                {
                    log($"--- Running #{t.Id}: {t.Name} ---", LogSeverity.Header);
                    Writer.ActiveTaskId = t.Id;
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
                Writer.ActiveTaskId = "";
                if (stoppedServices.Count > 0)
                {
                    summary.ServicesRestarted = NvidiaServiceControl.StartNvidiaServices(log, stoppedServices);
                }
            }

            summary.LiveSystemModified = Writer.LiveSystemModified;
            log($"Completed. Tasks run: {summary.TasksExecuted}, skipped: {summary.TasksSkipped}. Backups: {SessionBackup}", LogSeverity.Header);
            if (summary.LiveSystemModified)
            {
                log("Heads up: a driver or NVIDIA App update puts these files back. Run NVTR again after updating either.", LogSeverity.Info);
            }
            if (_activeStopNvTopps && _activeScope != TargetScope.PreInstallOnly && options.SelectedTasks.Any(t => t.Id == "6"))
            {
                log("Heads up: with _NvTopps stopped (#6), NVIDIA App's Automatic Tuning never finishes loading and the Performance tab takes about 10 seconds to show its numbers. If you use Automatic Tuning, you can keep _NvTopps running from #6.", LogSeverity.Info);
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
                foreach (string r in NvidiaPaths.GetAfterInstallRoots())
                {
                    roots.Add(r);
                }
            }

            return roots.ToList();
        }

        private bool IsLiveSystemPath(string filePath) => IsLiveSystemPath(filePath, _activeScope, _activePreInstallPath);

        internal static bool IsLiveSystemPath(string filePath, TargetScope scope, string preInstallPath)
        {
            // The UI passes whatever is still in the pre-install box, even when this run doesn't use it.
            if (scope == TargetScope.AfterInstallOnly) return true;

            string full = Path.GetFullPath(filePath);
            if (!string.IsNullOrWhiteSpace(preInstallPath) && Directory.Exists(preInstallPath))
            {
                string preFull = Path.GetFullPath(preInstallPath).TrimEnd('\\') + "\\";
                if (full.StartsWith(preFull, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            return true;
        }

        public UndoSummary UndoAllTrackedChanges(Action<string, LogSeverity> log)
        {
            bool touchesLiveSystem = Ledger.Load().Changes.Any(c => !c.Reverted && c.IsLiveSystem);
            List<string> stoppedServices = new();
            if (touchesLiveSystem && Elevation.IsAdmin())
            {
                // Same reason as apply: the containers keep some of these files locked.
                stoppedServices = NvidiaServiceControl.StopNvidiaServices(log);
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
                    summary.ServicesRestarted = NvidiaServiceControl.StartNvidiaServices(log, stoppedServices);
                }
            }
            return summary;
        }

        public HistoryReport CheckHistory() => _undo.CheckEntries();

        internal UndoSummary UndoEntries(Action<string, LogSeverity> log) => _undo.UndoEntries(log);

        internal void RunTask1Conf(List<string> roots, Action<string, LogSeverity> log)
        {
            int changed = 0;
            foreach (string f in NvidiaPaths.EnumerateFilesSafe(roots, "*.conf"))
            {
                if (Writer.UpdateTextFileIfChanged(f, TextEdits.Conf, log))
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
            foreach (string f in NvidiaPaths.EnumerateFilesSafe(roots, "*.json"))
            {
                if (Writer.UpdateTextFileIfChanged(f, txt => TextEdits.Json(txt, f), log))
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
            foreach (string f in NvidiaPaths.EnumerateFilesSafe(roots, "*.nvi"))
            {
                if (Writer.UpdateTextFileIfChanged(f, TextEdits.Nvi, log))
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
            foreach (string f in NvidiaPaths.EnumerateFilesSafe(roots, "arguments.txt"))
            {
                if (!f.Contains("Display.NvContainer", StringComparison.OrdinalIgnoreCase)) continue;
                if (Writer.UpdateTextFileIfChanged(f, TextEdits.Arguments, log))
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

            var postRoots = NvidiaPaths.GetAfterInstallRoots();
            int removed = 0;

            foreach (string f in NvidiaPaths.EnumerateFilesSafe(postRoots, "McpServerPlugin.dll"))
            {
                string parent = Path.GetDirectoryName(f) ?? "";
                if (parent.EndsWith(@"Plugins\aiuser", StringComparison.OrdinalIgnoreCase) && Writer.TryDeleteFile(f, log))
                {
                    removed++;
                    log($"[MCP] Removed: {f}", LogSeverity.Success);
                }
            }

            foreach (string f in NvidiaPaths.EnumerateFilesSafe(postRoots, "NvAppMcpServer.exe"))
            {
                string parent = Path.GetDirectoryName(f) ?? "";
                if (parent.EndsWith(@"\McpServer", StringComparison.OrdinalIgnoreCase) && Writer.TryDeleteFile(f, log))
                {
                    removed++;
                    log($"[MCP] Removed: {f}", LogSeverity.Success);
                }
            }

            log($"Summary: {removed} MCP file(s) removed.", LogSeverity.Info);
            return true;
        }

        internal bool RunTask6DriverTelemetryPlugins(Action<string, LogSeverity> log)
        {
            if (_activeScope == TargetScope.PreInstallOnly)
            {
                log("[SKIP] Task 6 applies post-install only.", LogSeverity.Warning);
                return false;
            }

            string[] baseNames = PluginRegistry.PluginsToStop(_activeStopNvTopps);
            if (!_activeStopNvTopps && NvToppsIsStopped())
            {
                log("[WARN] _NvTopps is still stopped from an earlier run. " +
                    "To get it running again, undo all changes and then apply again.", LogSeverity.Warning);
            }

            if (_activePluginMode is PluginCleanupMode.DisableLoadOnly or PluginCleanupMode.Both)
            {
                using var serviceKey = _hive.OpenSubKey(PluginRegistry.ContainerServiceKey);
                if (serviceKey == null)
                {
                    log($"[WARN] Service key HKLM\\{PluginRegistry.ContainerServiceKey} not found.", LogSeverity.Warning);
                }
                else
                {
                    foreach (string regRoot in PluginRegistry.PluginRegistryRoots)
                    {
                        // Session isn't there on a stock install, so it gets created; the other two always exist
                        // when the driver is installed, and if they don't something's off, so skip them.
                        using var parentKey = _hive.OpenSubKey(regRoot);
                        if (parentKey == null && regRoot != PluginRegistry.SessionConfigKey) continue;

                        foreach (string name in baseNames)
                        {
                            Writer.SetTrackedRegistryValue($@"{regRoot}\{name}", "DisableLoad", 1, RegistryValueKind.DWord, log);
                        }
                    }
                }
            }

            if (_activePluginMode is PluginCleanupMode.DeleteDllsOnly or PluginCleanupMode.Both)
            {
                var postRoots = NvidiaPaths.GetAfterInstallRoots();
                int deleted = 0;
                foreach (string name in baseNames)
                {
                    foreach (string f in NvidiaPaths.EnumerateFilesSafe(postRoots, $"{name}.dll"))
                    {
                        if (Writer.TryDeleteFile(f, log))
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

        private bool NvToppsIsStopped() => PluginRegistry.PluginRegistryRoots.Any(root =>
        {
            using var key = _hive.OpenSubKey($@"{root}\_NvTopps");
            return key?.GetValue("DisableLoad") is 1;
        });

        private bool RunTask7InfPatch(Action<string, LogSeverity> log)
        {
            if (_activeScope == TargetScope.AfterInstallOnly || string.IsNullOrWhiteSpace(_activePreInstallPath))
            {
                log("[SKIP] Task 7 applies pre-install only. Set a Pre-Install folder first.", LogSeverity.Warning);
                return false;
            }

            var driverDirs = NvidiaPaths.GetPreInstallDisplayDriverDirs(_activePreInstallPath);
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
            foreach (string inf in NvidiaPaths.EnumerateFilesSafe(driverDirs, "*.inf"))
            {
                if (Writer.UpdateTextFileIfChanged(inf, TextEdits.Inf, log))
                {
                    changed++;
                    log($"[INF] Updated: {inf}", LogSeverity.Success);
                }
            }

            log($"Summary: {changed} .INF file(s) updated. NOTE: NV_DISP.CAT must be re-signed for signed driver loading.", LogSeverity.Warning);
            return true;
        }

        internal bool RunTask9PostInstallRegistry(Action<string, LogSeverity> log)
        {
            if (_activeScope == TargetScope.PreInstallOnly)
            {
                log("[SKIP] Task 9 applies post-install only.", LogSeverity.Warning);
                return false;
            }

            const string localSystemBase = @"SYSTEM\CurrentControlSet\Services\NVDisplay.ContainerLocalSystem\Parameters\LocalSystem";
            using var baseKey = _hive.OpenSubKey(localSystemBase);
            if (baseKey == null)
            {
                log($"[WARN] Registry base HKLM\\{localSystemBase} not found.", LogSeverity.Warning);
                return false;
            }

            string[] subNames = { "NvcDispCorePlugin", "Watchdog" };
            foreach (string name in subNames)
            {
                Writer.SetTrackedRegistryValue($@"{localSystemBase}\{name}", "LogLevel", 0, RegistryValueKind.DWord, log);
            }

            string sessionSubKey = $@"{localSystemBase}\Watchdog\Session";
            string? currentParams = null;
            var paramKind = RegistryValueKind.String;
            using (var sessionKey = _hive.OpenSubKey(sessionSubKey, writable: false))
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
                string updatedParams = TextEdits.WatchdogParameters(currentParams);
                if (!string.Equals(currentParams, updatedParams, StringComparison.Ordinal))
                {
                    Writer.SetTrackedRegistryValue(sessionSubKey, "Parameters", updatedParams, paramKind, log);
                }
            }

            return true;
        }

        internal void RunTask10TelemetryEndpoint(List<string> roots, Action<string, LogSeverity> log)
        {
            int changed = 0;
            foreach (string f in NvidiaPaths.EnumerateFilesSafe(roots, "NvTelemetry.json"))
            {
                if (Writer.UpdateTextFileIfChanged(f, TextEdits.TelemetryEndpoint, log))
                {
                    changed++;
                    log($"[URL] Updated: {f}", LogSeverity.Success);
                }
            }
            log($"Summary: {changed} NvTelemetry.json file(s) updated.", LogSeverity.Info);
        }
    }
}