// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System.Text;
using Microsoft.Win32;
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

// The rule: no change without a ledger entry for it first, and no entry left behind for a change that didn't happen.
public sealed class SaferWritesTests : IDisposable
{
    private const string Conf = "{ \"LogLevel\": 4 }";

    private readonly TempDir _tmp = new();
    private readonly LedgerStore _ledger;
    private readonly List<string> _log = new();

    public SaferWritesTests() => _ledger = new LedgerStore(_tmp.Combine("data", "changes.json"));

    public void Dispose() => _tmp.Dispose();

    private void Log(string message, LogSeverity severity) => _log.Add($"{severity}: {message}");

    private List<string> Roots => new() { _tmp.Combine("nvidia") };

    private TelemetryEngine NewEngine(RegistryKey? hive = null) => new(_tmp.Combine("data", "backups"), _ledger,
        _ => throw new InvalidOperationException("no TI here"),
        () => new UndoTargets(_tmp.Combine("data", "backups"), new[] { _tmp.Combine("nvidia") }, new[] { _tmp.Combine("Windows") }),
        hive: hive);

    // An existing ledger held open without sharing, like an antivirus scanning it.
    private FileStream LockLedger()
    {
        _ledger.Append(new TrackedChange { Reverted = true });
        return File.Open(_ledger.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    [Fact]
    public void File_is_left_alone_when_the_ledger_cannot_be_written()
    {
        string conf = _tmp.WriteFile(@"nvidia\a.conf", Conf);
        using (LockLedger()) NewEngine().RunTask1Conf(Roots, Log);

        Assert.Equal(Conf, File.ReadAllText(conf));
        Assert.Contains(_log, l => l.StartsWith("Error: ", StringComparison.Ordinal) && l.Contains("left as it was", StringComparison.Ordinal));
        Assert.Single(_ledger.Load().Changes);
    }

    [Fact]
    public void Nothing_is_deleted_when_the_ledger_cannot_be_written()
    {
        string dll = _tmp.WriteFile(@"nvidia\a.dll", "MZ");
        using (LockLedger()) Assert.False(NewEngine().Writer.TryDeleteFile(dll, Log));

        Assert.True(File.Exists(dll));
    }

    [Fact]
    public void Registry_is_left_alone_when_the_ledger_cannot_be_written()
    {
        string path = @"Software\NVTR-safer-writes-" + Guid.NewGuid().ToString("N");
        using var hive = Registry.CurrentUser.CreateSubKey(path, writable: true);
        try
        {
            using (LockLedger())
            {
                var writer = NewEngine(hive).Writer;
                Assert.False(writer.SetTrackedRegistryValue("Key", "Value", 1, RegistryValueKind.DWord, Log));
                Assert.Equal(1, writer.Counts.Failed);
            }
            Assert.Equal(0, hive.SubKeyCount);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void Registry_write_that_fails_leaves_no_entry()
    {
        string path = @"Software\NVTR-safer-writes-" + Guid.NewGuid().ToString("N");
        using var hive = Registry.CurrentUser.CreateSubKey(path, writable: true);
        hive.CreateSubKey("Key").Dispose();
        using var readOnly = Registry.CurrentUser.OpenSubKey(path, writable: false)!;
        try
        {
            var writer = NewEngine(readOnly).Writer;
            Assert.False(writer.SetTrackedRegistryValue("Key", "Value", 1, RegistryValueKind.DWord, Log));
            Assert.Equal(1, writer.Counts.Failed);
            Assert.Contains(_log, l => l.StartsWith("Error: [ERROR] Couldn't set HKLM", StringComparison.Ordinal));
            Assert.Empty(_ledger.Load().Changes);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void Read_only_file_fails_and_leaves_no_entry()
    {
        string conf = _tmp.WriteFile(@"nvidia\a.conf", Conf);
        File.SetAttributes(conf, FileAttributes.ReadOnly);

        NewEngine().RunTask1Conf(Roots, Log);

        File.SetAttributes(conf, FileAttributes.Normal);
        Assert.Equal(Conf, File.ReadAllText(conf));
        Assert.Empty(_ledger.Load().Changes);
        Assert.Contains(_log, l => l.StartsWith("Warning: [WARN] Could not process", StringComparison.Ordinal));
    }

    [Fact]
    public void File_changed_by_someone_else_meanwhile_is_not_overwritten()
    {
        string conf = _tmp.WriteFile(@"nvidia\a.conf", Conf);

        var result = NewEngine().Writer.EditTextFile(conf, txt =>
        {
            File.WriteAllText(conf, "from NVIDIA");
            return TextEdits.Conf(txt);
        }, TextEdits.ConfIsSet, Log);

        Assert.Equal(EditResult.Failed, result);
        Assert.Equal("from NVIDIA", File.ReadAllText(conf));
        Assert.Empty(_ledger.Load().Changes);
    }

    public static TheoryData<byte[], byte[]> OddFiles => new()
    {
        // ANSI e-acute, the same behind a UTF-8 BOM
        { [0xE9, .. Encoding.ASCII.GetBytes(Conf)], [0xE9, .. Encoding.ASCII.GetBytes("{ \"LogLevel\": 0 }")] },
        { [0xEF, 0xBB, 0xBF, 0xE9, .. Encoding.ASCII.GetBytes(Conf)], [0xEF, 0xBB, 0xBF, 0xE9, .. Encoding.ASCII.GetBytes("{ \"LogLevel\": 0 }")] },
        // UTF-16 with a stray byte at the end: can't be edited without losing it, so it stays
        { [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(Conf), 0x41], [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(Conf), 0x41] }
    };

    [Theory]
    [MemberData(nameof(OddFiles))]
    public void Bytes_that_are_not_valid_text_survive(byte[] before, byte[] after)
    {
        string conf = _tmp.WriteFile(@"nvidia\a.conf", "");
        File.WriteAllBytes(conf, before);

        NewEngine().RunTask1Conf(Roots, Log);

        Assert.Equal(after, File.ReadAllBytes(conf));
    }

    [Fact]
    public void Change_that_never_landed_undoes_as_already_original()
    {
        // What a crash right after the ledger entry leaves behind.
        string conf = _tmp.WriteFile(@"nvidia\a.conf", Conf);
        string backup = _tmp.WriteFile(@"data\backups\s1\files\a.conf", Conf);
        _ledger.Append(new TrackedChange
        {
            Kind = ChangeKind.FileModified, IsLiveSystem = true, TargetPath = conf, BackupPath = backup,
            OriginalSha256 = Hashing.Sha256File(conf), AfterSha256 = "NOT WRITTEN"
        });

        Assert.Equal(1, NewEngine().UndoEntries(Log).AlreadyOriginal);
        Assert.Equal(Conf, File.ReadAllText(conf));
    }

    [Theory]
    [InlineData("shorter")]
    [InlineData("quite a bit longer than what was there")]
    public void Overwrite_keeps_the_same_file_and_sets_its_exact_content(string text)
    {
        string file = _tmp.WriteFile("a.txt", "what was there");
        var created = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetCreationTimeUtc(file, created);

        FileWrites.Overwrite(file, Encoding.ASCII.GetBytes(text), File.ReadAllBytes(file));

        Assert.Equal(text, File.ReadAllText(file));
        Assert.Equal(created, File.GetCreationTimeUtc(file));
    }

    [Fact]
    public void Ledger_save_waits_out_a_short_lock()
    {
        var held = LockLedger();
        int waits = 0;
        var store = new LedgerStore(_ledger.Path) { WaitBeforeRetry = () => { if (++waits == 2) held.Dispose(); } };

        store.Append(new TrackedChange());

        Assert.Equal(2, waits);
        Assert.Equal(2, store.Load().Changes.Count);
    }
}
