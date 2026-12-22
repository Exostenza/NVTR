// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;

namespace NvidiaTelemetryReducer
{
    internal static class PluginRegistry
    {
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

        // _NvTopps is in the guide, so it's stopped by default. Side effects in NVIDIA App: Automatic Tuning never
        // finishes loading, and the Performance tab shows N/A for ~10 s. Users can keep it running.
        internal static string[] PluginsToStop(bool stopNvTopps) => stopNvTopps
            ? new[] { "_NvGSTPlugin", "_NvTopps", "_DisplayDriverRAS" }
            : new[] { "_NvGSTPlugin", "_DisplayDriverRAS" };
    }
}
