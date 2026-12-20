// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NvidiaTelemetryReducer
{
    // Where a path really ends up once every junction, symlink and mounted folder on it is followed.
    internal static class PathResolver
    {
        private const uint FileShareAll = 0x1 | 0x2 | 0x4; // read, write, delete
        private const uint OpenExisting = 3;
        private const uint FileFlagBackupSemantics = 0x02000000; // needed to open a folder
        private const uint VolumeNameDos = 0x0;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFileW(
            string fileName,
            uint desiredAccess,
            uint shareMode,
            IntPtr securityAttributes,
            uint creationDisposition,
            uint flagsAndAttributes,
            IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, char[] path, uint pathLength, uint flags);

        // The nearest part of the path that exists gets resolved, the rest (folders undo may have to create)
        // goes back on as written. Null if it can't be resolved: callers refuse then.
        internal static string? FinalPath(string path)
        {
            try
            {
                string current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                var tail = new Stack<string>();
                // Exists doesn't follow links, so a dangling one counts as existing and then fails to open below.
                while (!File.Exists(current) && !Directory.Exists(current))
                {
                    string? parent = Path.GetDirectoryName(current);
                    if (parent == null) return null;
                    tail.Push(Path.GetFileName(current));
                    current = parent;
                }

                string? resolved = Resolve(current);
                if (resolved == null) return null;
                return tail.Count == 0 ? resolved : Path.Join(resolved, string.Join('\\', tail));
            }
            catch
            {
                return null;
            }
        }

        private static string? Resolve(string existing)
        {
            using var handle = CreateFileW(existing, 0, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
            if (handle.IsInvalid) return null;

            var buffer = new char[512];
            uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, VolumeNameDos);
            if (length >= buffer.Length)
            {
                buffer = new char[length + 1];
                length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, VolumeNameDos);
            }
            if (length == 0 || length >= buffer.Length) return null;

            string final = new(buffer, 0, (int)length);
            if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + final[8..];
            if (final.StartsWith(@"\\?\", StringComparison.Ordinal)) return final[4..];
            return final;
        }
    }
}
