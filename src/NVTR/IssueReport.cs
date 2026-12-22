// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace NvidiaTelemetryReducer
{
    internal static class IssueReport
    {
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

        public static string BuildIssueReport(
            IEnumerable<TaskItem> tasks,
            string sessionId,
            string sessionBackup,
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
            sb.AppendLine(CultureInfo.InvariantCulture, $"{AppInfo.AppName} {AppInfo.AppVersion} — Issue Diagnostic Report");
            sb.AppendLine("================================================================================");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Generated (24h):   {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"App Version:       {AppInfo.AppVersion}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"GitHub:            {AppInfo.GitHubUrl}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Guru3D Thread:     {AppInfo.Guru3DUrl}");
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
            sb.AppendLine(CultureInfo.InvariantCulture, $"Windows Details:   {SystemInfo.ReadWindowsBuildInfo()}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"64-bit OS / Proc:  {Environment.Is64BitOperatingSystem} / {Environment.Is64BitProcess}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Runtime:           {RuntimeInformation.FrameworkDescription}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Process Arch:      {RuntimeInformation.ProcessArchitecture}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Admin Privileges:  {(Elevation.IsAdmin() ? "YES" : "NO")}");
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
                    var preDirs = NvidiaPaths.GetPreInstallDisplayDriverDirs(preInstallPath);
                    sb.AppendLine(CultureInfo.InvariantCulture, $"Display.Driver #:  {preDirs.Count}");
                }
            }
            sb.AppendLine("Tasks:");
            foreach (var t in tasks)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  #{t.Id,-2} [{(t.Enabled ? "ON " : "OFF")}] {t.ScopeTag,-11} (Admin:{(t.RequiresAdmin ? "Y" : "N")}) {t.Name}");
            }
            sb.AppendLine();

            string settingsPath = SettingsStore.GetSettingsFilePath();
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
                foreach (string line in SystemInfo.ReadNvidiaDriverInfo())
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"  {line}");
                }

                sb.AppendLine("Services:");
                foreach (string svc in NvidiaServiceControl.NvidiaServices)
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"  {svc}: {NvidiaServiceControl.GetServiceStatus(svc)}");
                }

                sb.AppendLine("Detected After-Install Directories:");
                var afterRoots = NvidiaPaths.GetAfterInstallRoots();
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
            sb.AppendLine(CultureInfo.InvariantCulture, $"SessionId:         {sessionId}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"SessionBackup:     {MaybeScrub(sessionBackup)}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"Session Exists:    {(Directory.Exists(sessionBackup) ? "YES" : "NO")}");
            if (Directory.Exists(sessionBackup))
            {
                string filesDir = Path.Combine(sessionBackup, "files");
                string regDir = Path.Combine(sessionBackup, "reg");
                sb.AppendLine(CultureInfo.InvariantCulture, $"Backed-up Files:   {CountFilesSafe(filesDir)}");
                sb.AppendLine(CultureInfo.InvariantCulture, $"Backed-up Regs:    {CountFilesSafe(regDir)}");
            }
            sb.AppendLine();

            sb.AppendLine("--- CURRENT SESSION ACTIVITY LOG ---");
            sb.AppendLine(string.IsNullOrWhiteSpace(sessionLogText) ? "(empty)" : MaybeScrub(sessionLogText.TrimEnd()));
            sb.AppendLine();

            string logPath = LogFile.GetDefaultLogFilePath();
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

        internal static List<string> ReadManagedRegistrySnapshot()
        {
            var lines = new List<string>();
            const string svcBase = @"SYSTEM\CurrentControlSet\Services\NVDisplay.ContainerLocalSystem";
            const string localBase = svcBase + @"\Parameters\LocalSystem";

            string[] pluginNames = { "_NvGSTPlugin", "_NvTopps", "_DisplayDriverRAS" };
            foreach (string root in PluginRegistry.PluginRegistryRoots)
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
    }
}
