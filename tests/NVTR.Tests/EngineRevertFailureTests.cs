// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// If Windows cannot drop the TrustedInstaller rights something is very wrong, so the run has to stop,
// not log a warning for that one file and carry on with the next.
public sealed class EngineRevertFailureTests : IDisposable
{
    private sealed class RevertFailsScope : ITrustedInstallerScope
    {
        public bool IsActive => true;
        public void Dispose() => throw new TrustedInstallerRevertException("RevertToSelf failed");
    }

    private readonly TempDir _tmp = new();
    private readonly LedgerStore _ledger;
    private readonly List<string> _log = new();

    public EngineRevertFailureTests() => _ledger = new LedgerStore(_tmp.Combine("data", "changes.json"));

    public void Dispose() => _tmp.Dispose();

    private void Log(string message, LogSeverity severity) => _log.Add($"{severity}: {message}");

    private TelemetryEngine NewEngine() => new(_tmp.Combine("data", "backups"), _ledger, _ => new RevertFailsScope(),
        () => new UndoTargets(
            _tmp.Combine("data", "backups"),
            new[] { _tmp.Combine("nvidia"), _tmp.Combine(@"DriverStore\FileRepository\nv_dispi.inf_amd64_x") },
            new[] { _tmp.Combine("Windows") }),
        driverStoreRoot: _tmp.Combine(@"DriverStore\FileRepository"),
        isAdmin: () => true);

    [Fact]
    public void Apply_stops_at_the_failed_revert_and_still_tracks_the_write()
    {
        string a = _tmp.WriteFile(@"DriverStore\FileRepository\nv_dispi.inf_amd64_x\a.conf", "{ \"LogLevel\": 4 }");
        string b = _tmp.WriteFile(@"DriverStore\FileRepository\nv_dispi.inf_amd64_x\b.conf", "{ \"LogLevel\": 4 }");
        var roots = new List<string> { _tmp.Combine(@"DriverStore\FileRepository") };

        Assert.Throws<TrustedInstallerRevertException>(() => NewEngine().RunTask1Conf(roots, Log));

        // Exactly one file got written (the one before the failure), the other was never touched.
        var written = new[] { a, b }.Where(f => File.ReadAllText(f) == "{ \"LogLevel\": 0 }").ToList();
        var untouched = new[] { a, b }.Where(f => File.ReadAllText(f) == "{ \"LogLevel\": 4 }").ToList();
        Assert.Single(written);
        Assert.Single(untouched);
        var entry = Assert.Single(_ledger.Load().Changes);
        Assert.Equal(written[0], entry.TargetPath);
        Assert.Equal(ChangeKind.FileModified, entry.Kind);
        Assert.Equal("{ \"LogLevel\": 4 }", File.ReadAllText(entry.BackupPath!));
        Assert.DoesNotContain(_log, l => l.Contains("Could not process"));
    }

    [Fact]
    public void Undo_stops_at_the_failed_revert_and_leaves_older_entries_alone()
    {
        string older = _tmp.WriteFile(@"nvidia\older.json", "after");
        string olderBackup = _tmp.WriteFile(@"data\backups\s1\files\older.json", "before");
        string newer = _tmp.WriteFile(@"DriverStore\FileRepository\nv_dispi.inf_amd64_x\newer.json", "after");
        string newerBackup = _tmp.WriteFile(@"data\backups\s1\files\newer.json", "before");
        foreach (var (target, backup) in new[] { (older, olderBackup), (newer, newerBackup) })
        {
            _ledger.Append(new TrackedChange
            {
                Kind = ChangeKind.FileModified,
                IsLiveSystem = true,
                TargetPath = target,
                BackupPath = backup,
                OriginalSha256 = Hashing.Sha256File(backup),
                AfterSha256 = Hashing.Sha256File(target)
            });
        }

        Assert.Throws<TrustedInstallerRevertException>(() => NewEngine().UndoEntries(Log));

        // Newest first: the DriverStore entry blew up, so the older one was never reached.
        Assert.Equal("after", File.ReadAllText(older));
        Assert.False(_ledger.Load().Changes.Single(c => c.TargetPath == older).Reverted);
        Assert.DoesNotContain(_log, l => l.Contains("failed:"));
    }
}
