// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System.Collections.Generic;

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
        public string LastAppVersion { get; set; } = AppInfo.AppVersion;
        public TargetScope Scope { get; set; } = TargetScope.AfterInstallOnly;
        public string PreInstallPath { get; set; } = "";
        public PluginCleanupMode PluginMode { get; set; } = PluginCleanupMode.DisableLoadOnly;
        // Named Keep (not Stop) so the "StopNvTopps": false that 0.0.6 saved for everyone is just ignored.
        public bool KeepNvTopps { get; set; }
        // The driver NVTR last ran on, or the one the user said no to. null after an undo: nothing to apply again.
        public string? LastDriver { get; set; }
        public Dictionary<string, bool> TaskEnabledStates { get; set; } = TaskCatalog.GetDefaultTaskEnabledMap();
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
        public RunCounts Counts { get; set; } = new();
        public int TasksExecuted { get; set; }
        public int TasksSkipped { get; set; }
    }
}
