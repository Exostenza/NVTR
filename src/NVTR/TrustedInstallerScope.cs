// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ServiceProcess;

namespace NvidiaTelemetryReducer
{
    // Windows didn't let go of the SYSTEM/TrustedInstaller rights. They end with TrustedInstallerThread, but something is
    // very wrong, so nothing per-item should swallow this: it stops the whole run (the services still start again).
    internal sealed class TrustedInstallerRevertException : Exception
    {
        public TrustedInstallerRevertException(string message) : base(message) { }
    }

    internal interface ITrustedInstallerScope : IDisposable
    {
        bool IsActive { get; }
    }

    /// <summary>
    /// Temporarily impersonates NT SERVICE\TrustedInstaller using a two-step
    /// Admin -> SYSTEM (winlogon.exe) -> TrustedInstaller hop so files inside
    /// C:\Windows\System32\DriverStore\FileRepository can be modified or deleted.
    /// </summary>
    internal sealed class TrustedInstallerScope : ITrustedInstallerScope
    {
        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
        private const uint TOKEN_QUERY = 0x0008;
        private const uint TOKEN_DUPLICATE = 0x0002;
        private const uint MAXIMUM_ALLOWED = 0x02000000;
        private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
        private const int SecurityImpersonation = 2;
        private const int TokenImpersonation = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID_AND_ATTRIBUTES
        {
            public LUID Luid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public LUID_AND_ATTRIBUTES Privileges;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(
            IntPtr tokenHandle,
            bool disableAllPrivileges,
            ref TOKEN_PRIVILEGES newState,
            uint bufferLength,
            IntPtr previousState,
            IntPtr returnLength);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DuplicateTokenEx(
            IntPtr existingToken,
            uint desiredAccess,
            IntPtr tokenAttributes,
            int impersonationLevel,
            int tokenType,
            out IntPtr newToken);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool ImpersonateLoggedOnUser(IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool RevertToSelf();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        private IntPtr _tiDupTokenHandle;
        // Two flags on purpose: after Step 1 the thread is already SYSTEM, even though we're not TI yet.
        // Dispose has to revert in that state too, or the thread stays SYSTEM for whatever runs next.
        private bool _revertNeeded;
        private bool _isTrustedInstaller;
        private bool _disposed;
        private Action<string, LogSeverity>? _log;

        public bool IsActive => _isTrustedInstaller;

        private TrustedInstallerScope() { }

        public static TrustedInstallerScope TryEnter(Action<string, LogSeverity> log) =>
            TryEnter(log, FindFirstProcess);

        // One winlogon per session: keep the first, dispose the rest so their handles don't wait for the GC.
        private static Process? FindFirstProcess(string name)
        {
            var all = Process.GetProcessesByName(name);
            for (int i = 1; i < all.Length; i++) all[i].Dispose();
            return all.Length > 0 ? all[0] : null;
        }

        internal static TrustedInstallerScope TryEnter(Action<string, LogSeverity> log, Func<string, Process?> findProcess)
        {
            var scope = new TrustedInstallerScope { _log = log };
            if (!Elevation.IsAdmin())
            {
                log("[TI] Administrator privileges are required to elevate to TrustedInstaller.", LogSeverity.Warning);
                return scope;
            }

            try
            {
                using (var current = Process.GetCurrentProcess())
                {
                    if (OpenProcessToken(current.Handle, TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out IntPtr procToken))
                    {
                        try { EnablePrivilegeOnToken(procToken, "SeDebugPrivilege"); }
                        finally { CloseHandle(procToken); }
                    }
                }

                EnsureTrustedInstallerServiceRunning();

                // Step 1: Hop to SYSTEM via winlogon.exe and enable SeDebugPrivilege on the SYSTEM token
                // Only DUPLICATE|QUERY on winlogon's own token: admins don't get ADJUST_PRIVILEGES on it
                // (SeDebug opens the process, not the token), so asking for more is Access Denied.
                // The privilege gets enabled on our duplicate instead, which we fully own.
                if (!TryImpersonateProcess(findProcess, "winlogon", TOKEN_DUPLICATE | TOKEN_QUERY,
                        enableDebugOnToken: true, out IntPtr sysDupToken, out string sysError))
                {
                    log($"[TI] Step 1 (SYSTEM) failed: {sysError}", LogSeverity.Warning);
                    return scope;
                }

                scope._revertNeeded = true;
                log("[TI] Step 1 succeeded (impersonating SYSTEM via winlogon).", LogSeverity.Info);

                try
                {
                    // Step 2: While running as SYSTEM with SeDebugPrivilege, duplicate TrustedInstaller with minimal rights
                    if (!TryImpersonateProcess(findProcess, "TrustedInstaller", TOKEN_DUPLICATE,
                            enableDebugOnToken: false, out IntPtr tiDupToken, out string tiError))
                    {
                        log($"[TI] Step 2 (TrustedInstaller) failed: {tiError}", LogSeverity.Warning);
                        scope.Dispose();
                        return scope;
                    }

                    scope._tiDupTokenHandle = tiDupToken;
                    scope._isTrustedInstaller = true;
                }
                finally
                {
                    CloseHandle(sysDupToken);
                }
            }
            catch (Exception ex) when (ex is not TrustedInstallerRevertException)
            {
                log($"[TI] Could not elevate to TrustedInstaller: {ex.Message}", LogSeverity.Warning);
                scope.Dispose();
            }

            return scope;
        }

        private static bool TryImpersonateProcess(
            Func<string, Process?> findProcess,
            string processName,
            uint openTokenAccess,
            bool enableDebugOnToken,
            out IntPtr dupToken,
            out string error)
        {
            dupToken = IntPtr.Zero;
            error = "";

            using var proc = findProcess(processName);
            if (proc == null)
            {
                error = $"{processName} process could not be located.";
                return false;
            }

            IntPtr procHandle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, proc.Id);
            if (procHandle == IntPtr.Zero)
            {
                procHandle = OpenProcess(PROCESS_QUERY_INFORMATION, false, proc.Id);
            }
            if (procHandle == IntPtr.Zero)
            {
                error = $"OpenProcess({processName}) failed (Win32 {Marshal.GetLastWin32Error()}).";
                return false;
            }

            IntPtr tokenHandle = IntPtr.Zero;
            bool impersonating = false;
            try
            {
                if (!OpenProcessToken(procHandle, openTokenAccess, out tokenHandle))
                {
                    error = $"OpenProcessToken({processName}) failed (Win32 {Marshal.GetLastWin32Error()}).";
                    return false;
                }

                if (!DuplicateTokenEx(
                        tokenHandle,
                        MAXIMUM_ALLOWED,
                        IntPtr.Zero,
                        SecurityImpersonation,
                        TokenImpersonation,
                        out dupToken))
                {
                    error = $"DuplicateTokenEx({processName}) failed (Win32 {Marshal.GetLastWin32Error()}).";
                    return false;
                }

                if (enableDebugOnToken)
                {
                    EnablePrivilegeOnToken(dupToken, "SeDebugPrivilege");
                }

                if (!ImpersonateLoggedOnUser(dupToken))
                {
                    error = $"ImpersonateLoggedOnUser({processName}) failed (Win32 {Marshal.GetLastWin32Error()}).";
                    return false;
                }

                impersonating = true;
                return true;
            }
            finally
            {
                // Any way out that isn't a successful impersonation (including a throw) drops the duplicated token.
                if (!impersonating && dupToken != IntPtr.Zero)
                {
                    CloseHandle(dupToken);
                    dupToken = IntPtr.Zero;
                }
                if (tokenHandle != IntPtr.Zero) CloseHandle(tokenHandle);
                CloseHandle(procHandle);
            }
        }

        private static void EnsureTrustedInstallerServiceRunning()
        {
            using var tiSvc = new ServiceController("TrustedInstaller");
            if (tiSvc.Status != ServiceControllerStatus.Running)
            {
                if (tiSvc.Status == ServiceControllerStatus.Stopped)
                {
                    tiSvc.Start();
                }
                tiSvc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
            }
        }

        private static void EnablePrivilegeOnToken(IntPtr token, string privilegeName)
        {
            if (LookupPrivilegeValue(null, privilegeName, out LUID luid))
            {
                var tp = new TOKEN_PRIVILEGES
                {
                    PrivilegeCount = 1,
                    Privileges = new LUID_AND_ATTRIBUTES
                    {
                        Luid = luid,
                        Attributes = SE_PRIVILEGE_ENABLED
                    }
                };
                AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _isTrustedInstaller = false;
            try
            {
                if (_revertNeeded)
                {
                    _revertNeeded = false;
                    if (!RevertToSelf())
                    {
                        int err = Marshal.GetLastWin32Error();
                        string msg = $"[TI] Couldn't drop the TrustedInstaller rights (RevertToSelf, Win32 {err}), so NVTR stopped here to be safe.";
                        _log?.Invoke(msg, LogSeverity.Error);
                        // Throw instead of carrying on: the run unwinds through Execute's finally and the services start again.
                        throw new TrustedInstallerRevertException(msg);
                    }
                }
            }
            finally
            {
                if (_tiDupTokenHandle != IntPtr.Zero)
                {
                    CloseHandle(_tiDupTokenHandle);
                    _tiDupTokenHandle = IntPtr.Zero;
                }
            }
        }
    }
}
