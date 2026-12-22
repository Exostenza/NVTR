// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System.Collections.Generic;

namespace NvidiaTelemetryReducer
{
    internal static class TaskCatalog
    {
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
    }
}
