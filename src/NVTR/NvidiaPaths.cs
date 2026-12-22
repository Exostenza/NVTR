// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NvidiaTelemetryReducer
{
    internal static class NvidiaPaths
    {
        internal static string[] NvidiaStaticDirs()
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

        internal static IEnumerable<string> EnumerateFilesSafe(IEnumerable<string> roots, string searchPattern)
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
    }
}
