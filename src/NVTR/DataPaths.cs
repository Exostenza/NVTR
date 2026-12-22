// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.IO;

namespace NvidiaTelemetryReducer
{
    internal static class DataPaths
    {
        private const string AppFolderName = "NvidiaTelemetryReducer";
        private const string LegacyTempFolderName = "NvidiaLogReducer_Backup";
        private const string PartialSuffix = ".partial";

        private static string? _dataRoot;
        private static string? _legacyTempBackupRoot;

        public static string DataRoot => _dataRoot ?? throw NotInitialized();
        public static string BackupRoot => Path.Combine(DataRoot, "backups");
        public static string LedgerPath => Path.Combine(DataRoot, "changes.json");
        public static string StoppedServicesPath => Path.Combine(DataRoot, "services-stopped.txt");

        // v0.0.3 and v0.0.4 kept backups here, where Windows cleanup can wipe them.
        public static string LegacyTempBackupRoot => _legacyTempBackupRoot ?? throw NotInitialized();

        public static void Initialize(string localAppData, string tempPath)
        {
            _dataRoot = Path.Combine(localAppData, AppFolderName);
            _legacyTempBackupRoot = Path.Combine(tempPath, LegacyTempFolderName);
        }

        public static int MigrateLegacyTempBackups()
        {
            if (!Directory.Exists(LegacyTempBackupRoot)) return 0;

            int copied = 0;
            foreach (string sessionDir in Directory.EnumerateDirectories(LegacyTempBackupRoot))
            {
                // %TEMP% is writable without admin and we copy out of it elevated, so a junction here
                // would let anything copy protected files into a folder the user can read.
                if (IsReparsePoint(sessionDir)) continue;

                string sessionId = Path.GetFileName(sessionDir);
                string dest = Path.Combine(BackupRoot, sessionId);
                if (Directory.Exists(dest)) continue;

                // Copy into a .partial folder and rename at the end, so a crash halfway
                // never leaves something that looks like a finished session.
                string partial = dest + PartialSuffix;
                if (Directory.Exists(partial))
                {
                    Directory.Delete(partial, recursive: true);
                }

                CopyDirectory(sessionDir, partial);
                Directory.Move(partial, dest);
                copied++;
            }
            return copied;
        }

        private static void CopyDirectory(string source, string dest)
        {
            Directory.CreateDirectory(dest);
            foreach (string file in Directory.EnumerateFiles(source))
            {
                if (IsReparsePoint(file)) continue;
                File.Copy(file, Path.Combine(dest, Path.GetFileName(file)));
            }
            foreach (string dir in Directory.EnumerateDirectories(source))
            {
                if (IsReparsePoint(dir)) continue;
                CopyDirectory(dir, Path.Combine(dest, Path.GetFileName(dir)));
            }
        }

        internal static bool IsReparsePoint(string path) =>
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

        private static InvalidOperationException NotInitialized() =>
            new("DataPaths.Initialize has to run before anything touches the data folder.");
    }
}
