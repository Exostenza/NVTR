// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace NvidiaTelemetryReducer
{
    // Only one NVTR at a time: two would stop/start the same NVIDIA services and write the same changes.json.
    internal sealed class SingleInstance : IDisposable
    {
        public const string MutexName = @"Local\NVTR.NvidiaTelemetryReducer";

        private readonly Mutex _mutex;

        private SingleInstance(Mutex mutex) => _mutex = mutex;

        // Null if another NVTR already holds the name.
        public static SingleInstance? TryAcquire(string name)
        {
            var mutex = new Mutex(false, name, out bool createdNew);
            if (createdNew) return new SingleInstance(mutex);
            mutex.Dispose();
            return null;
        }

        public void Dispose() => _mutex.Dispose();

        // Brings the NVTR that's already running to the front, so starting it again isn't a silent no-op.
        public static void ActivateOtherInstance()
        {
            using var current = Process.GetCurrentProcess();
            foreach (var p in Process.GetProcessesByName(current.ProcessName))
            {
                using (p)
                {
                    if (p.Id == current.Id || p.MainWindowHandle == IntPtr.Zero) continue;
                    if (IsIconic(p.MainWindowHandle)) ShowWindow(p.MainWindowHandle, SwRestore);
                    SetForegroundWindow(p.MainWindowHandle);
                    return;
                }
            }
        }

        private const int SwRestore = 9;

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr hWnd);
    }
}
