using Microsoft.Win32;
using NvidiaTelemetryReducer;

namespace NVTR.Tests;

public sealed class LedgerStoreTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly string _path;

    public LedgerStoreTests() => _path = _tmp.Combine("changes.json");

    public void Dispose() => _tmp.Dispose();

    private static TrackedChange FileChange(string target) => new()
    {
        Kind = ChangeKind.FileModified,
        TargetPath = target,
        OriginalSha256 = "A",
        AfterSha256 = "B"
    };

    [Fact]
    public void Append_assigns_increasing_sequence_and_persists()
    {
        var store = new LedgerStore(_path);
        store.Append(FileChange(@"C:\x\a.conf"));
        store.Append(FileChange(@"C:\x\b.conf"));

        var reloaded = new LedgerStore(_path).Load();

        Assert.Equal(new long[] { 1, 2 }, reloaded.Changes.Select(c => c.Sequence));
        Assert.Equal(@"C:\x\b.conf", reloaded.Changes[1].TargetPath);
        Assert.Equal(3, reloaded.NextSequence);
    }

    [Fact]
    public void Save_is_atomic()
    {
        File.WriteAllText(_path + ".tmp", "{ half written gar");
        var store = new LedgerStore(_path);

        store.Append(FileChange(@"C:\x\a.conf"));

        Assert.False(File.Exists(_path + ".tmp"));
        Assert.Single(new LedgerStore(_path).Load().Changes);
    }

    [Fact]
    public void Loads_ledger_written_by_first_version()
    {
        string fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "changes.v1.json");
        File.Copy(fixture, _path);

        var ledger = new LedgerStore(_path).Load();

        Assert.Equal(1, ledger.SchemaVersion);
        Assert.Equal(3, ledger.NextSequence);
        var file = ledger.Changes[0];
        Assert.Equal(ChangeKind.FileModified, file.Kind);
        Assert.Equal("1", file.TaskId);
        Assert.EndsWith(@"nvtopps\nvtopps.conf", file.TargetPath);
        Assert.StartsWith("AAAA0000", file.OriginalSha256);
        Assert.StartsWith("BBBB1111", file.AfterSha256);
        Assert.Equal(FileAttributes.Archive, file.OriginalAttributes);
        var reg = ledger.Changes[1];
        Assert.Equal(ChangeKind.RegistryValueSet, reg.Kind);
        Assert.Equal("LogLevel", reg.RegistryValueName);
        Assert.True(reg.ValueExistedBefore);
        Assert.Equal("DWord", reg.PreviousValueKind);
        Assert.Equal("4", reg.PreviousValueData);
        Assert.Equal("0", reg.NewValueData);
        Assert.True(reg.Reverted);
        Assert.Equal("Restored DWord=4", reg.Note);
    }

    [Fact]
    public void Appending_after_a_v1_ledger_keeps_its_numbering()
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "changes.v1.json"), _path);
        var store = new LedgerStore(_path);

        store.Append(FileChange(@"C:\x\new.conf"));

        var ledger = store.Load();
        Assert.Equal(3, ledger.Changes.Count);
        Assert.Equal(3, ledger.Changes[2].Sequence);
    }

    [Fact]
    public void Corrupt_ledger_is_kept_aside_not_overwritten()
    {
        File.WriteAllText(_path, "{ this is not json");
        var store = new LedgerStore(_path);

        store.Append(FileChange(@"C:\x\a.conf"));

        string aside = Assert.Single(Directory.GetFiles(_tmp.Path, "changes.json.corrupt-*"));
        Assert.Equal("{ this is not json", File.ReadAllText(aside));
        Assert.Single(store.Load().Changes);
        Assert.Equal(aside, store.LastSetAside);
    }

    [Fact]
    public void LastSetAside_is_null_for_a_healthy_or_missing_ledger()
    {
        var store = new LedgerStore(_path);
        store.Load();
        Assert.Null(store.LastSetAside);

        store.Append(FileChange(@"C:\x\a.conf"));
        store.Load();
        Assert.Null(store.LastSetAside);
    }

    [Fact]
    public void Blank_ledger_is_kept_aside_not_overwritten()
    {
        File.WriteAllText(_path, "   \n");
        var store = new LedgerStore(_path);

        store.Load();
        store.Append(FileChange(@"C:\x\a.conf"));

        string aside = Assert.Single(Directory.GetFiles(_tmp.Path, "changes.json.corrupt-*"));
        Assert.Equal("   \n", File.ReadAllText(aside));
        Assert.Equal(aside, store.LastSetAside);
        Assert.Single(store.Load().Changes);
    }

    [Fact]
    public void Ledger_with_null_changes_is_kept_aside()
    {
        const string json = "{\"SchemaVersion\":1,\"Changes\":null}";
        File.WriteAllText(_path, json);
        var store = new LedgerStore(_path);

        var counts = store.Counts();

        Assert.Equal((0, 0, 0), counts);
        string aside = Assert.Single(Directory.GetFiles(_tmp.Path, "changes.json.corrupt-*"));
        Assert.Equal(json, File.ReadAllText(aside));
        Assert.Equal(aside, store.LastSetAside);
    }

    [Fact]
    public void Ledger_with_a_null_entry_is_kept_aside()
    {
        const string json = "{\"SchemaVersion\":1,\"Changes\":[null]}";
        File.WriteAllText(_path, json);
        var store = new LedgerStore(_path);

        var counts = store.Counts();

        Assert.Equal((0, 0, 0), counts);
        string aside = Assert.Single(Directory.GetFiles(_tmp.Path, "changes.json.corrupt-*"));
        Assert.Equal(json, File.ReadAllText(aside));
        Assert.Equal(aside, store.LastSetAside);
    }

    [Fact]
    public void Saved_ledger_is_utf8_without_bom()
    {
        new LedgerStore(_path).Append(FileChange(@"C:\x\a.conf"));

        byte[] head = File.ReadAllBytes(_path).Take(3).ToArray();

        Assert.Equal((byte)'{', head[0]);
    }

    [Fact]
    public void MarkReverted_sets_flag_and_note()
    {
        var store = new LedgerStore(_path);
        store.Append(FileChange(@"C:\x\a.conf"));
        store.Append(FileChange(@"C:\x\b.conf"));

        store.MarkReverted(2, "Restored from backup.");

        var ledger = store.Load();
        Assert.False(ledger.Changes[0].Reverted);
        Assert.True(ledger.Changes[1].Reverted);
        Assert.Equal("Restored from backup.", ledger.Changes[1].Note);
        Assert.False(string.IsNullOrEmpty(ledger.Changes[1].RevertedAtLocal));
    }

    [Fact]
    public void Counts_pending_reverted_and_sessions()
    {
        var store = new LedgerStore(_path);
        store.Append(new TrackedChange { SessionId = "s1" });
        store.Append(new TrackedChange { SessionId = "s2" });
        store.Append(new TrackedChange { SessionId = "s2" });
        store.MarkReverted(1, "done");

        Assert.Equal((2, 1, 1), store.Counts());
    }

    [Fact]
    public void Missing_ledger_loads_empty()
    {
        var ledger = new LedgerStore(_path).Load();

        Assert.Empty(ledger.Changes);
        Assert.Equal(1, ledger.NextSequence);
    }
}

public sealed class HashingTests
{
    [Fact]
    public void Sha256File_is_uppercase_hex()
    {
        using var tmp = new TempDir();
        string file = tmp.WriteFile("abc.txt", "abc");

        Assert.Equal("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", Hashing.Sha256File(file));
    }
}

public sealed class RegistryValuesTests
{
    public static TheoryData<object, RegistryValueKind, string> Values => new()
    {
        { 4, RegistryValueKind.DWord, "4" },
        { 5L, RegistryValueKind.QWord, "5" },
        { "-r -l 0 -p", RegistryValueKind.String, "-r -l 0 -p" },
        { @"%SystemRoot%\x", RegistryValueKind.ExpandString, @"%SystemRoot%\x" },
        { new[] { "a", "b" }, RegistryValueKind.MultiString, "[\"a\",\"b\"]" },
        { new byte[] { 1, 2, 3 }, RegistryValueKind.Binary, "AQID" },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void Serialize_and_back_round_trips(object value, RegistryValueKind kind, string serialized)
    {
        Assert.Equal(serialized, RegistryValues.Serialize(value, kind));
        Assert.Equal(value, RegistryValues.Deserialize(serialized, kind));
    }
}
