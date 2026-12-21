// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// An old exe left in Downloads can meet a changes.json saved by a newer NVTR. It must leave it exactly as it is.
public sealed class NewerLedgerTests : IDisposable
{
    // Text enums and an unknown field: things this version can't parse or would drop on save.
    private const string Newer = "{ \"SchemaVersion\": 2, \"NextSequence\": 2, \"Changes\": [ { \"Sequence\": 1, \"Kind\": \"FileMoved\", \"New\": 1 } ] }";

    private readonly TempDir _tmp = new();
    private readonly string _path;
    private readonly List<string> _log = new();

    public NewerLedgerTests() => _path = _tmp.WriteFile(@"data\changes.json", Newer);

    public void Dispose() => _tmp.Dispose();

    private void Log(string message, LogSeverity severity) => _log.Add($"{severity}: {message}");

    private void AssertUntouched()
    {
        Assert.Equal(Newer, File.ReadAllText(_path));
        Assert.Equal(new[] { _path }, Directory.GetFiles(_tmp.Combine("data")));
    }

    private TelemetryEngine NewEngine() => new(_tmp.Combine("data", "backups"), new LedgerStore(_path),
        _ => throw new InvalidOperationException("no TI here"),
        () => new UndoTargets(_tmp.Combine("data", "backups"), Array.Empty<string>(), new[] { _tmp.Combine("Windows") }));

    [Fact]
    public void Store_refuses_to_read_or_write_it()
    {
        var store = new LedgerStore(_path);

        Assert.Throws<NewerLedgerException>(() => store.Load());
        Assert.Throws<NewerLedgerException>(() => store.Counts());
        Assert.Throws<NewerLedgerException>(() => store.MarkReverted(1, "x"));
        Assert.Throws<NewerLedgerException>(() => store.Append(new TrackedChange()));

        Assert.Null(store.LastSetAside);
        AssertUntouched();
    }

    [Fact]
    public void Run_stops_before_changing_any_file()
    {
        string conf = _tmp.WriteFile(@"extracted\a.conf", "{ \"LogLevel\": 4 }");
        var engine = NewEngine();

        Assert.Throws<NewerLedgerException>(() => engine.Execute(new RunOptions
        {
            Scope = TargetScope.PreInstallOnly,
            PreInstallPath = _tmp.Combine("extracted"),
            SelectedTasks = engine.Tasks.Where(t => t.Id == "1").ToList()
        }, Log));

        Assert.Equal("{ \"LogLevel\": 4 }", File.ReadAllText(conf));
        AssertUntouched();
    }

    [Fact]
    public void Undo_stops_too()
    {
        Assert.Throws<NewerLedgerException>(() => NewEngine().UndoEntries(Log));
        AssertUntouched();
    }

    [Fact]
    public void Startup_log_says_why()
    {
        var lines = StartupDiagnostics.BuildStartupDiagnostics(_tmp.Combine("data"), new LedgerStore(_path));

        Assert.Contains(lines, l => l.StartsWith("Ledger: ", StringComparison.Ordinal) && l.Contains("newer NVTR", StringComparison.Ordinal));
        AssertUntouched();
    }

    [Theory]
    [InlineData("{ \"NextSequence\": 1, \"Changes\": [] }")]
    [InlineData("{ \"SchemaVersion\": 1, \"NextSequence\": 1, \"Changes\": [] }")]
    public void Current_format_still_loads(string json)
    {
        File.WriteAllText(_path, json);
        var store = new LedgerStore(_path);

        store.Append(new TrackedChange());

        Assert.Single(store.Load().Changes);
        Assert.Null(store.LastSetAside);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{ \"SchemaVersion\": \"two\", \"Changes\": [] }")]
    public void Garbage_is_still_kept_aside_as_damaged(string json)
    {
        File.WriteAllText(_path, json);
        var store = new LedgerStore(_path);

        store.Load();

        Assert.Equal(json, File.ReadAllText(store.LastSetAside!));
    }

    [Fact]
    public void Undo_counts_a_kind_it_does_not_know_as_failed()
    {
        File.Delete(_path);
        var store = new LedgerStore(_path);
        store.Append(new TrackedChange { Kind = (ChangeKind)9 });

        var summary = NewEngine().UndoEntries(Log);

        Assert.Equal(1, summary.Failed);
        Assert.False(store.Load().Changes[0].Reverted);
        Assert.Contains(_log, l => l.StartsWith("Error: [UNDO] [ERROR] #1", StringComparison.Ordinal));
    }

    [Fact]
    public void Unreadable_settings_are_set_aside_replacing_an_older_one()
    {
        string settings = _tmp.WriteFile(@"s\settings.json", "{ \"Scope\": \"SomethingNew\" }");
        _tmp.WriteFile(@"s\settings.json.unreadable", "older");

        string? aside = SettingsStore.SetAside(settings);

        Assert.Equal("{ \"Scope\": \"SomethingNew\" }", File.ReadAllText(aside!));
        Assert.False(File.Exists(settings));
        Assert.Null(SettingsStore.SetAside(settings));
    }
}
