// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;

namespace NvidiaTelemetryReducer
{
    internal static class SystemInfo
    {
        // Windows 11 still says "Windows 10" in ProductName. Build 22000 is the first 11 build.
        internal static string FixWindowsProductName(string product, string build)
        {
            if (int.TryParse(build, out int b) && b >= 22000 && product.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase))
            {
                return "Windows 11" + product["Windows 10".Length..];
            }
            return product;
        }

        internal static string ReadWindowsBuildInfo()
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

        internal static List<string> ReadNvidiaDriverInfo()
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
    }
}
