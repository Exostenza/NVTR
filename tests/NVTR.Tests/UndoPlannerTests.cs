using NvidiaTelemetryReducer;

namespace NVTR.Tests;

public sealed class UndoPlannerTests
{
    private static TrackedChange Modified(string orig = "A", string after = "B") =>
        new() { Kind = ChangeKind.FileModified, OriginalSha256 = orig, AfterSha256 = after };

    private static TrackedChange Deleted(string orig = "A") =>
        new() { Kind = ChangeKind.FileDeleted, OriginalSha256 = orig };

    [Fact]
    public void File_matching_after_hash_is_restored() =>
        Assert.Equal(UndoAction.Restore, UndoPlanner.ForFile(Modified(), backupExists: true, "B"));

    [Fact]
    public void Hash_compare_ignores_case() =>
        Assert.Equal(UndoAction.Restore, UndoPlanner.ForFile(Modified(after: "ABCDEF"), backupExists: true, "abcdef"));

    [Fact]
    public void File_changed_by_new_driver_is_skipped() =>
        Assert.Equal(UndoAction.SkipChangedExternally, UndoPlanner.ForFile(Modified(), backupExists: true, "C"));

    [Fact]
    public void File_already_original() =>
        Assert.Equal(UndoAction.AlreadyOriginal, UndoPlanner.ForFile(Modified(), backupExists: true, "A"));

    [Fact]
    public void Missing_backup_fails_first()
    {
        Assert.Equal(UndoAction.FailMissingBackup, UndoPlanner.ForFile(Modified(), backupExists: false, "B"));
        Assert.Equal(UndoAction.FailMissingBackup, UndoPlanner.ForFile(Modified(), backupExists: false, "A"));
    }

    [Fact]
    public void Modified_file_gone_is_skipped() =>
        Assert.Equal(UndoAction.SkipChangedExternally, UndoPlanner.ForFile(Modified(), backupExists: true, null));

    [Fact]
    public void Deleted_file_restored_only_if_path_empty()
    {
        Assert.Equal(UndoAction.Restore, UndoPlanner.ForFile(Deleted(), backupExists: true, null));
        Assert.Equal(UndoAction.AlreadyOriginal, UndoPlanner.ForFile(Deleted(), backupExists: true, "A"));
        Assert.Equal(UndoAction.SkipChangedExternally, UndoPlanner.ForFile(Deleted(), backupExists: true, "X"));
    }

    [Fact]
    public void Deleted_file_whose_folder_is_gone_is_skipped() =>
        Assert.Equal(UndoAction.SkipChangedExternally,
            UndoPlanner.ForFile(Deleted(), backupExists: true, null, folderExists: false));

    private static TrackedChange RegSet(bool existedBefore, string? prevKind = null, string? prevData = null) => new()
    {
        Kind = ChangeKind.RegistryValueSet,
        ValueExistedBefore = existedBefore,
        PreviousValueKind = prevKind,
        PreviousValueData = prevData,
        NewValueKind = "DWord",
        NewValueData = "0"
    };

    [Fact]
    public void Registry_value_still_ours_is_restored() =>
        Assert.Equal(UndoAction.Restore, UndoPlanner.ForRegistry(RegSet(true, "DWord", "4"), "DWord", "0"));

    [Fact]
    public void Registry_value_changed_externally_is_skipped() =>
        Assert.Equal(UndoAction.SkipChangedExternally, UndoPlanner.ForRegistry(RegSet(true, "DWord", "4"), "DWord", "3"));

    [Fact]
    public void Registry_value_back_to_previous_is_already_original() =>
        Assert.Equal(UndoAction.AlreadyOriginal, UndoPlanner.ForRegistry(RegSet(true, "DWord", "4"), "DWord", "4"));

    [Fact]
    public void Registry_value_added_by_nvtr_and_gone_is_already_original() =>
        Assert.Equal(UndoAction.AlreadyOriginal, UndoPlanner.ForRegistry(RegSet(false), null, null));

    [Fact]
    public void Registry_value_that_existed_but_is_gone_is_skipped() =>
        Assert.Equal(UndoAction.SkipChangedExternally, UndoPlanner.ForRegistry(RegSet(true, "DWord", "4"), null, null));

    [Fact]
    public void Registry_kind_change_counts_as_external() =>
        Assert.Equal(UndoAction.SkipChangedExternally, UndoPlanner.ForRegistry(RegSet(true, "DWord", "4"), "String", "0"));
}
