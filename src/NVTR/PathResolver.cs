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

        private const uint FileFlagOpenReparsePoint = 0x00200000;
        private const int ErrorFileNotFound = 2;
        private const int ErrorPathNotFound = 3;

        // The nearest part of the path that exists gets resolved, the rest (folders undo may have to create)
        // goes back on as written. Null if it can't be resolved: callers refuse then.
        internal static string? FinalPath(string path)
        {
            try
            {
                string current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                var tail = new Stack<string>();
                while (true)
                {
                    int error;
                    using (var handle = Open(current, FileFlagBackupSemantics))
                    {
                        if (!handle.IsInvalid)
                        {
                            string? resolved = Resolve(handle);
                            if (resolved == null) return null;
                            return tail.Count == 0 ? resolved : Path.Join(resolved, string.Join('\\', tail));
                        }
                        error = Marshal.GetLastPInvokeError();
                    }

                    // Only "not there" means walk up. Anything else (access denied, bad name, offline share) means
                    // we don't know where it leads.
                    if (error is not (ErrorFileNotFound or ErrorPathNotFound)) return null;

                    // Not found through the link, but the link itself is there: a dangling link, and a write
                    // through it would create its target, wherever that is.
                    using (var link = Open(current, FileFlagBackupSemantics | FileFlagOpenReparsePoint))
                    {
                        if (!link.IsInvalid) return null;
                        error = Marshal.GetLastPInvokeError();
                    }
                    if (error is not (ErrorFileNotFound or ErrorPathNotFound)) return null;

                    string? parent = Path.GetDirectoryName(current);
                    if (parent == null) return null;
                    tail.Push(Path.GetFileName(current));
                    current = parent;
                }
            }
            catch
            {
                return null;
            }
        }

        private static SafeFileHandle Open(string path, uint flags) =>
            CreateFileW(path, 0, FileShareAll, IntPtr.Zero, OpenExisting, flags, IntPtr.Zero);

        private static string? Resolve(SafeFileHandle handle)
        {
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
