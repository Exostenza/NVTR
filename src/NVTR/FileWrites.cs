// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System.IO;

namespace NvidiaTelemetryReducer
{
    internal static class FileWrites
    {
        // In place on purpose. Swapping in a temp file would survive a power cut better, but the new file can end up
        // with another owner or permissions and it breaks hard links, which is worse inside DriverStore.
        // If the write fails halfway (disk full, say) the old bytes go back.
        public static void Overwrite(string path, byte[] bytes, byte[] oldBytes)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
            try
            {
                WriteAll(stream, bytes);
            }
            catch
            {
                try { WriteAll(stream, oldBytes); } catch { }
                throw;
            }
        }

        // Fails if the file is already there, and doesn't leave half a file behind.
        public static void Create(string path, byte[] bytes)
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                WriteAll(stream, bytes);
            }
            catch
            {
                stream.Dispose();
                try { File.Delete(path); } catch { }
                throw;
            }
        }

        private static void WriteAll(FileStream stream, byte[] bytes)
        {
            stream.Position = 0;
            stream.Write(bytes, 0, bytes.Length);
            stream.SetLength(bytes.Length);
            stream.Flush(flushToDisk: true);
        }
    }
}
