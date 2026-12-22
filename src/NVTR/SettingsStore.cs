// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NvidiaTelemetryReducer
{
    internal static class SettingsStore
    {
        internal static readonly JsonSerializerOptions SettingsJsonOptions = new()
        {
            WriteIndented = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Converters = { new JsonStringEnumConverter() }
        };

        public static string GetSettingsFilePath() => Path.Combine(DataPaths.DataRoot, "settings.json");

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
                    LogFile.TryAppendRawLogLine($"[WARN] {warning}");
                    return new AppSettings();
                }

                var defaults = TaskCatalog.GetDefaultTaskEnabledMap();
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
                LogFile.TryAppendRawLogLine($"[WARN] {warning}");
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
                string dir = Path.GetDirectoryName(path) ?? DataPaths.DataRoot;
                Directory.CreateDirectory(dir);

                settings.LastAppVersion = AppInfo.AppVersion;
                string json = JsonSerializer.Serialize(settings, SettingsJsonOptions);
                File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tempPath, path, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                error = $"Failed to save settings to '{path}': {ex.Message}";
                LogFile.TryAppendRawLogLine($"[WARN] {error}");
                try
                {
                    if (File.Exists(tempPath)) File.Delete(tempPath);
                }
                catch { }
                return false;
            }
        }
    }
}
