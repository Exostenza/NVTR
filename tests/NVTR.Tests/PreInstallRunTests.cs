// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System.Text;
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// A whole run and its undo, through Execute only. Pre-install scope never stops a service or writes to the
// registry, so it is safe on any PC.
public sealed class PreInstallRunTests : IDisposable
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private static readonly Encoding Utf8Bom = new UTF8Encoding(true);
    private static readonly Encoding Utf16Le = new UnicodeEncoding(false, true);
    private static readonly Encoding Utf16Be = new UnicodeEncoding(true, true);

    private readonly TempDir _tmp = new();
    private readonly LedgerStore _ledger;
    private readonly List<string> _log = new();

    public PreInstallRunTests() => _ledger = new LedgerStore(_tmp.Combine("data", "changes.json"));

    public void Dispose() => _tmp.Dispose();

    private string Root => _tmp.Combine("extracted");

    private void Log(string message, LogSeverity severity) =>
        _log.Add($"{severity}: {message.Replace(_tmp.Path, "<tmp>", StringComparison.OrdinalIgnoreCase)}");

    private TelemetryEngine NewEngine() => new(_tmp.Combine("data", "backups"), _ledger,
        _ => throw new InvalidOperationException("no TI here"),
        () => new UndoTargets(_tmp.Combine("data", "backups"), Array.Empty<string>(), new[] { _tmp.Combine("Windows") }));

    private RunSummary Run(TelemetryEngine engine, params string[] ids) => engine.Execute(new RunOptions
    {
        Scope = TargetScope.PreInstallOnly,
        PreInstallPath = Root,
        SelectedTasks = engine.Tasks.Where(t => ids.Contains(t.Id)).ToList()
    }, Log);

    private string Write(string relative, string text, Encoding encoding)
    {
        string path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [.. encoding.GetPreamble(), .. encoding.GetBytes(text)]);
        return path;
    }

    private static void AssertBytes(string path, string text, Encoding encoding) =>
        Assert.Equal([.. encoding.GetPreamble(), .. encoding.GetBytes(text)], File.ReadAllBytes(path));

    public static TheoryData<string, string, string, string> Edits => new()
    {
        { "1", @"a\x.conf", "{\r\n \"LogLevel\" : 6,\r\n \"LogLevel\": 0, \"LogLevel\": 7, \"LogLevel\": 12, \"loglevel\": 3 }",
                            "{\r\n \"LogLevel\" : 0,\r\n \"LogLevel\": 0, \"LogLevel\": 7, \"LogLevel\": 12, \"loglevel\": 3 }" },
        // insert with and without a trailing comma, and leave an object that already has it alone
        { "2", @"a\x.json", "{\n  \"logSizeLimit\": 10,\n  \"a\": 1\n}\n", "{\n  \"logSizeLimit\": 10,\n  \"logLevel\": 0,\n  \"a\": 1\n}\n" },
        { "2", @"a\x.json", "{\r\n\t\"logSizeLimit\": 10\r\n}", "{\r\n\t\"logSizeLimit\": 10,\r\n\t\"logLevel\": 0\r\n}" },
        { "2", @"a\x.json", "{\n  \"logSizeLimit\": 10,\n  \"LogLevel\": 4\n}\n", "{\n  \"logSizeLimit\": 10,\n  \"LogLevel\": 0\n}\n" },
        { "2", @"a\x.json", "{ \"logLevel\": 5, \"LogLevel\": 2, \"LogLevel\": 9 }", "{ \"logLevel\": 0, \"LogLevel\": 0, \"LogLevel\": 9 }" },
        { "3", @"a\x.nvi", "<string name=\"LogLevel\" value=\"4\"/>\r\n<x \"LogLevel\" value = \"6\"/>", "<string name=\"LogLevel\" value=\"0\"/>\r\n<x \"LogLevel\" value = \"0\"/>" },
        { "4", @"Display.NvContainer\arguments.txt", "-f\r\nx.log\r\n-l\r\n4\r\n-r\r\n", "-f\r\nx.log\r\n-l\r\n0\r\n-r\r\n" },
        { "4", @"Display.NvContainer\arguments.txt", "-l\n3\n", "-l\n0\n" },
        { "4", @"Other\arguments.txt", "-l\n3\n", "-l\n3\n" },
        { "7", @"Display.Driver\nv.inf", "HKR,,LogLevel,%REG_DWORD%,0x00000004\r\nHKR,,P,,\"-r -l 3 -p\"\r\n", "HKR,,LogLevel,%REG_DWORD%,0x00000000\r\nHKR,,P,,\"-r -l 0 -p\"\r\n" },
        { "7", @"Display.Driver\nv.inf", "  HKR, \"W\", LogFile,,\"x\"\r\nend\r\n", "  HKR, \"W\", LogFile,,\"x\"\r\n  HKR,\"W\",LogLevel,%REG_DWORD%,0x00000000\r\nend\r\n" },
        { "7", @"Display.Driver\nv.inf", "HKR,\"W\",LogFile,,\"x\"\r\nHKR,\"W\",LogLevel,%REG_DWORD%,0x00000000\r\n", "HKR,\"W\",LogFile,,\"x\"\r\nHKR,\"W\",LogLevel,%REG_DWORD%,0x00000000\r\n" },
        { "10", @"a\NvTelemetry.json", "{\"u\":\"https://PROD.otel.kaizen.nvidia.com/v1\",\"o\":\"ops-gx.nvidia.com\"}", "{\"u\":\"https://0.0.0.0/v1\",\"o\":\"ops-gx.nvidia.com\"}" },
        { "10", @"NVIDIA App\www\assets\config\config.json", "{\"collectorUrl\":\"https://prod.otel.kaizen.nvidia.com/traces/otlp/v0.9\"}", "{\"collectorUrl\":\"https://0.0.0.0/traces/otlp/v0.9\"}" },
        // Any other config.json isn't ours to touch.
        { "10", @"a\config.json", "{\"u\":\"prod.otel.kaizen.nvidia.com\"}", "{\"u\":\"prod.otel.kaizen.nvidia.com\"}" },
        { "10", @"a\other.json", "{\"u\":\"prod.otel.kaizen.nvidia.com\"}", "{\"u\":\"prod.otel.kaizen.nvidia.com\"}" }
    };

    [Theory]
    [MemberData(nameof(Edits))]
    public void Each_task_edits_exactly_this_and_undo_puts_it_back(string id, string file, string before, string after)
    {
        foreach (var encoding in new[] { Utf8, Utf8Bom, Utf16Le, Utf16Be })
        {
            string path = Write(file, before, encoding);

            Run(NewEngine(), id);
            AssertBytes(path, after, encoding);

            NewEngine().UndoEntries(Log);
            AssertBytes(path, before, encoding);
        }
    }

    [Fact]
    public void Full_run_logs_and_tracks_every_change_in_order()
    {
        Write("a.conf", "{ \"LogLevel\": 4 }", Utf8);
        Write("NvTelemetry.json", "{ \"LogLevel\": 4, \"u\": \"prod.otel.kaizen.nvidia.com\" }", Utf8);
        Write("c.nvi", "\"LogLevel\" value=\"4\"", Utf16Le);
        Write(@"Display.NvContainer\arguments.txt", "-l\r\n4\r\n", Utf8);
        Write(@"Display.Driver\nv.inf", "HKR,,LogLevel,%REG_DWORD%,0x00000004\r\n", Utf16Le);
        var engine = NewEngine();

        var summary = Run(engine, "1", "2", "3", "4", "5", "6", "7", "9", "10");

        Assert.Equal((6, 3, false, false),
            (summary.TasksExecuted, summary.TasksSkipped, summary.LiveSystemModified, summary.ServicesRestarted));
        Assert.StartsWith("Header: Session started — ", _log[0], StringComparison.Ordinal);
        Assert.Equal($@"Info: Backup directory: <tmp>\data\backups\{engine.SessionId}", _log[1]);
        Assert.Equal(new[]
        {
            @"Success: [CONF] Updated: <tmp>\extracted\a.conf",
            "Info: Summary: 1 .CONF file(s) updated, 0 already set, 0 failed.",
            @"Success: [JSON] Updated: <tmp>\extracted\NvTelemetry.json",
            "Info: Summary: 1 .JSON file(s) updated, 0 already set, 0 failed.",
            @"Success: [NVI] Updated: <tmp>\extracted\c.nvi",
            "Info: Summary: 1 .NVI file(s) updated, 0 already set, 0 failed.",
            @"Success: [ARGS] Updated: <tmp>\extracted\Display.NvContainer\arguments.txt",
            "Info: Summary: 1 arguments.txt file(s) updated, 0 already set, 0 failed.",
            "Warning: [SKIP] Task 5 applies post-install only.",
            "Warning: [SKIP] Task 6 applies post-install only.",
            @"Success: [INF] Updated: <tmp>\extracted\Display.Driver\nv.inf",
            "Warning: Summary: 1 .INF file(s) updated, 0 already set, 0 failed. NOTE: NV_DISP.CAT must be re-signed for signed driver loading.",
            "Warning: [SKIP] Task 9 applies post-install only.",
            @"Success: [URL] Updated: <tmp>\extracted\NvTelemetry.json",
            "Info: Summary: 1 telemetry endpoint file(s) updated, 0 already set, 0 failed.",
            $@"Header: Completed: 6 changed, 0 already set, 0 failed. Tasks run: 6, skipped: 3. Backups: <tmp>\data\backups\{engine.SessionId}"
        }, _log.Skip(2).Where(l => !l.StartsWith("Header: --- Running #", StringComparison.Ordinal)));

        var changes = _ledger.Load().Changes;
        Assert.Equal(new[] { "1", "2", "3", "4", "7", "10" }, changes.Select(c => c.TaskId));
        Assert.All(changes, c =>
        {
            Assert.False(c.IsLiveSystem);
            Assert.Equal(engine.SessionId, c.SessionId);
            Assert.Equal(c.OriginalSha256, Hashing.Sha256File(c.BackupPath!));
        });
        // #2 and #10 both hit NvTelemetry.json: the second one backs up what the first one left.
        Assert.Equal(changes[1].AfterSha256, changes[5].OriginalSha256);
        Assert.Equal(changes[1].BackupPath + ".2", changes[5].BackupPath);
    }
}
