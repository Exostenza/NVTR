using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// Needs a real elevated process: the scope actually impersonates SYSTEM/TrustedInstaller.
// It only swaps the test thread's token and reverts, nothing on disk or in the registry changes.
public sealed class AdminFactAttribute : FactAttribute
{
    public AdminFactAttribute()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            Skip = "Needs an elevated test run (CI is elevated, a normal dev shell isn't).";
        }
    }
}

public sealed class TrustedInstallerScopeTests
{
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool RevertToSelf();

    private readonly List<string> _log = new();

    private void Log(string message, LogSeverity severity) => _log.Add($"{severity}: {message}");

    // NT SERVICE\TrustedInstaller. The impersonated user is SYSTEM, TI shows up as a group in the token.
    private const string TrustedInstallerSid = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    // null means the thread runs as the process token, i.e. no impersonation left behind
    private static string? ThreadImpersonating()
    {
        using var id = WindowsIdentity.GetCurrent(ifImpersonating: true);
        return id?.Name;
    }

    private void AssertLogged(string fragment) =>
        Assert.True(_log.Any(l => l.Contains(fragment)), $"Expected '{fragment}' in the log:\n{string.Join("\n", _log)}");

    [AdminFact]
    public void Enter_actually_reaches_trusted_installer()
    {
        try
        {
            using var scope = TrustedInstallerScope.TryEnter(Log);

            Assert.True(scope.IsActive, string.Join("\n", _log));
            using var id = WindowsIdentity.GetCurrent(ifImpersonating: true);
            Assert.NotNull(id);
            Assert.Contains(id!.Groups!, g => g.Value == TrustedInstallerSid);
        }
        finally
        {
            RevertToSelf();
        }
    }

    [AdminFact]
    public void Enter_and_dispose_leaves_thread_as_before()
    {
        try
        {
            using (TrustedInstallerScope.TryEnter(Log)) { }

            Assert.Null(ThreadImpersonating());
        }
        finally
        {
            RevertToSelf();
        }
    }

    [AdminFact]
    public void Failure_after_system_hop_still_reverts()
    {
        try
        {
            Process? Find(string name) => name == "TrustedInstaller"
                ? throw new InvalidOperationException("boom")
                : Process.GetProcessesByName(name).FirstOrDefault();

            using var scope = TrustedInstallerScope.TryEnter(Log, Find);

            AssertLogged("Step 1 succeeded");
            Assert.False(scope.IsActive);
            Assert.Null(ThreadImpersonating());
        }
        finally
        {
            RevertToSelf();
        }
    }

    [AdminFact]
    public void Step_two_failure_reverts_before_returning()
    {
        try
        {
            Process? Find(string name) => name == "TrustedInstaller"
                ? null
                : Process.GetProcessesByName(name).FirstOrDefault();

            using var scope = TrustedInstallerScope.TryEnter(Log, Find);

            AssertLogged("Step 2 (TrustedInstaller) failed");
            Assert.False(scope.IsActive);
            Assert.Null(ThreadImpersonating());
        }
        finally
        {
            RevertToSelf();
        }
    }
}
