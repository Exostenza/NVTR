// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using Microsoft.Win32;
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

public sealed class HistoryCheckTests : IDisposable
{
    private const string Service = @"SYSTEM\CurrentControlSet\Services\NVDisplay.ContainerLocalSystem";

    private readonly TempDir _tmp = new();
    private readonly LedgerStore _ledger;
    private readonly string _hivePath = @"Software\NVTR-history-tests-" + Guid.NewGuid().ToString("N");
    private readonly RegistryKey _hive;
    private readonly TelemetryEngine _engine;

    public HistoryCheckTests()
    {
        _ledger = new LedgerStore(_tmp.Combine("data", "changes.json"));
        _hive = Registry.CurrentUser.CreateSubKey(_hivePath, writable: true);
        _engine = new TelemetryEngine(_tmp.Combine("data", "backups"), _ledger,
            _ => throw new InvalidOperationException("no TI here"),
            () => new UndoTargets(_tmp.Combine("data", "backups"), new[] { _tmp.Combine("nvidia") }, new[] { _tmp.Combine("Windows") }),
            hive: _hive);
    }

    public void Dispose()
    {
        _tmp.Dispose();
        _hive.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_hivePath, throwOnMissingSubKey: false);
    }

    private static void NoLog(string message, LogSeverity severity) { }

    private string Edit(string name, string from, string to)
    {
        string path = _tmp.Combine("nvidia", name);
        if (!File.Exists(path)) _tmp.WriteFile(@"nvidia\" + name, from);
        Assert.Equal(EditResult.Changed, _engine.Writer.EditTextFile(path, _ => to, _ => false, NoLog));
        return path;
    }

    private HistoryItem Only() => Assert.Single(_engine.CheckHistory().Items);

    [Fact]
    public void Untouched_change_can_be_undone()
    {
        Edit("a.json", "one", "two");
        Assert.Equal(HistoryState.CanUndo, Only().State);
    }

    [Fact]
    public void File_edited_later_counts_as_changed()
    {
        File.WriteAllText(Edit("a.json", "one", "two"), "three");
        Assert.Equal(HistoryState.ChangedSince, Only().State);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Missing_or_damaged_backup_is_a_problem(bool missing)
    {
        Edit("a.json", "one", "two");
        string backup = _ledger.Load().Changes[0].BackupPath!;
        if (missing) File.Delete(backup);
        else File.WriteAllText(backup, "damaged");

        Assert.Equal(HistoryState.Problem, Only().State);
        Assert.NotNull(Only().Why);
    }

    [Fact]
    public void Locked_file_is_a_problem_and_the_rest_is_still_checked()
    {
        Edit("a.json", "one", "two");
        string locked = Edit("b.json", "one", "two");
        using var hold = File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None);

        var report = _engine.CheckHistory();

        Assert.Equal(1, report.Count(HistoryState.Problem));
        Assert.Equal(1, report.Count(HistoryState.CanUndo));
    }

    [Fact]
    public void Entry_NVTR_would_not_write_is_a_problem()
    {
        string target = _tmp.WriteFile(@"elsewhere\a.json", "two");
        string backup = _tmp.WriteFile(@"data\backups\s\a.json", "one");
        _ledger.Append(new TrackedChange
        {
            Kind = ChangeKind.FileModified, IsLiveSystem = true, TargetPath = target, BackupPath = backup,
            OriginalSha256 = Hashing.Sha256File(backup), AfterSha256 = Hashing.Sha256File(target)
        });
        _ledger.Append(new TrackedChange { Kind = (ChangeKind)99 });
        _ledger.Append(new TrackedChange { Kind = ChangeKind.FileModified });
        _ledger.Append(new TrackedChange { Kind = ChangeKind.RegistryValueSet });

        Assert.Equal(4, _engine.CheckHistory().Count(HistoryState.Problem));
    }

    // The check has to say what undo then really does, also when something was changed twice.
    [Fact]
    public void Check_changes_nothing_and_matches_what_undo_does()
    {
        Edit("twice.json", "one", "two");
        string twice = Edit("twice.json", "", "three");
        File.WriteAllText(Edit("edited.json", "one", "two"), "mine");
        File.WriteAllText(Edit("back.json", "one", "two"), "one");
        string deleted = _tmp.WriteFile(@"nvidia\arguments.txt", "x");
        Assert.True(_engine.Writer.TryDeleteFile(deleted, NoLog));
        // Set twice: the first entry's value only shows up again once the second one is undone.
        using (var k = _hive.CreateSubKey(Service)) k.SetValue("LogLevel", 4, RegistryValueKind.DWord);
        Assert.True(_engine.Writer.SetTrackedRegistryValue(Service, "LogLevel", 0, RegistryValueKind.DWord, NoLog));
        Assert.True(_engine.Writer.SetTrackedRegistryValue(Service + @"\Plugins\X", "DisableLoad", 1, RegistryValueKind.DWord, NoLog));
        string before = File.ReadAllText(_ledger.Path);

        var report = _engine.CheckHistory();

        Assert.Equal(before, File.ReadAllText(_ledger.Path));
        Assert.Equal("three", File.ReadAllText(twice));
        Assert.False(File.Exists(deleted));

        var undo = _engine.UndoEntries(NoLog);
        Assert.Equal(5, undo.Restored);
        Assert.Equal(undo.Restored, report.Count(HistoryState.CanUndo));
        Assert.Equal(undo.AlreadyOriginal, report.Count(HistoryState.AlreadyOriginal));
        Assert.Equal(undo.SkippedExternal, report.Count(HistoryState.ChangedSince));
        Assert.Equal(undo.Failed, report.Count(HistoryState.Problem));
        Assert.Equal("one", File.ReadAllText(twice));
        // Undone entries are out of the picture; the skipped one stays.
        Assert.Equal(HistoryState.ChangedSince, Only().State);
    }

    [Theory]
    [InlineData("v0.0.6.1", "v0.9.0", true)]
    [InlineData("v0.0.4b", "v0.9.0", true)]
    [InlineData("what", "v0.9.0", true)]
    [InlineData(null, "v0.9.0", true)]
    [InlineData("v0.0.6.1", "1.0.0-rc.1", true)]
    [InlineData("v0.9.0", "v0.9.1", false)]
    [InlineData("v0.9.0", "v0.10.0", false)]
    [InlineData("1.0.0-rc.1", "v1.0.0", false)]
    [InlineData("v0.0.5", "v0.0.6.1", false)]
    public void Clean_start_is_only_checked_when_coming_from_before_0_9_0(string? last, string current, bool expected) =>
        Assert.Equal(expected, CleanStart.ShouldCheck(last, current));

    [Fact]
    public void Question_only_shows_up_when_something_can_be_undone()
    {
        var entry = new TrackedChange();
        Assert.Null(CleanStart.Question(new HistoryReport([])));
        Assert.Null(CleanStart.Question(new HistoryReport([new(entry, HistoryState.ChangedSince), new(entry, HistoryState.Problem)])));

        string text = CleanStart.Question(new HistoryReport([new(entry, HistoryState.CanUndo), new(entry, HistoryState.Problem)]))!;
        Assert.Contains("1 can be undone", text);
        Assert.Contains("1 can't be undone", text);
        Assert.DoesNotContain("already back", text);
    }

    [Theory]
    [InlineData("v0.0.4", true)]
    [InlineData("v0.0.4b", true)]
    [InlineData("v0.0.5", false)]
    [InlineData(null, false)]
    public void Untracked_note_is_for_versions_without_a_history(string? last, bool expected)
    {
        Assert.Equal(expected, CleanStart.UntrackedNote(last, new HistoryReport([])) != null);
        Assert.Null(CleanStart.UntrackedNote(last, new HistoryReport([new(new TrackedChange(), HistoryState.ChangedSince)])));
    }
}
