// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace NvidiaTelemetryReducer
{
    internal static class LogFile
    {
        private const long MaxLogFileBytes = 2 * 1024 * 1024;
        private static readonly object LogLock = new();

        public static string GetDefaultLogFilePath() => Path.Combine(DataPaths.DataRoot, "nvtr.log");

        public static void TryAppendRawLogLine(string message)
        {
            try
            {
                lock (LogLock)
                {
                    string logPath = GetDefaultLogFilePath();
                    string dir = Path.GetDirectoryName(logPath) ?? DataPaths.DataRoot;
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
    }
}
