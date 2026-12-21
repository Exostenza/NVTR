// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// Deletes, and what runs inside the TrustedInstaller scope. Tasks are called directly: Execute with a live scope
// would stop the real NVIDIA services from an elevated shell.
public sealed class EngineWriteTests : IDisposable
{
    private sealed class FakeScope(bool active, Action onDispose) : ITrustedInstallerScope
    {
        public bool IsActive => active;
        public void Dispose() => onDispose();
    }

    private readonly TempDir _tmp = new();
    private readonly LedgerStore _ledger;
    private readonly List<string> _log = new();
    private readonly List<string> _events = new();
    private bool _tiActive = true;
    private bool _revertFails;

    public EngineWriteTests() => _ledger = new LedgerStore(_tmp.Combine("data", "changes.json"));

    public void Dispose() => _tmp.Dispose();

    private void Log(string message, LogSeverity severity) => _log.Add($"{severity}: {message}");

    private string Store => _tmp.Combine(@"DriverStore\FileRepository");

    private string State() =>
        $"backup {Directory.Exists(_tmp.Combine("data", "backups"))}, ledger {_ledger.Load().Changes.Count}";

    private TelemetryEngine NewEngine(bool admin = true) => new(_tmp.Combine("data", "backups"), _ledger,
        _ =>
        {
            _events.Add("enter: " + State());
            return new FakeScope(_tiActive, () =>
            {
                _events.Add("exit: " + State());
                if (_revertFails) throw new TrustedInstallerRevertException("RevertToSelf failed");
            });
        },
        () => new UndoTargets(_tmp.Combine("data", "backups"), new[] { _tmp.Combine("nvidia"), Store }, new[] { _tmp.Combine("Windows") }),
        driverStoreRoot: Store, isAdmin: () => admin);

    [Fact]
    public void Deleted_file_is_tracked_and_undo_brings_it_back_with_its_attributes()
    {
        string dll = _tmp.WriteFile(@"nvidia\_nvtopps.dll", "MZ");
        File.SetAttributes(dll, FileAttributes.Hidden);

        Assert.True(NewEngine().Writer.TryDeleteFileWithRetry(dll, Log));

        Assert.False(File.Exists(dll));
        var entry = Assert.Single(_ledger.Load().Changes);
        Assert.Equal((ChangeKind.FileDeleted, dll, null), (entry.Kind, entry.TargetPath, entry.AfterSha256));

        Assert.Equal(1, NewEngine().UndoEntries(Log).Restored);
        Assert.Equal("MZ", File.ReadAllText(dll));
        Assert.True(File.GetAttributes(dll).HasFlag(FileAttributes.Hidden));
        Assert.Empty(_events);
    }

    [Fact]
    public void Locked_file_is_left_there_and_not_tracked()
    {
        string dll = _tmp.WriteFile(@"nvidia\_nvtopps.dll", "MZ");
        using (File.Open(dll, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(NewEngine().Writer.TryDeleteFileWithRetry(dll, Log));
        }

        Assert.True(File.Exists(dll));
        Assert.Empty(_ledger.Load().Changes);
        Assert.StartsWith("Warning: [WARN] File locked or access denied:", Assert.Single(_log), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DriverStore_backup_is_made_before_the_TI_scope_and_the_ledger_after_it(bool delete)
    {
        string file = _tmp.WriteFile(@"DriverStore\FileRepository\nv_x\a.conf", "{ \"LogLevel\": 4 }");

        if (delete) NewEngine().Writer.TryDeleteFileWithRetry(file, Log);
        else NewEngine().RunTask1Conf(new List<string> { Store }, Log);

        Assert.Equal(new[] { "enter: backup True, ledger 0", "exit: backup True, ledger 0" }, _events);
        Assert.Single(_ledger.Load().Changes);
    }

    [Fact]
    public void Failed_revert_on_delete_stops_and_still_tracks_it()
    {
        _revertFails = true;
        string file = _tmp.WriteFile(@"DriverStore\FileRepository\nv_x\a.dll", "MZ");

        Assert.Throws<TrustedInstallerRevertException>(() => NewEngine().Writer.TryDeleteFileWithRetry(file, Log));

        Assert.Equal(ChangeKind.FileDeleted, Assert.Single(_ledger.Load().Changes).Kind);
    }

    [Fact]
    public void Without_TI_rights_it_warns_and_still_tries()
    {
        _tiActive = false;
        string file = _tmp.WriteFile(@"DriverStore\FileRepository\nv_x\a.conf", "{ \"LogLevel\": 4 }");

        NewEngine().RunTask1Conf(new List<string> { Store }, Log);

        Assert.Contains(_log, l => l.Contains("without TrustedInstaller rights", StringComparison.Ordinal));
        Assert.Equal("{ \"LogLevel\": 0 }", File.ReadAllText(file));
    }

    [Fact]
    public void Without_admin_the_TI_scope_is_never_entered()
    {
        _tmp.WriteFile(@"DriverStore\FileRepository\nv_x\a.conf", "{ \"LogLevel\": 4 }");

        NewEngine(admin: false).RunTask1Conf(new List<string> { Store }, Log);

        Assert.Empty(_events);
    }
}
