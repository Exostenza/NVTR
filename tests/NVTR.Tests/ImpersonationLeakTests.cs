// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System.Runtime.InteropServices;
using System.Security.Principal;
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// Impersonates for real, but only the user running the tests, so it doesn't need an elevated run.
// What matters is that whatever happens in there, the thread that asked never ends up impersonating.
public sealed class ImpersonationLeakTests : IDisposable
{
    private const string Package = @"DriverStore\FileRepository\nv_dispi.inf_amd64_x";

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ImpersonateSelf(int level);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool RevertToSelf();

    private sealed class SelfScope(bool revertWorks, bool active = true) : ITrustedInstallerScope
    {
        public bool IsActive => active;
        public void Dispose()
        {
            if (!revertWorks) throw new TrustedInstallerRevertException("RevertToSelf failed");
            Assert.True(RevertToSelf());
        }
    }

    private readonly TempDir _tmp = new();
    private readonly LedgerStore _ledger;
    private readonly List<string> _log = new();
    private bool _loggedImpersonating;
    private bool _entered;

    public ImpersonationLeakTests() => _ledger = new LedgerStore(_tmp.Combine("data", "changes.json"));

    public void Dispose()
    {
        RevertToSelf();
        _tmp.Dispose();
    }

    private static bool Impersonating()
    {
        using var id = WindowsIdentity.GetCurrent(ifImpersonating: true);
        return id != null;
    }

    private void Log(string message, LogSeverity severity)
    {
        _loggedImpersonating |= Impersonating();
        _log.Add($"{severity}: {message}");
    }

    private TelemetryEngine NewEngine(bool revertWorks, bool active = true) => new(_tmp.Combine("data", "backups"), _ledger,
        log =>
        {
            Assert.True(ImpersonateSelf(2));
            Assert.True(Impersonating());
            _entered = true;
            log("[TI] in", LogSeverity.Info);
            return new SelfScope(revertWorks, active);
        },
        () => new UndoTargets(_tmp.Combine("data", "backups"), new[] { _tmp.Combine(Package) }, new[] { _tmp.Combine("Windows") }),
        driverStoreRoot: _tmp.Combine(@"DriverStore\FileRepository"),
        isAdmin: () => true);

    private string DriverFile(string text = "{ \"LogLevel\": 4 }") => _tmp.WriteFile(Package + @"\a.conf", text);

    private void Apply(TelemetryEngine engine) =>
        engine.RunTask1Conf(new List<string> { _tmp.Combine(@"DriverStore\FileRepository") }, Log);

    [Fact]
    public void Apply_with_a_failed_revert_leaves_the_calling_thread_clean()
    {
        string file = DriverFile();

        Assert.Throws<TrustedInstallerRevertException>(() => Apply(NewEngine(revertWorks: false)));

        Assert.True(_entered);
        Assert.False(Impersonating());
        Assert.False(_loggedImpersonating);
        Assert.Equal("{ \"LogLevel\": 0 }", File.ReadAllText(file));
        Assert.Single(_ledger.Load().Changes);
    }

    [Fact]
    public void Undo_with_a_failed_revert_leaves_the_calling_thread_clean()
    {
        string file = DriverFile();
        Apply(NewEngine(revertWorks: true));

        Assert.Throws<TrustedInstallerRevertException>(() => NewEngine(revertWorks: false).UndoEntries(Log));

        Assert.False(Impersonating());
        Assert.False(_loggedImpersonating);
        Assert.Equal("{ \"LogLevel\": 4 }", File.ReadAllText(file));
        // The next undo sees it's already back.
        Assert.Equal(1, NewEngine(revertWorks: true).UndoEntries(Log).AlreadyOriginal);
    }

    [Fact]
    public void Nothing_is_logged_while_impersonating()
    {
        DriverFile();
        Apply(NewEngine(revertWorks: true));
        Assert.Equal(1, NewEngine(revertWorks: true).UndoEntries(Log).Restored);

        Assert.False(_loggedImpersonating);
        Assert.Equal(2, _log.Count(l => l.Contains("[TI] in")));
    }

    [Fact]
    public void Undo_without_the_rights_restores_nothing()
    {
        string file = DriverFile();
        Apply(NewEngine(revertWorks: true));

        Assert.Equal(1, NewEngine(revertWorks: true, active: false).UndoEntries(Log).Failed);

        Assert.Equal("{ \"LogLevel\": 0 }", File.ReadAllText(file));
        Assert.Contains(_log, l => l.Contains("couldn't get TrustedInstaller rights"));
    }

    [Fact]
    public void Write_and_revert_failing_together_logs_both()
    {
        var ex = Assert.Throws<TrustedInstallerRevertException>(() => TrustedInstallerThread.Run(
            _ => new SelfScope(revertWorks: false), Log, _ => throw new IOException("disk full")));

        Assert.Equal("RevertToSelf failed", ex.Message);
        Assert.Contains(_log, l => l.Contains("disk full"));
    }

    [Fact]
    public void Write_error_comes_out_as_it_was()
    {
        Assert.Throws<IOException>(() => TrustedInstallerThread.Run(
            log => { Assert.True(ImpersonateSelf(2)); return new SelfScope(revertWorks: true); }, Log, _ => throw new IOException("disk full")));
        Assert.False(Impersonating());
    }
}
